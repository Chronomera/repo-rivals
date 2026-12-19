namespace Rivals.Rules;

public sealed class PrivateRoomView(RoomArrival arrival, Guid master, IReadOnlyList<Guid> members, bool open)
{
    public RoomArrival Arrival { get; } = arrival;
    public Guid Master { get; } = master;
    public IReadOnlyList<Guid> Members { get; } = members;
    public bool Open { get; } = open;
}

public interface IPrivateRoomPort
{
    bool AtMasterService { get; }
    bool ReadyToLeave { get; }
    bool AtParkedOrigin { get; }
    string Region { get; }
    PrivateRoomView? Observe(PrivateRoom room);
    bool Leave();
    bool Submit(RoomLeg leg, DateTimeOffset now);
    bool Seal(PrivateRoom room);
    bool Send(PrivateControlPacket control);
    OriginVerification? Reopen(PrivateRoom room, Guid challenge);
    bool ArmMaster(DepartureHandoff plan);
    bool SetMaster(DepartureHandoff plan, DateTimeOffset now);
}

// Driven on the Photon/Unity thread. The port authenticates transport actor numbers
// and supplies observations of the current room; commands never nominate their sender.
public sealed class PrivateCallbackFlow
{
    private readonly PrivateTransfer transfer;
    private readonly IPrivateRoomPort port;
    private readonly Guid local;
    private readonly Dictionary<Guid, OriginMember> invited;
    private readonly HashSet<(PrivateControlKind Kind, Guid Room, Guid Action)> sent = new();
    private readonly HashSet<(Guid Room, Guid Member)> arrived = new();
    private readonly Dictionary<(Guid Room, Guid Action, Guid Authority), OriginVerification> seals = new();
    private readonly HashSet<Guid> reopenRequests = new();
    private readonly Dictionary<(Guid Action, Guid Sender), PrivateControlPacket> earlyReopens = new();
    private readonly Dictionary<Guid, PrivateControlPacket> pendingReturns = new();
    private readonly HashSet<Guid> returnAcksToSend = new();
    private readonly Dictionary<Guid, HashSet<Guid>> returnAcks = new();
    private readonly Dictionary<Guid, PrivateControlPacket> pendingContinuity = new();
    private readonly Dictionary<PrivateControlKind, PrivateControlPacket> pendingReports = new();
    private readonly HashSet<Guid> pendingArms = new();
    private bool leaveSubmitted;
    private bool leftCallback;
    private bool masterCallback;
    private RoomLeg? inFlight;
    private Guid sealedRoom;
    private Guid sealRequested;
    private Guid armRequested;
    private DepartureHandoff? handoff;
    private SharedMissionQuorum? missionRollback;
    private DateTimeOffset retryAt;
    private DateTimeOffset returnDeadline;
    private Guid parkedTarget;
    private readonly Dictionary<Guid, Guid> parkedReturns = new();

    public PrivateCallbackFlow(PrivateTransfer transfer, Guid local, IPrivateRoomPort port)
    {
        this.transfer = transfer;
        this.port = port;
        this.local = local;
        invited = transfer.InvitedMembers.ToDictionary(m => m.Id);
        if (!invited.ContainsKey(local))
            throw new ArgumentException("Unknown local fixture member.", nameof(local));
    }

    public string? Failure { get; private set; }
    public bool SharedReady => transfer.Phase == TransferPhase.Shared;
    public bool ReturnVerified => transfer.OriginVerifiedFor(local);
    public bool TerminalDeparture => handoff is { Successor: var successor } plan && successor == Guid.Empty && plan.CanDepart(local);
    public bool MissionRecovery => transfer.MissionRecovery;

    public bool PrepareMissionRecovery(SharedMissionQuorum decision)
    {
        if (ReferenceEquals(missionRollback, decision))
            return true;
        if (Failure is not null || missionRollback is not null || port.Observe(transfer.EncounterRoom) is not { Open: false } view ||
            !transfer.BeginMissionRecovery(decision, view.Master, view.Members))
            return false;
        missionRollback = decision;
        return true;
    }

