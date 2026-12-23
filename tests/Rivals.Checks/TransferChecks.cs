using System.Text.Json;
using Mono.Cecil;
using Photon.Realtime;
using Rivals.Plugin;
using Rivals.Rules;
using Hashtable = ExitGames.Client.Photon.Hashtable;

internal static class TransferChecks
{
    public static string FixtureRoot { get; set; } = Path.Combine(Path.GetTempPath(), "Rivals-checks");

    public static void CrewVisibility()
    {
        var f = new Trial();
        Check(!f.Transfer.AreRivals(f.A1, f.A2) && !f.Transfer.AreRivals(f.A1, f.A1) &&
            f.Transfer.AreRivals(f.A1, f.B1) && f.Transfer.AreRivals(f.B1, f.A1),
            "Encounter presentation did not preserve original crew membership.");
        var unknown = Guid.NewGuid();
        Check(!f.Transfer.AreRivals(f.A1, unknown) && !f.Transfer.AreRivals(unknown, f.A1),
            "An unverified identity was treated as a hidden rival.");
    }

    public static void NonHostReturnsFirst()
    {
        var f = new Trial();
        f.ArriveAll();
        var b = f.CloseEmpty(f.B1, f.TruckB);
        var handoff = f.Plan(b, f.A1, f.Peers)!;
        Check(handoff.Phase == HandoffPhase.Released && handoff.Successor == f.A1, "A non-host departure needed a master change.");
        Check(f.Transfer.PlanReturn(f.PartyA.Id, f.A1, Guid.NewGuid(), handoff) is null, "A rival's departure authorized the wrong run's return.");
        f.Return(f.PartyB, handoff);
        Check(f.Transfer.Phase == TransferPhase.Shared && f.Transfer.RouteOf(f.A1) == MemberRoute.Encounter &&
            f.Transfer.RouteOf(f.A2) == MemberRoute.Encounter, "Returning B moved or completed A.");

        var a = f.CloseEmpty(f.A1, f.TruckA);
        var last = f.Plan(a, f.A1, [new HandoffPeer(f.A1, true), new HandoffPeer(f.A2, true)])!;
        Check(last.Successor == Guid.Empty && last.CanDepart(f.A1), "The last crew required a nonexistent successor.");
        f.Return(f.PartyA, last);
        Check(f.Transfer.Phase == TransferPhase.Complete, "Both verified origin returns did not complete the trial.");
        f.AssertOriginalSaves();
    }

    public static void FormationRecovery()
    {
        var f = new Trial();
        Check(!f.Transfer.BeginLeavingOrigin(f.A1, f.OriginA.OriginRoom, false, f.Now), "Unfenced origin left.");
        Check(!f.Transfer.BeginLeavingOrigin(f.A1, f.OriginB.OriginRoom, true, f.Now), "Wrong origin was accepted.");
        f.ReachMaster(f.A1, f.OriginA);
        var create = f.Transfer.BeginEncounterRoomOperation(f.A1, f.Now)!.Value;
        Check(create.Move == RoomMove.Create, "The designated creator did not get the create leg.");
        Check(!f.Transfer.AuthorizesRoomLeg(f.A1, create with { Operation = Guid.NewGuid() }, f.Now), "An unissued SDK operation was accepted.");
        f.Transfer.ObserveRoomOperationFailed(f.A1, Guid.NewGuid(), atMasterService: true, f.PartyA.Region);
        Check(f.Transfer.Phase == TransferPhase.Forming, "A stale failure canceled the current operation.");
        f.Transfer.ObserveRoomOperationFailed(f.A1, create.Operation, atMasterService: true, f.PartyA.Region);
        Check(f.Transfer.Phase == TransferPhase.Recovering, "Failed room creation did not keep the formation closed.");
        Check(f.Transfer.BeginEncounterRoomOperation(f.A1, f.Now) is null, "Failed offer entered the encounter twice.");
        Check(f.RetainUnmoved(f.PartyB, f.CheckpointB),
            "Untouched B could not continue in its existing room.");
        Check(f.Transfer.PlanReturn(f.PartyB.Id, f.B1, Guid.NewGuid(), null) is null, "Untouched B was unnecessarily moved.");
        f.Return(f.PartyA, handoff: null);
        Check(f.Transfer.Phase == TransferPhase.Complete, "Formation did not recover both original parties.");

        var late = new Trial();
        late.ReachMaster(late.A1, late.OriginA);
        late.Transfer.BeginEncounterRoomOperation(late.A1, late.Now);
        late.Transfer.FailFormation();
        Check(!late.Transfer.ObserveEncounterArrival(late.A1, late.Arrival(late.Transfer.EncounterRoom), late.Now),
            "A late room callback reactivated an aborted offer.");
        Check(late.Transfer.PlanReturn(late.PartyA.Id, late.A1, Guid.NewGuid(), null) is not null &&
            late.Transfer.BeginLeavingForReturn(late.A1, late.Transfer.EncounterRoom.Id), "Late arrival could not be drained to its original run.");

        var refused = new Trial();
        Check(refused.Transfer.BeginLeavingOrigin(refused.A1, refused.OriginA.OriginRoom, true, refused.Now) &&
            refused.Transfer.ConfirmRejectedOriginLeave(refused.A1, refused.OriginA.OriginRoom) &&
            refused.RetainUnmoved(refused.PartyA, refused.CheckpointA),
            "A rejected leave could not resume the intact origin.");
    }

