using System.Collections;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Photon.Pun;
using Rivals.Rules;
using UnityEngine;

namespace Rivals.Plugin;

internal sealed class StockExtractionHooks : IDisposable
{
    private static StockExtractionHooks? active;
    private static readonly Harmony generation = new(RivalsPlugin.Id + ".mission-generation");
    private static int generationUsers;
    private readonly Harmony harmony = new(RivalsPlugin.Id + ".crew-extraction");
    private readonly Func<bool> inMission;
    private readonly StockTruckBays bays;
    private bool hasGenerationHooks;
    private readonly int extractions;
    private readonly MissionBudget budget;
    private readonly CrewQuota localQuota;
    private StockCrewExtraction? extraction;

    private static readonly FieldInfo RoundGoal = Field<RoundDirector>("haulGoal");
    private static readonly FieldInfo Points = Field<RoundDirector>("extractionPoints");
    private static readonly FieldInfo Completed = Field<RoundDirector>("extractionPointsCompleted");
    private static readonly FieldInfo RoundReady = Field<RoundDirector>("extractionPointsFetched");
    private static readonly FieldInfo AllComplete = Field<RoundDirector>("allExtractionPointsCompleted");
    private static readonly FieldInfo CurrentHaul = Field<RoundDirector>("currentHaul");
    private static readonly FieldInfo PointGoal = Field<RoundDirector>("extractionHaulGoal");
    private static readonly FieldInfo PointActive = Field<RoundDirector>("extractionPointActive");
    private static readonly FieldInfo PointCurrent = Field<RoundDirector>("extractionPointCurrent");
    private static readonly FieldInfo TruckDestination = Field<MapBacktrack>("truckDestination");
    private static readonly FieldInfo ExtractionAmount = Field<LevelGenerator>("ExtractionAmount");
    private static readonly FieldInfo ValueBudget = Field<ValuableDirector>("totalMaxValue");
    private static readonly FieldInfo TotalLootCount = Field<ValuableDirector>("totalMaxAmount");
    private static readonly FieldInfo Modules = Field<LevelGenerator>("ModuleAmount");
    private static readonly FieldInfo Width = Field<LevelGenerator>("LevelWidth");
    private static readonly FieldInfo Height = Field<LevelGenerator>("LevelHeight");
    private static readonly FieldInfo[] ThreatCounts = [Field<EnemyDirector>("amountCurve1Value"),
        Field<EnemyDirector>("amountCurve2Value"), Field<EnemyDirector>("amountCurve3Value")];
    private static readonly FieldInfo CurrentEnemies = Field<EnemyDirector>("enemyListCurrent");
    private static readonly FieldInfo TruckPathPoint = Field<LevelGenerator>("LevelPathTruck");
    private static readonly FieldInfo TruckVolume = Field<RoomVolume>("Truck");
    private static readonly FieldInfo[] LootCounts = [Field<ValuableDirector>("tinyMaxAmount"), Field<ValuableDirector>("smallMaxAmount"),
        Field<ValuableDirector>("mediumMaxAmount"), Field<ValuableDirector>("bigMaxAmount"), Field<ValuableDirector>("wideMaxAmount"),
        Field<ValuableDirector>("tallMaxAmount"), Field<ValuableDirector>("veryTallMaxAmount")];
    private static readonly FieldInfo LootValue = Field<ValuableObject>("dollarValueCurrent");
    private static readonly FieldInfo LootReady = Field<ValuableObject>("dollarValueSet");
    private static readonly MethodInfo StockIdlePoint = AccessTools.DeclaredMethod(typeof(SemiFunc), "ExtractionPointGetNearestNotActivated");
    private static readonly MethodInfo StockTruckOccupancy = AccessTools.DeclaredMethod(typeof(SemiFunc), "PlayersAllInTruck");
    internal static readonly FieldInfo MapActive = Field<ExtractionPoint>("mapActive");
    internal static readonly FieldInfo MapInactive = Field<ExtractionPoint>("mapInactive");
    internal static readonly FieldInfo MapUsed = Field<ExtractionPoint>("mapUsed");
    internal static readonly FieldInfo FloorMapObject = Field<DirtFinderMapFloor>("MapObject");
    internal static readonly MethodInfo AddFloor = AccessTools.DeclaredMethod(typeof(Map), "AddFloor");

