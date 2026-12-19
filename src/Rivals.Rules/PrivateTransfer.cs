namespace Rivals.Rules;

public enum TransferPhase { Forming, Shared, Recovering, Complete }
public enum MemberRoute { Origin, LeavingOrigin, MasterForEncounter, JoiningEncounter, Encounter, LeavingEncounter, MasterForReturn, JoiningReturn, Returned, Separated }
public enum RoomMove { Create, Join }

public readonly record struct PrivateRoom(Guid Encounter, Guid Id, string Region, int Seats);
public readonly record struct RoomArrival(Guid Room, string Region, bool Hidden, bool MarkerVerified, bool OriginSteamBindingVerified);
public readonly record struct RoomLeg(RoomMove Move, PrivateRoom Room, IReadOnlyList<Guid> Members, Guid Operation = default);

// Coordinates the disposable transfer trial. Adapters attest the real Steam relationship,
// authenticated member identities, PUN room callbacks and the originating host's save boundary.
public sealed class PrivateTransfer
{
    private readonly PrivateOffer offer;
    private readonly Guid creator;
    private readonly Dictionary<Guid, PartyRoute> parties;
    private readonly Dictionary<Guid, Member> members;
    private readonly Dictionary<Guid, DepartureHandoff> handoffs = new();
    private bool encounterCreated;

    private PrivateTransfer(PrivateOffer offer, Guid creator, PrivateRoom room, IReadOnlyDictionary<Guid, OriginBoundary> boundaries,
        bool transportOnly)
    {
        this.offer = offer;
        this.creator = creator;
        EncounterRoom = room;
        TransportOnly = transportOnly;
        parties = offer.Parties.ToDictionary(party => party.Id, party => new PartyRoute(party, boundaries[party.Id]));
        members = parties.Values.SelectMany(route => route.Party.Members.Select(member => new Member(member.Id, route)))
            .ToDictionary(member => member.Id);
    }

    public PrivateRoom EncounterRoom { get; }
    public bool TransportOnly { get; }
    public bool MissionRecovery { get; private set; }
    public TransferPhase Phase { get; private set; }
    public MemberRoute? RouteOf(Guid member) => members.TryGetValue(member, out var seat) ? seat.Route : null;
    public OriginBoundary? OriginOf(Guid member) => members.TryGetValue(member, out var seat) ? seat.Party.Origin : null;
    public bool AreRivals(Guid member, Guid other) => OriginOf(member) is { } own && OriginOf(other) is { } rival && own.Party != rival.Party;
    public bool OriginVerifiedFor(Guid member) => members.TryGetValue(member, out var seat) && seat.Route == MemberRoute.Returned && seat.Party.Verified;
    public PrivateRoom? ReturnRoomFor(Guid member) => members.TryGetValue(member, out var seat) ? seat.Party.Return : null;
    public bool OwnsHandoff(DepartureHandoff plan) => handoffs.TryGetValue(plan.PlanId, out var issued) && ReferenceEquals(issued, plan);
    public IEnumerable<OriginMember> InvitedMembers => offer.Parties.SelectMany(party => party.Members);
    public IEnumerable<Guid> ActiveEncounterMembers => members.Values.Where(member => member.Route == MemberRoute.Encounter).Select(member => member.Id);
    public bool ExpireFormation(DateTimeOffset now) => Phase == TransferPhase.Forming && !Forming(now);

    public bool AuthorizesRoomLeg(Guid member, RoomLeg leg, DateTimeOffset now)
    {
        if (!members.TryGetValue(member, out var seat) || seat.Pending is not { } expected || expected.Operation != leg.Operation ||
            expected.Room != leg.Room || expected.Move != leg.Move || !expected.Members.SequenceEqual(leg.Members))
            return false;

        return seat.Route == MemberRoute.JoiningReturn || (seat.Route == MemberRoute.JoiningEncounter && Forming(now));
    }

