using Mono.Cecil;
using Mono.Cecil.Cil;
using Rivals.Rules;

internal static class CrewLifeChecks
{
    public static void BeamsAndRescues()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var room = new PrivateRoom(Guid.NewGuid(), Guid.NewGuid(), "private", 3);
        Need(CrewRescue.Beam(a, b, true, true, true, false) == TruckBeamTarget.Hostile &&
            CrewRescue.Beam(a, a, true, true, true, false) == TruckBeamTarget.Friendly &&
            CrewRescue.Beam(b, b, true, true, false, false) == TruckBeamTarget.None &&
            CrewRescue.Beam(a, b, true, true, true, true) == TruckBeamTarget.None &&
            CrewRescue.Beam(a, b, false, true, true, false) == TruckBeamTarget.None &&
            CrewRescue.Beam(a, b, true, false, true, false) == TruckBeamTarget.None &&
            CrewRescue.BeamAmount(0) == 50 && CrewRescue.BeamAmount(1) == 35 && CrewRescue.BeamAmount(2) == 25,
            "Beam rules lost their truck-local activation, target, once-only, or stock amount.");
        var pulse = new CrewBeamPulse(room.Encounter, room.Id, a, 1030, TruckBeamTarget.Hostile);
        Need(CrewBeamPulse.Decode(pulse.Encode(), room) == pulse &&
            CrewBeamPulse.Decode(pulse.Encode(), room with { Id = Guid.NewGuid() }) is null &&
            CrewBeamPulse.Decode((pulse with { Effect = TruckBeamTarget.None }).Encode(), room) is null,
            "A malformed or foreign beam pulse was accepted.");