    private static readonly Dictionary<FieldInfo, MethodInfo> ProjectedFields = new()
    {
        [Points] = Hook(nameof(LocalPoints)).method,
        [Completed] = Hook(nameof(LocalCompleted)).method,
        [AllComplete] = Hook(nameof(LocalReady)).method,
        [CurrentHaul] = Hook(nameof(LocalHaul)).method,
        [PointGoal] = Hook(nameof(LocalGoal)).method,
        [PointActive] = Hook(nameof(LocalShowHaul)).method,
        [PointCurrent] = Hook(nameof(LocalActivePoint)).method,
        [TruckDestination] = Hook(nameof(LocalTruck)).method
    };

    public StockExtractionHooks(Func<bool> inMission, IReadOnlyDictionary<Guid, CrewQuota> quotas, Guid localCrew,
        MissionBudget budget, StockTruckBays bays)
    {
        if (active is not null || quotas.Count is < 2 or > 3 || quotas.Values.Any(quota => !quota.Valid) ||
            !quotas.TryGetValue(localCrew, out localQuota))
            throw new ArgumentException("Each crew needs a sealed quota.");
        this.inMission = inMission;
        this.bays = bays;
        extractions = quotas.Values.Sum(quota => quota.Points) - 1;
        this.budget = budget;
        try
        {
            AcquireGeneration();
            hasGenerationHooks = true;
            Block<ExtractionPoint>(nameof(BlockStock), "Update", "OnClick", "StateSet", "StateSetRPC", "HaulGoalSetRPC");
            Block<RoundDirector>(nameof(BlockStock), "Update", "RequestExtractionPointActivation", "RequestExtractionPointActivationRPC",
                "ExtractionPointActivate", "ExtractionPointActivateRPC", "ExtractionPointsLock", "ExtractionPointsUnlock",
                "ExtractionPointsUnlockRPC", "ExtractionCompleted", "ExtractionCompletedAllCheck", "ExtractionCompletedAllRPC");
            Block<ExtractionPoint>(nameof(EmptyIterator), "MapHideOnStart");
            Block<ValuableDirector>(nameof(EmptyIterator), "SoftLockLogic");
            Block<ItemValuableBox>(nameof(BlockStock), "ExtractionPointCheck");
            harmony.Patch(AddFloor, prefix: Hook(nameof(AllowFloor)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(ItemTracker), "ExtractionTarget"), transpiler: Hook(nameof(ProjectTracker)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(SemiFunc), "NetworkInterestExtractionExempt"), prefix: Hook(nameof(KeepCargoReplicating)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(GoalUI), "Update"), transpiler: Hook(nameof(ProjectObjectives)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(HaulUI), "Update"), transpiler: Hook(nameof(ProjectObjectives)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(EnemyDirector), "Update"), transpiler: Hook(nameof(ProjectFinalEnemyPressure)));
            PatchIterator<MapBacktrack>("Backtrack", nameof(ProjectObjectives));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(TruckScreenText), "ChatMessageLevel"),
                prefix: Hook(nameof(AllowTruckObjectives)), transpiler: Hook(nameof(ProjectObjectives)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(TruckScreenText), "TypingUpdate"),
                prefix: Hook(nameof(AllowTruckObjectives)), transpiler: Hook(nameof(ProjectTruckTyping)));
            active = this;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal static void AcquireGeneration()
    {
        if (generationUsers == 0)
        {
            try
            {
                var tile = AccessTools.EnumeratorMoveNext(AccessTools.DeclaredMethod(typeof(LevelGenerator), "TileGeneration"));
                var loot = AccessTools.EnumeratorMoveNext(AccessTools.DeclaredMethod(typeof(ValuableDirector), "SetupHost"));
                generation.Patch(tile, transpiler: Hook(nameof(GenerateCrewPoints)));
                generation.Patch(AccessTools.DeclaredMethod(typeof(LevelGenerator), "SpawnBlockObject", [typeof(Vector3), typeof(Vector3)]),
                    prefix: Hook(nameof(KeepNativeRoomEntranceOpen)));
                generation.Patch(AccessTools.DeclaredMethod(typeof(LevelGenerator), "StartRoomGeneration"), postfix: Hook(nameof(AddReservedStarts)));
                generation.Patch(AccessTools.DeclaredMethod(typeof(DefaultPool), "Instantiate"), postfix: Hook(nameof(PrepareNetworkStart)));
                generation.Patch(AccessTools.DeclaredMethod(typeof(MultiplayerPool), "Instantiate"), postfix: Hook(nameof(PrepareNetworkStart)));
                generation.Patch(AccessTools.DeclaredMethod(typeof(LevelGenerator), "PlayerSpawn"), transpiler: Hook(nameof(StockPlayerSpawnSearch)));
                foreach (var type in new[] { typeof(TruckScreenText), typeof(ChargingStation), typeof(TruckSafetySpawnPoint) })
                    generation.Patch(AccessTools.DeclaredMethod(type, "Awake"), prefix: Hook(nameof(PrimaryTruckAwake)));
                generation.Patch(loot, transpiler: Hook(nameof(GenerateCrewValue)));
                generation.Patch(AccessTools.DeclaredMethod(typeof(EnemyDirector), "AmountSetup"), transpiler: Hook(nameof(GenerateCrewThreats)));
                generation.Patch(AccessTools.DeclaredMethod(typeof(LevelPoint), "Start"), transpiler: Hook(nameof(PrimaryTruckPath)));
                var enemySetup = AccessTools.EnumeratorMoveNext(AccessTools.DeclaredMethod(typeof(LevelGenerator), "EnemySetup"));
                generation.Patch(enemySetup, transpiler: Hook(nameof(PrimaryTruckSpawnSearch)));
            }
            catch
            {
                generation.UnpatchSelf();
                throw;
            }
        }
        generationUsers++;
    }

