using System.Reflection;
using HarmonyLib;
using Rivals.Rules;
using UnityEngine;

namespace Rivals.Plugin;

internal static class StockRunSaveScope
{
    private static readonly Harmony Harmony = new(RivalsPlugin.Id + ".test-saves");
    private static readonly MethodInfo StockRoot = AccessTools.PropertyGetter(typeof(Application), nameof(Application.persistentDataPath));
    private static readonly MethodInfo IsolatedRoot = AccessTools.DeclaredMethod(typeof(StockRunSaveScope), nameof(RootForStockRuns));
    private static readonly FieldInfo RunReady = AccessTools.DeclaredField(typeof(StatsManager), "saveFileReady");
    private static Dictionary<MethodBase, int>? bindings;
    private static string? root;

    public static string? ActiveRoot => root;

    public static void Install(string modProfile)
    {
        if (root is not null)
            return;
        if (StatsManager.instance && RunReady.GetValue(StatsManager.instance) is true)
            throw new InvalidOperationException("A stock run is already open.");

        var targets = ProbeTargets.RunSaveRoots.ToDictionary(target => (MethodBase)GameMethods.Resolve(target.Method), target => target.Calls);
        var isolated = TestRunDirectory.Prepare(modProfile, Application.persistentDataPath);

        bindings = targets;
        try
        {
            var patch = new HarmonyMethod(typeof(StockRunSaveScope), nameof(RouteStockRoot)) { priority = Priority.Last };
            foreach (var method in targets.Keys)
                Harmony.Patch(method, transpiler: patch);
            // Keep this routing for the process lifetime, including Unity shutdown saves.
            root = isolated;
        }
        catch
        {
            Harmony.UnpatchSelf();
            bindings = null;
            throw;
        }
    }

    private static IEnumerable<CodeInstruction> RouteStockRoot(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        var code = instructions.ToList();
        var calls = code.Where(instruction => instruction.Calls(StockRoot)).ToArray();
        if (bindings is null || !bindings.TryGetValue(__originalMethod, out var count) || calls.Length != count)
            throw new InvalidOperationException($"Could not isolate the stock save path in {__originalMethod.Name}.");
        foreach (var call in calls)
            call.operand = IsolatedRoot;
        return code;
    }

    private static string RootForStockRuns() => root ?? throw new InvalidOperationException("Rivals test saves are not ready.");
}
