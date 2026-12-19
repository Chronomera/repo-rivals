using System.Globalization;

namespace Rivals.Rules;

public readonly record struct SavedGear(string Key, int Charge)
{
    public string Asset => Key[..Key.LastIndexOf('/')];
    public bool Valid => Key is { Length: > 2 and <= 120 } && !Key.Any(char.IsControl) &&
        Key.IndexOf('/') > 0 && Key.IndexOf('/') == Key.LastIndexOf('/') &&
        int.TryParse(Key[(Key.IndexOf('/') + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out _) &&
        Charge is >= -1 and <= 100;
}

public readonly record struct GearResult(string Key, bool Lost, int Charge, Guid EquippedBy = default, int Slot = -1)
{
    public bool Valid => new SavedGear(Key, Charge).Valid &&
        (EquippedBy == Guid.Empty ? Slot == -1 : !Lost && Slot is >= 0 and <= 2) && (!Lost || Charge == -1);
}

public readonly record struct MemberHealth(Guid Member, int Health, int Maximum)
{
    public bool Valid => Member != Guid.Empty && Maximum is >= 1 and <= 10000 && Health >= 0 && Health <= Maximum;
}

public enum DepartureGearAction
{
    Keep,
    Take,
    LeaveAtDock
}

public static class DepartureGear
{
    public static DepartureGearAction Resolve(
        bool ownedByDepartingCrew, bool insideDepartingTruck, bool heldByDepartingCrew, bool heldByStayingCrew) =>
        heldByStayingCrew || (!insideDepartingTruck && !heldByDepartingCrew) ? DepartureGearAction.Keep :
        ownedByDepartingCrew ? DepartureGearAction.Take : DepartureGearAction.LeaveAtDock;
}

public sealed class GearCustody(Guid crew, SavedGear original)
{
    public Guid Crew { get; } = crew;
    public SavedGear Original { get; } = original;
    public Guid HolderCrew { get; private set; }
    public int Charge { get; private set; } = original.Charge;
    public bool Destroyed { get; private set; }
    private int? beforeTheft;

    public bool Observe(Guid holderCrew, int charge)
    {
        if (Destroyed || charge is < -1 or > 100)
            return false;
        if (holderCrew == Crew)
            beforeTheft = null;
        else if (holderCrew != Guid.Empty)
            beforeTheft ??= Charge;
        HolderCrew = holderCrew;
        Charge = charge;
        return true;
    }

    public void Destroy() => Destroyed = true;

    public GearResult Result(Guid ownerCarrier = default, int slot = -1) => Destroyed
        ? beforeTheft is { } recovered ? new(Original.Key, false, recovered) : new(Original.Key, true, -1)
        : new(Original.Key, false, Charge, ownerCarrier, slot);
}

public sealed class CrewLoadoutChanges
{
    public const int MaximumGear = 128;
    public Guid Crew { get; }
    public IReadOnlyList<MemberHealth> Health { get; }
    public IReadOnlyList<GearResult> Gear { get; }
    public bool Valid { get; }
    public string Digest { get; }

    public CrewLoadoutChanges(Guid crew, IEnumerable<MemberHealth> health, IEnumerable<GearResult> gear)
    {
        Crew = crew;
        Health = Array.AsReadOnly(health.OrderBy(entry => entry.Member).ToArray());
        Gear = Array.AsReadOnly(gear.OrderBy(entry => entry.Key, StringComparer.Ordinal).ToArray());
        var members = Health.Select(entry => entry.Member).ToHashSet();
        var equipped = Gear.Where(entry => entry.EquippedBy != Guid.Empty).ToArray();
        Valid = Crew != Guid.Empty && Health.Count is > 0 and <= 6 && Health.All(entry => entry.Valid) &&
            members.Count == Health.Count && Gear.Count <= MaximumGear && Gear.All(entry => entry.Valid) &&
            Gear.Select(entry => entry.Key).Distinct(StringComparer.Ordinal).Count() == Gear.Count &&
            equipped.All(entry => members.Contains(entry.EquippedBy)) &&
            equipped.Select(entry => (entry.EquippedBy, entry.Slot)).Distinct().Count() == equipped.Length;
        Digest = Valid ? ComputeDigest() : "";
    }

    private string ComputeDigest()
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(Crew.ToByteArray());
        writer.Write(Health.Count);
        foreach (var member in Health)
        {
            writer.Write(member.Member.ToByteArray());
            writer.Write(member.Health);
            writer.Write(member.Maximum);
        }
        writer.Write(Gear.Count);
        foreach (var item in Gear)
        {
            writer.Write(item.Key);
            writer.Write(item.Lost);
            writer.Write(item.Charge);
            writer.Write(item.EquippedBy.ToByteArray());
            writer.Write(item.Slot);
        }
        writer.Flush();
        bytes.Position = 0;
        return RunSaveStamp.Digest(bytes);
    }
}

public static class NativeLoadoutDictionaries
{
    public const string Health = "playerHealth";
    public const string Items = "item";
    public const string Batteries = "itemStatBattery";
    public const string Purchased = "itemsPurchased";
    public static string InventorySlot(int slot) => "playerInventorySpot" + (slot + 1).ToString(CultureInfo.InvariantCulture);

    public static SavedGear[]? ReadGear(IReadOnlyDictionary<string, Dictionary<string, int>> data)
    {
        if (!data.TryGetValue(Items, out var items) || !data.TryGetValue(Batteries, out var batteries) ||
            items.Count > CrewLoadoutChanges.MaximumGear)
            return null;
        var gear = items.Keys.Select(key => new SavedGear(key, batteries.TryGetValue(key, out var charge) ? charge : -1))
            .OrderBy(item => item.Key, StringComparer.Ordinal).ToArray();
        return gear.All(item => item.Valid) ? gear : null;
    }

    public static bool Apply(Dictionary<string, Dictionary<string, int>> data, CrewSettlement settlement,
        CrewLoadoutChanges changes, IReadOnlyDictionary<Guid, string> nativeMembers, Func<string, int> inventoryHash)
    {
        if (!settlement.Valid || !changes.Valid || settlement.Crew != changes.Crew || settlement.LoadoutDigest != changes.Digest ||
            nativeMembers.Count != changes.Health.Count || !changes.Health.All(member => nativeMembers.ContainsKey(member.Member)) ||
            nativeMembers.Values.Any(string.IsNullOrWhiteSpace) ||
            nativeMembers.Values.Distinct(StringComparer.Ordinal).Count() != nativeMembers.Count ||
            ReadGear(data) is not { } originals || !originals.Select(item => item.Key).SequenceEqual(changes.Gear.Select(item => item.Key)) ||
            !data.TryGetValue(Health, out var health) || !data.TryGetValue(Purchased, out var purchased))
            return false;

        var slots = Enumerable.Range(0, 3).Select(slot => data.GetValueOrDefault(InventorySlot(slot))).ToArray();
        if (slots.Any(slot => slot is null) ||
            originals.Select(item => inventoryHash(item.Key)).Distinct().Count() != originals.Length ||
            changes.Gear.Any(item => item.EquippedBy != Guid.Empty && inventoryHash(item.Key) == -1))
            return false;

        foreach (var member in changes.Health)
        {
            var native = nativeMembers[member.Member];
            health[native] = member.Health;
            foreach (var slot in slots)
                slot!.Remove(native);
        }

        var items = data[Items];
        var batteries = data[Batteries];
        foreach (var item in changes.Gear)
        {
            if (item.Lost)
            {
                items.Remove(item.Key);
                batteries.Remove(item.Key);
                var asset = new SavedGear(item.Key, -1).Asset;
                if (purchased.TryGetValue(asset, out var count) && count > 1)
                    purchased[asset] = count - 1;
                else
                    purchased.Remove(asset);
                continue;
            }

            if (item.Charge >= 0)
                batteries[item.Key] = item.Charge;
            if (item.EquippedBy != Guid.Empty)
                slots[item.Slot]![nativeMembers[item.EquippedBy]] = inventoryHash(item.Key);
        }
        return true;
    }
}