    internal static void ReleaseGeneration()
    {
        if (--generationUsers == 0)
            generation.UnpatchSelf();
    }

    public void Bind(StockCrewExtraction value) => extraction = value;
    public static CrewQuota ReadOriginQuota() => RoundDirector.instance is { } round && round &&
        RoundReady.GetValue(round) is true && Completed.GetValue(round) is 0 && PointActive.GetValue(round) is false
        ? CrewQuota.FromStock(Read<int>(Points, round), Read<int>(RoundGoal, round)) : default;

    public static MissionBudget ReadOriginBudget()
    {
        if (!LevelGenerator.Instance || !EnemyDirector.instance || !ValuableDirector.instance)
            return default;
        var counts = new[] { Read<int>(Modules, LevelGenerator.Instance),
            Mathf.RoundToInt(Read<float>(ValueBudget, ValuableDirector.instance) * 1000f) }
            .Concat(ThreatCounts.Select(field => Read<int>(field, EnemyDirector.instance)))
            .Concat(LootCounts.Select(field => Read<int>(field, ValuableDirector.instance))).ToArray();
        return MissionBudget.FromCounts(counts);
    }

    public bool HasSpawnedBudget(int scene, long quota)
    {
        var modules = UnityEngine.Object.FindObjectsByType<Module>(FindObjectsSortMode.None).Count(module => module.gameObject.scene.handle == scene && !SupplementaryGenerationCompatibility.IsSupplementary(module));
        var loot = UnityEngine.Object.FindObjectsByType<ValuableObject>(FindObjectsSortMode.None)
            .Where(item => item.gameObject.scene.handle == scene && !SupplementaryGenerationCompatibility.IsSupplementary(item)).ToArray();
        return loot.All(item => LootReady.GetValue(item) is true) && budget.CanRelease(modules,
            loot.Sum(item => (long)Mathf.Max(0, Mathf.FloorToInt(Read<float>(LootValue, item)))), quota);
    }

