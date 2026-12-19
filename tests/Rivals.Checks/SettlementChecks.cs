using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Rivals.Rules;

internal static class SettlementChecks
{
    private const string Manifest = "settlements-verified.json";
    private const string RecoveryManifest = "recovery-verified.json";

    public static void ShopQuorum()
    {
        var owner = Guid.NewGuid();
        var companion = Guid.NewGuid();
        var unrelated = Guid.NewGuid();
        var room = new PrivateRoom(Guid.NewGuid(), Guid.NewGuid(), "fixture", 2);
        var payout = new CrewSettlement(room.Encounter, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 2, 3, 4500, 5500, 5, new string('9', 64));
        var shop = new OriginSceneQuorum(room, owner, payout, 10, [owner, companion]);
        var offer = shop.Packet(PrivateControlKind.ShopOffered, "Shop - Fixture");
        var ready = shop.Packet(PrivateControlKind.ShopReady);
        var travel = shop.Packet(PrivateControlKind.ShopTravel);
        var loaded = shop.Packet(PrivateControlKind.ShopLoaded);
        Check(!shop.MatchesRoster([owner, unrelated]) &&
            !shop.Accept(unrelated, ready) && !shop.Accept(companion, offer) && !shop.Accept(owner, offer with { Level = 11 }) &&
            !shop.Accept(owner, offer with { Room = Guid.NewGuid() }) && !shop.Accept(owner, offer with { Action = Guid.NewGuid() }) &&
            !shop.Accept(companion, loaded) && !shop.Accept(companion, travel),
            "A foreign room, cohort, payout or early load changed the shop barrier.");
        Check(shop.Accept(companion, ready) && shop.Accept(owner, offer) && !shop.CanSendTravel &&
            shop.Accept(owner, ready) && shop.CanSendTravel && !shop.CanRelease &&
            shop.Accept(owner, travel) && shop.Accept(owner, loaded) && !shop.CanRelease &&
            shop.Accept(companion, loaded) && shop.CanRelease,
            "The shop released before the returning roster had prepared and loaded.");
        Check(shop.Accept(owner, offer) && !shop.Accept(owner, offer with { Shop = "Different shop" }) && shop.Conflict && !shop.CanRelease,
            "A conflicting shop offer could replace an accepted transition.");
    }

    public static void SealPair(string order, FixtureFile a, FixtureFile b, bool recoveredOrigin = false)
    {
        var dir = System.IO.Path.GetDirectoryName(a.Path)!;
        var record = new VerifiedPair(order, a.Read(), a.Stamp()!.Value, b.Read(), b.Stamp()!.Value);
        File.WriteAllText(System.IO.Path.Combine(dir, recoveredOrigin ? RecoveryManifest : Manifest), JsonSerializer.Serialize(record));
    }

