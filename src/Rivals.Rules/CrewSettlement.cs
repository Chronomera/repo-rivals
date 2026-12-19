namespace Rivals.Rules;

public readonly record struct CrewSettlement(Guid Encounter, Guid Crew, Guid Run, Guid Attempt, int Epoch,
    int Revision, int Quota, int BankedDollars, int EarnedThousands, string ExtractionDigest, string LoadoutDigest = "", bool CrewLost = false)
{
    public bool Valid => Encounter != Guid.Empty && Crew != Guid.Empty && Run != Guid.Empty && Attempt != Guid.Empty &&
        Epoch > 0 && Quota > 0 && (CrewLost ? Revision >= 0 && BankedDollars == 0 && EarnedThousands == 0 && LoadoutDigest == "" :
            Revision > 0 && BankedDollars >= Quota && EarnedThousands >= 0 && EarnedThousands <= BankedDollars / 1000) &&
        new RunSaveStamp(ExtractionDigest, ExtractionDigest).Valid &&
        (LoadoutDigest == "" || new RunSaveStamp(LoadoutDigest, LoadoutDigest).Valid);

    public string Digest()
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(Encounter.ToByteArray());
        writer.Write(Crew.ToByteArray());
        writer.Write(Run.ToByteArray());
        writer.Write(Attempt.ToByteArray());
        writer.Write(Epoch);
        writer.Write(Revision);
        writer.Write(Quota);
        writer.Write(BankedDollars);
        writer.Write(EarnedThousands);
        writer.Write(ExtractionDigest);
        if (LoadoutDigest != "")
            writer.Write(LoadoutDigest);
        if (CrewLost)
            writer.Write(CrewLost);
        writer.Flush();
        bytes.Position = 0;
        return RunSaveStamp.Digest(bytes);
    }

    public bool Matches(OriginBoundary origin) => Valid && Crew == origin.Party && Run == origin.OriginRun &&
        origin.Quota.Valid && origin.Quota.Total == Quota;
}

public readonly record struct NativeRunProgress(int Level, int Currency, int Haul, int Lives, int SaveLevel)
{
    public bool Valid => Level >= 0 && Currency >= 0 && Haul >= 0 && Lives > 0 && SaveLevel is >= 0 and <= 2;

    public NativeRunProgress? Apply(CrewSettlement settlement)
    {
        if (!Valid || !settlement.Valid || settlement.CrewLost || Level == int.MaxValue ||
            Currency > int.MaxValue - settlement.EarnedThousands || Haul > int.MaxValue - settlement.EarnedThousands)
            return null;
        return new NativeRunProgress(Level + 1, Currency + settlement.EarnedThousands,
            Haul + settlement.EarnedThousands, Lives, SaveLevel: 1);
    }

    public string Digest()
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(2);
        writer.Write(Level);
        writer.Write(Currency);
        writer.Write(Haul);
        writer.Write(Lives);
        writer.Write(SaveLevel);
        writer.Flush();
        bytes.Position = 0;
        return RunSaveStamp.Digest(bytes);
    }
}
