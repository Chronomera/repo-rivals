namespace Rivals.Rules;

// Photon event ordering is not a correctness dependency. The replica buffers only this
// attempt, and applies death proofs after the matching native objects have reconciled.
public sealed class TruckDepartureReplica
{
    private readonly SortedDictionary<int, TruckDeparturePacket> queued = new();
    private readonly Dictionary<int, byte[]> received = new();
    internal EncounterRoster Roster { get; }
    public Departure Departure { get; }
    public IReadOnlyList<StowawayObjects> Captured { get; private set; } = Array.Empty<StowawayObjects>();
    public bool Conflict { get; private set; }

    public TruckDepartureReplica(EncounterRoster roster, DepartureKey key, int epoch)
    {
        Roster = roster;
        Departure = Departure.CreateReplica(roster, key, epoch);
    }

    public bool Receive(TruckDeparturePacket packet)
    {
        if (Conflict || packet.Key != Departure.Key || packet.Epoch != Departure.Epoch || packet.ToEvent() is null)
            return false;
        var bytes = packet.Encode();
        if (received.TryGetValue(packet.Sequence, out var previous))
        {
            Conflict = !previous.SequenceEqual(bytes);
            return !Conflict;
        }

        received.Add(packet.Sequence, bytes);
        queued.Add(packet.Sequence, packet);
        return true;
    }

    public int Reconcile(Func<IReadOnlyList<StowawayObjects>, bool> onSealed, Func<StowawayObjects, DeathEvidence, bool> observeDeath)
    {
        while (!Conflict && queued.TryGetValue(Departure.Sequence + 1, out var packet))
        {
            if (packet.Kind == TruckPacketKind.Latch)
            {
                if (Departure.Phase != DeparturePhase.Closing || packet.Sequence != 1 || packet.Stowaways.Any(s =>
                    Roster.CrewOf(s.Life.Member) == Guid.Empty || Roster.CrewOf(s.Life.Member) == Roster.OwnerOf(packet.Key.Truck)))
                {
                    Conflict = true;
                    break;
                }
                if (!onSealed(packet.Stowaways))
                    break;
            }
            if (packet.Death is { } proof)
            {
                var occupant = Captured.SingleOrDefault(s => s.Life == proof.Life);
                if (occupant is null || !Departure.Pending.Contains(proof.Life))
                {
                    Conflict = true;
                    break;
                }
                if (!observeDeath(occupant, proof))
                    break;
            }

            if (Departure.Apply(packet.ToEvent()!) != ApplyResult.Applied)
            {
                Conflict = true;
                break;
            }
            if (packet.Kind == TruckPacketKind.Latch)
                Captured = packet.Stowaways;
            queued.Remove(packet.Sequence);
        }
        return Departure.Sequence;
    }
}
