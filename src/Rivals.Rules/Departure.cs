namespace Rivals.Rules;

public enum LifeState { Unknown, Alive, Dead }
public enum DeparturePhase { Closing, Sealed, Transition, Aborted }
public enum DepartureEventKind { Latched, DeathConfirmed, Transition, Aborted, CrewLoss }
public enum ApplyResult { Applied, AlreadyApplied, Gap, Rejected }

public readonly record struct Life(Guid Member, int Revision);
public readonly record struct Body(Life Life, LifeState State, float X, float Y, float Z);

// Positions are the locally transformed center of the authoritative body, in truck coordinates.
// Minimum faces are inclusive and maximum faces are exclusive. The adapter must put the
// doorway on a maximum face. Camera, limbs, heads and held objects contribute no samples.
public readonly record struct TruckInterior(float MinX, float MinY, float MinZ, float MaxX, float MaxY, float MaxZ)
{
    public bool Valid => Finite(MinX) && Finite(MinY) && Finite(MinZ) && Finite(MaxX) && Finite(MaxY) && Finite(MaxZ) &&
        MinX < MaxX && MinY < MaxY && MinZ < MaxZ;

    public bool Contains(Body body) => body.X >= MinX && body.X < MaxX && body.Y >= MinY && body.Y < MaxY && body.Z >= MinZ && body.Z < MaxZ;

    internal static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}

public sealed class EncounterRoster
{
    private readonly Dictionary<Guid, Guid> crewByMember;
    private readonly Dictionary<Guid, Guid> crewByTruck;

    public EncounterRoster(Guid encounter, IEnumerable<(Guid Member, Guid Crew)> members, IEnumerable<(Guid Truck, Guid Crew)> trucks)
        : this(encounter, members, trucks, allowOneCrew: false) { }

    private EncounterRoster(Guid encounter, IEnumerable<(Guid Member, Guid Crew)> members, IEnumerable<(Guid Truck, Guid Crew)> trucks,
        bool allowOneCrew)
    {
        Id = encounter != Guid.Empty ? encounter : throw new ArgumentException("Encounter ID is required.", nameof(encounter));
        crewByMember = members.ToDictionary(pair => pair.Member, pair => pair.Crew);
        crewByTruck = trucks.ToDictionary(pair => pair.Truck, pair => pair.Crew);

        var crews = new HashSet<Guid>(crewByMember.Values);
        if (crews.Count < (allowOneCrew ? 1 : 2) || crews.Count > 4 || crews.Contains(Guid.Empty) || crewByMember.ContainsKey(Guid.Empty) ||
            crewByTruck.ContainsKey(Guid.Empty) || crewByTruck.Count != crews.Count || !crews.SetEquals(crewByTruck.Values))
            throw new ArgumentException("An encounter needs two to four crews with one assigned truck each.");
    }

    public Guid Id { get; }
    public int MemberCount => crewByMember.Count;
    public Guid CrewOf(Guid member) => crewByMember.TryGetValue(member, out var crew) ? crew : Guid.Empty;
    public Guid OwnerOf(Guid truck) => crewByTruck.TryGetValue(truck, out var crew) ? crew : Guid.Empty;
    public IEnumerable<Guid> CrewMembers(Guid crew) => crewByMember.Where(pair => pair.Value == crew).Select(pair => pair.Key).OrderBy(member => member);
    public EncounterRoster RemainingCrew(Guid crew) => new(Id, CrewMembers(crew).Select(member => (member, crew)),
        crewByTruck.Where(pair => pair.Value == crew).Select(pair => (pair.Key, pair.Value)), allowOneCrew: true);
    public EncounterRoster RemainingAfter(DepartureHandoff plan)
    {
        var remaining = crewByMember.Where(pair => !plan.CanDepart(pair.Key)).ToArray();
        var crews = remaining.Select(pair => pair.Value).ToHashSet();
        return new EncounterRoster(Id, remaining.Select(pair => (pair.Key, pair.Value)),
            crewByTruck.Where(pair => crews.Contains(pair.Value)).Select(pair => (pair.Key, pair.Value)), allowOneCrew: true);
    }
}

public readonly record struct DepartureKey(Guid Encounter, Guid Truck, Guid Attempt);

// Produced by the game adapter after verifying the actual death, all world drops and the
// death head. An ownership callback or local animation is insufficient evidence.
public readonly record struct DeathEvidence(Life Life, bool DeathResolved, bool InventoryResolved, Guid RecoverableHead)
{
    public bool Complete => DeathResolved && InventoryResolved && RecoverableHead != Guid.Empty;
}