    private static StockExtractionHooks? InScope => active is { } hooks && hooks.inMission() ? hooks : null;
    internal static StockCrewExtraction? BonusLiftAuthority => InScope?.extraction;
    private CrewObjective Objective => extraction?.LocalObjective ?? new CrewObjective(localQuota.Points, 0, localQuota.Total, 0, 0, 0, 0, 0);
    private static bool BlockStock(Component __instance) => InScope is null ||
        (__instance != RoundDirector.instance && __instance != ValuableDirector.instance &&
            __instance.gameObject.scene != UnityEngine.SceneManagement.SceneManager.GetActiveScene());

    private static bool EmptyIterator(Component __instance, ref IEnumerator __result)
    {
        if (BlockStock(__instance))
            return true;
        __result = Array.Empty<object>().GetEnumerator();
        return false;
    }

    private static bool AllowFloor(DirtFinderMapFloor __0)
    {
        if (InScope is not { } hooks || __0.GetComponentInParent<ExtractionPoint>(true) is not { } point || !point)
            return true;
        var objective = IsObjectiveFloor(point, __0);
        return !objective || (hooks.extraction?.Owns(point) == true && (FloorMapObject.GetValue(__0) is not MapObject map || !map));
    }

    internal static bool IsObjectiveFloor(ExtractionPoint point, DirtFinderMapFloor floor) =>
        MapActive.GetValue(point) is DirtFinderMapFloor[] on && on.Contains(floor) ||
        MapInactive.GetValue(point) is DirtFinderMapFloor[] off && off.Contains(floor) ||
        MapUsed.GetValue(point) is DirtFinderMapFloor[] used && used.Contains(floor);

    private static ExtractionPoint? TrackerTarget(Vector3 position, ItemTracker tracker) => InScope is { } hooks
        ? hooks.extraction?.TrackerTarget(position, tracker) : SemiFunc.ExtractionPointGetNearestNotActivated(position);

    private static bool KeepCargoReplicating(Vector3 __0, ref bool __result)
    {
        if (InScope is not { } hooks)
            return true;
        __result = hooks.extraction?.InInterestRange(__0) == true;
        return false;
    }

    private static bool AllowTruckObjectives(TruckScreenText __instance) =>
        InScope is not { } hooks || hooks.extraction?.IsLocalScreen(__instance) == true;
    private static bool CrewAboard() => InScope is { } hooks ? hooks.extraction?.LocalCrewAboard == true : SemiFunc.PlayersAllInTruck();

