namespace Rivals.Rules;

public sealed record CrewExtractionPacket(Guid Encounter, Guid Room, int Epoch, int Sequence, int Point,
    CrewExtractionAction Action, Guid Actor, int Amount, int SurplusView, IReadOnlyList<ExtractionLoot> Loot)
{
    public const int MaximumHaul = 100_000_000;
    public const int MaximumLoot = 256;
    public const int BonusPoint = int.MaxValue;
    public const int FullPayout = 10_000;
    public const int MaximumPayoutFactor = 20 * FullPayout;
    public const int MaximumShipments = 32;
    private const int HeaderSize = 73;

    public bool Valid => Encounter != Guid.Empty && Room != Guid.Empty && Epoch > 0 && Sequence > 0 &&
        Point > 0 && Loot is not null && Action switch
        {
            CrewExtractionAction.Open or CrewExtractionAction.Cancel => Actor != Guid.Empty && Amount == 0 &&
                SurplusView == 0 && Loot.Count == 0,
            CrewExtractionAction.Sample => Actor == Guid.Empty && Amount is >= 0 and <= MaximumHaul &&
                SurplusView == 0 && Loot.Count == 0,
            CrewExtractionAction.Reserve => Actor == Guid.Empty && Amount == 0 && SurplusView == 0 &&
                Loot.Count is > 0 and <= MaximumLoot && Loot.All(item => item.Valid) &&
                Loot.Select(item => item.View).Distinct().Count() == Loot.Count,
            CrewExtractionAction.Credit => Actor == Guid.Empty && Amount is >= 0 and <= MaximumHaul &&
                (Amount == 0 ? SurplusView == 0 : SurplusView > 0) && Loot.Count == 0,
            CrewExtractionAction.BonusReserve or CrewExtractionAction.TramReserve => OptionalCargo && Amount == 0 && SurplusView == 0,
            // For these events the amount is a payout factor in basis points, and the surplus slot carries the shipment index.
            CrewExtractionAction.ShipmentReserve => OptionalCargo && Amount is >= 0 and <= MaximumPayoutFactor &&
                SurplusView is >= 0 and < MaximumShipments,
            CrewExtractionAction.TramScaledReserve => OptionalCargo && Amount is >= 0 and <= MaximumPayoutFactor && SurplusView == 0,
            CrewExtractionAction.BonusCredit => Point == BonusPoint && Actor == Guid.Empty && Amount == 0 &&
                SurplusView == 0 && Loot.Count == 0,
            CrewExtractionAction.TramCredit => Point == BonusPoint && Actor != Guid.Empty && Amount == 0 &&
                SurplusView == 0 && Loot.Count == 0,
            CrewExtractionAction.ShipmentCredit => Point == BonusPoint && Actor == Guid.Empty && Amount == 0 &&
                SurplusView is >= 0 and < MaximumShipments && Loot.Count == 0,
            _ => false
        };

    private bool OptionalCargo => Point == BonusPoint && Actor != Guid.Empty && Loot.Count is > 0 and <= MaximumLoot &&
        Loot.All(item => item.Valid && !item.Container) && Loot.Select(item => item.View).Distinct().Count() == Loot.Count;

    public byte[] Encode()
    {
        if (!Valid)
            throw new InvalidOperationException("Invalid extraction event.");
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(Encounter.ToByteArray());
        writer.Write(Room.ToByteArray());
        writer.Write(Epoch);
        writer.Write(Sequence);
        writer.Write(Point);
        writer.Write((byte)Action);
        writer.Write(Actor.ToByteArray());
        writer.Write(Amount);
        writer.Write(SurplusView);
        writer.Write(Loot.Count);
        foreach (var item in Loot)
        {
            writer.Write(item.View);
            writer.Write(item.Dollars);
            writer.Write(item.Container ? (byte)1 : (byte)0);
        }
        return bytes.ToArray();
    }

    public static CrewExtractionPacket? Decode(byte[] data)
    {
        if (data.Length < HeaderSize || data.Length > HeaderSize + MaximumLoot * 9)
            return null;
        using var bytes = new MemoryStream(data, writable: false);
        using var reader = new BinaryReader(bytes);
        var encounter = new Guid(reader.ReadBytes(16));
        var room = new Guid(reader.ReadBytes(16));
        var epoch = reader.ReadInt32();
        var sequence = reader.ReadInt32();
        var point = reader.ReadInt32();
        var action = (CrewExtractionAction)reader.ReadByte();
        var actor = new Guid(reader.ReadBytes(16));
        var amount = reader.ReadInt32();
        var surplusView = reader.ReadInt32();
        var count = reader.ReadInt32();
        if (count < 0 || count > MaximumLoot || data.Length != HeaderSize + count * 9)
            return null;
        var loot = new ExtractionLoot[count];
        for (var i = 0; i < count; i++)
        {
            var view = reader.ReadInt32();
            var dollars = reader.ReadInt32();
            var container = reader.ReadByte();
            if (container > 1)
                return null;
            loot[i] = new ExtractionLoot(view, dollars, container == 1);
        }
        var packet = new CrewExtractionPacket(encounter, room, epoch, sequence, point, action, actor, amount, surplusView, Array.AsReadOnly(loot));
        return packet.Valid ? packet : null;
    }
}
