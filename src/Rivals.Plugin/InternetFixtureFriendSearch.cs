using System.Text;
using Photon.Pun;
using Photon.Realtime;
using Rivals.Rules;
using Steamworks;

namespace Rivals.Plugin;

internal sealed partial class InternetFixtureLaunch
{
    private const int MaximumFriendRelayPing = 180;
    private FriendSearch? friendSearch;
    private bool friendPresenceSet;

    private sealed class FriendSearch(Room room, InternetLobby origin, SteamId steamLobby, FriendDiscoveryTicket ticket, RivalPoolSearch? pool)
    {
        public Room Room { get; } = room;
        public InternetLobby Origin { get; } = origin;
        public SteamId SteamLobby { get; } = steamLobby;
        public FriendDiscoveryTicket Ticket { get; set; } = ticket;
        public DateTimeOffset Deadline { get; set; }
        public DateTimeOffset NextPoll { get; set; }
        public DateTimeOffset NextHeartbeat { get; set; }
        public ulong ExpectedPeer { get; set; }
        public FriendRelayBootstrap? Bootstrap { get; set; }
        public InternetLobbyCode? HostKey { get; set; }
        public bool HelloSent { get; set; }
        public bool Bootstrapped { get; set; }
        public bool AnnouncedReady { get; set; }
        public RivalPoolSearch? Pool { get; } = pool;
    }

    internal bool FriendSearchEnabled { get; }
    private bool FindingFriends => friendSearch is not null;
    internal bool Searching => LocalSearching || FindingFriends;
    internal bool CanStopSearch => Searching && invitation is null && !armed;

    private bool BeginAutomaticSearch(Uri? endpoint, bool refreshLoadout = true)
    {
        if (HasCode || Searching || BlocksMovement)
            return false;
        if (!canSelectInternet() || !SteamClient.IsValid || !SteamClient.IsLoggedOn ||
            !PhotonNetwork.IsMasterClient || !StockMissionBootstrap.InModeSwitchStaging() ||
            PhotonNetwork.CurrentRoom is not { IsOffline: false, IsVisible: false, PlayerCount: 1 } room ||
            StockMissionBootstrap.LocalLobbyMission() is not { } mission || ReadLobby(room, mission) is not { } snapshot ||
            !platform.TryReadSteamOrigin(out var steamLobby, out var owner) || owner != SteamClient.SteamId)
        {
            message = "Find rivals needs an online Steam session and a one-player private lobby in staging.";
            return false;
        }

        if (!ReadModCompatibility(refreshLoadout))
            return false;
        var now = DateTimeOffset.UtcNow;
        var ticket = new FriendDiscoveryTicket(Guid.NewGuid(), endpoint is null ? FriendMatchKey(compatibility, mission.Asset) : compatibility,
            snapshot.Region, now.ToUnixTimeMilliseconds());
        if (!ticket.IsFresh(now.ToUnixTimeMilliseconds()))
        {
            message = "The current private lobby is ineligible for Find rivals.";
            return false;
        }
        selectedInternet();
        origin = snapshot;
        originRoom = room;
        stopped = moved = armed = false;
        var pool = endpoint is null ? null : new RivalPoolSearch(endpoint,
            new RivalPoolOffer(ticket.Id, Guid.NewGuid(), snapshot.Owner, ticket.BuildAndMap, ticket.Region,
                Loadout: inviteLoadout?.ComparisonLoadout));
        friendSearch = new FriendSearch(room, snapshot, steamLobby, ticket, pool);
        message = endpoint is null ? "Searching Steam friends for your next mission." : "Searching the Rivals pool for your next mission.";
        return true;
    }

    internal void StopSearch()
    {
        if (RunSearchActive)
            EndRunSearch();
        else if (CanStopSearch)
            Stop(null);
    }

    private bool ValidFriendOrigin(FriendSearch search) =>
        SteamClient.IsValid && SteamClient.IsLoggedOn &&
        ReferenceEquals(PhotonNetwork.CurrentRoom, search.Room) && !search.Room.IsVisible && !search.Room.IsOffline &&
        PhotonNetwork.IsMasterClient && search.Room.PlayerCount == 1 &&
        platform.TryReadSteamOrigin(out var steamLobby, out var owner) && steamLobby == search.SteamLobby &&
        (ulong)owner == search.Origin.Owner && ReadLobby(search.Room, search.Origin.Mission) is { } present &&
        search.Origin.SameRoster(present);

