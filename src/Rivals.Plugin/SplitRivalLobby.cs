using System.Globalization;
using BepInEx.Logging;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using Rivals.Rules;
using Steamworks;
using Steamworks.Data;
using UnityEngine.SceneManagement;

namespace Rivals.Plugin;

internal sealed class SplitRivalLobby(InternetFixtureLaunch launch, RivalsModLoadout loadout, ManualLogSource log)
{
    private const string BuildKey = "rivals_split_build";
    private const string RegionKey = "rivals_split_region";
    private const string RosterKey = "rivals_split_roster";
    private const string PlanKey = "rivals_split_plan";
    private const string CommitKey = "rivals_split_commit";
    private const string IdentityKey = "rivals_split_identity";
    private const string MemberBuildKey = "rivals_split_member_build";
    private const string ChoiceKey = "rivals_split_choice";
    private const string StageKey = "rivals_split_stage";
    private const string AckKey = "rivals_split_ack";
    private const string RecruitingPresence = "rivals_split_recruiting";
    private static readonly System.Reflection.MethodInfo NativeJoin = AccessTools.DeclaredMethod(typeof(SteamLobbyManager), "JoinSteamLobby");
    private readonly PlatformBindings platform = new();
    private Lobby? lobby;
    private RivalCrewRoster? roster;
    private RoutePlan? route;
    private RoutePlan? applied;
    private DateTimeOffset nextJoin;
    private DateTimeOffset routeDeadline;
    private DateTimeOffset nextRefresh;
    private DateTimeOffset nextDiscovery;
    private Task<Lobby[]>? discovery;
    private Lobby? joinOffer;
    private Lobby[] publicOffers = [];
    private bool recruitingPresenceSet;
    private int? loadScene;
    private int standardSteamCapacity = RivalCrewRoster.CrewCapacity;
    private int standardPhotonCapacity = RivalCrewRoster.CrewCapacity;
    private DateTimeOffset planDeadline;
    private Guid? failedPlan;
    private string phase = "";

    internal static SplitRivalLobby? Current { get; private set; }
    internal bool Recruiting => lobby.HasValue && applied is null;
    internal bool Active => lobby.HasValue;
    internal bool Routing => route is not null;
    internal bool HasJoinOffer => joinOffer.HasValue;
    internal string Status => phase;
    internal RivalCrewRoster? Roster => roster;
    internal ulong LocalSteam => SteamClient.IsValid ? (ulong)SteamClient.SteamId : 0;
    internal bool LocalIsCaptain => applied?.Captains.Contains(LocalSteam) == true;
    internal bool CanRevert => Recruiting && !Routing && lobby is { } native && (ulong)native.Owner.Id == LocalSteam &&
        (RoutePlan.Decode(native.GetData(PlanKey)) is not { } plan || plan.Id.ToString("N") != native.GetData(CommitKey));

    internal bool AcceptsCrew(ulong sender, InternetLobby? origin)
    {
        if (applied is not { } plan || plan.Roster.Seats.FirstOrDefault(seat => seat.Steam == sender) is not { Steam: > 0 } self)
            return false;
        if (origin is null)
            return true;
        var members = plan.Roster.Seats.Where(seat => seat.Crew == self.Crew)
            .Select(seat => new InternetLobbySeat(seat.Steam, seat.Photon)).ToHashSet();
        return origin.Owner == plan.Captains[self.Crew] && members.SetEquals(origin.Seats);
    }

    private sealed class RoutePlan(Guid id, int stage, InternetLobbyCode key, RivalCrewRoster roster, ulong[] captains)
    {
        public Guid Id { get; } = id;
        public int Stage { get; } = stage;
        public InternetLobbyCode Key { get; } = key;
        public RivalCrewRoster Roster { get; } = roster;
        public ulong[] Captains { get; } = captains;
        public string Encode() => $"{Id:N}|{Stage}|{Key}|{string.Join(",", Captains)}|{Roster.Encode()}";

