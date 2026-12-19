namespace Rivals.Rules;

public enum OfferState { AwaitingAcknowledgements, ReadyToTransfer, Transferring, RoomVerified, Refused }
public enum OfferRefusal { None, Roster, Compatibility, Region, Capacity, Deadline, Declined, WrongRoomRoster }

public readonly record struct OriginMember(Guid Id, string CompatibilityDigest);

public sealed class OriginParty(Guid id, Guid originRun, Guid saveAuthority, int rosterRevision, string region,
    IEnumerable<OriginMember> members)
{
    public Guid Id { get; } = id;
    public Guid OriginRun { get; } = originRun;
    public Guid SaveAuthority { get; } = saveAuthority;
    public int RosterRevision { get; } = rosterRevision;
    public string Region { get; } = region;
    public IReadOnlyList<OriginMember> Members { get; } = Array.AsReadOnly(members.ToArray());
}

// Private transfer admission logic. The transport is responsible for authenticating the sender,
// taking one reservation per party and mapping verified current room membership to these IDs.
public sealed class PrivateOffer
{
    private readonly Dictionary<Guid, (OriginParty Party, OriginMember Member)> slots;
    private readonly HashSet<Guid> accepted = new();

    private PrivateOffer(Guid id, DateTimeOffset deadline, OriginParty[] parties)
    {
        Id = id;
        Deadline = deadline;
        Parties = Array.AsReadOnly(parties.ToArray());
        slots = parties.SelectMany(party => party.Members.Select(member => (party, member))).ToDictionary(slot => slot.member.Id);
    }

    public Guid Id { get; }
    public DateTimeOffset Deadline { get; }
    public IReadOnlyList<OriginParty> Parties { get; }
    public OfferState State { get; private set; }
    public OfferRefusal Refusal { get; private set; }

    public static (PrivateOffer? Offer, OfferRefusal Refusal) Create(Guid id, DateTimeOffset now, DateTimeOffset deadline,
        int testedCrewCap, int testedPlayerCap, ISet<string> reviewedDigests, params OriginParty[] parties)
    {
        if (id == Guid.Empty || deadline <= now)
            return (null, OfferRefusal.Deadline);
        if (parties.Length < 2 || testedCrewCap is < 2 or > 4 || parties.Length > testedCrewCap ||
            parties.Sum(party => party.Members.Count) > testedPlayerCap)
            return (null, OfferRefusal.Capacity);

        var members = parties.SelectMany(party => party.Members).ToArray();
        if (parties.Any(party => party.Id == Guid.Empty || party.OriginRun == Guid.Empty || party.RosterRevision < 0 ||
                !party.Members.Any(member => member.Id == party.SaveAuthority)) ||
            parties.Select(party => party.Id).Distinct().Count() != parties.Length ||
            parties.Select(party => party.OriginRun).Distinct().Count() != parties.Length ||
            members.Any(member => member.Id == Guid.Empty) || members.Select(member => member.Id).Distinct().Count() != members.Length)
            return (null, OfferRefusal.Roster);

        if (string.IsNullOrWhiteSpace(parties[0].Region) || parties.Any(party => party.Region != parties[0].Region))
            return (null, OfferRefusal.Region);
        var digest = members[0].CompatibilityDigest;
        if (string.IsNullOrWhiteSpace(digest) || !reviewedDigests.Contains(digest) || members.Any(member => member.CompatibilityDigest != digest))
            return (null, OfferRefusal.Compatibility);

        return (new PrivateOffer(id, deadline, parties), OfferRefusal.None);
    }

    public bool Acknowledge(Guid offer, Guid member, int currentRosterRevision, string currentDigest, bool consent, DateTimeOffset now)
    {
        if (offer != Id || State is not (OfferState.AwaitingAcknowledgements or OfferState.ReadyToTransfer) || !slots.TryGetValue(member, out var expected))
            return false;
        if (Expire(now))
            return false;
        if (!consent)
            return Refuse(OfferRefusal.Declined);
        if (currentRosterRevision != expected.Party.RosterRevision)
            return Refuse(OfferRefusal.Roster);
        if (currentDigest != expected.Member.CompatibilityDigest)
            return Refuse(OfferRefusal.Compatibility);

        accepted.Add(member);
        if (accepted.Count == slots.Count)
            State = OfferState.ReadyToTransfer;
        return true;
    }

    public bool VerifyRoomRoster(IEnumerable<OriginMember> actualMembers, DateTimeOffset now)
    {
        if (State is not (OfferState.ReadyToTransfer or OfferState.Transferring) || Expire(now))
            return false;

        var arrived = actualMembers.ToArray();
        if (arrived.Length != slots.Count || arrived.Select(member => member.Id).Distinct().Count() != arrived.Length ||
            arrived.Any(member => !slots.TryGetValue(member.Id, out var expected) || member != expected.Member))
            return Refuse(OfferRefusal.WrongRoomRoster);

        State = OfferState.RoomVerified;
        return true;
    }

    public bool Expire(DateTimeOffset now)
    {
        if (now < Deadline || State is OfferState.RoomVerified or OfferState.Refused)
            return false;

        Refuse(OfferRefusal.Deadline);
        return true;
    }

    internal void BeginTransfer() => State = OfferState.Transferring;

    private bool Refuse(OfferRefusal reason)
    {
        Refusal = reason;
        State = OfferState.Refused;
        return false;
    }
}
