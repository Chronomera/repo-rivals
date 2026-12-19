using Mono.Cecil;
using Mono.Cecil.Cil;
using Rivals.Rules;

internal static class LoadoutChecks
{
    public static void LedgerAndWire()
    {
        var owner = Guid.NewGuid();
        var rival = Guid.NewGuid();
        var person = Guid.NewGuid();
        var room = new PrivateRoom(Guid.NewGuid(), Guid.NewGuid(), "test", 4);
        var custody = new GearCustody(owner, new SavedGear("Tool/1", 80));
        custody.Observe(owner, 73);
        custody.Observe(rival, 56);
        custody.Observe(Guid.Empty, 32);
        Need(custody.Result().Charge == 32 && custody.HolderCrew == Guid.Empty,
            "The rival's abandoned tool remained held or regained used charge.");
        custody.Observe(owner, 31);
        custody.Observe(owner, 95);
        custody.Observe(rival, 29);
        custody.Observe(Guid.Empty, 25);
        custody.Destroy();
        custody.Destroy();
        Need(custody.Result() == new GearResult("Tool/1", false, 95) && !custody.Observe(rival, 100),
            "Destroy replay could refill the tool or replace its last pre-theft charge.");
        var sameName = new GearCustody(rival, new SavedGear("Tool/1", 13));
        sameName.Observe(rival, 2);
        sameName.Destroy();
        Need(sameName.Result().Lost && custody.Result().Charge == 95, "Identical items from different runs crossed ownership.");
        var reowned = new GearCustody(owner, new SavedGear("Tool/1", 100));
        reowned.Observe(rival, 50);
        reowned.Observe(owner, 45);
        reowned.Destroy();
        Need(reowned.Result().Lost, "Owner-side destruction revived a recovered item.");
        var manifest = new CrewLoadoutPacket(room, owner, new[] { custody.Original });
        Need(CrewLoadoutPacket.Decode(manifest.Encode(), room)?.Manifest?.Single() == custody.Original &&
            CrewLoadoutPacket.Decode(new CrewLoadoutPacket(room, owner, Array.Empty<SavedGear>()).Encode(), room)?.Manifest?.Count == 0 &&
            new CrewLoadoutPacket(room, owner, new[] { custody.Original, custody.Original }).Encode().Length == 0,
            "Manifest round trip or unique ownership validation failed.");
        var changes = new CrewLoadoutChanges(owner, [new(person, 49, 100)], [custody.Result()]);
        var receipt = new CrewLoadoutPacket(room, Guid.NewGuid(), 2, changes);
        var seal = new CrewLoadoutPacket(room, receipt.Attempt, receipt.Epoch, changes.Crew, changes.Digest);
        var bytes = receipt.Encode();
        var decodedSeal = CrewLoadoutPacket.Decode(seal.Encode(), room);
        Need(CrewLoadoutPacket.Decode(bytes, room)?.Changes?.Digest == changes.Digest &&
            decodedSeal is { Changes: null, Manifest: null } && decodedSeal.Digest == changes.Digest &&
            decodedSeal.Attempt == receipt.Attempt && decodedSeal.Epoch == receipt.Epoch && decodedSeal.Crew == changes.Crew &&
            CrewLoadoutPacket.Decode(bytes, room with { Id = Guid.NewGuid() }) is null &&
            CrewLoadoutPacket.Decode(bytes[..^1], room) is null &&
            CrewLoadoutPacket.Decode([.. bytes, 0], room) is null &&
            CrewLoadoutPacket.Decode(new byte[CrewLoadoutPacket.MaximumSize + 1], room) is null &&
            !new CrewLoadoutChanges(owner, [new(person, 101, 100)], [custody.Result()]).Valid &&
            !new CrewLoadoutChanges(owner, [new(person, 99, 100)], [new("Tool/1", false, 95, rival, 0)]).Valid,
            "A foreign or malformed settlement could bypass the loadout barrier.");
    }

    public static void LeftBehindGear()
    {
        var originalCrew = Guid.NewGuid();
        var rival = Guid.NewGuid();
        var gun = new GearCustody(originalCrew, new SavedGear("Gun/1", 83));
        var sameGunInRivalRun = new GearCustody(rival, new SavedGear("Gun/1", 61));
        Need(DepartureGear.Resolve(true, false, false, false) == DepartureGearAction.Keep &&
            DepartureGear.Resolve(true, false, false, true) == DepartureGearAction.Keep &&
            DepartureGear.Resolve(true, true, true, false) == DepartureGearAction.Take &&
            DepartureGear.Resolve(false, true, false, false) == DepartureGearAction.LeaveAtDock &&
            DepartureGear.Resolve(false, false, true, false) == DepartureGearAction.LeaveAtDock &&
            DepartureGear.Resolve(false, false, false, false) == DepartureGearAction.Keep &&
            DepartureGear.Resolve(true, true, true, true) == DepartureGearAction.Keep,
            "Departure changed a loose or surviving crew's gun, or let the wrong crew take it from the shared map.");

        gun.Observe(rival, 56);
        var originalSaveResult = gun.Result();
        gun.Observe(rival, 5);
        gun.Destroy();
        Need(originalSaveResult == new GearResult("Gun/1", false, 56) &&
            sameGunInRivalRun.Result() == new GearResult("Gun/1", false, 61),
            "Use after the owner left changed the settled save or gave the rival a different crew's gun or charge.");
    }

