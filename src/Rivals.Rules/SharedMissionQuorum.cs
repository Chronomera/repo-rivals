namespace Rivals.Rules;

public sealed class SharedMissionQuorum
{
    private readonly PrivateRoom room;
    private readonly HashSet<Guid> members;
    private readonly string mission;
    private readonly HashSet<Guid> loaded = new();
    private readonly Dictionary<Guid, string> bound = new();
    private readonly HashSet<Guid> rollbackReady = new();
    private Guid authority;
    private string? releaseDigest;
    private bool refused;
    private bool rollbackStarted;
    private bool layoutConflict;

    public SharedMissionQuorum(PrivateRoom room, StockMissionSpec spec, IEnumerable<Guid> members)
    {
        this.room = room;
        this.members = members.ToHashSet();
        if (!spec.Valid || this.members.Count != room.Seats || this.members.Contains(Guid.Empty))
            throw new ArgumentException("The shared mission requires the agreed room and participant roster.");
        mission = spec.Digest(room);
    }

    public PrivateRoom Room => room;
    public Guid Authority => authority;
    public bool ScenesLoaded => loaded.SetEquals(members);
    public bool TruckReady => ScenesLoaded && !layoutConflict && bound.Count == members.Count;
    public bool NeedsRollback => releaseDigest is null && (refused || layoutConflict);
    public bool RollingBack { get; private set; }
    public bool CanStartRollback => RollingBack && rollbackReady.SetEquals(members);
    public bool RollbackReleased => RollingBack && rollbackStarted;
    public bool ReleaseChosen => releaseDigest is not null;
    public bool Released => releaseDigest is { } digest && TruckReady && bound.Values.First() == digest;
    public PrivateControlPacket LoadedPacket => new(PrivateControlKind.MissionLoaded, room.Encounter, room.Id, room.Id, Digest: mission);
    public PrivateControlPacket BoundPacket(string layout) => new(PrivateControlKind.MissionTruckReady, room.Encounter, room.Id, room.Id, Digest: layout);

    public bool BindAuthority(Guid master)
    {
        if (!members.Contains(master) || authority != Guid.Empty && authority != master)
            return false;
        authority = master;
        return true;
    }

    public bool MatchesRoster(IEnumerable<Guid> present) => members.SetEquals(present);
    public bool HasRollbackReceipt(Guid member) => rollbackReady.Contains(member);

    public PrivateControlPacket? Packet(Guid sender, PrivateControlKind kind)
    {
        if (!members.Contains(sender))
            return null;
        return kind switch
        {
            PrivateControlKind.MissionRefused when !ReleaseChosen && !RollingBack => Message(kind, mission),
            PrivateControlKind.MissionReleased when sender == authority && !RollingBack && !ReleaseChosen && !NeedsRollback && TruckReady =>
                Message(kind, bound.Values.First()),
            PrivateControlKind.MissionRollback when sender == authority && NeedsRollback && !RollingBack => Message(kind, mission),
            PrivateControlKind.MissionRollbackReady when RollingBack => Message(kind, mission),
            PrivateControlKind.MissionRollbackStart when sender == authority && CanStartRollback && !RollbackReleased => Message(kind, mission),
            _ => null
        };
    }

    public bool Accept(Guid member, PrivateControlPacket packet)
    {
        if (!members.Contains(member) || packet.Encounter != room.Encounter || packet.Room != room.Id || packet.Action != room.Id)
            return false;
        switch (packet.Kind)
        {
            case PrivateControlKind.MissionLoaded when !RollingBack && packet.Digest == mission:
                loaded.Add(member);
                return true;
            case PrivateControlKind.MissionTruckReady when !RollingBack && new RunSaveStamp(packet.Digest, packet.Digest).Valid:
                if (releaseDigest is not null && releaseDigest != packet.Digest)
                    return false;
                if (bound.TryGetValue(member, out var existing))
                {
                    layoutConflict |= existing != packet.Digest;
                    return existing == packet.Digest;
                }
                layoutConflict |= bound.Count > 0 && bound.Values.First() != packet.Digest;
                bound.Add(member, packet.Digest);
                return true;
            case PrivateControlKind.MissionRefused when !RollingBack && !ReleaseChosen && packet.Digest == mission:
                refused = true;
                return true;
            case PrivateControlKind.MissionReleased when !RollingBack && member == authority &&
                new RunSaveStamp(packet.Digest, packet.Digest).Valid:
                releaseDigest ??= packet.Digest;
                return releaseDigest == packet.Digest;
            case PrivateControlKind.MissionRollback when !ReleaseChosen && member == authority && packet.Digest == mission:
                RollingBack = true;
                return true;
            case PrivateControlKind.MissionRollbackReady when !ReleaseChosen && packet.Digest == mission:
                // A receipt from a different sender can arrive before the authority's decision.
                rollbackReady.Add(member);
                return true;
            case PrivateControlKind.MissionRollbackStart when RollingBack && member == authority && packet.Digest == mission:
                rollbackStarted = true;
                return true;
            default:
                return false;
        }
    }

    private PrivateControlPacket Message(PrivateControlKind kind, string digest) =>
        new(kind, room.Encounter, room.Id, room.Id, Digest: digest);
}
