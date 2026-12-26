using System.Reflection;
using ExitGames.Client.Photon;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using Rivals.Rules;
using TMPro;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;
using static Rivals.Plugin.StockExtractionHooks;

namespace Rivals.Plugin;

internal sealed class StockCrewExtraction
{
    public const byte EventCode = 173;
    internal const string SurplusPath = "Valuables/";
    private static readonly FieldInfo Platform = Field<ExtractionPoint>("platform");
    private static readonly FieldInfo RoomVolumeObject = Field<ExtractionPoint>("roomVolume");
    private static readonly FieldInfo Tube = Field<ExtractionPoint>("extractionTube");
    private static readonly FieldInfo TubeOrigin = Field<ExtractionPoint>("tubeStartPosition");
    private static readonly FieldInfo Button = Field<ExtractionPoint>("buttonGrabObject");
    private static readonly FieldInfo ButtonLight = Field<ExtractionPoint>("buttonLight");
    private static readonly FieldInfo ButtonMesh = Field<ExtractionPoint>("button");
    private static readonly FieldInfo ButtonOffMaterial = Field<ExtractionPoint>("buttonOff");
    private static readonly FieldInfo GoalScreen = Field<ExtractionPoint>("haulGoalScreen");
    private static readonly FieldInfo TubeScreen = Field<ExtractionPoint>("tubeScreenText");
    private static readonly FieldInfo TubeScreenLight = Field<ExtractionPoint>("tubeScreenLight");
    private static readonly FieldInfo Ramp = Field<ExtractionPoint>("ramp");
    private static readonly FieldInfo RampRest = Field<ExtractionPoint>("rampStartPosition");
    private static readonly FieldInfo SurplusPosition = Field<ExtractionPoint>("surplusSpawnTransform");
    private static readonly FieldInfo IsExtractionVolume = Field<RoomVolume>("Extraction");
    private static readonly FieldInfo ButtonGrabbers = Field<StaticGrabObject>("playerGrabbing");
    private static readonly FieldInfo GrabberAvatar = Field<PhysGrabber>("playerAvatar");
    private static readonly FieldInfo Dead = Field<PlayerAvatar>("deadSet");
    private static readonly FieldInfo Disabled = Field<PlayerAvatar>("isDisabled");
    private static readonly FieldInfo PhysObjects = Field<RoundDirector>("physGrabObjects");
    private static readonly FieldInfo CargoGrabbers = Field<PhysGrabObject>("playerGrabbing");
    private static readonly FieldInfo LastCargoGrabber = Field<PhysGrabObject>("lastPlayerGrabbing");
    private static readonly FieldInfo CargoHidden = Field<PhysGrabObject>("isHidden");
    private static readonly FieldInfo ItemBody = Field<PhysGrabObject>("rb");
    private static readonly FieldInfo ValueSet = Field<ValuableObject>("dollarValueSet");
    private static readonly FieldInfo CurrentValue = Field<ValuableObject>("dollarValueCurrent");
    private static readonly FieldInfo ValueOverride = Field<ValuableObject>("dollarValueOverride");
    private static readonly MethodInfo InitializeValue = AccessTools.DeclaredMethod(typeof(ValuableObject), "DollarValueSetLogic");
    private static readonly FieldInfo ActiveAbsorptions = Field<ItemValuableBox>("activeAbsorptions");
    private static readonly FieldInfo ClaimedContents = Field<ItemValuableBox>("claimedValuables");
    private static readonly MethodInfo DrainBox = AccessTools.DeclaredMethod(typeof(ItemValuableBox), "TriggerExtracting");
    private static readonly MethodInfo RemoveCargo = AccessTools.DeclaredMethod(typeof(PhysGrabObject), "DestroyPhysGrabObject");
    private static readonly FieldInfo SurplusSmall = Field<AssetManager>("surplusValuableSmall");
    private static readonly FieldInfo SurplusMedium = Field<AssetManager>("surplusValuableMedium");
    private static readonly FieldInfo SurplusLarge = Field<AssetManager>("surplusValuableBig");
    private static readonly FieldInfo TrackerPhysical = Field<ItemTracker>("physGrabObject");
    private static readonly FieldInfo TrackerCurrent = Field<ItemTracker>("currentTarget");

    private sealed class Pad(ExtractionPoint native, PhotonView view, Transform platform, BoxCollider volume, StaticGrabObject button,
        Light light, TextMeshPro screen, Transform surplus)
    {
        public ExtractionPoint Native { get; } = native;
        public PhotonView View { get; } = view;
        public Transform Platform { get; } = platform;
        public BoxCollider Volume { get; } = volume;
        public StaticGrabObject Button { get; } = button;
        public Light Light { get; } = light;
        public TextMeshPro Screen { get; } = screen;
        public Transform Surplus { get; } = surplus;
        public DirtFinderMapFloor[][] Floors { get; } =
            [(DirtFinderMapFloor[])MapInactive.GetValue(native), (DirtFinderMapFloor[])MapActive.GetValue(native),
                (DirtFinderMapFloor[])MapUsed.GetValue(native)];
        public HashSet<Guid> Pressed { get; set; } = new();
        public ExtractionLoot[] Sample { get; set; } = Array.Empty<ExtractionLoot>();
        public DateTimeOffset StableSince { get; set; }
        public DateTimeOffset CommitDeadline { get; set; }
        public bool ContentsConsumed { get; set; }
        public ExtractionLoot? BagReceipt { get; set; }
        public bool FloorsAdded { get; set; }
        public int LastMapVariant { get; set; } = -1;
    }

