using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using Rivals.Rules;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Rivals.Plugin;

internal sealed class StockWorldContinuity
{
    private static readonly FieldInfo CurrentValue = AccessTools.DeclaredField(typeof(ValuableObject), "dollarValueCurrent");
    private static readonly FieldInfo OriginalValue = AccessTools.DeclaredField(typeof(ValuableObject), "dollarValueOriginal");
    private static readonly FieldInfo Grabbers = AccessTools.DeclaredField(typeof(PhysGrabObject), "playerGrabbing");
    private static readonly FieldInfo GrabberAvatar = AccessTools.DeclaredField(typeof(PhysGrabber), "playerAvatar");
    private static readonly FieldInfo EnemyBody = AccessTools.DeclaredField(typeof(EnemyParent), "Enemy");
    private static readonly FieldInfo EnemySpawned = AccessTools.DeclaredField(typeof(EnemyParent), "Spawned");
    private static readonly FieldInfo Disabled = AccessTools.DeclaredField(typeof(PlayerAvatar), "isDisabled");

    private readonly PrivateRoom expected;
    private Room room;
    private readonly Guid map;
    private readonly string layout;
    private readonly Guid local;
    private readonly EncounterRoster roster;
    private readonly IReadOnlyDictionary<Guid, PlayerAvatar> avatars;
    private readonly Func<string?> observeLayout;
    private readonly ManualLogSource log;
    private readonly Scene scene;
    private readonly Dictionary<Guid, PrivateControlPacket> staged = new();
    private PrivateControlPacket? offer;
    private ValuableObject? valuable;
    private EnemyParent? enemy;
    private DepartureHandoff? plan;
    private CrewSettlement? settlement;
    private SurvivorWorldWitness? baseline;
    private double rebindFixedTime;
    private bool witnessesBound;
    private bool publishedStage;
    private bool acknowledgedCheckpoint;
    private bool acknowledgedContinuity;
    private bool gearSeparated;
    private Guid returnRoom;
    private DateTimeOffset? checkpointDeadline;

    public StockWorldContinuity(PrivateRoom expected, Room room, Guid map, string layout, Guid local, EncounterRoster roster,
        IReadOnlyDictionary<Guid, PlayerAvatar> avatars, Func<string?> observeLayout, ManualLogSource log)
    {
        this.expected = expected;
        this.room = room;
        this.map = map;
        this.layout = layout;
        this.local = local;
        this.roster = roster;
        this.avatars = avatars;
        this.observeLayout = observeLayout;
        this.log = log;
        scene = SceneManager.GetActiveScene();
    }

    private bool SameScene => ReferenceEquals(PhotonNetwork.CurrentRoom, room) && !room.IsOpen && !PhotonNetwork.AutomaticallySyncScene &&
        scene == SceneManager.GetActiveScene() && StockMissionBootstrap.InGeneratedStockMission();
    public bool Settling => settlement.HasValue;
    internal void RebindRoom(Room rebound) => room = rebound;

    public void Receive(Guid sender, PrivateControlPacket packet, PrivateRoomView? view)
    {
        if (!SameScene || view is not { Open: false } || view.Members.Count != avatars.Count || !view.Members.Contains(sender) ||
            packet.Encounter != expected.Encounter || packet.Room != expected.Id)
            return;
        if (packet.Kind == PrivateControlKind.WorldOffered && sender == view.Master && offer is null)
            offer = packet;
        if (packet.Kind == PrivateControlKind.WorldStaged)
            staged.TryAdd(sender, packet);
    }

