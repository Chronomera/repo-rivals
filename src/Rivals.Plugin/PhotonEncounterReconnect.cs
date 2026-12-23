using System.Text;
using ExitGames.Client.Photon;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using Rivals.Rules;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Rivals.Plugin;

internal sealed partial class PhotonTransferFixture
{
    private static PhotonTransferFixture? reconnectOwner;
    private readonly Harmony reconnectHooks = new(RivalsPlugin.Id + ".encounter-reconnect");
    private readonly HashSet<Guid> reconnectReceipts = new();
    private EncounterReconnect? reconnectSeats;
    private Room? reconnectRoom;
    private Scene reconnectScene;
    private MissionDepartureHud? reconnectNotice;
    private PrivateControlPacket? reconnectCheck;
    private Guid completedReconnect;
    private DateTimeOffset nextReconnectRequest;
    private bool rejoinBound;
    private bool localReconnect;
    private bool heldPhotonObjects;
    private bool reconnectHooksInstalled;
    private bool reconnectHooksFailed;
    private string? reconnectError;
    private DisconnectCause originalDisconnect;
    private int lastConnectedTimestamp;
    private float? priorTimeScale;
    private float priorDispatchThreshold;

    private bool ReconnectPending => reconnectSeats?.Deadline is not null;
    private bool CanReserveReconnect => Failure is null && missionQuorum.Released && !flow.MissionRecovery &&
        transfer.RouteOf(fence.LocalMember) == MemberRoute.Encounter && world is { Settling: false } &&
        truckDeparture is { Closing: false } && secondTruckDeparture?.Closing != true && lossDeparture is null &&
        SceneManager.GetActiveScene() == reconnectScene;

    private void ReserveReconnectSeats(Room room, IReadOnlyDictionary<Guid, Player> actors)
    {
        if (reconnectHooksFailed)
            return;
        reconnectScene = SceneManager.GetActiveScene();
        reconnectRoom = room;
        reconnectSeats = new EncounterReconnect(actors.Values.Select(Seat), room.MasterClientId);
        lastConnectedTimestamp = PhotonNetwork.ServerTimestamp;
        if (reconnectHooksInstalled)
            return;

        try
        {
            Patch(typeof(PhotonNetwork), "OnClientStateChanged", nameof(ObservePhotonDisconnect));
            Patch(typeof(PhotonNetwork), "LocalCleanupAnythingInstantiated", nameof(RetainRoomObjects));
            reconnectHooks.Patch(AccessTools.DeclaredMethod(typeof(PhotonNetwork), "NetworkInstantiate", [typeof(Hashtable), typeof(Player)]),
                prefix: new HarmonyMethod(typeof(PhotonTransferFixture), nameof(ReuseCachedRoomObject)));
            Patch(typeof(PhotonNetwork), "ExecuteRpc", nameof(AllowReconnectRpc));
            Patch(typeof(NetworkManager), "OnDisconnected", nameof(AllowStockReconnectDisconnect));
            Patch(typeof(NetworkConnect), "OnDisconnected", nameof(AllowStockReconnectDisconnect));
            Patch(typeof(NetworkConnect), "OnConnectedToMaster", nameof(AllowStockReconnectJoin));
            Patch(typeof(NetworkConnect), "OnJoinedRoom", nameof(AllowStockReconnectJoin));
            reconnectOwner = this;
            reconnectHooksInstalled = true;
        }
        catch (Exception error)
        {
            reconnectHooks.UnpatchSelf();
            reconnectSeats = null;
            reconnectHooksFailed = true;
            log.LogWarning($"Rivals could not install encounter reconnect hooks ({error.GetType().Name}).");
        }

        void Patch(Type type, string method, string prefix) => reconnectHooks.Patch(AccessTools.DeclaredMethod(type, method),
            prefix: new HarmonyMethod(typeof(PhotonTransferFixture), prefix));
    }

    private static EncounterSeat Seat(Player player) => new(player.ActorNumber, player.UserId, player.IsInactive);

    private bool IsReconnectRoom(Room room) => !room.IsOpen && !PhotonNetwork.AutomaticallySyncScene &&
        PhotonRoomContract.Matches(room, transfer.EncounterRoom, Region) &&
        reconnectSeats?.Matches(room.Players.Values.Select(Seat), requireActive: false) == true;

    private bool RecognizesReconnectSeat(Room room, Player player) =>
        CanReserveReconnect && ReferenceEquals(room, reconnectRoom) && IsReconnectRoom(room) &&
        reconnectSeats?.Contains(player.ActorNumber, player.UserId) == true;

