using Rivals.Rules;

internal static class TruckChecks
{
    public static void PhysicalLatch()
    {
        // Converted to the stock room volume's unit coordinates from the installed
        // mission prefab. The room trigger extends past the real solid inward face.
        var room = new TruckInterior(0, 0, 0, 1, 1, 1);
        var slab = new TruckInterior(0.0345f, 0.0216f, 0.9826f, 0.9653f, 0.940f, 1.0008f);
        var bounds = TruckClosure.InteriorAtDoor(room, slab) ?? throw new InvalidOperationException("Stock slab rejected.");
        Check(bounds.MaxZ == slab.MinZ && bounds.Contains(new Body(default, LifeState.Alive, 0.5f, 0.5f, 0.9825f)) &&
            !bounds.Contains(new Body(default, LifeState.Alive, 0.5f, 0.5f, slab.MinZ)), "The real threshold changed.");
        Check(TruckClosure.InteriorAtDoor(room, slab with { MinY = 0.52f, MaxY = 1.44f }) is null &&
            TruckClosure.InteriorAtDoor(room, slab with { MinX = 0.2f }) is null &&
            TruckClosure.InteriorAtDoor(room, slab with { MinZ = 0.73f, MaxZ = 0.75f }) is null,
            "A raised, narrow or misplaced blocker passed the portal check.");

        var f = new Fixture();
        var departure = f.RequestA();
        var bodies = f.Bodies();
        var victim = new StowawayObjects(bodies[1].Life, 101, 4001, [4002, 4003]);
        var barrier = new TruckDepartureBarrier(f.Authority, departure, bodies.Select(body => body.Life.Member));
        var calls = 0;
        StowawayObjects Read(Life life)
        {
            Check(victim.Life == life, "Captured a non-stowaway.");
            calls++;
            return victim;
        }
        foreach (var partial in new[] { new TruckClosure(false, true, true), new TruckClosure(true, false, true), new TruckClosure(true, true, false) })
            Check(!barrier.ObserveClosure(partial, f.Interior, bodies, Read) && calls == 0, "Partial closure sampled occupancy.");
        var sealedDoor = new TruckClosure(true, true, true);
        Check(barrier.ObserveClosure(sealedDoor, f.Interior, bodies, Read) && calls == 1, "First sealed frame was skipped.");
        bodies[1] = bodies[1] with { Z = 6 };
        Check(!barrier.ObserveClosure(sealedDoor, f.Interior, bodies, Read) && calls == 1 &&
            departure.Pending.SequenceEqual([victim.Life]), "Later movement changed who was caught.");

        var unknown = new Fixture();
        var next = new TruckDepartureBarrier(unknown.Authority, unknown.RequestA(), unknown.Bodies().Select(body => body.Life.Member));
        Check(!next.ObserveClosure(sealedDoor, unknown.Interior, null, _ => null) &&
            !next.ObserveClosure(sealedDoor, unknown.Interior, unknown.Bodies(), _ => null) &&
            next.Departure.Phase == DeparturePhase.Aborted && next.Failure == "closure_occupancy_unresolved",
            "An ambiguous sealed frame allowed a later sample or transition.");
    }

    public static void DeathAndWitnesses()
    {
        var f = new Fixture();
        var departure = f.RequestA();
        var bodies = f.Bodies();
        var witnesses = bodies.Select(body => body.Life.Member).ToArray();
        var life = bodies[1].Life;
        var victim = new StowawayObjects(life, 201, 590, [500, 501]);
        var barrier = new TruckDepartureBarrier(f.Authority, departure, witnesses);
        var observed = new StowawayObservation(life, victim.Avatar, true, victim.Head, true, victim.Drops);
        var head = Guid.NewGuid();

        Check(barrier.ObserveClosure(new TruckClosure(true, true, true), f.Interior, bodies, _ => victim), "No authorized latch.");
        Check(!barrier.RecordOwnerInventory(f.B1, victim) && !barrier.Acknowledge(f.A, 1, 1) &&
            !barrier.MarkPublished(2) && barrier.MarkPublished(1), "Unpublished latch accepted a receipt or acknowledgement.");
        Check(!barrier.Confirm(observed, head) && !barrier.RecordOwnerInventory(f.B2, victim) &&
            !barrier.RecordOwnerInventory(f.B1, new StowawayObjects(life, victim.Avatar, victim.Head, [500])) &&
            barrier.RecordOwnerInventory(f.B1, victim) && barrier.RecordOwnerInventory(f.B1, victim), "Owner inventory receipt fencing failed.");
        Check(!barrier.ReadyToExecute && !barrier.MarkExecutionPublished(), "Death was authorized before every peer saw the latch.");
        foreach (var member in witnesses)
            Check(barrier.Acknowledge(member, 1, 1), "Sealed-door witness was rejected.");
        Check(barrier.ReadyToExecute && !barrier.Confirm(observed, head) &&
            barrier.MarkExecutionPublished() && !barrier.MarkExecutionPublished(), "Death authorization was skipped or repeated.");
        Check(!barrier.Confirm(observed with { DeathCompleted = false }, head) &&
            !barrier.Confirm(observed with { HeadRecoverable = false }, head) &&
            !barrier.Confirm(observed with { Head = 591 }, head) &&
            !barrier.Confirm(observed with { Avatar = 202 }, head) &&
            !barrier.Confirm(observed with { Life = life with { Revision = life.Revision + 1 } }, head) &&
            !barrier.Confirm(observed with { ConfirmedDrops = [500, 500] }, head) &&
            !barrier.Confirm(observed with { ConfirmedDrops = [501, 502] }, head) &&
            !barrier.TryEnterTransition(), "Incomplete or mismatched native evidence released the barrier.");
        Check(barrier.Confirm(observed, head) && !barrier.TryEnterTransition() && barrier.MarkPublished(2), "Death publication was skipped.");
        Check(!barrier.Acknowledge(Guid.NewGuid(), 1, 2) && !barrier.Acknowledge(f.C, 2, 2), "Foreign or stale acknowledgement accepted.");
        foreach (var member in witnesses[..^1])
            Check(barrier.Acknowledge(member, 1, 2), "A live witness was rejected.");
        Check(!barrier.TryEnterTransition() && !barrier.ReadyForHandoff, "A silent peer was bypassed.");
        Check(barrier.Acknowledge(witnesses[^1], 1, 2) && barrier.TryEnterTransition() &&
            !barrier.ReadyForHandoff && barrier.MarkPublished(3), "Transition ordering failed.");
        foreach (var member in witnesses[..^1])
            Check(barrier.Acknowledge(member, 1, 3), "Transition witness was rejected.");
        Check(!barrier.ReadyForHandoff && barrier.Acknowledge(witnesses[^1], 1, 3) && barrier.ReadyForHandoff,
            "Handoff advanced before all witnesses saw transition.");
    }