    private sealed class Cargo(ExtractionLoot loot, PhysGrabObject physical, ItemValuableBox? box)
    {
        public ExtractionLoot Loot { get; } = loot;
        public PhysGrabObject Physical { get; } = physical;
        public ItemValuableBox? Box { get; } = box;
    }
    private readonly CrewExtractionPlan plan;
    private readonly CrewExtractionLedger ledger;
    private readonly PrivateRoom expected;
    private Room room;
    private readonly Guid local;
    private readonly Guid localCrew;
    private IReadOnlyDictionary<Guid, Player> actors;
    private readonly IReadOnlyDictionary<Guid, Guid> crews;
    private readonly Dictionary<PlayerAvatar, Guid> byAvatar;
    private readonly PlayerAvatar[] ownCrew;
    private readonly Dictionary<int, Pad> pads;
    private readonly StockTruckSeal localTruck;
    private readonly Vector3 localDock;
    private readonly Action<string> fail;
    private readonly Scene scene;
    private readonly SortedDictionary<int, CrewExtractionPacket> nextEpoch = new();
    private readonly Queue<CrewExtractionPacket> reconnectHistory = new();
    private bool released;
    private bool freezeNewBonusCommits = true;
    private bool reconnectHeld;
    private MissionDepartureHud? bonusNotice;

    private StockCrewExtraction(CrewExtractionPlan plan, PrivateRoom expected, Room room, Guid local, Guid authority,
        IReadOnlyDictionary<Guid, Guid> crews, IReadOnlyDictionary<Guid, Player> actors, IReadOnlyDictionary<Guid, PlayerAvatar> avatars,
        Dictionary<int, Pad> pads, StockTruckSeal localTruck, Vector3 localDock, Action<string> fail)
    {
        this.plan = plan;
        this.expected = expected;
        this.room = room;
        this.local = local;
        localCrew = crews[local];
        this.actors = actors;
        this.crews = crews;
        this.pads = pads;
        this.localTruck = localTruck;
        this.localDock = localDock;
        this.fail = fail;
        scene = SceneManager.GetActiveScene();
        byAvatar = avatars.ToDictionary(pair => pair.Value, pair => pair.Key);
        ownCrew = avatars.Where(pair => crews[pair.Key] == localCrew).Select(pair => pair.Value).ToArray();
        ledger = new CrewExtractionLedger(plan, crews, authority, openFirst: true);
    }

    private bool InRoom => ReferenceEquals(room, PhotonNetwork.CurrentRoom) && !room.IsOpen && scene == SceneManager.GetActiveScene();
    private bool OwnsAuthority => InRoom && ledger.Authority == local && IsMaster(actors[local]);
    public CrewObjective LocalObjective => ledger.Objective(localCrew);
    public ExtractionPoint? LocalActive => pads.TryGetValue(LocalObjective.ActivePoint, out var pad) ? pad.Native : null;
    public Vector3 LocalTruck => localDock;
    public string LayoutDigest => plan.Digest;
    public bool Ready(Guid crew) => ledger.Objective(crew).Ready;
    internal int Epoch => ledger.Epoch;
    internal int LedgerRevision => ledger.Revision;
    internal string LedgerDigest => ledger.CheckpointDigest();
    internal void HoldForReconnect(bool hold) => reconnectHeld = hold;
    internal void RebindRoom(Room rebound, IReadOnlyDictionary<Guid, Player> joined)
    {
        room = rebound;
        actors = joined;
    }
    internal bool FinalEnemyPressure
    {
        get
        {
            if (!released || !InRoom)
                return false;
            var present = false;
            foreach (var (member, actor) in actors)
            {
                if (!IsPresent(actor))
                    continue;
                present = true;
                if (!Ready(crews[member]))
                    return false;
            }
            return present;
        }
    }
    public bool IsAlive(Guid member) => byAvatar.Any(pair => pair.Value == member && pair.Key &&
        Dead.GetValue(pair.Key) is false && Disabled.GetValue(pair.Key) is false && IsPresent(actors[member]));
    public CrewSettlement? Settlement(OriginBoundary origin, Departure departure) => ledger.Settlement(origin, departure);
    internal (int Extracted, int Bonus) MissionEarnings(Guid crew)
    {
        var bonus = ledger.PaidBonus(crew);
        return (ledger.Objective(crew).Banked - bonus, bonus);
    }
    public bool IsLocalScreen(TruckScreenText screen) => localTruck.Screen == screen;
    public bool LocalCrewAboard
    {
        get
        {
            var living = ownCrew.Where(avatar => avatar && Dead.GetValue(avatar) is false && Disabled.GetValue(avatar) is false).ToArray();
            return living.Length > 0 && living.All(avatar => localTruck.Contains(avatar.transform.position));
        }
    }

