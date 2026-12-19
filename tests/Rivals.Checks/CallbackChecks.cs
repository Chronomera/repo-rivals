using Rivals.Rules;

internal static class CallbackChecks
{
    public static void Codec()
    {
        var encounter = Guid.NewGuid();
        var room = Guid.NewGuid();
        var action = Guid.NewGuid();
        var save = new RunSaveStamp(new string('A', 64), new string('B', 64));
        var variants = new[]
        {
            new PrivateControlPacket(PrivateControlKind.Arrived, encounter, room, action, Digest: "TEST_01"),
            new PrivateControlPacket(PrivateControlKind.OriginSeal, encounter, room, action, Save: save),
            new PrivateControlPacket(PrivateControlKind.ReturnSeal, encounter, room, action, Save: save),
            new PrivateControlPacket(PrivateControlKind.ReopenRequest, encounter, room, action),
            new PrivateControlPacket(PrivateControlKind.CheckpointSeen, encounter, room, action, 1, save.StateDigest),
            new PrivateControlPacket(PrivateControlKind.ArmMaster, encounter, room, action, 1),
            new PrivateControlPacket(PrivateControlKind.MasterArmed, encounter, room, action, 1),
            new PrivateControlPacket(PrivateControlKind.ContinuitySeen, encounter, room, action, 2, save.StateDigest),
            new PrivateControlPacket(PrivateControlKind.ReturnRoute, encounter, room, action, Target: Guid.NewGuid()),
            new PrivateControlPacket(PrivateControlKind.ReturnRouteSeen, encounter, room, action, Target: Guid.NewGuid()),
            new PrivateControlPacket(PrivateControlKind.ParkedReturnRoute, encounter, room, action, Target: Guid.NewGuid()),
            new PrivateControlPacket(PrivateControlKind.MissionLoaded, encounter, room, action, Digest: save.StateDigest),
            new PrivateControlPacket(PrivateControlKind.MissionTruckReady, encounter, room, action, Digest: save.StateDigest),
            new PrivateControlPacket(PrivateControlKind.WorldOffered, encounter, room, action, 1, save.StateDigest,
                Target: Guid.NewGuid(), ValuableView: 1005, EnemyView: 1006),
            new PrivateControlPacket(PrivateControlKind.WorldOffered, encounter, room, action, 1, save.StateDigest),
            new PrivateControlPacket(PrivateControlKind.WorldOffered, encounter, room, action, 1, save.StateDigest, Target: Guid.NewGuid(), ValuableView: 1005),
            new PrivateControlPacket(PrivateControlKind.WorldStaged, encounter, room, action, 1, save.StateDigest),
            new PrivateControlPacket(PrivateControlKind.ShopOffered, encounter, room, action, Digest: save.StateDigest, Shop: "Shop - Fixture", Level: 5),
            new PrivateControlPacket(PrivateControlKind.ShopReady, encounter, room, action, Digest: save.StateDigest),
            new PrivateControlPacket(PrivateControlKind.ShopTravel, encounter, room, action, Digest: save.StateDigest),
            new PrivateControlPacket(PrivateControlKind.ShopLoaded, encounter, room, action, Digest: save.StateDigest),
            new PrivateControlPacket(PrivateControlKind.MissionRefused, encounter, room, action, Digest: save.StateDigest),
            new PrivateControlPacket(PrivateControlKind.MissionReleased, encounter, room, action, Digest: save.StateDigest),
            new PrivateControlPacket(PrivateControlKind.MissionRollback, encounter, room, action, Digest: save.StateDigest),
            new PrivateControlPacket(PrivateControlKind.MissionRollbackReady, encounter, room, action, Digest: save.StateDigest),
            new PrivateControlPacket(PrivateControlKind.MissionRollbackStart, encounter, room, action, Digest: save.StateDigest)
        };
        foreach (var packet in variants)
        {
            var bytes = packet.Encode();
            Check(PrivateControlPacket.Decode(bytes) == packet, "A valid callback packet did not round-trip.");
            for (var position = 0; position < bytes.Length; position++)
                Check(PrivateControlPacket.Decode(bytes[..position]) is null, "A truncated control message was accepted.");
            Check(PrivateControlPacket.Decode([.. bytes, 0]) is null, "A packet with trailing bytes was accepted.");
        }
        var changed = variants[0].Encode();
        changed[4]++;
        Check(PrivateControlPacket.Decode(changed) is null && PrivateControlPacket.Decode(new byte[257]) is null,
            "Unknown protocol revision or oversized frame accepted.");
    }

