using BepInEx.Configuration;
using UnityEngine;

namespace Rivals.Plugin;

internal sealed class RivalsHotkeys(ConfigFile config)
{
    private readonly ConfigEntry<KeyCode> multiplayer = config.Bind("Hotkeys", "Multiplayer", KeyCode.F7,
        "Open Rivals multiplayer or select live mode when debug mode is enabled. Use None to disable the shortcut.");
    private readonly ConfigEntry<KeyCode> soloDebug = config.Bind("Hotkeys", "SoloDebug", KeyCode.F8,
        "Open or close solo debug when EnableDebugMenu is enabled. Use None to disable the shortcut.");
    private readonly ConfigEntry<KeyCode> surrenderVote = config.Bind("Hotkeys", "SurrenderVote", KeyCode.F9,
        "Open or close the surrender vote when your crew is eligible. Use None to disable the shortcut.");

    internal KeyCode Multiplayer => multiplayer.Value;
    internal KeyCode SoloDebug => soloDebug.Value;
    internal KeyCode SurrenderVote => surrenderVote.Value;

    internal static Event? Released(KeyCode hotkey) =>
        hotkey != KeyCode.None && Event.current is { type: EventType.KeyUp } key && key.keyCode == hotkey ? key : null;

    internal static string Caption(string label, KeyCode hotkey) => hotkey == KeyCode.None ? label : $"{label} ({hotkey})";
}
