using System.Collections;
using System.Reflection;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using Rivals.Rules;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Rivals.Plugin;

internal sealed class StockMissionBootstrap : IDisposable
{
    private const string MainScene = "Main";
    private static StockMissionBootstrap? active;
    private static readonly FieldInfo CurrentLevel = AccessTools.DeclaredField(typeof(RunManager), "levelCurrent");
    private static readonly FieldInfo ListedLevels = AccessTools.DeclaredField(typeof(RunManager), "levels");
    private static readonly FieldInfo Tier = AccessTools.DeclaredField(typeof(RunManager), "levelsCompleted");
    private static readonly FieldInfo IsShop = AccessTools.DeclaredField(typeof(RunManager), "levelIsShop");
    private static readonly FieldInfo Generated = AccessTools.DeclaredField(typeof(LevelGenerator), "Generated");
    private static readonly FieldInfo GeneratorLevel = AccessTools.DeclaredField(typeof(LevelGenerator), "Level");
    private static readonly FieldInfo MainMenu = AccessTools.DeclaredField(typeof(RunManager), "levelMainMenu");
    private static readonly FieldInfo PendingScene = AccessTools.DeclaredField(typeof(RunManager), "waitToChangeScene");
    private static readonly FieldInfo SessionLeave = AccessTools.DeclaredField(typeof(RunManager), "sessionLeaveState");
    private static readonly PropertyInfo SceneHandoff = AccessTools.DeclaredProperty(typeof(RunManager), "SceneHandoffActive");
    private static readonly FieldInfo ConnectRandom = AccessTools.DeclaredField(typeof(GameManager), "connectRandom");
    private static readonly FieldInfo InputDisableTimer = AccessTools.DeclaredField(typeof(PlayerController), "InputDisableTimer");
    internal static readonly ProbeTarget StockAdvance = new("RunManager", "ChangeLevel", "stock_mission_queue",
        "System.Boolean", "System.Boolean", "RunManager+ChangeLevelType");
    internal static readonly ProbeTarget NetStart = new("NetworkManager", "Start", "mission_start_network");
    internal static readonly ProbeTarget GenStart = new("LevelGenerator", "Start", "mission_start_generator");
    internal static readonly ProbeTarget BlocksPass = new("LevelGenerator", "GenerateBlockObjects", "crew_truck_site_pass");
    internal static readonly ProbeTarget SpawnPass = new("LevelGenerator", "PlayerSpawn", "crew_spawn_pass");
    internal static readonly ProbeTarget AvatarSpawn = new("PlayerAvatar", "Spawn", "crew_spawn_position", "UnityEngine.Vector3", "UnityEngine.Quaternion", "System.Boolean");
    internal static readonly ProbeTarget FinalizeGeneration = new("LevelGenerator", "GenerateDoneApply", "crew_generation_exit");
    internal static readonly ProbeTarget RegisterMapGeometry = new("Map", "GenerationAdd", "crew_truck_minimap", "UnityEngine.Component");
    private readonly Harmony harmony = new(RivalsPlugin.Id + ".stock-mission");
    private readonly RunManager run;
    private Room room;
    private readonly Level level;
    private readonly Level originLevel;
    private readonly int originTier;
    private readonly bool originShop;
    private readonly int originScene;
    private readonly GameManager game;
    private readonly bool originRandom;
    private readonly StockCrewEntrances entrances;
    private StockExtractionHooks? extractionHooks;
    private LevelGenerator? generator;
    private NetworkManager? networkManager;
    private bool released;
    private bool playing;
    private bool routingSpawn;

    private StockMissionBootstrap(Room room, RunManager run, Level level, StockCrewEntrances entrances)
    {
        this.room = room;
        this.run = run;
        this.level = level;
        this.entrances = entrances;
        originLevel = (Level)CurrentLevel.GetValue(run);
        originTier = (int)Tier.GetValue(run);
        originShop = (bool)IsShop.GetValue(run);
        originScene = SceneManager.GetActiveScene().handle;
        game = GameManager.instance;
        originRandom = (bool)ConnectRandom.GetValue(game);
    }

    internal static bool IsActiveStockGenerator(LevelGenerator generator) => generator && SelectedStockMission() is { } level &&
        generator.gameObject.scene == SceneManager.GetActiveScene() && generator.gameObject.scene.name == MainScene &&
        ReferenceEquals(GeneratorLevel.GetValue(generator), level);

    public static bool InGeneratedStockMission() => IsActiveStockGenerator(LevelGenerator.Instance) && Generated.GetValue(LevelGenerator.Instance) is true;
    internal static bool InSharedGeneration => active?.InMission == true;

    public static StockMissionSpec? CaptureOrigin() => InGeneratedStockMission() && CurrentLevel.GetValue(RunManager.instance) is Level level
        ? new StockMissionSpec(level.name, (int)Tier.GetValue(RunManager.instance)) : null;