    public static StockCrewExtraction? Bind(PrivateRoom expected, Room room, Guid local, Guid authority,
        IReadOnlyDictionary<Guid, Guid> crews, IReadOnlyDictionary<Guid, CrewQuota> quotas,
        IReadOnlyDictionary<Guid, StockTruckSeal> trucks, IReadOnlyDictionary<Guid, Player> actors,
        IReadOnlyDictionary<Guid, PlayerAvatar> avatars, Action<string> fail)
    {
        var scene = SceneManager.GetActiveScene();
        if (!Map.Instance || !VerifySpawnedValue(scene, quotas.Values))
            return null;
        var pads = new Dictionary<int, Pad>();
        foreach (var point in UnityEngine.Object.FindObjectsByType<ExtractionPoint>(FindObjectsSortMode.None))
        {
            if (point.gameObject.scene != scene)
                continue;
            if (!point.TryGetComponent<PhotonView>(out var view) || !view.IsRoomView || view.ViewID <= 0 ||
                PhotonView.Find(view.ViewID) != view || Platform.GetValue(point) is not Transform platform || !platform ||
                Button.GetValue(point) is not StaticGrabObject button || !button ||
                ButtonLight.GetValue(point) is not Light light || !light || GoalScreen.GetValue(point) is not TextMeshPro screen || !screen ||
                SurplusPosition.GetValue(point) is not Transform surplus || !surplus)
                return null;
            if (RoomVolumeObject.GetValue(point) is not GameObject volume || !volume ||
                !volume.TryGetComponent<RoomVolume>(out var roomVolume) || IsExtractionVolume.GetValue(roomVolume) is not true ||
                !volume.TryGetComponent<BoxCollider>(out var box) || !box.isTrigger || !box.enabled ||
                !pads.TryAdd(view.ViewID, new Pad(point, view, platform, box, button, light, screen, surplus)))
                return null;
        }

        var origins = quotas.Select(pair => new CrewExtractionOrigin(pair.Key, pair.Value, Position(trucks[pair.Key].Door.position)));
        var sites = pads.Where(pair => pair.Value.Floors.All(floors => floors is { Length: > 0 } && floors.All(floor => floor)))
            .Select(pair => new ExtractionSite(pair.Key, Position(pair.Value.Native.transform.position)));
        var docks = new Dictionary<Guid, Vector3>();
        var startingPads = new Dictionary<Guid, int>();
        foreach (var (crew, truck) in trucks)
        {
            var opening = truck.Door.GetComponentInParent<StartRoom>();
            if (!truck.TryDock(0, out var dock) || !opening)
                return null;
            var points = opening.GetComponentsInChildren<ExtractionPoint>(false);
            if (points.Length != 1 || !points[0].TryGetComponent<PhotonView>(out var first) ||
                !pads.ContainsKey(first.ViewID))
                return null;
            docks.Add(crew, dock);
            startingPads.Add(crew, first.ViewID);
        }
        var plan = CrewExtractionPlan.Assign(origins, sites, (crew, site) => WalkingCost(docks[crew.Crew], pads[site.View]), startingPads);
        var localTruck = trucks[crews[local]];
        if (plan is null)
            return null;

        return new StockCrewExtraction(plan, expected, room, local, authority, crews, actors, avatars, pads, localTruck, docks[crews[local]], fail);
    }

    public bool Owns(ExtractionPoint point) => point.TryGetComponent<PhotonView>(out var view) &&
        plan.Points.TryGetValue(view.ViewID, out var assignment) && assignment.Crew == localCrew;

    public ExtractionPoint? TrackerTarget(Vector3 position, ItemTracker tracker)
    {
        if (TrackerPhysical.GetValue(tracker) is PhysGrabObject physical && physical)
        {
            var holders = GrabberMembers((List<PhysGrabber>)CargoGrabbers.GetValue(physical));
            var crewsHoldingTracker = holders.Select(member => crews[member]).Distinct().Take(2).ToArray();
            if (crewsHoldingTracker.Length == 1)
            {
                var assigned = plan.Points.Values.Where(point => point.Crew == crewsHoldingTracker[0] &&
                    ledger.Phase(point.View) == CrewExtractionPhase.Available)
                    .OrderBy(point => (pads[point.View].Native.transform.position - position).sqrMagnitude)
                    .Select(point => pads[point.View].Native).FirstOrDefault();
                if (assigned)
                    return assigned;
            }
        }
        TrackerCurrent.SetValue(tracker, null);
        return null;
    }

    public bool InInterestRange(Vector3 position) => plan.Points.Keys.Any(view =>
        ledger.Phase(view) is CrewExtractionPhase.Open or CrewExtractionPhase.Committing &&
        (pads[view].Native.transform.position - position).sqrMagnitude < 5625f);

    public bool Promote(Guid successor, int epoch)
    {
        if (!actors.TryGetValue(successor, out var actor) || !IsMaster(actor) || !ledger.Promote(successor, epoch))
            return false;
        foreach (var pad in pads.Values)
        {
            pad.Pressed = GrabberMembers((List<PhysGrabber>)ButtonGrabbers.GetValue(pad.Button)).ToHashSet();
            pad.Sample = Array.Empty<ExtractionLoot>();
        }
        foreach (var packet in nextEpoch.Values)
            if (!AcceptAndPresent(successor, packet))
            {
                fail("crew_extraction_epoch_conflict");
                break;
            }
        nextEpoch.Clear();
        return true;
    }

