using System.Collections;
using System.Globalization;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using Photon.Pun;
using Rivals.Rules;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Rivals.Plugin;

internal sealed class SyntheticRivalTest : IDisposable
{
    private const string StageOneControl = "repo.rivals.f8.stage-one";
    private const string StageTwoControl = "repo.rivals.f8.stage-two";
    private static SyntheticRivalTest? active;
    private static readonly FieldInfo BaseModules = StockExtractionHooks.Field<Level>("ModuleAmount");
    private static readonly FieldInfo DebugLevelSize = StockExtractionHooks.Field<LevelGenerator>("DebugLevelSize");
    private static readonly FieldInfo RunTier = StockExtractionHooks.Field<RunManager>("levelsCompleted");
    private static readonly FieldInfo TotalLootCount = StockExtractionHooks.Field<ValuableDirector>("totalMaxAmount");
    private static readonly FieldInfo ExtractionList = StockExtractionHooks.Field<RoundDirector>("extractionPointList");
    private static readonly FieldInfo ExtractionCount = StockExtractionHooks.Field<RoundDirector>("extractionPoints");
    private static readonly FieldInfo ActiveExtraction = StockExtractionHooks.Field<RoundDirector>("extractionPointActive");
    private static readonly FieldInfo RoundReady = StockExtractionHooks.Field<RoundDirector>("extractionPointsFetched");
    private static readonly MethodInfo ActivateSoloExtraction = AccessTools.DeclaredMethod(typeof(ExtractionPoint), "OnClick");
    private static readonly MethodInfo StartRound = AccessTools.DeclaredMethod(typeof(RoundDirector), "StartRoundLogic", [typeof(int)]);
    private static readonly FieldInfo[] HaulCurves = Curves<RoundDirector>("haulGoalCurve");
    private static readonly FieldInfo[] LootValueCurves = Curves<ValuableDirector>("totalMaxValueCurve");
    private static readonly FieldInfo[][] LootCountCurves = new[] { "tiny", "small", "medium", "big", "wide", "tall", "veryTall" }
        .Select(category => Curves<ValuableDirector>(category + "MaxAmountCurve")).ToArray();
    private static readonly FieldInfo[][] ThreatCurves = Enumerable.Range(1, 3)
        .Select(tier => Curves<EnemyDirector>($"amountCurve{tier}_")).ToArray();

    private readonly Harmony harmony = new(RivalsPlugin.Id + ".synthetic-rivals");
    private readonly SyntheticRivalMissionSettings settings;
    private readonly Action<SyntheticRivalOptions> save;
    private readonly ManualLogSource log;
    private readonly F8EditorInput editorInput = new();
    private readonly List<StockCrewTruckGeometry> trucks = new();
    private readonly Dictionary<ExtractionPoint, RivalPad> rivalExtracts = new();
    private readonly HashSet<ExtractionPoint> nonLocalPads = new();
    private readonly HashSet<int> claimedCargo = new();
    private LevelGenerator? reported;
    private ValuableDirector? budgetDirector;
    private float ownLootFraction = 1;
    private int ownExtractCount;
    internal int RoomTarget { get; set; }
    internal int GrowthTarget { get; set; }
    private int[] rivalExtractCounts = [];
    private bool extractsAssigned;
    private ExtractionPoint? firstOwnPad;
    private float nextSample;
    private bool visible = true;
    private string summary = "";
    private string? truckPlacementReason;
    private bool editing;
    private bool clearEditorControls;
    private int editorMouseControl;
    private SyntheticRivalOptions draft;
    private int draftCount;
    private string draftFirst = "";
    private string draftSecond = "";
    private string editMessage = "";
    private bool hasGenerationHooks;
    private bool builtTruckBays;
    private bool verifiedTruckRoutes;
    private (RoundDirector Round, int Goal)? pendingRound;
    internal StockTruckBays? Bays { get; private set; }