    public static void RejectedMissionReturn()
    {
        var lab = new Network(withSettlementFiles: true);
        lab.Form();
        var before = lab.SettlementFiles.ToDictionary(pair => pair.Key, pair => pair.Value.Stamp());
        var decisions = lab.Ports.ToDictionary(port => port, _ => new SharedMissionQuorum(lab.Encounter,
            new StockMissionSpec("Shared Stock Mission", 6), lab.Ports.Select(port => port.Member)));
        foreach (var gate in decisions.Values)
            Check(gate.BindAuthority(lab.A.Member), "The sealed room could not establish the startup authority.");

        Send(lab.B, PrivateControlKind.MissionRefused);
        var cancel = decisions[lab.A].Packet(lab.A.Member, PrivateControlKind.MissionRollback)!.Value;
        Check(!decisions[lab.B].Accept(lab.B.Member, cancel), "A nonmaster could issue the room's rollback decision.");
        Send(lab.A, PrivateControlKind.MissionRollback);
        foreach (var (port, gate) in decisions)
        {
            Check(!port.Transfer.BeginMissionRecovery(gate, lab.A.Member, [lab.A.Member]) && port.Flow.PrepareMissionRecovery(gate),
                "A partial recovery roster was accepted or the verified decision did not stage recovery.");
        }
        foreach (var port in lab.Ports.Where(port => port != lab.B))
            Send(port, PrivateControlKind.MissionRollbackReady);
        lab.Pump();
        Check(lab.Ports.All(port => port.Room == lab.EncounterRoom) &&
            decisions[lab.A].Packet(lab.A.Member, PrivateControlKind.MissionRollbackStart) is null,
            "An origin began moving before every participant had prepared its return.");
        Send(lab.B, PrivateControlKind.MissionRollbackReady);
        Send(lab.A, PrivateControlKind.MissionRollbackStart);
        lab.Until(() => lab.Ports.All(port => port.Flow.ReturnVerified));
        Check(lab.A.Room != lab.B.Room && lab.A.Room!.Peers.All(port => port.Party == lab.A.Party) &&
            lab.B.Room!.Peers.All(port => port.Party == lab.B.Party) &&
            lab.Ports.All(port => port.Flow.MissionRecovery && port.Checkpoint.Reopen(lab.Encounter.Encounter, port.Room!.Id, Guid.NewGuid()) is not null) &&
            lab.SettlementFiles.All(pair => pair.Value.Stamp() == before[pair.Key]) && lab.EncounterRoom.Peers.Count == 0 && lab.MasterSwitches == 0,
            "The rejected mission changed an origin save, mixed parties or attempted an election.");
        SettlementChecks.SealPair("rejected-startup", lab.SettlementFiles[lab.A.Party], lab.SettlementFiles[lab.B.Party], recoveredOrigin: true);

        void Send(Network.Port sender, PrivateControlKind kind)
        {
            var packet = decisions[sender].Packet(sender.Member, kind);
            Check(packet.HasValue, "An eligible startup event could not be sent.");
            var decoded = PrivateControlPacket.Decode(packet!.Value.Encode())!.Value;
            foreach (var gate in decisions.Values)
                Check(gate.Accept(sender.Member, decoded), "A participant rejected the authorized recovery event.");
        }
    }