    public static void MixedProgression()
    {
        var early = new MissionBudget(5, 24000, 2, 1, 0, 8, 6, 6, 2, 2, 1, 0);
        var late = new MissionBudget(11, 103000, 4, 3, 2, 10, 12, 10, 7, 4, 3, 3);
        var a = new OriginBoundary(Guid.NewGuid(), default, default, default, 1, default, new(1, 12000), early);
        var b = new OriginBoundary(Guid.NewGuid(), default, default, default, 1, default, new(4, 15000), late);
        var expected = new MissionBudget(17, 127000, 5, 3, 2, 18, 18, 16, 9, 6, 4, 3);
        Need(MissionBudget.Combine([a, b]) == expected && MissionBudget.Combine([b, a]) == expected &&
            MissionBudget.Combine([a, a]) is null && MissionBudget.Combine([a, b with { Budget = default }]) is null,
            "Mixed-stage rooms, loot, or capped enemy slots depended on host order or changed their expected counts.");
        var minimum = MissionBudget.Combine([a, b with { Quota = new(4, 28000) }]);
        Need(minimum?.Value == 177143 && expected.CanRelease(17, 122000, 72000) &&
            !expected.CanRelease(16, 127000, 72000) && !expected.CanRelease(17, 107949, 72000) &&
            !expected.CanRelease(17, 126999, 127000), "Insufficient space, value or quota coverage could release a shared map.");
    }

    public static void RoomScaling()
    {
        Need(MissionBudget.RoomTarget(5, []) == 5 && MissionBudget.RoomTarget(5, [5]) == 8 &&
            MissionBudget.RoomTarget(5, [5, 5]) == 9 && MissionBudget.RoomTarget(10, [10, 10]) == 18,
            "Room growth must use 150% for one rival and 175% for two, rounding the final target up.");
        Need(MissionBudget.RoomTarget(5, [10]) == 15 && MissionBudget.RoomTarget(10, [5]) == 15 &&
            MissionBudget.RoomTarget(5, [10, 10]) == 18 && MissionBudget.RoomTarget(10, [5, 10]) == 18 &&
            MissionBudget.RoomTarget(5, [10, 10], expand: false) == 5 && MissionBudget.RoomTarget(10, [5], expand: false) == 10,
            "Mixed-stage targets must use the largest stock budget. Off must keep the local base.");
        Need(CrewTruckLayout.MinimumGrowthModules(1, 0) == 6 && CrewTruckLayout.MinimumGrowthModules(2, 0) == 10 &&
            CrewTruckLayout.MinimumGrowthModules(2, 6) == 15 && CrewTruckLayout.MinimumGrowthModules(0, 7) == 7,
            "The structural floor must include the stock room approaches and space for the native later-pad selection.");
    }

    public static void CappedEnemySlots()
    {
        var stageOne = new EnemySlots(1, 0, 1);
        Need(EnemySlots.Combine(stageOne, []) == stageOne &&
            EnemySlots.Combine(stageOne, [stageOne]) == new EnemySlots(2, 0, 1) &&
            EnemySlots.Combine(stageOne, [stageOne, stageOne]) == new EnemySlots(1, 1, 1),
            "The solo, two-crew, and three-crew stage-one budgets must follow the approved progression.");

        var late = new EnemySlots(4, 3, 2);
        Need(EnemySlots.Combine(stageOne, [late]) == new EnemySlots(5, 3, 2) &&
            EnemySlots.Combine(stageOne, [stageOne, late]) == new EnemySlots(4, 4, 2) &&
            EnemySlots.Combine(late, [stageOne, stageOne]) == new EnemySlots(4, 4, 2),
            "Mixed-stage slots must use one complete native profile and be independent of host order.");

        Need(EnemySlots.Combine(stageOne, [new(4, 0, 0)]) == new EnemySlots(2, 0, 1) &&
            EnemySlots.Combine(new(5, 0, 1), [new(1, 2, 1)]) == new EnemySlots(1, 3, 1) &&
            EnemySlots.Combine(new(0, 0, 3), [new(11, 0, 0)]) == new EnemySlots(11, 1, 0),
            "Weighted ties must prefer high then medium, and the winning profile must keep its own high-tier count.");

        var endgame = new EnemySlots(8, 5, 7);
        Need(EnemySlots.Combine(stageOne, [new(3, 0, 0)]) == stageOne &&
            EnemySlots.Combine(stageOne, [new(3, 0, 0), new(1, 0, 0)]) == new EnemySlots(2, 0, 1) &&
            EnemySlots.Combine(endgame, [new(9, 3, 4), new(8, 6, 2)]) == new EnemySlots(9, 6, 7) &&
            EnemySlots.Combine(stageOne, [endgame, stageOne], includeRivals: false) == stageOne,
            "Rival scores must be combined before rounding, cap at three bonus points, and leave the local profile intact when disabled.");
    }

