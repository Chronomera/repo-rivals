using System.Globalization;
using System.Reflection;
using HarmonyLib;
using Photon.Pun;
using Rivals.Rules;
using UnityEngine;

namespace Rivals.Plugin;

internal static class NativeOriginSaves
{
    public const string Marker = "RivalsDisposable.fixture";
    private static readonly FieldInfo ActiveSlot = AccessTools.DeclaredField(typeof(StatsManager), "saveFileCurrent");
    private static readonly FieldInfo SaveReady = AccessTools.DeclaredField(typeof(StatsManager), "saveFileReady");
    private static readonly FieldInfo SaveSettings = AccessTools.DeclaredField(typeof(StatsManager), "totallyNormalString");
    private static readonly FieldInfo RuntimeDictionaries = AccessTools.DeclaredField(typeof(StatsManager), "dictionaryOfDictionaries");
    private static readonly MethodInfo LoadStock = AccessTools.DeclaredMethod(typeof(StatsManager), "LoadGame", [typeof(string), typeof(List<string>)]);
    private static readonly ReadRunStat ReadStat = (ReadRunStat)GameMethods.Resolve(ProbeTargets.NativeRunStat).CreateDelegate(typeof(ReadRunStat));
    internal const string Dictionaries = "dictionaryOfDictionaries";
    internal const string Run = "runStats";
    internal const string LevelKey = "level";
    internal const string CurrencyKey = "currency";
    internal const string HaulKey = "totalHaul";
    internal const string LivesKey = "lives";
    internal const string SceneKey = "save level";

    public static bool IsDisposableProfile() => StockRunSaveScope.ActiveRoot is not null ||
        File.Exists(Path.Combine(Application.persistentDataPath, Marker));

    internal static string? SelectedRunSlot => StatsManager.instance &&
        ActiveSlot.GetValue(StatsManager.instance) is string slot && SafeSlot(slot) ? slot : null;

    public static OriginCheckpoint? CaptureActiveOrigin(OriginParty party, Guid localSaveAuthority, Guid originRoom)
    {
        var stats = StatsManager.instance;
        if (!IsDisposableProfile() || !stats || !PhotonNetwork.IsMasterClient ||
            PhotonNetwork.CurrentRoom is not { IsVisible: false } || SaveReady.GetValue(stats) is not true ||
            ActiveSlot.GetValue(stats) is not string slot)
            return null;

        var quota = StockExtractionHooks.ReadOriginQuota();
        var budget = StockExtractionHooks.ReadOriginBudget();
        if (!quota.Valid || !budget.ValidOrigin)
            return null;

        // Starting from the lobby menu can generate the first mission before the
        // stock game has written its new slot. Only create an absent level-zero slot.
        if (stats.GetRunStatLevel() == 0 && stats.GetRunStatSaveLevel() == 0 &&
            SafePath(slot) is { } path && ReadAttributes(Path.GetDirectoryName(path)!) is null)
            stats.SaveFileSave();

        return OriginCheckpoint.Capture(party, localSaveAuthority, originRoom, () => Read(slot)?.Stamp, quota, budget);
    }