    private sealed class RivalPad(int crew, int goal)
    {
        public int Crew { get; } = crew;
        public int Goal { get; } = goal;
        public BoxCollider? Volume { get; set; }
        public (int Id, int Dollars)[] Sample { get; set; } = [];
        public (PhysGrabObject Physical, ItemValuableBox? Box, int Dollars)[] Pending { get; set; } = [];
        public float StableSince { get; set; }
        public float CommitDeadline { get; set; }
        public int Haul { get; set; }
        public bool Complete { get; set; }
        public bool Unavailable { get; set; }
    }

    private SyntheticRivalTest(SyntheticRivalOptions options, Action<SyntheticRivalOptions> save, ManualLogSource log)
    {
        settings = new SyntheticRivalMissionSettings(options);
        this.save = save;
        this.log = log;
    }

    public static SyntheticRivalTest? Open(string stageList, bool expandMap, bool addLoot, bool addEnemies, bool placeTrucks,
        bool keepOwnQuota, bool addExtracts, Action<SyntheticRivalOptions> save, ManualLogSource log)
    {
        if (!NativeOriginSaves.IsDisposableProfile() || SyntheticRivalStages.Parse(stageList) is not { } stages)
        {
            log.LogWarning("Synthetic rivals require a disposable save profile and one or two positive stages in RivalStages.");
            return null;
        }
        var options = new SyntheticRivalOptions(stages[0], stages.Length == 2 ? stages[1] : null, expandMap, addLoot, addEnemies,
            placeTrucks, keepOwnQuota, addExtracts);
        var test = new SyntheticRivalTest(options, save, log);
        try
        {
            StockExtractionHooks.AcquireGeneration();
            test.hasGenerationHooks = true;
            test.harmony.Patch(StartRound, prefix: Hook(nameof(PrepareTestRound)));
            test.harmony.Patch(GameMethods.Resolve(StockMissionBootstrap.BlocksPass), postfix: Hook(nameof(AttachTruckBays)));
            test.harmony.Patch(AccessTools.DeclaredMethod(typeof(LevelGenerator), "PlayerSpawn"), prefix: Hook(nameof(VerifyRoutesBeforeSoloSpawn)));
            test.harmony.Patch(AccessTools.DeclaredMethod(typeof(ExtractionPoint), "OnClick"), prefix: Hook(nameof(AllowExtraction)));
            test.harmony.Patch(AccessTools.DeclaredMethod(typeof(ExtractionPoint), "Update"), prefix: Hook(nameof(AllowExtraction)));
            test.harmony.Patch(StockExtractionHooks.AddFloor, prefix: Hook(nameof(AllowMapFloor)));
            test.harmony.Patch(GameMethods.Resolve(StockMissionBootstrap.RegisterMapGeometry), prefix: Hook(nameof(AllowTruckMap)));
            F8EditorInput.Install(test.harmony);
            SceneManager.activeSceneChanged += test.OnActiveSceneChanged;
            active = test;
            log.LogInfo($"Synthetic rivals configured for single-player missions at stages {string.Join(", ", stages)}.");
            return test;
        }
        catch
        {
            test.Dispose();
            throw;
        }
    }

    private static bool SoloContext => GameManager.instance && RunManager.instance &&
        !GameManager.Multiplayer() && PhotonNetwork.CurrentRoom is (null or { IsOffline: true });

    internal static SyntheticRivalTest? Current
    {
        get
        {
            if (active is not { } test || !SoloContext || !StockMissionBootstrap.IsActiveStockGenerator(LevelGenerator.Instance))
                return null;
            if (test.settings.Begin(LevelGenerator.Instance.GetInstanceID()))
                test.ResetMission();
            return test;
        }
    }

    private static bool CanEdit => SoloContext && (StockMissionBootstrap.InGeneratedStockMission() ||
        StockMissionBootstrap.InMatchmakingStaging() || SemiFunc.RunIsShop() || SemiFunc.MenuLevel());

    internal int ScaledRoomTarget(LevelGenerator generator, int localModules)
    {
        if (!settings.Current.ExpandMap || StockMissionBootstrap.SelectedStockMission() is not { } level)
            return localModules;
        var modules = StockExtractionHooks.Read<int>(BaseModules, level);
        var scale = StockExtractionHooks.Read<float>(DebugLevelSize, generator);
        return MissionBudget.RoomTarget(localModules, settings.Current.Stages.Select(stage => ModulesAt(modules, stage, scale)).ToArray());
    }