    public void Receive(EventData message)
    {
        if (!InRoom || message.Sender != room.MasterClientId || !room.Players.TryGetValue(message.Sender, out var sender) ||
            !IsMaster(sender) || sender.IsLocal || message.CustomData is not byte[] data || CrewExtractionPacket.Decode(data) is not { } packet ||
            packet.Encounter != expected.Encounter || packet.Room != expected.Id ||
            packet.Sequence <= ledger.Revision)
            return;

        if (sender == actors[ledger.Authority] && packet.Epoch == ledger.Epoch && !AcceptAndPresent(ledger.Authority, packet))
            fail("crew_extraction_event_conflict");
        else if (sender != actors[ledger.Authority] && packet.Epoch == ledger.Epoch + 1 && actors.Values.Contains(sender))
        {
            // A successor can receive the final continuity acknowledgement before another peer.
            if (nextEpoch.Count >= 128 || !nextEpoch.TryAdd(packet.Sequence, packet))
                fail("crew_extraction_epoch_buffer");
        }
    }

    public void Tick(DateTimeOffset now, bool freezeNewCommits)
    {
        if (!InRoom)
            return;
        freezeNewBonusCommits = freezeNewCommits;
        if (!released)
        {
            foreach (var pad in pads.Values)
            {
                var assigned = plan.Points.ContainsKey(pad.View.ViewID);
                pad.Platform.gameObject.SetActive(assigned);
                pad.Volume.gameObject.SetActive(assigned);
                pad.Button.enabled = assigned;
                if (assigned)
                {
                    RaiseTube(pad.Native);
                    if (plan.Points[pad.View.ViewID].Crew != localCrew)
                        AddRivalMarker(pad.Native, pad.Platform, pad.Screen);
                }
            }
            released = true;
        }
        UpdatePresentation();
        if (!OwnsAuthority)
            return;

        var physical = RoundDirector.instance && PhysObjects.GetValue(RoundDirector.instance) is List<PhysGrabObject> list
            ? list.ToArray() : Array.Empty<PhysGrabObject>();
        // Complete in-flight commitments before a handoff snapshot. Preserve open pads through the switch.
        foreach (var (view, point) in plan.Points.OrderBy(pair => pair.Key))
        {
            var pad = pads[view];
            var phase = ledger.Phase(view);
            if (phase == CrewExtractionPhase.Committing)
                Settle(pad, now);
            else if (!freezeNewCommits && phase != CrewExtractionPhase.Complete && !Ready(point.Crew))
                ObservePad(point, pad, physical, now);
        }
    }

    private void ObservePad(CrewExtractionPoint point, Pad pad, PhysGrabObject[] physical, DateTimeOffset now)
    {
        var view = point.View;
        var phase = ledger.Phase(view);
        var pressed = GrabberMembers((List<PhysGrabber>)ButtonGrabbers.GetValue(pad.Button))
            .Where(member => ledger.CanControl(view, member)).ToHashSet();
        var action = phase == CrewExtractionPhase.Open ? CrewExtractionAction.Cancel : CrewExtractionAction.Open;
        var actor = pressed.Except(pad.Pressed).OrderBy(member => member).FirstOrDefault();
        if (actor != Guid.Empty && (phase == CrewExtractionPhase.Open || ledger.Objective(point.Crew).ActivePoint == 0))
        {
            if (!Publish(view, action, actor))
                return;
            pad.Sample = Array.Empty<ExtractionLoot>();
            pad.StableSince = now;
            pad.Pressed = pressed;
            return;
        }
        pad.Pressed = pressed;
        if (phase != CrewExtractionPhase.Open)
            return;

        var cargo = Sample(pad, physical).OrderBy(item => item.Loot.View).ToArray();
        var contents = cargo.Select(item => item.Loot).ToArray();
        var amount = contents.Sum(item => (long)item.Dollars);
        if (contents.Length > CrewExtractionPacket.MaximumLoot || amount > CrewExtractionPacket.MaximumHaul)
        {
            fail("crew_extraction_capacity");
            return;
        }
        if (ledger.Objective(point.Crew).VisibleHaul != amount && !Publish(view, CrewExtractionAction.Sample, amount: (int)amount))
            return;
        if (!contents.SequenceEqual(pad.Sample))
        {
            pad.StableSince = now;
            pad.Sample = contents;
            return;
        }
        if (amount < point.Goal || now - pad.StableSince < TimeSpan.FromSeconds(1.25) ||
            !Publish(view, CrewExtractionAction.Reserve, contents: contents))
            return;

        pad.CommitDeadline = now.AddSeconds(12);
        foreach (var item in cargo)
        {
            if (item.Box)
                DrainBox.Invoke(item.Box, null);
            else
                RemoveCargo.Invoke(item.Physical, null);
        }
    }

    private IEnumerable<Guid> GrabberMembers(List<PhysGrabber> grabbers)
    {
        foreach (var grabber in grabbers)
        {
            if (!grabber || GrabberAvatar.GetValue(grabber) is not PlayerAvatar avatar || !avatar ||
                Dead.GetValue(avatar) is not false || Disabled.GetValue(avatar) is not false ||
                !byAvatar.TryGetValue(avatar, out var member) || !IsPresent(actors[member]) ||
                avatar.GetComponent<PhotonView>().Owner != actors[member])
                continue;
            yield return member;
        }
    }

    private static void RaiseTube(ExtractionPoint point)
    {
        if (Tube.GetValue(point) is Transform tube && tube)
            tube.localPosition = (Vector3)TubeOrigin.GetValue(point);
    }

    internal static void MarkSyntheticRivalPad(ExtractionPoint point)
    {
        if (Platform.GetValue(point) is Transform platform && platform &&
            GoalScreen.GetValue(point) is TextMeshPro screen && screen)
            AddRivalMarker(point, platform, screen);
        SilenceNonLocalControls(point);
    }