    public void Tick(DateTimeOffset now)
    {
        if (Failure is not null)
            return;
        if (transfer.ExpireFormation(now))
        {
            Fail("formation_expired");
            return;
        }
        if (returnDeadline != default && now >= returnDeadline && !ReturnVerified)
        {
            Fail("return_expired");
            return;
        }

        ApplyPending(now);
        if (handoff is { Phase: HandoffPhase.Released } released)
            foreach (var targetId in returnAcksToSend.ToArray())
                if (Publish(PlanPacket(PrivateControlKind.ReturnRouteSeen, released) with { Target = targetId }))
                    returnAcksToSend.Remove(targetId);
        foreach (var report in pendingReports.Values.ToArray())
            if (Publish(report))
                pendingReports.Remove(report.Kind);
        AdvanceParkedTrial();
        var route = transfer.RouteOf(local);
        var target = transfer.ReturnRoomFor(local);
        var routeReleased = missionRollback?.RollbackReleased != false;
        if (target.HasValue && routeReleased && !ReturnVerified && returnDeadline == default)
            returnDeadline = now.AddSeconds(30);

        if (route is MemberRoute.Encounter && target.HasValue && routeReleased && ReturnTicketSeen(target.Value.Id) &&
            transfer.BeginLeavingForReturn(local, transfer.EncounterRoom.Id))
            route = MemberRoute.LeavingEncounter;

        if (route is MemberRoute.LeavingOrigin or MemberRoute.LeavingEncounter)
        {
            if (!leaveSubmitted && port.ReadyToLeave)
            {
                if (!port.Leave())
                    Fail("leave_rejected");
                else
                    leaveSubmitted = true;
            }
            else if (leftCallback && masterCallback && port.AtMasterService && transfer.ObserveMasterService(local, port.Region, true))
            {
                leaveSubmitted = leftCallback = masterCallback = false;
                route = transfer.RouteOf(local);
            }
        }

        if (inFlight is null && now >= retryAt && port.AtMasterService)
        {
            var leg = route switch
            {
                MemberRoute.MasterForEncounter => transfer.BeginEncounterRoomOperation(local, now, allowSearchForInvitedRoom: true),
                MemberRoute.MasterForReturn => transfer.BeginReturnRoomOperation(local, allowSearchForInvitedRoom: true),
                _ => null
            };
            if (leg.HasValue)
            {
                inFlight = leg;
                if (!port.Submit(leg.Value, now))
                    RoomRequestFailed(leg.Value.Move, missingNamedRoom: false, now);
            }
        }

        if (route is MemberRoute.Encounter or MemberRoute.Returned && !ReturnVerified)
            ReconcileRoom(target ?? transfer.EncounterRoom, now);
        AdvanceHandoff(now);
    }

    public void LeftRoom()
    {
        if (leaveSubmitted)
        {
            leftCallback = true;
            MasterServiceReady();
        }
        else
            Fail("unexpected_room_exit");
    }

    public void MasterServiceReady() => masterCallback |= leaveSubmitted && port.AtMasterService;

    public void JoinedRoom(DateTimeOffset now)
    {
        if (Failure is not null || inFlight is not { } leg)
            return;
        var view = port.Observe(leg.Room);
        if (view is null || !view.Members.Contains(local))
        {
            Fail("unverified_room_arrival");
            return;
        }

        var arrivedHere = leg.Room == transfer.EncounterRoom
            ? transfer.ObserveEncounterArrival(local, view.Arrival, now)
            : transfer.ObserveReturnArrival(local, view.Arrival);
        if (!arrivedHere)
        {
            // A callback for a correctly marked room still needs explicit recovery
            // when its formation expired while the server was processing the join.
            Fail("arrival_outside_route");
            return;
        }
        inFlight = null;
        sealRequested = sealedRoom = Guid.Empty;
    }