    internal int PredictedModules(LevelGenerator generator)
    {
        if (StockMissionBootstrap.SelectedStockMission() is not { } level)
            return 0;
        var stage = StockExtractionHooks.Read<int>(RunTier, RunManager.instance) + 1;
        var modules = StockExtractionHooks.Read<int>(BaseModules, level);
        var scale = StockExtractionHooks.Read<float>(DebugLevelSize, generator);
        var local = ModulesAt(modules, stage, scale);
        var points = SyntheticRivalStages.StockExtractionPoints(local) - 1 + RivalExtractionCounts(level).Sum() - (Bays?.Count ?? 0);
        var target = Math.Max(ScaledRoomTarget(generator, local), CrewTruckLayout.MinimumGrowthModules(Bays?.Count ?? 0, points));
        return target > local ? target : 0;
    }

    internal EnemySlots ScaleEnemies(EnemyDirector director, EnemySlots local) =>
        EnemySlots.Combine(local, settings.Current.Stages.Select(stage => new EnemySlots(
            (int)Evaluate(ThreatCurves[0], director, stage), (int)Evaluate(ThreatCurves[1], director, stage),
            (int)Evaluate(ThreatCurves[2], director, stage))), settings.Current.AddEnemies);

    internal int ExtraLoot(ValuableDirector director, int category) => settings.Current.AddLoot
        ? settings.Current.Stages.Sum(stage => Mathf.RoundToInt(Evaluate(LootCountCurves[category], director, stage))) : 0;

    internal float AddValue(ValuableDirector director, float stock)
    {
        if (!settings.Current.AddLoot)
            return stock;
        var extra = settings.Current.Stages.Sum(stage => Mathf.RoundToInt(Evaluate(LootValueCurves, director, stage)));
        TotalLootCount.SetValue(director, StockExtractionHooks.Read<int>(TotalLootCount, director) +
            Enumerable.Range(0, LootCountCurves.Length).Sum(category => ExtraLoot(director, category)));
        budgetDirector = director;
        ownLootFraction = stock > 0 && extra > 0 ? stock / (stock + extra) : 1;
        return stock + extra;
    }

    private static bool PrepareTestRound(RoundDirector __instance, ref int __0)
    {
        if (Current is not { } test)
            return true;
        if (test.Bays is not null && !test.verifiedTruckRoutes)
        {
            test.pendingRound = (__instance, __0);
            return false;
        }
        test.ReserveExtractors(__instance);
        // The native quota uses the value actually spawned. Project it back to the local share for this test.
        if (test.settings.Current.KeepOwnQuota && test.budgetDirector && test.budgetDirector == ValuableDirector.instance && __0 > 0)
            __0 = Mathf.Max(1, Mathf.RoundToInt(__0 * test.ownLootFraction));
        return true;
    }

    internal int PlanExtractionPoints(int stockExtractions)
    {
        ownExtractCount = stockExtractions + 1;
        if (StockMissionBootstrap.SelectedStockMission() is { } level)
            rivalExtractCounts = RivalExtractionCounts(level);
        return stockExtractions + rivalExtractCounts.Sum() - (Bays?.Count ?? 0);
    }

    private int[] RivalExtractionCounts(Level level)
    {
        if (settings.Current.AddExtracts)
        {
            var baseModules = StockExtractionHooks.Read<int>(BaseModules, level);
            return settings.Current.Stages.Select(stage =>
                SyntheticRivalStages.StockExtractionPoints(SyntheticRivalStages.StockModules(baseModules, stage))).ToArray();
        }
        return Bays is { } bays ? Enumerable.Repeat(1, bays.Count).ToArray() : [];
    }