    public static void ReplicaAndCodec()
    {
        var f = new Fixture();
        var departure = f.RequestA();
        var life = f.Bodies()[1].Life;
        var victim = new StowawayObjects(life, 21, 42, [43, 44]);
        var proof = new DeathEvidence(life, true, true, Guid.NewGuid());
        TruckDeparturePacket Packet(TruckPacketKind kind, int sequence) => new(departure.Key, 1, sequence, kind,
            kind is TruckPacketKind.Latch or TruckPacketKind.Inventory ? [victim] : null, kind == TruckPacketKind.Death ? proof : null);

        var latch = Packet(TruckPacketKind.Latch, 1);
        var death = Packet(TruckPacketKind.Death, 2);
        var transition = Packet(TruckPacketKind.Transition, 3);
        foreach (var message in new[] { Packet(TruckPacketKind.Start, 0), latch, death, transition, Packet(TruckPacketKind.Abort, 2),
            Packet(TruckPacketKind.Acknowledge, 3), Packet(TruckPacketKind.Inventory, 1), Packet(TruckPacketKind.Execute, 1) })
        {
            var bytes = message.Encode();
            Check(TruckDeparturePacket.Decode(bytes)?.Encode().SequenceEqual(bytes) == true, "Wire data changed.");
            for (var length = 0; length < bytes.Length; length++)
                Check(TruckDeparturePacket.Decode(bytes[..length]) is null, "Truncated packet accepted.");
            Check(TruckDeparturePacket.Decode([.. bytes, 0]) is null, "Trailing data was allowed.");
            bytes[4]++;
            Check(TruckDeparturePacket.Decode(bytes) is null, "Unsupported packet version accepted.");
        }
        Check(TruckDeparturePacket.Decode(new byte[TruckDeparturePacket.MaxBytes + 1]) is null, "Oversized packet accepted.");

        var replica = new TruckDepartureReplica(f.Roster, departure.Key, 1);
        var local = new DepartureAuthority(f.Roster);
        Check(replica.Receive(transition) && replica.Receive(death) &&
            !replica.Receive(new TruckDeparturePacket(departure.Key, 2, 1, TruckPacketKind.Latch)) &&
            replica.Reconcile(_ => true, (_, _) => true) == 0 && local.AdoptReconciledTruck(replica) is null,
            "Early transition or stale epoch advanced the replica.");
        Check(replica.Receive(latch) && replica.Receive(latch) &&
            replica.Reconcile(_ => false, (_, _) => true) == 0, "Unsealed replica applied a latch.");
        Check(replica.Reconcile(_ => true, (_, _) => false) == 1 && replica.Departure.Phase == DeparturePhase.Sealed &&
            local.AdoptReconciledTruck(replica) is null, "Replica applied death without local reconciliation.");
        Check(replica.Reconcile(_ => true, (captured, observed) => captured.Head == victim.Head && observed == proof) == 3 &&
            local.AdoptReconciledTruck(replica) is { Phase: DeparturePhase.Transition } accepted &&
            ReferenceEquals(local.Find(departure.Key), accepted), "Resolved replica could not join the handoff.");

        var conflict = new TruckDepartureReplica(f.Roster, departure.Key, 1);
        Check(conflict.Receive(latch) && !conflict.Receive(new TruckDeparturePacket(departure.Key, 1, 1, TruckPacketKind.Latch)) &&
            conflict.Conflict && conflict.Reconcile(_ => true, (_, _) => true) == 0, "A conflicting duplicate advanced the replica.");
        var wrongCrew = new TruckDepartureReplica(f.Roster, departure.Key, 1);
        var invalid = new TruckDeparturePacket(departure.Key, 1, 1, TruckPacketKind.Latch, [new StowawayObjects(new Life(f.A, 1), 20, 30, [])]);
        Check(wrongCrew.Receive(invalid) && wrongCrew.Reconcile(_ => throw new InvalidOperationException("Wrong crew reached native latch."),
            (_, _) => true) == 0 && wrongCrew.Conflict, "An owner-crew body was accepted as a stowaway.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
