using System.Reflection.Emit;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using Rivals.Rules;
using Steamworks;

namespace Rivals.Plugin;

// An experimental caller supplies a verified disposable origin and handles room callbacks
// itself. The observer and normal plugin lifecycle never arm this fence.
internal sealed class StockTransferFence
{
    private static StockTransferFence? active;
    private readonly Harmony harmony = new(RivalsPlugin.Id + ".transfer");
    private readonly PrivateTransfer transfer;
    private readonly Room origin;
    private readonly PlatformBindings bindings;
    private readonly Guid originRoomId;
    private readonly bool originSceneSync;
    private readonly SteamId steamOrigin;
    private readonly SteamId steamOwner;
    private readonly OriginCheckpoint? localCheckpoint;
    private readonly NativeOriginSaves.NativeSlot? nativeSlot;
    private readonly NativeOriginSaves.RuntimeSnapshot runtimeStats;
    private readonly IReadOnlyDictionary<string, Guid> encounterIds;
    private static readonly System.Reflection.FieldInfo DeathHeadOwner = AccessTools.DeclaredField(typeof(PlayerDeathHead), "playerAvatar");
    private readonly HashSet<Guid> submitted = new();
    private Room? leaving;
    private MasterBinding? masterBinding;
    private string? permittedLoad;

    private StockTransferFence(PrivateTransfer transfer, Guid member, Room origin, Guid originRoomId, PlatformBindings bindings,
        SteamId steamOrigin, SteamId steamOwner, OriginCheckpoint? localCheckpoint, NativeOriginSaves.NativeSlot? nativeSlot,
        NativeOriginSaves.RuntimeSnapshot runtimeStats, IReadOnlyDictionary<string, Guid> encounterIds)
    {
        this.transfer = transfer;
        this.origin = origin;
        this.originRoomId = originRoomId;
        originSceneSync = PhotonNetwork.AutomaticallySyncScene;
        this.bindings = bindings;
        this.steamOrigin = steamOrigin;
        this.steamOwner = steamOwner;
        this.localCheckpoint = localCheckpoint;
        this.nativeSlot = nativeSlot;
        this.runtimeStats = runtimeStats;
        this.encounterIds = encounterIds;
        LocalMember = member;
    }

    public Guid LocalMember { get; }
    public PrivateRoom Encounter => transfer.EncounterRoom;
    public SavedGear[]? ReadOriginGear() => Active ? nativeSlot?.ReadGear() : null;
    public bool CanSealAdmission => Active && transfer.Phase == TransferPhase.Forming && transfer.RouteOf(LocalMember) == MemberRoute.Encounter;
    private bool Active => ReferenceEquals(active, this);