    public static void ReopenPair(string dir, bool reopenedOrigin)
    {
        var record = JsonSerializer.Deserialize<VerifiedPair>(
            File.ReadAllText(System.IO.Path.Combine(dir, reopenedOrigin ? RecoveryManifest : Manifest)))!;
        (NativeRunProgress Progress, RunSaveStamp? Stamp) Reopen(string file)
        {
            var path = System.IO.Path.Combine(dir, file);
            var progress = FixtureFile.Read(path);
            var stamp = RunSaveFile.ReadStable(path, () => FixtureFile.Read(path).Digest());
            return (progress, stamp);
        }
        var a = Reopen("native-shape-a.fixture");
        var b = Reopen("native-shape-b.fixture");
        Check(a.Progress == record.A && a.Stamp == record.ASeal && b.Progress == record.B && b.Stamp == record.BSeal,
            "Both crew files must reopen with their expected progress and byte seals.");
        if (!reopenedOrigin)
        {
            CheckReopenedLoadout("native-shape-a.fixture", 62, 44, 19, grenade: true);
            CheckReopenedLoadout("native-shape-b.fixture", 97, 0, 10, grenade: false);
            Console.WriteLine($"REOPENED LOADOUT {record.Order} both crews retained their own HP, inventory and charge");
        }
        var result = reopenedOrigin ? "RECOVERY" : "SETTLEMENT";
        Console.WriteLine($"REOPENED {result} {record.Order} A level {a.Progress.Level}, balance {a.Progress.Currency}, haul {a.Progress.Haul}");
        Console.WriteLine($"REOPENED {result} {record.Order} B level {b.Progress.Level}, balance {b.Progress.Currency}, haul {b.Progress.Haul}");

        void CheckReopenedLoadout(string file, int hostHealth, int allyHealth, int stolenTrackerCharge, bool grenade)
        {
            var saved = FixtureFile.ReadData(Path.Combine(dir, file));
            Check(saved["playerHealth"]["crew-member"] == hostHealth && saved["playerHealth"]["crew-companion"] == allyHealth &&
                saved["playerHealth"]["historical-absent"] == 25 && saved["playerUpgradeHealth"]["crew-member"] == 4 &&
                saved["itemStatBattery"]["Tracker/1"] == stolenTrackerCharge && saved["itemStatBattery"]["Tracker/2"] == 76 &&
                saved["item"].ContainsKey("Grenade/1") == grenade && saved["itemsPurchased"].ContainsKey("Grenade") == grenade &&
                saved["itemsPurchasedTotal"]["Grenade"] == 12 && !saved["playerInventorySpot1"].ContainsKey("crew-member") &&
                saved["playerInventorySpot1"]["historical-absent"] == FixtureFile.Hash("Tracker/1") &&
                saved["playerInventorySpot2"]["crew-member"] == FixtureFile.Hash("Tracker/2"),
                "Reopened health, charge, original item ownership or inventory differed from the expected settlement.");
        }
    }

    private sealed record VerifiedPair(string Order, NativeRunProgress A, RunSaveStamp ASeal, NativeRunProgress B, RunSaveStamp BSeal);

    public static void AtomicSave()
    {
        var dir = Directory.CreateDirectory(Path.Combine(TransferChecks.FixtureRoot, $"settlement-{Guid.NewGuid():N}")).FullName;
        var file = new FixtureFile(dir, "origin", new NativeRunProgress(4, 51, 108, 3, 0));
        var foreign = new FixtureFile(dir, "rival", new NativeRunProgress(9, 116, 243, 2, 0));
        var baseline = file.Stamp()!.Value;
        var rivalBaseline = foreign.Stamp();
        var outcome = new CrewSettlement(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1, 6,
            9000, 10300, 9, new string('A', 64));
        var expected = file.Baseline.Apply(outcome)!.Value;

        Check(foreign.Commit(baseline, outcome, expected) is null && foreign.Stamp() == rivalBaseline &&
            file.Commit(baseline, outcome, expected with { Currency = expected.Currency + 1 }) is null &&
            file.Stamp() == baseline && (file.Baseline with { Currency = int.MaxValue }).Apply(outcome) is null,
            "A foreign baseline, inconsistent payout or numeric overflow modified an origin.");

        Check(file.Commit(baseline, outcome, expected, (_, _) => throw new IOException("Interrupted staging.")) is null &&
            file.Stamp() == baseline, "An interruption during staging changed the original.");

        if (OperatingSystem.IsWindows())
        {
            using (var reader = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Check(file.Commit(baseline, outcome, expected) is null && file.Stamp() == baseline &&
                    File.Exists(file.Path + ".rivals-" + outcome.Attempt.ToString("N") + ".receipt"),
                    "An interrupted replacement lost its prepared receipt or altered the original.");
            }
        }

        var receipt = file.Commit(baseline, outcome, expected);
        Check(receipt is { Valid: true } && receipt != baseline && receipt == file.Stamp() && file.Read() == expected &&
            file.Commit(baseline, outcome, expected, (_, _) => throw new InvalidOperationException("Committed data was restaged.")) == receipt &&
            file.Commit(baseline, outcome with { Revision = outcome.Revision + 1 }, expected) is null &&
            file.UnrelatedDataPreserved() && foreign.Stamp() == rivalBaseline,
            "Reopening or replaying an interrupted settlement did not preserve exact once-only progression.");
        Check(file.Commit(baseline, outcome with { Attempt = Guid.NewGuid() }, expected) is null && file.Stamp() == receipt,
            "A different attempt wrote over a newer native save.");

        var concurrent = new FixtureFile(dir, "simultaneous", file.Baseline);
        var start = concurrent.Stamp()!.Value;
        RunSaveStamp? left = null;
        RunSaveStamp? right = null;
        Parallel.Invoke(
            () => left = concurrent.Commit(start, outcome, expected),
            () => right = concurrent.Commit(start, outcome with { Attempt = Guid.NewGuid() }, expected));
        Check(left.HasValue != right.HasValue && concurrent.Read() == expected,
            "Two simultaneous attempts advanced the same origin.");
    }

