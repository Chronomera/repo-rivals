using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx.Logging;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using Rivals.Rules;
using Steamworks;
using Steamworks.Data;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Rivals.Plugin;

internal sealed class StockObserver(ManualLogSource logger) : IDisposable
{
    private static StockObserver? active;
    private readonly Harmony harmony = new(RivalsPlugin.Id + ".observe");
    private readonly Dictionary<MethodBase, string> signals = new();
    private readonly Dictionary<(Type, string), FieldInfo> fields = new();
    private readonly ConditionalWeakTable<object, Sample> samples = new();
    private readonly ConditionalWeakTable<Room, RoomTag> rooms = new();
    private Trace? trace;
    private ReadCapsule? readCapsule;
    private bool failed;
    private int roomSequence;
    private int sceneSequence;

    public void Start()
    {
        // Resolve the complete contract before installing any patches.
        foreach (var target in ProbeTargets.Calls)
            signals.Add(GameMethods.Resolve(target), target.Signal);

        var door = GameMethods.Resolve(ProbeTargets.Door);
        var screen = GameMethods.Resolve(ProbeTargets.Screen);
        var extractor = GameMethods.Resolve(ProbeTargets.Extractor);
        var wipe = GameMethods.Resolve(ProbeTargets.Wipe);
        var leftBehind = GameMethods.Resolve(ProbeTargets.LeftBehind);
        readCapsule = (ReadCapsule)GameMethods.Resolve(ProbeTargets.StockCapsule).CreateDelegate(typeof(ReadCapsule));
        foreach (var (typeName, name, fieldType) in ProbeTargets.ReadFields.Concat(ProbeTargets.InjectedFields))
        {
            var type = GameMethods.ResolveType(typeName);
            var field = AccessTools.DeclaredField(type, name);
            if (field is null || field.FieldType.FullName != fieldType)
                throw new MissingFieldException(typeName, name);

            fields.Add((type, name), field);
        }

        var folder = Path.Combine(BepInEx.Paths.BepInExRootPath, "RivalsDiagnostics");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"stock-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.ndjson");
        trace = new Trace(new StreamWriter(File.Open(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read)), 8192);

        foreach (var method in signals.Keys)
        {
            var prefix = method.IsStatic ? nameof(BeforeStatic) : nameof(Before);
            var postfix = method.IsStatic ? nameof(AfterStatic) : nameof(After);
            harmony.Patch(method, prefix: Patch(prefix), postfix: Patch(postfix));
        }