    public static StockTransferFence? TryInstall(PrivateTransfer transfer, Guid local, Guid observedOrigin, Room verifiedOrigin,
        OriginCheckpoint? localCheckpoint, IReadOnlyDictionary<string, Guid> encounterIds, DateTimeOffset now)
    {
        if (active is not null || !NativeOriginSaves.IsDisposableProfile() || !RivalsPlugin.SupportedBuild() || PhotonNetwork.OfflineMode ||
            verifiedOrigin.IsOffline || verifiedOrigin.IsVisible || !ReferenceEquals(PhotonNetwork.CurrentRoom, verifiedOrigin) ||
            transfer.OriginOf(local) is not { } expected || expected.OriginRoom != observedOrigin)
            return null;

        if (expected.SaveAuthority == local && (localCheckpoint?.Boundary != expected ||
            localCheckpoint.Reopen(transfer.EncounterRoom.Encounter, observedOrigin, Guid.NewGuid()) is null))
            return null;

        var nativeSlot = NativeOriginSaves.Bind(localCheckpoint);
        if ((expected.SaveAuthority == local && nativeSlot is null) || NativeOriginSaves.CaptureDictionaries() is not { } runtimeStats)
            return null;
        var methods = ProbeTargets.TransferFence.Select(target => (target, Method: GameMethods.Resolve(target))).ToArray();
        var master = GameMethods.Resolve(ProbeTargets.MasterSwitch);
        var bindings = new PlatformBindings();
        if (!bindings.TryReadSteamOrigin(out var steamOrigin, out var steamOwner))
            return null;

        var fence = new StockTransferFence(transfer, local, verifiedOrigin, observedOrigin, bindings, steamOrigin, steamOwner,
            localCheckpoint, nativeSlot, runtimeStats, encounterIds);
        try
        {
            foreach (var (target, method) in methods)
                fence.harmony.Patch(method, prefix: new HarmonyMethod(typeof(StockTransferFence),
                    target.Method == "LoadGame" ? nameof(AllowReturnLoad) : nameof(AllowStock)));
            fence.harmony.Patch(AccessTools.DeclaredMethod(typeof(StatsManager), "PlayersAddAll"),
                prefix: new HarmonyMethod(typeof(StockTransferFence), nameof(AllowStock)));
            fence.harmony.Patch(master, prefix: new HarmonyMethod(typeof(StockTransferFence), nameof(AllowStockMasterChange)));
            fence.harmony.Patch(GameMethods.Resolve(ProbeTargets.JoinNoticeSource),
                transpiler: new HarmonyMethod(typeof(StockTransferFence), nameof(RouteJoinNotice)));
            fence.harmony.Patch(GameMethods.Resolve(ProbeTargets.SpectatorList),
                transpiler: new HarmonyMethod(typeof(StockTransferFence), nameof(RouteSpectatorList)));
            fence.harmony.Patch(GameMethods.Resolve(ProbeTargets.SpectatorSwitch),
                transpiler: new HarmonyMethod(typeof(StockTransferFence), nameof(RouteSpectatorCamera)));
            fence.harmony.Patch(GameMethods.Resolve(ProbeTargets.SpectatorOverride),
                prefix: new HarmonyMethod(typeof(StockTransferFence), nameof(AllowSpectatorOverride)));
            fence.harmony.Patch(GameMethods.Resolve(ProbeTargets.CustomMapMarker),
                prefix: new HarmonyMethod(typeof(StockTransferFence), nameof(AllowCrewMarker)));
            active = fence;
            if (transfer.BeginLeavingOrigin(local, observedOrigin, true, now))
            {
                PhotonNetwork.AutomaticallySyncScene = false;
                return fence;
            }
        }
        catch
        {
            fence.Unpatch();
            throw;
        }

        fence.Unpatch();
        return null;
    }

    public bool ClaimRoomOperation(RoomLeg leg, DateTimeOffset now) =>
        Active && SteamOriginVerified() && transfer.AuthorizesRoomLeg(LocalMember, leg, now) && submitted.Add(leg.Operation);

    public RoomArrival? ObserveBoundArrival(PrivateRoom expected)
    {
        var room = PhotonNetwork.CurrentRoom;
        if (!Active || room is null || !PhotonRoomContract.Matches(room, expected, PhotonNetwork.CloudRegion) || !SteamOriginVerified())
            return null;

        return new RoomArrival(expected.Id, PhotonNetwork.CloudRegion, !room.IsVisible, true, true);
    }

    public ContinuityEvidence? ObserveLocalContinuity(WorldStamp verifiedWorld, int epoch, bool objectControlVerified, bool simulationResumed)
    {
        if (!Active || masterBinding is not { Accepted: true } binding || !ReferenceEquals(PhotonNetwork.CurrentRoom, binding.Room) ||
            !ReferenceEquals(PhotonNetwork.MasterClient, binding.Successor) || binding.Plan.Checkpoint != verifiedWorld ||
            binding.Plan.SuccessorEpoch != epoch || binding.Plan.Phase != HandoffPhase.VerifyingWorld)
            return null;

        return new ContinuityEvidence(verifiedWorld, epoch, SteamOriginVerified(), bindings.VerifyVoiceRoom(),
            objectControlVerified, simulationResumed);
    }

