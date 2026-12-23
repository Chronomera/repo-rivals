using System.Text;
using BepInEx.Logging;
using ExitGames.Client.Photon;
using Photon.Pun;
using Photon.Realtime;
using Rivals.Rules;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Rivals.Plugin;

// The disposable caller supplies a prepared, consented trial. Native Photon callbacks
// drive only its current route; the callback target is never registered on ordinary runs.
internal sealed partial class PhotonTransferFixture : IPrivateRoomPort, IConnectionCallbacks, IMatchmakingCallbacks,
    IInRoomCallbacks, IOnEventCallback, IDisposable
{
    private const byte ControlCode = 171;
    private const byte RoomIsOpen = 253;
    private readonly PrivateTransfer transfer;
    private readonly StockTransferFence fence;
    private readonly IReadOnlyDictionary<Guid, string> identities;
    private readonly IReadOnlyDictionary<string, Guid> encounterIds;
    private readonly IReadOnlyDictionary<string, Guid> originIds;
    private readonly ManualLogSource log;
    private readonly PrivateCallbackFlow flow;
    private readonly int originScene;
    private readonly StockMissionSpec missionSpec;
    private readonly SharedMissionQuorum missionQuorum;
    private readonly StockCrewLoadouts loadouts;
    private readonly Dictionary<Guid, CrewSurrenderVote> surrenderVotes = new();
    private readonly Dictionary<Guid, PrivateControlPacket> surrenderCommands = new();
    private readonly CrewSurrenderMenu surrenderMenu;
    private IReadOnlyDictionary<Guid, PlayerAvatar>? lifeAvatars;
    private PrivateControlPacket? acceptedLoss;
    private PrivateControlPacket? pendingBallot;
    private Departure? lossDeparture;
    private StockMissionBootstrap? mission;
    private StockCrewExtraction? extraction;
    private StockCrewLife? life;
    private DepartureAuthority? departureAuthority;
    private StockWorldContinuity? world;
    private string? missionFailure;
    private string? startupFailure;
    private DateTimeOffset missionDeadline;
    private DateTimeOffset rollbackDeadline;
    private bool refusalPublished;
    private bool publishedScene;
    private bool publishedTruck;
    private string? layout;
    private PhotonTruckDeparture? truckDeparture;
    private PhotonTruckDeparture? secondTruckDeparture;
    private CrewSettlement? returningSettlement;
    private CrewLoadoutChanges? returningLoadout;
    private StockOriginContinuation? continuation;
    private (Scene Scene, MissionCrewRecap Crews)? missionRecap;
    private MissionDepartureHud? departureNotice;
    private readonly StockMissionSpec originMission;
    private DateTimeOffset nextTick;
    private bool reportedShared;
    private bool reportedReturn;
    private bool reportedFailure;

    private PhotonTransferFixture(PrivateTransfer transfer, StockTransferFence fence, IReadOnlyDictionary<Guid, string> identities,
        IReadOnlyDictionary<string, Guid> encounterIds, IReadOnlyDictionary<string, Guid> originIds, StockMissionSpec missionSpec,
        StockMissionSpec originMission, StockCrewLoadouts loadouts, ManualLogSource log)
    {
        this.transfer = transfer;
        this.fence = fence;
        this.identities = identities;
        this.encounterIds = encounterIds;
        this.originIds = originIds;
        this.log = log;
        this.missionSpec = missionSpec;
        missionQuorum = new SharedMissionQuorum(transfer.EncounterRoom, missionSpec, identities.Keys);
        flow = new PrivateCallbackFlow(transfer, fence.LocalMember, this);
        surrenderMenu = new CrewSurrenderMenu(ToggleSurrenderVote);
        originScene = SceneManager.GetActiveScene().handle;
        this.originMission = originMission;
        this.loadouts = loadouts;
    }

    public static PhotonTransferFixture? TryAttach(PrivateTransfer transfer, Guid local, Guid originRoom,
        IReadOnlyDictionary<Guid, string> approvedIds, OriginCheckpoint? checkpoint, StockMissionSpec mission, ManualLogSource log)
    {
        var room = PhotonNetwork.CurrentRoom;
        if (room is null || PhotonNetwork.OfflineMode || room.IsVisible || transfer.TransportOnly || transfer.Phase != TransferPhase.Forming ||
            StockMissionBootstrap.CaptureOrigin() is not { Valid: true } originMission || StockMissionBootstrap.Resolve(mission) is null ||
            transfer.OriginOf(local) is not { } origin || origin.OriginRoom != originRoom ||
            !approvedIds.TryGetValue(local, out var actualUser) || actualUser != PhotonNetwork.LocalPlayer?.UserId)
            return null;

        var members = transfer.InvitedMembers.Select(member => member.Id).ToHashSet();
        if (!members.SetEquals(approvedIds.Keys) || approvedIds.Values.Any(string.IsNullOrWhiteSpace) ||
            approvedIds.Values.Distinct(StringComparer.Ordinal).Count() != members.Count)
            return null;

        var mapped = approvedIds.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);
        var own = mapped.Where(pair => transfer.OriginOf(pair.Value)?.Party == origin.Party).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        var current = PhotonRoomContract.ReadActors(room, own);
        if (current is null || !own.Values.ToHashSet().SetEquals(current.Keys) ||
            !current.TryGetValue(origin.SaveAuthority, out var originalHost) || room.MasterClientId != originalHost.ActorNumber ||
            !StockCrewLoadouts.ReadOrigin(current, local, out var nativeMembers, out var initialHealth))
            return null;

        var fence = StockTransferFence.TryInstall(transfer, local, originRoom, room, checkpoint, mapped, DateTimeOffset.UtcNow);
        if (fence is null)
            return null;

        var crews = members.ToDictionary(member => member, member => transfer.OriginOf(member)!.Value.Party);
        var owners = members.Select(member => transfer.OriginOf(member)!.Value).Distinct().ToDictionary(boundary => boundary.Party,
            boundary => boundary.SaveAuthority);
        var loadouts = new StockCrewLoadouts(transfer.EncounterRoom, local, crews, owners, fence.ReadOriginGear(), nativeMembers, initialHealth);
        var result = new PhotonTransferFixture(transfer, fence, approvedIds.ToDictionary(pair => pair.Key, pair => pair.Value),
            mapped, own, mission, originMission, loadouts, log);
        PhotonNetwork.AddCallbackTarget(result);
        return result;
    }

    public bool SharedReady => flow.SharedReady;
    public bool ReturnVerified => flow.ReturnVerified;
    public bool ReturnedToStock => continuation?.Completed == true;
    internal bool OwnCrewLost => returningSettlement is { CrewLost: true };
    public string? Failure => flow.Failure ?? missionFailure;
    public bool AtMasterService => !PhotonNetwork.OfflineMode && PhotonNetwork.CurrentRoom is null &&
        PhotonNetwork.NetworkClientState == ClientState.ConnectedToMasterServer;
    public bool ReadyToLeave
    {
        get
        {
            if (PhotonNetwork.CurrentRoom is not { } room)
                return false;
            if ((flow.TerminalDeparture || flow.MissionRecovery) && PhotonRoomContract.Matches(room, transfer.EncounterRoom, Region))
                return !PhotonNetwork.IsMasterClient || room.Players.Values.All(player => player.IsLocal || player.IsInactive);
            if (fence.LocalMember != transfer.OriginOf(fence.LocalMember)?.SaveAuthority)
                return true;
            // Let companions receive their return route and leave before their
            // save authority departs. During origin departure this also keeps
            // stock from electing a new Photon master in the old room.
            return !room.Players.Values.Any(player => !player.IsLocal && !player.IsInactive &&
                !string.IsNullOrEmpty(player.UserId) && originIds.ContainsKey(player.UserId));
        }
    }
    public bool AtParkedOrigin => !PhotonNetwork.AutomaticallySyncScene && SceneManager.GetActiveScene().handle == originScene &&
        RunManager.instance && SemiFunc.RunIsShop();
    public string Region => PhotonNetwork.CloudRegion;

    public void Update(DateTimeOffset now)
    {
        if (now < nextTick)
            return;
        nextTick = now.AddMilliseconds(100);
        try
        {
            if (PollEncounterReconnect(now))
                return;
        }
        catch (Exception reconnectException)
        {
            AbortEncounterReconnect($"reconnect_{reconnectException.GetType().Name}");
            return;
        }
        if (Failure is null)
        {
            flow.Tick(now);
            if (Failure is null)
            {
                try
                {
                    if (SharedReady || flow.MissionRecovery)
                        AdvanceStockMission(now);
                    if (ReturnVerified && GetContinuation() is { } resume)
                        resume.Tick(now);
                }
                catch (Exception exception)
                {
                    var reason = $"stock_mission_{exception.GetType().Name}";
                    if (SharedReady && !missionQuorum.ReleaseChosen && !missionQuorum.RollingBack)
                        startupFailure ??= reason;
                    else
                        missionFailure ??= reason;
                }
            }
        }
        if (Failure is { } error && !reportedFailure)
        {
            reportedFailure = true;
            log.LogWarning($"Private transfer stopped at its save fence ({error}).");
        }
        if (SharedReady && !reportedShared)
        {
            reportedShared = true;
            log.LogInfo("Private room admission and both native origin seals verified.");
        }
        if (ReturnVerified && !reportedReturn)
        {
            reportedReturn = true;
            log.LogInfo("Private return room and the crew's reopened save verified.");
        }
    }

    private void AdvanceStockMission(DateTimeOffset now)
    {
        var expected = transfer.EncounterRoom;
        if (Observe(expected) is not { Open: false } view || PhotonNetwork.CurrentRoom is not { } room)
            return;
        if (missionQuorum.RollingBack)
        {
            AdvanceRollback(view, now);
            return;
        }
        if (!missionQuorum.ReleaseChosen)
        {
            if (!missionQuorum.MatchesRoster(view.Members) || !missionQuorum.BindAuthority(view.Master))
                return;
            if (missionDeadline == default)
                missionDeadline = now.AddSeconds(90);
            if (now >= missionDeadline)
                startupFailure ??= "stock_mission_quorum_timeout";
            if (startupFailure is not null && !refusalPublished)
                refusalPublished = PublishMission(PrivateControlKind.MissionRefused);
            if (missionQuorum.NeedsRollback)
            {
                PublishMission(PrivateControlKind.MissionRollback);
                return;
            }
            if (startupFailure is not null)
                return;
            PublishMission(PrivateControlKind.MissionReleased);
        }
        else if (!missionQuorum.Released && now >= missionDeadline && missionDeadline != default)
        {
            missionFailure = "mission_release_layout_unconfirmed";
            return;
        }

        if (mission is null)
        {
            if (PhotonRoomContract.VerifyRoster(room, expected, Region, encounterIds) is not { } actors)
                return;
            var crews = actors.Keys.ToDictionary(member => member, member => transfer.OriginOf(member)!.Value.Party);
            if (MissionBudget.Combine(actors.Keys.Select(member => transfer.OriginOf(member)!.Value).Distinct()) is not { } budget)
            {
                startupFailure = "stock_mission_budget_refused";
                return;
            }
            var entrances = new StockCrewEntrances(expected, room, fence.LocalMember, actors, crews, Send,
                reason => startupFailure ??= reason);
            mission = StockMissionBootstrap.Load(room, missionSpec, entrances, CrewQuotas(actors.Keys), crews[fence.LocalMember], budget);
            if (mission is null)
            {
                startupFailure = "stock_mission_load_refused";
                return;
            }
            log.LogInfo($"Shared stock target is {budget.Modules} modules and ${budget.Value:N0} of loot.");
        }
        mission.TickEntrances(now);
        if (startupFailure is not null)
            return;

        if (missionQuorum.Released && publishedTruck && mission.StartPlay())
        {
            if (reconnectSeats is null && PhotonRoomContract.ReadPresent(room, expected, Region, encounterIds) is { } playingActors)
                ReserveReconnectSeats(room, playingActors);
            life?.Tick(now);
            AdvanceCrewLoss(view);
            foreach (var truck in new[] { truckDeparture, secondTruckDeparture }.OfType<PhotonTruckDeparture>().OrderBy(truck => truck.Crew))
            {
                if (acceptedLoss is null && !CrewLossPending &&
                    view.Master == fence.LocalMember && extraction?.Ready(truck.Crew) == true &&
                    life?.CanCloseTruck(truck.Crew) == true &&
                    transfer.OriginOf(view.Members.FirstOrDefault(member => transfer.OriginOf(member)?.Party == truck.Crew)) is { } origin &&
                    truck.RequestReadyCrew(origin.SaveAuthority, now) is not null)
                    break;
            }
            extraction?.Tick(now, VerifiedStockTruckTransition is not null || world?.Settling == true);
            if (layout is not null && departureAuthority is not null && world is not null)
                world.Tick(this, departureAuthority, view, now);
            return;
        }
        if (!publishedScene && mission.HasDeferredStarts)
            publishedScene = PublishMission(missionQuorum.LoadedPacket);
        if (!publishedScene || !missionQuorum.ScenesLoaded || !loadouts.Prepare(room, view.Master) ||
            !mission.StartStockGeneration() || !mission.GeneratedMission)
            return;
        if (!publishedTruck && BindGeneratedTruck(room, view.Master))
            publishedTruck = PublishMission(missionQuorum.BoundPacket(layout!));
    }

    private bool PublishMission(PrivateControlPacket packet) => Send(packet) && missionQuorum.Accept(fence.LocalMember, packet);
    private bool PublishMission(PrivateControlKind kind) =>
        missionQuorum.Packet(fence.LocalMember, kind) is { } packet && PublishMission(packet);

    private void AdvanceRollback(PrivateRoomView view, DateTimeOffset now)
    {
        if (missionQuorum.RollbackReleased)
            return;
        if (rollbackDeadline == default)
            rollbackDeadline = now.AddSeconds(20);
        if (now >= rollbackDeadline)
        {
            missionFailure = "mission_rollback_quorum_timeout";
            return;
        }
        if (!missionQuorum.MatchesRoster(view.Members) || !flow.PrepareMissionRecovery(missionQuorum))
            return;
        if (!missionQuorum.HasRollbackReceipt(fence.LocalMember))
            PublishMission(PrivateControlKind.MissionRollbackReady);
        if (PublishMission(PrivateControlKind.MissionRollbackStart))
            log.LogInfo($"Shared mission startup declined ({startupFailure ?? "peer_or_layout_refused"}). Restoring both stock origins.");
    }

    private bool BindGeneratedTruck(Room room, Guid master)
    {
        if (truckDeparture is not null)
            return layout is not null;
        var expected = transfer.EncounterRoom;
        if (mission is null || mission.SecondaryTruck is not { } secondary || transfer.OriginOf(master) is not { } owningRun ||
            mission.PrimaryCrew != owningRun.Party ||
            PhotonRoomContract.VerifyRoster(room, expected, Region, encounterIds) is not { } actors ||
            mission.Avatars(actors) is not { } avatars || mission.Layout(avatars) is not { } digest ||
            !mission.HasSpawnedBudget(CrewQuotas(actors.Keys).Values.Sum(quota => (long)quota.Total)))
            return false;

        var scene = SceneManager.GetActiveScene();
        if (StockCrewTruckGeometry.FindSource(scene) is not { } opening || StockTruckSeal.Bind(opening.Screen) is not { } primary)
            return false;

        var map = Guid.ParseExact(missionSpec.Digest(expected)[..32], "N");
        Guid AssignedTruck(Guid crew)
        {
            using var bytes = new MemoryStream(Encoding.UTF8.GetBytes($"truck:{map:N}:{crew:N}"));
            return Guid.ParseExact(RunSaveStamp.Digest(bytes)[..32], "N");
        }
        var members = actors.Keys.Select(member => (Member: member, Crew: transfer.OriginOf(member)!.Value.Party)).ToArray();
        var crewsFromMembers = members.Select(member => member.Crew).Distinct().ToArray();
        var other = crewsFromMembers.Single(crew => crew != owningRun.Party);
        var seals = new Dictionary<Guid, StockTruckSeal> { [owningRun.Party] = primary, [other] = secondary };
        if (!loadouts.Bind(owningRun.Party, avatars, seals) || loadouts.LayoutDigest is not { } gearLayout)
            return false;
        var crewByMember = members.ToDictionary(member => member.Member, member => member.Crew);
        var crewExtraction = StockCrewExtraction.Bind(expected, room, fence.LocalMember, master, crewByMember, CrewQuotas(actors.Keys),
            seals, actors, avatars, reason => missionFailure ??= reason);
        if (crewExtraction is null)
            return false;
        var trucks = crewsFromMembers.Select(crew => (Truck: AssignedTruck(crew), Crew: crew));
        var roster = new EncounterRoster(expected.Encounter, members, trucks);
        var authority = new DepartureAuthority(roster);
        truckDeparture = BindStockTruck(roster, authority, AssignedTruck(owningRun.Party), primary, avatars);
        if (truckDeparture is null)
            return false;
        secondTruckDeparture = BindStockTruck(roster, authority, AssignedTruck(other), secondary, avatars);
        if (secondTruckDeparture is null)
        {
            truckDeparture.Dispose();
            truckDeparture = null;
            return false;
        }
        extraction = crewExtraction;
        lifeAvatars = avatars;
        life = StockCrewLife.Bind(expected, room, owningRun.Party, seals, avatars, crewByMember, crewExtraction,
            crew => new[] { truckDeparture, secondTruckDeparture }.OfType<PhotonTruckDeparture>()
                .Any(truck => truck.Crew == crew && truck.Closing), InvalidateSurrenderOnRevive);
        if (life is null)
        {
            startupFailure = "stock_truck_healers_missing";
            return false;
        }
        mission.BindExtraction(crewExtraction);
        departureAuthority = authority;
        layout = CombinedLayout(digest, crewExtraction.LayoutDigest + gearLayout);
        var boundMission = mission;
        world = new StockWorldContinuity(expected, room, map, layout, fence.LocalMember, roster, avatars,
            () => boundMission.Layout(avatars) is { } current ? CombinedLayout(current, crewExtraction.LayoutDigest + gearLayout) : null, log);
        missionRecap = (scene, new MissionCrewRecap(crewByMember, fence.LocalMember));
        log.LogInfo("The shared mission bound both truck entrances and crew extraction quotas.");
        return true;
    }

    private IReadOnlyDictionary<Guid, CrewQuota> CrewQuotas(IEnumerable<Guid> members) => members
        .Select(member => transfer.OriginOf(member)!.Value).Distinct().ToDictionary(origin => origin.Party, origin => origin.Quota);

    private static string CombinedLayout(string map, string assignments)
    {
        using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(map + assignments));
        return RunSaveStamp.Digest(bytes);
    }

    public void DrawSurrenderMenu(KeyCode hotkey)
    {
        if (LocalSurrenderVote() is not { } current)
        {
            surrenderMenu.Draw(null);
            return;
        }
        var vote = current.Vote;
        var voted = pendingBallot is { } pending && pending.Action == vote.Id ? pending.VoteYes : vote.VoteOf(fence.LocalMember).Yes;
        surrenderMenu.Draw(new CrewSurrenderMenu.State(vote.Yes, vote.Members, vote.Needed, voted,
            vote.MillisecondsRemaining(PhotonNetwork.ServerTimestamp)), hotkey);
    }

    private (Guid Crew, CrewSurrenderVote Vote)? LocalSurrenderVote()
    {
        if (!missionQuorum.Released || Failure is not null || life is not { } current ||
            transfer.OriginOf(fence.LocalMember) is not { } origin || acceptedLoss?.Target == origin.Party ||
            !current.Downed(origin.Party) || !current.HasRescuer(origin.Party) ||
            Observe(transfer.EncounterRoom) is not { Open: false } view || !StockMissionBootstrap.InGeneratedStockMission() ||
            !surrenderVotes.TryGetValue(origin.Party, out var vote) || vote.Cancelled || !vote.Includes(fence.LocalMember) ||
            !vote.MatchesRoster(CrewVoteRoster(view, origin.Party)))
            return null;
        return (origin.Party, vote);
    }

    private void ToggleSurrenderVote()
    {
        if (LocalSurrenderVote() is not { } current || departureAuthority is not { } authority)
            return;
        var vote = current.Vote;
        var ballot = pendingBallot is { } pending && pending.Action == vote.Id
            ? (Revision: pending.VoteRevision, Yes: pending.VoteYes) : vote.VoteOf(fence.LocalMember);
        var request = new PrivateControlPacket(PrivateControlKind.CrewSurrenderBallot, transfer.EncounterRoom.Encounter,
            transfer.EncounterRoom.Id, vote.Id, authority.Epoch, Target: current.Crew, VoteRevision: ballot.Revision + 1, VoteYes: !ballot.Yes);
        if (SendToRoom(request, ReceiverGroup.All))
            pendingBallot = request;
    }

    private IEnumerable<Guid> CrewVoteRoster(PrivateRoomView view, Guid crew) =>
        view.Members.Where(member => transfer.OriginOf(member)?.Party == crew);

    private void InvalidateSurrenderOnRevive(Guid crew, int revivalRevision)
    {
        if (!surrenderVotes.TryGetValue(crew, out var vote) || !vote.ObserveRevival(revivalRevision))
            return;
        if (pendingBallot?.Action == vote.Id)
            pendingBallot = null;
        if (lossDeparture is null && acceptedLoss is { Kind: PrivateControlKind.CrewSurrenderAccepted } loss && loss.Action == vote.Id)
            acceptedLoss = null;
    }

    private bool CrewLossPending => surrenderCommands.Values.Any(command => command.Kind is
        PrivateControlKind.CrewSurrenderAccepted or PrivateControlKind.CrewWipeAccepted);

    private void RecordCrewLoss(Guid sender, PrivateControlPacket packet, PrivateRoomView view)
    {
        if (!missionQuorum.Released || Failure is not null || departureAuthority is not { } authority ||
            packet.Epoch != authority.Epoch || !view.Members.Contains(sender))
            return;
        var crew = packet.Target;
        var roster = CrewVoteRoster(view, crew).ToArray();
        if (roster.Length == 0)
            return;

        if (packet.Kind == PrivateControlKind.CrewSurrenderBallot)
        {
            if (acceptedLoss?.Target != crew && surrenderVotes.TryGetValue(crew, out var tally) &&
                tally.Id == packet.Action && tally.MatchesRoster(roster) && tally.Cast(sender, packet.VoteRevision, packet.VoteYes) &&
                sender == fence.LocalMember && pendingBallot == packet)
                pendingBallot = null;
            return;
        }
        if (sender != view.Master)
            return;
        if (surrenderCommands.TryGetValue(crew, out var pending) && pending == packet)
            surrenderCommands.Remove(crew);
        if (packet.Kind == PrivateControlKind.CrewWipeAccepted)
        {
            acceptedLoss ??= packet;
            return;
        }
        if (packet.Kind == PrivateControlKind.CrewSurrenderOpened)
        {
            if (life is { } current && surrenderVotes.TryAdd(crew, new CrewSurrenderVote(packet.Action, roster, packet.VoteRevision)))
                InvalidateSurrenderOnRevive(crew, current.RevivalRevision(crew));
            return;
        }
        if (!surrenderVotes.TryGetValue(crew, out var vote) || vote.Id != packet.Action)
            return;
        if (packet.Kind == PrivateControlKind.CrewSurrenderClosed)
        {
            surrenderVotes.Remove(crew);
            if (pendingBallot?.Action == packet.Action)
                pendingBallot = null;
            if (lossDeparture is null && acceptedLoss is { Kind: PrivateControlKind.CrewSurrenderAccepted } loss && loss.Action == packet.Action)
                acceptedLoss = null;
        }
        else if (vote.MatchesRoster(roster) && acceptedLoss is null)
        {
            if (packet.Kind == PrivateControlKind.CrewSurrenderStarted)
                vote.Start(packet.VoteRevision, unchecked(packet.VoteTime + CrewSurrenderVote.WindowMilliseconds));
            else if (packet.Kind == PrivateControlKind.CrewSurrenderAccepted &&
                packet.VoteRevision == vote.ThresholdRevision &&
                vote.CanPass(packet.VoteTime))
                acceptedLoss = packet;
        }
    }

    private void AdvanceSurrenderVote(StockCrewLife current, Guid crew, int epoch)
    {
        if (surrenderCommands.ContainsKey(crew))
            return;
        var existing = surrenderVotes.GetValueOrDefault(crew);
        var eligible = current.Downed(crew) && current.HasRescuer(crew);
        if (existing is null && !eligible)
            return;

        var now = PhotonNetwork.ServerTimestamp;
        var kind = (eligible, existing) switch
        {
            (false, _) => PrivateControlKind.CrewSurrenderClosed,
            (_, null) => PrivateControlKind.CrewSurrenderOpened,
            (_, { Cancelled: true }) => PrivateControlKind.CrewSurrenderClosed,
            (_, { } vote) when vote.CanPass(now) => PrivateControlKind.CrewSurrenderAccepted,
            (_, { HasThreshold: true, Deadline: null }) => PrivateControlKind.CrewSurrenderStarted,
            _ => (PrivateControlKind?)null
        };
        if (kind is not { } command)
            return;
        var revision = command == PrivateControlKind.CrewSurrenderOpened ? current.RevivalRevision(crew) : existing?.ThresholdRevision ?? 0;
        SendSurrenderCommand(command, crew, existing?.Id ?? Guid.NewGuid(), epoch, now, revision);
    }

    private void SendSurrenderCommand(PrivateControlKind command, Guid crew, Guid round, int epoch, int now, int revision = 0)
    {
        var expected = transfer.EncounterRoom;
        var timed = command is PrivateControlKind.CrewSurrenderStarted or PrivateControlKind.CrewSurrenderAccepted;
        var packet = new PrivateControlPacket(command, expected.Encounter, expected.Id, round, epoch,
            Target: crew, VoteRevision: timed || command == PrivateControlKind.CrewSurrenderOpened ? revision : 0, VoteTime: timed ? now : 0);
        // Use the same server echo as ballots so a retraction can invalidate an in-flight decision.
        if (SendToRoom(packet, ReceiverGroup.All))
            surrenderCommands[crew] = packet;
    }

    private void AdvanceCrewLoss(PrivateRoomView view)
    {
        if (life is not { } current || lifeAvatars is not { } avatars || departureAuthority is not { } authority ||
            VerifiedStockTruckTransition is not null || world?.Settling == true ||
            !avatars.Keys.ToHashSet().SetEquals(view.Members))
            return;
        var trucks = new[] { truckDeparture, secondTruckDeparture }.OfType<PhotonTruckDeparture>().ToArray();
        if (trucks.Length == 0 || trucks.Any(truck => truck.Closing))
            return;

        var allDown = trucks.All(truck => current.Downed(truck.Crew));
        if (lossDeparture is null && view.Master == fence.LocalMember &&
            acceptedLoss is { Kind: PrivateControlKind.CrewSurrenderAccepted } interrupted &&
            !current.Downed(interrupted.Target) && !surrenderCommands.ContainsKey(interrupted.Target))
            SendSurrenderCommand(PrivateControlKind.CrewSurrenderClosed, interrupted.Target, interrupted.Action, authority.Epoch, PhotonNetwork.ServerTimestamp);
        if (acceptedLoss is null && view.Master == fence.LocalMember && !CrewLossPending)
        {
            if (allDown)
            {
                var masterCrew = transfer.OriginOf(view.Master)?.Party;
                var target = trucks.OrderBy(truck => truck.Crew == masterCrew).ThenBy(truck => truck.Crew).First();
                SendSurrenderCommand(PrivateControlKind.CrewWipeAccepted, target.Crew, Guid.NewGuid(), authority.Epoch, 0);
            }
            else
                foreach (var truck in trucks)
                    AdvanceSurrenderVote(current, truck.Crew, authority.Epoch);
        }
        if (acceptedLoss is not { } loss || !current.Downed(loss.Target) ||
            loss.Kind == PrivateControlKind.CrewWipeAccepted && !allDown)
            return;
        var exited = trucks.SingleOrDefault(truck => truck.Crew == loss.Target);
        var bodies = avatars.Where(entry => transfer.OriginOf(entry.Key)?.Party == loss.Target)
            .Select(entry => new Body(new Life(entry.Key, 0), current.State(entry.Value), 0, 0, 0)).ToArray();
        var owner = transfer.OriginOf(bodies.FirstOrDefault().Life.Member)?.SaveAuthority;
        if (exited is not null && owner is { } saveAuthority &&
            authority.ResolveCrewLoss(saveAuthority, exited.Truck, loss.Action, bodies) is { } departure)
        {
            current.ConfirmLoss(loss.Target);
            lossDeparture = departure;
        }
    }

    // The shared-world bootstrap supplies the stock mission truck and the resolved
    // encounter identities after generation. The parked transport trial cannot bind it.
    private PhotonTruckDeparture? BindStockTruck(EncounterRoster roster, DepartureAuthority authority, Guid truck, StockTruckSeal seal,
        IReadOnlyDictionary<Guid, PlayerAvatar> avatars)
    {
        if (transfer.TransportOnly || !SharedReady || Failure is not null ||
            Observe(transfer.EncounterRoom) is not { Open: false } || PhotonNetwork.CurrentRoom is not { } room ||
            PhotonRoomContract.ReadPresent(room, transfer.EncounterRoom, Region, encounterIds) is not { } actors ||
            actors.Keys.Any(member => transfer.OriginOf(member)?.Party != roster.CrewOf(member)))
            return null;

        return PhotonTruckDeparture.Bind(transfer.EncounterRoom, room, actors, fence.LocalMember, roster, authority, truck, seal, avatars, log);
    }

    public Departure? VerifiedStockTruckTransition => lossDeparture ?? truckDeparture?.VerifiedTransition ?? secondTruckDeparture?.VerifiedTransition;
    public CrewSettlement? SettlementFor(Departure departure)
    {
        var member = departure.TravelRoster.FirstOrDefault();
        if (transfer.OriginOf(member) is not { } origin || extraction?.Settlement(origin, departure) is not { } payout)
            return null;
        if (departure.CrewLost)
            return payout;
        return Observe(transfer.EncounterRoom) is { } view && loadouts.Settle(departure, origin.Party, view.Master) is { } changes
            ? payout with { LoadoutDigest = changes.Digest } : null;
    }
    public bool SeparateDepartureGear(CrewSettlement settlement) => settlement.CrewLost || loadouts.SeparateGear(settlement.Crew, settlement.Attempt);
    public bool ConfirmGearSeparation(CrewSettlement settlement)
    {
        if (!settlement.CrewLost)
            return loadouts.ConfirmSeparation(settlement);
        loadouts.RetireCrew(settlement.Crew);
        return lossDeparture?.Key.Attempt == settlement.Attempt;
    }
    public bool IsLivingSurvivor(Guid member, Guid departingCrew) => transfer.OriginOf(member)?.Party != departingCrew &&
        extraction?.IsAlive(member) == true;
    public void TickStockTruck(float seconds)
    {
        if (ReconnectPending)
            return;
        if (Failure is { } error)
        {
            truckDeparture?.Stop(error);
            secondTruckDeparture?.Stop(error);
        }
        truckDeparture?.Tick(seconds, DateTimeOffset.UtcNow);
        secondTruckDeparture?.Tick(seconds, DateTimeOffset.UtcNow);
        if (missionQuorum.Released && Failure is null)
            loadouts.Observe();
    }

    public bool RequestHandoffReopens(Guid planId) => VerifiedStockTruckTransition is not null && flow.RequestHandoffReopens(planId);

    public DepartureHandoff? PrepareHandoff(DepartureAuthority authority, IEnumerable<Departure> wave, Guid planId,
        IEnumerable<HandoffPeer> eligiblePeers, WorldStamp stamp, DateTimeOffset deadline)
    {
        var departures = wave.ToArray();
        var lossStaged = departures.Length == 1 && lossDeparture is not null && ReferenceEquals(departureAuthority, authority) &&
            ReferenceEquals(lossDeparture, departures[0]);
        if (Failure is not null || (!lossStaged && truckDeparture?.CanStage(authority, departures) != true &&
            secondTruckDeparture?.CanStage(authority, departures) != true) ||
            Observe(transfer.EncounterRoom) is not { Open: false } room)
            return null;

        var plan = transfer.PrepareHandoff(authority, departures, planId, room.Master, eligiblePeers, stamp, flow.HandoffProofs(planId),
            DateTimeOffset.UtcNow, deadline);
        return plan is not null && flow.StageHandoff(plan) ? plan : null;
    }

    public bool CheckpointReconciled(WorldStamp checkpoint) => flow.CheckpointReconciled(checkpoint, DateTimeOffset.UtcNow);

    public bool ContinuityReconciled(WorldStamp verifiedWorld, int epoch, bool objectControlVerified, bool simulationResumed)
    {
        var observed = fence.ObserveLocalContinuity(verifiedWorld, epoch, objectControlVerified, simulationResumed);
        return observed.HasValue && flow.ContinuityReconciled(observed.Value, DateTimeOffset.UtcNow);
    }

    public bool RememberOwnSettlement(CrewSettlement settlement)
    {
        if (transfer.OriginOf(fence.LocalMember) is not { } origin || !settlement.Matches(origin) ||
            returningSettlement.HasValue && returningSettlement != settlement)
            return false;
        if (returningSettlement == settlement)
            return settlement.CrewLost || returningLoadout is not null;
        if (settlement.CrewLost)
        {
            if (lossDeparture?.Key.Attempt != settlement.Attempt)
                return false;
            returningSettlement = settlement;
            return true;
        }
        if (VerifiedStockTruckTransition is not { } departure || Observe(transfer.EncounterRoom) is not { } view ||
            loadouts.Settle(departure, origin.Party, view.Master)?.Changes is not { } changes || changes.Digest != settlement.LoadoutDigest)
            return false;
        returningSettlement = settlement;
        returningLoadout = changes;
        return true;
    }

    public bool OrderOwnCrewReturn(Guid room, CrewSettlement settlement) =>
        RememberOwnSettlement(settlement) && flow.OrderOwnCrewReturn(room);

    internal void RecordMissionDeparture(CrewSettlement settlement) =>
        missionRecap?.Crews.RecordDeparture(settlement.Crew, ReadMissionTotals(settlement.Crew), settlement.CrewLost);

    private MissionCrewTotals ReadMissionTotals(Guid crew)
    {
        var (extracted, bonus) = extraction?.MissionEarnings(crew) ?? default;
        return new MissionCrewTotals(extracted, bonus, life?.RevivalRevision(crew) ?? 0);
    }

    public void WorldCheckpointTimedOut() => missionFailure ??= "survivor_world_checkpoint_timeout";

    public void RebindRemainingCrew(DepartureAuthority prior, EncounterRoster roster, DepartureHandoff plan, PrivateRoomView view,
        bool continuityVerified)
    {
        if (!ReferenceEquals(departureAuthority, prior) || plan.CanDepart(fence.LocalMember) || view.Master != plan.Successor ||
            view.Members.Any(plan.CanDepart) || (plan.Successor != plan.FormerMaster && !continuityVerified) ||
            mission is not { } inProgress || extraction is not { } scoring || PhotonNetwork.CurrentRoom is not { } room ||
            PhotonRoomContract.ReadPresent(room, transfer.EncounterRoom, Region, encounterIds) is not { } actors ||
            !actors.Keys.ToHashSet().SetEquals(roster.CrewMembers(roster.CrewOf(fence.LocalMember))) ||
            inProgress.Avatars(actors) is not { } avatars || inProgress.Layout(avatars) is not { } stockLayout)
            return;

        var remaining = roster.RemainingCrew(roster.CrewOf(fence.LocalMember));
        var ownedTruck = new[] { truckDeparture, secondTruckDeparture }.OfType<PhotonTruckDeparture>()
            .Single(truck => truck.Crew == roster.CrewOf(fence.LocalMember));
        if (!transfer.ObserveSeparatedCrew(fence.LocalMember, plan, view.Master, view.Members))
            return;
        var epoch = prior.Epoch;
        if (plan.Successor != plan.FormerMaster)
        {
            epoch = plan.SuccessorEpoch;
            if (!scoring.Promote(plan.Successor, epoch))
            {
                missionFailure = "remaining_crew_epoch_refused";
                return;
            }
        }

        var id = ownedTruck.Truck;
        var seal = ownedTruck.Seal;
        foreach (var exited in new[] { truckDeparture, secondTruckDeparture }.OfType<PhotonTruckDeparture>().Where(truck => truck != ownedTruck))
            life?.Retire(exited.Crew);
        truckDeparture?.Dispose();
        secondTruckDeparture?.Dispose();
        secondTruckDeparture = null;
        var authority = new DepartureAuthority(remaining, epoch);
        truckDeparture = BindStockTruck(remaining, authority, id, seal, avatars);
        if (truckDeparture is null)
        {
            missionFailure = "remaining_crew_truck_refused";
            return;
        }
        departureAuthority = authority;
        lifeAvatars = avatars;
        ResetSurrender();
        var expected = transfer.EncounterRoom;
        var crewLayout = scoring.LayoutDigest + loadouts.LayoutDigest;
        layout = CombinedLayout(stockLayout, crewLayout);
        var map = plan.Checkpoint.MapInstance;
        world = new StockWorldContinuity(expected, room, map, layout, fence.LocalMember, remaining, avatars,
            () => inProgress.Layout(avatars) is { } current ? CombinedLayout(current, crewLayout) : null, log);
        ReserveReconnectSeats(room, actors);
        ShowDepartureNotice(ownCrew: false);
        log.LogInfo("The remaining crew can complete its own departure from the same mission.");
    }

    public bool RestoreUnmovedOrigin() => fence.RestoreUnmovedOrigin();

    private StockOriginContinuation? GetContinuation()
    {
        if (continuation is not null)
            return continuation;
        if ((!returningSettlement.HasValue && !flow.MissionRecovery) || transfer.ReturnRoomFor(fence.LocalMember) is not { } expected ||
            Observe(expected) is not { Open: false } || transfer.OriginOf(fence.LocalMember) is not { } origin)
            return null;
        return continuation = new StockOriginContinuation(expected, fence.LocalMember, origin.SaveAuthority, originMission, returningSettlement,
            returningLoadout, loadouts.NativeMembers, originIds.Values, fence, this, reason => missionFailure ??= reason, log);
    }

    public PrivateRoomView? Observe(PrivateRoom expected)
    {
        if (PhotonNetwork.CurrentRoom is not { } room || fence.ObserveBoundArrival(expected) is not { } arrival)
            return null;

        var actors = PhotonRoomContract.ReadPresent(room, expected, Region, Approved(expected));
        var master = actors?.SingleOrDefault(pair => pair.Value.ActorNumber == room.MasterClientId).Key ?? Guid.Empty;
        return actors is null || master == Guid.Empty ? null : new PrivateRoomView(arrival, master, actors.Keys.ToArray(), room.IsOpen);
    }

    public bool Leave()
    {
        var route = transfer.RouteOf(fence.LocalMember);
        if (PhotonNetwork.CurrentRoom is not { } origin ||
            route == MemberRoute.LeavingOrigin && !StockMissionBootstrap.InGeneratedStockMission() ||
            !PhotonGameTransport.TryLeaveBoundRoom(fence, origin))
            return false;

        if (route == MemberRoute.LeavingEncounter)
            ShowDepartureNotice(ownCrew: true);
        return true;
    }

    private void ShowDepartureNotice(bool ownCrew)
    {
        if (!missionQuorum.Released || flow.MissionRecovery || missionRecap is not { } recap)
            return;
        try
        {
            ClearDepartureNotice();
            departureNotice = ownCrew
                ? MissionDepartureHud.Show(recap.Scene, "LAST MAP", recap.Crews.Lines(ReadMissionTotals), 12f, width: 274f)
                : MissionDepartureHud.Show(recap.Scene, "RIVAL CREW LEFT", Array.Empty<string>(), 5f);
        }
        catch (Exception error)
        {
            log.LogWarning($"The mission departure notice could not open ({error.GetType().Name}).");
        }
    }

    private void ClearDepartureNotice()
    {
        if (departureNotice)
            departureNotice!.Dismiss();
        departureNotice = null;
    }
    public bool Submit(RoomLeg leg, DateTimeOffset now) => (leg.Room != transfer.EncounterRoom || StockMissionBootstrap.InGeneratedStockMission()) &&
        PhotonGameTransport.TrySubmitRoomLeg(fence, leg, identities, now);
    public bool Seal(PrivateRoom expected) => expected == transfer.EncounterRoom
        ? PhotonGameTransport.TryCloseAdmission(fence, encounterIds)
        : PhotonGameTransport.TryCloseReturnAdmission(fence, expected, originIds);
    public OriginVerification? Reopen(PrivateRoom room, Guid challenge) => fence.ReopenLocalOrigin(room, challenge);
    public bool ArmMaster(DepartureHandoff plan) => VerifiedStockTruckTransition is not null && world?.ReadyForSwitch == true &&
        fence.ArmMasterCallback(plan, encounterIds);
    public bool SetMaster(DepartureHandoff plan, DateTimeOffset now) =>
        VerifiedStockTruckTransition is not null && world?.ReadyForSwitch == true &&
        PhotonGameTransport.TrySubmitMasterSwitch(fence, plan, transfer.EncounterRoom, encounterIds);

    public bool Send(PrivateControlPacket control) => SendToRoom(control, ReceiverGroup.Others);

    private bool SendToRoom(PrivateControlPacket control, ReceiverGroup receivers)
    {
        var room = CurrentExpected;
        if (control.Room != room.Id || control.Encounter != room.Encounter || Observe(room) is null)
            return false;

        return PhotonNetwork.RaiseEvent(ControlCode, control.Encode(),
            new RaiseEventOptions { Receivers = receivers, CachingOption = EventCaching.DoNotCache },
            new SendOptions { Reliability = true, Encrypt = true });
    }

    public void OnEvent(EventData photonEvent)
    {
        if (photonEvent.Code == StockCrewLife.EventCode)
        {
            if (Failure is null && missionQuorum.Released && !flow.MissionRecovery)
                life?.Receive(photonEvent);
            return;
        }
        if (photonEvent.Code == StockCrewLoadouts.EventCode)
        {
            var encounter = transfer.EncounterRoom;
            if (Failure is null && !flow.MissionRecovery && CurrentExpected == encounter &&
                Observe(encounter) is { Open: false } view && PhotonNetwork.CurrentRoom is { } encounterRoom &&
                encounterRoom.Players.TryGetValue(photonEvent.Sender, out var actor) && !actor.IsInactive &&
                actor.UserId is { } userId && encounterIds.TryGetValue(userId, out var member) && view.Members.Contains(member) &&
                photonEvent.CustomData is byte[] bytes && CrewLoadoutPacket.Decode(bytes, encounter) is { } packet)
                loadouts.Receive(member, view.Master, packet);
            return;
        }
        if (photonEvent.Code == StockCrewExtraction.EventCode)
        {
            if (Failure is null && missionQuorum.Released && !flow.MissionRecovery)
                extraction?.Receive(photonEvent);
            return;
        }
        if (photonEvent.Code == PhotonTruckDeparture.EventCode)
        {
            if (Failure is null && missionQuorum.Released && !flow.MissionRecovery)
            {
                truckDeparture?.Receive(photonEvent, DateTimeOffset.UtcNow);
                secondTruckDeparture?.Receive(photonEvent, DateTimeOffset.UtcNow);
            }
            return;
        }
        var expected = CurrentExpected;
        if (photonEvent.Code != ControlCode || photonEvent.CustomData is not byte[] data ||
            PrivateControlPacket.Decode(data) is not { } control || control.Room != expected.Id || control.Encounter != expected.Encounter ||
            PhotonNetwork.CurrentRoom is not { } room || !room.Players.TryGetValue(photonEvent.Sender, out var player) ||
            player.IsInactive || string.IsNullOrEmpty(player.UserId) || !Approved(expected).TryGetValue(player.UserId, out var sender))
            return;

        if (control.Kind is PrivateControlKind.ReconnectCheck or PrivateControlKind.ReconnectSeen or PrivateControlKind.ReconnectRelease)
        {
            ReceiveReconnectCheck(sender, player.ActorNumber, control, room);
            return;
        }
        if (ReconnectPending)
            return;

        if (control.Kind is PrivateControlKind.MissionLoaded or PrivateControlKind.MissionTruckReady or PrivateControlKind.MissionRefused or
            PrivateControlKind.MissionReleased or PrivateControlKind.MissionRollback or PrivateControlKind.MissionRollbackReady or PrivateControlKind.MissionRollbackStart)
        {
            if (expected == transfer.EncounterRoom && !room.IsOpen && Failure is null && (missionQuorum.Authority != Guid.Empty ||
                Observe(expected) is { } view && missionQuorum.MatchesRoster(view.Members) && missionQuorum.BindAuthority(view.Master)))
                missionQuorum.Accept(sender, control);
            return;
        }
        if (control.Kind is PrivateControlKind.TruckSiteOffered or PrivateControlKind.TruckSiteReady or PrivateControlKind.TruckSiteReleased)
        {
            if (expected == transfer.EncounterRoom && Failure is null)
                mission?.ReceiveEntrance(sender, control);
            return;
        }
        if (control.Kind is PrivateControlKind.WorldOffered or PrivateControlKind.WorldStaged)
        {
            if (expected == transfer.EncounterRoom && Failure is null)
                world?.Receive(sender, control, Observe(expected));
            return;
        }
        if (control.Kind is PrivateControlKind.CrewWipeAccepted or PrivateControlKind.CrewSurrenderOpened or
            PrivateControlKind.CrewSurrenderBallot or PrivateControlKind.CrewSurrenderStarted or
            PrivateControlKind.CrewSurrenderClosed or PrivateControlKind.CrewSurrenderAccepted)
        {
            if (expected == transfer.EncounterRoom && Observe(expected) is { Open: false } view)
                RecordCrewLoss(sender, control, view);
            return;
        }
        if (control.Kind is PrivateControlKind.ShopOffered or PrivateControlKind.ShopReady or PrivateControlKind.ShopTravel or PrivateControlKind.ShopLoaded)
        {
            if (Failure is null && expected != transfer.EncounterRoom)
                GetContinuation()?.Receive(sender, control);
            return;
        }
        flow.Accept(sender, control, DateTimeOffset.UtcNow);
    }

    public void OnLeftRoom()
    {
        if (localReconnect)
            return;
        ClearStockTruck();
        flow.LeftRoom();
    }
    public void OnConnectedToMaster() => flow.MasterServiceReady();
    public void OnJoinedRoom()
    {
        if (localReconnect)
            BindRejoinedRoom();
        else
            flow.JoinedRoom(DateTimeOffset.UtcNow);
    }
    public void OnJoinRoomFailed(short returnCode, string message)
    {
        if (localReconnect)
            reconnectError = "reserved_room_rejoin_refused";
        else
            flow.RoomRequestFailed(RoomMove.Join, returnCode == ErrorCode.GameDoesNotExist, DateTimeOffset.UtcNow);
    }
    public void OnCreateRoomFailed(short returnCode, string message) =>
        flow.RoomRequestFailed(RoomMove.Create, missingNamedRoom: false, DateTimeOffset.UtcNow);
    public void OnDisconnected(DisconnectCause cause)
    {
        if (localReconnect)
        {
            if (!CandidateDisconnect(cause))
                reconnectError = "rejoin_connection_refused";
            return;
        }
        ClearDepartureNotice();
        ClearStockTruck();
        flow.Disconnected();
    }

    public void OnRoomPropertiesUpdate(Hashtable propertiesThatChanged)
    {
        if (propertiesThatChanged.TryGetValue(RoomIsOpen, out var open) && open is false)
            flow.ObserveClosedRoomEcho();
    }

    public void OnMasterClientSwitched(Player newMasterClient)
    {
        if (RetainAuthorityForReconnect(newMasterClient))
            return;
        if (CurrentExpected == transfer.EncounterRoom && Observe(transfer.EncounterRoom) is not null)
        {
            if (fence.ObserveExpectedMaster(newMasterClient))
                world?.MasterChanged(newMasterClient);
            else
                flow.UnexpectedMasterChange();
        }
    }

    public void OnConnected() { }
    public void OnRegionListReceived(RegionHandler regionHandler) { }
    public void OnCustomAuthenticationResponse(Dictionary<string, object> data) { }
    public void OnCustomAuthenticationFailed(string debugMessage) => flow.Disconnected();
    public void OnFriendListUpdate(List<FriendInfo> friendList) { }
    public void OnCreatedRoom() { } // OnJoinedRoom validates the room and binds the route.
    public void OnJoinRandomFailed(short returnCode, string message) { }
    public void OnPlayerEnteredRoom(Player newPlayer)
    {
        if (newPlayer.HasRejoined && PhotonNetwork.CurrentRoom is { } room && RecognizesReconnectSeat(room, newPlayer))
            BeginReconnectHold(DateTimeOffset.UtcNow);
    }
    public void OnPlayerLeftRoom(Player otherPlayer)
    {
        if (otherPlayer.IsInactive && PhotonNetwork.CurrentRoom is { } room && RecognizesReconnectSeat(room, otherPlayer))
        {
            ResetReconnectProof();
            BeginReconnectHold(DateTimeOffset.UtcNow);
        }
    }
    public void OnPlayerPropertiesUpdate(Player targetPlayer, Hashtable changedProps) { }

    private IReadOnlyDictionary<string, Guid> Approved(PrivateRoom room) => room == transfer.EncounterRoom ? encounterIds : originIds;
    private PrivateRoom CurrentExpected =>
        PhotonNetwork.CurrentRoom is { } room && PhotonRoomContract.Matches(room, transfer.EncounterRoom, Region)
            ? transfer.EncounterRoom
            : transfer.ReturnRoomFor(fence.LocalMember) ?? transfer.EncounterRoom;

    private void ClearStockTruck()
    {
        DisposeEncounterReconnect();
        ResetSurrender();
        world = null;
        life?.Dispose();
        life = null;
        truckDeparture?.Dispose();
        truckDeparture = null;
        secondTruckDeparture?.Dispose();
        secondTruckDeparture = null;
        mission?.Dispose();
        mission = null;
        extraction = null;
    }

    private void ResetSurrender()
    {
        surrenderVotes.Clear();
        surrenderCommands.Clear();
        pendingBallot = null;
        acceptedLoss = null;
        lossDeparture = null;
        surrenderMenu.Draw(null);
    }

    public void Dispose()
    {
        ClearDepartureNotice();
        ClearStockTruck();
        continuation?.Dispose();
        PhotonNetwork.RemoveCallbackTarget(this);
    }
}