    public void Tick(PhotonTransferFixture fixture, DepartureAuthority authority, PrivateRoomView view, DateTimeOffset now)
    {
        if (!SameScene)
            return;
        if (plan is { Phase: HandoffPhase.Released } released && publishedStage)
        {
            if (!gearSeparated && checkpointDeadline is { } deadline && now >= deadline)
            {
                fixture.WorldCheckpointTimedOut();
                return;
            }
            if (!AllStaged || (!gearSeparated && !(gearSeparated = fixture.ConfirmGearSeparation(settlement!.Value))))
                return;
            fixture.RecordMissionDeparture(settlement!.Value);
            if (released.CanDepart(local))
            {
                if (returnRoom == Guid.Empty)
                    returnRoom = Guid.NewGuid();
                fixture.OrderOwnCrewReturn(returnRoom, settlement!.Value);
            }
            else
                fixture.RebindRemainingCrew(authority, roster, released, view, acknowledgedContinuity);
            return;
        }
        if (plan?.Phase == HandoffPhase.VerifyingWorld)
        {
            VerifyAfterSwitch(fixture);
            return;
        }
        if (plan?.Phase == HandoffPhase.RecoveryRequired || view.Members.Count != avatars.Count ||
            fixture.VerifiedStockTruckTransition is not { } departure)
            return;
        checkpointDeadline ??= now.AddSeconds(45);
        if (!gearSeparated && now >= checkpointDeadline.Value)
        {
            fixture.WorldCheckpointTimedOut();
            return;
        }
        settlement ??= fixture.SettlementFor(departure);
        if (settlement is not { } outcome)
            return;

        var attempt = departure.Key.Attempt;
        var requiresSwitch = departure.TravelRoster.Contains(view.Master) && view.Members.Any(member => !departure.TravelRoster.Contains(member));
        if (offer is null && view.Master == local)
        {
            var witness = requiresSwitch ? FindWitness(outcome.Crew) : null;
            var anchor = requiresSwitch && witness is null ? FindAnchor() : 0;
            var successor = requiresSwitch ? witness?.Holder ?? view.Members
                .Where(member => fixture.IsLivingSurvivor(member, outcome.Crew)).OrderBy(member => member).FirstOrDefault() : Guid.Empty;
            if (requiresSwitch && (successor == Guid.Empty || (witness is null && anchor == 0)))
                return;
            var candidateDigest = Digest(outcome, witness, anchor, successor);
            var proposed = new PrivateControlPacket(PrivateControlKind.WorldOffered, expected.Encounter, expected.Id, attempt,
                authority.Epoch, candidateDigest, Target: successor, ValuableView: witness?.Valuable ?? anchor, EnemyView: witness?.Enemy ?? 0);
            if (fixture.Send(proposed))
                offer = proposed;
        }
        if (offer is not { } packet || packet.Action != attempt || packet.Epoch != authority.Epoch)
            return;
        if (plan is null)
        {
            if (!BindWitnesses(packet, requiresSwitch) || !MatchesCheckpoint(packet, outcome) ||
                requiresSwitch && (!view.Members.Contains(packet.Target) || !fixture.IsLivingSurvivor(packet.Target, outcome.Crew)))
                return;
            witnessesBound = true;
            if (view.Master == local && !fixture.RequestHandoffReopens(attempt))
                return;

            var stamp = new WorldStamp(expected.Encounter, expected.Id, map, authority.Epoch, departure.Sequence, packet.Digest);
            var peers = view.Members.Select(member => new HandoffPeer(member, member == packet.Target));
            plan = fixture.PrepareHandoff(authority, [departure], attempt, peers, stamp, checkpointDeadline.Value);
            if (plan is null)
                return;
            if (departure.TravelRoster.Contains(local) && !fixture.RememberOwnSettlement(outcome))
            {
                fixture.WorldCheckpointTimedOut();
                return;
            }
        }

        var stage = new PrivateControlPacket(PrivateControlKind.WorldStaged, expected.Encounter, expected.Id, attempt,
            authority.Epoch, packet.Digest);
        // The master acknowledges last, after the other peers agree on the departure and the physical carry-out is ready.
        if (!publishedStage && (view.Master != local ||
            (avatars.Keys.Where(member => member != local).All(member => HasStaged(member, plan)) &&
                fixture.SeparateDepartureGear(outcome))) && fixture.Send(stage))
        {
            staged[local] = stage;
            publishedStage = true;
        }
        if (AllStaged && !gearSeparated)
            gearSeparated = fixture.ConfirmGearSeparation(outcome);
        if (!acknowledgedCheckpoint && ReadyForSwitch && !departure.TravelRoster.Contains(local))
            acknowledgedCheckpoint = fixture.CheckpointReconciled(plan.Checkpoint);
    }