    public bool ClaimLeave(Room room)
    {
        if (!Active || ReferenceEquals(leaving, room) || !ReferenceEquals(PhotonNetwork.CurrentRoom, room))
            return false;

        var route = transfer.RouteOf(LocalMember);
        var originRoom = ReferenceEquals(origin, room);
        if ((route == MemberRoute.LeavingOrigin && originRoom) || (route == MemberRoute.LeavingEncounter &&
            (originRoom || PhotonRoomContract.Matches(room, Encounter, PhotonNetwork.CloudRegion))))
        {
            if (!LocalOriginStillSealed(originRoom ? originRoomId : Encounter.Id, Guid.NewGuid()))
            {
                if (route == MemberRoute.LeavingOrigin)
                    transfer.ConfirmRejectedOriginLeave(LocalMember, originRoomId);
                return false;
            }

            leaving = room;
            return true;
        }

        return false;
    }

    public void LeaveRequestRefused(Room room)
    {
        if (ReferenceEquals(leaving, room))
        {
            leaving = null;
            if (ReferenceEquals(room, origin) && ReferenceEquals(PhotonNetwork.CurrentRoom, origin) &&
                PhotonNetwork.NetworkClientState == ClientState.Joined)
                transfer.ConfirmRejectedOriginLeave(LocalMember, originRoomId);
        }
    }

    public bool ArmMasterCallback(DepartureHandoff plan, IReadOnlyDictionary<string, Guid> approvedIdentities)
    {
        var room = PhotonNetwork.CurrentRoom;
        if (!Active || !transfer.OwnsHandoff(plan) || transfer.RouteOf(LocalMember) != MemberRoute.Encounter || plan.Phase != HandoffPhase.AwaitingMaster ||
            plan.Checkpoint.Encounter != Encounter.Encounter || plan.Checkpoint.Room != Encounter.Id || room is null || room.IsOpen)
            return false;

        var verified = PhotonRoomContract.VerifyRoster(room, Encounter, PhotonNetwork.CloudRegion, approvedIdentities, requireAllOriginalSeats: false);
        if (verified is null || !plan.MatchesParticipants(verified.Keys) || !verified.TryGetValue(plan.FormerMaster, out var former) ||
            former.ActorNumber != room.MasterClientId || !verified.TryGetValue(plan.Successor, out var successor) ||
            !LocalOriginStillSealed(Encounter.Id, plan.PlanId))
            return false;

        masterBinding = new MasterBinding(plan, room, former, successor);
        return true;
    }

    public bool HasArmedMasterCallback(DepartureHandoff plan) =>
        Active && masterBinding is { } binding && ReferenceEquals(binding.Plan, plan) && ReferenceEquals(binding.Room, PhotonNetwork.CurrentRoom);

    public bool RestoreUnmovedOrigin()
    {
        if (!Active || leaving is not null || !ReferenceEquals(PhotonNetwork.CurrentRoom, origin) || !SteamOriginVerified() ||
            !LocalOriginStillSealed(originRoomId, Guid.NewGuid()) || !transfer.ConfirmRejectedOriginLeave(LocalMember, originRoomId))
            return false;
        Unpatch();
        PhotonNetwork.AutomaticallySyncScene = originSceneSync;
        return true;
    }

    private bool VerifiedReturnRoom(PrivateRoom room) => Active && !room.Equals(Encounter) &&
        transfer.ReturnRoomFor(LocalMember) == room && transfer.OriginVerifiedFor(LocalMember) &&
        PhotonNetwork.CurrentRoom is { IsOpen: false, IsVisible: false } && ObserveBoundArrival(room) is not null;

    public NativeRunRead? CommitSettlement(PrivateRoom room, CrewSettlement settlement, int expectedLevel,
        CrewLoadoutChanges changes, IReadOnlyDictionary<Guid, string> nativeMembers)
    {
        return !transfer.MissionRecovery && VerifiedReturnRoom(room) && settlement.Encounter == Encounter.Encounter && PhotonNetwork.IsMasterClient &&
            nativeSlot is { } slot && slot.OriginLevel == expectedLevel - 1 ? slot.Commit(LocalMember, settlement, changes, nativeMembers) : null;
    }

    public bool RestoreReturnStats(PrivateRoom room) => VerifiedReturnRoom(room) && runtimeStats.Restore();

    public bool ReloadSettledRun(PrivateRoom room, NativeRunRead committed)
    {
        if (!PhotonNetwork.IsMasterClient || nativeSlot is null || !RestoreReturnStats(room))
            return false;
        permittedLoad = nativeSlot.Name;
        try { return nativeSlot.ReloadCommitted(committed); }
        finally { permittedLoad = null; }
    }

