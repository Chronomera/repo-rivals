using Mono.Cecil;
using Mono.Cecil.Cil;
using Rivals.Plugin;
using Rivals.Rules;

internal static class SyntheticRivalChecks
{
    public static void Stages()
    {
        Need(SyntheticRivalStages.Parse("10")?.SequenceEqual([10]) == true &&
            SyntheticRivalStages.Parse("1, 10")?.SequenceEqual([1, 10]) == true &&
            SyntheticRivalStages.Parse("10,10")?.Length == 2 &&
            new[] { "0", "1,-1", "1,", "1,2,3", "test" }.All(value => SyntheticRivalStages.Parse(value) is null),
            "Stage selection must accept one or two positive stage numbers.");
        Need(SyntheticRivalStages.StockModules(20, 1) == 5 && SyntheticRivalStages.StockModules(20, 10) == 10 &&
            SyntheticRivalStages.StockModules(20, 11) == 11 && SyntheticRivalStages.StockModules(20, int.MaxValue) == 15 &&
            SyntheticRivalStages.StockModules(4, 10) == 4,
            "Synthetic rooms must follow the stock mission-size thresholds.");
        Need(SyntheticRivalStages.StockDifficulty(1) == (1, 0f) && SyntheticRivalStages.StockDifficulty(10) == (1, 1f) &&
            SyntheticRivalStages.StockDifficulty(11) == (2, 0.1f) && SyntheticRivalStages.StockDifficulty(120) == (2, 1f),
            "A synthetic crew must evaluate the same difficulty curve as its one-based stock stage.");
        Need(new[] { 5, 6, 8, 10, 15 }.Select(SyntheticRivalStages.StockExtractionPoints).SequenceEqual([1, 2, 3, 4, 5]),
            "Each simulated crew must request its native stage's extraction count.");
        Need(SyntheticRivalStages.ReserveExtractors(3, 1, [1, 1]).SequenceEqual([(1, 0), (2, 1)]) &&
            SyntheticRivalStages.ReserveExtractors(1, 1, [1, 1]).Count() == 0 &&
            SyntheticRivalStages.ReserveExtractors(2, 1, [1, 1]).SequenceEqual([(1, 0)]),
            "Three stage-one crews require three exclusive pads, and a short map must preserve the local pad.");
    }

    public static void NextMission()
    {
        var starting = new SyntheticRivalOptions(10, null, true, true, true, true, true, false);
        var next = starting with { FirstStage = 1, SecondStage = 15, AddLoot = false, AddExtracts = true };
        var settings = new SyntheticRivalMissionSettings(starting);
        Need(settings.Begin(11) && settings.Current == starting, "The first mission did not capture its settings.");
        settings.Next = next;
        Need(!settings.Begin(11) && settings.Current == starting && settings.Next == next,
            "Applying an edit modified a mission that was already generating.");
        Need(settings.Begin(12) && settings.Current == next && settings.Current.Stages.SequenceEqual([1, 15]),
            "The next mission did not receive the new crew count, stages and reactions together.");
    }

    public static void MixedStageExtractors()
    {
        var counts = new[] { 1, 10, 10 }.Select(stage =>
            SyntheticRivalStages.StockExtractionPoints(SyntheticRivalStages.StockModules(20, stage))).ToArray();
        // Two rival opening pads are already reserved. The ordinary candidates include the local opening.
        var later = SyntheticRivalStages.ReserveExtractors(9, counts[0], counts.Skip(1).Select(count => count - 1).ToArray()).ToArray();
        Need(counts.SequenceEqual([1, 4, 4]) && later.Select(pad => pad.Point).SequenceEqual(Enumerable.Range(1, 6)) &&
            later.Count(pad => pad.Crew == 0) == 3 && later.Count(pad => pad.Crew == 1) == 3,
            "Each stage-ten crew needs one opening and three later pads. Two spare candidates must stay outside both rival assignments.");
    }