    private static int LocalPoints(RoundDirector round) => InScope?.Objective.Points ?? Read<int>(Points, round);
    private static int LocalCompleted(RoundDirector round) => InScope?.Objective.Complete ?? Read<int>(Completed, round);
    private static int LocalTotalGoal(RoundDirector round) => InScope?.Objective.Quota ?? Read<int>(RoundGoal, round);
    private static string LocalPointCountText(RoundDirector round) => LocalPoints(round).ToString();
    private static bool LocalReady(RoundDirector round) => InScope?.Objective.Ready ?? Read<bool>(AllComplete, round);
    private static int LocalHaul(RoundDirector round) => InScope is { } hooks
        ? hooks.Objective.ActivePoint == 0 ? hooks.Objective.Credited : hooks.Objective.VisibleHaul : Read<int>(CurrentHaul, round);
    private static int LocalGoal(RoundDirector round) => InScope is { } hooks
        ? hooks.Objective.ActivePoint == 0 ? hooks.Objective.Quota : hooks.Objective.ActiveGoal : Read<int>(PointGoal, round);
    private static bool LocalShowHaul(RoundDirector round) => InScope?.Objective.Points > 0 || (InScope is null && Read<bool>(PointActive, round));
    private static ExtractionPoint? LocalActivePoint(RoundDirector round) => InScope is { } hooks
        ? hooks.extraction?.LocalActive : Read<ExtractionPoint?>(PointCurrent, round);
    private static Vector3 LocalTruck(MapBacktrack map) => InScope?.extraction?.LocalTruck ?? Read<Vector3>(TruckDestination, map);
    private static bool FinalEnemyPressure(RoundDirector round) => InScope is { } hooks
        ? hooks.extraction?.FinalEnemyPressure == true : Read<bool>(AllComplete, round);
    private static int MinimumPoints(LevelGenerator generator)
    {
        var stock = Read<int>(ExtractionAmount, generator);
        return InScope is { } live ? live.extractions - live.bays.Count :
            SyntheticRivalTest.Current?.PlanExtractionPoints(stock) ?? stock;
    }
    private static void SetValue(ValuableDirector director, float stock)
    {
        if (InScope is not { } hooks)
        {
            ValueBudget.SetValue(director, SyntheticRivalTest.Current?.AddValue(director, stock) ?? stock);
            return;
        }
        ValueBudget.SetValue(director, hooks.budget.Value / 1000f);
        TotalLootCount.SetValue(director, Math.Max(Read<int>(TotalLootCount, director), hooks.budget.Counts.Skip(5).Sum()));
    }

    private static void SetModules(LevelGenerator generator, int stock) => Modules.SetValue(generator, InScope?.budget.Modules ?? stock);
    private static void SetWidth(LevelGenerator generator, int stock) => Width.SetValue(generator, GridDimension(generator, stock));
    private static void SetHeight(LevelGenerator generator, int stock) => Height.SetValue(generator, GridDimension(generator, stock));
    private static int GridDimension(LevelGenerator generator, int stock)
    {
        var modules = InScope?.budget.Modules ?? SyntheticRivalTest.Current?.PredictedModules(generator) ?? 0;
        var width = modules > 0 ? 2 * Mathf.CeilToInt(Mathf.Sqrt(modules)) + 1 : stock;
        return Math.Max(stock, CurrentBays is null ? width : Math.Max(width, CrewTruckLayout.MinimumGridWidth));
    }

    private static StockTruckBays? CurrentBays => InScope?.bays ?? SyntheticRivalTest.Current?.Bays;

    private static int ReserveTruckBays(LevelGenerator generator)
    {
        var rooms = Read<int>(Modules, generator);
        var solo = SyntheticRivalTest.Current;
        var bays = CurrentBays;
        if (InScope is null && solo is null)
            return rooms;
        var target = solo?.ScaledRoomTarget(generator, rooms) ?? rooms;
        var growth = Math.Max(target, CrewTruckLayout.MinimumGrowthModules(bays?.Count ?? 0, MinimumPoints(generator)));
        if (solo is not null)
        {
            solo.RoomTarget = target;
            solo.GrowthTarget = growth;
        }
        return bays?.Reserve(generator, growth) ?? growth;
    }

    private static int GrowthStartRow() => CurrentBays is null ? 0 : CrewTruckLayout.ApproachRow;
    private static void AddDeadEnd(IList candidates, object tile)
    {
        if (CurrentBays?.Reserves(tile) != true)
            candidates.Add(tile);
    }
    private static bool EligibleForMegaRoom(object tile) =>
        StockTruckBays.IsActive(tile) && CurrentBays?.RequiresNormalRoom(tile) != true;
    private static bool KeepNativeRoomEntranceOpen(Vector3 __0, Vector3 __1) =>
        __1.sqrMagnitude > 0.0001f || CurrentBays?.IsOpenStartBoundary(__0) != true;

    private static bool PrimaryTruckAwake(Component __instance) => !__instance.GetComponentInParent<StockRivalStartRoom>(true);

    private static void AddReservedStarts(LevelGenerator __instance, ref IEnumerator __result)
    {
        if (CurrentBays is { } bays)
            __result = StockRivalStartRoom.AppendStockEntries(__instance, bays, __result, InScope is not null);
    }

