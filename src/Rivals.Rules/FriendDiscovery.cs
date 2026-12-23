using System.Globalization;

namespace Rivals.Rules;

public readonly record struct FriendDiscoveryTicket(Guid Id, string BuildAndMap, string Region,
    long Seen, long Launch = 0, long Until = 0, Guid Target = default, bool Listening = false)
{
    public bool Queued => Launch != 0;

    public string Encode() => FormattableString.Invariant(
        $"1|{Id:N}|{BuildAndMap}|{Region}|{Seen}|{Launch}|{Until}|{Target:N}|{(Listening ? 1 : 0)}");

    public static FriendDiscoveryTicket? Decode(string? value, long now)
    {
        if (value is not { Length: > 0 and <= 220 } ||
            value.Split('|') is not ["1", var id, var build, var region, var seen, var launch, var until, var target, "0" or "1"] parts ||
            !Guid.TryParseExact(id, "N", out var offer) || !Guid.TryParseExact(target, "N", out var selected) ||
            !long.TryParse(seen, NumberStyles.None, CultureInfo.InvariantCulture, out var heartbeat) ||
            !long.TryParse(launch, NumberStyles.None, CultureInfo.InvariantCulture, out var queued) ||
            !long.TryParse(until, NumberStyles.None, CultureInfo.InvariantCulture, out var deadline))
            return null;
        var ticket = new FriendDiscoveryTicket(offer, build, region, heartbeat, queued, deadline, selected, parts[8] == "1");
        return ticket.IsFresh(now) ? ticket : null;
    }

    public bool IsFresh(long now) =>
        Id != Guid.Empty && Target != Id && new RunSaveStamp(BuildAndMap, BuildAndMap).Valid &&
        Region is { Length: > 0 and <= 30 } &&
        Region.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-') &&
        Seen >= now - 15_000 && Seen <= now + 5_000 &&
        (Queued ? Launch <= Seen && Launch >= Until - 600_000 && Seen < Until && Until > now
            : Until == 0 && Target == Guid.Empty) &&
        (!Listening || Target != Guid.Empty);

    public bool Compatible(FriendDiscoveryTicket other) =>
        other.Id != Id && other.BuildAndMap == BuildAndMap && other.Region == Region;

    public bool Matches(FriendDiscoveryTicket other) => Queued && other.Queued && Compatible(other) &&
        Target == other.Id && other.Target == Id;

    public bool Hosts(FriendDiscoveryTicket other) => Launch < other.Launch ||
        Launch == other.Launch && Id.CompareTo(other.Id) < 0;

    public bool CanOpenRelay(FriendDiscoveryTicket other) => Matches(other) && Hosts(other) != other.Listening;
}

public static class FriendDiscovery
{
    public const string PresenceKey = "repo_rivals_find_v1";

    public static (ulong Steam, FriendDiscoveryTicket Ticket)? Choose(FriendDiscoveryTicket own,
        IEnumerable<(ulong Steam, FriendDiscoveryTicket Ticket)> friends, long now)
    {
        if (!own.Queued || !own.IsFresh(now))
            return null;
        return Eligible(own, friends, now).Where(p => p.Ticket.Target == own.Id || p.Ticket.Target == Guid.Empty)
            .OrderByDescending(p => own.Matches(p.Ticket)).ThenBy(p => p.Ticket.Launch).ThenBy(p => p.Ticket.Id)
            .Select(p => ((ulong, FriendDiscoveryTicket)?)p).FirstOrDefault();
    }

    public static int CountAvailable(FriendDiscoveryTicket own, IEnumerable<(ulong Steam, FriendDiscoveryTicket Ticket)> friends, long now) =>
        Eligible(own, friends, now).Count(p => p.Ticket.Target == Guid.Empty);

    private static IEnumerable<(ulong Steam, FriendDiscoveryTicket Ticket)> Eligible(FriendDiscoveryTicket own,
        IEnumerable<(ulong Steam, FriendDiscoveryTicket Ticket)> friends, long now) =>
        // An offer observed under two identities cannot serve as the pair's binding.
        friends.Where(p => p.Steam != 0 && p.Ticket.IsFresh(now) && own.Compatible(p.Ticket))
            .GroupBy(p => p.Ticket.Id).Where(group => group.Count() == 1).Select(group => group.Single())
            .Where(p => p.Ticket.Queued);
}

// These frames only travel on the relay. Presence never contains an invite key.
public readonly record struct FriendRelayBootstrap(ulong Peer, Guid HostOffer, Guid GuestOffer)
{
    private const byte HelloType = 0xB1;
    private const byte KeyType = 0xB2;

    public byte[] Hello() => Encode(HelloType, Guid.Empty);
    public byte[] Key(Guid relayKey) => Encode(KeyType, relayKey);
    public bool AcceptsHello(ulong sender, byte[] packet) => sender == Peer && Matches(packet, HelloType, 33);
    public Guid? AcceptKey(ulong sender, byte[] packet)
    {
        if (sender != Peer || !Matches(packet, KeyType, 49))
            return null;
        var key = new Guid(packet.AsSpan(33, 16));
        return key != Guid.Empty ? key : null;
    }

    private bool Matches(byte[] packet, byte kind, int length) => packet.Length == length && packet[0] == kind &&
        new Guid(packet.AsSpan(1, 16)) == HostOffer && new Guid(packet.AsSpan(17, 16)) == GuestOffer;

    private byte[] Encode(byte kind, Guid relayKey)
    {
        var packet = new byte[kind == HelloType ? 33 : 49];
        packet[0] = kind;
        HostOffer.TryWriteBytes(packet.AsSpan(1, 16));
        GuestOffer.TryWriteBytes(packet.AsSpan(17, 16));
        if (kind == KeyType)
            relayKey.TryWriteBytes(packet.AsSpan(33, 16));
        return packet;
    }
}