    public static void ModeSwitch()
    {
        var mode = new TestModeSelection(debugMenuEnabled: true);
        Need(mode.Request(RivalsTestMode.Solo, pairing: false) && mode.Ready(staging: true, pairing: false) == RivalsTestMode.Solo,
            "A fresh disposable profile must be able to open F8 from staging.");
        mode.Applied(RivalsTestMode.Solo);
        Need(mode.Request(RivalsTestMode.Live, pairing: false) && mode.Ready(staging: false, pairing: false) is null &&
            mode.Current == RivalsTestMode.Solo, "A mission and its in-flight generation must keep solo rules until staging.");
        Need(mode.Ready(staging: true, pairing: true) is null && mode.Ready(staging: true, pairing: false) == RivalsTestMode.Live,
            "A pending change must wait for both a safe scene and the end of a pairing.");
        mode.Applied(RivalsTestMode.Live);
        Need(!mode.Request(RivalsTestMode.Solo, pairing: true) && mode.Pending is null && mode.Current == RivalsTestMode.Live,
            "A reverse switch during a code or transfer must leave the active mode intact without queuing a surprise switch.");
        Need(mode.Request(RivalsTestMode.Solo, pairing: false) && mode.Ready(staging: true, pairing: false) == RivalsTestMode.Solo,
            "F8 must be selectable after live pairing ends.");
        Need(mode.Request(RivalsTestMode.Live, pairing: false) && mode.Pending is null,
            "Reopening the current mode must cancel a deferred change.");
        mode.Request(RivalsTestMode.Solo, pairing: false);
        mode.Applied(RivalsTestMode.Solo);
        Need(mode.Current == RivalsTestMode.Solo && mode.Pending is null, "The return to solo must consume the pending change.");
    }

    public static void DebugOptIn()
    {
        var player = new TestModeSelection(debugMenuEnabled: false);
        foreach (var (solo, live) in new[] { (false, false), (true, false), (false, true), (true, true) })
            Need(player.StartupMode(solo, live) == RivalsTestMode.Live,
                "A disabled debug menu must ignore saved solo preferences and keep F7 available.");
        player.Applied(player.StartupMode(preferSolo: true, preferLive: false));
        Need(!player.Request(RivalsTestMode.Solo, pairing: false) && player.Pending is null && player.Current == RivalsTestMode.Live,
            "The hotkey or a stale solo request must not queue debug mode on a default profile.");
        var tester = new TestModeSelection(debugMenuEnabled: true);
        Need(tester.StartupMode(preferSolo: true, preferLive: false) == RivalsTestMode.Solo &&
            tester.StartupMode(preferSolo: false, preferLive: true) == RivalsTestMode.Live &&
            tester.StartupMode(preferSolo: false, preferLive: false) == RivalsTestMode.Off,
            "Opting in must restore the tester's saved preference and allow the mode selector from a fresh profile.");
    }

