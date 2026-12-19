namespace Rivals.Rules;

public static class RunSaveFile
{
    public const int MaximumBytes = 16 * 1024 * 1024;

    // Keep the native read separate from the file handle. The game's reader owns its
    // own open mode. A replacement during that read invalidates the observation.
    public static RunSaveStamp? ReadStable(string path, Func<string?> readStateDigest)
    {
        var before = ReadDigest(path);
        if (before is null || readStateDigest() is not { } state || ReadDigest(path) != before)
            return null;

        var stamp = new RunSaveStamp(before, state);
        return stamp.Valid ? stamp : null;
    }

    private static string? ReadDigest(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return stream.Length is > 0 and <= MaximumBytes ? RunSaveStamp.Digest(stream) : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }
}
