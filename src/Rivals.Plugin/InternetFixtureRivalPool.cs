using Photon.Pun;
using Rivals.Rules;
using Steamworks;

namespace Rivals.Plugin;

internal sealed partial class InternetFixtureLaunch
{
    private sealed class RivalPoolSearch(Uri endpoint, RivalPoolOffer offer)
    {
        public Uri Endpoint { get; } = endpoint;
        public RivalPoolOffer Offer { get; } = offer;
        public CancellationTokenSource Cancel { get; } = new();
        public Task<RivalPoolReply?>? Pending { get; set; }
        public DateTimeOffset NextRequest { get; set; }
        public Guid PeerOffer { get; set; }
        public bool OfferedLoadout { get; set; }
    }

    private Uri? RivalPoolEndpoint => population?.QueueEndpoint;
    internal bool RivalPoolEnabled => population is not null;
    internal string? PopulationStatus => population?.Status;
    internal string[] ExtraQueueMods => HasPrivateCode || QueueFriendsOnly ? [] : population?.ExtraMods ?? [];
    internal (string Region, Guid OwnOffer, bool Compare)? PopulationView(bool inMission) =>
        population is null || !menu.ShowsPopulation && (!inMission || QueueFriendsOnly) ? null :
        PhotonNetwork.IsConnected && !PhotonNetwork.OfflineMode && PhotonNetwork.CloudRegion is { Length: > 0 } region
            ? (region, friendSearch?.Pool?.Offer.Id ?? Guid.Empty, menu.ShowsPopulation && !QueueFriendsOnly && !HasPrivateCode)
            : ("", Guid.Empty, false);

    private DateTimeOffset nextFriendCount;
    private int? friendCount;

    internal int? EligibleGroups(DateTimeOffset now)
    {
        if (!QueueFriendsOnly)
            return population?.Eligible;
        if (!SteamClient.IsValid || !SteamClient.IsLoggedOn || !PhotonNetwork.IsConnected || PhotonNetwork.OfflineMode ||
            PhotonNetwork.CloudRegion is not { Length: > 0 } region || StockMissionBootstrap.MatchmakingMissionAsset() is not { } asset)
            return null;
        if (now < nextFriendCount)
            return friendCount;
        var fingerprint = loadout.Read();
        if (!fingerprint.IsCompleted)
            return null;
        nextFriendCount = now.AddSeconds(2);
        var stamp = now.ToUnixTimeMilliseconds();
        if (fingerprint.GetAwaiter().GetResult() is not { } profile)
            return friendCount = null;
        var own = new FriendDiscoveryTicket(Guid.Empty, FriendMatchKey(profile.Fingerprint, asset), region, stamp);
        return friendCount = FriendDiscovery.CountAvailable(own, ReadFriendTickets(stamp), stamp);
    }

    private void PollRivalPool(FriendSearch search, RivalPoolSearch pool, DateTimeOffset now)
    {
        if (pool.Pending is { IsCompleted: true } response)
        {
            pool.Pending = null;
            if (response.GetAwaiter().GetResult() is { } reply)
            {
                pool.OfferedLoadout = true;
                ApplyPoolReply(search, pool, reply);
            }
            else if (search.Bootstrap is null)
                message = "Rivals pool is unreachable. Your private lobby is still open.";
        }

        if (stopped || pool.Pending is not null || now < pool.NextRequest)
            return;
        pool.NextRequest = now.AddMilliseconds(search.Ticket.Queued ? 500 : 2_000);
        var remaining = search.Deadline == default ? 0 :
            Math.Clamp((int)Math.Ceiling((search.Deadline - now).TotalMilliseconds), 1, 600_000);
        pool.Pending = RivalPoolHttp.Send(pool.Endpoint, pool.Offer with
        {
            QueueMilliseconds = remaining,
            Listening = search.Ticket.Listening,
            Loadout = pool.OfferedLoadout ? null : pool.Offer.Loadout
        }, pool.Cancel.Token);
    }

    private void ApplyPoolReply(FriendSearch search, RivalPoolSearch pool, RivalPoolReply reply)
    {
        if (reply.Status is RivalPoolStatus.Ended or RivalPoolStatus.Rejected ||
            pool.PeerOffer != Guid.Empty && (reply.Status != RivalPoolStatus.Reserved ||
                reply.PeerOffer != pool.PeerOffer || reply.Peer != search.ExpectedPeer))
        {
            Stop("The Rivals pool reservation ended. Your stock run continues.");
            return;
        }
        if (reply.Status != RivalPoolStatus.Reserved)
        {
            ReportStagingAvailability(search, reply.Status == RivalPoolStatus.Compatible);
            message = reply.Status == RivalPoolStatus.Compatible
                ? "A compatible Rivals crew is searching. Launch when ready." : "Searching the Rivals pool for your next mission.";
            return;
        }
        if (!search.Ticket.Queued || reply.PeerOffer == pool.Offer.Id || reply.Peer == search.Origin.Owner ||
            !AllowsLocalPeer(reply.Peer) || search.Bootstrap.HasValue && reply.Hosting != search.HostKey.HasValue)
        {
            Stop("The reserved Rivals crew is ineligible. Your stock run continues.");
            return;
        }
        pool.PeerOffer = reply.PeerOffer;
        search.ExpectedPeer = reply.Peer;
        if (search.Bootstrap is null && (reply.Hosting || reply.HostListening))
        {
            OpenSearchRelay(search, reply.Peer, reply.PeerOffer, reply.Hosting);
            pool.NextRequest = default;
        }
    }

    private static void WithdrawRivalPool(RivalPoolSearch pool)
    {
        pool.Cancel.Cancel();
        pool.Cancel.Dispose();
        // A missed withdrawal expires on the coordinator, including if the game exits.
        _ = RivalPoolHttp.Send(pool.Endpoint, pool.Offer with { Cancel = true, Loadout = null }, CancellationToken.None);
    }
}