    public static void NativeBindings(string managed, string plugin)
    {
        using var installed = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Assembly-CSharp.dll"));
        using var codec = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Assembly-CSharp-firstpass.dll"));
        using var compiled = AssemblyDefinition.ReadAssembly(plugin);
        var game = installed.MainModule;
        MethodDefinition Method(string type, string name) => game.GetType(type).Methods.Single(method => method.Name == name);
        static bool String(MethodDefinition method, string value) => method.Body.Instructions.Any(instruction =>
            instruction.OpCode == OpCodes.Ldstr && Equals(instruction.Operand, value));
        static bool Calls(MethodDefinition method, string type, string name) => method.Body.Instructions.Any(instruction =>
            instruction.Operand is MethodReference called && called.Name == name && called.DeclaringType.Name == type);

        var native = compiled.MainModule.GetType("Rivals.Plugin.NativeOriginSaves");
        string Key(string field) => (string)native.Fields.Single(candidate => candidate.Name == field).Constant;
        Check(String(Method("StatsManager", "SaveFileGetRunStat"), Key("Dictionaries")) &&
            String(Method("StatsManager", "SaveFileGetRunStat"), Key("Run")) &&
            String(Method("StatsManager", "SaveFileGetRunLevel"), Key("LevelKey")) &&
            String(Method("StatsManager", "SaveFileGetRunCurrency"), Key("CurrencyKey")) &&
            String(Method("StatsManager", "SaveFileGetTotalHaul"), Key("HaulKey")) &&
            String(Method("StatsManager", "GetRunStatSaveLevel"), Key("SceneKey")) &&
            String(Method("StatsManager", "RunStartStats"), Key("LivesKey")),
            "The pinned native save dictionary or progression keys changed.");
        Check(Calls(Method("StatsManager", "SaveGame"), "ES3", "Save") &&
            Calls(Method("StatsManager", "LoadGame"), "ES3", "Load") &&
            Calls(Method("StatsManager", "LoadGame"), "StatsManager", "PlayersAddAll") &&
            Calls(Method("StatsManager", "LoadGame"), "StatsManager", "GetRunStatSaveLevel") &&
            Calls(Method("RunManager", "ChangeLevel"), "RunManager", "SetShopLevel") &&
            Calls(Method("RunManager", "ChangeLevel"), "SemiFunc", "StatSetSaveLevel"),
            "The pinned native codec, crew reload or shop transition changed.");
        Check(codec.MainModule.GetType("ES3").Methods.Any(method => method.Name == "Save" && method.HasGenericParameters &&
            method.Parameters.Select(parameter => parameter.ParameterType.Name).SequenceEqual(["String", "T", "ES3Settings"])) &&
            codec.MainModule.GetType("ES3Settings").Methods.Any(method => method.IsConstructor &&
                method.Parameters.Select(parameter => parameter.ParameterType.Name).SequenceEqual(["String", "EncryptionType", "String", "ES3Settings"])),
            "The pinned native ES3 write or encryption binding changed.");
    }

    internal sealed class FixtureFile
    {
        private readonly string preserved;
        public string Path { get; }
        public NativeRunProgress Baseline { get; }

