namespace Rivals.Rules;

public sealed record InviteCompatibility(Guid Secret, string GameBuild, string Fingerprint, string Region, Guid Consent)
{
    public bool Valid => Secret != Guid.Empty && new RunSaveStamp(GameBuild, Fingerprint).Valid &&
        Region is { Length: <= 30 } && Region.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-');

    public string? Difference(InviteCompatibility other)
    {
        if (GameBuild != other.GameBuild)
            return "The stock R.E.P.O. builds differ.";
        if (Region.Length > 0 && other.Region.Length > 0 && Region != other.Region)
            return $"Photon regions differ. Yours is {Region}, the other player's is {other.Region}.";
        return Fingerprint != other.Fingerprint ? "The mod loadouts differ." : null;
    }
}

public sealed record InviteModList(Guid Secret, Guid SenderConsent, Guid RecipientConsent, LoadedMod[] Plugins)
{
    public const int MaximumPlugins = 256;
    public bool Valid => Secret != Guid.Empty && SenderConsent != Guid.Empty && RecipientConsent != Guid.Empty &&
        Plugins.Length is > 0 and <= MaximumPlugins &&
        Plugins.Select(mod => mod.Id).Distinct(StringComparer.Ordinal).Count() == Plugins.Length &&
        Plugins.All(mod => Safe(mod.Id, 160) && Safe(mod.Version, 64) && new RunSaveStamp(mod.BinaryDigest, mod.BinaryDigest).Valid);

    public bool Agreed(InviteCompatibility local, InviteCompatibility remote) =>
        SenderConsent != Guid.Empty && RecipientConsent != Guid.Empty &&
        Secret == local.Secret && Secret == remote.Secret && SenderConsent == remote.Consent && RecipientConsent == local.Consent;

    public static string[] Differences(IEnumerable<LoadedMod> local, IEnumerable<LoadedMod> remote)
    {
        var mine = local.ToDictionary(mod => mod.Id, StringComparer.Ordinal);
        var theirs = remote.ToDictionary(mod => mod.Id, StringComparer.Ordinal);
        var differences = new List<string>();
        foreach (var id in mine.Keys.Union(theirs.Keys, StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal))
        {
            if (!mine.TryGetValue(id, out var own))
                differences.Add($"Only on their profile • {id} {theirs[id].Version}");
            else if (!theirs.TryGetValue(id, out var peer))
                differences.Add($"Only on your profile • {id} {own.Version}");
            else if (own.Version != peer.Version)
                differences.Add($"{id} • yours {own.Version}, theirs {peer.Version}");
            else if (own.BinaryDigest != peer.BinaryDigest)
                differences.Add($"{id} {own.Version} • plugin files differ");
        }
        return differences.ToArray();
    }

    private static bool Safe(string text, int length) => text is { Length: > 0 } && text.Length <= length &&
        !text.Any(c => char.IsControl(c) || c is '<' or '>');
}