    public static void HostFirst()
    {
        var f = new Trial();
        f.ArriveAll();
        var departure = f.Authority.Request(f.A1, f.TruckA, Guid.NewGuid(), true)!;
        var victim = new Life(f.B1, 1);
        f.Authority.Latch(departure, true, true, f.Interior, f.Bodies(victim));
        Check(f.Plan(departure, f.A1, f.Peers) is null, "Host handoff began with a trapped rival pending.");
        Check(f.Authority.ClaimSelfDestruct(departure, victim), "Captured life did not get a self-destruct claim.");
        Check(f.Authority.StartTransition(departure) is null, "A sent death command released the truck.");
        Check(f.Authority.Confirm(new DeathEvidence(victim, true, true, Guid.NewGuid()), 1) &&
            f.Authority.StartTransition(departure) is not null, "A verified death did not release the departure barrier.");

        var handoff = f.Plan(departure, f.A1, f.Peers)!;
        Check(handoff.Successor == f.B2 && handoff.Phase == HandoffPhase.Preparing, "A departing or ineligible actor was picked as successor.");
        Check(!handoff.AcknowledgeCheckpoint(handoff.PlanId, f.A2, f.Stamp, f.Now), "An outgoing crew member counted toward the remaining peers.");
        Check(!handoff.AcknowledgeCheckpoint(handoff.PlanId, f.B2, f.Stamp with { MapInstance = Guid.NewGuid() }, f.Now), "A rerolled map matched the checkpoint.");
        Check(handoff.AcknowledgeCheckpoint(handoff.PlanId, f.B2, f.Stamp, f.Now), "Successor failed to accept the checkpoint.");
        Check(!handoff.AuthorizeMasterRequest(handoff.PlanId, f.A1, f.Stamp.Room, f.Now), "A missing surviving peer was ignored.");
        Check(handoff.AcknowledgeCheckpoint(handoff.PlanId, f.B1, f.Stamp, f.Now), "Surviving spectator checkpoint failed.");
        Check(!handoff.AuthorizeMasterRequest(handoff.PlanId, f.B2, f.Stamp.Room, f.Now), "A peer initiated the old master's switch.");
        Check(handoff.AuthorizeMasterRequest(handoff.PlanId, f.A1, f.Stamp.Room, f.Now), "Verified master request was refused.");
        Check(f.Transfer.PlanReturn(f.PartyA.Id, f.A1, Guid.NewGuid(), handoff) is null, "A submitted master request released A.");
        Check(handoff.ObserveMasterChanged(f.Stamp.Room, f.A1, f.B2, 1, formerMasterStillPresent: true, f.Now), "Expected callback was rejected.");
        var evidence = new ContinuityEvidence(f.Stamp, 2, true, true, true, true);
        Check(!handoff.AcknowledgeContinuity(handoff.PlanId, f.B1, evidence with { SteamBindingVerified = false }, f.Now),
            "Photon master confirmation was treated as Steam verification.");
        Check(!handoff.AcknowledgeContinuity(handoff.PlanId, f.B2, evidence with { VoiceBindingVerified = false }, f.Now),
            "The successor with unverified voice released A.");
        Check(handoff.AcknowledgeContinuity(handoff.PlanId, f.B2, evidence, f.Now) && !handoff.CanDepart(f.A1),
            "The remaining peer had no continuity requirement.");
        Check(handoff.AcknowledgeContinuity(handoff.PlanId, f.B1, evidence, f.Now) && handoff.CanDepart(f.A2) && !handoff.CanDepart(f.B1),
            "The reconciled handoff released the wrong roster.");
        f.Return(f.PartyA, handoff, changeBeforeReopen: true);
        Check(f.Transfer.RouteOf(f.B1) == MemberRoute.Encounter && f.Transfer.RouteOf(f.B2) == MemberRoute.Encounter,
            "Host-first return moved the surviving crew.");
        f.AssertOriginalSaves();
        // The successor still owns the room. Finish B's own return under the new epoch.
        var successor = DepartureAuthority.RestoreVerifiedCheckpoint(f.Authority.Capture(), handoff.SuccessorEpoch)!;
        var b = f.CloseEmpty(f.B2, f.TruckB, successor);
        var last = f.Plan(b, f.B2, [new HandoffPeer(f.B1, true), new HandoffPeer(f.B2, true)], successor)!;
        f.Return(f.PartyB, last);
        f.AssertOriginalSaves();
        Check(f.Transfer.Phase == TransferPhase.Complete, "Host-first scenario did not independently reopen both runs.");
        f.RecordVerifiedFixture();
    }

