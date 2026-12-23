using System.Globalization;
using System.Text;

namespace Rivals.Rules;

public readonly record struct StockMissionSpec(string Asset, int Difficulty)
{
    public bool Valid => Asset is { Length: > 0 and <= 100 } && !Asset.Any(char.IsControl) && Difficulty >= 0;

    public string Digest(PrivateRoom room)
    {
        using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(FormattableString.Invariant($"{room.Encounter:N}\n{room.Id:N}\n{Asset}\n{Difficulty}")));
        return RunSaveStamp.Digest(bytes);
    }
}

// Files coordinate consent between two stock rooms that cannot share Photon events.
// This is a trusted disposable fixture directory. Live room membership and save seals
// are subsequently verified through the authenticated Photon route.
public sealed class FixtureInvitation
{
    private const string FileName = "rivals-invitation.tsv";
    private const int Limit = 8192;
    private readonly string? folder;
    private readonly string digest;

    private FixtureInvitation(string? folder, string digest, Guid encounter, Guid room, Guid creator,
        DateTimeOffset deadline, OriginParty[] parties, Dictionary<Guid, string> approved, Dictionary<Guid, Guid> originRooms,
        StockMissionSpec? mission)
    {
        this.folder = folder;
        this.digest = digest;
        Encounter = encounter;
        Room = room;
        Creator = creator;
        Deadline = deadline;
        Parties = Array.AsReadOnly(parties);
        Approved = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, string>(approved);
        OriginRooms = new System.Collections.ObjectModel.ReadOnlyDictionary<Guid, Guid>(originRooms);
        Mission = mission;
    }

    public Guid Encounter { get; }
    public Guid Room { get; }
    public Guid Creator { get; }
    public DateTimeOffset Deadline { get; }
    public IReadOnlyList<OriginParty> Parties { get; }
    public IReadOnlyDictionary<Guid, string> Approved { get; }
    public IReadOnlyDictionary<Guid, Guid> OriginRooms { get; }
    public StockMissionSpec? Mission { get; }

    public static FixtureInvitation? Open(string folder, string compatibility, DateTimeOffset now) =>
        ReadFile(Path.Combine(folder, FileName)) is { } text ? Parse(text, compatibility, now, folder) : null;

    public static FixtureInvitation? Parse(string text, string compatibility, DateTimeOffset now) =>
        Parse(text, compatibility, now, null);