        public static RoutePlan? Decode(string? value)
        {
            if (value is not { Length: > 0 and <= 4800 } ||
                value.Split('|') is not [var id, var stage, var code, var captains, var roster] ||
                !Guid.TryParseExact(id, "N", out var revision) || revision == Guid.Empty ||
                !int.TryParse(stage, NumberStyles.None, CultureInfo.InvariantCulture, out var level) ||
                InternetLobbyCode.Parse(code) is not { } key || RivalCrewRoster.Decode(roster) is not { } seats)
                return null;
            var owners = captains.Split(',');
            var activeCrews = seats.Seats.Select(seat => seat.Crew).Distinct().Count();
            if (owners.Length != RivalCrewRoster.CrewCount || activeCrews != key.CrewCount)
                return null;
            var leaders = new ulong[owners.Length];
            for (var i = 0; i < leaders.Length; i++)
                if (!ulong.TryParse(owners[i], out leaders[i]) ||
                    (leaders[i] == 0 ? seats.Seats.Any(seat => seat.Crew == i) :
                        !seats.Seats.Any(seat => seat.Crew == i && seat.Steam == leaders[i])))
                    return null;
            return new RoutePlan(revision, level, key, seats, leaders);
        }
    }

    internal void Install(Harmony harmony)
    {
        Current = this;
        foreach (var target in ProbeTargets.TransferFence.Where(target => target.Type == "NetworkConnect" ||
            target.Method is "LeavePhotonRoom" or "RestartScene"))
            harmony.Patch(GameMethods.Resolve(target), prefix: new HarmonyMethod(typeof(SplitRivalLobby), nameof(AllowStockRoute)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(MenuPageLobby), "ButtonStart"),
            prefix: new HarmonyMethod(typeof(SplitRivalLobby), nameof(StartRecruitment)));
    }

    private static bool AllowStockRoute() => Current is not { Routing: true, loadScene: null };

    private static bool StartRecruitment()
    {
        if (Current is not { Recruiting: true } split)
            return true;
        split.Begin();
        return false;
    }

    internal bool Create()
    {
        if (Active || launch.HasPrivateCode || launch.Searching || launch.RunSearchActive ||
            !StockMissionBootstrap.InMatchmakingStaging() || !PhotonNetwork.IsMasterClient ||
            PhotonNetwork.CurrentRoom is not { IsOffline: false, IsVisible: false } room ||
            !platform.TryReadNativeLobby(out var steamLobby) || (ulong)steamLobby.Owner.Id != LocalSteam ||
            PhotonNetwork.CloudRegion is not { Length: > 0 } region ||
            loadout.Read(refresh: true).GetAwaiter().GetResult() is not { } current)
            return false;
        if (!steamLobby.SetData(BuildKey, current.Fingerprint) || !steamLobby.SetData(RegionKey, region))
            return false;
        standardSteamCapacity = steamLobby.MaxMembers;
        standardPhotonCapacity = room.MaxPlayers;
        steamLobby.MaxMembers = RivalCrewRoster.Capacity;
        room.MaxPlayers = RivalCrewRoster.Capacity;
        steamLobby.SetJoinable(true);
        Advertise(steamLobby);
        Adopt(steamLobby);
        phase = "Pick a crew before starting.";
        return true;
    }

    private void Adopt(Lobby native)
    {
        lobby = native;
        native.SetMemberData(ChoiceKey, "");
        native.SetMemberData(StageKey, "");
        native.SetMemberData(AckKey, "");
    }

    private void Advertise(Lobby native)
    {
        if (launch.Preferences.FriendsOnly)
        {
            native.SetFriendsOnly();
            recruitingPresenceSet = SteamFriends.SetRichPresence(RecruitingPresence, ((ulong)native.Id).ToString(CultureInfo.InvariantCulture));
        }
        else
            native.SetPublic();
    }

    private void ClearRecruitingPresence()
    {
        if (recruitingPresenceSet && SteamClient.IsValid && SteamClient.IsLoggedOn)
            SteamFriends.SetRichPresence(RecruitingPresence, "");
        recruitingPresenceSet = false;
    }

    internal void Revert()
    {
        if (!CanRevert || lobby is not { } native || !PhotonNetwork.IsMasterClient || PhotonNetwork.CurrentRoom is not { } room)
            return;
        if (native.MemberCount > standardSteamCapacity || room.PlayerCount > standardPhotonCapacity)
        {
            phase = $"Return to the standard player limit ({standardPhotonCapacity}) first.";
            return;
        }
        native.SetJoinable(false);
        native.MaxMembers = standardSteamCapacity;
        room.MaxPlayers = standardPhotonCapacity;
        Reset();
        native.SetJoinable(true);
    }

    internal ulong? CrewOwner(SteamId steamLobby) => lobby is { } native && native.Id == steamLobby &&
        applied is { } plan && plan.Roster.Seats.FirstOrDefault(seat => seat.Steam == LocalSteam) is { Steam: > 0 } self
            ? plan.Captains[self.Crew] : null;

