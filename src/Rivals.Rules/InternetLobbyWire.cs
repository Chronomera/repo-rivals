using System.Text;

namespace Rivals.Rules;

public static class InternetLobbyWire
{
    public const int MaxBytes = 16384;
    private const int Magic = 0x524E4554;
    private const byte Revision = 1;
    private const byte Report = 1;
    private const byte State = 2;
    private const byte InviteCheck = 3;
    private const byte InviteMods = 4;
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    public static byte[] Encode(InternetLobbyReport report) => Write(Report, writer =>
    {
        WriteId(writer, report.Secret);
        writer.Write(report.Compatibility);
        writer.Write(report.Origin is not null);
        if (report.Origin is { } origin)
        {
            writer.Write(origin.RoomSeal);
            writer.Write(origin.Region);
            writer.Write(origin.Owner);
            writer.Write(origin.Mission.Asset);
            writer.Write(origin.Mission.Difficulty);
            writer.Write((byte)origin.Seats.Length);
            foreach (var seat in origin.Seats)
            {
                writer.Write(seat.Steam);
                writer.Write(seat.Photon);
            }
        }
        writer.Write(report.Exit.HasValue);
        if (report.Exit is { } exit)
        {
            WriteId(writer, exit.Ticket);
            writer.Write(exit.Seconds);
        }
        writer.Write(report.Ready.HasValue);
        if (report.Ready is { } ready)
        {
            WriteId(writer, report.Encounter);
            WriteReady(writer, ready);
            writer.Write(report.Armed);
        }
    });

    public static InternetLobbyReport? DecodeReport(byte[] packet) => Read(packet, Report, reader =>
    {
        var secret = ReadId(reader);
        var compatibility = reader.ReadString();
        InternetLobby? origin = null;
        if (reader.ReadBoolean())
        {
            var seal = reader.ReadString();
            var region = reader.ReadString();
            var owner = reader.ReadUInt64();
            var mission = new StockMissionSpec(reader.ReadString(), reader.ReadInt32());
            var count = reader.ReadByte();
            if (count is < 1 or > 6)
                return null;
            var seats = new InternetLobbySeat[count];
            for (var i = 0; i < seats.Length; i++)
                seats[i] = new InternetLobbySeat(reader.ReadUInt64(), reader.ReadString());
            origin = new InternetLobby(seal, region, owner, mission, seats);
        }
        InternetQueueExit? exit = reader.ReadBoolean() ? new InternetQueueExit(ReadId(reader), reader.ReadInt32()) : null;
        var hasReady = reader.ReadBoolean();
        var encounter = hasReady ? ReadId(reader) : Guid.Empty;
        FixtureReadiness? ready = hasReady ? ReadReady(reader) : null;
        var report = new InternetLobbyReport(secret, compatibility, origin, exit, encounter, ready, hasReady && reader.ReadBoolean());
        return report.Valid ? report : null;
    });

    public static byte[] Encode(InternetLobbyState state) => Write(State, writer =>
    {
        writer.Write((byte)state.Status);
        writer.Write(state.Plan);
        writer.Write((byte)state.Receipts.Length);
        foreach (var ready in state.Receipts)
            WriteReady(writer, ready);
    });

    public static InternetLobbyState? DecodeState(byte[] packet) => Read(packet, State, reader =>
    {
        var status = (InternetLobbyStatus)reader.ReadByte();
        var plan = reader.ReadString();
        var count = reader.ReadByte();
        var matched = status is InternetLobbyStatus.Matched or InternetLobbyStatus.Released;
        if (status > InternetLobbyStatus.Expired || (matched ? plan.Length == 0 : plan.Length != 0 || count != 0) ||
            count > RivalCrewRoster.Capacity)
            return null;
        var receipts = new FixtureReadiness[count];
        for (var i = 0; i < receipts.Length; i++)
            receipts[i] = ReadReady(reader);
        return new InternetLobbyState(status, plan, receipts);
    });