    public static void NativeBindings(string managed, string plugin)
    {
        using var game = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Assembly-CSharp.dll"));
        using var mod = AssemblyDefinition.ReadAssembly(plugin);
        var tile = game.MainModule.GetType("LevelGenerator").NestedTypes.Single(type => type.Name.StartsWith("<TileGeneration>"))
            .Methods.Single(method => method.Name == "MoveNext");
        static bool Loads(Instruction instruction, string name) => instruction.OpCode == OpCodes.Ldfld &&
            instruction.Operand is FieldReference field && field.Name == name;
        var moduleLoop = tile.Body.Instructions.Single(instruction => Loads(instruction, "ModuleAmount") && instruction.Next.OpCode == OpCodes.Stloc_S);
        var stockExtraction = tile.Body.Instructions.Last(instruction => instruction.OpCode == OpCodes.Stfld &&
            instruction.Operand is FieldReference { Name: "ExtractionAmount" } && instruction.Offset < moduleLoop.Offset);
        Need(stockExtraction.Offset < moduleLoop.Offset &&
            game.MainModule.GetType("RoundDirector").Methods.Any(method => method.Name == "StartRoundLogic" &&
                method.Parameters.Count == 1 && method.Parameters[0].ParameterType.FullName == "System.Int32"),
            "The game must calculate the local extraction count before the synthetic room loop and expose the solo quota hook.");

        var valuable = game.MainModule.GetType("ValuableDirector");
        var enemies = game.MainModule.GetType("EnemyDirector");
        var loot = new[] { "totalMaxValueCurve", "tinyMaxAmountCurve", "smallMaxAmountCurve", "mediumMaxAmountCurve",
            "bigMaxAmountCurve", "wideMaxAmountCurve", "tallMaxAmountCurve", "veryTallMaxAmountCurve" };
        Need(loot.All(prefix => HasCurves(valuable, prefix)) && Enumerable.Range(1, 3).All(tier => HasCurves(enemies, $"amountCurve{tier}_")),
            "The native stage curve fields must exist for all synthetic loot and threat budgets.");
        var synthetic = mod.MainModule.GetType("Rivals.Plugin.SyntheticRivalTest");
        var scope = synthetic.Methods.Single(method => method.Name == "get_SoloContext");
        Need(scope.Body.Instructions.Any(instruction => instruction.Operand is MethodReference { Name: "Multiplayer", DeclaringType.Name: "GameManager" }) &&
            scope.Body.Instructions.Any(instruction => instruction.Operand is MethodReference { Name: "get_IsOffline" }),
            "The synthetic effect must be scoped to a local game without a live room.");
        var growthStart = tile.Body.Instructions[tile.Body.Instructions.IndexOf(moduleLoop) + 11];
        var deadEndAdd = tile.Body.Instructions.Single(instruction => instruction.OpCode == OpCodes.Callvirt &&
            instruction.Operand is MethodReference { Name: "Add" } &&
            tile.Body.Instructions[tile.Body.Instructions.IndexOf(instruction) - 6].Operand is FieldReference field &&
            field.Name.Contains("possibleExtractionTiles"));
        var spawnModule = game.MainModule.GetType("LevelGenerator").Methods.Single(method => method.Name == "SpawnModule");
        var moduleConnection = game.MainModule.GetType("Module").Methods.Single(method => method.Name == "ModuleConnectionSet");
        Need(growthStart.OpCode == OpCodes.Ldc_I4_0 && growthStart.Next.OpCode == OpCodes.Stloc_S &&
            tile.Body.Instructions.Count(instruction => instruction.Offset > deadEndAdd.Offset && Loads(instruction, "active")) == 4 &&
            spawnModule.Body.Instructions.Any(instruction => instruction.Operand is MethodReference { Name: "ModuleConnectionSet" }) &&
            moduleConnection.Parameters[1].Name == "_bottom" &&
            game.MainModule.GetType("RoundDirector").Fields.Any(field => field.Name == "extractionPointList" &&
                field.FieldType.FullName == "System.Collections.Generic.List`1<UnityEngine.GameObject>"),
            "Reserved truck bays must steer room growth, dead ends, large rooms and the native bottom connection.");

        var level = game.MainModule.GetType("LevelGenerator");
        var nativeStart = level.NestedTypes.Single(type => type.Name.StartsWith("<StartRoomGeneration>"));
        var startup = nativeStart.Methods.Single(method => method.Name == "MoveNext").Body.Instructions;
        var stockPool = game.MainModule.GetType("MultiplayerPool");
        var roomAdapter = mod.MainModule.GetType("Rivals.Plugin.StockRivalStartRoom");
        Need(nativeStart.Fields.Any(field => field.Name.Contains("startRooms")) &&
            startup.Any(instruction => Loads(instruction, "StartRooms")) &&
            startup.Any(instruction => instruction.Operand is MethodReference { Name: "Shuffle" }) &&
            startup.Any(instruction => instruction.Operand is MethodReference { Name: "InstantiateRoomObject" }) &&
            stockPool.Interfaces.Any(value => value.InterfaceType.Name == "IPunPrefabPool") &&
            roomAdapter.Methods.Any(method => method.Name == "Prepare" && method.Body.Instructions.Any(instruction =>
                instruction.Operand is MethodReference { Name: "ConfigureRivalDoor" })),
            "Rival entries must use the stock regional room selection, room-object path and native door pose.");

        var truckGeometry = mod.MainModule.GetType("Rivals.Plugin.StockCrewTruckGeometry");
        Need(spawnModule.Body.Instructions.Any(instruction => Loads(instruction, "first")) &&
            tile.Body.Instructions.Any(instruction => instruction.OpCode == OpCodes.Ldc_I4_M1 && instruction.Next.Operand is
                FieldReference { Name: "y", DeclaringType.Name: "Tile" }) &&
            mod.MainModule.GetType("Rivals.Plugin.StockExtractionHooks").Methods.Any(method => method.Name == "KeepNativeRoomEntranceOpen") &&
            truckGeometry.Methods.Any(method => method.Name == "ConnectionIssue") &&
            truckGeometry.Methods.Single(method => method.Name == "HasConnectedPath").Body.Instructions.Count(instruction =>
                instruction.Operand is MethodReference { Name: "CalculatePath", DeclaringType.Name: "NavMesh" }) == 2 &&
            synthetic.Methods.Any(method => method.Name == "VerifyRoutesBeforeSoloSpawn"),
            "A native opening behind row zero needs its first floor module, an open south boundary and verified seams before spawn.");
    }