    public void RoomRequestFailed(RoomMove callback, bool missingNamedRoom, DateTimeOffset now)
    {
        if (inFlight is not { } leg || leg.Move != callback || Failure is not null)
            return;

        inFlight = null;
        if (missingNamedRoom && leg.Move == RoomMove.Join &&
            transfer.RetryMissingPrivateRoom(local, leg.Operation, port.Region, now))
        {
            retryAt = now.AddMilliseconds(750);
            return;
        }

        transfer.ObserveRoomOperationFailed(local, leg.Operation, port.AtMasterService, port.Region);
        Fail("room_operation_failed");
    }

    public void ObserveClosedRoomEcho()
    {
        var room = port.Observe(transfer.EncounterRoom) is not null
            ? transfer.EncounterRoom
            : transfer.ReturnRoomFor(local) ?? transfer.EncounterRoom;
        if (port.Observe(room) is { Open: false })
            sealedRoom = room.Id;
    }

    public void Disconnected()
    {
        handoff?.Fail();
        Fail("photon_disconnected");
    }

    public void UnexpectedMasterChange()
    {
        handoff?.Fail();
        Fail("unexpected_master_change");
    }

    public bool Accept(Guid sender, PrivateControlPacket message, DateTimeOffset now)
    {
        if (Failure is not null || !invited.TryGetValue(sender, out var member))
            return false;

        var room = port.Observe(transfer.EncounterRoom) is not null
            ? transfer.EncounterRoom
            : transfer.ReturnRoomFor(local) ?? transfer.EncounterRoom;
        var view = port.Observe(room);
        if (view is null || message.Encounter != room.Encounter || message.Room != room.Id || !view.Members.Contains(sender))
            return false;

        switch (message.Kind)
        {
            case PrivateControlKind.Arrived:
                if (message.Action != room.Id || message.Digest != member.CompatibilityDigest ||
                    (sender != local && !transfer.ObserveRemoteArrival(local, sender, member, view.Arrival, now)))
                    return false;
                arrived.Add((room.Id, sender));
                return true;
            case PrivateControlKind.OriginSeal:
                if (room != transfer.EncounterRoom)
                    return false;
                if (message.Action != room.Id && !reopenRequests.Contains(message.Action))
                {
                    if (SharedReady && earlyReopens.Count < 16 && transfer.OriginOf(sender) is { } early &&
                        early.SaveAuthority == sender && message.Save == early.Save)
                        earlyReopens.TryAdd((message.Action, sender), message);
                    return false;
                }
                return CaptureSeal(sender, room, message);
            case PrivateControlKind.ReturnSeal:
                if (room == transfer.EncounterRoom || message.Action != room.Id)
                    return false;
                return CaptureSeal(sender, room, message);
            case PrivateControlKind.ReopenRequest:
                if (room != transfer.EncounterRoom || !SharedReady || sender != view.Master || !RememberReopen(message.Action))
                    return false;
                foreach (var key in earlyReopens.Keys.Where(key => key.Action == message.Action).ToArray())
                    if (earlyReopens.Remove(key, out var earlyProof) && view.Members.Contains(key.Sender))
                        CaptureSeal(key.Sender, room, earlyProof);
                return true;
            case PrivateControlKind.ParkedReturnRoute:
                if (!transfer.TransportOnly || !port.AtParkedOrigin || room != transfer.EncounterRoom || message.Action != room.Id ||
                    transfer.OriginOf(sender)?.SaveAuthority != sender)
                    return false;
                if (parkedReturns.TryGetValue(sender, out var previous))
                    return previous == message.Target;
                parkedReturns.Add(sender, message.Target);
                return true;
            default:
                return room == transfer.EncounterRoom && AcceptHandoff(sender, message, now);
        }
    }

    public bool RequestHandoffReopens(Guid planId)
    {
        var room = transfer.EncounterRoom;
        if (Failure is not null || !SharedReady || port.Observe(room)?.Master != local || !RememberReopen(planId))
            return false;
        return Publish(new PrivateControlPacket(PrivateControlKind.ReopenRequest, room.Encounter, room.Id, planId));
    }

    public IReadOnlyList<OriginVerification> HandoffProofs(Guid plan) => seals.Values
        .Where(proof => proof.ProbeRoom == transfer.EncounterRoom.Id && proof.Challenge == plan).ToArray();

