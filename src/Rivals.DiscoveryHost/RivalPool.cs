using Rivals.Rules;

namespace Rivals.DiscoveryHost;

public sealed class RivalPool
{
    private const int Capacity = 256;
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan PresenceLifetime = TimeSpan.FromSeconds(30);
    private readonly Dictionary<Guid, Entry> entries = new();
    private readonly Dictionary<Guid, (string Fingerprint, DateTimeOffset Expires)> presence = new();
    private readonly object gate = new();
    private long order;

    private sealed class Entry(RivalPoolOffer offer, DateTimeOffset seen)
    {
        public RivalPoolOffer Offer { get; } = offer with { QueueMilliseconds = 0, Listening = false, Cancel = false, Loadout = null };
        public string? Loadout { get; set; } = offer.Loadout;
        public DateTimeOffset Seen { get; set; } = seen;
        public DateTimeOffset? Deadline { get; set; }
        public DateTimeOffset? Forget { get; set; }
        public long Order { get; set; }
        public Entry? Peer { get; set; }
        public bool Listening { get; set; }
    }

    public RivalPoolReply Observe(RivalPoolOffer offer, DateTimeOffset now)
    {
        lock (gate)
        {
            Sweep(now);
            if (!offer.Valid)
                return new(RivalPoolStatus.Rejected);
            if (!entries.TryGetValue(offer.Id, out var entry))
            {
                if (entries.Count >= Capacity || (!offer.Cancel && (offer.Listening ||
                    entries.Values.Any(other => other.Forget is null && other.Offer.Steam == offer.Steam))))
                    return new(RivalPoolStatus.Rejected);
                entry = new Entry(offer, now);
                entries.Add(offer.Id, entry);
            }
            if (entry.Offer != (offer with { QueueMilliseconds = 0, Listening = false, Cancel = false, Loadout = null }))
                return new(RivalPoolStatus.Rejected);
            if (entry.Forget.HasValue)
                return new(RivalPoolStatus.Ended);
            if (offer.Cancel)
            {
                End(entry, now);
                return new(RivalPoolStatus.Ended);
            }

            if (offer.Listening && (entry.Peer is not { } guest || entry.Order >= guest.Order))
                return new(RivalPoolStatus.Rejected);
            entry.Seen = now;
            entry.Loadout ??= offer.Loadout;
            entry.Listening |= offer.Listening;
            if (offer.QueueMilliseconds > 0 && entry.Deadline is null)
            {
                entry.Deadline = now.AddMilliseconds(offer.QueueMilliseconds);
                entry.Order = ++order;
            }
            if (entry.Deadline.HasValue && entry.Peer is null)
            {
                var available = entries.Values.Where(other => other.Deadline.HasValue && other.Peer is null && Compatible(entry, other))
                    .OrderBy(other => other.Order).ThenBy(other => other.Offer.Id).FirstOrDefault();
                if (available is not null)
                {
                    entry.Peer = available;
                    available.Peer = entry;
                }
            }
            if (entry.Peer is { } peer)
            {
                var hosting = entry.Order < peer.Order;
                return new(RivalPoolStatus.Reserved, peer.Offer.Steam, peer.Offer.Id, hosting,
                    hosting ? entry.Listening : peer.Listening);
            }
            return new(entries.Values.Any(other => other.Peer is null && Compatible(entry, other))
                ? RivalPoolStatus.Compatible : RivalPoolStatus.Waiting);
        }
    }

    public void Expire(DateTimeOffset now)
    {
        lock (gate)
            Sweep(now);
    }

    public RivalPoolPopulationCounts Population(RivalPoolPopulationRequest request, DateTimeOffset now)
    {
        lock (gate)
        {
            Sweep(now);
            if (request.Publish)
                presence[request.Session] = (request.Fingerprint, now + PresenceLifetime);
            var playing = presence.Count(pair => pair.Key != request.Session && pair.Value.Fingerprint == request.Fingerprint);
            if (request.Region.Length == 0)
                return new(null, playing);
            var available = entries.Values.Where(entry => entry.Offer.Id != request.OwnOffer &&
                entry.Forget is null && entry.Peer is null && entry.Offer.Region == request.Region).ToArray();
            var matching = available.Where(entry => entry.Offer.Fingerprint == request.Fingerprint).ToArray();
            return new(matching.Count(entry => entry.Deadline.HasValue), playing,
                matching.Length == 0 ? RivalPoolLoadouts.Extra(request.Loadout, available.Select(entry => entry.Loadout)) : null);
        }
    }

    private void Sweep(DateTimeOffset now)
    {
        foreach (var entry in entries.Values)
            if (entry.Forget is null && (entry.Seen + Heartbeat <= now || entry.Deadline <= now))
                End(entry, now);
        foreach (var id in entries.Where(pair => pair.Value.Forget <= now).Select(pair => pair.Key).ToArray())
            entries.Remove(id);
        foreach (var id in presence.Where(pair => pair.Value.Expires <= now).Select(pair => pair.Key).ToArray())
            presence.Remove(id);
    }

    private static bool Compatible(Entry first, Entry second) => first != second && second.Forget is null &&
        first.Offer.Steam != second.Offer.Steam && first.Offer.Region == second.Offer.Region &&
        first.Offer.Fingerprint == second.Offer.Fingerprint;

    private static void End(Entry entry, DateTimeOffset now)
    {
        entry.Forget = now + Heartbeat;
        if (entry.Peer is { } peer)
            peer.Forget = entry.Forget;
    }
}
