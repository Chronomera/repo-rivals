using Photon.Pun;
using Rivals.Rules;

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
        public bool AnnouncedReady { get; set; }
    }

    private Uri? RivalPoolEndpoint => population?.QueueEndpoint;
    internal bool RivalPoolEnabled => population is not null;
    internal string? PopulationStatus => population?.Status;
    internal (string Region, Guid OwnOffer)? PopulationView => population is null || !menu.ShowsPopulation ? null :
        PhotonNetwork.IsConnected && !PhotonNetwork.OfflineMode && PhotonNetwork.CloudRegion is { Length: > 0 } region
            ? (region, friendSearch?.Pool?.Offer.Id ?? Guid.Empty) : ("", Guid.Empty);

    private void PollRivalPool(FriendSearch search, RivalPoolSearch pool, DateTimeOffset now)
    {
        if (pool.Pending is { IsCompleted: true } response)
        {
            pool.Pending = null;
            if (response.GetAwaiter().GetResult() is { } reply)
                ApplyPoolReply(search, pool, reply);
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
            Listening = search.Ticket.Listening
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
            ReportStagingAvailability(search, pool, reply.Status == RivalPoolStatus.Compatible);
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
        _ = RivalPoolHttp.Send(pool.Endpoint, pool.Offer with { Cancel = true }, CancellationToken.None);
    }
}