    private void ReserveExtractors(RoundDirector round)
    {
        if (extractsAssigned || rivalExtractCounts.Length == 0 || ownExtractCount < 1 ||
            ExtractionList.GetValue(round) is not List<GameObject> native)
            return;
        extractsAssigned = true;

        var stockDoor = StockCrewTruckGeometry.FindSource(round.gameObject.scene)?.Portal ??
            (PlayerController.instance ? PlayerController.instance.transform.position : Vector3.zero);
        var points = native.Where(item => item && item.TryGetComponent<ExtractionPoint>(out _) &&
            !item.GetComponentInParent<StockRivalStartRoom>())
            .Select(item => item.GetComponent<ExtractionPoint>()).OrderByDescending(point => (bool)point.GetComponentInParent<StartRoom>())
            .ThenBy(point => (point.transform.position - stockDoor).sqrMagnitude)
            .ToArray();
        firstOwnPad = points.FirstOrDefault();
        var stages = settings.Current.Stages;
        var goals = stages.Select((stage, crew) =>
        {
            var stockValue = ValuableDirector.instance ? Mathf.RoundToInt(Evaluate(LootValueCurves, ValuableDirector.instance, stage)) * 1000 : 1000;
            return Mathf.Max(1, (int)(stockValue * 0.7f * Evaluate(HaulCurves, round, stage)) / rivalExtractCounts[crew]);
        }).ToArray();

        var furtherPads = rivalExtractCounts.ToArray();
        if (Bays is { } planned)
        {
            for (var crew = 0; crew < planned.Count; crew++)
            {
                furtherPads[crew]--;
                if (crew < planned.Starts.Count && StockCrewEntrances.ReservedOpening(round.gameObject.scene, planned.Starts[crew]) is { } start &&
                    start.Reachable && start.Point && native.Contains(start.Point.gameObject))
                    Assign(start.Point, crew);
            }
        }
        foreach (var (index, crew) in SyntheticRivalStages.ReserveExtractors(points.Length, ownExtractCount, furtherPads))
            Assign(points[index], crew);
        var localPads = points.Take(ownExtractCount).ToHashSet();
        foreach (var item in native)
        {
            if (!item || !item.TryGetComponent<ExtractionPoint>(out var point) || localPads.Contains(point))
                continue;
            nonLocalPads.Add(point);
            if (!rivalExtracts.ContainsKey(point))
                StockCrewExtraction.DisableUnassignedPad(point);
            foreach (var field in new[] { StockExtractionHooks.MapActive, StockExtractionHooks.MapInactive, StockExtractionHooks.MapUsed })
                if (field.GetValue(point) is DirtFinderMapFloor[] floors)
                    foreach (var floor in floors)
                        if (floor && StockExtractionHooks.FloorMapObject.GetValue(floor) is MapObject marker && marker)
                            marker.gameObject.SetActive(false);
        }
        native.RemoveAll(item => !item || !item.TryGetComponent<ExtractionPoint>(out var point) || !localPads.Contains(point));
        ExtractionCount.SetValue(round, localPads.Count);
        for (var crew = 0; crew < rivalExtractCounts.Length; crew++)
            OpenNextRivalPad(crew);
        log.LogInfo($"Synthetic extraction assignment kept {localPads.Count} local pads and reserved {rivalExtracts.Count}/{rivalExtractCounts.Sum()} rival pads. " +
            $"{nonLocalPads.Count - rivalExtracts.Count} spare pads disabled.");

        void Assign(ExtractionPoint point, int crew)
        {
            rivalExtracts.Add(point, new RivalPad(crew, goals[crew]));
            StockCrewExtraction.MarkSyntheticRivalPad(point);
        }
    }

    private void OpenNextRivalPad(int crew)
    {
        foreach (var (point, pad) in rivalExtracts)
        {
            if (!point || pad.Crew != crew || pad.Complete || pad.Unavailable)
                continue;
            pad.Volume = StockCrewExtraction.OpenSyntheticPad(point);
            if (pad.Volume)
                return;
            pad.Unavailable = true;
            log.LogWarning($"A reserved extractor for simulated crew {crew + 1} could not be opened.");
        }
    }

