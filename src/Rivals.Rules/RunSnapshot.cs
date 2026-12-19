using System.Text;

namespace Rivals.Rules;

public readonly record struct RunSlot(Guid Instance, Guid Holder, int Slot, string ItemType, int Charge);
public readonly record struct RunMember(Guid Id, int Health, int HealthUpgrade, int StrengthUpgrade);

// A normalized comparison fixture for the adapter tests. IDs are assigned by the origin;
// the save adapter must expand this contract before using it for real runs.
public sealed class RunSnapshot
{
    private const int Version = 1;
    private const int MaximumEntries = 4096;

    public RunSnapshot(Guid origin, int revision, int level, int currency, int haul, int lives, int stationCharge,
        IEnumerable<string> mapHistory, IEnumerable<RunMember> members, IEnumerable<RunSlot> equipment)
    {
        Origin = origin != Guid.Empty ? origin : throw new ArgumentException("Origin run ID is required.", nameof(origin));
        Revision = revision;
        Level = level;
        Currency = currency;
        Haul = haul;
        Lives = lives;
        StationCharge = stationCharge;
        MapHistory = Array.AsReadOnly(mapHistory.ToArray());
        Members = Array.AsReadOnly(members.OrderBy(member => member.Id).ToArray());
        Equipment = Array.AsReadOnly(equipment.OrderBy(item => item.Instance).ToArray());

        var roster = Members.Select(member => member.Id).ToHashSet();
        if (roster.Count != Members.Count || roster.Contains(Guid.Empty) || Equipment.Any(item => item.Instance == Guid.Empty ||
            (item.Holder != Guid.Empty && !roster.Contains(item.Holder))) ||
            Equipment.Select(item => item.Instance).Distinct().Count() != Equipment.Count ||
            Equipment.Select(item => (item.Holder, item.Slot)).Distinct().Count() != Equipment.Count)
            throw new ArgumentException("The snapshot has duplicate IDs or slots, or foreign holders.");
    }

    public Guid Origin { get; }
    public int Revision { get; }
    public int Level { get; }
    public int Currency { get; }
    public int Haul { get; }
    public int Lives { get; }
    public int StationCharge { get; }
    public IReadOnlyList<string> MapHistory { get; }
    public IReadOnlyList<RunMember> Members { get; }
    public IReadOnlyList<RunSlot> Equipment { get; }

    public string Fingerprint()
    {
        using var buffer = new MemoryStream();
        Write(buffer);
        buffer.Position = 0;
        return RunSaveStamp.Digest(buffer);
    }

    // This is the fixture format. Native game files are inspected by the stock reader.
    public void Write(Stream target)
    {
        using var output = new BinaryWriter(target, Encoding.UTF8, leaveOpen: true);
        output.Write(Version);
        output.Write(Origin.ToByteArray());
        output.Write(Revision);
        output.Write(Level);
        output.Write(Currency);
        output.Write(Haul);
        output.Write(Lives);
        output.Write(StationCharge);
        output.Write(MapHistory.Count);
        foreach (var map in MapHistory) output.Write(map);

        output.Write(Members.Count);
        foreach (var member in Members)
        {
            output.Write(member.Id.ToByteArray());
            output.Write(member.Health);
            output.Write(member.HealthUpgrade);
            output.Write(member.StrengthUpgrade);
        }

        output.Write(Equipment.Count);
        foreach (var item in Equipment)
        {
            output.Write(item.Instance.ToByteArray());
            output.Write(item.Holder.ToByteArray());
            output.Write(item.Slot);
            output.Write(item.ItemType);
            output.Write(item.Charge);
        }

    }

    public static RunSnapshot Read(Stream source)
    {
        using var input = new BinaryReader(source, Encoding.UTF8, leaveOpen: true);
        if (input.ReadInt32() != Version)
            throw new InvalidDataException("Unknown fixture save version.");

        var origin = ReadId();
        var revision = input.ReadInt32();
        var level = input.ReadInt32();
        var currency = input.ReadInt32();
        var haul = input.ReadInt32();
        var lives = input.ReadInt32();
        var station = input.ReadInt32();
        var maps = ReadEntries(input.ReadString);
        var members = ReadEntries(() => new RunMember(ReadId(), input.ReadInt32(), input.ReadInt32(), input.ReadInt32()));
        var slots = ReadEntries(() => new RunSlot(ReadId(), ReadId(), input.ReadInt32(), input.ReadString(), input.ReadInt32()));
        if (input.BaseStream.ReadByte() != -1)
            throw new InvalidDataException("Trailing bytes in fixture save.");

        return new RunSnapshot(origin, revision, level, currency, haul, lives, station, maps, members, slots);

        Guid ReadId()
        {
            var bytes = input.ReadBytes(16);
            return bytes.Length == 16 ? new Guid(bytes) : throw new EndOfStreamException();
        }

        TValue[] ReadEntries<TValue>(Func<TValue> read)
        {
            var count = input.ReadInt32();
            if (count is < 0 or > MaximumEntries)
                throw new InvalidDataException("Invalid fixture save entry count.");

            var entries = new TValue[count];
            for (var index = 0; index < count; index++)
                entries[index] = read();
            return entries;
        }
    }
}
