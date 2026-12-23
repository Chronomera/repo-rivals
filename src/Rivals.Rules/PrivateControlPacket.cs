using System.Text;

namespace Rivals.Rules;

public enum PrivateControlKind : byte
{
    Arrived = 1, OriginSeal, ReturnSeal, ReopenRequest, CheckpointSeen, ArmMaster, MasterArmed, ContinuitySeen, ReturnRoute, ParkedReturnRoute,
    MissionLoaded, MissionTruckReady, WorldOffered, WorldStaged, TruckSiteOffered, TruckSiteReady, TruckSiteReleased,
    ShopOffered, ShopReady, ShopTravel, ShopLoaded, ReturnRouteSeen,
    MissionRefused, MissionReleased, MissionRollback, MissionRollbackReady, MissionRollbackStart,
    CrewWipeAccepted = 30, CrewSurrenderOpened, CrewSurrenderBallot, CrewSurrenderStarted, CrewSurrenderClosed, CrewSurrenderAccepted,
    ReconnectCheck, ReconnectSeen, ReconnectRelease
}

// The actor identity is obtained from Photon, never from these bytes. Save seals include
// neither a save payload nor a filesystem path.
public readonly record struct PrivateControlPacket(PrivateControlKind Kind, Guid Encounter, Guid Room, Guid Action,
    int Epoch = 0, string Digest = "", RunSaveStamp Save = default, Guid Target = default, int ValuableView = 0, int EnemyView = 0,
    CrewEntranceSite TruckSite = default, string Shop = "", int Level = -1, int VoteRevision = 0, bool VoteYes = false, int VoteTime = 0,
    int LedgerRevision = 0)
{
    private const int Magic = 0x52565231;
    private const byte Revision = 1;
    public const int MaxBytes = 256;

    public byte[] Encode()
    {
        if (!Valid())
            throw new InvalidDataException("Invalid private control message.");

        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(Revision);
        writer.Write((byte)Kind);
        writer.Write(Encounter.ToByteArray());
        writer.Write(Room.ToByteArray());
        writer.Write(Action.ToByteArray());
        switch (Kind)
        {
            case PrivateControlKind.Arrived or PrivateControlKind.MissionLoaded or PrivateControlKind.MissionTruckReady:
            case PrivateControlKind.ShopReady or PrivateControlKind.ShopTravel or PrivateControlKind.ShopLoaded:
            case PrivateControlKind.MissionRefused or PrivateControlKind.MissionReleased or PrivateControlKind.MissionRollback or
                PrivateControlKind.MissionRollbackReady or PrivateControlKind.MissionRollbackStart:
                writer.Write(Digest);
                break;
            case PrivateControlKind.ShopOffered:
                writer.Write(Level);
                writer.Write(Digest);
                writer.Write(Shop);
                break;
            case PrivateControlKind.OriginSeal:
            case PrivateControlKind.ReturnSeal:
                writer.Write(Save.FileDigest);
                writer.Write(Save.StateDigest);
                break;
            case PrivateControlKind.CheckpointSeen or PrivateControlKind.ContinuitySeen or PrivateControlKind.WorldStaged or PrivateControlKind.WorldOffered:
                writer.Write(Epoch);
                writer.Write(Digest);
                if (Kind == PrivateControlKind.WorldOffered)
                {
                    writer.Write(ValuableView);
                    writer.Write(EnemyView);
                    writer.Write(Target.ToByteArray());
                }
                break;
            case PrivateControlKind.ArmMaster:
            case PrivateControlKind.MasterArmed:
                writer.Write(Epoch);
                break;
            case PrivateControlKind.ReconnectCheck or PrivateControlKind.ReconnectSeen or PrivateControlKind.ReconnectRelease:
                writer.Write(Epoch);
                writer.Write(LedgerRevision);
                writer.Write(Digest);
                break;
            case PrivateControlKind.CrewWipeAccepted or PrivateControlKind.CrewSurrenderOpened or PrivateControlKind.CrewSurrenderBallot or
                PrivateControlKind.CrewSurrenderStarted or PrivateControlKind.CrewSurrenderClosed or PrivateControlKind.CrewSurrenderAccepted:
                writer.Write(Epoch);
                writer.Write(Target.ToByteArray());
                if (Kind == PrivateControlKind.CrewSurrenderBallot)
                {
                    writer.Write(VoteRevision);
                    writer.Write(VoteYes);
                }
                else if (Kind is PrivateControlKind.CrewSurrenderStarted or PrivateControlKind.CrewSurrenderAccepted)
                {
                    writer.Write(VoteRevision);
                    writer.Write(VoteTime);
                }
                else if (Kind == PrivateControlKind.CrewSurrenderOpened)
                    writer.Write(VoteRevision);
                break;
            case PrivateControlKind.ReturnRoute or PrivateControlKind.ParkedReturnRoute:
            case PrivateControlKind.ReturnRouteSeen:
                writer.Write(Target.ToByteArray());
                break;
            case PrivateControlKind.TruckSiteOffered or PrivateControlKind.TruckSiteReady or PrivateControlKind.TruckSiteReleased:
                writer.Write(TruckSite.AnchorView);
                writer.Write(TruckSite.InteriorSide);
                writer.Write(TruckSite.FloorMillimetres);
                writer.Write(Digest);
                break;
        }

        writer.Flush();
        return bytes.ToArray();
    }

    public static PrivateControlPacket? Decode(byte[] data)
    {
        if (data.Length is < 54 or > MaxBytes)
            return null;

        try
        {
            using var bytes = new MemoryStream(data, writable: false);
            using var reader = new BinaryReader(bytes, new UTF8Encoding(false, true));
            if (reader.ReadInt32() != Magic || reader.ReadByte() != Revision)
                return null;

            var message = new PrivateControlPacket((PrivateControlKind)reader.ReadByte(), ReadId(), ReadId(), ReadId());
            message = message.Kind switch
            {
                PrivateControlKind.Arrived or PrivateControlKind.MissionLoaded or PrivateControlKind.MissionTruckReady or
                    PrivateControlKind.ShopReady or PrivateControlKind.ShopTravel or PrivateControlKind.ShopLoaded or
                    PrivateControlKind.MissionRefused or PrivateControlKind.MissionReleased or PrivateControlKind.MissionRollback or
                    PrivateControlKind.MissionRollbackReady or PrivateControlKind.MissionRollbackStart => message with { Digest = reader.ReadString() },
                PrivateControlKind.ShopOffered => message with { Level = reader.ReadInt32(), Digest = reader.ReadString(), Shop = reader.ReadString() },
                PrivateControlKind.OriginSeal or PrivateControlKind.ReturnSeal =>
                    message with { Save = new RunSaveStamp(reader.ReadString(), reader.ReadString()) },
                PrivateControlKind.CheckpointSeen or PrivateControlKind.ContinuitySeen or PrivateControlKind.WorldStaged =>
                    message with { Epoch = reader.ReadInt32(), Digest = reader.ReadString() },
                PrivateControlKind.WorldOffered => message with
                {
                    Epoch = reader.ReadInt32(), Digest = reader.ReadString(), ValuableView = reader.ReadInt32(),
                    EnemyView = reader.ReadInt32(), Target = ReadId()
                },
                PrivateControlKind.ArmMaster or PrivateControlKind.MasterArmed => message with { Epoch = reader.ReadInt32() },
                PrivateControlKind.ReconnectCheck or PrivateControlKind.ReconnectSeen or PrivateControlKind.ReconnectRelease =>
                    message with { Epoch = reader.ReadInt32(), LedgerRevision = reader.ReadInt32(), Digest = reader.ReadString() },
                PrivateControlKind.CrewWipeAccepted or PrivateControlKind.CrewSurrenderClosed =>
                    message with { Epoch = reader.ReadInt32(), Target = ReadId() },
                PrivateControlKind.CrewSurrenderOpened =>
                    message with { Epoch = reader.ReadInt32(), Target = ReadId(), VoteRevision = reader.ReadInt32() },
                PrivateControlKind.CrewSurrenderBallot => message with
                {
                    Epoch = reader.ReadInt32(), Target = ReadId(), VoteRevision = reader.ReadInt32(), VoteYes = ReadVote()
                },
                PrivateControlKind.CrewSurrenderStarted or PrivateControlKind.CrewSurrenderAccepted =>
                    message with { Epoch = reader.ReadInt32(), Target = ReadId(), VoteRevision = reader.ReadInt32(), VoteTime = reader.ReadInt32() },
                PrivateControlKind.ReturnRoute or PrivateControlKind.ParkedReturnRoute or PrivateControlKind.ReturnRouteSeen => message with { Target = ReadId() },
                PrivateControlKind.TruckSiteOffered or PrivateControlKind.TruckSiteReady or PrivateControlKind.TruckSiteReleased =>
                    message with { TruckSite = new CrewEntranceSite(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32()), Digest = reader.ReadString() },
                _ => message
            };
            return bytes.Position == bytes.Length && message.Valid() ? message : null;

            Guid ReadId() => new(reader.ReadBytes(16));
            bool ReadVote() => reader.ReadByte() switch { 0 => false, 1 => true, _ => throw new FormatException("Invalid ballot.") };
        }
        catch (Exception error) when (error is IOException or ArgumentException or FormatException)
        {
            return null;
        }
    }

    private bool Valid()
    {
        if (Encounter == Guid.Empty || Room == Guid.Empty || Action == Guid.Empty)
            return false;

        return Kind switch
        {
            PrivateControlKind.Arrived => Digest is { Length: > 0 and <= 64 } &&
                Digest.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_'),
            PrivateControlKind.OriginSeal or PrivateControlKind.ReturnSeal => Save.Valid,
            PrivateControlKind.ReopenRequest => true,
            PrivateControlKind.MissionLoaded or PrivateControlKind.MissionTruckReady or PrivateControlKind.MissionRefused or
                PrivateControlKind.MissionReleased or PrivateControlKind.MissionRollback or
                PrivateControlKind.MissionRollbackReady or PrivateControlKind.MissionRollbackStart => new RunSaveStamp(Digest, Digest).Valid,
            PrivateControlKind.CheckpointSeen or PrivateControlKind.ContinuitySeen or PrivateControlKind.WorldStaged =>
                Epoch > 0 && new RunSaveStamp(Digest, Digest).Valid,
            PrivateControlKind.WorldOffered => Epoch > 0 && new RunSaveStamp(Digest, Digest).Valid &&
                ValuableView >= 0 && EnemyView >= 0 && (EnemyView == 0 || ValuableView > 0 && ValuableView != EnemyView) &&
                (ValuableView == 0 ? Target == Guid.Empty : Target != Guid.Empty),
            PrivateControlKind.ArmMaster or PrivateControlKind.MasterArmed => Epoch > 0,
            PrivateControlKind.ReconnectCheck or PrivateControlKind.ReconnectSeen or PrivateControlKind.ReconnectRelease =>
                Epoch > 0 && LedgerRevision >= 0 && new RunSaveStamp(Digest, Digest).Valid,
            PrivateControlKind.CrewWipeAccepted or PrivateControlKind.CrewSurrenderClosed =>
                Epoch > 0 && Target != Guid.Empty,
            PrivateControlKind.CrewSurrenderOpened => Epoch > 0 && Target != Guid.Empty && VoteRevision >= 0,
            PrivateControlKind.CrewSurrenderBallot or PrivateControlKind.CrewSurrenderStarted or PrivateControlKind.CrewSurrenderAccepted =>
                Epoch > 0 && Target != Guid.Empty && VoteRevision > 0,
            PrivateControlKind.ReturnRoute or PrivateControlKind.ParkedReturnRoute or PrivateControlKind.ReturnRouteSeen => Target != Guid.Empty,
            PrivateControlKind.TruckSiteOffered => TruckSite.Valid && Digest.Length == 0,
            PrivateControlKind.TruckSiteReady or PrivateControlKind.TruckSiteReleased => TruckSite.Valid && new RunSaveStamp(Digest, Digest).Valid,
            PrivateControlKind.ShopOffered => Level >= 0 && new RunSaveStamp(Digest, Digest).Valid &&
                Shop is { Length: > 0 and <= 80 } && !Shop.Any(char.IsControl) && Encoding.UTF8.GetByteCount(Shop) <= 100,
            PrivateControlKind.ShopReady or PrivateControlKind.ShopTravel or PrivateControlKind.ShopLoaded => new RunSaveStamp(Digest, Digest).Valid,
            _ => false
        };
    }
}