    public static Level? SelectedStockMission() => RunManager.instance &&
        CurrentLevel.GetValue(RunManager.instance) is Level level && level && SemiFunc.RunIsLevel(level) &&
        ListedLevels.GetValue(RunManager.instance) is List<Level> levels && levels.Contains(level) ? level : null;

    public static bool InMatchmakingStaging() => RunManager.instance && (SemiFunc.RunIsLobbyMenu() || SemiFunc.RunIsLobby());

    internal static bool InTruckStaging() => RunManager.instance && SemiFunc.RunIsLobby();

    internal static bool AtMainMenu() => RunManager.instance &&
        MainMenu.GetValue(RunManager.instance) is Level menu && menu &&
        ReferenceEquals(CurrentLevel.GetValue(RunManager.instance), menu);

    internal static bool InModeSwitchStaging()
    {
        var run = RunManager.instance;
        var scene = SceneManager.GetActiveScene();
        if (!run || !GameManager.instance || !scene.isLoaded || SceneHandoff.GetValue(run) is true ||
            PendingScene.GetValue(run) is true || Convert.ToInt32(SessionLeave.GetValue(run)) != 0)
            return false;
        var level = CurrentLevel.GetValue(run);
        var mainMenu = ReferenceEquals(level, MainMenu.GetValue(run));
        if (!mainMenu && !InMatchmakingStaging())
            return false;
        var generator = LevelGenerator.Instance;
        return !generator ? mainMenu : generator.gameObject.scene == scene &&
            ReferenceEquals(GeneratorLevel.GetValue(generator), level) && Generated.GetValue(generator) is true;
    }

    public static TimeSpan? MissionLaunchTimeout(bool advance, bool crewDead, RunManager.ChangeLevelType destination,
        TimeSpan preGameTimeout, TimeSpan truckTimeout)
    {
        if (!advance || crewDead || !RunManager.instance)
            return null;

        return destination switch
        {
            RunManager.ChangeLevelType.RunLevel when SemiFunc.RunIsLobbyMenu() => preGameTimeout,
            RunManager.ChangeLevelType.Normal when SemiFunc.RunIsLobby() => truckTimeout,
            _ => null
        };
    }

    public static StockMissionSpec? LocalLobbyMission()
    {
        return InMatchmakingStaging() && MatchmakingMissionAsset() is { } asset
            ? new StockMissionSpec(asset, (int)Tier.GetValue(RunManager.instance)) : null;
    }

    internal static string? MatchmakingMissionAsset() => RunManager.instance &&
        ListedLevels.GetValue(RunManager.instance) is List<Level> levels
        ? levels.Where(level => level && SemiFunc.RunIsLevel(level)).Select(level => level.name)
            .OrderBy(name => name, StringComparer.Ordinal).FirstOrDefault() : null;