    internal IEnumerable<ulong>? CrewMembers(SteamId steamLobby) => lobby is { } native && native.Id == steamLobby &&
        applied is { } plan && plan.Roster.Seats.FirstOrDefault(seat => seat.Steam == LocalSteam) is { Steam: > 0 } self
            ? plan.Roster.Seats.Where(seat => seat.Crew == self.Crew).Select(seat => seat.Steam) : null;

    internal string DisplayName(ulong member) => lobby is { } native
        ? native.Members.FirstOrDefault(friend => (ulong)friend.Id == member).Name ?? "Player" : "Player";

    internal bool ChooseCrew(int crew)
    {
        if (lobby is not { } native || Routing || crew is < 0 or >= RivalCrewRoster.CrewCount ||
            (Recruiting && RoutePlan.Decode(native.GetData(PlanKey)) is not null) ||
            (applied is not null && (LocalIsCaptain || !applied.Roster.Seats.Any(seat => seat.Crew == crew))))
            return false;
        native.SetMemberData(ChoiceKey, crew.ToString(CultureInfo.InvariantCulture));
        phase = applied is null ? $"Crew {crew + 1} requested." : $"Crew {crew + 1} requested for the next transition.";
        return true;
    }

    internal bool Begin()
    {
        if (lobby is { } pending && RoutePlan.Decode(pending.GetData(PlanKey)) is not null)
            return false;
        if (lobby is not { } native || !Recruiting || (ulong)native.Owner.Id != LocalSteam || !PhotonNetwork.IsMasterClient ||
            PhotonNetwork.CurrentRoom is not { } room || roster is not { } current || current.Seats.Count != room.PlayerCount ||
            current.Seats.Select(seat => seat.Crew).Distinct().Count() < 2)
        {
            phase = "Fill at least two crews before starting.";
            return false;
        }
        var captains = new ulong[RivalCrewRoster.CrewCount];
        foreach (var group in current.Seats.GroupBy(seat => seat.Crew))
            captains[group.Key] = group.Any(seat => seat.Steam == LocalSteam) ? LocalSteam : group.First().Steam;
        var key = InternetLobbyCode.Create(LocalSteam, captains.Count(captain => captain != 0));
        // Lock recruitment before publishing the private run code to current members.
        native.SetJoinable(false);
        native.SetPrivate();
        ClearRecruitingPresence();
        if (Publish(native, new RoutePlan(Guid.NewGuid(), 0, key, current, captains), DateTimeOffset.UtcNow))
            return true;
        native.SetJoinable(true);
        Advertise(native);
        return false;
    }

    internal bool Poll(DateTimeOffset now)
    {
        if (route is { } pending)
        {
            Move(pending, now);
            return Routing;
        }
        if (now < nextRefresh)
            return false;
        nextRefresh = now.AddMilliseconds(350);
        if (!platform.TryReadNativeLobby(out var native) ||
            lobby is { } old && old.Id != native.Id ||
            StockMissionBootstrap.AtMainMenu() ||
            lobby.HasValue && applied is null && string.IsNullOrEmpty(native.GetData(BuildKey)))
        {
            Reset();
            return false;
        }
        if (lobby is null)
        {
            if (!StockMissionBootstrap.InMatchmakingStaging() || PhotonNetwork.CurrentRoom is not { IsOffline: false } ||
                string.IsNullOrEmpty(native.GetData(BuildKey)) || !loadout.Read().IsCompletedSuccessfully ||
                loadout.Read().Result?.Fingerprint != native.GetData(BuildKey))
            {
                FindRecruitingLobby(now);
                return false;
            }
            Adopt(native);
        }
        var local = new Friend(SteamClient.SteamId);
        if (applied is null)
        {
            if (PhotonNetwork.LocalPlayer?.UserId is { Length: > 0 } identity && native.GetMemberData(local, IdentityKey) != identity)
                native.SetMemberData(IdentityKey, identity);
            var build = native.GetData(BuildKey);
            if (native.GetMemberData(local, MemberBuildKey) != build)
                native.SetMemberData(MemberBuildKey, build);
        }
        if (applied is null)
            ReadRecruitment(native);
        else
            ScheduleSwaps(native, local, now);
        if (RoutePlan.Decode(native.GetData(PlanKey)) is { } plan && plan.Id != applied?.Id && plan.Id != failedPlan &&
            plan.Roster.Seats.Any(seat => seat.Steam == LocalSteam && seat.Photon == PhotonNetwork.LocalPlayer?.UserId))
        {
            var revision = plan.Id.ToString("N");
            var committed = native.GetData(CommitKey) == revision;
            if (!committed && (ulong)native.Owner.Id == LocalSteam && planDeadline != default && now >= planDeadline)
            {
                if (applied is { } previous)
                {
                    native.SetData(PlanKey, previous.Encode());
                    skippedSwapStage = plan.Stage;
                }
                else
                {
                    native.DeleteData(PlanKey);
                    native.SetJoinable(true);
                    Advertise(native);
                }
                phase = "A crew did not confirm. Try again when everyone is ready.";
                return false;
            }
            var ready = applied is null ? StockMissionBootstrap.InMatchmakingStaging() :
                StockMissionBootstrap.InTruckStaging() && launch.CanRouteSplit &&
                StatsManager.instance && StatsManager.instance.GetRunStatLevel() == plan.Stage;
            if (!ready)
                return false;
            if (native.GetMemberData(local, AckKey) != revision)
                native.SetMemberData(AckKey, revision);
            if (!committed && (ulong)native.Owner.Id == LocalSteam &&
                plan.Roster.Seats.All(seat => native.GetMemberData(new Friend((SteamId)seat.Steam), AckKey) == revision))
                committed = native.SetData(CommitKey, revision);
            if (committed)
            {
                route = plan;
                routeDeadline = now.AddSeconds(45);
                phase = "Moving to your crew lobby.";
                launch.PrepareSplitRoute();
                Move(plan, now);
                return Routing;
            }
        }
        return false;
    }