    public static void BothSuccessfulDepartureOrders()
    {
        foreach (var hostFirst in new[] { false, true })
        {
            var lab = new Network(withSettlementFiles: true);
            lab.Form();
            var a = lab.A.Checkpoint.Boundary;
            var b = lab.B.Checkpoint.Boundary;
            var origins = new[] { new CrewExtractionOrigin(a.Party, a.Quota, new(0, 0, 0)),
                new CrewExtractionOrigin(b.Party, b.Quota, new(800, 0, 0)) };
            var sites = new[] { new ExtractionSite(1, new(100, 0, 0)), new ExtractionSite(2, new(150, 0, 0)),
                new ExtractionSite(3, new(700, 0, 0)) };
            var layout = CrewExtractionPlan.Assign(origins, sites)!;
            var crews = lab.Ports.ToDictionary(port => port.Member, port => port.Party);
            var book = new CrewExtractionLedger(layout, crews, lab.A.Member);
            var first = hostFirst ? lab.A : lab.B;
            var second = hostFirst ? lab.B : lab.A;
            var firstFile = lab.SettlementFiles[first.Party];
            var secondFile = lab.SettlementFiles[second.Party];
            var secondBefore = secondFile.Stamp();

            Extract(first);
            var plan = lab.Plan(first, withStowaway: hostFirst);
            var (firstLoadout, firstMembers) = Loadout(first);
            var firstReceipt = book.Settlement(first.Checkpoint.Boundary, first.PendingDeparture!)!.Value with { LoadoutDigest = firstLoadout.Digest };
            if (hostFirst)
            {
                var survivors = lab.Ports.Where(port => port.Party == second.Party).ToArray();
                foreach (var survivor in survivors)
                    Check(survivor.Flow.CheckpointReconciled(plan.Checkpoint, lab.Now), "The first wave did not stage the survivor checkpoint.");
                lab.Until(() => lab.EncounterRoom.Master == plan.Successor);
                foreach (var survivor in survivors)
                    Check(survivor.Flow.ContinuityReconciled(new ContinuityEvidence(plan.Checkpoint, plan.SuccessorEpoch, true, true, true, true), lab.Now),
                        "Verified survivor rejected its original world.");
                lab.Until(() => lab.Ports.All(port => port.Plan?.Phase == HandoffPhase.Released));
                Check(book.Promote(plan.Successor, plan.SuccessorEpoch), "Verified successor could not resume extraction.");
            }
            second.DropNextReport = PrivateControlKind.ReturnRouteSeen;
            Check(first.Flow.OrderOwnCrewReturn(Guid.NewGuid()), "The first ready crew could not return.");
            lab.Pump();
            Check(lab.Ports.Where(port => port.Party == first.Party).All(port => port.Room == lab.EncounterRoom),
                "The outgoing crew left before the survivors recorded its private return route.");
            lab.Until(() => lab.Ports.Where(port => port.Party == first.Party).All(port => port.Flow.ReturnVerified));
            var firstExpected = firstFile.Baseline.Apply(firstReceipt)!.Value;
            var firstAfter = firstFile.CommitLoadout(first.Checkpoint.Boundary.Save, firstReceipt, firstExpected, firstLoadout, firstMembers);
            Check(firstAfter.HasValue && firstFile.Stamp() == firstAfter && firstFile.Read() == firstExpected && secondFile.Stamp() == secondBefore,
                "The first payout changed a rival's save or entered the wrong run.");
            Check(firstFile.CommitLoadout(first.Checkpoint.Boundary.Save, firstReceipt, firstExpected, firstLoadout, firstMembers) == firstAfter,
                "The health and gear settlement was not replay-safe.");

            var stillPresent = lab.EncounterRoom.Peers.Select(peer => peer.Member).ToArray();
            foreach (var survivor in lab.EncounterRoom.Peers)
            {
                Check(!survivor.Transfer.ObserveSeparatedCrew(survivor.Member, survivor.Plan!, lab.EncounterRoom.Master, [survivor.Member]),
                    "A partial roster authorized the terminal wave.");
                Check(survivor.Transfer.ObserveSeparatedCrew(survivor.Member, survivor.Plan!, lab.EncounterRoom.Master, stillPresent),
                    "The departure was not reconciled on the remaining room.");
            }

            Extract(second);
            var last = lab.Plan(second, withStowaway: false, epoch: book.Epoch);
            Check(last.Successor == Guid.Empty && second.Flow.TerminalDeparture && second.Flow.OrderOwnCrewReturn(Guid.NewGuid()),
                "The last crew needed a nonexistent successor.");
            lab.Until(() => lab.Ports.All(port => port.Flow.ReturnVerified));
            var (secondLoadout, secondMembers) = Loadout(second);
            var secondReceipt = book.Settlement(second.Checkpoint.Boundary, second.PendingDeparture!)!.Value with { LoadoutDigest = secondLoadout.Digest };
            var secondExpected = secondFile.Baseline.Apply(secondReceipt)!.Value;
            Check(secondFile.CommitLoadout(second.Checkpoint.Boundary.Save, secondReceipt, secondExpected, secondLoadout, secondMembers) is not null &&
                secondFile.Read() == secondExpected && firstFile.Read() == firstExpected &&
                firstExpected.Currency - firstFile.Baseline.Currency == (first == lab.A ? 9 : 7) &&
                secondExpected.Currency - secondFile.Baseline.Currency == (second == lab.A ? 9 : 7) &&
                firstFile.UnrelatedDataPreserved() && secondFile.UnrelatedDataPreserved() && first.Room != second.Room &&
                lab.EncounterRoom.Peers.Count == 0 && lab.MasterSwitches == (hostFirst ? 1 : 0),
                "The terminal return duplicated a payout, disturbed the other run or changed unrelated save data.");
            SettlementChecks.SealPair(hostFirst ? "host-first" : "non-host-first", lab.SettlementFiles[lab.A.Party], lab.SettlementFiles[lab.B.Party]);

            (CrewLoadoutChanges Changes, Dictionary<Guid, string> Members) Loadout(Network.Port crew)
            {
                var ally = lab.Ports.Single(port => port.Party == crew.Party && port.Member != crew.Member);
                var rival = crew == lab.A ? lab.B : lab.A;
                var tracker = new GearCustody(crew.Party, new SavedGear("Tracker/1", crew == lab.A ? 23 : 39));
                tracker.Observe(crew.Party, crew == lab.A ? 19 : 34);
                tracker.Observe(rival.Party, 10);
                if (crew == lab.A)
                    tracker.Destroy();
                var grenade = new GearCustody(crew.Party, new SavedGear("Grenade/1", -1));
                grenade.Observe(crew == lab.A ? rival.Party : crew.Party, -1);
                grenade.Destroy();
                var changes = new CrewLoadoutChanges(crew.Party,
                    [new(crew.Member, crew == lab.A ? 62 : 97, 120), new(ally.Member, crew == lab.A ? 44 : 0, 100)],
                    [tracker.Result(), grenade.Result(), new GearResult("Tracker/2", false, 76, crew.Member, 1)]);
                return (changes, new Dictionary<Guid, string> { [crew.Member] = "crew-member", [ally.Member] = "crew-companion" });
            }

            void Extract(Network.Port crew)
            {
                var points = layout.Points.Values.Where(point => point.Crew == crew.Party).OrderBy(point => point.View).ToArray();
                foreach (var point in points)
                {
                    var total = point.View == 1 ? 4500 : point.View == 2 ? 5800 : 7420;
                    void Apply(CrewExtractionAction action, Guid member = default, ExtractionLoot[]? loot = null) =>
                        Check(book.Accept(book.Authority, new CrewExtractionPacket(lab.Encounter.Encounter, lab.Encounter.Id,
                            book.Epoch, book.Revision + 1, point.View, action, member, 0, 0, loot ?? [])), "The fixture could not reconcile extraction credit.");
                    Apply(CrewExtractionAction.Open, crew.Member);
                    Apply(CrewExtractionAction.Reserve, loot: [new(point.View + 100, total)]);
                    Apply(CrewExtractionAction.Credit);
                }
            }
        }
    }