    private static void PrepareNetworkStart(Vector3 __1, ref GameObject __result)
    {
        if (InScope is null || !__result || !StockTruckBays.IsRivalStart(__1) || !__result.GetComponent<StartRoom>())
            return;
        if (!StockRivalStartRoom.Prepare(__result))
        {
            UnityEngine.Object.Destroy(__result);
            __result = null!;
        }
    }

    private static SpawnPoint[] OriginalSpawnPoints(FindObjectsSortMode sortMode) =>
        UnityEngine.Object.FindObjectsByType<SpawnPoint>(sortMode).Where(spawn => !spawn.GetComponentInParent<StockRivalStartRoom>()).ToArray();

    private static IEnumerable<CodeInstruction> StockPlayerSpawnSearch(IEnumerable<CodeInstruction> instructions)
    {
        var body = instructions.ToArray();
        var call = body.Single(instruction => instruction.operand is MethodInfo { Name: "FindObjectsByType" } method &&
            method.ReturnType == typeof(SpawnPoint[]));
        CallInstead(call, nameof(OriginalSpawnPoints));
        return body;
    }

    // The stock enemy spawn heuristics use one reference truck. All of the rival
    // room's other path points are still registered by the original Start method.
    private static void StorePrimaryTruckPoint(LevelGenerator generator, LevelPoint point)
    {
        if (!point.GetComponentInParent<StockRivalStartRoom>())
            TruckPathPoint.SetValue(generator, point);
    }

    private static IEnumerable<CodeInstruction> PrimaryTruckPath(IEnumerable<CodeInstruction> instructions) =>
        ReplaceSingle(instructions, OpCodes.Stfld, TruckPathPoint, nameof(StorePrimaryTruckPoint), 1);

    private static RoomVolume[] FindPrimaryTruckVolumes(FindObjectsSortMode sortMode) =>
        UnityEngine.Object.FindObjectsByType<RoomVolume>(sortMode).Where(volume =>
            !Read<bool>(TruckVolume, volume) || !volume.GetComponentInParent<StockRivalStartRoom>()).ToArray();

    private static IEnumerable<CodeInstruction> PrimaryTruckSpawnSearch(IEnumerable<CodeInstruction> instructions)
    {
        var body = instructions.ToArray();
        var search = body.Single(instruction => instruction.operand is MethodInfo { Name: "FindObjectsByType" } method &&
            method.ReturnType == typeof(RoomVolume[]));
        CallInstead(search, nameof(FindPrimaryTruckVolumes));
        return body;
    }

    private static IEnumerable<CodeInstruction> ProjectFinalEnemyPressure(IEnumerable<CodeInstruction> instructions) =>
        ReplaceSingle(instructions, OpCodes.Ldfld, AllComplete, nameof(FinalEnemyPressure), 2);

    private static EnemyDirector ApplyCrewThreats(EnemyDirector director)
    {
        EnemySlots slots;
        if (InScope is { } live)
            slots = live.budget.Enemies;
        else if (SyntheticRivalTest.Current is { } simulated)
        {
            var stock = new EnemySlots(Read<int>(ThreatCounts[0], director), Read<int>(ThreatCounts[1], director),
                Read<int>(ThreatCounts[2], director));
            slots = simulated.ScaleEnemies(director, stock);
        }
        else
            return director;
        ThreatCounts[0].SetValue(director, slots.Low);
        ThreatCounts[1].SetValue(director, slots.Medium);
        ThreatCounts[2].SetValue(director, slots.High);
        return director;
    }