    private void TickExtractions()
    {
        if (firstOwnPad && RoundDirector.instance && RoundReady.GetValue(RoundDirector.instance) is true)
        {
            var opening = firstOwnPad;
            firstOwnPad = null;
            if (ActiveExtraction.GetValue(RoundDirector.instance) is false)
                ActivateSoloExtraction.Invoke(opening, null);
        }
        var now = Time.unscaledTime;
        if (now < nextSample || rivalExtracts.Count == 0)
            return;
        nextSample = now + 0.2f;
        foreach (var pad in rivalExtracts.Values)
        {
            if (!pad.Volume || pad.Complete || pad.Unavailable)
                continue;
            if (pad.Pending.Length > 0)
            {
                if (pad.Pending.All(item => !item.Physical || item.Box && item.Box.CurrentValue <= 0))
                {
                    foreach (var item in pad.Pending.Where(item => item.Physical))
                        claimedCargo.Remove(item.Physical.GetInstanceID());
                    pad.Pending = [];
                    pad.Volume.gameObject.SetActive(false);
                    pad.Volume = null;
                    pad.Complete = true;
                    log.LogInfo($"Simulated rival crew {pad.Crew + 1} completed an extractor with {pad.Haul:N0} haul.");
                    OpenNextRivalPad(pad.Crew);
                }
                else if (now >= pad.CommitDeadline)
                {
                    pad.Unavailable = true;
                    log.LogWarning($"Simulated rival crew {pad.Crew + 1} did not receive a confirmed cargo deposit.");
                }
                continue;
            }

            var cargo = StockCrewExtraction.TestCargo(pad.Volume).Where(item => !claimedCargo.Contains(item.Physical.GetInstanceID()))
                .OrderBy(item => item.Physical.GetInstanceID()).ToArray();
            var sample = cargo.Select(item => (item.Physical.GetInstanceID(), item.Dollars)).ToArray();
            pad.Haul = (int)Math.Min(int.MaxValue, sample.Sum(item => (long)item.Dollars));
            if (!sample.SequenceEqual(pad.Sample))
            {
                pad.Sample = sample;
                pad.StableSince = now;
                continue;
            }
            if (pad.Haul < pad.Goal || now - pad.StableSince < 1.25f)
                continue;
            pad.Pending = cargo;
            pad.CommitDeadline = now + 12f;
            foreach (var item in cargo)
            {
                claimedCargo.Add(item.Physical.GetInstanceID());
                StockCrewExtraction.ConsumeTestCargo(item.Physical, item.Box);
            }
        }
    }

    private static bool AllowExtraction(ExtractionPoint __instance) => Current?.nonLocalPads.Contains(__instance) != true;

    private static bool AllowMapFloor(DirtFinderMapFloor __0) => Current is not { } test ||
        __0.GetComponentInParent<ExtractionPoint>(true) is not { } point || !test.nonLocalPads.Contains(point) ||
        !StockExtractionHooks.IsObjectiveFloor(point, __0);

    private static bool AllowTruckMap(Component __0) => Current is null ||
        __0 is not DirtFinderMapFloor { Type: DirtFinderMapFloor.FloorType.Truck_Floor or DirtFinderMapFloor.FloorType.Truck_Wall } floor ||
        !floor.GetComponentInParent<StockRivalStartRoom>();

    private static void AttachTruckBays(LevelGenerator __instance, ref IEnumerator __result)
    {
        if (Current is { Bays: not null } test && LevelGenerator.Instance == __instance)
            __result = test.BuildTruckBays(__instance, __result);
    }

    private IEnumerator BuildTruckBays(LevelGenerator generator, IEnumerator stock)
    {
        try
        {
            while (stock.MoveNext())
                yield return stock.Current;
        }
        finally
        {
            (stock as IDisposable)?.Dispose();
        }
        if (Current != this || LevelGenerator.Instance != generator || Bays is not { } bays || builtTruckBays)
            yield break;
        builtTruckBays = true;
        try { truckPlacementReason = StockCrewEntrances.PlaceSyntheticTrucks(generator, bays, trucks); }
        catch (Exception error)
        {
            truckPlacementReason = $"Synthetic truck assembly stopped ({error.GetType().Name}).";
            log.LogWarning(error);
            foreach (var start in bays.Starts)
                StockCrewEntrances.CloseSyntheticRoute(generator, StockCrewEntrances.ReservedOpening(generator.gameObject.scene, start), start);
            trucks.Clear();
        }
        if (truckPlacementReason is not null)
            log.LogWarning(truckPlacementReason);
    }