    public static void NonHostReturn()
    {
        var lab = new Network();
        lab.Form();
        var plan = lab.Plan(lab.B, withStowaway: false);
        Check(lab.Ports.All(port => port.Plan!.Phase == HandoffPhase.Released) && lab.MasterSwitches == 0,
            "The non-host route requested a master switch.");

        lab.B.Corrupt = true;
        var room = Guid.NewGuid();
        Check(lab.B.Flow.OrderOwnCrewReturn(room), "Non-host return could not be announced.");
        lab.Until(() => lab.Ports.Where(port => port.Party == lab.B.Party).All(port => port.Room?.Id == room && port.Room.Open == false));
        lab.Pump();
        Check(lab.Ports.Where(port => port.Party == lab.B.Party).All(port => !port.Flow.ReturnVerified),
            "Closed return room released without the origin host reopening the save.");
        lab.B.Corrupt = false;
        lab.Until(() => lab.Ports.Where(port => port.Party == lab.B.Party).All(port => port.Flow.ReturnVerified));
        Check(lab.Ports.Where(port => port.Party == lab.A.Party).All(port => port.Room?.Id == lab.Encounter.Id) && plan.Phase == HandoffPhase.Released,
            "The surviving host crew moved with the returning crew.");
    }

    public static void HostFirst()
    {
        var lab = new Network();
        lab.Form();
        var plan = lab.Plan(lab.A, withStowaway: true);
        var candidate = lab.Ports.Single(port => port.Member == plan.Successor);
        var hold = lab.Ports.Single(port => port.Party == lab.A.Party && port != lab.A);
        hold.AllowArm = false;
        foreach (var survivor in lab.Ports.Where(port => port.Party == lab.B.Party))
            Check(survivor.Flow.CheckpointReconciled(plan.Checkpoint, lab.Now), "Survivor checkpoint could not be announced.");
        lab.Pump();
        lab.Pump();
        lab.Pump();
        Check(lab.MasterSwitches == 0, "Host requested election before every callback guard was armed.");
        Check(!lab.A.Flow.OrderOwnCrewReturn(Guid.NewGuid()), "Host left before the live master change.");
        hold.AllowArm = true;
        lab.Until(() => lab.MasterSwitches == 1);
        Check(lab.EncounterRoom.Master == lab.A.Member && !lab.A.Flow.OrderOwnCrewReturn(Guid.NewGuid()),
            "Submitting the master request counted as its callback.");
        lab.Pump();
        Check(lab.EncounterRoom.Master == candidate.Member && lab.A.Room == lab.EncounterRoom &&
            lab.Ports.All(port => port.Plan!.Phase == HandoffPhase.VerifyingWorld), "Master callback released or reset the shared room.");

        var verified = new ContinuityEvidence(plan.Checkpoint, plan.SuccessorEpoch, true, true, true, true);
        Check(!candidate.Flow.ContinuityReconciled(verified with { VoiceBindingVerified = false }, lab.Now),
            "Incomplete native continuity was announced to peers.");
        candidate.DropNextReport = PrivateControlKind.ContinuitySeen;
        Check(candidate.Flow.ContinuityReconciled(verified, lab.Now), "First continuity acknowledgement failed.");
        lab.Pump();
        Check(!lab.A.Flow.OrderOwnCrewReturn(Guid.NewGuid()), "One survivor released the outgoing crew.");
        var other = lab.Ports.Single(port => port.Party == lab.B.Party && port != candidate);
        Check(other.Flow.ContinuityReconciled(verified, lab.Now), "Second continuity acknowledgement failed.");
        lab.Until(() => lab.Ports.All(port => port.Plan!.Phase == HandoffPhase.Released));
        var returnRoom = Guid.NewGuid();
        Check(lab.A.Flow.OrderOwnCrewReturn(returnRoom), "Verified host crew could not start a private return.");
        lab.Until(() => lab.Ports.Where(port => port.Party == lab.A.Party).All(port => port.Flow.ReturnVerified));
        Check(lab.Ports.Where(port => port.Party == lab.B.Party).All(port => port.Room == lab.EncounterRoom) && lab.MasterSwitches == 1,
            "Host return disturbed the successor's room.");
    }