    public static NativeRunRead? Read(string slot)
    {
        if (!IsDisposableProfile() || !SafeSlot(slot) || !StatsManager.instance)
            return null;

        var stats = StatsManager.instance;
        try
        {
            if (SafePath(slot) is not { } path)
                return null;

            NativeRunProgress progress = default;
            var stamp = RunSaveFile.ReadStable(path, () =>
            {
                if (!TryNumber(stats.SaveFileGetRunLevel(slot, slot), out var level) ||
                    !TryNumber(stats.SaveFileGetRunCurrency(slot, slot), out var currency) ||
                    !TryNumber(stats.SaveFileGetTotalHaul(slot, slot), out var haul) ||
                    !TryNumber(ReadStat(stats, slot, slot, LivesKey), out var lives) ||
                    !TryNumber(ReadStat(stats, slot, slot, SceneKey), out var savedScene))
                    return null;
                progress = new NativeRunProgress(level, currency, haul, lives, savedScene);
                return progress.Digest();
            });
            return stamp.HasValue ? new NativeRunRead(stamp.Value, progress) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or
            ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    public static NativeSlot? Bind(OriginCheckpoint? checkpoint)
    {
        if (checkpoint is null || !StatsManager.instance || ActiveSlot.GetValue(StatsManager.instance) is not string slot ||
            Read(slot) is not { } read || read.Stamp != checkpoint.Boundary.Save || !read.Progress.Valid)
            return null;
        return new NativeSlot(slot, checkpoint.Boundary, read.Progress);
    }

    public static RuntimeSnapshot? CaptureDictionaries() => StatsManager.instance &&
        RuntimeDictionaries.GetValue(StatsManager.instance) is SortedDictionary<string, Dictionary<string, int>> values
        ? new RuntimeSnapshot(values.ToDictionary(pair => pair.Key, pair => new Dictionary<string, int>(pair.Value, pair.Value.Comparer)))
        : null;

    internal static SortedDictionary<string, Dictionary<string, int>>? LiveDictionaries() =>
        StatsManager.instance ? RuntimeDictionaries.GetValue(StatsManager.instance) as SortedDictionary<string, Dictionary<string, int>> : null;

    public static bool RestoreMemberHealth(Guid local, CrewSettlement settlement, CrewLoadoutChanges? changes,
        IReadOnlyDictionary<Guid, string> nativeMembers)
    {
        if (changes is null || changes.Digest != settlement.LoadoutDigest ||
            changes.Health.SingleOrDefault(member => member.Member == local) is not { Valid: true } health ||
            !nativeMembers.TryGetValue(local, out var key) || LiveDictionaries() is not { } live ||
            !live.TryGetValue(NativeLoadoutDictionaries.Health, out var values))
            return false;
        values[key] = health.Health;
        return true;
    }

    private static void ReplaceEntries(Dictionary<string, int> target, Dictionary<string, int> source)
    {
        target.Clear();
        foreach (var (key, value) in source)
            target.Add(key, value);
    }

    public sealed class RuntimeSnapshot(Dictionary<string, Dictionary<string, int>> captured)
    {
        public bool Restore()
        {
            if (!StatsManager.instance ||
                RuntimeDictionaries.GetValue(StatsManager.instance) is not SortedDictionary<string, Dictionary<string, int>> live ||
                captured.Keys.Any(key => !live.ContainsKey(key)))
                return false;
            foreach (var key in live.Keys.Where(key => !captured.ContainsKey(key)).ToArray())
                live.Remove(key);
            foreach (var (key, values) in captured)
                ReplaceEntries(live[key], values);
            return true;
        }
    }

    public sealed class NativeSlot(string name, OriginBoundary origin, NativeRunProgress baseline)
    {
        public string Name { get; } = name;
        public int OriginLevel => baseline.Level;

        public SavedGear[]? ReadGear()
        {
            try
            {
                if (!StatsManager.instance || SaveSettings.GetValue(StatsManager.instance) is not string settings ||
                    SafePath(Name) is not { } path || Read(Name)?.Stamp != origin.Save)
                    return null;
                var gear = NativeLoadoutDictionaries.ReadGear(ReadDictionaries(path, settings));
                return Read(Name)?.Stamp == origin.Save ? gear : null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or
                System.Security.Cryptography.CryptographicException)
            {
                return null;
            }
        }

        public NativeRunRead? Commit(Guid local, CrewSettlement outcome, CrewLoadoutChanges changes,
            IReadOnlyDictionary<Guid, string> nativeMembers)
        {
            if (local != origin.SaveAuthority || !outcome.Matches(origin) || baseline.Apply(outcome) is not { } expected ||
                !changes.Valid || outcome.LoadoutDigest != changes.Digest ||
                !PhotonNetwork.IsMasterClient || PhotonNetwork.CurrentRoom is not { IsVisible: false, IsOpen: false } ||
                !IsDisposableProfile() || !StatsManager.instance || ActiveSlot.GetValue(StatsManager.instance) is not string active ||
                active != Name || SaveSettings.GetValue(StatsManager.instance) is not string settings ||
                SafePath(Name) is not { } path)
                return null;

            NativeRunProgress? ReadCandidate(string candidatePath)
            {
                var data = ReadDictionaries(candidatePath, settings);
                if (!data.TryGetValue(Run, out var run) || !run.TryGetValue(LevelKey, out var level) ||
                    !run.TryGetValue(CurrencyKey, out var currency) || !run.TryGetValue(HaulKey, out var haul) ||
                    !run.TryGetValue(LivesKey, out var lives) || !run.TryGetValue(SceneKey, out var scene))
                    return null;
                return new NativeRunProgress(level, currency, haul, lives, scene);
            }

            void UpdateCandidate(string candidatePath, NativeRunProgress progression)
            {
                var data = ReadDictionaries(candidatePath, settings);
                var fileSettings = new ES3Settings(candidatePath, ES3.EncryptionType.AES, settings);
                var originalKeys = ES3.GetKeys(fileSettings).ToHashSet(StringComparer.Ordinal);
                if (!NativeLoadoutDictionaries.Apply(data, outcome, changes, nativeMembers, key => key.GetHashCode()))
                    throw new InvalidDataException("The loadout did not match the original run.");
                var run = data[Run];
                run[LevelKey] = progression.Level;
                run[CurrencyKey] = progression.Currency;
                run[HaulKey] = progression.Haul;
                run[SceneKey] = progression.SaveLevel;
                ES3.Save(Dictionaries, data, fileSettings);
                var written = ReadDictionaries(candidatePath, settings);
                if (!originalKeys.SetEquals(ES3.GetKeys(fileSettings)) || written.Count != data.Count ||
                    data.Any(pair => !written.TryGetValue(pair.Key, out var values) || values.Count != pair.Value.Count ||
                        pair.Value.Any(entry => !values.TryGetValue(entry.Key, out var value) || value != entry.Value)))
                    throw new InvalidDataException("The staged native save did not retain its original data.");
            }

            return RunSettlementFile.Commit(path, origin.Save, outcome, expected, ReadCandidate, UpdateCandidate) is { } committed &&
                Read(Name) is { } reopened && reopened.Stamp == committed && reopened.Progress == expected ? reopened : null;
        }

        public bool ReloadCommitted(NativeRunRead committed)
        {
            if (!PhotonNetwork.IsMasterClient || !StatsManager.instance || !RunManager.instance ||
                Read(Name)?.Stamp != committed.Stamp || SafePath(Name) is not { } path ||
                SaveSettings.GetValue(StatsManager.instance) is not string settings || LiveDictionaries() is not { } live)
                return false;
            var saved = ReadDictionaries(path, settings);
            string[] replaced = [NativeLoadoutDictionaries.Items, NativeLoadoutDictionaries.Batteries, NativeLoadoutDictionaries.Purchased,
                NativeLoadoutDictionaries.Health, NativeLoadoutDictionaries.InventorySlot(0), NativeLoadoutDictionaries.InventorySlot(1),
                NativeLoadoutDictionaries.InventorySlot(2)];
            if (replaced.Any(key => !live.ContainsKey(key) || !saved.ContainsKey(key)) || Read(Name)?.Stamp != committed.Stamp)
                return false;
            foreach (var key in replaced)
                ReplaceEntries(live[key], saved[key]);
            LoadStock.Invoke(StatsManager.instance, [Name, null]);
            return ActiveSlot.GetValue(StatsManager.instance) is string active && active == Name &&
                SaveReady.GetValue(StatsManager.instance) is true &&
                StatsManager.instance.GetRunStatLevel() == committed.Level &&
                StatsManager.instance.GetRunStatSaveLevel() == committed.Progress.SaveLevel;
        }
    }

    private static Dictionary<string, Dictionary<string, int>> ReadDictionaries(string path, string settings) =>
        ES3.Load<Dictionary<string, Dictionary<string, int>>>(Dictionaries, new ES3Settings(path, ES3.EncryptionType.AES, settings));

    private static string? SafePath(string slot)
    {
        if (!IsDisposableProfile() || !SafeSlot(slot))
            return null;
        var profile = StockRunSaveScope.ActiveRoot ?? Application.persistentDataPath;
        var saves = Path.Combine(profile, "saves");
        var folder = Path.Combine(saves, slot);
        var path = Path.Combine(folder, slot + ".es3");
        return ReparsePoint(profile) || ReparsePoint(saves) || ReparsePoint(folder) || ReparsePoint(path) ? null : path;
    }

    private static bool SafeSlot(string name) => name is { Length: > 0 and <= 96 } && name.All(
        c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-');

    private static bool ReparsePoint(string path) => ReadAttributes(path)?.HasFlag(FileAttributes.ReparsePoint) == true;

    private static FileAttributes? ReadAttributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
    private static bool TryNumber(string? input, out int number) => int.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out number);
    private delegate string? ReadRunStat(StatsManager stats, string folder, string file, string key);
}

internal sealed class NativeRunRead(RunSaveStamp stamp, NativeRunProgress progress)
{
    public RunSaveStamp Stamp { get; } = stamp;
    public NativeRunProgress Progress { get; } = progress;
    public int Level => Progress.Level;
    public int Currency => Progress.Currency;
    public int Haul => Progress.Haul;
    public int Lives => Progress.Lives;
}