public sealed class DepartureEvent
{
    public DepartureEvent(DepartureKey key, int epoch, int sequence, DepartureEventKind kind,
        IEnumerable<Life>? captured = null, DeathEvidence? death = null)
    {
        Key = key;
        Epoch = epoch;
        Sequence = sequence;
        Kind = kind;
        Captured = Array.AsReadOnly((captured ?? Array.Empty<Life>()).ToArray());
        Death = death;
    }

    public DepartureKey Key { get; }
    public int Epoch { get; }
    public int Sequence { get; }
    public DepartureEventKind Kind { get; }
    public IReadOnlyList<Life> Captured { get; }
    public DeathEvidence? Death { get; }

    internal bool SameAs(DepartureEvent other) => Key == other.Key && Epoch == other.Epoch && Sequence == other.Sequence &&
        Kind == other.Kind && Captured.SequenceEqual(other.Captured) && Death == other.Death;
}

// Used by both the authority and clients. A client must retain or request a gapped event
// from its authenticated encounter stream, then reapply it in order.
public sealed class Departure
{
    private readonly EncounterRoster roster;
    private readonly Guid owner;
    private readonly bool replica;
    private readonly List<DepartureEvent> events = new();
    private readonly HashSet<Life> pending = new();
    private readonly HashSet<Life> captured = new();

    internal Departure(EncounterRoster roster, DepartureKey key, int epoch, bool replica = false)
    {
        this.roster = roster;
        this.replica = replica;
        owner = roster.OwnerOf(key.Truck);
        Key = key;
        Epoch = epoch;
    }

    public DepartureKey Key { get; }
    public int Epoch { get; private set; }
    public int Sequence => events.Count;
    public DeparturePhase Phase { get; private set; }
    public bool CrewLost => events.Count == 1 && events[0].Kind == DepartureEventKind.CrewLoss;
    public IReadOnlyList<DepartureEvent> Events => events.AsReadOnly();
    public IReadOnlyList<Life> Pending => pending.OrderBy(life => life.Member).ToArray();
    public IEnumerable<Guid> TravelRoster => roster.CrewMembers(owner);
    public bool CanApplyLeftBehind(Guid member) => Phase is DeparturePhase.Closing or DeparturePhase.Sealed && roster.CrewOf(member) == owner;
    public bool BlocksRevive(Life life, bool insideSealedVolume) => insideSealedVolume && captured.Contains(life);

    public static Departure CreateReplica(EncounterRoster roster, DepartureKey key, int epoch)
    {
        if (key.Encounter != roster.Id || key.Attempt == Guid.Empty || roster.OwnerOf(key.Truck) == Guid.Empty || epoch <= 0)
            throw new ArgumentException("Invalid departure stream.");

        return new Departure(roster, key, epoch, replica: true);
    }

    internal DepartureEvent? Latch(bool fullyClosed, bool entrySealed, TruckInterior interior, IEnumerable<Body> bodies)
    {
        if (Phase != DeparturePhase.Closing || !fullyClosed || !entrySealed || !interior.Valid)
            return null;

        var samples = bodies.ToArray();
        if (samples.Length != roster.MemberCount || samples.Select(body => body.Life.Member).Distinct().Count() != samples.Length ||
            samples.Any(body => roster.CrewOf(body.Life.Member) == Guid.Empty || body.Life.Revision < 0 ||
                body.State is not (LifeState.Alive or LifeState.Dead) || (body.State == LifeState.Alive &&
                (!TruckInterior.Finite(body.X) || !TruckInterior.Finite(body.Y) || !TruckInterior.Finite(body.Z)))))
            return null;

        var stowaways = samples.Where(body => body.State == LifeState.Alive && roster.CrewOf(body.Life.Member) != owner && interior.Contains(body))
            .Select(body => body.Life).OrderBy(life => life.Member).ToArray();
        return Emit(DepartureEventKind.Latched, stowaways);
    }

    public ApplyResult Apply(DepartureEvent next) => replica ? ApplyCore(next) : ApplyResult.Rejected;