    private void ReadRecruitment(Lobby native)
    {
        roster = RivalCrewRoster.Decode(native.GetData(RosterKey));
        if ((ulong)native.Owner.Id != LocalSteam || !PhotonNetwork.IsMasterClient ||
            PhotonNetwork.CurrentRoom is not { } room || RoutePlan.Decode(native.GetData(PlanKey)) is not null)
            return;
        var verified = room.Players.Values.Where(player => !player.IsInactive).Select(player => player.UserId)
            .ToHashSet(StringComparer.Ordinal);
        var seats = new List<RivalCrewSeat>();
        var counts = new int[RivalCrewRoster.CrewCount];
        var build = native.GetData(BuildKey);
        var candidates = native.Members.Where(friend => native.GetMemberData(friend, MemberBuildKey) == build)
            .Select(friend => (Steam: (ulong)friend.Id, Photon: native.GetMemberData(friend, IdentityKey)))
            .Where(member => verified.Contains(member.Photon)).GroupBy(member => member.Photon, StringComparer.Ordinal)
            .Where(group => group.Count() == 1).Select(group => group.Single()).OrderBy(member => member.Steam).ToArray();
        foreach (var member in candidates)
        {
            var existing = roster?.Seats.FirstOrDefault(seat => seat.Steam == member.Steam);
            var crew = existing is { Steam: > 0 } known ? known.Crew : Array.IndexOf(counts, counts.Min());
            if (counts[crew] >= RivalCrewRoster.CrewCapacity)
                crew = Array.IndexOf(counts, counts.Min());
            if (counts[crew] >= RivalCrewRoster.CrewCapacity)
                return;
            counts[crew]++;
            seats.Add(new RivalCrewSeat(member.Steam, member.Photon, crew));
        }
        if (RivalCrewRoster.Create(seats) is not { } observed)
            return;
        roster = observed.ApplyRequests(ReadChoices(native), locked: false);
        var encoded = roster.Encode();
        if (encoded != native.GetData(RosterKey))
            native.SetData(RosterKey, encoded);
    }

    private int? skippedSwapStage;

    internal bool HasPendingSwap
    {
        get
        {
            if (applied is not { } current || lobby is not { } native || !StockMissionBootstrap.InTruckStaging() || !StatsManager.instance)
                return false;
            var stage = StatsManager.instance.GetRunStatLevel();
            if (stage <= current.Stage || stage == skippedSwapStage)
                return false;
            return !current.Roster.ApplyRequests(ReadChoices(native), locked: true, current.Captains).Seats.SequenceEqual(current.Roster.Seats);
        }
    }

