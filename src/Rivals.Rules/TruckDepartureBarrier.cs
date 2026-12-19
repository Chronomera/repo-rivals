namespace Rivals.Rules;

public readonly record struct TruckClosure(bool MotorAtClosedPose, bool SolidPortal, bool EntryBlocked)
{
    public bool Sealed => MotorAtClosedPose && SolidPortal && EntryBlocked;

    public static TruckInterior? InteriorAtDoor(TruckInterior room, TruckInterior slab)
    {
        if (!room.Valid || !slab.Valid)
            return null;

        var width = room.MaxX - room.MinX;
        var height = room.MaxY - room.MinY;
        var depth = room.MaxZ - room.MinZ;
        if (slab.MinZ <= room.MinZ || slab.MinZ > room.MaxZ || slab.MaxZ < room.MaxZ - depth * 0.06f ||
            slab.MinX > room.MinX + width * 0.08f || slab.MaxX < room.MaxX - width * 0.08f ||
            slab.MinY > room.MinY + height * 0.08f || slab.MaxY < room.MaxY - height * 0.08f)
            return null;

        return room with { MaxZ = slab.MinZ };
    }
}

// Object handles are valid only in the bound encounter and must resolve to their original
// world objects. A view number on its own is not sufficient evidence of a recovered item.
public sealed class StowawayObjects(Life life, int avatar, int head, IEnumerable<int> drops)
{
    public Life Life { get; } = life;
    public int Avatar { get; } = avatar;
    public int Head { get; } = head;
    public IReadOnlyList<int> Drops { get; } = Array.AsReadOnly(drops.OrderBy(id => id).ToArray());
    public bool Valid => Avatar > 0 && Head > 0 && Avatar != Head && Drops.Count <= 16 &&
        Drops.All(id => id > 0 && id != Avatar && id != Head) && Drops.Distinct().Count() == Drops.Count;
}

public readonly record struct StowawayObservation(Life Life, int Avatar, bool DeathCompleted, int Head,
    bool HeadRecoverable, IReadOnlyList<int> ConfirmedDrops);

public sealed class TruckDepartureBarrier
{
    private readonly DepartureAuthority authority;
    private readonly HashSet<Guid> witnesses;
    private readonly Dictionary<Guid, int> observed = new();
    private readonly Dictionary<Life, StowawayObjects> captured = new();
    private readonly HashSet<Life> verifiedInventory = new();
    private readonly HashSet<Life> verifiedDeaths = new();
    private bool sampledClosure;
    private int published;

    public TruckDepartureBarrier(DepartureAuthority authority, Departure departure, IEnumerable<Guid> witnesses)
    {
        this.authority = authority;
        Departure = departure;
        this.witnesses = witnesses.ToHashSet();
        if (!ReferenceEquals(authority.Find(departure.Key), departure) || departure.Epoch != authority.Epoch ||
            this.witnesses.Count == 0 || this.witnesses.Any(member => authority.Roster.CrewOf(member) == Guid.Empty))
            throw new ArgumentException("Invalid truck departure authority or witness roster.");
    }

    public Departure Departure { get; }
    public string? Failure { get; private set; }
    public IReadOnlyCollection<StowawayObjects> Captured => captured.Values;
    public int Published => published;
    public bool ExecutionPublished { get; private set; }

    // The first physically sealed frame is the only occupancy sample. An incomplete
    // frame aborts the attempt rather than re-sampling after bodies can change.
    public bool ObserveClosure(TruckClosure closure, TruckInterior interior, IEnumerable<Body>? bodies,
        Func<Life, StowawayObjects?> readObjects)
    {
        if (sampledClosure || !closure.Sealed || Departure.Phase != DeparturePhase.Closing)
            return false;

        sampledClosure = true;
        var sample = bodies?.ToArray();
        if (sample is null || !interior.Valid)
            return RejectClosure("closure_occupancy_unresolved");

        var owner = authority.Roster.OwnerOf(Departure.Key.Truck);
        foreach (var body in sample.Where(body => body.State == LifeState.Alive &&
            authority.Roster.CrewOf(body.Life.Member) != owner && interior.Contains(body)))
        {
            if (readObjects(body.Life) is not { Valid: true } objects || objects.Life != body.Life || !captured.TryAdd(body.Life, objects))
                return RejectClosure("closure_inventory_unresolved");
        }

        if (authority.Latch(Departure, true, true, interior, sample) is null)
            return RejectClosure("closure_occupancy_unresolved");
        return true;
    }

    public bool Confirm(StowawayObservation observation, Guid headIdentity)
    {
        if (!ExecutionPublished || !verifiedInventory.Contains(observation.Life) || !captured.TryGetValue(observation.Life, out var expected) ||
            observation.Avatar != expected.Avatar ||
            !observation.DeathCompleted || !observation.HeadRecoverable || observation.Head != expected.Head ||
            observation.ConfirmedDrops.Count != expected.Drops.Count ||
            !expected.Drops.ToHashSet().SetEquals(observation.ConfirmedDrops) || headIdentity == Guid.Empty)
            return false;

        if (!authority.Confirm(new DeathEvidence(observation.Life, true, true, headIdentity), Departure.Epoch))
            return false;
        verifiedDeaths.Add(observation.Life);
        return true;
    }

    public bool RecordOwnerInventory(Guid sender, StowawayObjects receipt)
    {
        if (published < 1 || Departure.Phase != DeparturePhase.Sealed || sender != receipt.Life.Member ||
            !captured.TryGetValue(receipt.Life, out var expected) || expected.Avatar != receipt.Avatar ||
            expected.Head != receipt.Head || !expected.Drops.SequenceEqual(receipt.Drops))
            return false;
        verifiedInventory.Add(receipt.Life);
        return true;
    }

    public bool ReadyToExecute => !ExecutionPublished && Departure.Phase == DeparturePhase.Sealed && published >= 1 &&
        captured.Count != 0 && captured.Keys.All(verifiedInventory.Contains) && AllWitnessesReached(1);

    public bool MarkExecutionPublished()
    {
        if (!ReadyToExecute)
            return false;
        ExecutionPublished = true;
        return true;
    }

    public bool MarkPublished(int sequence)
    {
        if (sequence != published + 1 || sequence > Departure.Sequence)
            return false;
        published = sequence;
        return true;
    }

    public bool Acknowledge(Guid member, int epoch, int sequence)
    {
        if (epoch != Departure.Epoch || !witnesses.Contains(member) || sequence < 1 || sequence > published)
            return false;
        observed[member] = observed.TryGetValue(member, out var prior) ? Math.Max(prior, sequence) : sequence;
        return true;
    }

    public bool TryEnterTransition()
    {
        return Departure.Phase == DeparturePhase.Sealed && Departure.Pending.Count == 0 && verifiedDeaths.Count == captured.Count &&
            published == Departure.Sequence && AllWitnessesReached(published) &&
            authority.StartTransition(Departure) is not null;
    }

    public bool ReadyForHandoff => Departure.Phase == DeparturePhase.Transition && verifiedDeaths.Count == captured.Count && published == Departure.Sequence &&
        AllWitnessesReached(published);

    private bool AllWitnessesReached(int sequence) => witnesses.All(witness => observed.TryGetValue(witness, out var seen) && seen >= sequence);

    public bool Abort(string reason)
    {
        if (authority.Abort(Departure) is null)
            return false;
        Failure = reason;
        return true;
    }

    private bool RejectClosure(string reason)
    {
        Abort(reason);
        return false;
    }
}