    internal static void DisableUnassignedPad(ExtractionPoint point)
    {
        SilenceNonLocalControls(point);
        if (RoomVolumeObject.GetValue(point) is GameObject zone && zone && zone.TryGetComponent<RoomVolume>(out var roomVolume))
            IsExtractionVolume.SetValue(roomVolume, false);
    }

    private static void SilenceNonLocalControls(ExtractionPoint point)
    {
        HideStockDisplays(point);
        if (Button.GetValue(point) is StaticGrabObject button && button)
            button.enabled = false;
        if (ButtonLight.GetValue(point) is Light light && light)
            light.enabled = false;
        if (ButtonMesh.GetValue(point) is MeshRenderer mesh && mesh &&
            ButtonOffMaterial.GetValue(point) is Material material && material)
            mesh.sharedMaterial = material;
    }

    private static void HideStockDisplays(ExtractionPoint point)
    {
        if (GoalScreen.GetValue(point) is TextMeshPro goal && goal)
            goal.enabled = false;
        if (TubeScreen.GetValue(point) is TextMeshPro tube && tube)
            tube.enabled = false;
        if (TubeScreenLight.GetValue(point) is Light light && light)
            light.enabled = false;
    }

    private static void AddRivalMarker(ExtractionPoint point, Transform platform, TextMeshPro screen)
    {
        var approach = Ramp.GetValue(point) is Transform ramp && ramp && ramp.parent
            ? ramp.parent.TransformPoint(Read<Vector3>(RampRest, point)) : screen.transform.position;
        var outward = Vector3.ProjectOnPlane(approach - platform.position, Vector3.up);
        if (outward.sqrMagnitude < 0.01f)
            outward = Vector3.ProjectOnPlane(-screen.transform.forward, Vector3.up);
        // The button side gives the text a stable front even if the ramp or tube moves.
        var buttonSide = Button.GetValue(point) is StaticGrabObject button && button
            ? Vector3.ProjectOnPlane(button.transform.position - platform.position, Vector3.up) : Vector3.zero;
        var facing = buttonSide.sqrMagnitude >= 0.01f ? buttonSide.normalized : outward.normalized;
        approach.y = platform.position.y;
        var fallback = TubeScreen.GetValue(point) is TextMeshPro tube && tube ? tube.transform : screen.transform;
        RivalOwnershipMarker.ForExtractor(point.transform, approach + outward.normalized, facing, fallback, screen.font);
    }

    internal static BoxCollider? OpenSyntheticPad(ExtractionPoint point)
    {
        if (RoomVolumeObject.GetValue(point) is not GameObject zone || !zone || !zone.TryGetComponent<BoxCollider>(out var volume) ||
            !volume.isTrigger || Platform.GetValue(point) is not Transform platform || !platform ||
            Button.GetValue(point) is not StaticGrabObject button || !button || GoalScreen.GetValue(point) is not TextMeshPro screen || !screen ||
            ButtonLight.GetValue(point) is not Light light || !light)
            return null;
        platform.gameObject.SetActive(true);
        if (zone.TryGetComponent<RoomVolume>(out var roomVolume))
            IsExtractionVolume.SetValue(roomVolume, false);
        volume.gameObject.SetActive(true);
        RaiseTube(point);
        button.enabled = false;
        screen.enabled = false;
        light.enabled = false;
        return volume;
    }

    internal static IEnumerable<(PhysGrabObject Physical, ItemValuableBox? Box, int Dollars)> TestCargo(BoxCollider volume) =>
        RoundDirector.instance && PhysObjects.GetValue(RoundDirector.instance) is List<PhysGrabObject> list
            ? SettledCargo(volume, list.ToArray(), volume.gameObject.scene) : [];

    internal static void ConsumeTestCargo(PhysGrabObject physical, ItemValuableBox? box)
    {
        if (box)
            DrainBox.Invoke(box, null);
        else
            RemoveCargo.Invoke(physical, null);
    }

    private static IEnumerable<(PhysGrabObject Physical, ItemValuableBox? Box, int Dollars)> SettledCargo(BoxCollider volume,
        IEnumerable<PhysGrabObject> objects, Scene scene)
    {
        var absorbing = (HashSet<PhysGrabObject>)ClaimedContents.GetValue(null);
        foreach (var physical in objects.Distinct())
        {
            if (!physical || !physical.isActiveAndEnabled || physical.gameObject.scene != scene || absorbing.Contains(physical) ||
                CargoHidden.GetValue(physical) is not false ||
                ((List<PhysGrabber>)CargoGrabbers.GetValue(physical)).Any(grabber => grabber) ||
                ItemBody.GetValue(physical) is not Rigidbody body || !body || !Contains(volume, body.worldCenterOfMass))
                continue;
            var box = physical.GetComponent<ItemValuableBox>();
            if (box && ((System.Collections.IList)ActiveAbsorptions.GetValue(box)).Count > 0)
                continue;
            var dollars = box ? box.CurrentValue :
                physical.TryGetComponent<ValuableObject>(out var valuable) && ValueSet.GetValue(valuable) is true &&
                CurrentValue.GetValue(valuable) is float current ? current : 0f;
            if (dollars is >= 1f and <= CrewExtractionPacket.MaximumHaul)
                yield return (physical, box, (int)dollars);
        }
    }