    private static FixtureInvitation? Parse(string text, string compatibility, DateTimeOffset now, string? folder)
    {
        if (Encoding.UTF8.GetByteCount(text) > Limit || !new RunSaveStamp(compatibility, compatibility).Valid)
            return null;

        var rows = text.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length != 0)
            .Select(line => line.Split('\t')).ToArray();
        if (rows.FirstOrDefault() is not ["RIVALS1", var trial, var roomId, var creatorId, var expiry, var region] ||
            !TryId(trial, out var encounter) || !TryId(roomId, out var room) || !TryId(creatorId, out var creator) ||
            !long.TryParse(expiry, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds > 253402300799 ||
            region.Length is < 1 or > 30)
            return null;

        var deadline = DateTimeOffset.FromUnixTimeSeconds(seconds);
        if (deadline <= now || deadline > now.AddMinutes(10))
            return null;

        var partyRows = new Dictionary<Guid, (Guid Run, Guid Room, Guid Owner, int Revision)>();
        var assignments = new Dictionary<Guid, Guid>();
        var approved = new Dictionary<Guid, string>();
        StockMissionSpec? mission = null;
        foreach (var row in rows.Skip(1))
        {
            switch (row)
            {
                case ["MAP", var asset, var difficulty] when mission is null &&
                    int.TryParse(difficulty, NumberStyles.None, CultureInfo.InvariantCulture, out var tier) &&
                    new StockMissionSpec(asset, tier) is { Valid: true } proposed:
                    mission = proposed;
                    break;
                case ["PARTY", var party, var originRun, var originRoom, var owner, var rev]
                    when TryId(party, out var partyId) && TryId(originRun, out var runId) && TryId(originRoom, out var originId) &&
                        TryId(owner, out var ownerId) && int.TryParse(rev, NumberStyles.None, CultureInfo.InvariantCulture, out var revision) &&
                        originId != room && partyRows.TryAdd(partyId, (runId, originId, ownerId, revision)):
                    break;
                case ["PEER", var team, var member, var user]
                    when TryId(team, out var teamId) && TryId(member, out var memberId) &&
                        user.Length is > 0 and <= 128 && !user.Any(char.IsControl) && assignments.TryAdd(memberId, teamId):
                    approved.Add(memberId, user);
                    break;
                default:
                    return null;
            }
        }

        if (partyRows.Count is < 2 or > 3 || assignments.Count > RivalCrewRoster.Capacity || !partyRows.Values.Any(p => p.Owner == creator) ||
            assignments.Values.Any(team => !partyRows.ContainsKey(team)) ||
            partyRows.Values.Select(p => p.Run).Distinct().Count() != partyRows.Count ||
            partyRows.Values.Select(p => p.Room).Distinct().Count() != partyRows.Count ||
            approved.Values.Distinct(StringComparer.Ordinal).Count() != approved.Count)
            return null;

        var parties = partyRows.Select(pair => new OriginParty(pair.Key, pair.Value.Run, pair.Value.Owner, pair.Value.Revision, region,
            assignments.Where(member => member.Value == pair.Key).Select(member => new OriginMember(member.Key, compatibility)))).ToArray();
        if (parties.Any(p => p.Members.Count is < 1 or > 6 || !p.Members.Any(m => m.Id == p.SaveAuthority)))
            return null;

        using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(text));
        return new FixtureInvitation(folder, RunSaveStamp.Digest(bytes), encounter, room, creator, deadline, parties, approved,
            partyRows.ToDictionary(pair => pair.Key, pair => pair.Value.Room), mission);
    }

    internal bool ShopMatchReserved => folder is not null && Mission.HasValue && ReadFile(RecordPath(Creator, "matched")) == digest;
    internal bool ReserveShopMatch() => Mission.HasValue && Publish(Creator, "matched", digest);

    public bool PublishReady(Guid member, Guid process, string roomSeal, OriginCheckpoint? checkpoint)
    {
        if (CheckReadiness(member, process, roomSeal, checkpoint) is not { } receipt)
            return false;
        var compatibility = Parties[0].Members.First().CompatibilityDigest;
        return Publish(member, "ready", string.Join("\t", digest, process.ToString("N"), compatibility, roomSeal,
            receipt.Save.FileDigest ?? "", receipt.Save.StateDigest ?? "", receipt.Quota.Points.ToString(CultureInfo.InvariantCulture),
            receipt.Quota.PerPoint.ToString(CultureInfo.InvariantCulture),
            string.Join(",", receipt.Budget.Counts.Select(count => count.ToString(CultureInfo.InvariantCulture)))));
    }

    public FixtureReadiness? CheckReadiness(Guid member, Guid process, string roomSeal, OriginCheckpoint? checkpoint)
    {
        var party = Parties.SingleOrDefault(p => p.Members.Any(m => m.Id == member));
        if (party is null ||
            (party.SaveAuthority == member ? checkpoint?.Boundary is not { } b || b.Party != party.Id ||
                b.OriginRun != party.OriginRun || b.OriginRoom != OriginRooms[party.Id] ||
                b.SaveAuthority != member || b.RosterRevision != party.RosterRevision : checkpoint is not null))
            return null;
        var result = new FixtureReadiness(member, process, roomSeal, checkpoint?.Boundary.Save ?? default,
            checkpoint?.Boundary.Quota ?? default, checkpoint?.Boundary.Budget ?? default);
        return ValidReadiness(party, result) ? result : null;
    }

    public bool AcceptsReadiness(FixtureReadiness receipt) =>
        Parties.SingleOrDefault(p => p.Members.Any(member => member.Id == receipt.Member)) is { } party && ValidReadiness(party, receipt);

    private bool ValidReadiness(OriginParty party, FixtureReadiness receipt) =>
        receipt.Process != Guid.Empty && new RunSaveStamp(receipt.RoomSeal, receipt.RoomSeal).Valid &&
        (party.SaveAuthority == receipt.Member ? receipt.Save.Valid && (!Mission.HasValue || receipt.Quota.Valid && receipt.Budget.ValidOrigin)
            : receipt.Save == default && receipt.Quota == default && receipt.Budget == default);

    public PrivateOffer? ReadyOffer(DateTimeOffset now, out OriginBoundary[] anchors) =>
        ReadyOffer(now, Approved.Keys.Select(ReadReady).OfType<FixtureReadiness>(), out anchors);

    public PrivateOffer? ReadyOffer(DateTimeOffset now, IEnumerable<FixtureReadiness> receipts, out OriginBoundary[] anchors)
    {
        anchors = Array.Empty<OriginBoundary>();
        if (now >= Deadline)
            return null;
        var readyByMember = new Dictionary<Guid, FixtureReadiness>();
        foreach (var receipt in receipts)
            if (!Approved.ContainsKey(receipt.Member) || !readyByMember.TryAdd(receipt.Member, receipt))
                return null;

        var observed = new List<OriginBoundary>();
        var roomSeals = new HashSet<string>(StringComparer.Ordinal);
        foreach (var party in Parties)
        {
            string? roomSeal = null;
            foreach (var member in party.Members)
            {
                if (!readyByMember.TryGetValue(member.Id, out var ready) || !ValidReadiness(party, ready) ||
                    (roomSeal is not null && roomSeal != ready.RoomSeal))
                    return null;
                roomSeal = ready.RoomSeal;
                if (member.Id == party.SaveAuthority)
                {
                    observed.Add(new OriginBoundary(party.Id, party.OriginRun, party.SaveAuthority, OriginRooms[party.Id], party.RosterRevision,
                        ready.Save, ready.Quota, ready.Budget));
                }
            }
            if (!roomSeals.Add(roomSeal!))
                return null;
        }

        var allowed = new HashSet<string> { Parties[0].Members[0].CompatibilityDigest };
        var offer = PrivateOffer.Create(Encounter, now, Deadline, Parties.Count, Approved.Count, allowed, Parties.ToArray()).Offer;
        if (offer is null)
            return null;
        foreach (var party in Parties)
            foreach (var member in party.Members)
                if (!offer.Acknowledge(Encounter, member.Id, party.RosterRevision, member.CompatibilityDigest, true, now))
                    return null;
        anchors = observed.ToArray();
        return offer;
    }

    public bool PublishArmed(Guid member, Guid process) =>
        ReadReady(member)?.Process == process && Publish(member, "armed", digest + "\t" + process.ToString("N"));

    public bool AllArmed(DateTimeOffset now) => now < Deadline && Approved.Keys.All(member =>
        ReadReady(member) is { } ready && ReadFile(RecordPath(member, "armed")) == digest + "\t" + ready.Process.ToString("N"));

    private FixtureReadiness? ReadReady(Guid member)
    {
        if (folder is null || ReadFile(RecordPath(member, "ready"))?.Split('\t') is not
            [var plan, var process, var compatible, var room, var file, var state, var pointCount, var pointGoal, var sizing] ||
            plan != digest || compatible != Parties[0].Members.First().CompatibilityDigest || !TryId(process, out var instance) ||
            !int.TryParse(pointCount, NumberStyles.None, CultureInfo.InvariantCulture, out var points) ||
            !int.TryParse(pointGoal, NumberStyles.None, CultureInfo.InvariantCulture, out var perPoint))
            return null;
        var stamp = file.Length == 0 && state.Length == 0 ? default : new RunSaveStamp(file, state);
        var numbers = sizing.Split(',');
        var counts = new int[12];
        if (numbers.Length != counts.Length)
            return null;
        for (var i = 0; i < counts.Length; i++)
            if (!int.TryParse(numbers[i], NumberStyles.None, CultureInfo.InvariantCulture, out counts[i]))
                return null;
        return new FixtureReadiness(member, instance, room, stamp, new CrewQuota(points, perPoint), MissionBudget.FromCounts(counts));
    }

    private bool Publish(Guid member, string kind, string text)
    {
        if (folder is null || !Approved.ContainsKey(member))
            return false;
        var path = RecordPath(member, kind);
        if (File.Exists(path))
            return ReadFile(path) == text;

        var staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                writer.Write(text);
            File.Move(staging, path);
            return true;
        }
        catch (IOException) { return ReadFile(path) == text; }
        catch (UnauthorizedAccessException) { return false; }
        finally { if (File.Exists(staging)) File.Delete(staging); }
    }

    private string RecordPath(Guid member, string kind) => Path.Combine(folder!, $"rivals-{Encounter:N}-{member:N}.{kind}");

    private static string? ReadFile(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length is <= 0 or > Limit)
                return null;
            using var reader = new StreamReader(file, new UTF8Encoding(false, true));
            return reader.ReadToEnd();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return null;
        }
    }

    private static bool TryId(string value, out Guid id) => Guid.TryParseExact(value, "N", out id) && id != Guid.Empty;
}

public readonly record struct FixtureReadiness(Guid Member, Guid Process, string RoomSeal, RunSaveStamp Save, CrewQuota Quota, MissionBudget Budget);