    public static void EditorInputBindings(string managed, string plugin)
    {
        using var game = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Assembly-CSharp.dll"));
        using var mod = AssemblyDefinition.ReadAssembly(plugin);
        MethodDefinition GameMethod(string type, string method) => game.MainModule.GetType(type).Methods.Single(value => value.Name == method);
        static int Calls(MethodDefinition method, string type, string name) => method.Body.Instructions.Count(instruction =>
            instruction.Operand is MethodReference reference && reference.DeclaringType.Name == type && reference.Name == name);

        Need(Calls(GameMethod("MenuManager", "StateOpen"), "SemiFunc", "CursorUnlock") == 1 &&
            Calls(GameMethod("MenuTextInput", "Update"), "MenuManager", "TextInputActive") > 0 &&
            Calls(GameMethod("MenuTextInput", "Update"), "GamepadTextInput", "Show") > 0 &&
            GameMethod("MenuPagePopUpTextInput", "Awake").Body.Instructions.Any(i =>
                i.OpCode == OpCodes.Stsfld && i.Operand is FieldReference { Name: "instance" }) &&
            Calls(GameMethod("MenuPagePopUpTextInput", "ButtonEventConfirm"), "MenuManager", "PageReactivatePageUnderThisPage") == 1,
            "The stock pages must own cursor, keyboard, controller input and restoration.");

        MethodDefinition ModMethod(string type, string method) => mod.MainModule.GetType("Rivals.Plugin." + type)
            .Methods.Single(value => value.Name == method);
        Need(Calls(ModMethod("SyntheticRivalTest", "OpenPanel"), "SyntheticRivalMenu", "Open") == 1 &&
            Calls(ModMethod("SyntheticRivalMenu", "Open"), "RivalsLobbyMenu", "OpenDialog") == 1 &&
            Calls(ModMethod("SyntheticRivalMenu", "Open"), "RivalsLobbyMenu", "CloneButton") == 1 &&
            Calls(ModMethod("SyntheticRivalMenu", "OpenStages"), "MenuManager", "PagePopUpTextInput") == 1 &&
            ModMethod("SyntheticRivalMenu", "OpenStages").Body.Instructions.Any(i =>
                i.Operand is FieldReference { DeclaringType.Name: "MenuPagePopUpTextInput", Name: "instance" }) &&
            Calls(ModMethod("SyntheticRivalMenu", "SetStages"), "SyntheticRivalStages", "Parse") == 1 &&
            Calls(ModMethod("SyntheticRivalMenu", "Close"), "RivalsLobbyMenu", "ClosePage") == 2 &&
            Calls(ModMethod("RivalsDebugModeMenu", "Open"), "RivalsLobbyMenu", "OpenDialog") == 1 &&
            Calls(ModMethod("SyntheticRivalTest", "OnActiveSceneChanged"), "SyntheticRivalTest", "CloseEditor") == 1 &&
            Calls(ModMethod("RivalsPlugin", "OnDisable"), "SyntheticRivalTest", "CloseEditor") == 1,
            "Solo settings, stage entry and mode selection must use native pages and close on scene change or teardown.");

        Need(mod.MainModule.GetTypeReferences().All(type => type.FullName is not ("UnityEngine.GUI" or "UnityEngine.GUILayout")) &&
            ModMethod("MissionDepartureHud", "AddText").Body.Instructions.Any(i =>
                i.Operand is MethodReference { Name: "set_fontSharedMaterial" }),
            "Rivals menu controls must use native pages, with HUD notices using the stock text material.");
    }