    private void BeginReconnectHold(DateTimeOffset now)
    {
        if (reconnectSeats is null || ReconnectPending)
            return;
        reconnectSeats.Begin(now);
        nextReconnectRequest = default;
        priorTimeScale = Time.timeScale;
        priorDispatchThreshold = PhotonNetwork.MinimalTimeScaleToDispatchInFixedUpdate;
        PhotonNetwork.MinimalTimeScaleToDispatchInFixedUpdate = 0.01f;
        Time.timeScale = 0f;
        extraction?.HoldForReconnect(true);
        try
        {
            reconnectNotice = MissionDepartureHud.Show(reconnectScene, "WAITING FOR RECONNECT",
                ["Reserved crew seats are held briefly."], 32f, width: 224f);
        }
        catch (Exception error)
        {
            log.LogWarning($"Rivals reconnect notice was unavailable ({error.GetType().Name}).");
        }
    }

    private static bool CandidateDisconnect(DisconnectCause cause) => cause is DisconnectCause.ServerTimeout or
        DisconnectCause.ClientTimeout or DisconnectCause.Exception or DisconnectCause.SendException or DisconnectCause.ReceiveException or
        DisconnectCause.ExceptionOnConnect or DisconnectCause.DnsExceptionOnConnect;

    private static void ObservePhotonDisconnect(ClientState __0, ClientState __1)
    {
        if (__0 != ClientState.Joined || __1 is not (ClientState.Disconnecting or ClientState.Disconnected) ||
            reconnectOwner is not { localReconnect: false, CanReserveReconnect: true, reconnectRoom: { } room } fixture ||
            !ReferenceEquals(room, PhotonNetwork.CurrentRoom) || fixture.reconnectSeats is null ||
            !CandidateDisconnect(PhotonNetwork.NetworkingClient.DisconnectedCause))
            return;
        fixture.localReconnect = true;
        fixture.rejoinBound = false;
        fixture.originalDisconnect = PhotonNetwork.NetworkingClient.DisconnectedCause;
        fixture.ResetReconnectProof();
        fixture.BeginReconnectHold(DateTimeOffset.UtcNow);
    }

    private static bool RetainRoomObjects()
    {
        if (reconnectOwner is not { localReconnect: true, ReconnectPending: true } fixture)
            return true;
        fixture.heldPhotonObjects = true;
        return false;
    }

    private static bool AllowStockReconnectDisconnect() => reconnectOwner?.localReconnect != true;
    private static bool AllowStockReconnectJoin() => reconnectOwner?.localReconnect != true;

    private static bool ReuseCachedRoomObject(Hashtable __0, ref GameObject? __result)
    {
        // PUN replays the cached instantiation stream on rejoin. Keep the instances
        // and references already owned by this still-loaded mission.
        if (reconnectOwner is not { localReconnect: true, ReconnectPending: true } fixture ||
            PhotonNetwork.CurrentRoom is not { } room || !fixture.IsReconnectRoom(room) ||
            !__0.TryGetValue((byte)7, out var value) || value is not int id ||
            PhotonView.Find(id) is not { } view || !view || view.InstantiationId != id)
            return true;
        __result = view.gameObject;
        return false;
    }

    private static bool AllowReconnectRpc(Hashtable __0)
    {
        if (reconnectOwner is not { localReconnect: true, ReconnectPending: true } fixture ||
            PhotonNetwork.CurrentRoom is not { } room || !fixture.IsReconnectRoom(room) ||
            !__0.TryGetValue((byte)2, out var value) || value is not int sentAt)
            return true;
        // Buffered RPCs from before this client's disconnect already ran in the
        // retained scene. New RPCs still pass through the native dispatcher.
        return unchecked(sentAt - fixture.lastConnectedTimestamp) > 0;
    }

    internal static bool GuardReconnectMasterChange(Player successor) =>
        reconnectOwner?.RetainAuthorityForReconnect(successor) == true;

    private bool RetainAuthorityForReconnect(Player successor)
    {
        if (PhotonNetwork.CurrentRoom is not { } room || reconnectSeats is not { } reservation ||
            !RecognizesReconnectSeat(room, successor))
            return false;
        if (!ReconnectPending && (!room.Players.TryGetValue(reservation.Master, out var prior) || !prior.IsInactive))
            return false;
        BeginReconnectHold(DateTimeOffset.UtcNow);
        return true;
    }

