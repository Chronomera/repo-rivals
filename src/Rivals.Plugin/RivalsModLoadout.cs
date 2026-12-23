using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using Rivals.Rules;

namespace Rivals.Plugin;

internal sealed class RivalsModLoadout(ManualLogSource log, RivalsLoadoutInventory inventory)
{
    private Task<RivalsLoadoutSnapshot?>? reading;

    internal Task<RivalsLoadoutSnapshot?> Read(bool refresh = false)
    {
        if (reading is null || refresh && reading.IsCompleted)
            reading = BeginRead();
        return reading;
    }

    private Task<RivalsLoadoutSnapshot?> BeginRead()
    {
        try
        {
            // Snapshot BepInEx's registered plugins on the game thread, then read files in the background.
            var mods = Chainloader.PluginInfos.Values.Select(info =>
                (info.Metadata.GUID, Version: info.Metadata.Version.ToString(), info.Location)).ToArray();
            var patchers = Path.Combine(Paths.BepInExRootPath, "patchers");
            var plugins = Paths.PluginPath;
            return Task.Run(() => ReadInventory(mods, patchers, plugins));
        }
        catch (Exception error)
        {
            Warn(error);
            return Task.FromResult<RivalsLoadoutSnapshot?>(null);
        }
    }

    private RivalsLoadoutSnapshot? ReadInventory((string Id, string Version, string Path)[] mods, string patchers, string plugins)
    {
        try
        {
            return inventory.Fingerprint(mods, patchers, plugins, typeof(ModInventory).Assembly.Location);
        }
        catch (Exception error)
        {
            Warn(error);
            return null;
        }
    }

    private void Warn(Exception error) => log.LogWarning($"Rivals mod inventory could not be read ({error.GetType().Name}).");
}
