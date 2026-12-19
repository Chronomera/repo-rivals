using Mono.Cecil;
using Mono.Cecil.Cil;
using Rivals.Plugin;
using Rivals.Rules;

internal static class TestReleaseChecks
{
    public static void RunDirectories()
    {
        var fixture = Path.Combine(Path.GetTempPath(), "rivals-test-profile-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(fixture);
            var ordinary = Path.Combine(fixture, "REPO");
            var regular = Path.Combine(ordinary, "saves", "Campaign", "Campaign.es3");
            Directory.CreateDirectory(Path.GetDirectoryName(regular)!);
            File.WriteAllText(regular, "regular run");
            var first = Path.Combine(fixture, "Profile A", "BepInEx");
            var second = Path.Combine(fixture, "Profile B", "BepInEx");
            var isolated = TestRunDirectory.Prepare(first, ordinary);
            var other = TestRunDirectory.Prepare(second, ordinary);
            var isolatedSaves = Path.Combine(isolated, "saves");
            Need(!Directory.EnumerateFileSystemEntries(isolatedSaves).Any() && other != isolated,
                "A first launch must have an empty run list separate from the normal game and other mod profiles.");
            var testSave = Path.Combine(isolatedSaves, "Campaign", "Campaign.es3");
            Directory.CreateDirectory(Path.GetDirectoryName(testSave)!);
            File.WriteAllText(testSave, "test run");
            Need(TestRunDirectory.Prepare(first, ordinary) == isolated && File.ReadAllText(testSave) == "test run" &&
                File.ReadAllText(regular) == "regular run" && !File.Exists(Path.Combine(ordinary, "RivalsDisposable.fixture")),
                "Restarting the same mod profile must preserve its test run without copying or marking the ordinary save.");
            try
            {
                TestRunDirectory.Prepare(Path.Combine(ordinary, "NestedProfile"), ordinary);
                throw new InvalidOperationException("A test save path under the normal game data was accepted.");
            }
            catch (IOException)
            {
                Need(!Directory.Exists(Path.Combine(ordinary, "NestedProfile")),
                    "A rejected overlapping profile must not modify the normal data directory.");
            }
        }
        finally
        {
            if (Directory.Exists(fixture))
                Directory.Delete(fixture, recursive: true);
        }
    }

    public static void PinnedRunPathsAndDefaults(string managed, string plugin)
    {
        using var game = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Assembly-CSharp.dll"));
        using var mod = AssemblyDefinition.ReadAssembly(plugin);
        var methods = game.MainModule.GetTypes().SelectMany(type => type.Methods).Where(method => method.HasBody).ToArray();
        var saveRoutes = methods.Where(method => method.Body.Instructions.Any(i =>
            i.Operand is string path && path.StartsWith("/saves", StringComparison.Ordinal)) &&
            method.Body.Instructions.Any(ReadsPersistentRoot)).ToHashSet();
        foreach (var (target, calls) in ProbeTargets.RunSaveRoots)
        {
            var method = methods.Single(method => method.DeclaringType.FullName.Replace('/', '+') == target.Type &&
                method.Name == target.Method &&
                method.Parameters.Select(parameter => Signature(parameter.ParameterType)).SequenceEqual(target.Parameters));
            Need(saveRoutes.Remove(method) && method.Body.Instructions.Count(ReadsPersistentRoot) == calls,
                $"Run save hook drifted or does not exclusively own a stock run path ({target.Type}.{target.Method}).");
        }
        Need(saveRoutes.Count == 0, "At least one stock run save path could still point into the normal save folder.");

        var awake = mod.MainModule.GetType("Rivals.Plugin.RivalsPlugin").Methods.Single(method => method.Name == "Awake");
        var scope = mod.MainModule.GetType("Rivals.Plugin.StockRunSaveScope").Methods.Single(method => method.Name == "Install");
        var read = mod.MainModule.GetType("Rivals.Plugin.NativeOriginSaves").Methods.Single(method => method.Name == "SafePath");
        Need(DefaultInt(awake, "UseIsolatedTestSaves") == 1 && DefaultInt(awake, "EnableDebugMenu") == 0 &&
            DefaultInt(awake, "PreGameQueueTimeoutSeconds") == 60 && DefaultInt(awake, "QueueTimeoutSeconds") == 10 &&
            DefaultInt(awake, "EncounterChancePercent") == 100 &&
            awake.Body.Instructions.Any(i => i.Operand is MethodReference
                { Name: "Install", DeclaringType.FullName: "Rivals.Plugin.StockRunSaveScope" }) &&
            scope.Body.Instructions.Any(i => i.Operand is MethodReference { Name: "Patch", DeclaringType.FullName: "HarmonyLib.Harmony" }) &&
            scope.Body.Instructions.Any(i => i.Operand is MethodReference { Name: "UnpatchSelf" }) &&
            read.Body.Instructions.Any(i => i.Operand is MethodReference { Name: "get_ActiveRoot" }),
            "Fresh installs must launch the isolated profile with the advertised defaults and use that root for save verification.");
    }

    private static bool ReadsPersistentRoot(Instruction instruction) => instruction.Operand is MethodReference
        { Name: "get_persistentDataPath", DeclaringType.FullName: "UnityEngine.Application" };

    private static string Signature(TypeReference type) => type is GenericInstanceType generic
        ? generic.ElementType.FullName + "[" + string.Join(",", generic.GenericArguments.Select(Signature)) + "]" : type.FullName;

    private static int? DefaultInt(MethodDefinition awake, string key) =>
        awake.Body.Instructions.Single(instruction => instruction.Operand is string text && text == key).Next switch
        {
            { OpCode.Code: Code.Ldc_I4_0 } => 0,
            { OpCode.Code: Code.Ldc_I4_1 } => 1,
            { OpCode.Code: Code.Ldc_I4_S, Operand: sbyte value } => value,
            { OpCode.Code: Code.Ldc_I4, Operand: int value } => value,
            _ => null
        };

    private static void Need(bool condition, string error)
    {
        if (!condition) throw new InvalidOperationException(error);
    }
}