    public static void ExtractorPresentationAndEnemies(string managed, string plugin)
    {
        using var game = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Assembly-CSharp.dll"));
        using var mod = AssemblyDefinition.ReadAssembly(plugin);
        MethodDefinition Game(string type, string method) => game.MainModule.GetType(type).Methods.Single(value => value.Name == method);
        MethodDefinition Mod(string type, string method) => mod.MainModule.GetType("Rivals.Plugin." + type).Methods.Single(value => value.Name == method);
        static bool Uses(MethodDefinition method, string name) => method.Body.Instructions.Any(instruction =>
            instruction.Operand is MemberReference member && member.Name == name);

        Need(Uses(Game("ExtractionPoint", "StateIdle"), "cachedLocalizedExtractionReady") &&
            Uses(Game("ExtractionPoint", "TubeScreenTextChange"), "tubeScreenText") &&
            Uses(Mod("StockCrewExtraction", "HideStockDisplays"), "TubeScreen") &&
            Uses(Mod("StockCrewExtraction", "MarkSyntheticRivalPad"), "AddRivalMarker") &&
            Uses(Mod("StockCrewExtraction", "Tick"), "AddRivalMarker") &&
            Uses(Mod("StockCrewExtraction", "DisableUnassignedPad"), "SilenceNonLocalControls") &&
            !Uses(Mod("StockCrewExtraction", "DisableUnassignedPad"), "AddRivalMarker") &&
            Uses(Mod("RivalOwnershipMarker", "LateUpdate"), "CanSee"),
            "Both paths must mark assigned rival pads, suppress native Ready, and leave spare pads without a rival warning.");

        var roaming = Game("EnemyStateRoaming", "PickPath");
        var chase = Game("EnemyStateChase", "Update");
        Need(Uses(roaming, "LevelPathPoints") && Uses(roaming, "LevelPointGetFurthestFromPlayer") &&
            Uses(Game("SemiFunc", "LevelPointGetFurthestFromPlayer"), "Truck") &&
            Uses(chase, "TargetPlayerAvatar") && Uses(chase, "SetDestination") &&
            new[] { roaming, chase }.All(method => !Uses(method, "Extraction") && !Uses(method, "inExtractionPoint")),
            "Native path selection and pursuit must remain distinct and independent of the extractor's state.");
        var enemySetup = game.MainModule.GetType("LevelGenerator").NestedTypes.Single(type => type.Name.StartsWith("<EnemySetup>"))
            .Methods.Single(method => method.Name == "MoveNext");
        Need(Game("LevelPoint", "Start").Body.Instructions.Count(instruction => instruction.OpCode == OpCodes.Stfld &&
                  instruction.Operand is FieldReference { Name: "LevelPathTruck" }) == 1 &&
            enemySetup.Body.Instructions.Count(instruction => instruction.Operand is GenericInstanceMethod { Name: "FindObjectsByType" } method &&
                method.GenericArguments.Single().Name == "RoomVolume") == 1 && Uses(enemySetup, "Truck") &&
            Game("EnemyDirector", "Update").Body.Instructions.Count(instruction => instruction.OpCode == OpCodes.Ldfld &&
                instruction.Operand is FieldReference { Name: "allExtractionPointsCompleted" }) == 2,
            "Both primary truck references and the round-wide final enemy pressure must match the game's stock hooks.");
    }