    private static void VerifyRoutesBeforeSoloSpawn(LevelGenerator __instance)
    {
        if (Current is { Bays: not null } test && LevelGenerator.Instance == __instance)
            test.VerifyTruckRoutes(__instance);
    }

    private void VerifyTruckRoutes(LevelGenerator generator)
    {
        if (verifiedTruckRoutes)
            return;
        var scene = generator.gameObject.scene;
        var stock = StockCrewTruckGeometry.FindSource(scene);
        for (var i = trucks.Count - 1; i >= 0; i--)
        {
            var truck = trucks[i];
            if (stock is { } source && StockCrewTruckGeometry.HasConnectedPath(source.Portal, source.Facing, truck))
            {
                truck.Room.Reachable = true;
                truck.MarkAsRival();
                log.LogInfo($"Rival opening {truck.Room.name} at x={truck.Room.transform.position.x:F1} passed both seams and the stock navigation route.");
                continue;
            }
            trucks.RemoveAt(i);
            StockCrewEntrances.CloseSyntheticRoute(generator, truck.Room, truck.Room.transform.position);
            var reason = $"Stock opening at x={truck.Room.transform.position.x:F1} closed because its navigation route did not connect to the stock truck.";
            truckPlacementReason = string.IsNullOrEmpty(truckPlacementReason) ? reason : truckPlacementReason + " " + reason;
            log.LogWarning(reason);
        }
        verifiedTruckRoutes = true;
        if (pendingRound is { } queued && queued.Round && queued.Round == RoundDirector.instance)
            StartRound.Invoke(queued.Round, [queued.Goal]);
        pendingRound = null;
    }

    public void Update()
    {
        if (editing)
        {
            if (!CanEdit)
                CloseEditor();
            else
                editorInput.Refresh();
        }
        if (Current != this || !StockMissionBootstrap.InGeneratedStockMission())
            return;
        if (Bays is not null && !verifiedTruckRoutes)
            VerifyTruckRoutes(LevelGenerator.Instance);
        TickExtractions();
        if (LevelGenerator.Instance == reported)
            return;
        var generator = LevelGenerator.Instance;
        var scene = generator.gameObject.scene;
        var modules = UnityEngine.Object.FindObjectsByType<Module>(FindObjectsSortMode.None).Count(module => module.gameObject.scene == scene);
        if (modules == 0)
            return;
        reported = generator;
        if (Bays is not null && !builtTruckBays)
            log.LogWarning(truckPlacementReason = "The mission never reached the reserved truck assembly pass.");
        var observed = StockExtractionHooks.ReadOriginBudget();
        var truckResult = settings.Current.PlaceTrucks
            ? $"{trucks.Count(truck => truck.Room.Reachable)}/{settings.Current.CrewCount} rival trucks reachable" +
                (truckPlacementReason is null ? "" : " (incomplete)")
            : "truck placement off";
        summary = $"Rival stages {string.Join(", ", settings.Current.Stages)} | {modules} rooms | loot budget {observed.Value:N0} | " +
            $"{observed.LowThreats}/{observed.MediumThreats}/{observed.HighThreats} enemy slots (low/medium/high) | {truckResult}";
        log.LogInfo(summary);
        log.LogInfo($"Mission {StockMissionBootstrap.SelectedStockMission()?.name ?? "unknown"} | base room target {RoomTarget} | " +
            $"room target with routes and pads {GrowthTarget} | add rival enemies {settings.Current.AddEnemies}.");
    }

