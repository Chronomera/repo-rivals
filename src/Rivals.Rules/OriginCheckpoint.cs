using System.Security.Cryptography;

namespace Rivals.Rules;

public readonly record struct RunSaveStamp(string FileDigest, string StateDigest)
{
    public bool Valid => IsDigest(FileDigest) && IsDigest(StateDigest);

    public static string Digest(Stream data)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
    }

    private static bool IsDigest(string value) => value is { Length: 64 } &&
        value.All(character => character is >= '0' and <= '9' or >= 'A' and <= 'F');
}

public readonly record struct OriginBoundary(Guid Party, Guid OriginRun, Guid SaveAuthority, Guid OriginRoom, int RosterRevision, RunSaveStamp Save,
    CrewQuota Quota = default, MissionBudget Budget = default);

// The coordinator receives only this attestation. A live adapter must authenticate its
// sender as Boundary.SaveAuthority and associate ProbeRoom with the observed private route.
public readonly record struct OriginVerification(Guid Encounter, Guid ProbeRoom, Guid Challenge, OriginBoundary Boundary);

// The source lives on the originating save host. It opens the source again on every probe.
// The saved file, path and reader are never part of the transfer messages.
public sealed class OriginCheckpoint
{
    private readonly Func<RunSaveStamp?> read;

    private OriginCheckpoint(OriginBoundary boundary, Func<RunSaveStamp?> read)
    {
        Boundary = boundary;
        this.read = read;
    }

    public OriginBoundary Boundary { get; }

    public static OriginCheckpoint? Capture(OriginParty party, Guid localSaveAuthority, Guid originRoom, Func<RunSaveStamp?> read,
        CrewQuota quota = default, MissionBudget budget = default)
    {
        if (party.Id == Guid.Empty || party.OriginRun == Guid.Empty || localSaveAuthority == Guid.Empty ||
            party.SaveAuthority != localSaveAuthority || originRoom == Guid.Empty || read() is not { Valid: true } stamp)
            return null;

        return new OriginCheckpoint(new OriginBoundary(party.Id, party.OriginRun, localSaveAuthority,
            originRoom, party.RosterRevision, stamp, quota, budget), read);
    }

    public OriginVerification? Reopen(Guid encounter, Guid observedRoom, Guid challenge)
    {
        if (encounter == Guid.Empty || observedRoom == Guid.Empty || challenge == Guid.Empty || read() != Boundary.Save)
            return null;

        return new OriginVerification(encounter, observedRoom, challenge, Boundary);
    }
}
