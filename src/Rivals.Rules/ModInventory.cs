using System.Text;

namespace Rivals.Rules;

public readonly record struct LoadedMod(string Id, string Version, string BinaryDigest);

public static class ModInventory
{
    public static string Fingerprint(IEnumerable<LoadedMod> installed, string rulesDigest, IEnumerable<string>? content = null)
    {
        var mods = installed.OrderBy(mod => mod.Id, StringComparer.Ordinal).ToArray();
        var payloads = (content ?? []).Distinct(StringComparer.Ordinal).OrderBy(payload => payload, StringComparer.Ordinal).ToArray();
        if (mods.Length == 0 || mods.Length != mods.Select(mod => mod.Id).Distinct(StringComparer.Ordinal).Count() ||
            !new RunSaveStamp(rulesDigest, rulesDigest).Valid ||
            payloads.Any(digest => !new RunSaveStamp(digest, digest).Valid) ||
            mods.Any(mod => string.IsNullOrWhiteSpace(mod.Id) || string.IsNullOrWhiteSpace(mod.Version) ||
                !new RunSaveStamp(mod.BinaryDigest, mod.BinaryDigest).Valid))
            throw new ArgumentException("The loaded mod inventory is incomplete or ambiguous.");

        using var data = new MemoryStream();
        using (var writer = new BinaryWriter(data, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write("repo-rivals-loaded-mods-v1");
            writer.Write(rulesDigest);
            writer.Write(mods.Length);
            foreach (var mod in mods)
            {
                writer.Write(mod.Id);
                writer.Write(mod.Version);
                writer.Write(mod.BinaryDigest);
            }
            writer.Write(payloads.Length);
            foreach (var payload in payloads)
                writer.Write(payload);
        }
        data.Position = 0;
        return RunSaveStamp.Digest(data);
    }
}