    public static void HandoffFailure()
    {
        var f = new Trial();
        f.ArriveAll();
        var departure = f.CloseEmpty(f.A1, f.TruckA);
        DepartureHandoff Armed()
        {
            var plan = f.Plan(departure, f.A1, f.Peers)!;
            Check(!plan.ObserveMasterChanged(f.Stamp.Room, f.A1, f.B2, 1, true, f.Now), "Unarmed stock callback was eligible for the planned guard.");
            plan.AcknowledgeCheckpoint(plan.PlanId, f.B1, f.Stamp, f.Now);
            plan.AcknowledgeCheckpoint(plan.PlanId, f.B2, f.Stamp, f.Now);
            Check(plan.AuthorizeMasterRequest(plan.PlanId, f.A1, f.Stamp.Room, f.Now), "Failed preparing a handoff fixture.");
            return plan;
        }

        var plan = Armed();
        Check(!plan.ObserveMasterChanged(Guid.NewGuid(), f.A1, f.B2, 1, true, f.Now) && plan.Phase == HandoffPhase.AwaitingMaster,
            "A callback from another room affected the handoff.");
        Check(!plan.ObserveMasterChanged(f.Stamp.Room, f.A1, f.B2, 1, false, f.Now) && plan.Phase == HandoffPhase.RecoveryRequired,
            "Automatic election after the old host vanished was treated as planned.");
        Check(!plan.CanDepart(f.A1), "A failed handoff released the outgoing crew.");

        plan = Armed();
        Check(!plan.ObserveMasterChanged(f.Stamp.Room, f.A1, f.B1, 1, true, f.Now) && plan.Phase == HandoffPhase.RecoveryRequired,
            "An unexpected master passed the planned guard.");
        plan = Armed();
        Check(plan.Expired(f.Now.AddMinutes(2)) && !plan.CanDepart(f.A1), "Timeout advanced the outgoing crew.");
    }

    public static void ReopenFailures()
    {
        var f = new Trial();
        f.ArriveAll();
        var departure = f.CloseEmpty(f.B1, f.TruckB);
        var contents = File.ReadAllBytes(f.SaveA.Path);
        var beforeB = f.SaveB.ReadStamp();
        File.WriteAllBytes(f.SaveA.Path, contents.Take(12).ToArray());
        Check(f.Plan(departure, f.A1, f.Peers) is null, "A truncated fixture save passed the handoff gate.");
        File.WriteAllBytes(f.SaveA.Path, File.ReadAllBytes(f.SaveB.Path));
        Check(f.Plan(departure, f.A1, f.Peers) is null && f.SaveB.ReadStamp() == beforeB, "A cross-run replacement passed the handoff gate.");
        File.WriteAllBytes(f.SaveA.Path, contents);
        var planId = Guid.NewGuid();
        Check(f.CheckpointA.Reopen(f.Stamp.Encounter, f.Stamp.Room, planId) is not null, "Restored disposable file did not reopen.");
        var stale = f.CheckpointA.Reopen(f.Stamp.Encounter, f.Stamp.Room, planId)!.Value;
        var other = f.CheckpointB.Reopen(f.Stamp.Encounter, f.Stamp.Room, planId)!.Value;
        Check(f.Transfer.PrepareHandoff(f.Authority, [departure], Guid.NewGuid(), f.A1, f.Peers, f.Stamp,
            [stale, other], f.Now, f.Now.AddSeconds(30)) is null, "An old handoff challenge could be replayed.");

        var torn = RunSaveFile.ReadStable(f.SaveA.Path, () =>
        {
            f.SaveA.WriteDifferentRevision();
            return stale.Boundary.Save.StateDigest;
        });
        Check(torn is null && f.Plan(departure, f.A1, f.Peers) is null, "A revision changed during reopen and still passed.");
        f.SaveA.RestoreGenerated();
        Check(f.Plan(departure, f.A1, f.Peers) is not null, "An independently restored origin remained blocked.");
        f.AssertOriginalSaves();
    }