    private ApplyResult ApplyCore(DepartureEvent next)
    {
        if (next.Key != Key || next.Sequence <= 0)
            return ApplyResult.Rejected;
        if (next.Sequence <= Sequence)
            return events[next.Sequence - 1].SameAs(next) ? ApplyResult.AlreadyApplied : ApplyResult.Rejected;
        if (next.Epoch != Epoch)
            return ApplyResult.Rejected;
        if (next.Sequence != Sequence + 1)
            return ApplyResult.Gap;
        if (Phase is DeparturePhase.Transition or DeparturePhase.Aborted ||
            (next.Kind != DepartureEventKind.Latched && next.Captured.Count != 0) ||
            (next.Kind != DepartureEventKind.DeathConfirmed && next.Death.HasValue))
            return ApplyResult.Rejected;

        switch (next.Kind)
        {
            case DepartureEventKind.Latched when Phase == DeparturePhase.Closing &&
                next.Captured.Select(life => life.Member).Distinct().Count() == next.Captured.Count &&
                next.Captured.All(life => life.Revision >= 0 && roster.CrewOf(life.Member) is var crew && crew != Guid.Empty && crew != owner):
                captured.UnionWith(next.Captured);
                pending.UnionWith(captured);
                Phase = DeparturePhase.Sealed;
                break;
            case DepartureEventKind.DeathConfirmed when Phase == DeparturePhase.Sealed && next.Death is { Complete: true } proof && pending.Remove(proof.Life):
                break;
            case DepartureEventKind.Transition when Phase == DeparturePhase.Sealed && pending.Count == 0:
            case DepartureEventKind.CrewLoss when Phase == DeparturePhase.Closing && Sequence == 0:
                Phase = DeparturePhase.Transition;
                break;
            case DepartureEventKind.Aborted:
                Phase = DeparturePhase.Aborted;
                break;
            default:
                return ApplyResult.Rejected;
        }

        events.Add(next);
        return ApplyResult.Applied;
    }

    internal DepartureEvent? Emit(DepartureEventKind kind, IEnumerable<Life>? occupants = null, DeathEvidence? proof = null)
    {
        var next = new DepartureEvent(Key, Epoch, Sequence + 1, kind, occupants, proof);
        return ApplyCore(next) == ApplyResult.Applied ? next : null;
    }

    public bool ResumeReplicaAtVerifiedCheckpoint(int nextEpoch, int agreedSequence)
    {
        if (!replica || nextEpoch != (long)Epoch + 1 || agreedSequence != Sequence)
            return false;

        ResumeAt(nextEpoch);
        return true;
    }

    // Call only after the migration adapter verifies a shared checkpoint and fences the previous host.
    internal void ResumeAt(int nextEpoch) => Epoch = nextEpoch;

    internal static Departure Restore(EncounterRoster roster, DepartureKey key, int epoch, IReadOnlyList<DepartureEvent> history)
    {
        var departure = new Departure(roster, key, epoch);
        foreach (var next in history)
        {
            departure.Epoch = next.Epoch;
            if (departure.ApplyCore(next) != ApplyResult.Applied)
                throw new InvalidOperationException("The verified departure history could not be replayed.");
        }

        departure.ResumeAt(epoch);
        return departure;
    }
}

public sealed class DepartureAuthority(EncounterRoster roster, int epoch = 1)
{
    private readonly Dictionary<Guid, Departure> attempts = new();
    private readonly Dictionary<Guid, Departure> truckAttempts = new();
    private readonly HashSet<Life> dispatched = new();
    private readonly Dictionary<Life, DeathEvidence> confirmed = new();

    public int Epoch { get; private set; } = epoch > 0 ? epoch : throw new ArgumentOutOfRangeException(nameof(epoch));
    internal EncounterRoster Roster { get; } = roster;
    public bool UsesRoster(EncounterRoster expected) => ReferenceEquals(Roster, expected);

    public Departure? Request(Guid member, Guid truck, Guid attempt, bool crewReady)
    {
        var owner = Roster.OwnerOf(truck);
        if (!crewReady || owner == Guid.Empty || owner != Roster.CrewOf(member) || attempt == Guid.Empty ||
            attempts.ContainsKey(attempt) || (truckAttempts.TryGetValue(truck, out var previous) && previous.Phase != DeparturePhase.Aborted))
            return null;

        var departure = new Departure(Roster, new DepartureKey(Roster.Id, truck, attempt), Epoch);
        attempts.Add(attempt, departure);
        truckAttempts[truck] = departure;
        return departure;
    }

    public DepartureEvent? Latch(Departure departure, bool fullyClosed, bool entrySealed, TruckInterior bounds, IEnumerable<Body> bodies)
    {
        if (!Owns(departure))
            return null;

        var latch = departure.Latch(fullyClosed, entrySealed, bounds, bodies);
        if (latch is null)
            return null;

        foreach (var life in departure.Pending)
        {
            if (confirmed.TryGetValue(life, out var proof))
                departure.Emit(DepartureEventKind.DeathConfirmed, proof: proof);
        }
        return latch;
    }

    public bool ClaimSelfDestruct(Departure departure, Life life) =>
        Owns(departure) && departure.Phase == DeparturePhase.Sealed && departure.Pending.Contains(life) && dispatched.Add(life);

    public bool Confirm(DeathEvidence proof, int fromEpoch)
    {
        if (fromEpoch != Epoch || !proof.Complete)
            return false;
        if (confirmed.TryGetValue(proof.Life, out var previous))
            return previous == proof;

        var affected = attempts.Values.Where(departure => departure.Phase == DeparturePhase.Sealed && departure.Pending.Contains(proof.Life)).ToArray();
        if (affected.Length == 0 && !dispatched.Contains(proof.Life))
            return false;

        confirmed.Add(proof.Life, proof);
        foreach (var departure in affected)
            departure.Emit(DepartureEventKind.DeathConfirmed, proof: proof);
        return true;
    }