    public bool ReleaseVerifiedOrigin(PrivateRoom room, NativeRunRead? committed, CrewSettlement? loss = null)
    {
        if (!VerifiedReturnRoom(room))
            return false;
        var crewLost = loss is { CrewLost: true } outcome && outcome.Encounter == Encounter.Encounter &&
            transfer.OriginOf(LocalMember) is { } boundary && outcome.Matches(boundary);
        if (loss.HasValue && !crewLost)
            return false;
        if (transfer.MissionRecovery || crewLost ? committed is not null || !LocalOriginStillSealed(room.Id, room.Id)
            : nativeSlot is not null && (committed is null || NativeOriginSaves.Read(nativeSlot.Name)?.Stamp != committed.Stamp))
            return false;
        Unpatch();
        return true;
    }

    public OriginVerification? ReopenLocalOrigin(PrivateRoom room, Guid challenge)
    {
        if (localCheckpoint?.Boundary.SaveAuthority != LocalMember || ObserveBoundArrival(room) is null)
            return null;

        var route = transfer.RouteOf(LocalMember);
        if (room == Encounter && route == MemberRoute.Encounter)
            return localCheckpoint.Reopen(room.Encounter, room.Id, challenge);
        return room == transfer.ReturnRoomFor(LocalMember) && route == MemberRoute.Returned && PhotonNetwork.IsMasterClient &&
            PhotonNetwork.CurrentRoom is { IsOpen: false } ? localCheckpoint.Reopen(room.Encounter, room.Id, challenge) : null;
    }

    public bool CanSealReturn(PrivateRoom room) => Active && transfer.RouteOf(LocalMember) == MemberRoute.Returned &&
        transfer.ReturnRoomFor(LocalMember) == room && transfer.OriginOf(LocalMember)?.SaveAuthority == LocalMember;

    private void Unpatch()
    {
        if (Active)
            active = null;
        harmony.UnpatchSelf();
    }

    private bool SteamOriginVerified() => bindings.TryReadSteamOrigin(out var id, out var owner) && id == steamOrigin && owner == steamOwner;

    private bool LocalOriginStillSealed(Guid room, Guid challenge) =>
        transfer.OriginOf(LocalMember) is { } originBoundary &&
        (originBoundary.SaveAuthority != LocalMember || localCheckpoint?.Reopen(Encounter.Encounter, room, challenge) is not null);

    private static bool AllowStock() => active is null;
    private static bool AllowReturnLoad(StatsManager __instance, string __0) => active is null ||
        (__instance == StatsManager.instance && active.permittedLoad is { } slot && __0 == slot);

    private static bool AllowStockMasterChange(Player __0) => active?.ObserveExpectedMaster(__0) != true &&
        !PhotonTransferFixture.GuardReconnectMasterChange(__0);

    private static IEnumerable<CodeInstruction> RouteJoinNotice(IEnumerable<CodeInstruction> instructions)
    {
        var notice = GameMethods.Resolve(ProbeTargets.JoinNotice);
        var display = AccessTools.DeclaredMethod(typeof(StockTransferFence), nameof(ShowCrewJoinNotice));
        var code = instructions.ToList();
        var call = code.Select((instruction, index) => (instruction, index)).Single(entry => entry.instruction.Calls(notice)).index;
        code[call].opcode = OpCodes.Ldarg_1;
        code[call].operand = null;
        code.Insert(call + 1, new CodeInstruction(OpCodes.Call, display));
        return code;
    }

    private static void ShowCrewJoinNotice(MenuPageLobby page, string nickname, Player player)
    {
        if (active is not { } fence || !fence.MatchesJoiningRival(player))
            page.JoiningPlayer(nickname);
    }

    private bool MatchesJoiningRival(Player player) => MatchingEncounter is { } room &&
        VerifiedEncounterMember(room, player) is { } member && transfer.AreRivals(LocalMember, member);

    private Room? MatchingEncounter => PhotonNetwork.CurrentRoom is { } room &&
        PhotonRoomContract.Matches(room, Encounter, PhotonNetwork.CloudRegion) ? room : null;

