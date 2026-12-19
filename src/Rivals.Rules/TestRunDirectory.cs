namespace Rivals.Rules;

public static class TestRunDirectory
{
    public static string Prepare(string modProfile, string ordinaryGameData)
    {
        var profile = Path.GetFullPath(modProfile);
        var ordinary = Path.GetFullPath(ordinaryGameData).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.Combine(profile, "RivalsTestData");
        if (root.Equals(ordinary, StringComparison.OrdinalIgnoreCase) ||
            root.StartsWith(ordinary + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The Rivals test directory must be outside the ordinary game data.");

        var saves = Path.Combine(root, "saves");
        for (DirectoryInfo? current = new(saves); current is not null; current = current.Parent)
            CheckLink(current.FullName);
        Directory.CreateDirectory(saves);
        CheckSaveTree(saves);
        return root;
    }

    private static void CheckSaveTree(string path)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(path))
            if (CheckLink(entry).HasFlag(FileAttributes.Directory))
                CheckSaveTree(entry);
    }

    private static FileAttributes CheckLink(string path)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return default; }
        catch (DirectoryNotFoundException) { return default; }
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("A redirected directory or file cannot be used for Rivals test saves.");
        return attributes;
    }
}