    private void QueueFriendSearch(FriendSearch search, DateTimeOffset now, TimeSpan timeout)
    {
        search.Deadline = now + timeout;
        search.Ticket = search.Ticket with { Launch = now.ToUnixTimeMilliseconds(), Until = search.Deadline.ToUnixTimeMilliseconds() };
        search.NextPoll = search.NextHeartbeat = default;
        if (search.Pool is { } pool)
            pool.NextRequest = default;
        message = "Waiting for a compatible crew to launch.";
    }

    private void PollFriendSearch(DateTimeOffset now)
    {
        if (friendSearch is not { } search || stopped || moved || now < search.NextPoll)
            return;
        search.NextPoll = now.AddMilliseconds(search.Bootstrap.HasValue || search.Pool is not null ? 200 : 500);
        try
        {
            if (!ValidFriendOrigin(search) || (!search.Ticket.Queued && !StockMissionBootstrap.InMatchmakingStaging()) ||
                (search.ExpectedPeer != 0 && !AllowsSearchPeer(search, search.ExpectedPeer)))
            {
                Stop("Find rivals stopped because the private lobby or peer eligibility changed.");
                return;
            }
            if (invitation is not null)
            {
                ClearFriendPresence();
                return;
            }
            if (search.Ticket.Queued && now >= search.Deadline)
            {
                Stop("Find rivals timed out. Your stock mission continues.");
                return;
            }
            if (search.Bootstrapped)
                return;

            if (search.Pool is { } pool)
                PollRivalPool(search, pool, now);
            else
                PollFriendPresence(search, now);
            if (!stopped && search.Bootstrap is { } binding && relay is { } transport)
                ExchangeFriendKey(search, binding, transport, now);
        }
        catch (Exception error)
        {
            Stop("Find rivals could not finish the private connection. Your stock mission continues.", error);
        }
    }

    private void PollFriendPresence(FriendSearch search, DateTimeOffset now)
    {
        var stamp = now.ToUnixTimeMilliseconds();
        search.Ticket = search.Ticket with { Seen = stamp };
        if (search.Bootstrap is null)
            ReserveFriend(search, stamp);
        if (now < search.NextHeartbeat)
            return;
        if (!SteamFriends.SetRichPresence(FriendDiscovery.PresenceKey, search.Ticket.Encode()))
        {
            Stop("Steam could not publish Find rivals availability.");
            return;
        }
        friendPresenceSet = true;
        search.NextHeartbeat = now.AddSeconds(3);
    }

    private void ReserveFriend(FriendSearch search, long now)
    {
        var friends = ReadFriendTickets(now).ToArray();
        if (!search.Ticket.Queued)
        {
            var ready = friends.Any(pair => search.Ticket.Compatible(pair.Ticket));
            ReportStagingAvailability(search, ready);
            message = ready
                ? "A compatible Steam friend is searching. Launch when ready." : "Searching Steam friends for your next mission.";
            return;
        }

        var candidate = FriendDiscovery.Choose(search.Ticket, friends, now);
        var target = candidate?.Ticket.Id ?? Guid.Empty;
        if (target != search.Ticket.Target)
        {
            search.Ticket = search.Ticket with { Target = target };
            search.NextHeartbeat = default;
        }
        if (candidate is not { } peer || !search.Ticket.CanOpenRelay(peer.Ticket))
            return;

        // The later launch waits until the earlier launch is listening before it dials.
        OpenSearchRelay(search, peer.Steam, peer.Ticket.Id, search.Ticket.Hosts(peer.Ticket));
    }

