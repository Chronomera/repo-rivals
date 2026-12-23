using System.Globalization;
using System.Security.Cryptography;

namespace Rivals.Rules;

public readonly record struct InternetLobbyCode(ulong Host, Guid Secret, int CrewCount = 2)
{
    private const string Prefix = "RIVALS-NET1-";

    public static InternetLobbyCode Create(ulong host, int crewCount = 2)
    {
        if (crewCount is < 2 or > 3)
            throw new ArgumentOutOfRangeException(nameof(crewCount));
        Span<byte> key = stackalloc byte[16];
        RandomNumberGenerator.Fill(key);
        return new InternetLobbyCode(host, new Guid(key), crewCount);
    }

    public override string ToString() => FormattableString.Invariant($"{Prefix}{Host}-{Secret:N}{(CrewCount == 3 ? "-3" : "")}");

    public static InternetLobbyCode? Parse(string? text)
    {
        if (text is not { Length: > 0 and <= 80 } || !text.Trim().StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            return null;
        var fields = text.Trim()[Prefix.Length..].Split('-');
        if (fields is not ([_, _] or [_, _, "3"]) ||
            !ulong.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var host) || host == 0 ||
            !Guid.TryParseExact(fields[1], "N", out var token) || token == Guid.Empty)
            return null;
        return new InternetLobbyCode(host, token, fields.Length == 3 ? 3 : 2);
    }
}

public readonly record struct InternetLobbySeat(ulong Steam, string Photon);

public sealed record InternetLobby(string RoomSeal, string Region, ulong Owner, StockMissionSpec Mission, InternetLobbySeat[] Seats)
{
    public bool Valid => new RunSaveStamp(RoomSeal, RoomSeal).Valid && Safe(Region, 30) && Mission.Valid &&
        Seats.Length is > 0 and <= 6 && Seats.Any(seat => seat.Steam == Owner) &&
        Seats.All(seat => seat.Steam != 0 && Safe(seat.Photon, 128)) &&
        Seats.Select(seat => seat.Steam).Distinct().Count() == Seats.Length &&
        Seats.Select(seat => seat.Photon).Distinct(StringComparer.Ordinal).Count() == Seats.Length;

    public bool SameRoster(InternetLobby other) => RoomSeal == other.RoomSeal && Region == other.Region && Owner == other.Owner &&
        Mission == other.Mission && Seats.OrderBy(seat => seat.Steam).SequenceEqual(other.Seats.OrderBy(seat => seat.Steam));

    private static bool Safe(string text, int maximum) => text.Length > 0 && text.Length <= maximum && !text.Any(char.IsControl);
}

public readonly record struct InternetQueueExit(Guid Ticket, int Seconds)
{
    public bool Valid => Ticket != Guid.Empty && Seconds is >= 1 and <= 600;
}

public sealed record InternetLobbyReport(Guid Secret, string Compatibility, InternetLobby? Origin = null,
    InternetQueueExit? Exit = null, Guid Encounter = default, FixtureReadiness? Ready = null, bool Armed = false)
{
    public bool Valid => Secret != Guid.Empty && new RunSaveStamp(Compatibility, Compatibility).Valid &&
        (Origin is null ? Exit is null && Encounter == Guid.Empty : Origin.Valid) && (Exit is null || Exit.Value.Valid) &&
        (Ready is null ? !Armed && Encounter == Guid.Empty : Encounter != Guid.Empty);
}

public enum InternetLobbyStatus : byte { Waiting, DifferentRegion, DifferentMission, Eligible, Matched, Released, Expired }

public sealed record InternetLobbyState(InternetLobbyStatus Status, string Plan, FixtureReadiness[] Receipts);

// All calls are serialized on the creating game's main thread. A sender is the Steam
// identity on its relay connection, independent of the ID in a stock Photon roster.
public sealed class InternetLobbyCoordinator(InternetLobbyCode code, string compatibility, bool waitForPrivateCrews = false)
{
    private static readonly TimeSpan Freshness = TimeSpan.FromSeconds(18);
    private readonly Dictionary<ulong, Peer> peers = new();
    private long nextExitOrder;
    private Match? match;
    private bool released;
    private bool expired;