    private Guid? VerifiedEncounterMember(Room room, Player player) =>
        room.Players.TryGetValue(player.ActorNumber, out var actor) && ReferenceEquals(actor, player) && !actor.IsInactive &&
        actor.UserId is { } user && encounterIds.TryGetValue(user, out var member) ? member : null;

    private static IEnumerable<CodeInstruction> RouteSpectatorList(IEnumerable<CodeInstruction> instructions)
    {
        var stock = GameMethods.Resolve(ProbeTargets.StockAvatarList);
        var code = instructions.ToList();
        code.Single(instruction => instruction.Calls(stock)).operand =
            AccessTools.DeclaredMethod(typeof(StockTransferFence), nameof(SpectatorMenuPlayers));
        return code;
    }

    private static IEnumerable<CodeInstruction> RouteSpectatorCamera(IEnumerable<CodeInstruction> instructions)
    {
        var playerList = AccessTools.DeclaredField(typeof(GameDirector), "PlayerList");
        var selectCrew = AccessTools.DeclaredMethod(typeof(StockTransferFence), nameof(SpectatorCameraPlayers));
        foreach (var instruction in instructions)
        {
            if (instruction.opcode == OpCodes.Ldfld && Equals(instruction.operand, playerList))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = selectCrew;
            }
            yield return instruction;
        }
    }

    private static List<PlayerAvatar> SpectatorMenuPlayers() => SelectSpectatorCrew(SemiFunc.PlayerGetList());
    private static List<PlayerAvatar> SpectatorCameraPlayers(GameDirector director) => SelectSpectatorCrew(director.PlayerList);
    private static List<PlayerAvatar> SelectSpectatorCrew(List<PlayerAvatar> players) =>
        active is { MatchingEncounter: { } room } fence ? players.Where(avatar => fence.IsCrewSpectator(room, avatar)).ToList() : players;

    private static bool AllowSpectatorOverride(PlayerAvatar __0) => !__0 ||
        active is not { MatchingEncounter: { } room } fence || fence.IsCrewSpectator(room, __0);

    private bool IsCrewSpectator(Room room, PlayerAvatar avatar) => avatar && avatar.TryGetComponent<PhotonView>(out var view) &&
        view.Owner is { } player && VerifiedEncounterMember(room, player) is { } member && !transfer.AreRivals(LocalMember, member);

    private static bool AllowCrewMarker(MapCustom __0)
    {
        if (active is not { MatchingEncounter: { } room } fence || !__0)
            return true;
        var head = __0.GetComponentInParent<PlayerDeathHead>();
        if (head)
            return DeathHeadOwner.GetValue(head) is PlayerAvatar owner && fence.IsCrewSpectator(room, owner);
        var player = __0.GetComponentInParent<PlayerAvatar>();
        return !player || fence.IsCrewSpectator(room, player);
    }

    public bool ObserveExpectedMaster(Player successor)
    {
        var room = PhotonNetwork.CurrentRoom;
        if (!Active || masterBinding is not { } binding || room is null || !ReferenceEquals(room, binding.Room))
            return false;

        if (!PhotonRoomContract.Matches(room, Encounter, PhotonNetwork.CloudRegion) || room.MasterClientId != successor.ActorNumber ||
            !ReferenceEquals(successor, binding.Successor) || successor.IsInactive)
        {
            binding.Plan.Fail();
            return false;
        }

        if (binding.Accepted)
            return true;
        var plan = binding.Plan;
        var formerIsStillPresent = room.Players.TryGetValue(binding.Former.ActorNumber, out var peer) &&
            ReferenceEquals(peer, binding.Former) && !peer.IsInactive;
        binding.Accepted = plan.ObserveMasterChanged(Encounter.Id, plan.FormerMaster, plan.Successor, plan.Checkpoint.Epoch,
            formerIsStillPresent, DateTimeOffset.UtcNow);
        return binding.Accepted;
    }

    private sealed class MasterBinding(DepartureHandoff plan, Room room, Player former, Player successor)
    {
        public DepartureHandoff Plan { get; } = plan;
        public Room Room { get; } = room;
        public Player Former { get; } = former;
        public Player Successor { get; } = successor;
        public bool Accepted { get; set; }
    }
}
