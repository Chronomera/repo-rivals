using ExitGames.Client.Photon;
using Photon.Realtime;
using Rivals.Rules;

namespace Rivals.Plugin;

internal static class PhotonRoomContract
{
    private const string Protocol = "rivals.protocol";
    private const string Encounter = "rivals.encounter";
    private const string Route = "rivals.route";
    private const byte ProtocolVersion = 3;

    public static string Name(PrivateRoom room) => $"rivals-{room.Id:N}";

    // ExpectedUsers reserves slots. The return path independently verifies the actual
    // authenticated roster before releasing generation or touching an origin run.
    public static EnterRoomParams? Prepare(RoomLeg leg, Guid localMember, string actualRegion, IReadOnlyDictionary<Guid, string> authenticatedIds,
        bool reserveDisconnectedSeats = false)
    {
        if (leg.Move is not (RoomMove.Create or RoomMove.Join) || leg.Room.Id == Guid.Empty || leg.Room.Encounter == Guid.Empty ||
            actualRegion != leg.Room.Region || string.IsNullOrWhiteSpace(actualRegion) || leg.Room.Seats != leg.Members.Count ||
            leg.Members.Count == 0 || leg.Members.Distinct().Count() != leg.Members.Count || !leg.Members.Contains(localMember))
            return null;

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in leg.Members)
        {
            if (member == Guid.Empty || !authenticatedIds.TryGetValue(member, out var identity) || string.IsNullOrWhiteSpace(identity) || !ids.Add(identity))
                return null;
        }

        var enter = new EnterRoomParams { RoomName = Name(leg.Room), Lobby = TypedLobby.Default };
        if (leg.Move == RoomMove.Create)
        {
            enter.ExpectedUsers = leg.Members.Where(member => member != localMember).Select(member => authenticatedIds[member]).ToArray();
            enter.RoomOptions = new RoomOptions
            {
                IsVisible = false,
                IsOpen = true,
                MaxPlayers = leg.Room.Seats,
                PlayerTtl = reserveDisconnectedSeats ? EncounterReconnect.SeatLifetimeMs : 0,
                EmptyRoomTtl = reserveDisconnectedSeats ? EncounterReconnect.SeatLifetimeMs : 0,
                CleanupCacheOnLeave = true,
                PublishUserId = true,
                BroadcastPropsChangeToAll = true,
                CustomRoomPropertiesForLobby = Array.Empty<string>(),
                CustomRoomProperties = new Hashtable
                {
                    [Protocol] = ProtocolVersion,
                    [Encounter] = leg.Room.Encounter.ToString("N"),
                    [Route] = leg.Room.Id.ToString("N")
                }
            };
        }
        return enter;
    }

    public static bool Matches(Room live, PrivateRoom expected, string region) =>
        !live.IsOffline && !live.IsVisible && live.Name == Name(expected) && live.MaxPlayers == expected.Seats &&
        region == expected.Region && live.CustomProperties.TryGetValue(Protocol, out var protocol) && protocol is byte version && version == ProtocolVersion &&
        live.CustomProperties.TryGetValue(Encounter, out var encounter) && encounter is string encounterId && encounterId == expected.Encounter.ToString("N") &&
        live.CustomProperties.TryGetValue(Route, out var route) && route is string routeId && routeId == expected.Id.ToString("N");

    public static IReadOnlyDictionary<Guid, Player>? VerifyRoster(Room room, PrivateRoom expected, string region,
        IReadOnlyDictionary<string, Guid> approvedIdentities, bool requireAllOriginalSeats = true)
    {
        var count = room.Players.Count;
        if (count != approvedIdentities.Count ||
            (requireAllOriginalSeats && count != expected.Seats))
            return null;

        return ReadPresent(room, expected, region, approvedIdentities);
    }

    public static IReadOnlyDictionary<Guid, Player>? ReadPresent(Room room, PrivateRoom expected, string region,
        IReadOnlyDictionary<string, Guid> approvedIdentities) =>
        Matches(room, expected, region) && room.Players.Count is > 0 && room.Players.Count <= expected.Seats
            ? ReadActors(room, approvedIdentities)
            : null;

    public static IReadOnlyDictionary<Guid, Player>? ReadActors(Room room, IReadOnlyDictionary<string, Guid> approvedIdentities, bool allowInactive = false)
    {
        var verified = new Dictionary<Guid, Player>();
        foreach (var (actor, player) in room.Players)
        {
            if (actor <= 0 || actor != player.ActorNumber || !allowInactive && player.IsInactive || string.IsNullOrEmpty(player.UserId) ||
                !approvedIdentities.TryGetValue(player.UserId, out var member) || member == Guid.Empty || !verified.TryAdd(member, player))
                return null;
        }
        return verified;
    }
}