    public bool StageHandoff(DepartureHandoff plan)
    {
        if (Failure is not null || !SharedReady || !transfer.OwnsHandoff(plan) ||
            (handoff is not null && handoff.PlanId != plan.PlanId && handoff.Phase is not HandoffPhase.Released))
            return false;

        if (handoff?.PlanId != plan.PlanId)
        {
            armRequested = Guid.Empty;
            pendingContinuity.Clear();
            pendingReturns.Clear();
            pendingArms.Clear();
            pendingReports.Clear();
            returnAcks.Clear();
            returnAcksToSend.Clear();
        }
        handoff = plan;
        return true;
    }

    private void AdvanceParkedTrial()
    {
        if (!transfer.TransportOnly || !SharedReady || !port.AtParkedOrigin || transfer.ReturnRoomFor(local).HasValue ||
            port.Observe(transfer.EncounterRoom) is not { Open: false } room)
            return;

        foreach (var (sender, target) in parkedReturns)
            transfer.PlanParkedReturn(sender, target, room.Master, room.Members);

        if (!transfer.CanReturnParkedCrew(local, room.Master, room.Members))
            return;
        if (parkedTarget == Guid.Empty)
            parkedTarget = Guid.NewGuid();
        var encounter = transfer.EncounterRoom;
        var message = new PrivateControlPacket(PrivateControlKind.ParkedReturnRoute, encounter.Encounter, encounter.Id, encounter.Id, Target: parkedTarget);
        if (Publish(message))
            transfer.PlanParkedReturn(local, parkedTarget, room.Master, room.Members);
    }

    public bool CheckpointReconciled(WorldStamp checkpoint, DateTimeOffset now)
    {
        if (handoff is not { } plan || !plan.AcknowledgeCheckpoint(plan.PlanId, local, checkpoint, now))
            return false;
        PublishReport(PlanPacket(PrivateControlKind.CheckpointSeen, plan, checkpoint.Epoch, checkpoint.Digest));
        return true;
    }

    public bool ContinuityReconciled(ContinuityEvidence evidence, DateTimeOffset now)
    {
        if (handoff is not { } plan || !plan.AcknowledgeContinuity(plan.PlanId, local, evidence, now))
            return false;
        PublishReport(PlanPacket(PrivateControlKind.ContinuitySeen, plan, evidence.AuthorityEpoch, evidence.Checkpoint.Digest));
        return true;
    }

    public bool OrderOwnCrewReturn(Guid freshRoom)
    {
        if (handoff is not { Phase: HandoffPhase.Released } plan || transfer.OriginOf(local) is not { } origin ||
            origin.SaveAuthority != local || !plan.CanDepart(local) || freshRoom == Guid.Empty)
            return false;
        var packet = PlanPacket(PrivateControlKind.ReturnRoute, plan) with { Target = freshRoom };
        if (!Publish(packet))
            return false;
        return ApplyReturn(local, packet);
    }

    private void ReconcileRoom(PrivateRoom room, DateTimeOffset now)
    {
        if (port.Observe(room) is not { } view)
            return;

        var expected = Expected(room);
        if (!expected.SetEquals(view.Members))
            return;

        var hello = new PrivateControlPacket(PrivateControlKind.Arrived, room.Encounter, room.Id, room.Id, Digest: invited[local].CompatibilityDigest);
        if (Publish(hello))
            Accept(local, hello, now);
        if (room == transfer.EncounterRoom)
        {
            PublishSeal(room, room.Id, PrivateControlKind.OriginSeal);
            foreach (var action in reopenRequests)
                PublishSeal(room, action, PrivateControlKind.OriginSeal);
        }
        if (!expected.All(member => arrived.Contains((room.Id, member))))
            return;

        if (view.Open && view.Master == local && sealRequested != room.Id && port.Seal(room))
            sealRequested = room.Id;
        if (view.Open || sealedRoom != room.Id)
            return;

        if (room == transfer.EncounterRoom)
        {
            var authorities = expected.Select(member => transfer.OriginOf(member)!.Value.SaveAuthority).Distinct();
            if (authorities.All(authority => seals.ContainsKey((room.Id, room.Id, authority))))
                transfer.VerifyEncounterRoster(room.Id, true, expected.Select(member => invited[member]), now);
        }
        else if (transfer.OriginOf(local) is { } anchor)
        {
            PublishSeal(room, room.Id, PrivateControlKind.ReturnSeal);
            if (seals.TryGetValue((room.Id, room.Id, anchor.SaveAuthority), out var reopened) &&
                transfer.IssueReopenChallenge(anchor.Party, anchor.SaveAuthority, room.Id, room.Id).HasValue)
                transfer.VerifyReturn(anchor.Party, anchor.SaveAuthority, room.Id, view.Members, reopened);
        }
    }