    public static PrivateTransfer? Prepare(PrivateOffer offer, Guid creator, Guid encounterRoom,
        IEnumerable<OriginBoundary> frozenOrigins, DateTimeOffset now, bool transportOnly = false)
    {
        if (offer.State != OfferState.ReadyToTransfer || offer.Expire(now) || encounterRoom == Guid.Empty ||
            offer.Parties.All(party => party.SaveAuthority != creator))
            return null;

        var anchors = frozenOrigins.ToArray();
        if (anchors.Length != offer.Parties.Count || anchors.Select(anchor => anchor.Party).Distinct().Count() != anchors.Length ||
            anchors.Select(anchor => anchor.OriginRoom).Distinct().Count() != anchors.Length ||
            anchors.Any(anchor => anchor.OriginRoom == Guid.Empty || anchor.OriginRoom == encounterRoom || !anchor.Save.Valid))
            return null;

        var byParty = anchors.ToDictionary(anchor => anchor.Party);
        foreach (var party in offer.Parties)
        {
            if (!byParty.TryGetValue(party.Id, out var anchor) || anchor.OriginRun != party.OriginRun ||
                anchor.SaveAuthority != party.SaveAuthority || anchor.RosterRevision != party.RosterRevision)
                return null;
        }

        var room = new PrivateRoom(offer.Id, encounterRoom, offer.Parties[0].Region, offer.Parties.Sum(party => party.Members.Count));
        offer.BeginTransfer();
        return new PrivateTransfer(offer, creator, room, byParty, transportOnly);
    }

    public bool BeginLeavingOrigin(Guid member, Guid actualRoom, bool sceneAndSaveFenceInstalled, DateTimeOffset now)
    {
        if (!Forming(now) || !sceneAndSaveFenceInstalled || !members.TryGetValue(member, out var seat) ||
            seat.Route != MemberRoute.Origin || seat.Party.Origin.OriginRoom != actualRoom)
            return false;

        seat.Route = MemberRoute.LeavingOrigin;
        return true;
    }

    // The PUN master service callback is usable only after the old game room has been left.
    public bool ObserveMasterService(Guid member, string region, bool outsideGameRoom)
    {
        if (!outsideGameRoom || region != EncounterRoom.Region || !members.TryGetValue(member, out var seat))
            return false;

        switch (seat.Route)
        {
            case MemberRoute.LeavingOrigin when Phase == TransferPhase.Forming:
                seat.Route = MemberRoute.MasterForEncounter;
                return true;
            case MemberRoute.LeavingOrigin or MemberRoute.LeavingEncounter or MemberRoute.JoiningEncounter when seat.Party.Return is not null:
                seat.Route = MemberRoute.MasterForReturn;
                return true;
            default:
                return false;
        }
    }

    public RoomLeg? BeginEncounterRoomOperation(Guid member, DateTimeOffset now, bool allowSearchForInvitedRoom = false)
    {
        if (!Forming(now) || !members.TryGetValue(member, out var seat) || seat.Route != MemberRoute.MasterForEncounter)
            return null;

        var create = member == creator;
        if (!create && !encounterCreated && !allowSearchForInvitedRoom)
            return null;

        seat.Route = MemberRoute.JoiningEncounter;
        return seat.Pending = Leg(create, EncounterRoom, members.Keys);
    }

    public bool ObserveEncounterArrival(Guid member, RoomArrival arrival, DateTimeOffset now)
    {
        if (!Forming(now) || !Matches(EncounterRoom, arrival) || !members.TryGetValue(member, out var seat) ||
            seat.Route != MemberRoute.JoiningEncounter)
            return false;

        seat.Route = MemberRoute.Encounter;
        encounterCreated |= member == creator;
        return true;
    }

