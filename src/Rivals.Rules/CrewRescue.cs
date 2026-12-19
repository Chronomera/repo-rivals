namespace Rivals.Rules;

public enum TruckBeamTarget { None, Friendly, Hostile }

public readonly record struct CrewBeamPulse(Guid Encounter, Guid Room, Guid TruckCrew, int TargetView, TruckBeamTarget Effect)
{
    public const int Size = 53;
    public bool Valid => Encounter != Guid.Empty && Room != Guid.Empty && TruckCrew != Guid.Empty &&
        TargetView > 0 && Effect is TruckBeamTarget.Friendly or TruckBeamTarget.Hostile;

    public byte[] Encode()
    {
        using var bytes = new MemoryStream(Size);
        using var writer = new BinaryWriter(bytes);
        writer.Write(Encounter.ToByteArray());
        writer.Write(Room.ToByteArray());
        writer.Write(TruckCrew.ToByteArray());
        writer.Write(TargetView);
        writer.Write((byte)Effect);
        return bytes.ToArray();
    }

    public static CrewBeamPulse? Decode(byte[] bytes, PrivateRoom room)
    {
        if (bytes.Length != Size)
            return null;
        using var reader = new BinaryReader(new MemoryStream(bytes));
        var pulse = new CrewBeamPulse(new Guid(reader.ReadBytes(16)), new Guid(reader.ReadBytes(16)),
            new Guid(reader.ReadBytes(16)), reader.ReadInt32(), (TruckBeamTarget)reader.ReadByte());
        return pulse.Valid && pulse.Encounter == room.Encounter && pulse.Room == room.Id ? pulse : null;
    }
}

public static class CrewRescue
{
    public static TruckBeamTarget Beam(Guid truckCrew, Guid targetCrew, bool inside, bool alive, bool open, bool pulsed) =>
        !inside || !alive || !open || pulsed || truckCrew == Guid.Empty || targetCrew == Guid.Empty ? TruckBeamTarget.None :
        truckCrew == targetCrew ? TruckBeamTarget.Friendly : TruckBeamTarget.Hostile;

    public static int BeamAmount(int moon) => moon >= 2 ? 25 : moon == 1 ? 35 : 50;

    public static bool FullyDowned(IEnumerable<LifeState> crew)
    {
        var lives = crew.ToArray();
        return lives.Length > 0 && lives.All(life => life == LifeState.Dead);
    }
}