    private IEnumerable<Cargo> Sample(Pad pad, IEnumerable<PhysGrabObject> objects)
    {
        foreach (var (physical, box, dollars) in SettledCargo(pad.Volume, objects, scene))
            if (physical.TryGetComponent<PhotonView>(out var view) && view.IsRoomView && view.IsMine &&
                view.ViewID > 0 && view.ViewID == view.InstantiationId && PhotonView.Find(view.ViewID) == view && !ledger.Claimed(view.ViewID))
                yield return new Cargo(new ExtractionLoot(view.ViewID, dollars, box), physical, box);
    }

    private void Settle(Pad pad, DateTimeOffset now)
    {
        if (now >= pad.CommitDeadline)
        {
            fail("crew_extraction_receipt_timeout");
            return;
        }
        var view = pad.View.ViewID;
        pad.ContentsConsumed = pad.ContentsConsumed || ledger.Consumed(view, NativeConsumption);
        if (!pad.ContentsConsumed)
            return;

        var returned = ledger.Returned(view);
        if (returned > 0 && pad.BagReceipt is null)
        {
            var prefabField = returned > 10000 ? SurplusLarge : returned > 5000 ? SurplusMedium : SurplusSmall;
            var prefab = (GameObject)prefabField.GetValue(AssetManager.instance);
            var bag = PhotonNetwork.InstantiateRoomObject(SurplusPath + prefab.name, pad.Surplus.position, Quaternion.identity);
            if (!bag || !bag.TryGetComponent<PhotonView>(out var roomView) || !roomView.IsRoomView ||
                roomView.ViewID <= 0 || PhotonView.Find(roomView.ViewID) != roomView ||
                !bag.TryGetComponent<ValuableObject>(out var valuable))
            {
                fail("crew_extraction_surplus_spawn");
                return;
            }
            ValueOverride.SetValue(valuable, returned);
            InitializeValue.Invoke(valuable, null);
            if (ValueSet.GetValue(valuable) is not true || CurrentValue.GetValue(valuable) is not float amount || amount != returned)
            {
                fail("crew_extraction_surplus_value");
                return;
            }
            // A verified room bag is now contestable. Keep its issuance receipt across send retries.
            pad.BagReceipt = new ExtractionLoot(roomView.ViewID, (int)amount);
        }
        if (ledger.CanCredit(view, pad.BagReceipt) &&
            Publish(view, CrewExtractionAction.Credit, amount: returned, surplusView: pad.BagReceipt?.View ?? 0))
            StockCrewLife.RescueHeads(position => Contains(pad.Volume, position));
    }

    private static bool NativeConsumption(ExtractionLoot item)
    {
        var original = PhotonView.Find(item.View);
        return item.Container ? original && original.TryGetComponent<ItemValuableBox>(out var box) && box.CurrentValue == 0f : !original;
    }

    internal bool IsBonusAuthority => released && !reconnectHeld && OwnsAuthority;
    internal const int BonusSettlementProtocol = 2;
    private const string BonusSettlementProperty = "weightedExtractSettlementProtocol";
    internal bool IsBonusLiftReady => IsBonusAuthority && !freezeNewBonusCommits && ledger.BonusCrew == Guid.Empty &&
        ledger.NextShipmentSequence == 0;
    private bool SettlementPeersReady => room.Players.Count > 0 && room.Players.Values.All(player =>
        player.CustomProperties.TryGetValue(BonusSettlementProperty, out var version) && version is BonusSettlementProtocol);
    internal int NextBonusShipmentSequence => ledger.NextShipmentSequence;
    internal bool IsCargoClaimed(int view) => ledger.Claimed(view);

    internal int ActivatingActor(PhysGrabObject physical)
    {
        if (!OwnsAuthority || LastCargoGrabber.GetValue(physical) is not PlayerAvatar avatar || !avatar ||
            !byAvatar.TryGetValue(avatar, out var member) || !IsAlive(member))
            return 0;
        return actors[member].ActorNumber;
    }

    internal int BonusCrewSide(int actor)
    {
        var member = actors.FirstOrDefault(pair => pair.Value.ActorNumber == actor).Key;
        return crews.TryGetValue(member, out var crew) ? crew == localCrew ? 1 : 2 : 0;
    }

    internal int[] TramCrewActors() => !released || !InRoom ? Array.Empty<int>() : crews.Values.Distinct().OrderBy(crew => crew)
        .Select(crew => actors.Where(pair => crews[pair.Key] == crew && IsPresent(pair.Value))
            .Select(pair => pair.Value.ActorNumber).DefaultIfEmpty(0).Min()).Take(3).ToArray();

    internal bool ReserveBonusLift(int actor, int[] views, int[] dollars) => ReserveBonusCargo(actor, views, dollars, tram: false);

    internal bool ReserveTram(int actor, int[] views, int[] dollars) => ReserveBonusCargo(actor, views, dollars, tram: true);

    private bool ReserveBonusCargo(int actor, int[] views, int[] dollars, bool tram)
    {
        if (!IsBonusLiftReady || !TryReadBonusCargo(actor, views, dollars, out var member, out var items))
            return false;
        return (tram ? ledger.CanReserveTram(member, items) : ledger.CanReserveBonus(member, items)) &&
            Publish(CrewExtractionPacket.BonusPoint, tram ? CrewExtractionAction.TramReserve : CrewExtractionAction.BonusReserve, member, contents: items);
    }