    public static void ReopenFixture(string folder)
    {
        var expected = ReadSeals("captured.json");
        Check(ReadSeals("verified.json") == expected, "The saved return receipts differ from the captured origins.");
        var a = Reopen("A", expected.A);
        var b = Reopen("B", expected.B);
        Check(a.Origin != b.Origin, "The recorded fixture reopened the same run twice.");
        Console.WriteLine($"REOPENED A level {a.Level}, balance {a.Currency}, {a.Members.Count} saved members");
        Console.WriteLine($"REOPENED B level {b.Level}, balance {b.Currency}, {b.Members.Count} saved members");

        FixtureSeals ReadSeals(string name) => JsonSerializer.Deserialize<FixtureSeals>(File.ReadAllText(Path.Combine(folder, name))) ??
            throw new InvalidDataException("Fixture save seals are missing.");

        RunSnapshot Reopen(string label, RunSaveStamp stamp)
        {
            var path = Path.Combine(folder, label + DisposableRunFiles.Extension);
            RunSnapshot? snapshot = null;
            var observed = RunSaveFile.ReadStable(path, () =>
            {
                snapshot = DisposableRunFiles.Open(path);
                return snapshot.Fingerprint();
            });
            Check(observed == stamp, $"Fixture {label} changed after its verified return.");
            return snapshot!;
        }
    }

    private sealed record FixtureSeals(RunSaveStamp A, RunSaveStamp B);

