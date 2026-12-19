namespace Rivals.Rules;

public sealed class OriginSceneQuorum
{
    private readonly PrivateRoom room;
    private readonly Guid owner;
    private readonly Guid attempt;
    private readonly string digest;
    private readonly int level;
    private readonly string? expectedAsset;
    private readonly HashSet<Guid> members;
    private readonly HashSet<Guid> ready = new();
    private readonly HashSet<Guid> loaded = new();
    public PrivateControlPacket? Offer { get; private set; }
    public bool Travel { get; private set; }
    public bool Conflict { get; private set; }

    public OriginSceneQuorum(PrivateRoom room, Guid owner, CrewSettlement settlement, int level, IEnumerable<Guid> members)
        : this(room, owner, settlement.Attempt, settlement.Digest(), level, members)
    {
        if (!settlement.Valid || settlement.Encounter != room.Encounter || level < (settlement.CrewLost ? 0 : 1))
            throw new ArgumentException("The returning crew and settlement must match the private room.");
    }

    public OriginSceneQuorum(PrivateRoom room, Guid owner, StockMissionSpec origin, IEnumerable<Guid> members)
        : this(room, owner, room.Id, origin.Digest(room), origin.Difficulty, members)
    {
        if (!origin.Valid)
            throw new ArgumentException("Recovery requires a verified origin mission.");
        expectedAsset = origin.Asset;
    }

    private OriginSceneQuorum(PrivateRoom room, Guid owner, Guid attempt, string digest, int level, IEnumerable<Guid> members)
    {
        this.members = members.ToHashSet();
        if (room.Id == Guid.Empty || owner == Guid.Empty || this.members.Contains(Guid.Empty) ||
            this.members.Count != room.Seats || !this.members.Contains(owner))
            throw new ArgumentException("The returning participants must match the private room.");
        this.owner = owner;
        this.room = room;
        this.level = level;
        this.attempt = attempt;
        this.digest = digest;
    }

    public bool Prepared(Guid member) => ready.Contains(member);
    public bool Loaded(Guid member) => loaded.Contains(member);
    public bool CanSendTravel => !Conflict && Offer.HasValue && ready.SetEquals(members);
    public bool CanRelease => !Conflict && Offer.HasValue && Travel && loaded.SetEquals(members);
    public bool MatchesRoster(IEnumerable<Guid> present) => members.SetEquals(present);

    public PrivateControlPacket Packet(PrivateControlKind kind, string shop = "") => new(kind, room.Encounter, room.Id, attempt,
        Digest: digest, Shop: shop, Level: kind == PrivateControlKind.ShopOffered ? level : -1);

    public bool Accept(Guid sender, PrivateControlPacket packet)
    {
        if (Conflict || !members.Contains(sender) || packet.Room != room.Id || packet.Encounter != room.Encounter ||
            packet.Action != attempt || packet.Digest != digest)
            return false;
        switch (packet.Kind)
        {
            case PrivateControlKind.ShopOffered when sender == owner && packet.Level == level && !string.IsNullOrWhiteSpace(packet.Shop) &&
                (expectedAsset is null || packet.Shop == expectedAsset):
                if (Offer.HasValue && Offer != packet)
                    Conflict = true;
                else
                    Offer = packet;
                return !Conflict;
            case PrivateControlKind.ShopReady:
                ready.Add(sender);
                return true;
            case PrivateControlKind.ShopTravel when sender == owner:
                Travel = true;
                return true;
            case PrivateControlKind.ShopLoaded when ready.Contains(sender):
                loaded.Add(sender);
                return true;
            default:
                return false;
        }
    }
}