    public void Draw(KeyCode hotkey)
    {
        ReleaseEditorControls();
        if (!CanEdit)
            return;
        if (RivalsHotkeys.Released(hotkey) is { } key)
        {
            if (editing)
            {
                CloseEditor();
                ReleaseEditorControls();
            }
            else
                OpenEditor();
            key.Use();
            return;
        }
        if (editing)
        {
            DrawEditor(hotkey);
            return;
        }
        if (GUI.Button(new Rect(12, 12, 154, 26), RivalsHotkeys.Caption("Rivals debug", hotkey)))
            OpenEditor();
        if (!visible || !reported || LevelGenerator.Instance != reported || !StockMissionBootstrap.InGeneratedStockMission())
            return;

        GUI.Box(new Rect(12, 42, Mathf.Min(730, Screen.width - 24), 28), summary);
    }

    internal bool OpenPanel()
    {
        if (!CanEdit)
            return false;
        if (!editing)
            OpenEditor();
        return true;
    }

    internal void ClosePanelFromGui()
    {
        CloseEditor();
        ReleaseEditorControls();
    }

    private void OpenEditor()
    {
        draft = settings.Next;
        draftCount = draft.CrewCount;
        draftFirst = draft.FirstStage.ToString(CultureInfo.InvariantCulture);
        draftSecond = (draft.SecondStage ?? draft.FirstStage).ToString(CultureInfo.InvariantCulture);
        editMessage = "Changes apply when your next mission generates.";
        editing = true;
        editorInput.Open();
    }

    private void DrawEditor(KeyCode hotkey)
    {
        var previousMouseControl = GUIUtility.hotControl;
        var width = Mathf.Min(560, Screen.width - 24);
        GUILayout.BeginArea(new Rect((Screen.width - width) * 0.5f, 48, width, 475), GUI.skin.box);
        GUILayout.Label("Rivals debug settings for the next mission");
        if (reported && LevelGenerator.Instance == reported)
            GUILayout.Label($"Current mission stages {string.Join(", ", settings.Current.Stages)}");
        draftCount = GUILayout.SelectionGrid(draftCount - 1, ["1 rival crew", "2 rival crews"], 2) + 1;
        GUILayout.BeginHorizontal();
        GUILayout.Label("Crew 1 stage", GUILayout.Width(110));
        GUI.SetNextControlName(StageOneControl);
        draftFirst = GUILayout.TextField(draftFirst, 10);
        GUILayout.EndHorizontal();
        GUILayout.BeginHorizontal();
        var previouslyEnabled = GUI.enabled;
        GUI.enabled = previouslyEnabled && draftCount == 2;
        GUILayout.Label("Crew 2 stage", GUILayout.Width(110));
        GUI.SetNextControlName(StageTwoControl);
        draftSecond = GUILayout.TextField(draftSecond, 10);
        GUI.enabled = previouslyEnabled;
        GUILayout.EndHorizontal();
        draft = draft with
        {
            ExpandMap = GUILayout.Toggle(draft.ExpandMap, "Expand map for rival crews"),
            AddLoot = GUILayout.Toggle(draft.AddLoot, "Add loot"),
            AddEnemies = GUILayout.Toggle(draft.AddEnemies, "Add capped rival enemy pressure"),
            PlaceTrucks = GUILayout.Toggle(draft.PlaceTrucks, "Place rival trucks"),
            AddExtracts = GUILayout.Toggle(draft.AddExtracts, "Add rival stage's extra extractors"),
            KeepOwnQuota = GUILayout.Toggle(draft.KeepOwnQuota, "Keep my quota near the solo target")
        };
        visible = GUILayout.Toggle(visible, "Show test summary");
        GUILayout.Label(editMessage);
        if (truckPlacementReason is not null && LevelGenerator.Instance == reported)
            GUILayout.Label(truckPlacementReason);
        if (LevelGenerator.Instance == reported && rivalExtractCounts.Length > 0)
            for (var crew = 0; crew < rivalExtractCounts.Length; crew++)
            {
                var pads = rivalExtracts.Values.Where(pad => pad.Crew == crew).ToArray();
                var open = pads.FirstOrDefault(pad => pad.Volume && !pad.Complete);
                var haul = open is null ? "" : $" · active haul {open.Haul:N0}/{open.Goal:N0}";
                GUILayout.Label($"Rival {crew + 1} · {pads.Length}/{rivalExtractCounts[crew]} pads · {pads.Count(pad => pad.Complete)} complete{haul}");
            }
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Apply to next mission"))
            ApplyEdits();
        var close = GUILayout.Button(RivalsHotkeys.Caption("Close", hotkey));
        GUILayout.EndHorizontal();
        GUILayout.EndArea();
        if (GUIUtility.hotControl != previousMouseControl)
            editorMouseControl = GUIUtility.hotControl;
        if (close)
        {
            CloseEditor();
            ReleaseEditorControls();
        }
    }