    private bool AllStaged => plan is { } current && avatars.Keys.All(member => HasStaged(member, current));
    private bool HasStaged(Guid member, DepartureHandoff current) => staged.TryGetValue(member, out var record) &&
        record.Action == current.PlanId && record.Epoch == current.Checkpoint.Epoch && record.Digest == current.Checkpoint.Digest;
    public bool ReadyForSwitch => SameScene && plan is { Phase: HandoffPhase.Preparing or HandoffPhase.AwaitingMaster } &&
        witnessesBound && AllStaged && gearSeparated && offer is { } packet && settlement is { } outcome && MatchesCheckpoint(packet, outcome);

    private string Digest(CrewSettlement outcome, SurvivorWorldWitness? witness, int anchor, Guid successor)
    {
        using var bytes = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(FormattableString.Invariant($"{layout}{outcome.Digest()}:{anchor}:{successor:N}")));
        var combined = RunSaveStamp.Digest(bytes);
        return witness?.Digest(combined) ?? combined;
    }

    private bool MatchesCheckpoint(PrivateControlPacket packet, CrewSettlement outcome)
    {
        if (observeLayout() != layout)
            return false;
        var witness = packet.EnemyView > 0 ? ObserveWitness() : null;
        if (packet.EnemyView > 0 && (witness is not { } live || live.Holder != packet.Target || roster.CrewOf(live.Holder) == outcome.Crew ||
            !avatars.TryGetValue(live.Holder, out var holder) || Disabled.GetValue(holder) is not false))
            return false;
        if (packet.EnemyView == 0 && packet.ValuableView > 0 && Anchor(packet.ValuableView) is null)
            return false;
        return Digest(outcome, witness, packet.EnemyView == 0 ? packet.ValuableView : 0, packet.Target) == packet.Digest;
    }

    public void MasterChanged(Player successor)
    {
        if (!SameScene || plan?.Phase != HandoffPhase.VerifyingWorld || successor.ActorNumber != room.MasterClientId ||
            !avatars.TryGetValue(plan.Successor, out var avatar) || !ReferenceEquals(avatar.GetComponent<PhotonView>().Owner, successor) ||
            offer is not { } packet || settlement is not { } outcome || !MatchesCheckpoint(packet, outcome))
            return;
        baseline ??= ObserveWitness();
        rebindFixedTime = Time.fixedTimeAsDouble;
    }

    private void VerifyAfterSwitch(PhotonTransferFixture fixture)
    {
        if (acknowledgedContinuity || plan is null || roster.CrewOf(plan.FormerMaster) == roster.CrewOf(local) ||
            !avatars.TryGetValue(plan.Successor, out var successor) || successor.GetComponent<PhotonView>().Owner is not { } actor ||
            room.MasterClientId != actor.ActorNumber || offer is not { } packet || settlement is not { } outcome ||
            !MatchesCheckpoint(packet, outcome))
            return;
        var resumed = packet.EnemyView > 0
            ? baseline is { } start && ObserveWitness() is { } current && current.ResumedFrom(start,
                ControlledBy(valuable!.GetComponent<PhotonView>(), actor) && ControlledBy(enemy!.GetComponent<PhotonView>(), actor))
            : Anchor(packet.ValuableView) is { } anchor && ControlledBy(anchor, actor) && rebindFixedTime > 0 &&
                Time.fixedTimeAsDouble > rebindFixedTime && successor.isActiveAndEnabled && Disabled.GetValue(successor) is false;
        if (!resumed)
            return;
        acknowledgedContinuity = fixture.ContinuityReconciled(plan.Checkpoint, plan.SuccessorEpoch, objectControlVerified: true, simulationResumed: true);
        if (acknowledgedContinuity)
            log.LogInfo("The survivor verified stock room-object authority and simulation continuity in the original mission.");
    }

    private int FindAnchor() => UnityEngine.Object.FindObjectsByType<Module>(FindObjectsSortMode.None)
        .Select(RoomView).Where(view => view).Select(view => view!.ViewID).OrderBy(id => id).FirstOrDefault();
    private PhotonView? Anchor(int id) => PhotonView.Find(id) is { } view && view.TryGetComponent<Module>(out var module)
        ? RoomView(module) : null;

    private SurvivorWorldWitness? FindWitness(Guid departingCrew)
    {
        var enemies = UnityEngine.Object.FindObjectsByType<EnemyParent>(FindObjectsSortMode.None)
            .Where(candidate => RoomView(candidate) is not null && EnemySpawned.GetValue(candidate) is true)
            .OrderBy(candidate => candidate.GetComponent<PhotonView>().ViewID).ToArray();
        if (enemies.Length == 0)
            return null;
        foreach (var candidate in UnityEngine.Object.FindObjectsByType<ValuableObject>(FindObjectsSortMode.None)
            .Where(candidate => RoomView(candidate) is not null).OrderBy(candidate => candidate.GetComponent<PhotonView>().ViewID))
        {
            valuable = candidate;
            enemy = enemies[0];
            if (ObserveWitness() is { } observed && roster.CrewOf(observed.Holder) != departingCrew)
                return observed;
        }
        valuable = null;
        enemy = null;
        return null;
    }

    private bool BindWitnesses(PrivateControlPacket packet, bool requiresSwitch)
    {
        if (!requiresSwitch)
            return packet.ValuableView == 0 && packet.EnemyView == 0;
        if (packet.EnemyView == 0)
            return packet.ValuableView > 0 && Anchor(packet.ValuableView) is not null;
        if (witnessesBound)
            return valuable && enemy;
        valuable = PhotonView.Find(packet.ValuableView)?.GetComponent<ValuableObject>();
        enemy = PhotonView.Find(packet.EnemyView)?.GetComponent<EnemyParent>();
        return valuable && enemy;
    }

    private SurvivorWorldWitness? ObserveWitness()
    {
        if (!SameScene || !valuable || !enemy || RoomView(valuable!) is not { } cargo || RoomView(enemy!) is not { } npc ||
            !valuable!.TryGetComponent<PhysGrabObject>(out var grab) || Grabbers.GetValue(grab) is not List<PhysGrabber> grabbers ||
            grabbers.Count != 1 || !grabbers[0] || GrabberAvatar.GetValue(grabbers[0]) is not PlayerAvatar holder ||
            EnemySpawned.GetValue(enemy) is not true || EnemyBody.GetValue(enemy) is not Enemy body || !body || !body.gameObject.activeInHierarchy ||
            CurrentValue.GetValue(valuable) is not float damage || OriginalValue.GetValue(valuable) is not float original)
            return null;
        var member = avatars.SingleOrDefault(pair => ReferenceEquals(pair.Value, holder)).Key;
        var witness = new SurvivorWorldWitness(cargo.ViewID, npc.ViewID, member, damage, original, Position(valuable.transform), Position(body.transform));
        return witness.Valid ? witness : null;
    }

    private PhotonView? RoomView(Component candidate) => candidate && candidate.gameObject.scene == scene &&
        candidate.TryGetComponent<PhotonView>(out var view) && view.IsRoomView && view.ViewID > 0 &&
        ReferenceEquals(view, PhotonView.Find(view.ViewID)) ? view : null;
    private static WitnessPosition Position(Transform transform) => new(transform.position.x, transform.position.y, transform.position.z);
    private static bool ControlledBy(PhotonView view, Player actor) => view.ControllerActorNr == actor.ActorNumber &&
        view.IsMine == actor.IsLocal;

}
