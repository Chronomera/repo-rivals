using System;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace Rivals.Plugin;

/// <summary>
/// Opt-in classification for additional map-expansion content. Registration affects mandatory
/// generation funding checks only; it does not change extraction eligibility, quotas, or layout
/// fingerprints. The producer must register every supplementary module and valuable on each
/// peer before the corresponding budget check, including valuables moved out of their rooms.
/// </summary>
public static class SupplementaryGenerationCompatibility
{
    private static readonly ConditionalWeakTable<Component, object> Supplementary = new();

    public static int GetProtocol() => 1;

    public static bool Register(Component component)
    {
        if (!component || component is not (Module or ValuableObject))
            return false;
        Supplementary.GetValue(component, _ => new object());
        return true;
    }

    // Used for transactional rollback before destroying a failed placement.
    public static bool Unregister(Component component) =>
        component && Supplementary.Remove(component);

    internal static bool IsSupplementary(Component component) =>
        component && Supplementary.TryGetValue(component, out _);
}