    private void ScheduleSwaps(Lobby native, Friend local, DateTimeOffset now)
    {
        if (applied is not { } current || PhotonNetwork.CurrentRoom is not { } ||
            !StockMissionBootstrap.InTruckStaging() || !launch.CanRouteSplit || !StatsManager.instance)
        {
            if (!string.IsNullOrEmpty(native.GetMemberData(local, StageKey)))
                native.SetMemberData(StageKey, "");
            return;
        }
        var stage = StatsManager.instance.GetRunStatLevel();
        var stageText = stage.ToString(CultureInfo.InvariantCulture);
        if (native.GetMemberData(new Friend(SteamClient.SteamId), StageKey) != stageText)
            native.SetMemberData(StageKey, stageText);
        if ((ulong)native.Owner.Id != LocalSteam || stage <= current.Stage || stage == skippedSwapStage ||
            RoutePlan.Decode(native.GetData(PlanKey))?.Id != current.Id ||
            !current.Roster.Seats.All(seat => native.GetMemberData(new Friend((SteamId)seat.Steam), StageKey) == stageText))
            return;
        var next = current.Roster.ApplyRequests(ReadChoices(native), locked: true, current.Captains);
        if (!next.Seats.SequenceEqual(current.Roster.Seats))
            Publish(native, new RoutePlan(Guid.NewGuid(), stage, current.Key, next, current.Captains), now);
    }

    private static Dictionary<ulong, int> ReadChoices(Lobby native)
    {
        var requests = new Dictionary<ulong, int>();
        foreach (var friend in native.Members)
            if (int.TryParse(native.GetMemberData(friend, ChoiceKey), out var crew))
                requests[(ulong)friend.Id] = crew;
        return requests;
    }

    private bool Publish(Lobby native, RoutePlan plan, DateTimeOffset now)
    {
        if (!native.SetData(PlanKey, plan.Encode()))
            return false;
        planDeadline = now.AddSeconds(30);
        phase = "Waiting for all players to confirm their crew.";
        return true;
    }

    private void Move(RoutePlan plan, DateTimeOffset now)
    {
        var self = plan.Roster.Seats.Single(seat => seat.Steam == LocalSteam);
        var team = plan.Roster.Seats.Where(seat => seat.Crew == self.Crew).ToArray();
        var routeName = $"rivals-team-{plan.Id:N}-{self.Crew}";
        if (now >= routeDeadline)
        {
            log.LogWarning("Rivals crew room did not become ready.");
            phase = "Crew room unavailable.";
            failedPlan = plan.Id;
            route = null;
            return;
        }
        if (PhotonNetwork.CurrentRoom is { } room && room.Name != routeName)
        {
            PhotonNetwork.AutomaticallySyncScene = false;
            if (PhotonNetwork.InRoom)
                PhotonNetwork.LeaveRoom(becomeInactive: false);
            return;
        }
        if (PhotonNetwork.CurrentRoom is null)
        {
            if (PhotonNetwork.NetworkClientState != ClientState.ConnectedToMasterServer || now < nextJoin)
                return;
            nextJoin = now.AddSeconds(2);
            if (self.Steam == plan.Captains[self.Crew])
                PhotonNetwork.CreateRoom(routeName, new RoomOptions { IsVisible = false, IsOpen = true, PublishUserId = true,
                    MaxPlayers = team.Length }, TypedLobby.Default, team.Where(seat => seat != self).Select(seat => seat.Photon).ToArray());
            else
                PhotonNetwork.JoinRoom(routeName);
            return;
        }
        var crewRoom = PhotonNetwork.CurrentRoom;
        if (crewRoom.IsVisible || crewRoom.MaxPlayers != team.Length || crewRoom.GetPlayer(crewRoom.MasterClientId)?.UserId !=
            team.Single(seat => seat.Steam == plan.Captains[self.Crew]).Photon ||
            !crewRoom.Players.Values.Select(player => player.UserId).ToHashSet(StringComparer.Ordinal)
                .SetEquals(team.Select(seat => seat.Photon)))
            return;
        if (crewRoom.IsOpen)
        {
            if (PhotonNetwork.IsMasterClient)
                crewRoom.IsOpen = false;
            return;
        }
        if (loadScene is null)
        {
            if (applied is null && PhotonNetwork.IsMasterClient && NativeOriginSaves.SelectedRunSlot is null)
                SemiFunc.SaveFileCreate();
            loadScene = SceneManager.GetActiveScene().handle;
            PhotonNetwork.SceneLoadScopeCancelPending();
            PhotonNetwork.LoadLevel("Main");
            return;
        }
        if (SceneManager.GetActiveScene().handle == loadScene || !StockMissionBootstrap.InMatchmakingStaging())
            return;
        applied = plan;
        roster = plan.Roster;
        route = null;
        loadScene = null;
        PhotonNetwork.AutomaticallySyncScene = true;
        if (lobby is { } native)
            native.SetMemberData(ChoiceKey, "");
        phase = $"Crew {self.Crew + 1} ready.";
        launch.EnterSplitCode(plan.Key);
    }