    private void BindRejoinedRoom()
    {
        if (PhotonNetwork.CurrentRoom is not { } room || !IsReconnectRoom(room) || reconnectSeats is not { } reserved ||
            PhotonNetwork.LocalPlayer is not { } player || !reserved.Contains(player.ActorNumber, player.UserId) ||
            fence.ObserveBoundArrival(transfer.EncounterRoom) is null || SceneManager.GetActiveScene() != reconnectScene ||
            PhotonRoomContract.ReadActors(room, encounterIds, allowInactive: true) is not { } actors ||
            !actors.TryGetValue(fence.LocalMember, out var localActor) || !ReferenceEquals(player, localActor))
        {
            reconnectError = "rejoin_identity_or_scene_changed";
            return;
        }

        reconnectRoom = room;
        mission?.RebindRoom(room);
        extraction?.RebindRoom(room, actors);
        life?.RebindRoom(room);
        loadouts.RebindRoom(room);
        world?.RebindRoom(room);
        truckDeparture?.RebindRoom(room, actors);
        secondTruckDeparture?.RebindRoom(room, actors);
        rejoinBound = true;
    }

    private bool PollEncounterReconnect(DateTimeOffset now)
    {
        if (reconnectSeats is not { } reserved)
            return false;
        if (!ReconnectPending)
        {
            if (PhotonNetwork.CurrentRoom is { } current && ReferenceEquals(current, reconnectRoom) && CanReserveReconnect)
            {
                lastConnectedTimestamp = PhotonNetwork.ServerTimestamp;
                if (IsReconnectRoom(current) && current.Players.Values.Any(player => player.IsInactive))
                    BeginReconnectHold(now);
            }
            if (!ReconnectPending)
                return false;
        }
        if (reconnectError is not null || reserved.Expired(now) || !CanReserveReconnect)
        {
            AbortEncounterReconnect(reconnectError ?? "reconnect_deadline_or_encounter_changed");
            return true;
        }
        if (now < nextReconnectRequest)
            return true;
        nextReconnectRequest = now.AddMilliseconds(650);
        if (localReconnect && !rejoinBound)
        {
            if (PhotonNetwork.NetworkClientState == ClientState.Disconnected)
                PhotonNetwork.ReconnectAndRejoin();
            return true;
        }
        if (PhotonNetwork.CurrentRoom is not { } room || !ReferenceEquals(room, reconnectRoom) || !IsReconnectRoom(room) ||
            !reserved.Matches(room.Players.Values.Select(Seat), requireActive: true))
            return true;
        if (room.MasterClientId != reserved.Master)
        {
            if (PhotonNetwork.IsMasterClient && room.Players.TryGetValue(reserved.Master, out var original))
                PhotonNetwork.SetMasterClient(original);
            return true;
        }
        if (Observe(transfer.EncounterRoom) is not { } view || ReadReconnectProof() is not { } proof)
            return true;

        if (PhotonNetwork.IsMasterClient)
        {
            reconnectCheck ??= new PrivateControlPacket(PrivateControlKind.ReconnectCheck, transfer.EncounterRoom.Encounter,
                transfer.EncounterRoom.Id, Guid.NewGuid(), proof.Epoch, proof.Digest, LedgerRevision: proof.Revision);
            if (view.Members.All(member => member == fence.LocalMember || reconnectReceipts.Contains(member)))
            {
                if (Send(reconnectCheck.Value with { Kind = PrivateControlKind.ReconnectRelease }))
                    FinishEncounterReconnect();
            }
            else
                Send(reconnectCheck.Value);
        }
        else if (reconnectCheck is { } check)
            Send(check with { Kind = PrivateControlKind.ReconnectSeen, Epoch = proof.Epoch, LedgerRevision = proof.Revision, Digest = proof.Digest });
        return true;
    }

    private void ReceiveReconnectCheck(Guid sender, int actor, PrivateControlPacket packet, Room room)
    {
        if (!ReferenceEquals(room, reconnectRoom) || !CanReserveReconnect || reconnectSeats is not { } reservation ||
            room.MasterClientId != reservation.Master || !IsReconnectRoom(room) ||
            !reservation.Matches(room.Players.Values.Select(Seat), requireActive: true) || packet.Action == completedReconnect ||
            ReadReconnectProof() is not { } proof)
            return;
        if (packet.Kind == PrivateControlKind.ReconnectCheck && actor == reservation.Master && reconnectCheck?.Action != packet.Action)
        {
            BeginReconnectHold(DateTimeOffset.UtcNow);
            reconnectCheck = packet;
            nextReconnectRequest = default;
            return;
        }
        if (!ReconnectPending || reconnectCheck?.Action != packet.Action || packet.Epoch != proof.Epoch)
            return;
        if (packet.Kind == PrivateControlKind.ReconnectSeen && PhotonNetwork.IsMasterClient)
        {
            if (packet.LedgerRevision == proof.Revision && packet.Digest == proof.Digest)
                reconnectReceipts.Add(sender);
            else if (packet.LedgerRevision < proof.Revision)
                extraction?.ResendFrom(actor, packet.LedgerRevision);
        }
        else if (packet.Kind == PrivateControlKind.ReconnectRelease && actor == reservation.Master &&
            packet.LedgerRevision == proof.Revision && packet.Digest == proof.Digest)
            FinishEncounterReconnect();
    }