    public static void ModeBindings(string managed, string plugin)
    {
        using var game = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Assembly-CSharp.dll"));
        using var mod = AssemblyDefinition.ReadAssembly(plugin);
        MethodDefinition Mod(string type, string method) => mod.MainModule.GetType("Rivals.Plugin." + type).Methods.Single(value => value.Name == method);
        static bool Uses(MethodDefinition method, string name) => method.Body.Instructions.Any(instruction =>
            instruction.Operand is MemberReference member && member.Name == name);
        var run = game.MainModule.GetType("RunManager");
        Need(run.Properties.Any(property => property.Name == "SceneHandoffActive") &&
            run.Fields.Any(field => field.Name == "sessionLeaveState") && run.Fields.Any(field => field.Name == "waitToChangeScene") &&
            Uses(Mod("StockMissionBootstrap", "InModeSwitchStaging"), "Generated") && Uses(Mod("RivalsPlugin", "ApplyPendingMode"), "InModeSwitchStaging"),
            "Switching requires a loaded stock staging boundary with no native transition in progress.");
        Need(Uses(Mod("InternetFixtureLaunch", "OnSceneChanged"), "ClosePanel") &&
            Uses(Mod("InternetFixtureLaunch", "ClosePanel"), "Close") &&
            Uses(Mod("InternetFixtureLaunch", "OpenRelay"), "Open") && Uses(Mod("InternetFixtureLaunch", "Start"), "canSelectInternet") &&
            !Uses(Mod("InternetFixtureLaunch", "OpenPanel"), "Start") && !Uses(Mod("RivalsPlugin", "OpenModePanel"), "Start"),
            "Opening either mode must preserve scene teardown and leave relay consent to the explicit Host or Join request.");
    }

    public static void DebugAndLiveMenuBindings(string managed, string plugin)
    {
        using var game = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Assembly-CSharp.dll"));
        using var mod = AssemblyDefinition.ReadAssembly(plugin);
        MethodDefinition Mod(string type, string method) => mod.MainModule.GetType("Rivals.Plugin." + type).Methods.Single(value => value.Name == method);
        static bool Uses(MethodDefinition method, string name) => method.Body.Instructions.Any(instruction =>
            instruction.Operand is MemberReference member && member.Name == name);
        var awake = Mod("RivalsPlugin", "Awake");
        var gate = awake.Body.Instructions.Single(instruction => instruction.OpCode == OpCodes.Ldstr && (string)instruction.Operand == "EnableDebugMenu");
        Need(gate.Next.OpCode == OpCodes.Ldc_I4_0 && Uses(awake, "StartupMode") &&
            Uses(Mod("RivalsPlugin", "DrawTestMode"), "get_DebugMenuEnabled") && Uses(Mod("RivalsPlugin", "ApplyTestMode"), "Allows") &&
            Uses(Mod("RivalsPlugin", "OnGUI"), "internetLobby"),
            "The explicit setting must default off and gate debug UI and activation independently from the F7 panel.");
        var hotkeys = Mod("RivalsHotkeys", ".ctor");
        var configNames = hotkeys.Body.Instructions.Where(instruction => instruction.OpCode == OpCodes.Ldstr)
            .Select(instruction => (string)instruction.Operand).ToArray();
        var keyBindings = hotkeys.Body.Instructions.Select(instruction => instruction.Operand).OfType<GenericInstanceMethod>()
            .Count(call => call.Name == "Bind" && call.GenericArguments.Single().FullName == "UnityEngine.KeyCode");
        var draw = Mod("RivalsPlugin", "OnGUI");
        Need(Uses(awake, "Config") || Uses(awake, "get_Config"),
            "Hotkeys must use the plugin's BepInEx profile settings.");
        Need(keyBindings == 3 && new[] { "Hotkeys", "Multiplayer", "SoloDebug", "SurrenderVote" }.All(configNames.Contains) &&
            Uses(draw, "get_Multiplayer") && Uses(draw, "get_SoloDebug") && Uses(draw, "get_SurrenderVote") &&
            Uses(Mod("RivalsPlugin", "DrawTestMode"), "Released") && Uses(Mod("InternetFixtureLaunch", "Draw"), "Released") &&
            Uses(Mod("SyntheticRivalTest", "Draw"), "Released") && Uses(Mod("CrewSurrenderMenu", "Draw"), "Released"),
            "Each configured hotkey must reach its normal menu and mode selection.");
        var menu = game.MainModule.GetType("MenuManager");
        var stockSelect = game.MainModule.GetType("MenuButton").Methods.Single(method => method.Name == "OnSelect");
        Need(menu.Methods.Any(method => method.Name == "PageOpenOnTop") && menu.Methods.Any(method => method.Name == "PagePopUpTextInput") &&
            Uses(stockSelect, "get_onClick") && Uses(stockSelect, "Invoke") &&
            Uses(Mod("InternetFixtureLaunch", "AddLobbyEntry"), "AttachLobbyEntry") &&
            Uses(Mod("RivalsLobbyMenu", "AttachLobbyEntry"), "LobbyInvite") && Uses(Mod("RivalsLobbyMenu", "AttachLobbyEntry"), "get_IsOffline") &&
            Uses(Mod("RivalsLobbyMenu", "AttachLobbyEntry"), "CloneOption") &&
            Uses(Mod("RivalsLobbyMenu", "CloneOption"), "CloneButton") &&
            Uses(Mod("RivalsLobbyMenu", "OpenDialog"), "PageOpenOnTop") && Uses(Mod("RivalsLobbyMenu", "OpenJoin"), "OpenDialog") &&
            Uses(Mod("InternetFixtureLaunch", "WireJoinNavigation"), "WireJoinNavigation") &&
            Uses(Mod("RivalsLobbyMenu", "WireJoinNavigation"), "set_navigation") &&
            Uses(Mod("RivalsLobbyMenu", "BindButton"), "set_onClick") && Uses(Mod("RivalsLobbyMenu", "ClosePage"), "PageReactivatePageUnderThisPage") &&
            Uses(Mod("RivalsLobbyMenu", "PasteCode"), "get_systemCopyBuffer") && Uses(Mod("InternetFixtureLaunch", "CopyCode"), "set_systemCopyBuffer") &&
            !Uses(Mod("RivalsLobbyMenu", "Open"), "HostCode") && !Uses(Mod("RivalsLobbyMenu", "Open"), "TryJoinCode"),
            "Rivals must use native lobby entry, focus, copy and join controls without starting a pairing on open.");
        Need(game.MainModule.GetType("MenuPageLobby").Fields.Any(field => field.Name == "playerListTransform") &&
            Uses(Mod("RivalsLobbyMenu", "Refresh"), "AttachLobby") && Uses(Mod("RivalsLobbyMenu", "SplitAction"), "Revert") &&
            !Uses(Mod("RivalGroupsMenu", "AttachLobby"), "OpenDialog") &&
            Uses(Mod("RivalGroupsMenu", "AttachLobby"), "SetActive") && Uses(Mod("RivalGroupsMenu", "DetachLobby"), "SetActive") &&
            Uses(Mod("SplitRivalLobby", "Revert"), "set_MaxMembers") && Uses(Mod("SplitRivalLobby", "Revert"), "set_MaxPlayers"),
            "Split recruitment must replace the stock roster in the existing lobby, then restore the roster and room limits on conversion back.");
    }