    private void ApplyEdits()
    {
        var text = draftCount == 2 ? draftFirst + "," + draftSecond : draftFirst;
        if (SyntheticRivalStages.Parse(text) is not { } stages || stages.Length != draftCount)
        {
            editMessage = "Enter a positive stage number for each enabled crew.";
            return;
        }
        settings.Next = draft with { FirstStage = stages[0], SecondStage = draftCount == 2 ? stages[1] : null };
        try
        {
            save(settings.Next);
            editMessage = $"Saved for next mission. Rival stages {string.Join(", ", stages)}.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log.LogWarning("Rival settings were applied for this session. The config file could not be saved.");
            editMessage = "Applied for this session. The config file could not be saved.";
        }
    }

    internal void CloseEditor()
    {
        if (!editing)
            return;
        editing = false;
        editorInput.Dispose();
        clearEditorControls = true;
    }

    private void ReleaseEditorControls()
    {
        if (!clearEditorControls)
            return;
        if (GUI.GetNameOfFocusedControl() is StageOneControl or StageTwoControl)
            GUI.FocusControl(null);
        if (editorMouseControl != 0 && GUIUtility.hotControl == editorMouseControl)
            GUIUtility.hotControl = 0;
        editorMouseControl = 0;
        clearEditorControls = false;
    }

    private void OnActiveSceneChanged(Scene previous, Scene current) => CloseEditor();

    private void ResetMission()
    {
        CloseEditor();
        ClearTrucks();
        Bays = settings.Current.PlaceTrucks ? new StockTruckBays(settings.Current.CrewCount) : null;
        builtTruckBays = false;
        verifiedTruckRoutes = false;
        pendingRound = null;
        rivalExtracts.Clear();
        nonLocalPads.Clear();
        claimedCargo.Clear();
        rivalExtractCounts = [];
        ownExtractCount = 0;
        RoomTarget = 0;
        GrowthTarget = 0;
        extractsAssigned = false;
        firstOwnPad = null;
        nextSample = 0;
        budgetDirector = null;
        ownLootFraction = 1;
        truckPlacementReason = null;
        reported = null;
    }

    private static HarmonyMethod Hook(string method) => new(typeof(SyntheticRivalTest), method);

    private static int ModulesAt(int baseModules, int stage, float scale)
    {
        var stock = SyntheticRivalStages.StockModules(baseModules, stage);
        return baseModules <= 4 ? stock : Mathf.CeilToInt(stock * scale);
    }

    private static FieldInfo[] Curves<T>(string prefix) =>
        [StockExtractionHooks.Field<T>(prefix + "1"), StockExtractionHooks.Field<T>(prefix + "2")];

    private static float Evaluate(FieldInfo[] curves, Component director, int stage)
    {
        var (curve, position) = SyntheticRivalStages.StockDifficulty(stage);
        return StockExtractionHooks.Read<AnimationCurve>(curves[curve - 1], director).Evaluate(position);
    }

    private void ClearTrucks()
    {
        trucks.Clear();
    }

    public void Dispose()
    {
        SceneManager.activeSceneChanged -= OnActiveSceneChanged;
        CloseEditor();
        if (ReferenceEquals(active, this))
            active = null;
        ClearTrucks();
        harmony.UnpatchSelf();
        if (hasGenerationHooks)
        {
            hasGenerationHooks = false;
            StockExtractionHooks.ReleaseGeneration();
        }
    }
}
