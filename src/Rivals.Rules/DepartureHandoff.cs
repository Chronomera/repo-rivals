namespace Rivals.Rules;

public enum HandoffPhase { Preparing, AwaitingMaster, VerifyingWorld, Released, RecoveryRequired }
public readonly record struct HandoffPeer(Guid Member, bool CanHost);
public readonly record struct WorldStamp(Guid Encounter, Guid Room, Guid MapInstance, int Epoch, int Sequence, string Digest)
{
    public bool Valid => Encounter != Guid.Empty && Room != Guid.Empty && MapInstance != Guid.Empty && Epoch > 0 && Sequence >= 0 &&
        Digest is { Length: 64 } && Digest.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');
}

// These are observations from distinct subsystems after rebind. The world digest comes from the
// paused authoritative state. Successful live actions prove that the survivor can run it again.
public readonly record struct ContinuityEvidence(WorldStamp Checkpoint, int AuthorityEpoch, bool SteamBindingVerified,
    bool VoiceBindingVerified, bool ObjectControlVerified, bool SimulationResumed);

// Run on the ordered encounter thread. All identities and callbacks supplied to this object must
// already have been verified against the current room and its authenticated participant mapping.
public sealed class DepartureHandoff
{
    private readonly HashSet<Guid> departing;
    private readonly HashSet<Guid> survivors;
    private readonly HashSet<Guid> participants;
    private readonly HashSet<Guid> prepared = new();
    private readonly HashSet<Guid> rebound = new();
    private readonly HashSet<Guid> armed = new();
    private readonly DateTimeOffset deadline;
    private bool masterCommandClaimed;

    private DepartureHandoff(Guid planId, Guid master, Guid successor, WorldStamp checkpoint, DateTimeOffset deadline,
        HashSet<Guid> departing, HashSet<Guid> survivors, HashSet<Guid> participants)
    {
        PlanId = planId;
        FormerMaster = master;
        Successor = successor;
        Checkpoint = checkpoint;
        this.deadline = deadline;
        this.departing = departing;
        this.survivors = survivors;
        this.participants = participants;
        Phase = master == successor || survivors.Count == 0 ? HandoffPhase.Released : HandoffPhase.Preparing;
    }

    public Guid PlanId { get; }
    public Guid FormerMaster { get; }
    public Guid Successor { get; }
    public WorldStamp Checkpoint { get; }
    public HandoffPhase Phase { get; private set; }
    public int SuccessorEpoch => Checkpoint.Epoch + 1;
    public bool MasterCommandClaimed => masterCommandClaimed;
    public bool CanDepart(Guid member) => Phase == HandoffPhase.Released && departing.Contains(member);
    public bool MatchesSurvivors(IEnumerable<Guid> peers) => survivors.SetEquals(peers.Where(peer => !departing.Contains(peer)));
    public bool MatchesParticipants(IEnumerable<Guid> peers) => participants.SetEquals(peers);

    public static DepartureHandoff? Prepare(DepartureAuthority authority, IEnumerable<Departure> wave, Guid planId,
        Guid currentMaster, IEnumerable<HandoffPeer> verifiedPeers, WorldStamp checkpoint, DateTimeOffset now,
        DateTimeOffset deadline)
    {
        if (planId == Guid.Empty || deadline <= now || !checkpoint.Valid || checkpoint.Encounter != authority.Roster.Id ||
            checkpoint.Epoch != authority.Epoch || checkpoint.Epoch == int.MaxValue)
            return null;

        var departures = wave.ToArray();
        if (departures.Length == 0 || departures.Select(departure => departure.Key).Distinct().Count() != departures.Length ||
            departures.Any(departure => !ReferenceEquals(authority.Find(departure.Key), departure) ||
                departure.Phase != DeparturePhase.Transition || departure.Epoch != authority.Epoch || departure.Pending.Count != 0))
            return null;

        var peers = verifiedPeers.ToArray();
        if (peers.Select(peer => peer.Member).Distinct().Count() != peers.Length ||
            peers.Any(peer => authority.Roster.CrewOf(peer.Member) == Guid.Empty) || peers.All(peer => peer.Member != currentMaster))
            return null;

        var leaving = departures.SelectMany(departure => departure.TravelRoster).ToHashSet();
        if (!leaving.IsSubsetOf(peers.Select(peer => peer.Member)))
            return null;
        var remaining = peers.Where(peer => !leaving.Contains(peer.Member)).ToArray();
        var hostStays = !leaving.Contains(currentMaster);
        var successor = hostStays ? currentMaster : remaining.Where(peer => peer.CanHost).Select(peer => peer.Member).OrderBy(id => id).FirstOrDefault();
        if (successor == Guid.Empty && remaining.Length != 0)
            return null;

        return new DepartureHandoff(planId, currentMaster, successor, checkpoint, deadline, leaving,
            remaining.Select(peer => peer.Member).ToHashSet(), peers.Select(peer => peer.Member).ToHashSet());
    }