    public static byte[] Encode(InviteCompatibility check) => Write(InviteCheck, writer =>
    {
        WriteId(writer, check.Secret);
        writer.Write(check.GameBuild);
        writer.Write(check.Fingerprint);
        writer.Write(check.Region);
        WriteId(writer, check.Consent);
    });

    public static InviteCompatibility? DecodeInviteCompatibility(byte[] packet) => Read(packet, InviteCheck, reader =>
    {
        var check = new InviteCompatibility(ReadId(reader), reader.ReadString(), reader.ReadString(), reader.ReadString(), ReadId(reader));
        return check.Valid ? check : null;
    });

    public static byte[] Encode(InviteModList list) => Write(InviteMods, writer =>
    {
        WriteId(writer, list.Secret);
        WriteId(writer, list.SenderConsent);
        WriteId(writer, list.RecipientConsent);
        writer.Write((ushort)list.Plugins.Length);
        foreach (var mod in list.Plugins)
        {
            writer.Write(mod.Id);
            writer.Write(mod.Version);
            writer.Write(mod.BinaryDigest);
        }
    });

    public static InviteModList? DecodeInviteMods(byte[] packet) => Read(packet, InviteMods, reader =>
    {
        var secret = ReadId(reader);
        var sender = ReadId(reader);
        var recipient = ReadId(reader);
        var count = reader.ReadUInt16();
        if (count is 0 or > InviteModList.MaximumPlugins)
            return null;
        var mods = new LoadedMod[count];
        for (var i = 0; i < mods.Length; i++)
            mods[i] = new LoadedMod(reader.ReadString(), reader.ReadString(), reader.ReadString());
        var list = new InviteModList(secret, sender, recipient, mods);
        return list.Valid ? list : null;
    });

    private static byte[] Write(byte kind, Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Utf8);
        writer.Write(Magic);
        writer.Write(Revision);
        writer.Write(kind);
        write(writer);
        writer.Flush();
        return stream.Length <= MaxBytes ? stream.ToArray() : throw new InvalidDataException("Internet lobby message is too large.");
    }

    private static T? Read<T>(byte[] packet, byte kind, Func<BinaryReader, T?> read) where T : class
    {
        if (packet.Length is < 6 or > MaxBytes || packet[5] != kind)
            return null;
        using var stream = new MemoryStream(packet, writable: false);
        using var reader = new BinaryReader(stream, Utf8);
        try
        {
            if (reader.ReadInt32() != Magic || reader.ReadByte() != Revision || reader.ReadByte() != kind)
                return null;
            var decoded = read(reader);
            return stream.Position == stream.Length ? decoded : null;
        }
        catch (Exception error) when (error is IOException or ArgumentException or FormatException)
        {
            return null;
        }
    }

    private static void WriteId(BinaryWriter writer, Guid id) => writer.Write(id.ToByteArray());
    private static Guid ReadId(BinaryReader reader) => new(reader.ReadBytes(16));

    private static void WriteReady(BinaryWriter writer, FixtureReadiness receipt)
    {
        WriteId(writer, receipt.Member);
        WriteId(writer, receipt.Process);
        writer.Write(receipt.RoomSeal);
        writer.Write(receipt.Save.FileDigest ?? "");
        writer.Write(receipt.Save.StateDigest ?? "");
        writer.Write(receipt.Quota.Points);
        writer.Write(receipt.Quota.PerPoint);
        foreach (var count in receipt.Budget.Counts)
            writer.Write(count);
    }

    private static FixtureReadiness ReadReady(BinaryReader reader)
    {
        var member = ReadId(reader);
        var process = ReadId(reader);
        var seal = reader.ReadString();
        var file = reader.ReadString();
        var state = reader.ReadString();
        var save = file.Length == 0 && state.Length == 0 ? default : new RunSaveStamp(file, state);
        var quota = new CrewQuota(reader.ReadInt32(), reader.ReadInt32());
        var counts = new int[12];
        for (var i = 0; i < counts.Length; i++)
            counts[i] = reader.ReadInt32();
        return new FixtureReadiness(member, process, seal, save, quota, MissionBudget.FromCounts(counts));
    }
}
