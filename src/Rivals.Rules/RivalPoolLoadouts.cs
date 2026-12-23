namespace Rivals.Rules;

public static class RivalPoolLoadouts
{
    public const string Header = "X-Rivals-Loadout";
    public const int MaximumEntries = 192;
    public const int MaximumLength = MaximumEntries * 66 - 1;

    public static string? Pack(IEnumerable<string> components)
    {
        var values = components.Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal)
            .Take(MaximumEntries + 1).ToArray();
        return values.Length is > 0 and <= MaximumEntries ? string.Join(",", values) : null;
    }

    public static string[]? Read(string? text)
    {
        if (text is not { Length: > 0 and <= MaximumLength })
            return null;
        var values = text.Split(',');
        for (var i = 0; i < values.Length; i++)
        {
            var value = values[i];
            if (value.Length != 65 || value[0] is not ('F' or 'P' or 'R') ||
                !value.Skip(1).All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F') ||
                (i != 0 && string.CompareOrdinal(values[i - 1], value) >= 0))
                return null;
        }
        return values;
    }

    public static string? Extra(string? viewer, IEnumerable<string?> candidates)
    {
        if (Read(viewer) is not { } components)
            return null;
        var own = components.ToHashSet(StringComparer.Ordinal);
        var closest = candidates.Select(Read).OfType<string[]>().Where(candidate =>
            candidate.Length < own.Count && candidate.All(own.Contains) && candidate.Count(value => value[0] == 'R') == 1)
            .OrderByDescending(candidate => candidate.Length).ThenBy(candidate => string.Join(",", candidate), StringComparer.Ordinal)
            .FirstOrDefault();
        return closest is null ? null : Pack(components.Except(closest, StringComparer.Ordinal));
    }
}
