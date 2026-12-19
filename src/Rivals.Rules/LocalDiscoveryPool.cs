using System.Globalization;

namespace Rivals.Rules;

public readonly record struct DiscoveryOffer(Guid Id, string Build, string Region, string Map, int Players)
{
    public bool Valid => Id != Guid.Empty && new RunSaveStamp(Build, Map).Valid && Players == 1 &&
        Region is { Length: > 0 and <= 30 } && Region.All(c => char.IsLetterOrDigit(c) || c == '-');
}

public readonly record struct DiscoveryReservation(Guid Id, Guid Host, Guid Guest, DateTimeOffset Until);
public readonly record struct DiscoveryState(bool Ended, int Compatible, DiscoveryReservation? Match = null);

// Local discovery has no account IDs, credentials, room names, run data, or relay invitations.
public sealed class LocalDiscoveryPool(string directory)
{
    private const int Capacity = 32;
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan LongestQueue = TimeSpan.FromMinutes(10);
    private sealed record Ticket(DiscoveryOffer Offer, DateTimeOffset Seen, DateTimeOffset? Queued, DateTimeOffset? Until);
    private sealed record Claim(DiscoveryReservation Match, DateTimeOffset Forget, bool Cancelled);

    public DiscoveryState? Observe(DiscoveryOffer offer, DateTimeOffset? deadline, DateTimeOffset now)
    {
        if (!offer.Valid || deadline > now + LongestQueue)
            return new DiscoveryState(true, 0);
        deadline = deadline is { } limit ? DateTimeOffset.FromUnixTimeMilliseconds(limit.ToUnixTimeMilliseconds()) : null;
        return Edit(now, (tickets, claims) =>
        {
            if (claims.FirstOrDefault(value => Includes(value.Match, offer.Id)) is { } claimed)
                return claimed.Cancelled || claimed.Match.Until <= now ? new DiscoveryState(true, 0) : new DiscoveryState(false, 0, claimed.Match);
            if (deadline <= now)
                return new DiscoveryState(true, 0);
            if (tickets.TryGetValue(offer.Id, out var previous) &&
                (previous.Offer != offer || previous.Until.HasValue && previous.Until != deadline))
                return new DiscoveryState(true, 0);
            if (previous is null && tickets.Count >= Capacity)
                return new DiscoveryState(false, 0);
            tickets[offer.Id] = new Ticket(offer, now, previous?.Queued ?? (deadline.HasValue ? now : null), deadline);

            var pending = tickets.Values.Where(value => value.Queued.HasValue && value.Until > now)
                .OrderBy(value => value.Queued).ThenBy(value => value.Offer.Id).ToArray();
            for (var later = 1; later < pending.Length && claims.Count < Capacity; later++)
            {
                var second = pending[later];
                if (!tickets.ContainsKey(second.Offer.Id))
                    continue;
                var first = pending.Take(later).FirstOrDefault(value => tickets.ContainsKey(value.Offer.Id) && Compatible(value.Offer, second.Offer));
                if (first is null)
                    continue;
                var match = new DiscoveryReservation(Guid.NewGuid(), first.Offer.Id, second.Offer.Id,
                    first.Until < second.Until ? first.Until!.Value : second.Until!.Value);
                var forget = first.Until > second.Until ? first.Until!.Value : second.Until!.Value;
                claims.Add(new Claim(match, forget + Heartbeat, false));
                tickets.Remove(match.Host);
                tickets.Remove(match.Guest);
            }
            var ours = claims.FirstOrDefault(value => Includes(value.Match, offer.Id));
            return new DiscoveryState(false, tickets.Values.Count(value => Compatible(value.Offer, offer)), ours?.Match);
        });
    }

    public bool Cancel(Guid id, DateTimeOffset now) => Edit(now, (tickets, claims) =>
    {
        tickets.Remove(id);
        var index = claims.FindIndex(value => Includes(value.Match, id));
        if (index >= 0)
            claims[index] = claims[index] with { Cancelled = true };
        return new DiscoveryState(true, 0);
    }).HasValue;

    private static bool Compatible(DiscoveryOffer a, DiscoveryOffer b) =>
        a.Id != b.Id && a.Build == b.Build && a.Region == b.Region && a.Map == b.Map && a.Players + b.Players == 2;

    private static bool Includes(DiscoveryReservation match, Guid id) => match.Host == id || match.Guest == id;

    private DiscoveryState? Edit(DateTimeOffset now, Func<Dictionary<Guid, Ticket>, List<Claim>, DiscoveryState> update)
    {
        var path = Path.Combine(directory, "offers.tsv");
        try
        {
            Directory.CreateDirectory(directory);
            using var gate = new FileStream(Path.Combine(directory, "offers.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            if (File.Exists(path) && new FileInfo(path).Length > 32768)
                return null;
            var tickets = new Dictionary<Guid, Ticket>();
            var claims = new List<Claim>();
            foreach (var row in File.Exists(path) ? File.ReadAllLines(path) : [])
            {
                var parts = row.Split('\t');
                if (parts is ["T", var id, var build, var region, var map, var players, var seen, var queued, var until] &&
                    Guid.TryParseExact(id, "N", out var ticketId) && int.TryParse(players, out var count) &&
                    new DiscoveryOffer(ticketId, build, region, map, count) is { Valid: true } offer &&
                    Time(seen) is { } stamped && stamped <= now && now - stamped <= Heartbeat &&
                    (Time(until) is not { } end || end > now && end <= now + LongestQueue))
                    tickets.TryAdd(ticketId, new Ticket(offer, stamped, Time(queued), Time(until)));
                else if (parts is ["M", var match, var host, var guest, var cutoff, var forget, var cancelled] &&
                    Guid.TryParseExact(match, "N", out var matchId) && Guid.TryParseExact(host, "N", out var a) &&
                    Guid.TryParseExact(guest, "N", out var b) && a != b && Time(cutoff) is { } limit &&
                    Time(forget) is { } expiry && expiry > now && expiry <= now + LongestQueue + Heartbeat)
                    claims.Add(new Claim(new DiscoveryReservation(matchId, a, b, limit), expiry, cancelled == "1"));
            }
            if (tickets.Count > Capacity || claims.Count > Capacity)
                return null;
            var result = update(tickets, claims);
            var rows = tickets.Values.Select(value => FormattableString.Invariant(
                $"T\t{value.Offer.Id:N}\t{value.Offer.Build}\t{value.Offer.Region}\t{value.Offer.Map}\t{value.Offer.Players}\t{Stamp(value.Seen)}\t{Stamp(value.Queued)}\t{Stamp(value.Until)}"))
                .Concat(claims.Select(value => FormattableString.Invariant(
                    $"M\t{value.Match.Id:N}\t{value.Match.Host:N}\t{value.Match.Guest:N}\t{Stamp(value.Match.Until)}\t{Stamp(value.Forget)}\t{(value.Cancelled ? 1 : 0)}")));
            var temporary = path + ".tmp";
            File.WriteAllLines(temporary, rows);
            if (File.Exists(path))
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
            return result;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static long Stamp(DateTimeOffset? value) => value?.ToUnixTimeMilliseconds() ?? 0;

    private static DateTimeOffset? Time(string text) => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) &&
        value is > 0 and <= 253402300799999L ? DateTimeOffset.FromUnixTimeMilliseconds(value) : null;
}
