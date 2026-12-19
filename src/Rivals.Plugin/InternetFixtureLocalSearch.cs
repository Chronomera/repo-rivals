using System.Text;
using Photon.Pun;
using Photon.Realtime;
using Rivals.Rules;
using Steamworks;

namespace Rivals.Plugin;

internal sealed partial class InternetFixtureLaunch
{
    private static readonly LocalDiscoveryPool LocalPool = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "REPO Rivals", "LocalDiscovery-v1"));
    private const int MaximumLocalRelayPing = 180;
    private LocalSearch? localSearch;
    private Guid localWithdrawal;
    private DateTimeOffset withdrawalUntil;
    private DateTimeOffset nextLocalPoll;

    private sealed class LocalSearch(Room room, InternetLobby origin, SteamId steamLobby, DiscoveryOffer offer)
    {
        public Room Room { get; } = room;
        public InternetLobby Origin { get; } = origin;
        public SteamId SteamLobby { get; } = steamLobby;
        public DiscoveryOffer Offer { get; } = offer;
        public DateTimeOffset? Deadline { get; set; }
        public DiscoveryReservation? Reservation { get; set; }
        public LocalDiscoveryBridge? Bridge { get; set; }
        public ulong ExpectedPeer { get; set; }
    }

    internal bool LocalSearchEnabled { get; }
    internal bool LocalSearching => localSearch is not null;
    internal void BeginLocalSearch()
    {
        if (!LocalSearchEnabled || HasCode || Searching || BlocksMovement)
            return;
        if (!canSelectInternet() || !PhotonNetwork.IsMasterClient || !StockMissionBootstrap.InModeSwitchStaging() ||
            PhotonNetwork.CurrentRoom is not { IsOffline: false, IsVisible: false, PlayerCount: 1 } room ||
            StockMissionBootstrap.LocalLobbyMission() is not { } mission || ReadLobby(room, mission) is not { } snapshot ||
            !platform.TryReadSteamOrigin(out var steamLobby, out var owner) || owner != SteamClient.SteamId)
        {
            message = "Local search needs a one-player private lobby in staging.";
            return;
        }

        if (!ReadModCompatibility())
            return;
        using var asset = new MemoryStream(Encoding.UTF8.GetBytes(mission.Asset));
        var offer = new DiscoveryOffer(Guid.NewGuid(), compatibility, snapshot.Region, RunSaveStamp.Digest(asset), snapshot.Seats.Length);
        if (!offer.Valid)
        {
            message = "The current lobby is ineligible for local search.";
            return;
        }
        selectedInternet();
        origin = snapshot;
        originRoom = room;
        stopped = moved = armed = false;
        localSearch = new LocalSearch(room, snapshot, steamLobby, offer);
        nextLocalPoll = default;
        message = "Local search is on for the next mission launch.";
    }

    private bool ValidLocalOrigin(LocalSearch search) =>
        ReferenceEquals(PhotonNetwork.CurrentRoom, search.Room) && !search.Room.IsVisible && !search.Room.IsOffline &&
        PhotonNetwork.IsMasterClient && search.Room.PlayerCount == 1 &&
        platform.TryReadSteamOrigin(out var steamLobby, out var owner) && steamLobby == search.SteamLobby && (ulong)owner == search.Origin.Owner &&
        ReadLobby(search.Room, search.Origin.Mission) is { } present && search.Origin.SameRoster(present);

    private void PollLocalSearch(DateTimeOffset now)
    {
        if (now < nextLocalPoll)
            return;
        if (localWithdrawal != Guid.Empty && (now >= withdrawalUntil || LocalPool.Cancel(localWithdrawal, now)))
            localWithdrawal = Guid.Empty;
        if (localSearch is not { } search || stopped || moved)
            return;
        nextLocalPoll = now.AddMilliseconds(200);
        try
        {
            if (!ValidLocalOrigin(search) || (search.Deadline is null && !StockMissionBootstrap.InMatchmakingStaging()))
            {
                Stop("Local search stopped when the private lobby or mission changed.");
                return;
            }

            // After the authenticated invitation takes over, it owns the readiness deadline.
            if (invitation is not null)
                return;
            var deadline = search.Reservation?.Until ?? search.Deadline;
            if (deadline <= now)
            {
                Stop("Local search timed out. Your stock mission continues.");
                return;
            }
            var result = LocalPool.Observe(search.Offer, search.Deadline, now);
            if (result?.Ended == true || (result is { } observed && search.Reservation is { } reserved && observed.Match != reserved))
            {
                Stop("Local search ended. Your stock mission continues.");
                return;
            }
            if (result?.Match is { } match && search.Reservation is null)
            {
                search.Reservation = match;
                search.Bridge = new LocalDiscoveryBridge(match.Id, match.Host == search.Offer.Id, search.Origin.Owner, match.Until - now);
                message = "A local crew is reserved. Checking the private connection.";
            }
            else if (search.Deadline is null)
                message = result is not { } waiting ? "Waiting for the local discovery queue." : waiting.Compatible > 0
                    ? "A compatible local crew is staging. Launch when ready." : "Local search is on for the next mission launch.";

            if (search.Bridge is { } bridge && search.Reservation is { } claim)
                OpenLocalRelay(search, bridge, claim, now);
        }
        catch (Exception error)
        {
            Stop("The local connection could not open. Your stock mission continues.", error);
        }
    }

    private void OpenLocalRelay(LocalSearch search, LocalDiscoveryBridge bridge, DiscoveryReservation claim, DateTimeOffset now)
    {
        var hosting = claim.Host == search.Offer.Id;
        if (bridge.Completed.IsFaulted || bridge.Completed.IsCanceled)
        {
            Stop("The local connection did not finish. Your stock mission continues.");
            return;
        }
        if (!HasCode && (hosting ? bridge.Peer.IsCompletedSuccessfully : bridge.Completed.IsCompletedSuccessfully))
        {
            var key = hosting ? InternetLobbyCode.Create(search.Origin.Owner) : bridge.Completed.Result;
            var peer = hosting ? bridge.Peer.Result : key.Host;
            if (peer == 0 || peer == search.Origin.Owner || !AllowsLocalPeer(peer))
            {
                Stop("The local peer is ineligible. Your stock mission continues.");
                return;
            }
            if (!OpenRelay(key, hosting, "Connecting to the reserved local crew…", hosting ? peer : null))
            {
                if (LocalSearching)
                    Stop("The private relay could not open. Your stock mission continues.");
                return;
            }
            search.ExpectedPeer = peer;
            exitDeadline = claim.Until;
            exit = new InternetQueueExit(Guid.NewGuid(), Math.Clamp((int)Math.Ceiling((claim.Until - now).TotalSeconds), 1, 600));
            if (hosting)
            {
                // The first crew to queue seeded the rendezvous and keeps first-exit priority.
                if (!coordinator!.Submit(search.Origin.Owner, new InternetLobbyReport(key.Secret, compatibility, search.Origin, exit), now))
                {
                    Stop("The local roster could not be verified. Your stock mission continues.");
                    return;
                }
                bridge.Publish(key);
            }
        }
        if (bridge.Completed.IsCompletedSuccessfully)
        {
            bridge.Dispose();
            search.Bridge = null;
        }
    }

    private bool LocalRelayReady(SteamLobbyTransport transport)
    {
        if (localSearch is not { } search || invitation is not null)
            return true;
        if (transport.HostDisconnected || !AllowsLocalPeer(search.ExpectedPeer))
        {
            Stop("The reserved local peer is no longer available. Your stock mission continues.");
            return false;
        }
        var ping = transport.Ping(search.ExpectedPeer);
        if (ping > MaximumLocalRelayPing)
            Stop("The reserved relay exceeded the 180 ms test limit. Your stock mission continues.");
        return ping is > 0 and <= MaximumLocalRelayPing;
    }

    private static bool AllowsLocalPeer(ulong steam) => steam != 0 && new Friend((SteamId)steam).Relationship is
        not (Relationship.Blocked or Relationship.Ignored or Relationship.IgnoredFriend);

    private void ClearLocalSearch()
    {
        if (localSearch is not { } search)
            return;
        localSearch = null;
        search.Bridge?.Dispose();
        var now = DateTimeOffset.UtcNow;
        if (!moved && !LocalPool.Cancel(search.Offer.Id, now))
        {
            localWithdrawal = search.Offer.Id;
            withdrawalUntil = search.Deadline ?? now.AddSeconds(12);
        }
    }
}