    private HashSet<Guid> Expected(PrivateRoom room)
    {
        if (room == transfer.EncounterRoom)
            return SharedReady ? transfer.ActiveEncounterMembers.ToHashSet() : invited.Keys.ToHashSet();
        var party = transfer.OriginOf(local)?.Party;
        return invited.Keys.Where(member => transfer.OriginOf(member)?.Party == party).ToHashSet();
    }

    private bool CaptureSeal(Guid sender, PrivateRoom room, PrivateControlPacket message)
    {
        if (transfer.OriginOf(sender) is not { } origin || !message.Save.Valid)
            return false;
        var proof = new OriginVerification(room.Encounter, room.Id, message.Action, origin with { Save = message.Save });
        if (!transfer.MatchesOriginProof(proof, sender, room.Id, message.Action))
            return false;
        seals[(room.Id, message.Action, sender)] = proof;
        return true;
    }

    private void PublishSeal(PrivateRoom room, Guid action, PrivateControlKind kind)
    {
        if (transfer.OriginOf(local)?.SaveAuthority != local || seals.ContainsKey((room.Id, action, local)) ||
            port.Reopen(room, action) is not { } proof || !transfer.MatchesOriginProof(proof, local, room.Id, action))
            return;
        if (Publish(new PrivateControlPacket(kind, room.Encounter, room.Id, action, Save: proof.Boundary.Save)))
            seals[(room.Id, action, local)] = proof;
    }

    private bool RememberReopen(Guid id) => id != Guid.Empty && (reopenRequests.Contains(id) || (reopenRequests.Count < 8 && reopenRequests.Add(id)));

    private bool Publish(PrivateControlPacket packet)
    {
        var key = (packet.Kind, packet.Room, packet.Action);
        if (sent.Contains(key))
            return true;
        if (!port.Send(packet))
            return false;
        sent.Add(key);
        return true;
    }

    private bool AcceptHandoff(Guid sender, PrivateControlPacket packet, DateTimeOffset now)
    {
        if (handoff is not { } plan || plan.PlanId != packet.Action)
            return false;
        switch (packet.Kind)
        {
            case PrivateControlKind.CheckpointSeen when packet.Digest == plan.Checkpoint.Digest && packet.Epoch == plan.Checkpoint.Epoch:
                return plan.AcknowledgeCheckpoint(plan.PlanId, sender, plan.Checkpoint, now);
            case PrivateControlKind.ArmMaster when sender == plan.FormerMaster && packet.Epoch == plan.Checkpoint.Epoch:
                armRequested = plan.PlanId;
                return true;
            case PrivateControlKind.MasterArmed when packet.Epoch == plan.Checkpoint.Epoch:
                if (!plan.AcknowledgeMasterGuard(sender, packet.Epoch, now))
                    pendingArms.Add(sender);
                return true;
            case PrivateControlKind.ContinuitySeen when packet.Digest == plan.Checkpoint.Digest && packet.Epoch == plan.SuccessorEpoch:
                pendingContinuity[sender] = packet;
                return true;
            case PrivateControlKind.ReturnRoute when transfer.OriginOf(sender)?.SaveAuthority == sender:
                pendingReturns[sender] = packet;
                return true;
            case PrivateControlKind.ReturnRouteSeen when !plan.CanDepart(sender):
                if (!returnAcks.TryGetValue(packet.Target, out var readers))
                {
                    if (returnAcks.Count >= 4)
                        return false;
                    readers = new HashSet<Guid>();
                    returnAcks.Add(packet.Target, readers);
                }
                return readers.Add(sender);
            default:
                return false;
        }
    }