    public static void ForeignAndMissing()
    {
        var lab = new Network();
        lab.B.Corrupt = true;
        lab.Until(() => lab.Ports.All(port => port.Room?.Id == lab.Encounter.Id) && !lab.EncounterRoom.Open);
        lab.Pump();
        Check(lab.Ports.All(port => !port.Flow.SharedReady), "Admission accepted a missing save seal.");
        var room = lab.Encounter;
        var falseSeal = new PrivateControlPacket(PrivateControlKind.OriginSeal, room.Encounter, room.Id, room.Id,
            Save: lab.B.Checkpoint.Boundary.Save);
        Check(!lab.A.Flow.Accept(Guid.NewGuid(), falseSeal, lab.Now) && !lab.A.Flow.Accept(lab.A.Member, falseSeal, lab.Now),
            "A foreign actor or another origin's seal passed verification.");
        Check(!lab.A.Flow.Accept(lab.B.Member, falseSeal with { Room = Guid.NewGuid() }, lab.Now), "Another room supplied a save seal.");
        lab.B.Corrupt = false;
        lab.Form();
        lab.A.Flow.Disconnected();
        Check(lab.A.Flow.Failure == "photon_disconnected" && !lab.A.Flow.OrderOwnCrewReturn(Guid.NewGuid()),
            "Disconnect left an executable private return.");
    }

    public static void ParkedTransport()
    {
        var lab = new Network(transportOnly: true);
        lab.Form();
        lab.Until(() => lab.Ports.All(port => port.Flow.ReturnVerified));
        Check(lab.A.Room is not null && lab.B.Room is not null && lab.A.Room != lab.B.Room &&
            lab.EncounterRoom.Peers.Count == 0 && lab.MasterSwitches == 0, "The parked transport did not restore both origin groups independently.");
        Check(lab.A.Checkpoint.Reopen(lab.Encounter.Encounter, lab.A.Room!.Id, Guid.NewGuid()) is not null &&
            lab.B.Checkpoint.Reopen(lab.Encounter.Encounter, lab.B.Room!.Id, Guid.NewGuid()) is not null, "The transport-only run changed an origin save.");
    }

