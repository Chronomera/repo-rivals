using System.Text;
using Rivals.Rules;

namespace Rivals.Plugin;

internal sealed class RivalsLoadoutSnapshot(string fingerprint, LoadedMod[] plugins, Dictionary<string, string> components)
{
    public string Fingerprint { get; } = fingerprint;
    public LoadedMod[] Plugins { get; } = plugins;
    internal string? ComparisonLoadout { get; } = RivalPoolLoadouts.Pack(components.Keys);

    internal string[] ExtraLabels(string? extra) => RivalPoolLoadouts.Read(extra) is { } values
        ? values.Where(components.ContainsKey).Select(key => components[key]).Where(label => label.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(label => label, StringComparer.OrdinalIgnoreCase).ToArray() : [];
}

internal sealed class RivalsLoadoutInventory
{
    private readonly HashSet<string> clientSidePackages;
    private readonly HashSet<string> clientOnlyPluginIds;
    private readonly string requiredPluginId;

    internal RivalsLoadoutInventory(bool excludeClientSidePackages, string additionalPluginIds, string requiredPluginId)
    {
        this.requiredPluginId = requiredPluginId;
        clientSidePackages = excludeClientSidePackages ? ReadClientSidePackages() : new(StringComparer.OrdinalIgnoreCase);
        clientOnlyPluginIds = new(additionalPluginIds.Split(',').Select(id => id.Trim()).Where(id => id.Length > 0),
            StringComparer.OrdinalIgnoreCase);
        if (excludeClientSidePackages)
            clientOnlyPluginIds.UnionWith(["nickklmao.repoconfig", "nickklmao.menulib"]);
    }

    internal RivalsLoadoutSnapshot Fingerprint((string Id, string Version, string Path)[] mods,
        string patchers, string plugins, string rules)
    {
        var digests = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string Digest(string path)
        {
            if (!digests.TryGetValue(path, out var value))
            {
                using var stream = File.OpenRead(path);
                digests[path] = value = RunSaveStamp.Digest(stream);
            }
            return value;
        }

        var normalized = mods.Select(mod => (mod.Id, mod.Version, Path: Path.GetFullPath(mod.Path))).ToArray();
        var shared = normalized.Where(mod => string.Equals(mod.Id, requiredPluginId, StringComparison.OrdinalIgnoreCase) ||
            (!clientOnlyPluginIds.Contains(mod.Id) && !IsClientSidePackageFile(plugins, mod.Path))).ToArray();
        var sharedPaths = shared.Select(mod => mod.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var clientOnlyPaths = normalized.Where(mod => !sharedPaths.Contains(mod.Path))
            .Select(mod => mod.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var loaded = shared.Select(mod => new LoadedMod(mod.Id, mod.Version, Digest(mod.Path))).ToArray();
        var paths = Directory.Exists(patchers)
            ? InventoryFiles(patchers, "*.dll").Where(path => !IsClientSidePackageFile(patchers, path)).ToList()
            : [];
        paths.AddRange(InventoryFiles(plugins, "*")
            .Where(path => !clientOnlyPaths.Contains(path) &&
                (sharedPaths.Contains(path) || !IsClientSidePackageFile(plugins, path)) && IsModPayload(path)));
        var rulesDigest = Digest(rules);
        var components = new Dictionary<string, string>(StringComparer.Ordinal) { ["R" + rulesDigest] = "" };
        foreach (var mod in loaded)
        {
            using var bytes = new MemoryStream(Encoding.UTF8.GetBytes($"{mod.Id}\0{mod.Version}\0{mod.BinaryDigest}"));
            components["P" + RunSaveStamp.Digest(bytes)] = mod.Id;
        }
        var pluginNames = loaded.GroupBy(mod => mod.BinaryDigest).ToDictionary(group => group.Key,
            group => string.Join(", ", group.Select(mod => mod.Id).OrderBy(id => id, StringComparer.Ordinal)), StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var digest = Digest(path);
            components.TryAdd("F" + digest, pluginNames.TryGetValue(digest, out var title) ? title : Path.GetFileName(path));
        }
        return new RivalsLoadoutSnapshot(ModInventory.Fingerprint(loaded, rulesDigest, paths.Select(Digest)), loaded, components);
    }

    private bool IsClientSidePackageFile(string root, string path)
    {
        if (clientSidePackages.Count == 0)
            return false;
        // The manager installs each package under its full owner-name as the first directory.
        var relative = Path.GetRelativePath(root, path);
        var separator = relative.IndexOf(Path.DirectorySeparatorChar);
        return separator > 0 && clientSidePackages.Contains(relative[..separator]);
    }

    private static HashSet<string> ReadClientSidePackages()
    {
        using var stream = typeof(RivalsLoadoutInventory).Assembly.GetManifestResourceStream("Rivals.ClientSidePackages.txt")
            ?? throw new InvalidOperationException("The Thunderstore client-side package list is missing.");
        using var reader = new StreamReader(stream);
        var packages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.ReadLine() is { } name)
        {
            if (name.Length > 0 && !name.StartsWith("#", StringComparison.Ordinal))
                packages.Add(name);
        }
        return packages;
    }

    private static IEnumerable<string> InventoryFiles(string path, string pattern) =>
        Directory.EnumerateFiles(Path.GetFullPath(path), pattern, new EnumerationOptions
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
