using Rivals.Rules;

internal sealed class DisposableRunFiles
{
    public const string Extension = ".rivals-run";
    private readonly RunSnapshot generated;

    public DisposableRunFiles(string folder, OriginParty party, string label, int level, int charge)
    {
        Path = System.IO.Path.Combine(folder, label + Extension);
        var first = party.Members[0].Id;
        var second = party.Members[1].Id;
        var historical = Guid.NewGuid();
        generated = new RunSnapshot(party.OriginRun, level, level, level * 13, level * 27, 3, level + 5,
            ["Museum", "Academy"],
            [new RunMember(first, 80 + level, level, 2), new RunMember(second, 45 + level, 2, level),
                new RunMember(historical, 19 + level, 3, 4)],
            [new RunSlot(Guid.NewGuid(), first, 0, "Tracker", charge), new RunSlot(Guid.NewGuid(), second, 1, "Tracker", 101 - charge)]);
        using var file = new FileStream(Path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        generated.Write(file);
        file.Flush(flushToDisk: true);
    }

    public string Path { get; }
    public RunSnapshot Open() => Open(Path);

    public static RunSnapshot Open(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > RunSaveFile.MaximumBytes)
            throw new InvalidDataException("Fixture file is empty or oversized.");
        return RunSnapshot.Read(stream);
    }

    public RunSaveStamp? ReadStamp()
    {
        try
        {
            return RunSaveFile.ReadStable(Path, () =>
            {
                var fromDisk = Open();
                return fromDisk.Origin == generated.Origin ? fromDisk.Fingerprint() : null;
            });
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void WriteDifferentRevision()
    {
        using var stream = new FileStream(Path, FileMode.Truncate, FileAccess.Write, FileShare.None);
        new RunSnapshot(generated.Origin, generated.Revision + 1, generated.Level, generated.Currency + 1, generated.Haul, generated.Lives,
            generated.StationCharge, generated.MapHistory, generated.Members, generated.Equipment).Write(stream);
        stream.Flush(flushToDisk: true);
    }

    public void RestoreGenerated()
    {
        using var stream = new FileStream(Path, FileMode.Create, FileAccess.Write, FileShare.None);
        generated.Write(stream);
        stream.Flush(flushToDisk: true);
    }
}