    public DepartureEvent? StartTransition(Departure departure) => Owns(departure) ? departure.Emit(DepartureEventKind.Transition) : null;
    public Departure? ResolveCrewLoss(Guid member, Guid truck, Guid attempt, IEnumerable<Body> evidence)
    {
        var crew = Roster.OwnerOf(truck);
        var bodies = evidence.ToArray();
        var dead = bodies.Select(body => body.Life.Member).ToHashSet();
        if (crew == Guid.Empty || crew != Roster.CrewOf(member) || dead.Count != bodies.Length ||
            !dead.SetEquals(Roster.CrewMembers(crew)) || !CrewRescue.FullyDowned(bodies.Select(body => body.State)) ||
            Request(member, truck, attempt, crewReady: true) is not { } departure)
            return null;
        return departure.Emit(DepartureEventKind.CrewLoss) is not null ? departure : null;
    }
    public DepartureEvent? Abort(Departure departure) => Owns(departure) ? departure.Emit(DepartureEventKind.Aborted) : null;

    public Departure? Find(DepartureKey key) => attempts.TryGetValue(key.Attempt, out var departure) && departure.Key == key ? departure : null;

    // A participant can stage the same handoff after it has applied the authenticated
    // truck stream through transition and independently seen the native death evidence.
    public Departure? AdoptReconciledTruck(TruckDepartureReplica replica)
    {
        var source = replica.Departure;
        if (!UsesRoster(replica.Roster) || replica.Conflict || source.Epoch != Epoch || source.Phase != DeparturePhase.Transition ||
            attempts.ContainsKey(source.Key.Attempt) ||
            (truckAttempts.TryGetValue(source.Key.Truck, out var prior) && prior.Phase != DeparturePhase.Aborted))
            return null;

        var proofs = source.Events.Where(entry => entry.Death.HasValue).Select(entry => entry.Death!.Value).ToArray();
        if (proofs.Any(proof => confirmed.TryGetValue(proof.Life, out var existing) && existing != proof))
            return null;

        var departure = Departure.Restore(Roster, source.Key, Epoch, source.Events);
        attempts.Add(departure.Key.Attempt, departure);
        truckAttempts[departure.Key.Truck] = departure;
        foreach (var proof in proofs)
        {
            confirmed[proof.Life] = proof;
            dispatched.Add(proof.Life);
        }
        return departure;
    }

    public Checkpoint Capture() => new(Roster, Epoch, attempts.Values.Select(departure =>
        new AttemptHistory(departure.Key, departure.Events.ToArray(), ReferenceEquals(truckAttempts[departure.Key.Truck], departure))).ToArray(),
        dispatched.ToArray(), confirmed.Values.ToArray());

    // The handoff adapter must establish the agreed checkpoint and fence the previous authority
    // before calling this. The same life remains the command key across epochs.
    public static DepartureAuthority? RestoreVerifiedCheckpoint(Checkpoint checkpoint, int newEpoch)
    {
        if (newEpoch != (long)checkpoint.Epoch + 1)
            return null;

        var authority = new DepartureAuthority(checkpoint.Roster, newEpoch);
        foreach (var history in checkpoint.Attempts)
        {
            var departure = Departure.Restore(checkpoint.Roster, history.Key, newEpoch, history.Events);
            authority.attempts.Add(departure.Key.Attempt, departure);
            if (history.LatestForTruck)
                authority.truckAttempts.Add(departure.Key.Truck, departure);
        }

        authority.dispatched.UnionWith(checkpoint.Dispatched);
        foreach (var proof in checkpoint.Confirmed)
            authority.confirmed.Add(proof.Life, proof);
        return authority;
    }

    private bool Owns(Departure departure) => attempts.TryGetValue(departure.Key.Attempt, out var stored) && ReferenceEquals(departure, stored);

    internal readonly record struct AttemptHistory(DepartureKey Key, DepartureEvent[] Events, bool LatestForTruck);

    public sealed class Checkpoint
    {
        internal Checkpoint(EncounterRoster roster, int epoch, AttemptHistory[] attempts, Life[] dispatched, DeathEvidence[] confirmed)
        {
            Roster = roster;
            Epoch = epoch;
            Attempts = attempts;
            Dispatched = dispatched;
            Confirmed = confirmed;
        }

        internal EncounterRoster Roster { get; }
        public int Epoch { get; }
        internal AttemptHistory[] Attempts { get; }
        internal Life[] Dispatched { get; }
        internal DeathEvidence[] Confirmed { get; }
    }
}