    private static int ExtraLoot(ValuableDirector director, int category) => SyntheticRivalTest.Current?.ExtraLoot(director, category) ?? 0;
    private static void SetTiny(ValuableDirector director, int stock) => LootCounts[0].SetValue(director, InScope?.budget.Tiny ?? stock + ExtraLoot(director, 0));
    private static void SetSmall(ValuableDirector director, int stock) => LootCounts[1].SetValue(director, InScope?.budget.Small ?? stock + ExtraLoot(director, 1));
    private static void SetMedium(ValuableDirector director, int stock) => LootCounts[2].SetValue(director, InScope?.budget.Medium ?? stock + ExtraLoot(director, 2));
    private static void SetBig(ValuableDirector director, int stock) => LootCounts[3].SetValue(director, InScope?.budget.Big ?? stock + ExtraLoot(director, 3));
    private static void SetWide(ValuableDirector director, int stock) => LootCounts[4].SetValue(director, InScope?.budget.Wide ?? stock + ExtraLoot(director, 4));
    private static void SetTall(ValuableDirector director, int stock) => LootCounts[5].SetValue(director, InScope?.budget.Tall ?? stock + ExtraLoot(director, 5));
    private static void SetVeryTall(ValuableDirector director, int stock) => LootCounts[6].SetValue(director, InScope?.budget.VeryTall ?? stock + ExtraLoot(director, 6));

    private static IEnumerable<CodeInstruction> GenerateCrewPoints(IEnumerable<CodeInstruction> instructions)
    {
        var code = ReplaceSingle(instructions, OpCodes.Ldfld, ExtractionAmount, nameof(MinimumPoints), 1);
        code = ReplaceSingle(code, OpCodes.Stfld, Modules, nameof(SetModules), 3);
        code = ReplaceSingle(code, OpCodes.Stfld, Width, nameof(SetWidth), 2);
        var body = ReplaceSingle(code, OpCodes.Stfld, Height, nameof(SetHeight), 2).ToArray();
        var growth = Enumerable.Range(0, body.Length - 12).Single(index => body[index].LoadsField(Modules) &&
            body[index + 1].opcode == OpCodes.Stloc_S);
        if (body[growth + 11].opcode != OpCodes.Ldc_I4_0 || body[growth + 12].opcode != OpCodes.Stloc_S)
            throw new InvalidOperationException("Changed stock map growth coordinates.");
        CallInstead(body[growth], nameof(ReserveTruckBays));
        CallInstead(body[growth + 11], nameof(GrowthStartRow));

        var candidates = Enumerable.Range(growth, body.Length - growth - 6).Single(index =>
            body[index].operand is FieldInfo field && field.Name.Contains("possibleExtractionTiles") &&
            body[index + 6].operand is MethodInfo { Name: "Add" });
        CallInstead(body[candidates + 6], nameof(AddDeadEnd));
        var megaChecks = body.Skip(candidates + 7).Where(instruction => instruction.opcode == OpCodes.Ldfld &&
            instruction.operand is FieldInfo field && field.Name == "active" && field.DeclaringType?.Name == "Tile").ToArray();
        if (megaChecks.Length != 4)
            throw new InvalidOperationException("Changed stock large-room tile selection.");
        foreach (var check in megaChecks)
            CallInstead(check, nameof(EligibleForMegaRoom));
        return body;
    }

    private static void CallInstead(CodeInstruction instruction, string method)
    {
        instruction.opcode = OpCodes.Call;
        instruction.operand = Hook(method).method;
    }

    private static IEnumerable<CodeInstruction> GenerateCrewValue(IEnumerable<CodeInstruction> instructions)
    {
        string[] targets = [nameof(SetTiny), nameof(SetSmall), nameof(SetMedium), nameof(SetBig), nameof(SetWide), nameof(SetTall), nameof(SetVeryTall)];
        var code = ReplaceSingle(instructions, OpCodes.Stfld, ValueBudget, nameof(SetValue), 3);
        for (var i = 0; i < LootCounts.Length; i++)
            code = ReplaceSingle(code, OpCodes.Stfld, LootCounts[i], targets[i], 5, 2);
        return code;
    }

