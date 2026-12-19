namespace Rivals.Rules;

public enum TruckPacketKind : byte { Start = 1, Latch, Death, Transition, Abort, Acknowledge, Inventory, Execute }

// All IDs are scoped to an encounter. Photon authenticates the actual sending actor.
public sealed class TruckDeparturePacket(DepartureKey key, int epoch, int sequence, TruckPacketKind kind,
    IEnumerable<StowawayObjects>? stowaways = null, DeathEvidence? death = null)
{
    private const int Magic = 0x52565431;
    private const byte Version = 1;
    public const int MaxBytes = 8192;
    public DepartureKey Key { get; } = key;
    public int Epoch { get; } = epoch;
    public int Sequence { get; } = sequence;
    public TruckPacketKind Kind { get; } = kind;
    public IReadOnlyList<StowawayObjects> Stowaways { get; } = Array.AsReadOnly((stowaways ?? Array.Empty<StowawayObjects>()).ToArray());
    public DeathEvidence? Death { get; } = death;

    public DepartureEvent? ToEvent()
    {
        var eventKind = Kind switch
        {
            TruckPacketKind.Latch => DepartureEventKind.Latched,
            TruckPacketKind.Death => DepartureEventKind.DeathConfirmed,
            TruckPacketKind.Transition => DepartureEventKind.Transition,
            TruckPacketKind.Abort => DepartureEventKind.Aborted,
            _ => (DepartureEventKind?)null
        };
        return eventKind.HasValue && Valid() ? new DepartureEvent(Key, Epoch, Sequence, eventKind.Value,
            Stowaways.Select(s => s.Life), Death) : null;
    }

    public byte[] Encode()
    {
        if (!Valid())
            throw new InvalidDataException("Invalid truck departure message.");

        using var bytes = new MemoryStream();
        using var output = new BinaryWriter(bytes);
        output.Write(Magic);
        output.Write(Version);
        output.Write((byte)Kind);
        output.Write(Key.Encounter.ToByteArray());
        output.Write(Key.Truck.ToByteArray());
        output.Write(Key.Attempt.ToByteArray());
        output.Write(Epoch);
        output.Write(Sequence);
        if (Kind is TruckPacketKind.Latch or TruckPacketKind.Inventory)
        {
            output.Write((byte)Stowaways.Count);
            foreach (var occupant in Stowaways)
            {
                WriteLife(occupant.Life);
                output.Write(occupant.Avatar);
                output.Write(occupant.Head);
                output.Write((byte)occupant.Drops.Count);
                foreach (var id in occupant.Drops)
                    output.Write(id);
            }
        }
        else if (Death is { } proof)
        {
            WriteLife(proof.Life);
            output.Write(proof.RecoverableHead.ToByteArray());
        }

        output.Flush();
        return bytes.ToArray();
        void WriteLife(Life life)
        {
            output.Write(life.Member.ToByteArray());
            output.Write(life.Revision);
        }
    }

    public static TruckDeparturePacket? Decode(byte[] data)
    {
        if (data.Length is < 62 or > MaxBytes)
            return null;

        try
        {
            using var bytes = new MemoryStream(data, writable: false);
            using var input = new BinaryReader(bytes);
            if (input.ReadInt32() != Magic || input.ReadByte() != Version)
                return null;

            var kind = (TruckPacketKind)input.ReadByte();
            var key = new DepartureKey(ReadId(), ReadId(), ReadId());
            var epoch = input.ReadInt32();
            var sequence = input.ReadInt32();
            var victims = new List<StowawayObjects>();
            DeathEvidence? proof = null;
            if (kind is TruckPacketKind.Latch or TruckPacketKind.Inventory)
            {
                var count = input.ReadByte();
                if (count > 64) return null;
                for (var i = 0; i < count; i++)
                {
                    var life = ReadLife();
                    var avatar = input.ReadInt32();
                    var head = input.ReadInt32();
                    var drops = input.ReadByte();
                    if (drops > 16) return null;
                    var ids = new int[drops];
                    for (var j = 0; j < drops; j++) ids[j] = input.ReadInt32();
                    victims.Add(new StowawayObjects(life, avatar, head, ids));
                }
            }
            else if (kind == TruckPacketKind.Death)
                proof = new DeathEvidence(ReadLife(), true, true, ReadId());

            var packet = new TruckDeparturePacket(key, epoch, sequence, kind, victims, proof);
            return bytes.Position == bytes.Length && packet.Valid() ? packet : null;
            Guid ReadId() => new(input.ReadBytes(16));
            Life ReadLife() => new(ReadId(), input.ReadInt32());
        }
        catch (Exception error) when (error is IOException or ArgumentException) { return null; }
    }

    private bool Valid() => Key.Encounter != Guid.Empty && Key.Truck != Guid.Empty && Key.Attempt != Guid.Empty && Epoch > 0 &&
        (Kind == TruckPacketKind.Start ? Sequence == 0 : Kind is TruckPacketKind.Inventory or TruckPacketKind.Execute ? Sequence == 1 : Sequence is > 0 and <= 66) &&
        (Kind is TruckPacketKind.Latch or TruckPacketKind.Inventory ? Stowaways.Count <= 64 &&
            (Kind != TruckPacketKind.Inventory || Stowaways.Count == 1) && Stowaways.All(s => s.Valid && Known(s.Life)) &&
            Stowaways.Select(s => s.Life.Member).Distinct().Count() == Stowaways.Count : Stowaways.Count == 0) &&
        (Kind == TruckPacketKind.Death ? Death is { Complete: true } proof && Known(proof.Life) : Death is null) &&
        Kind is >= TruckPacketKind.Start and <= TruckPacketKind.Execute;

    private static bool Known(Life life) => life.Member != Guid.Empty && life.Revision >= 0;
}