    public bool AcknowledgeCheckpoint(Guid planId, Guid member, WorldStamp observed, DateTimeOffset now)
    {
        if (Expired(now) || Phase != HandoffPhase.Preparing || planId != PlanId || !survivors.Contains(member) || observed != Checkpoint)
            return false;

        prepared.Add(member);
        return true;
    }

    // The game adapter issues the actual request only after this succeeds. PUN's return value
    // acknowledges submission. The master callback and the continuity checks are separate.
    public bool AuthorizeMasterRequest(Guid planId, Guid sender, Guid room, DateTimeOffset now)
    {
        if (Expired(now) || Phase != HandoffPhase.Preparing || planId != PlanId || sender != FormerMaster ||
            room != Checkpoint.Room || !prepared.SetEquals(survivors))
            return false;

        Phase = HandoffPhase.AwaitingMaster;
        return true;
    }

    public bool ObserveMasterChanged(Guid room, Guid previous, Guid current, int priorEpoch, bool formerMasterStillPresent, DateTimeOffset now)
    {
        if (Expired(now) || Phase is not (HandoffPhase.AwaitingMaster or HandoffPhase.VerifyingWorld) || room != Checkpoint.Room)
            return false;

        if (previous != FormerMaster || current != Successor || priorEpoch != Checkpoint.Epoch || !formerMasterStillPresent)
        {
            Phase = HandoffPhase.RecoveryRequired;
            return false;
        }

        Phase = HandoffPhase.VerifyingWorld;
        return true;
    }

    public bool AcknowledgeMasterGuard(Guid member, int epoch, DateTimeOffset now)
    {
        if (Expired(now) || Phase != HandoffPhase.AwaitingMaster || epoch != Checkpoint.Epoch || !participants.Contains(member))
            return false;

        armed.Add(member);
        return true;
    }

    public bool ClaimMasterCommand(Guid currentMaster, DateTimeOffset now)
    {
        if (Expired(now) || masterCommandClaimed || Phase != HandoffPhase.AwaitingMaster || currentMaster != FormerMaster ||
            !armed.SetEquals(participants))
            return false;

        masterCommandClaimed = true;
        return true;
    }

    public bool AcknowledgeContinuity(Guid planId, Guid member, ContinuityEvidence evidence, DateTimeOffset now)
    {
        if (Expired(now) || Phase != HandoffPhase.VerifyingWorld || planId != PlanId || !survivors.Contains(member) ||
            evidence.Checkpoint != Checkpoint || evidence.AuthorityEpoch != SuccessorEpoch || !evidence.SteamBindingVerified ||
            !evidence.VoiceBindingVerified || !evidence.ObjectControlVerified || !evidence.SimulationResumed)
            return false;

        rebound.Add(member);
        if (rebound.SetEquals(survivors))
            Phase = HandoffPhase.Released;
        return true;
    }

    public void Fail()
    {
        if (Phase != HandoffPhase.Released)
            Phase = HandoffPhase.RecoveryRequired;
    }

    public bool Expired(DateTimeOffset now)
    {
        if (now < deadline || Phase == HandoffPhase.Released)
            return false;

        Fail();
        return true;
    }
}