    public IEnumerable<ulong> AllParticipantsExcept(ulong local) =>
        match?.Participants.Keys.Where(peer => peer != local) ?? Enumerable.Empty<ulong>();

    public bool Submit(ulong sender, InternetLobbyReport report, DateTimeOffset now)
    {
        if (sender == 0 || !report.Valid || report.Secret != code.Secret || report.Compatibility != compatibility)
            return false;
        if (released)
            return peers.ContainsKey(sender);
        RemoveExpired(now);
        if (expired || !peers.ContainsKey(sender) && peers.Count >= RivalCrewRoster.Capacity)
            return false;
        if (report.Origin is { } origin && (!origin.Seats.Any(member => member.Steam == sender) ||
            (report.Exit.HasValue && origin.Owner != sender)))
            return false;
        peers.TryGetValue(sender, out var previous);
        if (match is { } selected)
        {
            if (!selected.Participants.TryGetValue(sender, out var seat) || report.Origin is not { } current ||
                !seat.Origin.SameRoster(current) || (report.Ready is { } ready &&
                    (report.Encounter != selected.Invitation.Encounter || ready.Member != seat.Member ||
                        ready.RoomSeal != seat.Origin.RoomSeal || !selected.Invitation.AcceptsReadiness(ready))) ||
                (previous?.Ready is { } old && old != report.Ready) || (previous?.Armed == true && !report.Armed))
                return false;
        }
        else if (report.Ready.HasValue)
            return false;

        Ticket? ticket = null;
        if (report.Exit is { } exit)
        {
            if (previous?.Ticket is { } prior && prior.Id == exit.Ticket)
            {
                if (previous.Origin?.SameRoster(report.Origin!) != true)
                    return false;
                ticket = prior;
            }
            else if (match is null)
                ticket = new Ticket(exit.Ticket, ++nextExitOrder, waitForPrivateCrews ? DateTimeOffset.MaxValue : now.AddSeconds(exit.Seconds));
        }
        peers[sender] = new Peer(report.Origin, now, ticket, report.Ready, report.Armed);
        Advance(now);
        return true;
    }

    public void Disconnect(ulong sender)
    {
        if (!released && match?.Participants.ContainsKey(sender) == true)
            expired = true;
        if (!released)
            peers.Remove(sender);
    }

    public InternetLobbyState? StateFor(ulong sender, DateTimeOffset now)
    {
        Advance(now);
        if (!peers.TryGetValue(sender, out var peer))
            return null;
        if (expired)
            return new InternetLobbyState(InternetLobbyStatus.Expired, "", []);
        if (match is { } selected && selected.Participants.ContainsKey(sender))
        {
            var status = released ? InternetLobbyStatus.Released : InternetLobbyStatus.Matched;
            return new InternetLobbyState(status, selected.Text,
                selected.Participants.Keys.Select(member => peers.GetValueOrDefault(member)?.Ready).OfType<FixtureReadiness>().ToArray());
        }
        var origins = CompleteOrigins();
        var local = peer.Origin;
        var rivals = local is null ? [] : origins.Where(other => Disjoint(local, other)).ToArray();
        var waiting = local is null || rivals.Length == 0 ? InternetLobbyStatus.Waiting
            : rivals.All(other => other.Region != local.Region) ? InternetLobbyStatus.DifferentRegion
            : rivals.All(other => !Compatible(local, other)) ? InternetLobbyStatus.DifferentMission
            : Complete(local) && SelectCrews(origins).Any(group => group.Any(local.SameRoster)) ? InternetLobbyStatus.Eligible
            : InternetLobbyStatus.Waiting;
        return new InternetLobbyState(waiting, "", []);
    }