    internal bool ReserveTramScaled(int actor, int[] views, int[] dollars, int payoutBasisPoints) =>
        IsBonusLiftReady && SettlementPeersReady && TryReadBonusCargo(actor, views, dollars, out var member, out var items) &&
        ledger.CanReserveTram(member, items, payoutBasisPoints) && Publish(CrewExtractionPacket.BonusPoint,
            CrewExtractionAction.TramScaledReserve, member, amount: payoutBasisPoints, contents: items);

    internal bool CanStartShipment(int actor, int sequence)
    {
        if (!IsBonusAuthority || freezeNewBonusCommits || !SettlementPeersReady)
            return false;
        var member = ActorMember(actor);
        return member != Guid.Empty && IsAlive(member) && ledger.CanStartShipment(member, sequence);
    }

    internal bool ReserveShipment(int actor, int sequence, int[] views, int[] dollars, int payoutBasisPoints) =>
        CanStartShipment(actor, sequence) && TryReadBonusCargo(actor, views, dollars, out var member, out var items) &&
        ledger.CanReserveShipment(member, sequence, items, payoutBasisPoints) &&
        Publish(CrewExtractionPacket.BonusPoint, CrewExtractionAction.ShipmentReserve, member,
            amount: payoutBasisPoints, surplusView: sequence, contents: items);

    internal bool CompleteShipment(int sequence) => OwnsAuthority && (ledger.ShipmentPaid(sequence) ||
        (ledger.ShipmentConsumed(sequence, NativeConsumption) && Publish(CrewExtractionPacket.BonusPoint,
            CrewExtractionAction.ShipmentCredit, surplusView: sequence)));

    private Guid ActorMember(int actor) => actors.FirstOrDefault(pair => pair.Value.ActorNumber == actor).Key;

    private bool TryReadBonusCargo(int actor, int[] views, int[] dollars, out Guid member, out ExtractionLoot[] items)
    {
        member = ActorMember(actor);
        items = Array.Empty<ExtractionLoot>();
        if (views is null || dollars is null || views.Length != dollars.Length || views.Length is 0 or > CrewExtractionPacket.MaximumLoot ||
            !crews.TryGetValue(member, out var crew) || !actors.Any(pair => crews[pair.Key] == crew && IsPresent(pair.Value)))
            return false;

        items = new ExtractionLoot[views.Length];
        for (var i = 0; i < views.Length; i++)
        {
            var view = PhotonView.Find(views[i]);
            if (!view || view.gameObject.scene != scene || !view.TryGetComponent<ValuableObject>(out var valuable) ||
                !view.TryGetComponent<PhysGrabObject>(out _) || ValueSet.GetValue(valuable) is not true ||
                CurrentValue.GetValue(valuable) is not float current || !(current is >= 1f and <= CrewExtractionPacket.MaximumHaul) ||
                dollars[i] != Mathf.FloorToInt(current))
                return false;
            items[i] = new ExtractionLoot(views[i], dollars[i]);
        }
        return true;
    }

    internal bool CompleteBonusLift() => OwnsAuthority && (ledger.BonusPaid ||
        (ledger.BonusConsumed(NativeConsumption) && Publish(CrewExtractionPacket.BonusPoint, CrewExtractionAction.BonusCredit)));

    internal bool CompleteTram(int actor)
    {
        if (!OwnsAuthority)
            return false;
        var member = ActorMember(actor);
        return ledger.TramPaid(member) || (ledger.TramConsumed(member, NativeConsumption) &&
            Publish(CrewExtractionPacket.BonusPoint, CrewExtractionAction.TramCredit, member));
    }

    private bool AcceptAndPresent(Guid sender, CrewExtractionPacket packet)
    {
        if (!ledger.Accept(sender, packet))
            return false;
        if (packet.Action is CrewExtractionAction.BonusReserve or CrewExtractionAction.BonusCredit or
            CrewExtractionAction.ShipmentReserve or CrewExtractionAction.ShipmentCredit)
        {
            var shipment = packet.Action is CrewExtractionAction.ShipmentReserve or CrewExtractionAction.ShipmentCredit;
            var owner = (shipment ? ledger.ShipmentCrew(packet.SurplusView) : ledger.BonusCrew) == localCrew ? "YOUR CREW" : "RIVAL CREW";
            var paid = packet.Action is CrewExtractionAction.BonusCredit or CrewExtractionAction.ShipmentCredit;
            var dollars = shipment ? ledger.ShipmentDollars(packet.SurplusView) : ledger.BonusDollars;
            try
            {
                if (bonusNotice)
                    bonusNotice.Dismiss();
                bonusNotice = MissionDepartureHud.Show(scene, paid ? "BONUS EXTRACTED" : "BONUS EXTRACT ACTIVE",
                    [paid ? $"{owner}  +${dollars / 1000}K" : owner], paid ? 5f : 4f);
            }
            catch (Exception error)
            {
                Debug.LogWarning($"Rivals bonus lift HUD: {error.Message}");
            }
        }
        return true;
    }

    private bool Publish(int point, CrewExtractionAction action, Guid actor = default, int amount = 0, int surplusView = 0,
        IReadOnlyList<ExtractionLoot>? contents = null)
    {
        if (reconnectHeld)
            return false;
        var packet = new CrewExtractionPacket(expected.Encounter, expected.Id, ledger.Epoch, ledger.Revision + 1, point,
            action, actor, amount, surplusView, contents ?? Array.Empty<ExtractionLoot>());
        if (!PhotonNetwork.RaiseEvent(EventCode, packet.Encode(),
            new RaiseEventOptions { Receivers = ReceiverGroup.Others, CachingOption = EventCaching.DoNotCache },
            new SendOptions { Reliability = true, Encrypt = true }))
            return false;
        if (AcceptAndPresent(local, packet))
        {
            reconnectHistory.Enqueue(packet);
            if (reconnectHistory.Count > 256)
                reconnectHistory.Dequeue();
            return true;
        }
        fail("crew_extraction_local_conflict");
        return false;
    }