    private (int Epoch, int Revision, string Digest)? ReadReconnectProof()
    {
        if (mission is not { } running || lifeAvatars is not { } avatars || extraction is not { } scoring ||
            PhotonNetwork.CurrentRoom is not { } room || running.Layout(avatars) is not { } map)
            return null;
        foreach (var (member, avatar) in avatars)
            if (!avatar || avatar.GetComponent<PhotonView>()?.Owner is not { } owner ||
                !room.Players.TryGetValue(owner.ActorNumber, out var actor) || actor.IsInactive ||
                !identities.TryGetValue(member, out var user) || actor.UserId != user)
                return null;
        var views = UnityEngine.Object.FindObjectsByType<PhotonView>(FindObjectsInactive.Include, FindObjectsSortMode.None)
            .Where(view => view.gameObject.scene == reconnectScene && view.ViewID > 0 && PhotonView.Find(view.ViewID) == view)
            .OrderBy(view => view.ViewID);
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(map);
            writer.Write(scoring.LedgerDigest);
            foreach (var view in views)
            {
                writer.Write(view.ViewID);
                writer.Write(view.OwnerActorNr);
            }
        }
        stream.Position = 0;
        return (scoring.Epoch, scoring.LedgerRevision, RunSaveStamp.Digest(stream));
    }

    private void FinishEncounterReconnect()
    {
        completedReconnect = reconnectCheck?.Action ?? Guid.Empty;
        ResetEncounterReconnect();
        try
        {
            reconnectNotice = MissionDepartureHud.Show(reconnectScene, "CREW RECONNECTED",
                ["Shared mission and payouts verified."], 5f, width: 224f);
        }
        catch (Exception error)
        {
            log.LogWarning($"Rivals reconnect notice was unavailable ({error.GetType().Name}).");
        }
    }

    private void AbortEncounterReconnect(string reason)
    {
        var wasLocal = localReconnect;
        var cleanup = heldPhotonObjects;
        var cause = originalDisconnect;
        ResetEncounterReconnect();
        flow.Disconnected();
        log.LogWarning($"The Rivals mission could not verify a reconnect ({reason}).");
        try
        {
            if (cleanup && PhotonNetwork.CurrentRoom is null)
                AccessTools.DeclaredMethod(typeof(PhotonNetwork), "LocalCleanupAnythingInstantiated").Invoke(null, [true, false]);
            if (!NetworkManager.instance)
                return;
            if (wasLocal)
                AccessTools.DeclaredMethod(typeof(NetworkManager), "OnDisconnected").Invoke(NetworkManager.instance, [cause]);
            else
                AccessTools.DeclaredMethod(typeof(NetworkManager), "TriggerLeavePhotonRoomForced").Invoke(NetworkManager.instance, null);
        }
        catch (Exception error)
        {
            log.LogWarning($"Stock disconnect handling could not finish ({error.GetType().Name}).");
        }
    }

    private void ResetEncounterReconnect()
    {
        reconnectSeats?.Finish();
        ResetReconnectProof();
        reconnectError = null;
        localReconnect = rejoinBound = heldPhotonObjects = false;
        extraction?.HoldForReconnect(false);
        if (priorTimeScale is { } scale)
        {
            if (Time.timeScale == 0f)
                Time.timeScale = scale;
            PhotonNetwork.MinimalTimeScaleToDispatchInFixedUpdate = priorDispatchThreshold;
            priorTimeScale = null;
        }
        if (reconnectNotice)
            reconnectNotice!.Dismiss();
        reconnectNotice = null;
    }

    private void ResetReconnectProof()
    {
        reconnectCheck = null;
        reconnectReceipts.Clear();
        nextReconnectRequest = default;
    }

    private void DisposeEncounterReconnect()
    {
        ResetEncounterReconnect();
        reconnectSeats = null;
        reconnectRoom = null;
        if (ReferenceEquals(reconnectOwner, this))
            reconnectOwner = null;
        if (reconnectHooksInstalled)
            reconnectHooks.UnpatchSelf();
        reconnectHooksInstalled = false;
    }
}