    private void FindRecruitingLobby(DateTimeOffset now)
    {
        if (!launch.RunSearchActive || PhotonNetwork.CurrentRoom is not { PlayerCount: 1, IsOffline: false } ||
            !StockMissionBootstrap.InMatchmakingStaging() || !SteamClient.IsValid || !SteamClient.IsLoggedOn ||
            PhotonNetwork.CloudRegion is not { Length: > 0 } region)
        {
            joinOffer = null;
            return;
        }
        if (!loadout.Read().IsCompletedSuccessfully || loadout.Read().Result is not { } profile)
            return;
        if (discovery is { IsCompleted: true } request)
        {
            discovery = null;
            publicOffers = request.IsCompletedSuccessfully ? request.Result ?? [] : [];
        }
        var friendOffers = SteamFriends.GetFriends().Where(friend => friend.IsPlayingThisGame &&
            friend.Relationship == Relationship.Friend && !friend.IsBlocked).Select(friend => friend.GetRichPresence(RecruitingPresence))
            .Select(value => ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0)
            .Where(id => id != 0).Distinct().Select(id => new Lobby((SteamId)id)).ToArray();
        if (discovery is null && now >= nextDiscovery)
        {
            nextDiscovery = now.AddSeconds(12);
            foreach (var candidate in friendOffers)
                candidate.Refresh();
            discovery = SteamMatchmaking.LobbyList.FilterDistanceWorldwide().WithSlotsAvailable(1).WithMaxResults(10)
                .WithKeyValue(BuildKey, profile.Fingerprint).WithKeyValue(RegionKey, region).RequestAsync();
        }
        joinOffer = friendOffers.Concat(publicOffers).Where(candidate => IsRecruiting(candidate, profile.Fingerprint, region))
            .OrderByDescending(candidate => candidate.MemberCount).Select(candidate => (Lobby?)candidate).FirstOrDefault();
    }

    private bool IsRecruiting(Lobby candidate, string fingerprint, string region) =>
        (ulong)candidate.Owner.Id is var owner && owner != 0 && owner != LocalSteam &&
        !candidate.Owner.IsBlocked && (!launch.QueueFriendsOnly || candidate.Owner.Relationship == Relationship.Friend) &&
        candidate.MemberCount > 0 && candidate.MemberCount < candidate.MaxMembers &&
        candidate.GetData(BuildKey) == fingerprint && candidate.GetData(RegionKey) == region &&
        string.IsNullOrEmpty(candidate.GetData(PlanKey));

    internal void JoinRecruitingLobby()
    {
        if (joinOffer is not { } offer || !SteamLobbyManager.instance || PhotonNetwork.CurrentRoom is not { PlayerCount: 1 } ||
            PhotonNetwork.CloudRegion is not { Length: > 0 } region || !loadout.Read().IsCompletedSuccessfully ||
            loadout.Read().Result is not { } profile || !IsRecruiting(offer, profile.Fingerprint, region))
            return;
        joinOffer = null;
        launch.StopSearch();
        NativeJoin.Invoke(SteamLobbyManager.instance, [offer]);
    }

    internal void Reset()
    {
        ClearRecruitingPresence();
        if (lobby is { } native && Recruiting && (ulong)native.Owner.Id == LocalSteam &&
            native.Members.Any(member => member.Id == SteamClient.SteamId))
        {
            native.DeleteData(BuildKey);
            native.DeleteData(RegionKey);
            native.DeleteData(RosterKey);
            native.DeleteData(PlanKey);
            native.DeleteData(CommitKey);
            native.SetPrivate();
        }
        lobby = joinOffer = null;
        roster = null;
        applied = route = null;
        loadScene = null;
        failedPlan = null;
        skippedSwapStage = null;
        planDeadline = default;
        phase = "";
    }

    internal void Dispose()
    {
        Reset();
        if (ReferenceEquals(Current, this))
            Current = null;
    }
}