    internal bool ResendFrom(int actor, int revision)
    {
        if (!OwnsAuthority || revision >= ledger.Revision)
            return false;
        var missing = reconnectHistory.Where(packet => packet.Epoch == ledger.Epoch && packet.Sequence > revision).ToArray();
        if (missing.Length != ledger.Revision - revision)
            return false;
        foreach (var packet in missing)
            if (!PhotonNetwork.RaiseEvent(EventCode, packet.Encode(), new RaiseEventOptions { TargetActors = [actor] },
                new SendOptions { Reliability = true, Encrypt = true }))
                return false;
        return true;
    }

    private void UpdatePresentation()
    {
        var objective = LocalObjective;
        foreach (var (view, pad) in pads)
        {
            var own = plan.Points.TryGetValue(view, out var point) && point.Crew == localCrew;
            pad.Screen.enabled = own;
            if (!own)
            {
                HideStockDisplays(pad.Native);
                pad.Light.enabled = false;
                continue;
            }
            var phase = ledger.Phase(view);
            var active = phase is CrewExtractionPhase.Open or CrewExtractionPhase.Committing;
            pad.Light.enabled = phase == CrewExtractionPhase.Open ||
                (phase == CrewExtractionPhase.Available && objective.ActivePoint == 0);
            pad.Screen.text = phase == CrewExtractionPhase.Complete ? $"\u2713  {point.Goal:N0}" :
                $"$ {(active ? objective.VisibleHaul : 0):N0} / {point.Goal:N0}";
            if (!pad.FloorsAdded)
            {
                foreach (var floor in pad.Floors.SelectMany(floors => floors).Distinct())
                    if (FloorMapObject.GetValue(floor) is not MapObject existing || !existing)
                        AddFloor.Invoke(Map.Instance, [floor]);
                pad.FloorsAdded = true;
            }
            var variant = phase == CrewExtractionPhase.Complete ? 2 : active ? 1 : 0;
            if (variant == pad.LastMapVariant)
                continue;
            for (var i = 0; i < pad.Floors.Length; i++)
                foreach (var floor in pad.Floors[i])
                    if (FloorMapObject.GetValue(floor) is MapObject marker && marker)
                        marker.gameObject.SetActive(i == variant);
            pad.LastMapVariant = variant;
        }
    }

    private bool IsPresent(Player player) => room.Players.TryGetValue(player.ActorNumber, out var actual) && actual == player && !player.IsInactive;
    private bool IsMaster(Player player) => IsPresent(player) && player.ActorNumber == room.MasterClientId;

    private static bool VerifySpawnedValue(Scene scene, IEnumerable<CrewQuota> quotas)
    {
        var values = new List<int>();
        foreach (var valuable in UnityEngine.Object.FindObjectsByType<ValuableObject>(FindObjectsSortMode.None))
        {
            if (valuable.gameObject.scene != scene || SupplementaryGenerationCompatibility.IsSupplementary(valuable) ||
                !valuable.TryGetComponent<PhysGrabObject>(out _) ||
                !valuable.TryGetComponent<PhotonView>(out var view) || !view.IsRoomView ||
                view.ViewID <= 0 || view.ViewID != view.InstantiationId || PhotonView.Find(view.ViewID) != view)
                continue;
            if (ValueSet.GetValue(valuable) is true && CurrentValue.GetValue(valuable) is float dollars &&
                dollars is > 0 and <= CrewExtractionPacket.MaximumHaul)
                values.Add((int)dollars);
        }
        return CrewExtractionPlan.CanFundCrews(quotas, values);
    }

    private static bool Contains(BoxCollider collider, Vector3 position)
    {
        var local = collider.transform.InverseTransformPoint(position) - collider.center;
        var half = collider.size * 0.5f;
        return Mathf.Abs(local.x) <= half.x && Mathf.Abs(local.y) <= half.y && Mathf.Abs(local.z) <= half.z;
    }

    private static long? WalkingCost(Vector3 entrance, Pad pad)
    {
        var floor = pad.Volume.transform.TransformPoint(pad.Volume.center - Vector3.up * pad.Volume.size.y * 0.5f);
        if (!NavMesh.SamplePosition(floor, out var padAccess, 3.5f, NavMesh.AllAreas))
            return null;
        var path = new NavMeshPath();
        if (!NavMesh.CalculatePath(entrance, padAccess.position, NavMesh.AllAreas, path) || path.status != NavMeshPathStatus.PathComplete)
            return null;
        var corners = path.corners;
        var distance = Vector3.Distance(padAccess.position, floor);
        for (var i = 1; i < corners.Length; i++)
            distance += Vector3.Distance(corners[i - 1], corners[i]);
        return !float.IsNaN(distance) && !float.IsInfinity(distance) ? Mathf.RoundToInt(distance * 10f) : null;
    }

    private static ExtractionPosition Position(Vector3 vector) =>
        new(Mathf.RoundToInt(vector.x * 100), Mathf.RoundToInt(vector.y * 100), Mathf.RoundToInt(vector.z * 100));
}
