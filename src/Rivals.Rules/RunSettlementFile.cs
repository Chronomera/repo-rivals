namespace Rivals.Rules;

public static class RunSettlementFile
{
    public static RunSaveStamp? Commit(string path, RunSaveStamp baseline, CrewSettlement settlement,
        NativeRunProgress expected, Func<string, NativeRunProgress?> read, Action<string, NativeRunProgress> writeStage)
    {
        if (!baseline.Valid || !settlement.Valid || !expected.Valid || expected.SaveLevel != 1)
            return null;

        var prefix = path + ".rivals-" + settlement.Attempt.ToString("N");
        var staged = prefix + ".stage";
        var journal = prefix + ".receipt";
        var pending = prefix + ".pending";
        var lockPath = path + ".rivals-lock";
        try
        {
            if (new[] { path, staged, journal, pending, lockPath }.Any(IsReparsePoint))
                return null;
            using var slotLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                1, FileOptions.DeleteOnClose);
            var current = Stamp(path, read);
            var intent = new[] { "RIVALS1", settlement.Digest(), baseline.FileDigest, baseline.StateDigest, expected.Digest() };
            string after;
            if (File.Exists(journal))
            {
                if (new FileInfo(journal).Length > 512)
                    return null;
                var recorded = File.ReadAllLines(journal);
                if (recorded.Length != intent.Length + 1 || !recorded.Take(intent.Length).SequenceEqual(intent) ||
                    !new RunSaveStamp(recorded[^1], intent[^1]).Valid)
                    return null;
                after = recorded[^1];
                if (current == new RunSaveStamp(after, intent[^1]))
                    return current;
            }
            else
            {
                var original = read(path);
                if (current != baseline || original is not { } before || before.Digest() != baseline.StateDigest ||
                    before.Apply(settlement) != expected)
                    return null;

                // An interrupted stage has never replaced the save. Rebuild only this attempt's copy.
                File.Delete(staged);
                File.Delete(pending);
                File.Copy(path, staged);
                writeStage(staged, expected);
                if (Stamp(staged, read) is not { } prepared || prepared.StateDigest != intent[^1])
                    return null;
                using (var output = new FileStream(staged, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    output.Flush(flushToDisk: true);
                after = prepared.FileDigest;
                using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using var writer = new StreamWriter(output);
                    foreach (var row in intent.Append(after))
                        writer.WriteLine(row);
                    writer.Flush();
                    output.Flush(flushToDisk: true);
                }
                File.Move(pending, journal);
            }

            var result = new RunSaveStamp(after, intent[^1]);
            if (Stamp(path, read) != baseline || Stamp(staged, read) != result)
                return null;
            File.Replace(staged, path, null);
            return Stamp(path, read) == result ? result : null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or FormatException or
            System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    private static RunSaveStamp? Stamp(string path, Func<string, NativeRunProgress?> read) =>
        RunSaveFile.ReadStable(path, () => read(path)?.Digest());

    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (FileNotFoundException) { return false; }
    }
}
