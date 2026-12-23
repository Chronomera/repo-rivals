using System.Globalization;
using System.Text;

namespace Rivals.Rules;

public sealed record LocalLobbyRegistration(Guid Party, Guid Run, Guid Origin, Guid Owner, string Region, StockMissionSpec Mission,
    IReadOnlyDictionary<Guid, string> Members)
{
    public bool Valid => Party != Guid.Empty && Run != Guid.Empty && Origin != Guid.Empty && Mission.Valid &&
        Region is { Length: > 0 and <= 30 } && !Region.Any(char.IsControl) &&
        Members.Count is > 0 and <= 6 && Members.ContainsKey(Owner) &&
        Members.All(entry => entry.Key != Guid.Empty && entry.Value is { Length: > 0 and <= 128 } && !entry.Value.Any(char.IsControl)) &&
        Members.Values.Distinct(StringComparer.Ordinal).Count() == Members.Count;
}

// Processes on the test PC share this directory. They continue to join their own private
// stock Steam lobbies normally. A code scopes their local rendezvous files.
public sealed class LocalLobbyPool(string directory, string compatibility)
{
    private const string OfferPrefix = "lobby-";

    public static string? NormalizeCode(string? value)
    {
        if (value is not { Length: > 0 and <= 32 })
            return null;
        var normalized = value.Trim().ToUpperInvariant();
        return normalized is { Length: 19 } && normalized.StartsWith("RIVALS-", StringComparison.Ordinal) &&
            normalized.Skip(7).All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F') ? normalized : null;
    }

    public static bool AllowsEncounter(int percent, int roll) => percent is >= 0 and <= 100 && roll is >= 0 and < 100 && roll < percent;

    public bool Publish(LocalLobbyRegistration lobby, DateTimeOffset now)
    {
        if (!lobby.Valid || !new RunSaveStamp(compatibility, compatibility).Valid)
            return false;
        try
        {
            using var gate = new FileStream(Path.Combine(directory, "rivals-code.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var rows = new List<string>
            {
                FormattableString.Invariant($"RIVALS-CODE1\t{compatibility}\t{lobby.Party:N}\t{lobby.Run:N}\t{lobby.Origin:N}\t{lobby.Owner:N}\t{lobby.Region}\t{lobby.Mission.Asset}\t{lobby.Mission.Difficulty}\t{now.AddSeconds(35).ToUnixTimeSeconds()}")
            };
            rows.AddRange(lobby.Members.OrderBy(pair => pair.Key).Select(pair => $"{pair.Key:N}\t{pair.Value}"));
            Write(Path.Combine(directory, $"{OfferPrefix}{lobby.Party:N}.tsv"), rows);

            foreach (var rival in Directory.EnumerateFiles(directory, OfferPrefix + "*.tsv")
                .Select(path => Read(path, now)).OfType<LocalLobbyRegistration>())
            {
                if (rival.Party == lobby.Party || rival.Region != lobby.Region || rival.Origin == lobby.Origin ||
                    rival.Members.Values.Intersect(lobby.Members.Values, StringComparer.Ordinal).Any())
                    continue;
                var first = lobby.Party.CompareTo(rival.Party) < 0 ? lobby : rival;
                var second = first == lobby ? rival : lobby;
                Plan(first, second, now);
            }
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private LocalLobbyRegistration? Read(string path, DateTimeOffset now)
    {
        if (new FileInfo(path).Length > 4096)
            return null;
        var rows = File.ReadAllLines(path).Select(row => row.Split('\t')).ToArray();
        if (rows.FirstOrDefault() is not ["RIVALS-CODE1", var build, var partyId, var runId, var originId, var ownerId,
            var region, var asset, var tier, var expires] || build != compatibility ||
            !Guid.TryParseExact(partyId, "N", out var party) || !Guid.TryParseExact(runId, "N", out var run) ||
            !Guid.TryParseExact(originId, "N", out var origin) || !Guid.TryParseExact(ownerId, "N", out var owner) ||
            !int.TryParse(tier, NumberStyles.None, CultureInfo.InvariantCulture, out var difficulty) ||
            !long.TryParse(expires, NumberStyles.None, CultureInfo.InvariantCulture, out var cutoff) || cutoff <= now.ToUnixTimeSeconds())
            return null;
        var members = new Dictionary<Guid, string>();
        foreach (var row in rows.Skip(1))
            if (row is not [var member, var user] || !Guid.TryParseExact(member, "N", out var id) || !members.TryAdd(id, user))
                return null;
        var lobby = new LocalLobbyRegistration(party, run, origin, owner, region, new StockMissionSpec(asset, difficulty), members);
        return lobby.Valid ? lobby : null;
    }

    private void Plan(LocalLobbyRegistration first, LocalLobbyRegistration second, DateTimeOffset now)
    {
        if (first.Mission.Asset != second.Mission.Asset || first.Members.Keys.Intersect(second.Members.Keys).Any())
            return;
        var folder = Path.Combine(directory, $"pair-{first.Party:N}-{second.Party:N}");
        if (FixtureInvitation.Open(folder, compatibility, now) is not null)
            return;
        Directory.CreateDirectory(folder);
        Write(Path.Combine(folder, "rivals-invitation.tsv"), DescribePair(first, second, now.AddMinutes(4)));
    }

    internal static IEnumerable<string> DescribePair(LocalLobbyRegistration first, LocalLobbyRegistration second, DateTimeOffset deadline) =>
        DescribeEncounter([first, second], deadline);

    internal static IEnumerable<string> DescribeEncounter(IReadOnlyList<LocalLobbyRegistration> lobbies, DateTimeOffset deadline)
    {
        var first = lobbies[0];
        var difficulty = (lobbies.Sum(lobby => (long)lobby.Mission.Difficulty) + lobbies.Count - 1) / lobbies.Count;
        var rows = new List<string>
        {
            FormattableString.Invariant($"RIVALS1\t{Guid.NewGuid():N}\t{Guid.NewGuid():N}\t{first.Owner:N}\t{deadline.ToUnixTimeSeconds()}\t{first.Region}"),
            FormattableString.Invariant($"MAP\t{first.Mission.Asset}\t{difficulty}")
        };
        foreach (var lobby in lobbies)
        {
            rows.Add($"PARTY\t{lobby.Party:N}\t{lobby.Run:N}\t{lobby.Origin:N}\t{lobby.Owner:N}\t0");
            rows.AddRange(lobby.Members.OrderBy(pair => pair.Key).Select(pair => $"PEER\t{lobby.Party:N}\t{pair.Key:N}\t{pair.Value}"));
        }
        return rows;
    }

    private static void Write(string path, IEnumerable<string> rows)
    {
        var temporary = path + ".tmp";
        try
        {
            File.WriteAllLines(temporary, rows, new UTF8Encoding(false));
            if (File.Exists(path))
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}