    public static Level? Resolve(StockMissionSpec spec)
    {
        if (!spec.Valid || !RunManager.instance || ListedLevels.GetValue(RunManager.instance) is not List<Level> levels)
            return null;
        var matches = levels.Where(level => level && level.name == spec.Asset && SemiFunc.RunIsLevel(level)).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    public static StockMissionBootstrap? Load(Room room, StockMissionSpec spec, StockCrewEntrances entrances,
        IReadOnlyDictionary<Guid, CrewQuota> quotas, Guid localCrew, MissionBudget budget)
    {
        if (active is not null || !GameManager.instance || !InGeneratedStockMission() || room.IsOpen || room.IsVisible || room.IsOffline ||
            !ReferenceEquals(PhotonNetwork.CurrentRoom, room) || PhotonNetwork.AutomaticallySyncScene ||
            !Application.CanStreamedLevelBeLoaded(MainScene) || Resolve(spec) is not { } level)
            return null;

        var mission = new StockMissionBootstrap(room, RunManager.instance, level, entrances);
        try
        {
            mission.extractionHooks = new StockExtractionHooks(() => mission.InMission, quotas, localCrew, budget, entrances.Bays);
            mission.harmony.Patch(GameMethods.Resolve(NetStart), prefix: new HarmonyMethod(typeof(StockMissionBootstrap), nameof(DeferNetwork)));
            mission.harmony.Patch(GameMethods.Resolve(GenStart), prefix: new HarmonyMethod(typeof(StockMissionBootstrap), nameof(DeferGeneration)));
            mission.harmony.Patch(GameMethods.Resolve(BlocksPass), postfix: new HarmonyMethod(typeof(StockMissionBootstrap), nameof(AttachTruckSite)));
            mission.harmony.Patch(GameMethods.Resolve(SpawnPass), prefix: new HarmonyMethod(typeof(StockMissionBootstrap), nameof(BeginCrewSpawn)),
                finalizer: new HarmonyMethod(typeof(StockMissionBootstrap), nameof(FinishCrewSpawn)));
            mission.harmony.Patch(GameMethods.Resolve(AvatarSpawn), prefix: new HarmonyMethod(typeof(StockMissionBootstrap), nameof(UseCrewSpawn)));
            mission.harmony.Patch(GameMethods.Resolve(FinalizeGeneration), prefix: new HarmonyMethod(typeof(StockMissionBootstrap), nameof(AllowCrewGenerationDone)));
            mission.harmony.Patch(GameMethods.Resolve(RegisterMapGeometry), prefix: new HarmonyMethod(typeof(StockMissionBootstrap), nameof(AllowTruckMapSurface)));
            mission.harmony.Patch(AccessTools.DeclaredMethod(typeof(PlayerController), "FixedUpdate"),
                prefix: new HarmonyMethod(typeof(StockMissionBootstrap), nameof(HoldMovement)));
            mission.harmony.Patch(AccessTools.DeclaredMethod(typeof(PhysGrabber), "GrabInputActiveGet"),
                prefix: new HarmonyMethod(typeof(StockMissionBootstrap), nameof(HoldGrab)));
            CrewCartControl.Install(mission.harmony);
            active = mission;
            // The shared mission uses an agreed in-memory settings preset. The stock
            // origin save and dictionary transmission remain under the transfer fence.
            CurrentLevel.SetValue(mission.run, level);
            Tier.SetValue(mission.run, spec.Difficulty);
            IsShop.SetValue(mission.run, false);
            ConnectRandom.SetValue(mission.game, false);
            PhotonNetwork.SceneLoadScopeCancelPending();
            PhotonNetwork.LoadLevel(MainScene);
            return mission;
        }
        catch
        {
            mission.Dispose();
            throw;
        }
    }

    public bool InMission => ReferenceEquals(PhotonNetwork.CurrentRoom, room) && !room.IsOpen &&
        !PhotonNetwork.AutomaticallySyncScene && run && ReferenceEquals(CurrentLevel.GetValue(run), level) &&
        SceneManager.GetActiveScene() is { name: MainScene } scene && scene.handle != originScene;

    public bool HasDeferredStarts => InMission && networkManager && generator &&
        networkManager!.gameObject.scene == SceneManager.GetActiveScene() && generator!.gameObject.scene == networkManager.gameObject.scene;
    public bool GeneratedMission => released && entrances.SpawnedAtCrewEntrances && InMission && generator == LevelGenerator.Instance && InGeneratedStockMission();
    public bool StartPlay()
    {
        if (!playing)
            playing = GeneratedMission;
        return playing;
    }
    public IReadOnlyDictionary<Guid, StockTruckSeal>? RivalTrucks => entrances.RivalTrucks;
    public Guid PrimaryCrew => entrances.PrimaryCrew;
    public void BindExtraction(StockCrewExtraction extraction) => extractionHooks!.Bind(extraction);
    internal void RebindRoom(Room rebound) => room = rebound;
    public bool HasSpawnedBudget(long quota) => GeneratedMission &&
        extractionHooks?.HasSpawnedBudget(SceneManager.GetActiveScene().handle, quota) == true;

    public void TickEntrances(DateTimeOffset now)
    {
        if (released && InMission && generator)
            entrances.Tick(generator!, now);
    }

    public void ReceiveEntrance(Guid sender, PrivateControlPacket packet) => entrances.Receive(sender, packet);

    public bool StartStockGeneration()
    {
        if (released)
            return InMission;
        if (!HasDeferredStarts)
            return false;
        released = true;
        GameMethods.Resolve(GenStart).Invoke(generator, null);
        GameMethods.Resolve(NetStart).Invoke(networkManager, null);
        return true;
    }

    public string? Layout(IReadOnlyDictionary<Guid, PlayerAvatar> avatars)
    {
        if (!GeneratedMission || entrances.LayoutDigest is not { } truckLayout)
            return null;

        var scene = generator!.gameObject.scene;
        var modules = UnityEngine.Object.FindObjectsByType<Module>(FindObjectsSortMode.None)
            .Where(module => module.gameObject.scene == scene).Select(module => (Module: module, View: module.GetComponent<PhotonView>()))
            .Where(entry => entry.View && entry.View.ViewID > 0).OrderBy(entry => entry.View.ViewID).ToArray();
        if (modules.Length == 0 || modules.Select(entry => entry.View.ViewID).Distinct().Count() != modules.Length)
            return null;

        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(level.name);
        writer.Write((int)Tier.GetValue(run));
        writer.Write(truckLayout);
        writer.Write(modules.Length);
        foreach (var (module, view) in modules)
        {
            if (!ReferenceEquals(view, PhotonView.Find(view.ViewID)))
                return null;
            writer.Write(view.ViewID);
            writer.Write(module.name);
            var position = module.transform.position;
            writer.Write(Mathf.RoundToInt(position.x * 100));
            writer.Write(Mathf.RoundToInt(position.y * 100));
            writer.Write(Mathf.RoundToInt(position.z * 100));
        }
        writer.Write(avatars.Count);
        foreach (var (member, avatar) in avatars.OrderBy(pair => pair.Key))
        {
            writer.Write(member.ToByteArray());
            writer.Write(avatar.GetComponent<PhotonView>().ViewID);
        }
        writer.Flush();
        bytes.Position = 0;
        return RunSaveStamp.Digest(bytes);
    }

    public IReadOnlyDictionary<Guid, PlayerAvatar>? Avatars(IReadOnlyDictionary<Guid, Player> players)
    {
        if (!GeneratedMission)
            return null;
        var scene = generator!.gameObject.scene;
        var candidates = UnityEngine.Object.FindObjectsByType<PlayerAvatar>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .Where(avatar => avatar.gameObject.scene == scene).ToArray();
        var result = new Dictionary<Guid, PlayerAvatar>();
        foreach (var (member, player) in players)
        {
            var matches = candidates.Where(avatar => avatar.TryGetComponent<PhotonView>(out var view) &&
                ReferenceEquals(view.Owner, player) && view.ViewID > 0 && ReferenceEquals(view, PhotonView.Find(view.ViewID))).ToArray();
            if (matches.Length != 1)
                return null;
            result.Add(member, matches[0]);
        }
        return result;
    }

    private bool ShouldDefer(Component instance) => !released && InMission && instance.gameObject.scene == SceneManager.GetActiveScene();

    private static void HoldMovement(PlayerController __instance)
    {
        if (active is { InMission: true, playing: false } && InputDisableTimer.GetValue(__instance) is float remaining && remaining < 0.2f)
            __instance.InputDisable(0.2f);
    }

    private static bool HoldGrab(ref bool __result)
    {
        if (active is not { InMission: true, playing: false })
            return true;
        __result = false;
        return false;
    }

    private static bool DeferNetwork(NetworkManager __instance)
    {
        if (active is not { } mission || !mission.ShouldDefer(__instance))
            return true;
        mission.networkManager = __instance;
        return false;
    }

    private static bool DeferGeneration(LevelGenerator __instance)
    {
        if (active is not { } mission || !mission.ShouldDefer(__instance))
            return true;
        mission.generator = __instance;
        return false;
    }

    private static void AttachTruckSite(LevelGenerator __instance, ref IEnumerator __result)
    {
        if (active is { InMission: true, released: true } mission && mission.generator == __instance)
            __result = mission.entrances.AfterStockBlocks(__instance, __result);
    }

    private static bool BeginCrewSpawn(LevelGenerator __instance, out StockMissionBootstrap? __state)
    {
        __state = null;
        if (active is not { InMission: true, released: true } mission || mission.generator != __instance)
            return true;
        if (!mission.entrances.CanSpawn(__instance))
            return false;
        mission.routingSpawn = true;
        __state = mission;
        return true;
    }

    private static Exception? FinishCrewSpawn(StockMissionBootstrap? __state, Exception? __exception)
    {
        if (__state is { } mission)
        {
            mission.routingSpawn = false;
            if (__exception is null)
                mission.entrances.FinishSpawn();
        }
        return __exception;
    }

    private static bool UseCrewSpawn(PlayerAvatar __instance, ref Vector3 __0, ref Quaternion __1)
    {
        if (active is not { InMission: true, routingSpawn: true } mission || mission.entrances.TryPose(__instance, out __0, out __1))
            return true;
        mission.entrances.RefuseSpawn();
        return false;
    }

    private static bool AllowCrewGenerationDone(LevelGenerator __instance) =>
        active is not { InMission: true } mission || mission.generator != __instance || mission.entrances.SpawnedAtCrewEntrances;

    private static bool AllowTruckMapSurface(Component __0)
    {
        if (active is not { InMission: true } mission ||
            __0 is not DirtFinderMapFloor floor || floor.Type is not (DirtFinderMapFloor.FloorType.Truck_Floor or DirtFinderMapFloor.FloorType.Truck_Wall))
            return true;
        var rival = floor.GetComponentInParent<StockRivalStartRoom>();
        return mission.entrances.OwnsPrimaryTruck == !rival;
    }

    public void Dispose()
    {
        if (ReferenceEquals(active, this))
            active = null;
        harmony.UnpatchSelf();
        extractionHooks?.Dispose();
        entrances.Dispose();
        if (run && ReferenceEquals(CurrentLevel.GetValue(run), level))
        {
            CurrentLevel.SetValue(run, originLevel);
            Tier.SetValue(run, originTier);
            IsShop.SetValue(run, originShop);
        }
        if (game)
            ConnectRandom.SetValue(game, originRandom);
    }
}