    private static IEnumerable<CodeInstruction> GenerateCrewThreats(IEnumerable<CodeInstruction> instructions)
    {
        var body = instructions.ToList();
        // Both stock difficulty branches meet at the list clear before picking enemy groups.
        var clear = Enumerable.Range(1, body.Count - 2).Single(index => body[index].LoadsField(CurrentEnemies) &&
            body[index - 1].opcode == OpCodes.Ldarg_0 && body[index + 1].operand is MethodInfo { Name: "Clear" });
        body.Insert(clear, new CodeInstruction(OpCodes.Call, Hook(nameof(ApplyCrewThreats)).method));
        return body;
    }

    private static IEnumerable<CodeInstruction> ReplaceSingle(IEnumerable<CodeInstruction> instructions, OpCode opcode, FieldInfo field,
        string method, int expected, int replace = int.MaxValue)
    {
        var code = instructions.ToArray();
        var matches = code.Where(instruction => instruction.opcode == opcode && Equals(instruction.operand, field)).ToArray();
        if (matches.Length != expected)
            throw new InvalidOperationException($"Changed native extraction binding for {field.Name}.");
        foreach (var instruction in matches.Take(replace))
        {
            instruction.opcode = OpCodes.Call;
            instruction.operand = Hook(method).method;
        }
        return code;
    }

    private static IEnumerable<CodeInstruction> ProjectObjectives(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var instruction in instructions)
        {
            if (instruction.opcode == OpCodes.Ldfld && instruction.operand is FieldInfo field &&
                ProjectedFields.TryGetValue(field, out var method))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = method;
            }
            else if (instruction.Calls(StockTruckOccupancy))
                instruction.operand = Hook(nameof(CrewAboard)).method;
            yield return instruction;
        }
    }

    private static IEnumerable<CodeInstruction> ProjectTruckTyping(IEnumerable<CodeInstruction> instructions)
    {
        var code = ProjectObjectives(instructions).ToArray();
        var countLoad = code.Select((instruction, index) => (instruction, index)).Single(entry =>
            entry.instruction.opcode == OpCodes.Ldflda && Equals(entry.instruction.operand, Points)).index;
        var formatter = code[countLoad + 1];
        if (formatter.operand is not MethodInfo { Name: nameof(int.ToString), DeclaringType: { } type } || type != typeof(int))
            throw new InvalidOperationException("Changed native truck quota format.");
        formatter.opcode = OpCodes.Nop;
        formatter.operand = null;
        code[countLoad].opcode = OpCodes.Call;
        code[countLoad].operand = Hook(nameof(LocalPointCountText)).method;
        return ReplaceSingle(code, OpCodes.Ldfld, RoundGoal, nameof(LocalTotalGoal), 1);
    }

    private static IEnumerable<CodeInstruction> ProjectTracker(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var call = code.Single(instruction => instruction.Calls(StockIdlePoint));
        call.opcode = OpCodes.Ldarg_0;
        call.operand = null;
        code.Insert(code.IndexOf(call) + 1, new CodeInstruction(OpCodes.Call, Hook(nameof(TrackerTarget)).method));
        return code;
    }

    private void Block<T>(string prefix, params string[] methods)
    {
        foreach (var method in methods)
            harmony.Patch(AccessTools.DeclaredMethod(typeof(T), method), prefix: Hook(prefix));
    }

    private void PatchIterator<T>(string method, string transpiler) => harmony.Patch(
        AccessTools.EnumeratorMoveNext(AccessTools.DeclaredMethod(typeof(T), method)), transpiler: Hook(transpiler));

    internal static FieldInfo Field<T>(string name) => AccessTools.DeclaredField(typeof(T), name);
    internal static T Read<T>(FieldInfo field, object instance) => (T)field.GetValue(instance);
    private static HarmonyMethod Hook(string method) => new(typeof(StockExtractionHooks), method);

    public void Dispose()
    {
        if (ReferenceEquals(active, this))
            active = null;
        harmony.UnpatchSelf();
        if (hasGenerationHooks)
        {
            hasGenerationHooks = false;
            ReleaseGeneration();
        }
    }
}
