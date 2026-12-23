using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using Rivals.Rules;

namespace Rivals.Plugin;

internal sealed class RivalsLoadoutSnapshot(string fingerprint, LoadedMod[] plugins)
{
    public string Fingerprint { get; } = fingerprint;
    public LoadedMod[] Plugins { get; } = plugins;
}

internal sealed class RivalsModLoadout(ManualLogSource log)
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
            var rules = typeof(ModInventory).Assembly.Location;
            return Task.Run(() => Fingerprint(mods, patchers, plugins, rules));
        }
        catch (Exception error)
        {
            Warn(error);
            return Task.FromResult<RivalsLoadoutSnapshot?>(null);
        }
    }

    private RivalsLoadoutSnapshot? Fingerprint((string Id, string Version, string Path)[] mods, string patchers, string plugins, string rules)
    {
        try
        {
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string Digest(string path)
            {
                if (!files.TryGetValue(path, out var value))
                {
                    using var stream = File.OpenRead(path);
                    files[path] = value = RunSaveStamp.Digest(stream);
                }
                return value;
            }

            var loaded = mods.Select(mod => new LoadedMod(mod.Id, mod.Version, Digest(mod.Path))).ToArray();
            var content = Directory.Exists(patchers) ? InventoryFiles(patchers, "*.dll").Select(Digest).ToList() : [];
            content.AddRange(InventoryFiles(plugins, "*").Where(IsModPayload).Select(Digest));
            return new RivalsLoadoutSnapshot(ModInventory.Fingerprint(loaded, Digest(rules), content), loaded);
        }
        catch (Exception error)
        {
            Warn(error);
            return null;
        }
    }

    private void Warn(Exception error) => log.LogWarning($"Rivals mod inventory could not be read ({error.GetType().Name}).");

    private static IEnumerable<string> InventoryFiles(string path, string pattern) =>
        Directory.EnumerateFiles(path, pattern, new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        });

    private static bool IsModPayload(string path)
    {
        if (string.Equals(Path.GetExtension(path), ".dll", StringComparison.OrdinalIgnoreCase))
            return true;
        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[9];
        var read = stream.Read(header);
        var magic = header[..read];
        return magic.StartsWith("UnityFS\0"u8) || magic.StartsWith("UnityRaw\0"u8) || magic.StartsWith("UnityWeb\0"u8);
    }
}