    private void Advance(DateTimeOffset now)
    {
        if (released || expired)
            return;
        RemoveExpired(now);
        if (expired)
            return;
        if (match is { } selected)
        {
            if (now >= selected.Invitation.Deadline)
                expired = true;
            else if (selected.Participants.Keys.All(member => peers.TryGetValue(member, out var peer) && peer.Armed) &&
                selected.Invitation.ReadyOffer(now, selected.Participants.Keys.Select(member => peers[member].Ready)
                    .OfType<FixtureReadiness>(), out _) is not null)
                released = true;
            return;
        }

        var queued = CompleteOrigins().Select(origin => (Origin: origin, Ticket: peers[origin.Owner].Ticket))
            .Where(entry => entry.Ticket is { } ticket && ticket.Until > now)
            .OrderBy(entry => entry.Ticket!.Order).Select(entry => entry.Origin).ToArray();
        if (SelectCrews(queued).FirstOrDefault() is { } group)
            CreateMatch(group, now);
    }

    private IEnumerable<InternetLobby[]> SelectCrews(IReadOnlyList<InternetLobby> options)
    {
        for (var later = 1; later < options.Count; later++)
            for (var earlier = 0; earlier < later; earlier++)
            {
                var a = options[earlier];
                var b = options[later];
                if (!Compatible(a, b))
                    continue;
                if (code.CrewCount == 2 && HasHost([a, b]))
                    yield return [a, b];
                else if (code.CrewCount == 3)
                {
                    for (var first = 0; first < earlier; first++)
                    {
                        var c = options[first];
                        if (Compatible(c, a) && Compatible(c, b) && HasHost([c, a, b]))
                            yield return [c, a, b];
                    }
                }
            }
    }

    private bool HasHost(IReadOnlyList<InternetLobby> group) => group.Sum(lobby => lobby.Seats.Length) <= RivalCrewRoster.Capacity &&
        group.Any(lobby => lobby.Seats.Any(seat => seat.Steam == code.Host));

    private void CreateMatch(InternetLobby[] group, DateTimeOffset now)
    {
        var participants = new Dictionary<ulong, Participant>();
        LocalLobbyRegistration Register(InternetLobby origin)
        {
            foreach (var seat in origin.Seats)
                participants.Add(seat.Steam, new Participant(Guid.NewGuid(), origin));
            return new LocalLobbyRegistration(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), participants[origin.Owner].Member,
                origin.Region, origin.Mission, origin.Seats.ToDictionary(seat => participants[seat.Steam].Member, seat => seat.Photon));
        }

        var text = string.Join("\n", LocalLobbyPool.DescribeEncounter(group.Select(Register).ToArray(), now.AddMinutes(3)));
        if (FixtureInvitation.Parse(text, compatibility, now) is { } invitation)
            match = new Match(text, invitation, participants);
    }

    private void RemoveExpired(DateTimeOffset now)
    {
        foreach (var sender in peers.Where(entry => now - entry.Value.Seen > Freshness).Select(entry => entry.Key).ToArray())
            Disconnect(sender);
    }

    private InternetLobby[] CompleteOrigins() => peers.Where(entry => entry.Value.Origin?.Owner == entry.Key)
        .Select(entry => entry.Value.Origin!).Where(Complete).ToArray();
    private bool Complete(InternetLobby lobby) => lobby.Seats.All(seat => peers.TryGetValue(seat.Steam, out var peer) &&
        peer.Origin is { } observed && lobby.SameRoster(observed));
    private static bool Disjoint(InternetLobby a, InternetLobby b) => a.RoomSeal != b.RoomSeal &&
        !a.Seats.Select(seat => seat.Steam).Intersect(b.Seats.Select(seat => seat.Steam)).Any() &&
        !a.Seats.Select(seat => seat.Photon).Intersect(b.Seats.Select(seat => seat.Photon), StringComparer.Ordinal).Any();
    private static bool Compatible(InternetLobby a, InternetLobby b) => a.Region == b.Region && a.Mission.Asset == b.Mission.Asset &&
        Disjoint(a, b);

    private sealed record Ticket(Guid Id, long Order, DateTimeOffset Until);
    private sealed record Peer(InternetLobby? Origin, DateTimeOffset Seen, Ticket? Ticket, FixtureReadiness? Ready, bool Armed);
    private sealed record Participant(Guid Member, InternetLobby Origin);
    private sealed record Match(string Text, FixtureInvitation Invitation, Dictionary<ulong, Participant> Participants);
}