    public static void JoinDialogLayout(string plugin)
    {
        using var mod = AssemblyDefinition.ReadAssembly(plugin);
        var menu = mod.MainModule.GetType("Rivals.Plugin.RivalsLobbyMenu");
        float Constant(string name) => (float)menu.Fields.Single(field => field.Name == name).Constant;
        MethodDefinition Method(string name) => menu.Methods.Single(method => method.Name == name);
        static bool Uses(MethodDefinition method, string name) => method.Body.Instructions.Any(instruction =>
            instruction.Operand is MemberReference member && member.Name == name);
        var rows = new[] { ("TitleY", "TitleHeight"), ("JoinHelpY", "JoinHelpHeight"), ("JoinFieldY", "JoinFieldHeight"), ("ActionsY", "ActionsHeight") }
            .Select(row => (Centre: Constant(row.Item1), Half: Constant(row.Item2) / 2f)).ToArray();
        var panel = Constant("JoinPanelHeight") / 2f;
        Need(rows.Zip(rows.Skip(1)).All(row => row.First.Centre - row.First.Half - (row.Second.Centre + row.Second.Half) >= 8f) &&
            rows.All(row => Math.Abs(row.Centre) + row.Half + 10f <= panel) && panel < 405f / 2f,
            "Title, help, input and actions need separate centred rows inside the stock 720 by 405 page.");
        Need(Uses(Method("Open"), "OpenDialog") && Uses(Method("OpenJoin"), "ClosePage") &&
            Uses(Method("OpenJoin"), "OpenDialog") && Uses(Method("OpenJoin"), "LayoutJoinDialog") &&
            !Uses(Method("OpenJoin"), "PagePopUpTextInput") && Uses(Method("ReturnFromJoin"), "Open") &&
            Uses(Method("Open"), "CompactHighlight") && Uses(Method("OpenJoin"), "CompactHighlight") &&
            Uses(Method("CompactHighlight"), "set_localScale") &&
            new[] { Constant("HighlightWidth"), Constant("HighlightHeight") }.All(scale => scale is >= 0.8f and < 1f),
            "Join must replace the chooser through the native dialog route. Scoped highlight scaling keeps the stock hit areas.");

        var launch = mod.MainModule.GetType("Rivals.Plugin.InternetFixtureLaunch");
        var cancel = launch.Methods.Single(method => method.Name == "CancelCode");
        var stop = launch.Methods.Single(method => method.Name == "Stop");
        var cancelRun = launch.Methods.Single(method => method.Name == "CancelPrivateRun");
        Need(Uses(cancel, "CancelPrivateRun") && Uses(cancelRun, "Stop") && Uses(stop, "ClearRelay") &&
            Uses(Method("ThirdAction"), "Refresh"),
            "Intentional cancel must clear the relay and return to the choices without a status message.");
    }

