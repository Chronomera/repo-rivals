using Photon.Pun;
using Photon.Realtime;
using Rivals.Rules;

namespace Rivals.Plugin;

// Game-facing operations for the private fixture. The normal plugin entry point runs the
// observer. An experimental caller must install and verify the stock save and scene fence first.
internal static class PhotonGameTransport
{
    public static bool TrySubmitRoomLeg(StockTransferFence fence, RoomLeg leg, IReadOnlyDictionary<Guid, string> authenticatedIds, DateTimeOffset now)
    {
        var localMember = fence.LocalMember;
        if (PhotonNetwork.OfflineMode || PhotonNetwork.CurrentRoom is not null || PhotonNetwork.AutomaticallySyncScene ||
            PhotonNetwork.NetworkClientState != ClientState.ConnectedToMasterServer ||
            !authenticatedIds.TryGetValue(localMember, out var localUser) || localUser != PhotonNetwork.LocalPlayer?.UserId)
            return false;

        var enter = PhotonRoomContract.Prepare(leg, localMember, PhotonNetwork.CloudRegion, authenticatedIds,
            reserveDisconnectedSeats: leg.Room == fence.Encounter);
        if (enter is null || !fence.ClaimRoomOperation(leg, now))
            return false;

        return leg.Move == RoomMove.Create
            ? PhotonNetwork.CreateRoom(enter.RoomName, enter.RoomOptions, enter.Lobby, enter.ExpectedUsers)
            : PhotonNetwork.JoinRoom(enter.RoomName);
    }

    public static bool TryLeaveBoundRoom(StockTransferFence fence, Room verifiedRoom)
    {
        if (PhotonNetwork.OfflineMode || PhotonNetwork.AutomaticallySyncScene || !fence.ClaimLeave(verifiedRoom))
            return false;
        if (PhotonNetwork.LeaveRoom(becomeInactive: false))
            return true;

        fence.LeaveRequestRefused(verifiedRoom);
        return false;
    }

    public static bool TryCloseAdmission(StockTransferFence fence, IReadOnlyDictionary<string, Guid> approvedIdentities)
    {
        return fence.CanSealAdmission && TryCloseVerifiedRoom(fence, fence.Encounter, approvedIdentities);
    }

    public static bool TryCloseReturnAdmission(StockTransferFence fence, PrivateRoom expected, IReadOnlyDictionary<string, Guid> approvedOrigin) =>
        fence.CanSealReturn(expected) && TryCloseVerifiedRoom(fence, expected, approvedOrigin);

    private static bool TryCloseVerifiedRoom(StockTransferFence fence, PrivateRoom expected, IReadOnlyDictionary<string, Guid> approvedIdentities)
    {
        var room = PhotonNetwork.CurrentRoom;
        if (room is null || !PhotonNetwork.IsMasterClient || fence.ObserveBoundArrival(expected) is null ||
            PhotonRoomContract.VerifyRoster(room, expected, PhotonNetwork.CloudRegion, approvedIdentities) is null)
            return false;

        // The caller still waits for the server's room-property echo before verifying entry.
        room.IsOpen = false;
        return true;
    }

    public static bool TrySubmitMasterSwitch(StockTransferFence fence, DepartureHandoff plan, PrivateRoom expected,
        IReadOnlyDictionary<string, Guid> approvedIdentities)
    {
        var room = PhotonNetwork.CurrentRoom;
        if (room is null || PhotonNetwork.OfflineMode || !PhotonNetwork.IsMasterClient || room.IsOpen || !plan.MasterCommandClaimed ||
            plan.Checkpoint.Encounter != expected.Encounter || plan.Checkpoint.Room != expected.Id)
            return false;

        var peers = PhotonRoomContract.VerifyRoster(room, expected, PhotonNetwork.CloudRegion, approvedIdentities, requireAllOriginalSeats: false);
        if (peers is null || !plan.MatchesParticipants(peers.Keys) || !peers.TryGetValue(plan.FormerMaster, out var oldMaster) || !oldMaster.IsLocal ||
            oldMaster.ActorNumber != room.MasterClientId || !peers.TryGetValue(plan.Successor, out var successor) ||
            !fence.HasArmedMasterCallback(plan))
            return false;

        if (PhotonNetwork.SetMasterClient(successor))
            return true;

        plan.Fail();
        return false;
    }
}