    // For another process, an authenticated room callback is the evidence of arrival.
    // The local member still has to finish its own leave, master service and join callbacks.
    public bool ObserveRemoteArrival(Guid local, Guid member, OriginMember manifest, RoomArrival arrival, DateTimeOffset now)
    {
        if (member == local || manifest.Id != member || !members.TryGetValue(member, out var seat) || !seat.Party.Party.Members.Contains(manifest))
            return false;

        if (seat.Party.Return is { } target && Matches(target, arrival))
        {
            if (seat.Route != MemberRoute.Returned)
                seat.Route = MemberRoute.Returned;
            seat.Party.ReturnCreated |= member == seat.Party.Party.SaveAuthority;
            return true;
        }

        if (!Forming(now) || !Matches(EncounterRoom, arrival) ||
            seat.Route is MemberRoute.LeavingEncounter or MemberRoute.MasterForReturn or MemberRoute.JoiningReturn or MemberRoute.Returned)
            return false;

        seat.Route = MemberRoute.Encounter;
        encounterCreated |= member == creator;
        return true;
    }

    public bool VerifyEncounterRoster(Guid echoedRoom, bool admissionClosed, IEnumerable<OriginMember> actualPuns, DateTimeOffset now)
    {
        if (!Forming(now) || !encounterCreated || echoedRoom != EncounterRoom.Id || !admissionClosed ||
            members.Values.Any(seat => seat.Route != MemberRoute.Encounter))
            return false;

        Phase = offer.VerifyRoomRoster(actualPuns, now) ? TransferPhase.Shared : TransferPhase.Recovering;
        return Phase == TransferPhase.Shared;
    }

    public DepartureHandoff? PrepareHandoff(DepartureAuthority authority, IEnumerable<Departure> wave, Guid planId, Guid currentMaster,
        IEnumerable<HandoffPeer> verifiedPeers, WorldStamp checkpoint, IEnumerable<OriginVerification> reopenedOrigins,
        DateTimeOffset now, DateTimeOffset deadline)
    {
        if (TransportOnly || Phase != TransferPhase.Shared || checkpoint.Encounter != EncounterRoom.Encounter || checkpoint.Room != EncounterRoom.Id ||
            handoffs.ContainsKey(planId))
            return null;

        var peers = verifiedPeers.ToArray();
        var active = members.Values.Where(member => member.Route == MemberRoute.Encounter).ToArray();
        if (peers.Length != active.Length || !active.Select(member => member.Id).ToHashSet().SetEquals(peers.Select(peer => peer.Member)))
            return null;

        var expected = active.Select(member => member.Party.Origin).Distinct().ToHashSet();
        var proofs = reopenedOrigins.ToArray();
        if (proofs.Length != expected.Count || !expected.SetEquals(proofs.Select(proof => proof.Boundary)) ||
            proofs.Any(proof => proof.Encounter != EncounterRoom.Encounter || proof.ProbeRoom != EncounterRoom.Id || proof.Challenge != planId))
            return null;

        var handoff = DepartureHandoff.Prepare(authority, wave, planId, currentMaster, peers, checkpoint, now, deadline);
        if (handoff is not null)
            handoffs.Add(planId, handoff);
        return handoff;
    }

    public bool ObserveSeparatedCrew(Guid local, DepartureHandoff plan, Guid master, IReadOnlyCollection<Guid> present)
    {
        if (Phase != TransferPhase.Shared || !OwnsHandoff(plan) || plan.Phase != HandoffPhase.Released ||
            plan.CanDepart(local) || !present.Contains(local) || plan.Successor != master ||
            present.Count != present.Distinct().Count() || present.Count == 0)
            return false;
        var active = members.Values.Where(member => member.Route == MemberRoute.Encounter).ToArray();
        var departed = active.Where(seat => plan.CanDepart(seat.Id)).ToArray();
        if (departed.Length == 0 || departed.Any(seat => seat.Party.Return is null) ||
            !active.Where(seat => !plan.CanDepart(seat.Id)).Select(seat => seat.Id).ToHashSet().SetEquals(present))
            return false;
        foreach (var seat in departed)
            seat.Route = MemberRoute.Separated;
        return true;
    }