        harmony.Patch(door, postfix: Patch(nameof(DoorFrame)));
        harmony.Patch(screen, postfix: Patch(nameof(ScreenFrame)));
        harmony.Patch(extractor, postfix: Patch(nameof(ExtractorFrame)));
        harmony.Patch(wipe, postfix: Patch(nameof(WipeFrame)));
        harmony.Patch(leftBehind, postfix: Patch(nameof(LeftBehindFrame)));
        active = this;
        Record("observer_started", "sample");
    }

    private TField Read<TObject, TField>(TObject instance, string key) => (TField)fields[(typeof(TObject), key)].GetValue(instance)!;

    private static HarmonyMethod Patch(string name) => new(typeof(StockObserver), name);

    private static void Before(MethodBase __originalMethod, object? __instance, object[] __args) =>
        active?.OnCall(__originalMethod, __instance, __args, "enter");

    private static void After(MethodBase __originalMethod, object? __instance, object[] __args) =>
        active?.OnCall(__originalMethod, __instance, __args, "return");

    private static void BeforeStatic(MethodBase __originalMethod, object[] __args) =>
        active?.OnCall(__originalMethod, null, __args, "enter");

    private static void AfterStatic(MethodBase __originalMethod, object[] __args) =>
        active?.OnCall(__originalMethod, null, __args, "return");

    private void OnCall(MethodBase method, object? instance, object[] args, string phase)
    {
        if (!Recording)
            return;

        try
        {
            var signal = signals[method];
            var obj = instance as Component;
            switch (instance)
            {
                case LevelGenerator generation:
                    Record(signal, phase, obj, 0, ("modulesReady", Read<LevelGenerator, int>(generation, "ModulesReadyPlayers")),
                        ("enemiesReady", Read<LevelGenerator, int>(generation, "EnemyReadyPlayers")),
                        ("playersReady", Read<LevelGenerator, int>(generation, "playerSpawned")),
                        ("generated", Flag(generation.Generated)));
                    return;
                case ValuableDirector valuable:
                    Record(signal, phase, obj, 0, ("valuablesReady", Read<ValuableDirector, int>(valuable, "valuableSpawnPlayerReady")));
                    return;
                case ExtractionPoint extraction:
                    Record(signal, phase, obj, View(extraction), ("requestedState", Convert.ToInt32(args[0])));
                    return;
                case PlayerAvatar avatar:
                    var head = Read<PlayerAvatar, PlayerDeathHead?>(avatar, "playerDeathHead");
                    Record(signal, phase, obj, View(avatar), ("disabled", Flag(Read<PlayerAvatar, bool>(avatar, "isDisabled"))),
                        ("headObject", head ? head!.GetInstanceID() : 0));
                    return;
                case SteamLobbyManager when args.Length > 0 && args[0] is Lobby lobby && SteamClient.IsValid:
                    Record(signal, phase, obj, 0, ("steamOwnerLocal", Flag(lobby.Owner.Id == SteamClient.SteamId)),
                        ("steamMembers", lobby.MemberCount));
                    return;
                case PhysGrabObject grabbable:
                    if (grabbable.TryGetComponent<ValuableObject>(out var valuableObject))
                    {
                        var grabber = args.Length == 1 ? args[0] as PhysGrabber : null;
                        RecordValuable(signal, phase, valuableObject, View(grabber));
                    }
                    return;
                case PhysGrabObjectImpactDetector impact:
                    var damaged = Read<PhysGrabObjectImpactDetector, ValuableObject?>(impact, "valuableObject");
                    if (damaged)
                        RecordValuable(signal, phase, damaged!, 0);
                    return;
            }

            switch (signal)
            {
                case "change_level":
                    Record(signal, phase, obj, 0, ("arg0", Flag((bool)args[0])), ("arg1", Flag((bool)args[1])),
                        ("changeType", Convert.ToInt32(args[2])));
                    break;
                case "save_delete_check":
                    Record(signal, phase, obj, 0, ("requested", Flag((bool)args[0])));
                    break;
                case "run_currency_set":
                case "run_total_haul_set":
                    Record(signal, phase, obj, 0, ("value", (int)args[0]));
                    break;
                case "room_disconnected":
                case "connect_disconnected":
                    Record(signal, phase, obj, 0, ("cause", (int)(DisconnectCause)args[0]));
                    break;
                case "voice_pun_state":
                case "voice_state":
                case "pun_state":
                    Record(signal, phase, obj, 0, ("from", (int)(ClientState)args[0]), ("to", (int)(ClientState)args[1]));
                    break;
                case "stock_room_create_failed":
                case "stock_room_join_failed":
                    Record(signal, phase, obj, 0, ("code", (short)args[0]));
                    break;
                case "stock_room_created":
                case "stock_room_join":
                    var room = PhotonNetwork.CurrentRoom;
                    Record(signal, phase, obj, 0, ("sceneSync", Flag(PhotonNetwork.AutomaticallySyncScene)),
                        ("visible", Flag(room?.IsVisible == true)), ("open", Flag(room?.IsOpen == true)),
                        ("seats", room?.MaxPlayers ?? 0), ("reserved", room?.ExpectedUsers?.Length ?? 0));
                    break;
                case "pun_load_level":
                case "pun_load_scoped_local":
                    Record(signal, phase, obj, 0, ("sceneSync", Flag(PhotonNetwork.AutomaticallySyncScene)));
                    Flush();
                    break;
                case "truck_screen_advance":
                case "truck_screen_close_start":
                    Record(signal, phase, obj, View(obj));
                    if (phase == "enter" && obj)
                        SampleBodies(obj!);
                    break;
                case "scene_switch_save_intent":
                    Record(signal, phase, obj, 0, ("arg0", Flag((bool)args[0])), ("arg1", Flag((bool)args[1])));
                    if (phase == "enter") Flush();
                    break;
                default:
                    Record(signal, phase, obj, View(obj));
                    break;
            }
        }
        catch (Exception error) { Fault(error); }
    }

    private static void DoorFrame(TruckDoor __instance, bool ___fullyOpen, bool ___doorOpen, float ___doorEval) =>
        active?.Motion(__instance, ProbeTargets.Door.Signal, Flag(___doorOpen) | (Flag(___fullyOpen) << 1), ___doorEval);

    private static void ScreenFrame(TruckScreenOpen __instance, bool ___doorClose, bool ___doorDone, bool ___openScreenActive, float ___openScreenCurveTimer) =>
        active?.Motion(__instance, ProbeTargets.Screen.Signal,
            Flag(___doorClose) | (Flag(___doorDone) << 1) | (Flag(___openScreenActive) << 2) |
            (Flag(___openScreenCurveTimer >= 1f) << 3), ___openScreenCurveTimer);

    private void Motion(Component instance, string signal, int flags, float progress)
    {
        if (!Recording)
            return;

        try
        {
            if (!Changed(instance, flags))
                return;

            // This samples candidate components and colliders. It is not a physical closure event.
            var enabledColliders = instance.GetComponentsInChildren<Collider>().Count(collider => collider.enabled && !collider.isTrigger);
            Record(signal, "sample", instance, View(instance), ("flags", flags), ("curveMilli", ToMilli(progress)),
                ("localYMilli", ToMilli(instance.transform.localPosition.y)), ("solidColliders", enabledColliders));
            if (instance is TruckScreenOpen && (flags & 1) != 0)
                SampleBodies(instance);
        }
        catch (Exception error) { Fault(error); }
    }

    private static void ExtractorFrame(ExtractionPoint __instance, ExtractionPoint.State ___currentState,
        int ___haulGoal, int ___extractionHaul) => active?.ExtractorState(__instance, (int)___currentState, ___haulGoal, ___extractionHaul);

    private static void WipeFrame(RunManager __instance, bool ___allPlayersDead) =>
        active?.Edge(__instance, ProbeTargets.Wipe.Signal, ___allPlayersDead);

    private static void LeftBehindFrame(TruckScreenText __instance, bool ___selfDestructingPlayers) =>
        active?.Edge(__instance, ProbeTargets.LeftBehind.Signal, ___selfDestructingPlayers);

    private void Edge(Component instance, string signal, bool state)
    {
        if (!Recording)
            return;

        try
        {
            if (Changed(instance, Flag(state)))
                Record(signal, "sample", instance, View(instance), ("active", Flag(state)));
        }
        catch (Exception error) { Fault(error); }
    }

    private void ExtractorState(ExtractionPoint instance, int state, int goal, int haul)
    {
        if (!Recording)
            return;

        try
        {
            if (!Changed(instance, state))
                return;

            Record(ProbeTargets.Extractor.Signal, "sample", instance, View(instance), ("state", state),
                ("goal", goal), ("extractionHaul", haul));
        }
        catch (Exception error) { Fault(error); }
    }

    private void RecordValuable(string signal, string phase, ValuableObject valuable, int grabberView)
    {
        valuable.TryGetComponent<PhotonView>(out var view);
        Record(signal, phase, valuable, view ? view.ViewID : 0,
            ("valueMilli", ToMilli(Read<ValuableObject, float>(valuable, "dollarValueCurrent"))),
            ("ownerActor", view ? view.OwnerActorNr : 0), ("controllerActor", view ? view.ControllerActorNr : 0),
            ("creatorActor", view ? view.CreatorActorNr : 0), ("grabberView", grabberView));
    }

    private void SampleBodies(Component door)
    {
        // This is a measurement in the observed door's coordinate system. It does not
        // define the truck interior or attest that the doorway physically closed.
        var avatars = SemiFunc.PlayerGetList();
        if (avatars is null || readCapsule is null)
            return;

        foreach (var avatar in avatars)
        {
            if (!avatar)
                continue;
            var volume = Read<PlayerAvatar, RoomVolumeCheck?>(avatar, "RoomVolumeCheck");
            var disabled = Read<PlayerAvatar, bool>(avatar, "isDisabled");
            var a = default(Vector3);
            var b = default(Vector3);
            var radius = 0f;
            var hasBody = !disabled && volume && Read<RoomVolumeCheck, PlayerAvatar?>(volume!, "player") == avatar &&
                readCapsule(volume!, out a, out b, out radius);
            var local = hasBody ? door.transform.InverseTransformPoint((a + b) * 0.5f) : default;
            Record(ProbeTargets.StockCapsule.Signal, "sample", avatar, View(avatar),
                ("doorObject", door.GetInstanceID()), ("doorView", View(door)), ("hasBody", Flag(hasBody)),
                ("xMilli", ToMilli(local.x)), ("yMilli", ToMilli(local.y)), ("zMilli", ToMilli(local.z)),
                ("radiusMilli", ToMilli(radius)), ("stockInTruck", Flag(volume && Read<RoomVolumeCheck, bool>(volume!, "inTruck"))),
                ("disabled", Flag(disabled)), ("dying", Flag(Read<PlayerAvatar, bool>(avatar, "deadSet"))));
        }
    }

    private bool Changed(object instance, int value)
    {
        var sample = samples.GetOrCreateValue(instance);
        if (sample.Value == value)
            return false;

        sample.Value = value;
        return true;
    }

    public void SceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (!Recording)
            return;

        try
        {
            sceneSequence++;
            Record("unity_scene_loaded", "sample", counters: [("mode", (int)mode), ("buildIndex", scene.buildIndex), ("runPhase", CurrentRunPhase())]);
            Flush();
        }
        catch (Exception error) { Fault(error); }
    }

    private bool Recording => !failed && trace is { HasSpace: true };

    private void Record(string signal, string phase, Component? instance = null, int view = 0,
        params (string Key, int Value)[] counters)
    {
        if (!Recording)
            return;

        try
        {
            var room = PhotonNetwork.CurrentRoom;
            var role = PhotonNetwork.OfflineMode ? "offline" : room is null ? "outside_room" :
                PhotonNetwork.IsMasterClient ? "master" : "peer";
            var roomId = room is null ? 0 : rooms.GetValue(room, _ => new RoomTag(++roomSequence)).Id;
            trace!.Write(signal, phase, role, Time.frameCount, roomId, sceneSequence,
                instance ? instance!.GetInstanceID() : 0, view, room?.PlayerCount ?? 0, room?.MasterClientId ?? 0, counters);
        }
        catch (Exception error) { Fault(error); }
    }

    private static int View(Component? component) => component && component!.TryGetComponent<PhotonView>(out var view) ? view.ViewID : 0;
    private static int ToMilli(float value) => Mathf.RoundToInt(value * 1000);
    private static int Flag(bool value) => value ? 1 : 0;

    private static int CurrentRunPhase()
    {
        if (!RunManager.instance)
            return 0;
        if (SemiFunc.RunIsShop())
            return 2;
        if (SemiFunc.RunIsArena())
            return 3;
        if (SemiFunc.RunIsLobby() || SemiFunc.RunIsLobbyMenu())
            return 4;
        return SemiFunc.RunIsLevel() ? 1 : 0;
    }

    private void Fault(Exception error)
    {
        if (failed)
            return;

        failed = true;
        // Log exception type only. Platform and I/O exception messages can hold private data.
        logger.LogWarning($"Stock recording stopped ({error.GetType().Name}).");
    }

    public void Flush()
    {
        if (failed)
            return;

        try { trace?.Flush(); }
        catch (Exception error) { Fault(error); }
    }

    public void Dispose()
    {
        if (active == this)
            active = null;

        try { harmony.UnpatchSelf(); }
        catch (Exception error) { Fault(error); }

        try { trace?.Dispose(); }
        catch (Exception error) { Fault(error); }
        trace = null;
    }

    private sealed class Sample { public int Value = int.MinValue; }
    private sealed class RoomTag(int id) { public int Id { get; } = id; }
    private delegate bool ReadCapsule(RoomVolumeCheck volume, out Vector3 a, out Vector3 b, out float radius);
}
