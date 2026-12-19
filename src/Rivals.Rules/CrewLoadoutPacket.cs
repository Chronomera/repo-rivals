using System.Text;

namespace Rivals.Rules;

public sealed class CrewLoadoutPacket
{
    public const int MaximumSize = 22000;
    private const int DigestOnly = -1;
    private static readonly Encoding WireEncoding = new UTF8Encoding(false, true);
    public PrivateRoom Room { get; }
    public Guid Crew { get; }
    public Guid Attempt { get; }
    public int Epoch { get; }
    public IReadOnlyList<SavedGear>? Manifest { get; }
    public CrewLoadoutChanges? Changes { get; }
    public string Digest { get; } = "";

    public CrewLoadoutPacket(PrivateRoom room, Guid crew, IEnumerable<SavedGear> manifest)
    {
        Room = room;
        Crew = crew;
        Manifest = Array.AsReadOnly(manifest.OrderBy(item => item.Key, StringComparer.Ordinal).ToArray());
    }

    public CrewLoadoutPacket(PrivateRoom room, Guid attempt, int epoch, CrewLoadoutChanges changes)
        : this(room, attempt, epoch, changes.Crew, changes.Digest)
    {
        Changes = changes;
    }

    public CrewLoadoutPacket(PrivateRoom room, Guid attempt, int epoch, Guid crew, string digest)
    {
        Room = room;
        Crew = crew;
        Attempt = attempt;
        Epoch = epoch;
        Digest = digest;
    }

    private bool Valid => Room.Encounter != Guid.Empty && Room.Id != Guid.Empty && Crew != Guid.Empty &&
        (Manifest is { } gear ? gear.Count <= CrewLoadoutChanges.MaximumGear && gear.All(item => item.Valid) &&
            gear.Select(item => item.Key).Distinct(StringComparer.Ordinal).Count() == gear.Count
            : Attempt != Guid.Empty && Epoch > 0 && new RunSaveStamp(Digest, Digest).Valid);

    public byte[] Encode()
    {
        if (!Valid)
            return [];
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data, WireEncoding);
        writer.Write((byte)1);
        writer.Write(Room.Encounter.ToByteArray());
        writer.Write(Room.Id.ToByteArray());
        writer.Write(Crew.ToByteArray());
        writer.Write(Attempt.ToByteArray());
        writer.Write(Epoch);
        if (Manifest is { } gear)
        {
            writer.Write(gear.Count);
            foreach (var item in gear)
            {
                writer.Write(item.Key);
                writer.Write(item.Charge);
            }
        }
        else if (Changes is { } changes)
        {
            writer.Write(changes.Health.Count);
            foreach (var member in changes.Health)
            {
                writer.Write(member.Member.ToByteArray());
                writer.Write(member.Health);
                writer.Write(member.Maximum);
            }
            writer.Write(changes.Gear.Count);
            foreach (var item in changes.Gear)
            {
                writer.Write(item.Key);
                writer.Write(item.Lost);
                writer.Write(item.Charge);
                writer.Write(item.EquippedBy.ToByteArray());
                writer.Write(item.Slot);
            }
        }
        else
        {
            writer.Write(DigestOnly);
            writer.Write(Digest);
        }
        writer.Flush();
        return data.Length <= MaximumSize ? data.ToArray() : [];
    }

    public static CrewLoadoutPacket? Decode(byte[] data, PrivateRoom room)
    {
        if (data.Length is < 73 or > MaximumSize)
            return null;
        using var stream = new MemoryStream(data);
        using var reader = new BinaryReader(stream, WireEncoding);
        try
        {
            if (reader.ReadByte() != 1 || ReadId() != room.Encounter || ReadId() != room.Id)
                return null;
            var crew = ReadId();
            var attempt = ReadId();
            var epoch = reader.ReadInt32();
            var count = reader.ReadInt32();
            CrewLoadoutPacket packet;
            if (attempt == Guid.Empty && epoch == 0 && count is >= 0 and <= CrewLoadoutChanges.MaximumGear)
            {
                var manifest = new SavedGear[count];
                for (var i = 0; i < manifest.Length; i++)
                    manifest[i] = new SavedGear(reader.ReadString(), reader.ReadInt32());
                packet = new CrewLoadoutPacket(room, crew, manifest);
            }
            else if (attempt != Guid.Empty && count == DigestOnly)
            {
                packet = new CrewLoadoutPacket(room, attempt, epoch, crew, reader.ReadString());
            }
            else if (attempt != Guid.Empty && count is > 0 and <= 6)
            {
                var health = new MemberHealth[count];
                for (var i = 0; i < health.Length; i++)
                    health[i] = new MemberHealth(ReadId(), reader.ReadInt32(), reader.ReadInt32());
                count = reader.ReadInt32();
                if (count is < 0 or > CrewLoadoutChanges.MaximumGear)
                    return null;
                var gear = new GearResult[count];
                for (var i = 0; i < gear.Length; i++)
                    gear[i] = new GearResult(reader.ReadString(), reader.ReadBoolean(), reader.ReadInt32(), ReadId(), reader.ReadInt32());
                packet = new CrewLoadoutPacket(room, attempt, epoch, new CrewLoadoutChanges(crew, health, gear));
            }
            else
                return null;
            return stream.Position == stream.Length && packet.Valid ? packet : null;
        }
        catch (Exception error) when (error is IOException or FormatException or ArgumentException)
        {
            return null;
        }

        Guid ReadId() => new(reader.ReadBytes(16));
    }
}