    private static string FriendMatchKey(string fingerprint, string mission)
    {
        using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(fingerprint + "\n" + mission));
        return RunSaveStamp.Digest(bytes);
    }

    private static IEnumerable<(ulong Steam, FriendDiscoveryTicket Ticket)> ReadFriendTickets(long now)
    {
        foreach (var friend in SteamFriends.GetFriends())
            if (friend.Id != SteamClient.SteamId && IsPlayingFriend(friend) &&
                FriendDiscoveryTicket.Decode(friend.GetRichPresence(FriendDiscovery.PresenceKey), now) is { } ticket)
                yield return ((ulong)friend.Id, ticket);
    }

    private void OpenSearchRelay(FriendSearch search, ulong peer, Guid peerOffer, bool hosting)
    {
        var host = hosting ? search.Origin.Owner : peer;
        relay = SteamLobbyTransport.OpenReservedFriend(host, peer, hosting) ??
            throw new InvalidOperationException("Could not open the reserved Steam relay.");
        search.ExpectedPeer = peer;
        search.Bootstrap = hosting ? new FriendRelayBootstrap(peer, search.Ticket.Id, peerOffer)
            : new FriendRelayBootstrap(peer, peerOffer, search.Ticket.Id);
        if (hosting)
        {
            search.HostKey = InternetLobbyCode.Create(host);
            search.Ticket = search.Ticket with { Listening = true };
            search.NextHeartbeat = default;
        }
        message = "A rival crew is reserved. Checking the private connection.";
    }

    private void ExchangeFriendKey(FriendSearch search, FriendRelayBootstrap binding, SteamLobbyTransport transport, DateTimeOffset now)
    {
        transport.Poll(now);
        if (transport.HostDisconnected || transport.Disconnected(out _))
        {
            Stop("The reserved Steam peer disconnected. Your stock mission continues.");
            return;
        }
        var ping = transport.Ping(search.ExpectedPeer);
        if (ping > MaximumFriendRelayPing)
        {
            Stop("The reserved Steam relay exceeded the 180 ms test limit. Your stock mission continues.");
            return;
        }
        if (ping is not (> 0 and <= MaximumFriendRelayPing))
            return;
        if (search.HostKey is null && !search.HelloSent)
            search.HelloSent = transport.SendToHost(binding.Hello());
        while (transport.Read(out var frame))
        {
            if (search.HostKey is { } secret && binding.AcceptsHello(frame.Sender, frame.Packet))
            {
                transport.Authenticate(frame.Sender);
                if (!transport.SendToPeer(frame.Sender, binding.Key(secret.Secret)))
                    throw new InvalidOperationException("Could not confirm the reserved Steam relay.");
                StartFriendReports(search, secret, hosting: true, now);
                return;
            }
            if (search.HostKey is null && search.HelloSent && binding.AcceptKey(frame.Sender, frame.Packet) is { } key)
            {
                StartFriendReports(search, new InternetLobbyCode(binding.Peer, key), hosting: false, now);
                return;
            }
            Stop("Find rivals could not verify the reserved Steam connection.");
            return;
        }
    }

    private void StartFriendReports(FriendSearch search, InternetLobbyCode key, bool hosting, DateTimeOffset now)
    {
        search.Bootstrapped = true;
        code = key;
        exitDeadline = search.Deadline;
        exit = new InternetQueueExit(Guid.NewGuid(), Math.Clamp((int)Math.Ceiling((exitDeadline - now).TotalSeconds), 1, 600));
        nextReport = default;
        lastState = now;
        if (hosting)
        {
            // Seed FIFO before accepting the peer's first report.
            coordinator = new InternetLobbyCoordinator(key, compatibility);
            if (!coordinator.Submit(search.Origin.Owner, new InternetLobbyReport(key.Secret, compatibility, search.Origin, exit), now))
                throw new InvalidOperationException("The host's original stock roster could not be verified.");
        }
    }

    private static bool IsPlayingFriend(Friend friend) => friend.Relationship == Relationship.Friend &&
        friend.GameInfo?.GameID.AppId == (uint)SteamClient.AppId;

    private static bool AllowsFriend(ulong steam) => IsPlayingFriend(new Friend((SteamId)steam));

    private static bool AllowsSearchPeer(FriendSearch search, ulong steam) =>
        search.Pool is null ? AllowsFriend(steam) : AllowsLocalPeer(steam);

    private void ClearFriendSearch()
    {
        var pool = friendSearch?.Pool;
        friendSearch = null;
        if (pool is not null)
            WithdrawRivalPool(pool);
        ClearFriendPresence();
    }

    private void ClearFriendPresence()
    {
        if (!friendPresenceSet || !SteamClient.IsValid || !SteamClient.IsLoggedOn)
            return;
        try
        {
            if (SteamFriends.SetRichPresence(FriendDiscovery.PresenceKey, ""))
                friendPresenceSet = false;
        }
        catch (Exception error)
        {
            log.LogWarning($"Steam could not withdraw Find rivals availability before it expires ({error.GetType().Name}).");
        }
    }
}