    public bool BeginMissionRecovery(SharedMissionQuorum decision, Guid authenticatedMaster, IReadOnlyCollection<Guid> present)
    {
        if (TransportOnly || Phase != TransferPhase.Shared || handoffs.Count != 0 || !decision.RollingBack ||
            decision.Room != EncounterRoom || decision.Authority != authenticatedMaster || present.Count != members.Count ||
            !members.Keys.ToHashSet().SetEquals(present) || members.Values.Any(seat => seat.Route != MemberRoute.Encounter) ||
            parties.Values.Any(party => party.Return.HasValue || party.Verified))
            return false;

        var rooms = new Dictionary<Guid, PrivateRoom>();
        var allocated = parties.Values.Select(party => party.Origin.OriginRoom).Append(EncounterRoom.Id).ToHashSet();
        foreach (var (id, party) in parties)
        {
            using var bytes = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
                $"rivals-mission-rollback:{EncounterRoom.Encounter:N}:{EncounterRoom.Id:N}:{id:N}"));
            var next = Guid.ParseExact(RunSaveStamp.Digest(bytes)[..32], "N");
            if (next == Guid.Empty || !allocated.Add(next))
                return false;
            rooms.Add(id, new PrivateRoom(EncounterRoom.Encounter, next, party.Party.Region, party.Party.Members.Count));
        }

        foreach (var (id, room) in rooms)
            parties[id].Return = room;
        MissionRecovery = true;
        Phase = TransferPhase.Recovering;
        return true;
    }

    public void FailFormation()
    {
        if (Phase == TransferPhase.Forming)
            Phase = TransferPhase.Recovering;
    }

    public bool ConfirmRejectedOriginLeave(Guid member, Guid originalRoom)
    {
        if (!members.TryGetValue(member, out var seat) || seat.Route != MemberRoute.LeavingOrigin ||
            seat.Party.Origin.OriginRoom != originalRoom)
            return false;

        FailFormation();
        seat.Route = MemberRoute.Origin;
        return true;
    }

    public void ObserveRoomOperationFailed(Guid member, Guid operation, bool atMasterService, string region)
    {
        if (!members.TryGetValue(member, out var seat) || region != EncounterRoom.Region || seat.Pending?.Operation != operation)
            return;

        if (seat.Route == MemberRoute.JoiningEncounter)
        {
            FailFormation();
            if (atMasterService)
                seat.Route = seat.Party.Return.HasValue ? MemberRoute.MasterForReturn : MemberRoute.MasterForEncounter;
        }
        else if (seat.Route == MemberRoute.JoiningReturn && atMasterService)
            seat.Route = MemberRoute.MasterForReturn;
    }

    public bool RetryMissingPrivateRoom(Guid member, Guid operation, string region, DateTimeOffset now)
    {
        if (region != EncounterRoom.Region || !members.TryGetValue(member, out var seat) ||
            seat.Pending is not { Move: RoomMove.Join } pending || pending.Operation != operation)
            return false;

        if (seat.Route == MemberRoute.JoiningEncounter && Forming(now))
            seat.Route = MemberRoute.MasterForEncounter;
        else if (seat.Route == MemberRoute.JoiningReturn)
            seat.Route = MemberRoute.MasterForReturn;
        else
            return false;

        seat.Pending = null;
        return true;
    }

    public bool RetainUnmovedOrigin(Guid party, Guid saveAuthority, Guid actualRoom, IEnumerable<Guid> actualRoster,
        OriginVerification reopened)
    {
        if (Phase != TransferPhase.Recovering || !parties.TryGetValue(party, out var route) || route.Return.HasValue ||
            route.Origin.OriginRoom != actualRoom || route.Party.Members.Any(member => members[member.Id].Route != MemberRoute.Origin) ||
            !VerifyOrigin(route, saveAuthority, actualRoom, actualRoster, reopened))
            return false;

        foreach (var member in route.Party.Members)
            members[member.Id].Route = MemberRoute.Returned;
        MarkVerified(route);
        return true;
    }

    public PrivateRoom? PlanReturn(Guid party, Guid saveAuthority, Guid freshRoom, DepartureHandoff? handoff)
        => PlanReturnCore(party, saveAuthority, freshRoom, handoff, transportAuthorized: false);

    public bool CanReturnParkedCrew(Guid localAuthority, Guid currentMaster, IEnumerable<Guid> observedMembers)
    {
        if (!TransportOnly || Phase != TransferPhase.Shared || OriginOf(localAuthority) is not { } origin ||
            origin.SaveAuthority != localAuthority || OriginOf(currentMaster) is not { } master ||
            ReturnRoomFor(localAuthority) is not null)
            return false;
        var present = observedMembers.ToArray();
        return present.Contains(currentMaster) && present.Contains(localAuthority) && present.All(member => members.ContainsKey(member)) &&
            (master.Party != origin.Party || present.All(member => OriginOf(member)?.Party == origin.Party));
    }

    public PrivateRoom? PlanParkedReturn(Guid authority, Guid freshRoom, Guid currentMaster, IEnumerable<Guid> observedMembers) =>
        CanReturnParkedCrew(authority, currentMaster, observedMembers) && OriginOf(authority) is { } origin
            ? PlanReturnCore(origin.Party, authority, freshRoom, null, transportAuthorized: true)
            : null;

    private PrivateRoom? PlanReturnCore(Guid party, Guid saveAuthority, Guid freshRoom, DepartureHandoff? handoff, bool transportAuthorized)
    {
        if (!parties.TryGetValue(party, out var route) || route.Party.SaveAuthority != saveAuthority || route.Return.HasValue || route.Verified ||
            freshRoom == Guid.Empty || freshRoom == EncounterRoom.Id || parties.Values.Any(other =>
                other.Origin.OriginRoom == freshRoom || other.Return?.Id == freshRoom))
            return null;

        if (Phase == TransferPhase.Shared)
        {
            if (!transportAuthorized && (handoff is null || !OwnsHandoff(handoff) ||
                route.Party.Members.Any(member => !handoff.CanDepart(member.Id))))
                return null;
        }
        else if (Phase != TransferPhase.Recovering)
            return null;

        var result = new PrivateRoom(EncounterRoom.Encounter, freshRoom, route.Party.Region, route.Party.Members.Count);
        route.Return = result;
        // A peer who made it to the master service can start the return directly.
        foreach (var member in route.Party.Members)
        {
            var seat = members[member.Id];
            if (seat.Route == MemberRoute.MasterForEncounter)
                seat.Route = MemberRoute.MasterForReturn;
        }
        return result;
    }

    public bool BeginLeavingForReturn(Guid member, Guid actualRoom)
    {
        if (!members.TryGetValue(member, out var seat) || seat.Party.Return is null)
            return false;

        // Failures during the create/join window can still deliver a late room callback. The
        // adapter reports the room it actually joined before issuing any leave operation.
        var canLeaveEncounter = seat.Route is MemberRoute.Encounter or MemberRoute.JoiningEncounter && actualRoom == EncounterRoom.Id;
        var canLeaveOldOrigin = Phase == TransferPhase.Recovering && seat.Route == MemberRoute.Origin && actualRoom == seat.Party.Origin.OriginRoom;
        if (!canLeaveEncounter && !canLeaveOldOrigin)
            return false;

        seat.Route = MemberRoute.LeavingEncounter;
        return true;
    }

    public RoomLeg? BeginReturnRoomOperation(Guid member, bool allowSearchForInvitedRoom = false)
    {
        if (!members.TryGetValue(member, out var seat) || seat.Party.Return is not { } room || seat.Route != MemberRoute.MasterForReturn)
            return null;

        var create = member == seat.Party.Party.SaveAuthority;
        if (!create && !seat.Party.ReturnCreated && !allowSearchForInvitedRoom)
            return null;

        seat.Route = MemberRoute.JoiningReturn;
        return seat.Pending = Leg(create, room, seat.Party.Party.Members.Select(member => member.Id));
    }

    public bool ObserveReturnArrival(Guid member, RoomArrival arrival)
    {
        if (!members.TryGetValue(member, out var seat) || seat.Party.Return is not { } room ||
            seat.Route != MemberRoute.JoiningReturn || !Matches(room, arrival))
            return false;

        seat.Route = MemberRoute.Returned;
        seat.Party.ReturnCreated |= seat.Id == seat.Party.Party.SaveAuthority;
        return true;
    }

    // In the disposable no-progression trial, reopen and compare with the captured origin.
    public Guid? IssueReopenChallenge(Guid party, Guid saveAuthority, Guid actualRoom, Guid returnChallenge = default)
    {
        if (!parties.TryGetValue(party, out var route) || route.Verified || route.Party.SaveAuthority != saveAuthority)
            return null;

        var returned = route.Return?.Id == actualRoom && route.ReturnCreated &&
            route.Party.Members.All(member => members[member.Id].Route == MemberRoute.Returned);
        var stayed = Phase == TransferPhase.Recovering && !route.Return.HasValue && route.Origin.OriginRoom == actualRoom &&
            route.Party.Members.All(member => members[member.Id].Route == MemberRoute.Origin);
        if (!returned && !stayed)
            return null;

        route.ReopenChallenge = returnChallenge == Guid.Empty ? Guid.NewGuid() : returnChallenge;
        return route.ReopenChallenge;
    }

    public bool MatchesOriginProof(OriginVerification proof, Guid sender, Guid room, Guid challenge) =>
        sender != Guid.Empty && room != Guid.Empty && challenge != Guid.Empty && proof.Encounter == EncounterRoom.Encounter &&
        proof.ProbeRoom == room && proof.Challenge == challenge && proof.Boundary.SaveAuthority == sender &&
        members.TryGetValue(sender, out var seat) && seat.Party.Origin == proof.Boundary;

    public bool VerifyReturn(Guid party, Guid saveAuthority, Guid actualRoom, IEnumerable<Guid> actualRoster, OriginVerification reopened)
    {
        if (!parties.TryGetValue(party, out var route) || !route.ReturnCreated || route.Return?.Id != actualRoom ||
            route.Party.Members.Any(member => members[member.Id].Route != MemberRoute.Returned) ||
            !VerifyOrigin(route, saveAuthority, actualRoom, actualRoster, reopened))
            return false;

        MarkVerified(route);
        return true;
    }

    private bool VerifyOrigin(PartyRoute route, Guid authority, Guid actualRoom, IEnumerable<Guid> actualRoster, OriginVerification reopened)
    {
        if (route.Party.SaveAuthority != authority || route.Verified || reopened.Boundary != route.Origin ||
            reopened.Encounter != EncounterRoom.Encounter || reopened.ProbeRoom != actualRoom ||
            route.ReopenChallenge == Guid.Empty || reopened.Challenge != route.ReopenChallenge)
            return false;

        var expected = route.Party.Members.Select(member => member.Id).ToArray();
        var actual = actualRoster.ToArray();
        return actual.Length == expected.Length && expected.ToHashSet().SetEquals(actual);
    }

    private void MarkVerified(PartyRoute route)
    {
        route.Verified = true;
        if (parties.Values.All(party => party.Verified))
            Phase = TransferPhase.Complete;
    }

    private bool Forming(DateTimeOffset now)
    {
        if (now >= offer.Deadline)
            FailFormation();
        return Phase == TransferPhase.Forming;
    }

    private static bool Matches(PrivateRoom room, RoomArrival arrival) => room.Id == arrival.Room && room.Region == arrival.Region &&
        arrival.Hidden && arrival.MarkerVerified && arrival.OriginSteamBindingVerified;

    private static RoomLeg Leg(bool create, PrivateRoom room, IEnumerable<Guid> members) =>
        new(create ? RoomMove.Create : RoomMove.Join, room, Array.AsReadOnly(members.OrderBy(member => member).ToArray()), Guid.NewGuid());

    private sealed class Member(Guid id, PartyRoute party)
    {
        public Guid Id { get; } = id;
        public PartyRoute Party { get; } = party;
        public MemberRoute Route { get; set; }
        public RoomLeg? Pending { get; set; }
    }

    private sealed class PartyRoute(OriginParty party, OriginBoundary origin)
    {
        public OriginParty Party { get; } = party;
        public OriginBoundary Origin { get; } = origin;
        public PrivateRoom? Return { get; set; }
        public bool ReturnCreated { get; set; }
        public bool Verified { get; set; }
        public Guid ReopenChallenge { get; set; }
    }
}