    public static void JoinConfirmationBindings(string managed, string plugin)
    {
        using var game = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Assembly-CSharp.dll"));
        using var mod = AssemblyDefinition.ReadAssembly(plugin);
        MethodDefinition Mod(string type, string name) => mod.MainModule.GetType("Rivals.Plugin." + type).Methods.Single(method => method.Name == name);
        static bool Uses(MethodDefinition method, string name) => method.Body.Instructions.Any(instruction =>
            instruction.Operand is MemberReference member && member.Name == name);
        var native = game.MainModule.GetType("MenuPagePopUpTextInput");
        var confirm = native.Methods.Single(method => method.Name == "ButtonEventConfirm");
        var reactivate = confirm.Body.Instructions.Single(instruction => instruction.Operand is MethodReference { Name: "PageReactivatePageUnderThisPage" });
        var invoke = confirm.Body.Instructions.Single(instruction => instruction.Operand is MethodReference { Name: "Invoke" });
        Need(reactivate.Offset < invoke.Offset && Uses(native.Methods.Single(method => method.Name == "Update"), "ButtonEventConfirm"),
            "Stock confirmation dismisses the input page before invoking callbacks and also runs from Enter.");

        var guard = Mod("RivalsLobbyMenu", "BeforeJoinConfirm");
        var attempt = Mod("InternetFixtureLaunch", "TryJoinCode");
        var start = Mod("InternetFixtureLaunch", "Start");
        var relay = Mod("InternetFixtureLaunch", "OpenRelay");
        Need(Mod("InternetFixtureLaunch", "Open").Body.Instructions.Any(instruction => instruction.Operand is "ButtonEventConfirm") &&
            Uses(Mod("InternetFixtureLaunch", "BeforeJoinConfirm"), "BeforeJoinConfirm") &&
            Uses(guard, "joinPage") && Uses(guard, "PageInteractable") && Uses(guard, "TryJoinCode") && Uses(guard, "joinHelp") && Uses(guard, "set_text") &&
            !Uses(guard, "SetValue") && !Uses(guard, "ClosePage") && !Uses(guard, "ReturnFromJoin") &&
            Uses(attempt, "Submit") && Uses(attempt, "Start") && Uses(start, "OpenRelay") && relay.Body.Instructions.Any(instruction =>
                instruction.OpCode == OpCodes.Ldarg_3 && instruction.Next.Operand is FieldReference { Name: "message" }),
            "Rivals must check the current input and render feedback before dismissal while retaining the field and native focus.");
        Need(Uses(Mod("InternetFixtureLaunch", "Poll"), "HostUnavailable") &&
            Mod("InternetFixtureLaunch", "Advance").Body.Instructions.Any(instruction => Equals(instruction.Operand, InternetJoinFeedback.Expired)),
            "Connection loss and explicit expiry must be reported independently of format validation.");
    }

    private static bool HasCurves(TypeDefinition type, string prefix) =>
        new[] { "1", "2" }.All(suffix => type.Fields.Any(field => field.Name == prefix + suffix && field.FieldType.FullName == "UnityEngine.AnimationCurve"));

    private static void Need(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