        var leader = Guid.NewGuid();
        var teammate = Guid.NewGuid();
        var rescuer = Guid.NewGuid();
        var truckA = Guid.NewGuid();
        var truckB = Guid.NewGuid();
        var roster = new EncounterRoster(room.Encounter, [(leader, a), (teammate, a), (rescuer, b)], [(truckA, a), (truckB, b)]);
        var authority = new DepartureAuthority(roster);
        Body Sample(Guid member, LifeState state) => new(new Life(member, 1), state, 0, 0, 0);
        var downed = new[] { Sample(leader, LifeState.Dead), Sample(teammate, LifeState.Dead) };
        Need(CrewRescue.FullyDowned(downed.Select(body => body.State)) &&
            !CrewRescue.FullyDowned([LifeState.Dead, LifeState.Unknown]) &&
            authority.ResolveCrewLoss(leader, truckA, Guid.NewGuid(), [downed[0], Sample(teammate, LifeState.Alive)]) is null &&
            authority.ResolveCrewLoss(rescuer, truckA, Guid.NewGuid(), downed) is null,
            "A revive, incomplete death or rival request could settle the crew's loss.");
        var attempt = Guid.NewGuid();
        var loss = authority.ResolveCrewLoss(leader, truckA, attempt, downed);
        Need(loss is { CrewLost: true, Phase: DeparturePhase.Transition } && loss.Pending.Count == 0 &&
            loss.TravelRoster.ToHashSet().SetEquals([leader, teammate]) && authority.ResolveCrewLoss(leader, truckA, attempt, downed) is null,
            "A verified loss tried to latch a truck, include a rival, or resolve twice.");
        var lossRequest = new PrivateControlPacket(PrivateControlKind.CrewSurrenderAccepted, room.Encounter, room.Id, attempt, 1,
            Target: a, VoteRevision: 1, VoteTime: 1234);
        Need(PrivateControlPacket.Decode(lossRequest.Encode()) == lossRequest, "The consented loss packet did not round trip.");
        var stamp = new WorldStamp(room.Encounter, room.Id, Guid.NewGuid(), 1, 1, new string('C', 64));
        var now = DateTimeOffset.UnixEpoch;
        var handoff = DepartureHandoff.Prepare(authority, [loss!], attempt, leader,
            [new(leader, false), new(teammate, false), new(rescuer, true)], stamp, now, now.AddSeconds(10));
        Need(handoff?.Successor == rescuer && handoff.Phase == HandoffPhase.Preparing && !handoff.CanDepart(leader),
            "A defeated host could leave ahead of the survivor's handoff.");
        var plan = handoff!;
        Need(plan.AcknowledgeCheckpoint(attempt, rescuer, stamp, now) &&
            plan.AuthorizeMasterRequest(attempt, leader, room.Id, now) &&
            plan.AcknowledgeMasterGuard(leader, 1, now) && plan.AcknowledgeMasterGuard(teammate, 1, now) &&
            plan.AcknowledgeMasterGuard(rescuer, 1, now) && plan.ClaimMasterCommand(leader, now) &&
            plan.ObserveMasterChanged(room.Id, leader, rescuer, 1, true, now) && !plan.CanDepart(teammate) &&
            plan.AcknowledgeContinuity(attempt, rescuer, new(stamp, plan.SuccessorEpoch, true, true, true, true), now) &&
            plan.CanDepart(leader) && plan.CanDepart(teammate) && !plan.CanDepart(rescuer),
            "Only the surrendered crew may leave after the rival becomes master and verifies the same world.");
        var alreadySurviving = DepartureHandoff.Prepare(authority, [loss!], attempt, rescuer,
            [new(leader, false), new(teammate, false), new(rescuer, true)], stamp, now, now.AddSeconds(10));
        Need(alreadySurviving is { Phase: HandoffPhase.Released } && alreadySurviving.Successor == rescuer &&
            alreadySurviving.CanDepart(leader) && !alreadySurviving.CanDepart(rescuer),
            "A non-host surrender must keep the living crew's current host and mission.");
        var payout = new CrewSettlement(room.Encounter, a, Guid.NewGuid(), attempt, 1, 0, 10000, 0, 0, stamp.Digest, CrewLost: true);
        Need(payout.Valid && new NativeRunProgress(0, 16, 24, 3, 0).Apply(payout) is null &&
            new OriginSceneQuorum(room with { Seats = 2 }, leader, payout, 0, [leader, teammate]).Packet(PrivateControlKind.ShopOffered).Level == 0,
            "A failed run gained progress or could not take the isolated stock arena route.");
    }

    public static void SurrenderVote()
    {
        var crew = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var teammate = Guid.NewGuid();
        var third = Guid.NewGuid();
        var rival = Guid.NewGuid();
        var id = Guid.NewGuid();
        var even = new CrewSurrenderVote(id, [owner, teammate]);
        Need(even.Needed == 1 && even.MatchesRoster([teammate, owner]) && !even.MatchesRoster([owner]) &&
            !even.CanPass(100) && !even.Start(1, 30_100),
            "A round must freeze the crew roster and wait for 50 percent.");
        Need(!even.Cast(rival, 1, true) && even.Cast(teammate, 1, true) && even.HasThreshold &&
            even.Start(1, 30_100) && !even.Start(1, 31_000) && !even.CanPass(30_099) && even.CanPass(30_100),
            "A non-owner's exact 50 percent must pass only after the original 30-second timer.");
        Need(even.Cast(teammate, 2, false) && !even.Cast(teammate, 1, true) && !even.Cast(teammate, 2, true) &&
            even.Yes == 0 && even.Deadline is null && !even.CanPass(30_100) &&
            even.Cast(teammate, 3, true) && !even.Start(1, 30_100) && even.Start(2, 45_000) &&
            !even.CanPass(30_100),
            "Retraction below half must cancel the timer, reject delayed ballots and timing commands, and permit a fresh countdown.");
        Need(even.Cast(owner, 1, true) && even.CanPass(15_100),
            "A unanimous vote must finish immediately during a countdown.");
        var odd = new CrewSurrenderVote(Guid.NewGuid(), [owner, teammate, third]);
        Need(odd.Id != even.Id && odd.Needed == 2 && odd.Yes == 0 && odd.Cast(third, 1, true) &&
            !odd.HasThreshold && !odd.Start(1, 30_100) && odd.Deadline is null && !odd.CanPass(int.MaxValue - 100) &&
            odd.Cast(owner, 1, true) && odd.Start(1, unchecked(int.MaxValue - 100 + CrewSurrenderVote.WindowMilliseconds)) &&
            odd.MillisecondsRemaining(int.MaxValue - 100) == CrewSurrenderVote.WindowMilliseconds &&
            odd.CanPass(unchecked(int.MaxValue - 100 + CrewSurrenderVote.WindowMilliseconds)),
            "A new round must discard old votes, wait indefinitely below two of three, and handle the Photon clock wrap.");
        var fourth = Guid.NewGuid();
        var four = new CrewSurrenderVote(Guid.NewGuid(), [owner, teammate, third, fourth]);
        Need(four.Cast(owner, 1, true) && four.Cast(teammate, 1, true) && four.Start(1, 30_100) &&
            four.Cast(third, 1, true) && four.Cast(teammate, 2, false) && four.Yes == 2 &&
            four.Deadline == 30_100 && four.ThresholdRevision == 1,
            "Retraction must keep the original countdown when the crew still has at least half.");
        var single = new CrewSurrenderVote(Guid.NewGuid(), [teammate]);
        Need(single.Cast(teammate, 1, true) && single.CanPass(100),
            "A single-member crew votes unanimously.");

        var room = Guid.NewGuid();
        var encounter = Guid.NewGuid();
        var ballot = new PrivateControlPacket(PrivateControlKind.CrewSurrenderBallot, encounter, room, id, 9,
            Target: crew, VoteRevision: 2, VoteYes: false);
        var start = new PrivateControlPacket(PrivateControlKind.CrewSurrenderStarted, encounter, room, id, 9,
            Target: crew, VoteRevision: 1, VoteTime: int.MinValue);
        var accept = start with { Kind = PrivateControlKind.CrewSurrenderAccepted, VoteTime = 30_100 };
        var invalid = ballot.Encode();
        invalid[^1] = 2;
        Need(PrivateControlPacket.Decode(ballot.Encode()) == ballot && PrivateControlPacket.Decode(invalid) is null &&
            PrivateControlPacket.Decode(start.Encode()) == start && PrivateControlPacket.Decode(accept.Encode()) == accept &&
            PrivateControlPacket.Decode(accept.Encode()[..^1]) is null,
            "A ballot withdrawal and timestamp must round-trip in a bounded, validated packet.");
    }

    public static void ReviveResetsSurrenderVote()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var otherCrew = new CrewSurrenderVote(Guid.NewGuid(), [Guid.NewGuid()], 7);
        var round = new CrewSurrenderVote(Guid.NewGuid(), [a, b], 7);
        Need(round.Cast(a, 1, true) && round.Start(1, 30_100) && !round.ObserveRevival(7) &&
            round.ObserveRevival(8) && round.Cancelled && round.Yes == 0 && round.Deadline is null &&
            !round.Cast(b, 1, true) && !round.Start(1, 30_100) && !round.CanPass(30_100) &&
            !otherCrew.Cancelled, "A confirmed revive must immediately erase only that crew's votes and deadline.");
        var lateOpening = new CrewSurrenderVote(round.Id, [a, b], 7);
        var nextWipe = new CrewSurrenderVote(Guid.NewGuid(), [a, b], 8);
        Need(lateOpening.ObserveRevival(8) && !lateOpening.Cast(a, 2, true) &&
            nextWipe.Id != round.Id && !nextWipe.ObserveRevival(8) &&
            nextWipe.VoteOf(a).Revision == 0 && nextWipe.Yes == 0 && nextWipe.Deadline is null &&
            nextWipe.Cast(a, 1, true) && nextWipe.Start(1, 60_300) && !nextWipe.CanPass(30_100),
            "A delayed opening must be invalidated, and a later wipe must use a fresh, empty round.");

        var packet = new PrivateControlPacket(PrivateControlKind.CrewSurrenderOpened, Guid.NewGuid(), Guid.NewGuid(),
            nextWipe.Id, 1, Target: Guid.NewGuid(), VoteRevision: 8);
        Need(PrivateControlPacket.Decode(packet.Encode()) == packet && PrivateControlPacket.Decode(packet.Encode()[..^1]) is null,
            "The opening packet must carry the crew's confirmed revival revision.");
    }

    public static void PinnedSurrenderMenu(string managed, string plugin)
    {
        using var game = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Assembly-CSharp.dll"));
        using var mod = AssemblyDefinition.ReadAssembly(plugin);
        Need(game.MainModule.GetType("MenuPageEsc").Fields.Any(field => field.Name == "quitButton") &&
            game.MainModule.GetType("MenuPageTwoOptions").Fields.Any(field => field.Name == "bodyTextMesh"),
            "Re-audit the stock pause menu and two-option popup.");
        var menu = mod.MainModule.GetType("Rivals.Plugin.CrewSurrenderMenu");
        var methods = menu.Methods.Where(method => method.HasBody).SelectMany(method => method.Body.Instructions).ToArray();
        Need(methods.Any(i => i.Operand is MethodReference { Name: "CloneButton" }) &&
            methods.Any(i => i.Operand is MethodReference { Name: "OpenDialog" }) &&
            methods.Any(i => i.Operand is MethodReference { Name: "BindButton" }) &&
            methods.Any(i => i.Operand is string label && label == "Retract vote") &&
            methods.All(i => i.Operand is not MethodReference { DeclaringType.FullName: "UnityEngine.GUI" }),
            "Surrender must use the native pause button and dialog, with an explicit retract action.");
        var transfer = mod.MainModule.GetType("Rivals.Plugin.PhotonTransferFixture");
        var life = mod.MainModule.GetType("Rivals.Plugin.StockCrewLife");
        var cast = transfer.Methods.Single(method => method.Name == "ToggleSurrenderVote");
        var record = transfer.Methods.Single(method => method.Name == "RecordCrewLoss");
        Need(cast.Body.Instructions.Any(i => i.Operand is MethodReference { Name: "SendToRoom" }) &&
            record.Body.Instructions.Any(i => i.Operand is MethodReference { Name: "Cast" }) &&
            record.Body.Instructions.Any(i => i.Operand is MethodReference { Name: "CanPass" }) &&
            transfer.Methods.Single(method => method.Name == "PrepareHandoff").Body.Instructions.Any(i =>
                i.Operand is FieldReference { Name: "lossDeparture" }) &&
            record.Body.Instructions.All(i => i.Operand is not MethodReference { Name: "get_SaveAuthority" }),
            "Votes must reach the guarded room path with their authenticated participant identity and a crew tally.");
        Need(life.Methods.Single(method => method.Name == "AfterReviveRpc").Body.Instructions.Any(i =>
                i.Operand is FieldReference { Name: "crewRevived" }) &&
            transfer.Methods.Single(method => method.Name == "InvalidateSurrenderOnRevive").Body.Instructions.Any(i =>
                i.Operand is MethodReference { Name: "ObserveRevival" }) &&
            record.Body.Instructions.Any(i => i.Operand is MethodReference { Name: "RevivalRevision" }),
            "A native revival must immediately cancel its crew vote and fence delayed openings.");
    }

    public static void PinnedStockBindings(string managed)
    {
        using var game = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Assembly-CSharp.dll"));
        MethodDefinition Method(string type, string name) => game.MainModule.GetType(type).Methods.Single(method => method.Name == name);
        int Reads(MethodDefinition method, string name) => method.Body.Instructions.Count(instruction =>
            (instruction.OpCode == OpCodes.Ldfld || instruction.OpCode == OpCodes.Ldsfld) &&
            instruction.Operand is FieldReference field && field.Name == name);
        bool Calls(MethodDefinition method, string name) => method.Body.Instructions.Any(instruction =>
            instruction.Operand is MethodReference called && called.Name == name);
        var head = Method("PlayerDeathHead", "Update");
        Need(Reads(head, "allExtractionPointsCompleted") == 2 && Reads(head, "instance") > 0 && Reads(head, "inTruck") > 0 &&
            Calls(Method("PlayerDeathHead", "Revive"), "Revive") &&
            Calls(Method("ExtractionPoint", "DestroyAllPhysObjectsInHaulList"), "Revive") &&
            Calls(Method("RunManager", "ChangeLevel"), "SetArenaLevel") &&
            Calls(Method("PlayerAvatar", "FinalHealCheck"), "PerSecond") &&
            Calls(Method("TruckHealer", "Heal"), "PlayHealParticles"),
            "Pinned beam, rescue or private loss bindings changed.");
    }

    private static void Need(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