    public static void NativeBindings(string managed)
    {
        using var assembly = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Assembly-CSharp.dll"));
        var game = assembly.MainModule;
        TypeDefinition Type(string name) => game.GetType(name);
        MethodDefinition Method(string type, string method) => Type(type).Methods.Single(entry => entry.Name == method);
        int Stores(MethodDefinition method, string name) => method.Body.Instructions.Count(instruction =>
            instruction.OpCode == OpCodes.Stfld && instruction.Operand is FieldReference field && field.Name == name);
        bool Calls(MethodDefinition method, string type, string name) => method.Body.Instructions.Any(instruction =>
            instruction.Operand is MethodReference target && target.DeclaringType.Name == type && target.Name == name);
        var tile = Type("LevelGenerator").NestedTypes.Single(type => type.Name.StartsWith("<TileGeneration>")).Methods.Single(method => method.Name == "MoveNext");
        var value = Type("ValuableDirector").NestedTypes.Single(type => type.Name.StartsWith("<SetupHost>")).Methods.Single(method => method.Name == "MoveNext");
        var threats = Method("EnemyDirector", "AmountSetup");
        Need(Stores(tile, "ModuleAmount") == 3 && Stores(tile, "LevelWidth") == 2 && Stores(tile, "LevelHeight") == 2 &&
            Stores(value, "totalMaxValue") == 3 &&
            new[] { "tiny", "small", "medium", "big", "wide", "tall", "veryTall" }.All(size => Stores(value, size + "MaxAmount") == 5) &&
            Enumerable.Range(1, 3).All(tier => Stores(threats, $"amountCurve{tier}Value") == 2),
            "Stock sizing, loot categories or enemy pick bindings changed.");
        var clearEnemyList = threats.Body.Instructions.Single(instruction => instruction.Operand is MethodReference { Name: "Clear" } &&
            instruction.Previous.Operand is FieldReference { Name: "enemyListCurrent" });
        var merge = clearEnemyList.Previous.Previous;
        var pick = threats.Body.Instructions.Where(instruction => instruction.Operand is MethodReference { Name: "PickEnemies" }).ToArray();
        Need(merge.OpCode == OpCodes.Ldarg_0 && threats.Body.Instructions.Any(instruction => ReferenceEquals(instruction.Operand, merge)) &&
            threats.Body.Instructions.Where(instruction => instruction.OpCode == OpCodes.Stfld &&
                instruction.Operand is FieldReference field && field.Name.StartsWith("amountCurve"))
                .All(instruction => instruction.Offset < merge.Offset) &&
            pick.Length == 3 && pick.All(instruction => instruction.Offset > merge.Offset),
            "The balance point must run after both native slot calculations and before all three stock pick loops.");
        var dollars = Type("ValuableDirector").Methods.Single(method => method.HasBody && method.Body.Instructions.Any(instruction =>
            instruction.OpCode == OpCodes.Ldc_R4 && instruction.Operand is float factor && factor == 0.001f) &&
            method.Body.Instructions.Any(instruction => instruction.Operand is FieldReference field && field.Name == "totalMaxValue"));
        Need(Calls(dollars, "ValuableObject", "DollarValueSetLogic") &&
            Calls(Method("PunManager", "ItemSpawnApply"), "PhotonNetwork", "InstantiateRoomObject") &&
            Calls(Method("StatsManager", "PlayerInventoryUpdate"), "Object", "GetHashCode") &&
            Calls(Method("ItemBattery", "SaveBatteryCharge"), "StatsManager", "ItemUpdateStatBattery") &&
            Calls(Method("ItemEquippable", "RPC_UpdateItemState"), "StatsManager", "PlayerInventoryUpdate") &&
            Calls(Method("ItemEquippable", "OnDestroy"), "InventorySpot", "UnequipItem") &&
            Calls(Method("PhysGrabObject", "DestroyPhysGrabObject"), "PhotonNetwork", "Destroy"),
            "The stock thousands conversion or installed room gear and save bindings changed.");
    }

    private static void Need(bool condition, string error)
    {
        if (!condition)
            throw new InvalidOperationException(error);
    }
}