    public static void InvitationQuorum()
    {
        var folder = Directory.CreateDirectory(Path.Combine(TransferChecks.FixtureRoot, $"quorum-{Guid.NewGuid():N}")).FullName;
        var trial = Guid.NewGuid();
        var shared = Guid.NewGuid();
        var a = Guid.NewGuid();
        var a2 = Guid.NewGuid();
        var b = Guid.NewGuid();
        var pa = Guid.NewGuid();
        var pb = Guid.NewGuid();
        var now = DateTimeOffset.UnixEpoch;
        var digest = new string('A', 64);
        var otherRoom = new string('B', 64);
        var file = Path.Combine(folder, "rivals-invitation.tsv");
        File.WriteAllLines(file, [
            $"RIVALS1\t{trial:N}\t{shared:N}\t{a:N}\t60\ttest",
            "MAP\tFixture Map\t2",
            $"PARTY\t{pa:N}\t{Guid.NewGuid():N}\t{Guid.NewGuid():N}\t{a:N}\t1",
            $"PARTY\t{pb:N}\t{Guid.NewGuid():N}\t{Guid.NewGuid():N}\t{b:N}\t2",
            $"PEER\t{pa:N}\t{a:N}\tfixture-a",
            $"PEER\t{pa:N}\t{a2:N}\tfixture-a2",
            $"PEER\t{pb:N}\t{b:N}\tfixture-b"]);
        var first = FixtureInvitation.Open(folder, digest, now)!;
        var second = FixtureInvitation.Open(folder, digest, now)!;
        var processA = Guid.NewGuid();
        var processA2 = Guid.NewGuid();
        var processB = Guid.NewGuid();
        OriginCheckpoint Capture(FixtureInvitation invitation, Guid owner, bool withQuota = true)
        {
            var party = invitation.Parties.Single(p => p.SaveAuthority == owner);
            var quota = withQuota ? owner == a ? new CrewQuota(1, 9000) : new CrewQuota(2, 13000) : default;
            var budget = new MissionBudget(10, 60000, 2, 2, 1, 10, 8, 7, 6, 5, 4, 3);
            return OriginCheckpoint.Capture(party, owner, invitation.OriginRooms[party.Id], () => new RunSaveStamp(digest, otherRoom), quota, budget)!;
        }
        Check(!first.PublishReady(a, processA, digest, Capture(first, a, withQuota: false)), "A shared mission accepted a missing origin quota.");
        Check(first.PublishReady(a, processA, digest, Capture(first, a)) && first.PublishReady(a2, processA2, digest, null) &&
            first.ReadyOffer(now, out _) is null, "A missing origin passed the readiness quorum.");
        Check(second.PublishReady(b, processB, otherRoom, Capture(second, b)) && first.ReadyOffer(now, out var anchors) is not null &&
            anchors.Length == 2 && anchors.Single(anchor => anchor.Party == pa).Quota == new CrewQuota(1, 9000) &&
            anchors.Single(anchor => anchor.Party == pb).Quota == new CrewQuota(2, 13000),
            "Separate processes could not assemble the same sealed offer and two independent quotas.");
        Check(first.PublishArmed(a, processA) && !second.AllArmed(now) &&
            !first.PublishArmed(a2, Guid.NewGuid()) && first.PublishArmed(a2, processA2) && second.PublishArmed(b, processB) &&
            first.AllArmed(now) && second.AllArmed(now), "The armed barrier accepted an absent participant or stale process.");
        Check(!first.PublishReady(a, Guid.NewGuid(), digest, Capture(first, a)) &&
            !first.AllArmed(now.AddSeconds(60)), "An old invitation was reused after restart or expiry.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    // Four independent reducers using the same approved offer, real disposable files and
    // the production wire codec. The queue emulates callbacks rather than acting as a game server.
    private sealed class Network
    {
        private readonly Queue<Action> callbacks = new();
        private readonly Dictionary<Guid, VirtualRoom> rooms = new();
        private readonly OriginParty partyA;
        private readonly OriginParty partyB;
        private readonly Guid truckA = Guid.NewGuid();
        private readonly Guid truckB = Guid.NewGuid();
        private readonly Guid map = Guid.NewGuid();
        private readonly Guid trial = Guid.NewGuid();
        private readonly Guid encounterRoom = Guid.NewGuid();
        public Port[] Ports { get; }
        public Port A { get; }
        public Port B { get; }
        public DateTimeOffset Now { get; private set; } = DateTimeOffset.UnixEpoch;
        public PrivateRoom Encounter => Ports[0].Transfer.EncounterRoom;
        public VirtualRoom EncounterRoom => rooms[encounterRoom];
        public int MasterSwitches { get; private set; }
        public Dictionary<Guid, SettlementChecks.FixtureFile> SettlementFiles { get; } = new();

        public Network(bool transportOnly = false, bool withSettlementFiles = false)
        {
            const string hash = "FIXTURE";
            OriginParty Party(int level)
            {
                var host = Guid.NewGuid();
                return new OriginParty(Guid.NewGuid(), Guid.NewGuid(), host, level, "loopback", [new(host, hash), new(Guid.NewGuid(), hash)]);
            }

            partyA = Party(4);
            partyB = Party(9);
            var folder = Directory.CreateDirectory(Path.Combine(TransferChecks.FixtureRoot, $"callbacks-{Guid.NewGuid():N}")).FullName;
            var a = new DisposableRunFiles(folder, partyA, "A", 4, 23);
            var b = new DisposableRunFiles(folder, partyB, "B", 9, 68);
            if (withSettlementFiles)
            {
                SettlementFiles.Add(partyA.Id, new SettlementChecks.FixtureFile(folder, "native-shape-a", new(4, 52, 108, 3, 0)));
                SettlementFiles.Add(partyB.Id, new SettlementChecks.FixtureFile(folder, "native-shape-b", new(9, 117, 243, 3, 0)));
            }
            var originals = new[]
            {
                OriginCheckpoint.Capture(partyA, partyA.SaveAuthority, Guid.NewGuid(),
                    withSettlementFiles ? SettlementFiles[partyA.Id].Stamp : a.ReadStamp, new CrewQuota(2, 4500))!,
                OriginCheckpoint.Capture(partyB, partyB.SaveAuthority, Guid.NewGuid(),
                    withSettlementFiles ? SettlementFiles[partyB.Id].Stamp : b.ReadStamp, new CrewQuota(1, 7000))!
            };
            var anchors = originals.Select(checkpoint => checkpoint.Boundary).ToArray();
            var ports = new List<Port>();
            for (var i = 1; i >= 0; i--)
            {
                var party = i == 0 ? partyA : partyB;
                var original = new VirtualRoom(anchors[i].OriginRoom, party.SaveAuthority);
                rooms.Add(original.Id, original);
                foreach (var member in party.Members)
                {
                    var offer = PrivateOffer.Create(trial, Now, Now.AddSeconds(12), 2, 4, new HashSet<string> { hash }, partyA, partyB).Offer!;
                    foreach (var p in new[] { partyA, partyB })
                        foreach (var m in p.Members)
                            Check(offer.Acknowledge(trial, m.Id, p.RosterRevision, hash, true, Now), "Fixture consent was refused.");
                    var transfer = PrivateTransfer.Prepare(offer, partyA.SaveAuthority, encounterRoom, anchors, Now, transportOnly)!;
                    Check(transfer.BeginLeavingOrigin(member.Id, original.Id, true, Now), "Verified origin could not start leaving.");
                    var port = new Port(this, transfer, party.Id, member.Id, original, originals[i]);
                    ports.Add(port);
                    original.Peers.Add(port);
                }
            }
            Ports = ports.ToArray();
            A = Ports.Single(port => port.Member == partyA.SaveAuthority);
            B = Ports.Single(port => port.Member == partyB.SaveAuthority);
        }

        public void Form() => Until(() => Ports.All(port => port.Flow.SharedReady));

        public DepartureHandoff Plan(Port outgoing, bool withStowaway, int epoch = 1)
        {
            var planId = Guid.NewGuid();
            var active = EncounterRoom.Peers.ToArray();
            var master = active.Single(peer => peer.Member == EncounterRoom.Master);
            var members = active.Select(port => (port.Member, port.Party)).ToArray();
            var partyBMember = partyB.Members[0].Id;
            var roster = new EncounterRoster(trial, Ports.Select(port => (port.Member, port.Party)), [(truckA, partyA.Id), (truckB, partyB.Id)]);
            if (active.Length < Ports.Length)
                roster = roster.RemainingCrew(outgoing.Party);
            var hostAuthority = new DepartureAuthority(roster, epoch);
            var hostDeparture = hostAuthority.Request(outgoing.Member, outgoing == A ? truckA : truckB, planId, true)!;
            var barrier = new TruckDepartureBarrier(hostAuthority, hostDeparture, members.Select(member => member.Member));
            var bodies = active.Select(p => new Body(new Life(p.Member, 1), LifeState.Alive, 0, 1, withStowaway && p.Member == partyBMember ? 1 : 7));
            var victim = new StowawayObjects(new Life(partyBMember, 1), 2001, 8000, [8060, 8061]);
            var streams = active.Where(port => port != master).ToDictionary(port => port, _ => new TruckDepartureReplica(roster, hostDeparture.Key, epoch));
            var closed = new TruckClosure(true, true, true);
            Check(barrier.ObserveClosure(closed, new TruckInterior(-2, 0, 0, 2, 2, 4), bodies, _ => victim), "Fixture truck could not latch.");
            var nativeDeathSeen = false;
            Deliver(TruckPacketKind.Latch, withStowaway ? [victim] : []);
            if (withStowaway)
            {
                Check(!barrier.TryEnterTransition() && barrier.RecordOwnerInventory(partyBMember, victim), "The death gate or inventory receipt failed.");
                var execute = new TruckDeparturePacket(hostDeparture.Key, epoch, 1, TruckPacketKind.Execute);
                Check(TruckDeparturePacket.Decode(execute.Encode())?.Kind == TruckPacketKind.Execute && barrier.MarkExecutionPublished(),
                    "Connected witnesses did not release the stock death command.");
                var native = new StowawayObservation(victim.Life, victim.Avatar, true, victim.Head, true, victim.Drops);
                Check(!barrier.Confirm(native with { ConfirmedDrops = [8060] }, outgoing.Member) &&
                    barrier.Confirm(native, outgoing.Member), "Fixture stowaway confirmation did not require both released drops.");
                nativeDeathSeen = true;
                Deliver(TruckPacketKind.Death, death: hostDeparture.Events[^1].Death);
            }
            Check(barrier.TryEnterTransition() && !barrier.ReadyForHandoff, "The departure transitioned without a peer barrier.");
            Deliver(TruckPacketKind.Transition);
            Check(barrier.ReadyForHandoff && master.Flow.RequestHandoffReopens(planId), "Verified transition could not request the active origins' reopens.");
            Until(() => active.All(port => port.Flow.HandoffProofs(planId).Count == members.Select(member => member.Party).Distinct().Count()));

            var checkpoint = new WorldStamp(trial, encounterRoom, map, epoch, hostDeparture.Sequence, new string('E', 64));
            DepartureHandoff? choice = null;
            foreach (var port in active)
            {
                var authority = port == master ? hostAuthority : new DepartureAuthority(roster, epoch);
                var departure = port == master ? hostDeparture : authority.AdoptReconciledTruck(streams[port])!;
                Check(departure is { Phase: DeparturePhase.Transition }, "Participant lacked a reconciled local departure.");
                var peers = active.Select(p => new HandoffPeer(p.Member, p.Member != partyBMember));
                var plan = port.Transfer.PrepareHandoff(authority, [departure], planId, master.Member, peers, checkpoint,
                    port.Flow.HandoffProofs(planId), Now, Now.AddSeconds(6));
                Check(plan is not null && port.Flow.StageHandoff(plan), "Verified origin seals did not stage this replica's handoff.");
                port.Plan = plan!;
                port.PendingDeparture = departure;
                choice ??= plan;
            }
            return choice!;

            void Deliver(TruckPacketKind kind, StowawayObjects[]? occupants = null, DeathEvidence? death = null)
            {
                var sequence = hostDeparture.Sequence;
                var bytes = new TruckDeparturePacket(hostDeparture.Key, epoch, sequence, kind, occupants, death).Encode();
                Check(barrier.MarkPublished(sequence) && barrier.Acknowledge(master.Member, epoch, sequence), "Host skipped the truck event publication.");
                foreach (var (port, stream) in streams)
                {
                    Check(stream.Receive(TruckDeparturePacket.Decode(bytes)!) &&
                        stream.Reconcile(_ => closed.Sealed, (expected, proof) => nativeDeathSeen && expected.Head == victim.Head &&
                            proof.RecoverableHead == outgoing.Member) == sequence && barrier.Acknowledge(port.Member, epoch, sequence),
                        "Participant skipped truck event reconciliation.");
                }
            }
        }

        public void Until(Func<bool> condition)
        {
            for (var i = 0; i < 70 && !condition(); i++)
                Pump();
            Check(condition(), "The callback fixture did not reach its expected state.");
        }

        public void Pump()
        {
            Now = Now.AddMilliseconds(100);
            while (callbacks.TryDequeue(out var callback))
                callback();
            foreach (var port in Ports)
            {
                port.Flow.Tick(Now);
                Check(port.Flow.Failure is null, port.Flow.Failure ?? "");
            }
        }

        public sealed class VirtualRoom(Guid id, Guid master)
        {
            public Guid Id { get; } = id;
            public Guid Master { get; set; } = master;
            public bool Open { get; set; } = true;
            public List<Port> Peers { get; } = new();
        }

        public sealed class Port : IPrivateRoomPort
        {
            private readonly Network network;
            private bool atMasterService;
            private readonly Guid original;
            public PrivateTransfer Transfer { get; }
            public Guid Party { get; }
            public Guid Member { get; }
            public OriginCheckpoint Checkpoint { get; }
            public PrivateCallbackFlow Flow { get; }
            public VirtualRoom? Room { get; private set; }
            public DepartureHandoff? Plan { get; set; }
            public Departure? PendingDeparture { get; set; }
            public bool Corrupt { get; set; }
            public bool AllowArm { get; set; } = true;
            public PrivateControlKind? DropNextReport { get; set; }
            private bool Armed { get; set; }

            public Port(Network network, PrivateTransfer transfer, Guid party, Guid member, VirtualRoom room, OriginCheckpoint checkpoint)
            {
                this.network = network;
                Transfer = transfer;
                Party = party;
                Member = member;
                Room = room;
                original = room.Id;
                Checkpoint = checkpoint;
                Flow = new PrivateCallbackFlow(transfer, member, this);
            }

            public bool AtMasterService => atMasterService && Room is null;
            public bool ReadyToLeave => Room is { } room && ((Flow.TerminalDeparture || Flow.MissionRecovery) && room.Id == network.Encounter.Id
                ? room.Master != Member || room.Peers.Count == 1
                : Checkpoint.Boundary.SaveAuthority != Member || room.Peers.All(peer => peer == this || peer.Party != Party));
            public bool AtParkedOrigin => true;
            public string Region => "loopback";
            public PrivateRoomView? Observe(PrivateRoom expected) => Room is { } room && room.Id == expected.Id
                ? new PrivateRoomView(new RoomArrival(room.Id, Region, true, true, true), room.Master, room.Peers.Select(p => p.Member).ToArray(), room.Open)
                : null;

            public bool Leave()
            {
                if (Room is not { } room)
                    return false;
                network.callbacks.Enqueue(() =>
                {
                    Check(!(Flow.MissionRecovery && room.Id == network.Encounter.Id && room.Master == Member && room.Peers.Count > 1),
                        "Startup recovery dropped the master before the remaining acknowledged occupants.");
                    room.Peers.Remove(this);
                    Room = null;
                    atMasterService = true;
                    // The two orders are intentionally different between origin and return.
                    if (room.Id == original) Flow.MasterServiceReady();
                    Flow.LeftRoom();
                    if (room.Id != original) Flow.MasterServiceReady();
                });
                return true;
            }

            public bool Submit(RoomLeg leg, DateTimeOffset now)
            {
                if (!Transfer.AuthorizesRoomLeg(Member, leg, now))
                    return false;
                network.callbacks.Enqueue(() =>
                {
                    if (!network.rooms.TryGetValue(leg.Room.Id, out var room))
                    {
                        if (leg.Move == RoomMove.Join)
                        {
                            Flow.RoomRequestFailed(RoomMove.Join, true, network.Now);
                            return;
                        }
                        room = new VirtualRoom(leg.Room.Id, Member);
                        network.rooms.Add(room.Id, room);
                    }
                    Check(room.Open, "A fixture attempted to join a sealed room.");
                    Room = room;
                    room.Peers.Add(this);
                    atMasterService = false;
                    Flow.JoinedRoom(network.Now);
                });
                return true;
            }

            public bool Seal(PrivateRoom expected)
            {
                if (Room is not { } room || room.Id != expected.Id || room.Master != Member)
                    return false;
                network.callbacks.Enqueue(() =>
                {
                    room.Open = false;
                    foreach (var peer in room.Peers)
                        peer.Flow.ObserveClosedRoomEcho();
                });
                return true;
            }

            public bool Send(PrivateControlPacket control)
            {
                if (Room is not { } room || room.Id != control.Room)
                    return false;
                if (control.Kind == DropNextReport)
                {
                    DropNextReport = null;
                    return false;
                }
                var typed = PrivateControlPacket.Decode(control.Encode())!.Value;
                foreach (var peer in room.Peers.Where(peer => peer != this))
                    network.callbacks.Enqueue(() => peer.Flow.Accept(Member, typed, network.Now));
                return true;
            }

            public OriginVerification? Reopen(PrivateRoom room, Guid challenge) => !Corrupt && Member == Checkpoint.Boundary.SaveAuthority
                ? Checkpoint.Reopen(room.Encounter, room.Id, challenge) : null;

            public bool ArmMaster(DepartureHandoff plan)
            {
                Armed = AllowArm && ReferenceEquals(Plan, plan);
                return Armed;
            }

            public bool SetMaster(DepartureHandoff plan, DateTimeOffset now)
            {
                if (!plan.MasterCommandClaimed || Room is not { } room || room.Master != Member || room.Peers.Any(peer => !peer.Armed))
                    return false;
                network.MasterSwitches++;
                network.callbacks.Enqueue(() =>
                {
                    room.Master = plan.Successor;
                    foreach (var peer in room.Peers)
                        Check(peer.Plan!.ObserveMasterChanged(room.Id, Member, room.Master, plan.Checkpoint.Epoch, true, network.Now),
                            "Prepared peer refused the expected master change.");
                });
                return true;
            }
        }
    }
}