    private void PublishReport(PrivateControlPacket report)
    {
        if (!Publish(report))
            pendingReports[report.Kind] = report;
    }

    private void AdvanceHandoff(DateTimeOffset now)
    {
        if (handoff is not { } plan)
            return;
        if (plan.Expired(now) || plan.Phase == HandoffPhase.RecoveryRequired)
        {
            Fail("master_handoff_failed");
            return;
        }
        if (local == plan.FormerMaster && plan.Phase == HandoffPhase.Preparing &&
            plan.AuthorizeMasterRequest(plan.PlanId, local, plan.Checkpoint.Room, now))
            armRequested = plan.PlanId;
        if (local == plan.FormerMaster && armRequested == plan.PlanId && plan.Phase == HandoffPhase.AwaitingMaster &&
            !Publish(PlanPacket(PrivateControlKind.ArmMaster, plan, plan.Checkpoint.Epoch)))
            return;

        if (armRequested == plan.PlanId && plan.Phase == HandoffPhase.Preparing)
            plan.AuthorizeMasterRequest(plan.PlanId, plan.FormerMaster, plan.Checkpoint.Room, now);
        if (armRequested != plan.PlanId || plan.Phase != HandoffPhase.AwaitingMaster)
            return;

        var ack = PlanPacket(PrivateControlKind.MasterArmed, plan, plan.Checkpoint.Epoch);
        if (!sent.Contains((ack.Kind, ack.Room, ack.Action)))
        {
            if (!port.ArmMaster(plan) || !Publish(ack))
                return;
            plan.AcknowledgeMasterGuard(local, plan.Checkpoint.Epoch, now);
        }

        foreach (var member in pendingArms)
            plan.AcknowledgeMasterGuard(member, plan.Checkpoint.Epoch, now);
        pendingArms.Clear();
        if (local == plan.FormerMaster && plan.ClaimMasterCommand(local, now) && !port.SetMaster(plan, now))
            plan.Fail();
    }

    private void ApplyPending(DateTimeOffset now)
    {
        if (handoff is not { } plan)
            return;
        if (plan.Phase == HandoffPhase.VerifyingWorld)
        {
            foreach (var (member, packet) in pendingContinuity)
            {
                var evidence = new ContinuityEvidence(plan.Checkpoint, packet.Epoch, true, true, true, true);
                plan.AcknowledgeContinuity(plan.PlanId, member, evidence, now);
            }
            pendingContinuity.Clear();
        }
        if (plan.Phase == HandoffPhase.Released)
        {
            foreach (var (member, packet) in pendingReturns)
                ApplyReturn(member, packet);
            pendingReturns.Clear();
        }
    }

    private bool ApplyReturn(Guid sender, PrivateControlPacket packet)
    {
        if (transfer.OriginOf(sender) is not { } origin || origin.SaveAuthority != sender ||
            (transfer.ReturnRoomFor(sender)?.Id != packet.Target && !transfer.PlanReturn(origin.Party, sender, packet.Target, handoff).HasValue))
            return false;
        if (handoff?.CanDepart(local) == false)
            returnAcksToSend.Add(packet.Target);
        return true;
    }

    private bool ReturnTicketSeen(Guid target) => handoff is not { } plan ||
        plan.MatchesSurvivors(returnAcks.TryGetValue(target, out var readers) ? readers : Array.Empty<Guid>());

    private static PrivateControlPacket PlanPacket(PrivateControlKind kind, DepartureHandoff plan, int epoch = 0, string digest = "") =>
        new(kind, plan.Checkpoint.Encounter, plan.Checkpoint.Room, plan.PlanId, epoch, digest);

    private void Fail(string reason)
    {
        Failure ??= reason;
        transfer.FailFormation();
    }
}