    public static void PhotonRoomOptions()
    {
        var room = new PrivateRoom(Guid.NewGuid(), Guid.NewGuid(), "test-region", 2);
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var approved = new Dictionary<Guid, string> { [a] = "test-A", [b] = "test-B" };
        var create = new RoomLeg(RoomMove.Create, room, new[] { a, b });
        var op = PhotonRoomContract.Prepare(create, a, room.Region, approved)!;
        Check(!op.RoomOptions.IsVisible && op.RoomOptions.IsOpen && op.RoomOptions.MaxPlayers == 2 &&
            op.RoomOptions.PlayerTtl == 0 && op.RoomOptions.EmptyRoomTtl == 0 && op.RoomOptions.CleanupCacheOnLeave &&
            op.RoomOptions.PublishUserId && op.RoomOptions.CustomRoomPropertiesForLobby.Length == 0 &&
            op.ExpectedUsers.SequenceEqual(new[] { approved[b] }), "Private Photon room options or slot reservation differed.");
        var join = PhotonRoomContract.Prepare(create with { Move = RoomMove.Join }, b, room.Region, approved)!;
        Check(join.RoomName == op.RoomName && join.RoomOptions is null && join.ExpectedUsers is null, "Join changed the room contract or its reservations.");
        var reconnect = PhotonRoomContract.Prepare(create, a, room.Region, approved, reserveDisconnectedSeats: true)!;
        Check(reconnect.RoomOptions.PlayerTtl == EncounterReconnect.SeatLifetimeMs &&
            reconnect.RoomOptions.EmptyRoomTtl == EncounterReconnect.SeatLifetimeMs &&
            !reconnect.RoomOptions.IsVisible && reconnect.RoomOptions.CleanupCacheOnLeave,
            "An encounter should retain inactive seats and keep its private admission rules.");
        Check(PhotonRoomContract.Prepare(create, b, "other-region", approved) is null, "Wrong Photon region was accepted.");
        Check(PhotonRoomContract.Prepare(create, a, room.Region, new Dictionary<Guid, string> { [a] = "same", [b] = "same" }) is null,
            "Duplicate authenticated IDs got separate seats.");

        var echo = new Room(op.RoomName, op.RoomOptions, false);
        var actualIds = approved.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);
        echo.StorePlayer(new Actor(4, approved[a]));
        Check(PhotonRoomContract.VerifyRoster(echo, room, room.Region, actualIds) is null, "A reserved slot passed as an actual member.");
        echo.StorePlayer(new Actor(8, "foreign"));
        Check(PhotonRoomContract.VerifyRoster(echo, room, room.Region, actualIds) is null, "An unapproved actor passed the roster gate.");
        echo.StorePlayer(new Actor(8, approved[b], inactive: true));
        Check(PhotonRoomContract.VerifyRoster(echo, room, room.Region, actualIds) is null, "An inactive actor passed the active roster gate.");
        Check(PhotonRoomContract.ReadActors(echo, actualIds, allowInactive: true)?[b].IsInactive == true,
            "Reconnect identity checks must distinguish reserved actors from active admission.");
        echo.StorePlayer(new Actor(8, approved[b]));
        var verified = PhotonRoomContract.VerifyRoster(echo, room, room.Region, actualIds);
        Check(verified?[a].ActorNumber == 4 && verified[b].ActorNumber == 8, "Actual Photon room membership was not mapped back to stable member IDs.");
        Check(PhotonRoomContract.VerifyRoster(echo, room with { Encounter = Guid.NewGuid() }, room.Region, actualIds) is null, "An unrelated encounter room passed.");
    }

    public static void ReconnectReservation()
    {
        var host = new EncounterSeat(4, "verified-host");
        var guest = new EncounterSeat(8, "verified-guest");
        var start = DateTimeOffset.UnixEpoch;
        var reservation = new EncounterReconnect([host, guest], host.Actor);
        var inactiveGuest = guest with { Inactive = true };
        Check(reservation.Matches([host, inactiveGuest], requireActive: false) &&
            !reservation.Matches([host, inactiveGuest], requireActive: true) &&
            reservation.Matches([host, guest], requireActive: true) &&
            !reservation.Matches([host, guest with { Actor = 9 }], requireActive: false) &&
            !reservation.Matches([host, guest with { User = host.User }], requireActive: false) &&
            !reservation.Matches([host], requireActive: false),
            "Only the original authenticated actor may reclaim its seat, and all seats must return before release.");
        reservation.Begin(start);
        reservation.Begin(start.AddSeconds(15));
        Check(!reservation.Expired(start.AddSeconds(31)) && reservation.Expired(start + EncounterReconnect.AttemptWindow),
            "A repeated disconnect must not extend the hold.");
        reservation.Finish();
        Check(reservation.Deadline is null, "A verified reconnect must clear its deadline.");

        var probe = new PrivateControlPacket(PrivateControlKind.ReconnectCheck, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            2, new string('A', 64), LedgerRevision: 12);
        foreach (var kind in new[] { PrivateControlKind.ReconnectCheck, PrivateControlKind.ReconnectSeen, PrivateControlKind.ReconnectRelease })
        {
            var packet = probe with { Kind = kind };
            Check(PrivateControlPacket.Decode(packet.Encode()) == packet && PrivateControlPacket.Decode(packet.Encode()[..^1]) is null,
                "A reconnect proof must retain the encounter, wave, authority epoch and extraction revision.");
        }
    }

    public static void PinnedReconnectBindings(string managed, string plugin)
    {
        using var sdk = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "PhotonUnityNetworking.dll"));
        using var stock = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Assembly-CSharp.dll"));
        using var mod = AssemblyDefinition.ReadAssembly(plugin);
        var pun = sdk.MainModule.GetType("Photon.Pun.PhotonNetwork");
        var fixture = mod.MainModule.GetType("Rivals.Plugin.PhotonTransferFixture");
        static bool Calls(MethodDefinition method, string name) => method.Body.Instructions
            .Any(instruction => instruction.Operand is MethodReference call && call.Name == name);
        Check(Calls(pun.Methods.Single(method => method.Name == "OnClientStateChanged"), "LeftRoomCleanup") &&
            Calls(pun.Methods.Single(method => method.Name == "LeftRoomCleanup"), "LocalCleanupAnythingInstantiated") &&
            pun.Methods.Any(method => method.Name == "NetworkInstantiate" && method.Parameters.Count == 2 &&
                method.Parameters[0].ParameterType.FullName == "ExitGames.Client.Photon.Hashtable") &&
            pun.Methods.Any(method => method.Name == "ExecuteRpc"),
            "The pinned Photon SDK must expose the local cleanup and cache replay hooks.");
        Check(stock.MainModule.GetType("NetworkManager").Methods.Any(method => method.Name == "OnDisconnected") &&
            stock.MainModule.GetType("NetworkConnect").Methods.Any(method => method.Name == "OnJoinedRoom") &&
            Calls(fixture.Methods.Single(method => method.Name == "PollEncounterReconnect"), "ReconnectAndRejoin") &&
            !Calls(fixture.Methods.Single(method => method.Name == "PollEncounterReconnect"), "JoinRoom") &&
            Calls(fixture.Methods.Single(method => method.Name == "BindRejoinedRoom"), "ObserveBoundArrival"),
            "A reconnect must use the existing seat and the original save boundary instead of a fresh room join.");
    }

    private sealed class Actor : Player
    {
        public Actor(int actor, string fixtureId, bool inactive = false) : base("Fixture", actor, false,
            new Hashtable { [(byte)253] = fixtureId, [(byte)254] = inactive }) { }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class Trial
    {
        public DateTimeOffset Now { get; } = DateTimeOffset.UnixEpoch;
        public Guid A1 { get; } = Guid.NewGuid();
        public Guid A2 { get; } = Guid.NewGuid();
        public Guid B1 { get; } = Guid.NewGuid();
        public Guid B2 { get; } = Guid.NewGuid();
        public Guid TruckA { get; } = Guid.NewGuid();
        public Guid TruckB { get; } = Guid.NewGuid();
        public OriginParty PartyA { get; }
        public OriginParty PartyB { get; }
        public OriginBoundary OriginA { get; }
        public OriginBoundary OriginB { get; }
        public OriginCheckpoint CheckpointA { get; }
        public OriginCheckpoint CheckpointB { get; }
        public DisposableRunFiles SaveA { get; }
        public DisposableRunFiles SaveB { get; }
        public PrivateTransfer Transfer { get; }
        public DepartureAuthority Authority { get; }
        public WorldStamp Stamp { get; }
        public TruckInterior Interior { get; } = new(-2, 0, 0, 2, 2, 4);
        public HandoffPeer[] Peers => [new(A1, true), new(A2, true), new(B1, false), new(B2, true)];

        public Trial()
        {
            const string digest = "FIXTURE";
            PartyA = new OriginParty(Guid.NewGuid(), Guid.NewGuid(), A1, 4, "trial", [new(A1, digest), new(A2, digest)]);
            PartyB = new OriginParty(Guid.NewGuid(), Guid.NewGuid(), B1, 9, "trial", [new(B1, digest), new(B2, digest)]);
            var folder = Directory.CreateDirectory(Path.Combine(FixtureRoot, $"trial-{Guid.NewGuid():N}")).FullName;
            SaveA = new DisposableRunFiles(folder, PartyA, "A", 4, 17);
            SaveB = new DisposableRunFiles(folder, PartyB, "B", 9, 72);
            Check(OriginCheckpoint.Capture(PartyA, B1, Guid.NewGuid(), SaveA.ReadStamp) is null, "Foreign origin host captured a checkpoint.");
            CheckpointA = OriginCheckpoint.Capture(PartyA, A1, Guid.NewGuid(), SaveA.ReadStamp)!;
            CheckpointB = OriginCheckpoint.Capture(PartyB, B1, Guid.NewGuid(), SaveB.ReadStamp)!;
            OriginA = CheckpointA.Boundary;
            OriginB = CheckpointB.Boundary;
            File.WriteAllText(Path.Combine(folder, "captured.json"), JsonSerializer.Serialize(new FixtureSeals(OriginA.Save, OriginB.Save)));
            var offer = PrivateOffer.Create(Guid.NewGuid(), Now, Now.AddSeconds(30), 2, 4, new HashSet<string> { digest }, PartyA, PartyB).Offer!;
            foreach (var party in offer.Parties)
                foreach (var member in party.Members)
                    Check(offer.Acknowledge(offer.Id, member.Id, party.RosterRevision, digest, true, Now), "Offer acknowledgement failed.");
            Check(PrivateTransfer.Prepare(offer, A1, Guid.NewGuid(), [OriginA, OriginB with { SaveAuthority = A1 }], Now) is null,
                "An origin anchor from a foreign save authority was accepted.");
            Transfer = PrivateTransfer.Prepare(offer, A1, Guid.NewGuid(), [OriginA, OriginB], Now)!;
            Check(PrivateTransfer.Prepare(offer, A1, Guid.NewGuid(), [OriginA, OriginB], Now) is null, "An offer armed two transfers.");
            Authority = new DepartureAuthority(new EncounterRoster(offer.Id, [(A1, PartyA.Id), (A2, PartyA.Id), (B1, PartyB.Id), (B2, PartyB.Id)],
                [(TruckA, PartyA.Id), (TruckB, PartyB.Id)]));
            Stamp = new WorldStamp(offer.Id, Transfer.EncounterRoom.Id, Guid.NewGuid(), 1, 13, new string('E', 64));
        }

        public Guid[] Ids(OriginParty party) => party.Members.Select(member => member.Id).ToArray();
        public RoomArrival Arrival(PrivateRoom room) => new(room.Id, room.Region, true, true, true);
        public Body[] Bodies(Life? occupant) => [.. Ids(PartyA).Concat(Ids(PartyB)).Select(id =>
            new Body(new Life(id, 1), LifeState.Alive, 0, 1, occupant?.Member == id ? 1 : 8))];

        public void ReachMaster(Guid member, OriginBoundary origin)
        {
            Check(Transfer.BeginLeavingOrigin(member, origin.OriginRoom, true, Now), "Verified scene and save fence did not allow leaving origin.");
            Check(!Transfer.ObserveMasterService(member, PartyA.Region, false), "A callback still in the old room advanced the leg.");
            Check(Transfer.ObserveMasterService(member, PartyA.Region, true), "Master service callback did not complete the leave.");
        }

        public void ArriveAll()
        {
            foreach (var party in new[] { PartyA, PartyB })
                foreach (var id in Ids(party))
                    ReachMaster(id, party == PartyA ? OriginA : OriginB);
            Check(Transfer.BeginEncounterRoomOperation(B1, Now) is null, "A non-creator joined before the room existed.");
            var room = Transfer.EncounterRoom;
            foreach (var id in new[] { A1, A2, B1, B2 })
            {
                Check(Transfer.BeginEncounterRoomOperation(id, Now)?.Move == (id == A1 ? RoomMove.Create : RoomMove.Join), "Wrong room operation.");
                Check(!Transfer.ObserveEncounterArrival(id, Arrival(room) with { OriginSteamBindingVerified = false }, Now),
                    "Photon join overwrote the independently required Steam binding.");
                Check(Transfer.ObserveEncounterArrival(id, Arrival(room), Now), "Actual marked private room did not complete arrival.");
            }
            var roster = PartyA.Members.Concat(PartyB.Members);
            Check(!Transfer.VerifyEncounterRoster(room.Id, false, roster, Now), "An open room released generation.");
            Check(Transfer.VerifyEncounterRoster(room.Id, true, roster, Now), "Final closed room roster was not verified.");
        }

        public Departure CloseEmpty(Guid member, Guid truck, DepartureAuthority? authority = null)
        {
            authority ??= Authority;
            var departure = authority.Request(member, truck, Guid.NewGuid(), true)!;
            Check(authority.Latch(departure, true, true, Interior, Bodies(null)) is not null &&
                authority.StartTransition(departure) is not null, "Empty fixture truck could not advance.");
            return departure;
        }

        public DepartureHandoff? Plan(Departure departure, Guid master, IEnumerable<HandoffPeer> peers, DepartureAuthority? authority = null)
        {
            authority ??= Authority;
            var planId = Guid.NewGuid();
            var proofs = new List<OriginVerification>();
            foreach (var saved in new[] { CheckpointA, CheckpointB })
            {
                if (Transfer.RouteOf(saved.Boundary.SaveAuthority) != MemberRoute.Encounter)
                    continue;
                if (saved.Reopen(Stamp.Encounter, Stamp.Room, planId) is not { } reopened)
                    return null;
                proofs.Add(reopened);
            }
            return Transfer.PrepareHandoff(authority, [departure], planId, master, peers, Stamp with { Epoch = authority.Epoch },
                proofs, Now, Now.AddSeconds(30));
        }

        public bool RetainUnmoved(OriginParty party, OriginCheckpoint checkpoint)
        {
            var room = checkpoint.Boundary.OriginRoom;
            return Transfer.IssueReopenChallenge(party.Id, party.SaveAuthority, room) is { } challenge &&
                checkpoint.Reopen(Stamp.Encounter, room, challenge) is { } proof &&
                Transfer.RetainUnmovedOrigin(party.Id, party.SaveAuthority, room, Ids(party), proof);
        }

        public void Return(OriginParty party, DepartureHandoff? handoff, bool changeBeforeReopen = false)
        {
            var anchor = party == PartyA ? OriginA : OriginB;
            var other = party == PartyA ? OriginB : OriginA;
            var ownCheckpoint = party == PartyA ? CheckpointA : CheckpointB;
            var rivalCheckpoint = party == PartyA ? CheckpointB : CheckpointA;
            var ids = Ids(party);
            Check(Transfer.PlanReturn(party.Id, other.SaveAuthority, Guid.NewGuid(), handoff) is null, "Rival authority could plan a return.");
            Check(Transfer.PlanReturn(party.Id, party.SaveAuthority, anchor.OriginRoom, handoff) is null, "Returned to a potentially emptied original room.");
            var room = Transfer.PlanReturn(party.Id, party.SaveAuthority, Guid.NewGuid(), handoff)!.Value;
            foreach (var id in ids)
            {
                var state = Transfer.RouteOf(id);
                if (state != MemberRoute.MasterForReturn)
                {
                    Check(Transfer.BeginLeavingForReturn(id, state == MemberRoute.Origin ? anchor.OriginRoom : Transfer.EncounterRoom.Id),
                        "Crew could not leave its current bound room.");
                    Check(Transfer.ObserveMasterService(id, room.Region, true), "Return could not start outside the shared room.");
                }

                var request = Transfer.BeginReturnRoomOperation(id);
                Check(request?.Move == (id == party.SaveAuthority ? RoomMove.Create : RoomMove.Join) && request.Value.Members.ToHashSet().SetEquals(ids),
                    "Return room admitted a foreign roster or wrong creator.");
                Check(!Transfer.ObserveReturnArrival(id, Arrival(Transfer.EncounterRoom)), "An encounter arrival counted as a private return.");
                Check(Transfer.ObserveReturnArrival(id, Arrival(room)), "Member could not rejoin the private origin.");
            }

            var challenge = Transfer.IssueReopenChallenge(party.Id, party.SaveAuthority, room.Id)!.Value;
            if (changeBeforeReopen)
            {
                var source = party == PartyA ? SaveA : SaveB;
                source.WriteDifferentRevision();
                Check(ownCheckpoint.Reopen(Stamp.Encounter, room.Id, challenge) is null && !Transfer.OriginVerifiedFor(party.SaveAuthority),
                    "A save written during the encounter released the origin fence.");
                source.RestoreGenerated();
            }
            var wrong = rivalCheckpoint.Reopen(Stamp.Encounter, room.Id, challenge)!.Value;
            var correct = ownCheckpoint.Reopen(Stamp.Encounter, room.Id, challenge)!.Value;
            Check(!Transfer.VerifyReturn(party.Id, party.SaveAuthority, room.Id, ids, wrong), "A foreign reopened run was accepted.");
            Check(!Transfer.VerifyReturn(party.Id, party.SaveAuthority, room.Id, ids.Append(other.SaveAuthority), correct),
                "Return admitted a rival.");
            Check(!Transfer.OriginVerifiedFor(party.SaveAuthority), "The stock fence could release before reopening verification.");
            Check(Transfer.VerifyReturn(party.Id, party.SaveAuthority, room.Id, ids, correct), "Reopened origin was not verified.");
            Check(Transfer.OriginVerifiedFor(party.SaveAuthority) && Transfer.ReturnRoomFor(party.SaveAuthority) == room,
                "The verified origin could not release its local transition fence.");
            Check(!Transfer.VerifyReturn(party.Id, party.SaveAuthority, room.Id, ids, correct), "A verified origin was reopened twice.");
        }

        public void AssertOriginalSaves()
        {
            var a = SaveA.Open();
            var b = SaveB.Open();
            Check(a.Origin == PartyA.OriginRun && b.Origin == PartyB.OriginRun && a.Level == 4 && b.Level == 9 &&
                a.Members.Count == 3 && b.Members.Count == 3 && a.Equipment.Single(slot => slot.Holder == A1).Charge == 17 &&
                b.Equipment.Single(slot => slot.Holder == B1).Charge == 72 && SaveA.ReadStamp() == OriginA.Save && SaveB.ReadStamp() == OriginB.Save,
                "The saved crew, absent member, progression or same-name tool charges changed.");
        }

        public void RecordVerifiedFixture()
        {
            var folder = Path.GetDirectoryName(SaveA.Path)!;
            var reopenedA = SaveA.ReadStamp()!.Value;
            var reopenedB = SaveB.ReadStamp()!.Value;
            File.WriteAllText(Path.Combine(folder, "verified.json"), JsonSerializer.Serialize(new FixtureSeals(reopenedA, reopenedB)));
            Console.WriteLine($"DISPOSABLE FIXTURE {folder}");
        }
    }
}