        public FixtureFile(string folder, string label, NativeRunProgress baseline)
        {
            Path = System.IO.Path.Combine(folder, label + ".fixture");
            Baseline = baseline;
            var data = new Dictionary<string, Dictionary<string, int>>
            {
                ["runStats"] = new()
                {
                    ["level"] = baseline.Level, ["currency"] = baseline.Currency, ["totalHaul"] = baseline.Haul,
                    ["lives"] = baseline.Lives, ["save level"] = baseline.SaveLevel, ["chargingStationCharge"] = 17
                },
                ["playerHealth"] = new() { ["crew-member"] = 88, ["historical-absent"] = 25 },
                ["item"] = new() { ["Tracker/1"] = 0, ["Tracker/2"] = 0, ["Grenade/1"] = 1 },
                ["itemStatBattery"] = new() { ["Tracker/1"] = baseline.Level == 4 ? 23 : 39, ["Tracker/2"] = 78 },
                ["itemsPurchased"] = new() { ["Tracker"] = 2, ["Grenade"] = 1 },
                ["itemsPurchasedTotal"] = new() { ["Tracker"] = 9, ["Grenade"] = 12 },
                ["playerInventorySpot1"] = new() { ["historical-absent"] = Hash("Tracker/1"), ["crew-member"] = Hash("Tracker/2") },
                ["playerInventorySpot2"] = new(),
                ["playerInventorySpot3"] = new(),
                ["playerUpgradeHealth"] = new() { ["crew-member"] = 4 }
            };
            File.WriteAllText(Path, JsonSerializer.Serialize(data));
            preserved = Unrelated(Path);
        }

        public NativeRunProgress Read() => Read(Path);
        public RunSaveStamp? Stamp() => RunSaveFile.ReadStable(Path, () => Read().Digest());
        public bool UnrelatedDataPreserved() => preserved == Unrelated(Path);
        public Dictionary<string, Dictionary<string, int>> Loadout() => ReadData(Path);

        public RunSaveStamp? Commit(RunSaveStamp baseline, CrewSettlement outcome, NativeRunProgress expected,
            Action<string, NativeRunProgress>? writer = null) => RunSettlementFile.Commit(Path, baseline, outcome, expected,
                candidate => Read(candidate), writer ?? WriteProgress);

        public RunSaveStamp? CommitLoadout(RunSaveStamp baseline, CrewSettlement outcome, NativeRunProgress expected,
            CrewLoadoutChanges changes, IReadOnlyDictionary<Guid, string> members) =>
            Commit(baseline, outcome, expected, (candidate, progress) =>
            {
                var data = ReadData(candidate);
                if (!NativeLoadoutDictionaries.Apply(data, outcome, changes, members, Hash))
                    throw new InvalidDataException();
                WriteProgress(candidate, progress, data);
            });

        internal static NativeRunProgress Read(string path)
        {
            var run = ReadData(path)["runStats"];
            return new NativeRunProgress(run["level"], run["currency"], run["totalHaul"], run["lives"], run["save level"]);
        }

        private static void WriteProgress(string candidate, NativeRunProgress progress) =>
            WriteProgress(candidate, progress, ReadData(candidate));

        private static void WriteProgress(string candidate, NativeRunProgress progress, Dictionary<string, Dictionary<string, int>> data)
        {
            var run = data["runStats"];
            run["level"] = progress.Level;
            run["currency"] = progress.Currency;
            run["totalHaul"] = progress.Haul;
            run["save level"] = progress.SaveLevel;
            File.WriteAllText(candidate, JsonSerializer.Serialize(data));
        }

        private static string Unrelated(string path)
        {
            var data = ReadData(path);
            foreach (var key in new[] { "level", "currency", "totalHaul", "save level" })
                data["runStats"].Remove(key);
            data["playerHealth"].Remove("crew-member");
            data.Remove("item");
            data.Remove("itemStatBattery");
            data.Remove("itemsPurchased");
            foreach (var slot in Enumerable.Range(0, 3))
            {
                foreach (var member in data[NativeLoadoutDictionaries.InventorySlot(slot)].Keys.Where(key => key != "historical-absent").ToArray())
                    data[NativeLoadoutDictionaries.InventorySlot(slot)].Remove(member);
            }
            data["playerHealth"].Remove("crew-companion");
            return JsonSerializer.Serialize(data);
        }

        internal static Dictionary<string, Dictionary<string, int>> ReadData(string path) =>
            JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, int>>>(File.ReadAllText(path))!;

        internal static int Hash(string key) => key switch { "Tracker/1" => 123, "Tracker/2" => 456, "Grenade/1" => 789, _ => -1 };
    }

    private static void Check(bool result, string detail)
    {
        if (!result)
            throw new InvalidOperationException(detail);
    }
}
