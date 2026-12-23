using System.Globalization;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using Rivals.Rules;
using Steamworks;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Rivals.Plugin;

internal sealed partial class InternetFixtureLaunch : IDisposable
{
    private static InternetFixtureLaunch? active;
    private static readonly FieldInfo AvatarSteam = AccessTools.DeclaredField(typeof(PlayerAvatar), "steamID");
    private readonly Harmony harmony = new(RivalsPlugin.Id + ".internet-lobby");
    private string compatibility = "";
    private readonly TimeSpan preGameTimeout;
    private readonly TimeSpan queueTimeout;
    private readonly Func<int> chance;
    private readonly Action selectedInternet;
    private readonly Func<bool> canSelectInternet;
    private readonly ManualLogSource log;
    private readonly RivalsLobbyMenu menu;
    private readonly RivalsModLoadout loadout;
    private readonly RivalPoolPopulation? population;
    internal RivalsMatchmakingPreferences Preferences { get; }
    internal SplitRivalLobby Split { get; }
    internal bool CanRouteSplit => canSelectInternet() && !BlocksMovement && !Searching;
    private readonly PlatformBindings platform = new();
    private readonly HashSet<ulong> peers = new();
    private readonly HashSet<ulong> releaseSent = new();
    private SteamLobbyTransport? relay;
    private InternetLobbyCoordinator? coordinator;
    private InternetLobbyCode? code;
    private InternetLobby? origin;
    private Room? originRoom;
    private InternetQueueExit? exit;
    private DateTimeOffset exitDeadline;
    private InternetLobbyState? state;
    private string? sealedPlan;
    private FixtureInvitation? invitation;
    private FixtureReadiness? ready;
    private OriginCheckpoint? checkpoint;
    private DateTimeOffset nextReport;
    private DateTimeOffset lastState;
    private DateTimeOffset releaseAt;
    private DateTimeOffset copiedCodeUntil;
    private bool armed;
    private bool stopped;
    private bool moved;
    private string message = "";

    private InternetFixtureLaunch(TimeSpan preGameTimeout, TimeSpan queueTimeout, Func<int> chance,
        Func<bool> canSelectInternet, Action selectedInternet, ManualLogSource log, bool localSearchEnabled, bool friendSearchEnabled,
        RivalsModLoadout loadout, RivalPoolPopulation? population, RivalsMatchmakingPreferences preferences)
    {
        this.preGameTimeout = preGameTimeout;
        this.queueTimeout = queueTimeout;
        this.chance = chance;
        this.canSelectInternet = canSelectInternet;
        this.selectedInternet = selectedInternet;
        this.log = log;
        LocalSearchEnabled = localSearchEnabled;
        FriendSearchEnabled = friendSearchEnabled;
        this.loadout = loadout;
        this.population = population;
        Preferences = preferences;
        Split = new SplitRivalLobby(this, loadout, log);
        menu = new RivalsLobbyMenu(this);
    }

    public static InternetFixtureLaunch? Open(TimeSpan preGameTimeout, TimeSpan queueTimeout, Func<int> chance,
        Func<bool> canSelectInternet, Action selectedInternet, ManualLogSource log, bool localSearchEnabled, bool friendSearchEnabled,
        RivalsModLoadout loadout, RivalPoolPopulation? population, RivalsMatchmakingPreferences preferences)
    {
        if (active is not null)
            return null;
        if (!NativeOriginSaves.IsDisposableProfile())
        {
            log.LogWarning("Rivals multiplayer needs the isolated test-save folder or a marked disposable profile.");
            return null;
        }
        var control = new InternetFixtureLaunch(preGameTimeout, queueTimeout, chance,
            canSelectInternet, selectedInternet, log, localSearchEnabled, friendSearchEnabled, loadout, population, preferences);
        try
        {
            control.harmony.Patch(GameMethods.Resolve(StockMissionBootstrap.StockAdvance),
                prefix: new HarmonyMethod(typeof(InternetFixtureLaunch), nameof(ObserveMissionLaunch)),
                postfix: new HarmonyMethod(typeof(InternetFixtureLaunch), nameof(QueueMissionLaunch)));
            control.harmony.Patch(AccessTools.DeclaredMethod(typeof(MenuPageLobby), "Start"),
                postfix: new HarmonyMethod(typeof(InternetFixtureLaunch), nameof(AddLobbyEntry)));
            control.harmony.Patch(AccessTools.DeclaredMethod(typeof(MenuPagePopUpTextInput), "SetupButtonNavigation"),
                postfix: new HarmonyMethod(typeof(InternetFixtureLaunch), nameof(WireJoinNavigation)));
            control.harmony.Patch(AccessTools.DeclaredMethod(typeof(MenuPagePopUpTextInput), "ButtonEventConfirm"),
                prefix: new HarmonyMethod(typeof(InternetFixtureLaunch), nameof(BeforeJoinConfirm)));
            control.Split.Install(control.harmony);
            SceneManager.activeSceneChanged += control.OnSceneChanged;
            active = control;
            return control;
        }
        catch
        {
            control.Dispose();
            throw;
        }
    }

    public bool BlocksMovement => armed && !moved;
    public bool BlocksModeSwitch => BlocksMovement || ((relay is not null || Searching || HasPrivateCode) && !moved);
    public bool NeedsOriginRestored => stopped && BlocksMovement;
    internal bool HasCode => relay is not null;
    internal bool CanCancelCode => HasPrivateCode && !armed && !moved;
    internal string? HostedCode => privateRunCode is { } key && key.Host == (ulong)SteamClient.SteamId ? key.ToString() : null;
    internal string Message => HasCode && DateTimeOffset.UtcNow < copiedCodeUntil ? $"{message}\nCode copied." : message;
    public void OriginRestored() => armed = false;

    public void Draw(bool activeTransfer, KeyCode hotkey)
    {
        if (activeTransfer && !Split.Active)
        {
            ClosePanel();
            return;
        }
        if (RivalsHotkeys.Released(hotkey) is { } key)
        {
            if (menu.IsOpen)
                ClosePanel();
            else if (Split.Active && !Split.Recruiting)
                menu.OpenGroups();
            else
                OpenPanel();
            key.Use();
        }
    }

    internal void OpenPanel() => menu.Open();
    internal void ClosePanel() => menu.Close();
    private void OnSceneChanged(Scene from, Scene to) => ClosePanel();
    private static void AddLobbyEntry(MenuPageLobby __instance) => active?.menu.AttachLobbyEntry(__instance);
    private static void WireJoinNavigation(MenuPagePopUpTextInput __instance) => active?.menu.WireJoinNavigation(__instance);
    private static bool BeforeJoinConfirm(MenuPagePopUpTextInput __instance) => active?.menu.BeforeJoinConfirm(__instance) ?? true;

    internal void HostCode() => Start(null, $"Code ready. Waiting for {Preferences.PrivateCrews} private crews.");

    internal string? TryJoinCode(string? input)
    {
        var (entry, feedback) = InternetJoinFeedback.Submit(input);
        if (entry is not { } invitationCode)
            return feedback;
        return Start(invitationCode, feedback) ? null : message;
    }

    internal void CopyCode()
    {
        if (HostedCode is { } value)
        {
            GUIUtility.systemCopyBuffer = value;
            copiedCodeUntil = DateTimeOffset.UtcNow.AddSeconds(3);
        }
    }

    internal void CancelCode()
    {
        if (CanCancelCode)
            CancelPrivateRun();
    }

    private bool Start(InternetLobbyCode? join, string startedMessage)
    {
        if (Split.Active || HasCode || HasPrivateCode || Searching || RunSearchActive)
            return false;
        if (!StockMissionBootstrap.InMatchmakingStaging() || PhotonNetwork.CurrentRoom is not { IsOffline: false, IsVisible: false })
        {
            message = "Use a join code in a private lobby or at the truck.";
            return false;
        }
        if (!canSelectInternet())
        {
            message = "Wait for the prepared pairing to finish or expire before using an internet code.";
            return false;
        }
        if (!SteamClient.IsValid || !SteamClient.IsLoggedOn)
        {
            message = "Sign in to Steam and enter the game first.";
            return false;
        }
        var local = (ulong)SteamClient.SteamId;
        var key = join ?? InternetLobbyCode.Create(local, Preferences.PrivateCrews);
        if (join.HasValue && key.Host == local)
        {
            message = "This code belongs to your Steam account. Paste a code from another player.";
            return false;
        }
        if (!ReadModCompatibility() || !OpenRelay(key, !join.HasValue, startedMessage, waitForPrivateCrews: true))
            return false;
        privateRunCode = key;
        privateRunSlot = NativeOriginSaves.SelectedRunSlot;
        return true;
    }

    private bool ReadModCompatibility(bool refresh = true)
    {
        if (loadout.Read(refresh).GetAwaiter().GetResult() is { } profile)
        {
            inviteLoadout = profile;
            compatibility = profile.Fingerprint;
            return true;
        }
        message = "Rivals could not read the loaded mod list. Your private lobby can continue.";
        return false;
    }

    private bool OpenRelay(InternetLobbyCode key, bool hosting, string startedMessage, ulong? expectedGuest = null,
        bool waitForPrivateCrews = false)
    {
        try
        {
            var opened = SteamLobbyTransport.Open(key, hosting, expectedGuest);
            if (opened is null)
            {
                message = hosting ? "Steam could not open the internet lobby." : "Steam could not start the connection to the Rivals host.";
                return false;
            }
            stopped = false;
            moved = false;
            armed = false;
            relay = opened;
            code = key;
            coordinator = hosting ? new InternetLobbyCoordinator(key, compatibility, waitForPrivateCrews) : null;
            lastState = DateTimeOffset.UtcNow;
            nextReport = default;
            selectedInternet();
            message = startedMessage;
            return true;
        }
        catch (Exception error)
        {
            Stop(hosting ? "Steam could not open the internet lobby." : "Steam could not start the connection to the Rivals host.", error);
            return false;
        }
    }

    public void Poll(RivalsPlugin plugin, DateTimeOffset now)
    {
        if (Split.Poll(now))
        {
            menu.Refresh();
            return;
        }
        PollPrivateCode(now);
        PollRunSearch(now);
        menu.AttachLobbyEntry(MenuPageLobby.instance);
        menu.Refresh();
        PollLocalSearch(now);
        PollFriendSearch(now);
        if (relay is not { } transport || code is not { } key || stopped || now < nextReport)
            return;
        nextReport = now.AddMilliseconds(220);
        if (moved)
        {
            if (now >= releaseAt.AddSeconds(8))
                ClearRelay();
            return;
        }

        try
        {
            transport.Poll(now);
            if (!LocalRelayReady(transport))
                return;
            var local = (ulong)SteamClient.SteamId;
            while (transport.Disconnected(out var disconnected))
            {
                peers.Remove(disconnected);
                invitePeers.Remove(disconnected);
                coordinator?.Disconnect(disconnected);
            }
            while (transport.Read(out var frame))
            {
                if (coordinator is not null && Split.Active && !Split.Recruiting && !Split.AcceptsCrew(frame.Sender, null))
                {
                    transport.Drop(frame.Sender);
                    continue;
                }
                if (!Searching && ReadInviteDiagnostics(transport, key, frame, now))
                    continue;
                if (coordinator is { } host)
                {
                    var incoming = InternetLobbyWire.DecodeReport(frame.Packet);
                    if (!Searching && incoming is not null &&
                        incoming.Secret == key.Secret && InviteReportIncompatible(frame.Sender, incoming))
                    {
                        transport.Authenticate(frame.Sender);
                        if (peers.Remove(frame.Sender))
                            host.Disconnect(frame.Sender);
                        continue;
                    }
                    if (incoming is null ||
                        (Split.Active && !Split.Recruiting && !Split.AcceptsCrew(frame.Sender, incoming.Origin)) ||
                        (localSearch is { } automatic && (frame.Sender != automatic.ExpectedPeer ||
                            incoming.Origin is not { Seats.Length: 1 } || !AllowsLocalPeer(frame.Sender))) ||
                        (friendSearch is { } friends && (frame.Sender != friends.ExpectedPeer ||
                            incoming.Origin is not { Seats.Length: 1 } || !AllowsSearchPeer(friends, frame.Sender))) ||
                        !host.Submit(frame.Sender, incoming, now))
                        transport.Drop(frame.Sender);
                    else
                    {
                        transport.Authenticate(frame.Sender);
                        peers.Add(frame.Sender);
                    }
                }
                else if (frame.Sender == key.Host && InternetLobbyWire.DecodeState(frame.Packet) is { } update)
                {
                    state = update;
                    lastState = now;
                }
            }
            if (transport.HostDisconnected || (coordinator is null && now - lastState > TimeSpan.FromSeconds(25)))
            {
                Stop(InternetJoinFeedback.HostUnavailable(state is not null));
                return;
            }

            if (!Searching)
            {
                TrackOrigin();
                SendInviteDiagnostics(transport, key, now);
            }
            if (stopped)
                return;
            var report = new InternetLobbyReport(key.Secret, compatibility, origin, exit,
                ready.HasValue ? invitation!.Encounter : Guid.Empty, ready, armed);
            if (coordinator is { } coordinatorState)
            {
                if (!coordinatorState.Submit(local, report, now))
                {
                    Stop("Internet lobby roster or readiness changed. Continue your stock run.");
                    return;
                }
                foreach (var peer in peers)
                    if (coordinatorState.StateFor(peer, now) is { } peerState &&
                        transport.SendToPeer(peer, InternetLobbyWire.Encode(peerState)) && peerState.Status == InternetLobbyStatus.Released)
                        releaseSent.Add(peer);
                state = coordinatorState.StateFor(local, now);
            }
            else
                transport.SendToHost(InternetLobbyWire.Encode(report));

            if (state is { } snapshot)
                Advance(plugin, snapshot, local, now);
            if (!HasPrivateCode && !stopped && invitation is null && exit.HasValue && now >= exitDeadline)
            {
                exit = null;
                Stop("The internet lobby did not match in time. Continue your stock run.");
            }
        }
        catch (Exception error)
        {
            Stop("Internet lobby stopped. Continue your stock run.", error);
        }
    }

    private void Advance(RivalsPlugin plugin, InternetLobbyState snapshot, ulong local, DateTimeOffset now)
    {
        if (snapshot.Status == InternetLobbyStatus.Expired || invitation is { } selected && now >= selected.Deadline)
        {
            Stop(InternetJoinFeedback.Expired);
            return;
        }
        message = snapshot.Status switch
        {
            InternetLobbyStatus.DifferentRegion => "The crews are in different Photon regions.",
            InternetLobbyStatus.DifferentMission => "The crews have no compatible stock mission.",
            InternetLobbyStatus.Eligible when HasPrivateCode => privateLaunch.HasValue ?
                $"Waiting for all {PrivateCrewCount} crews to start." : $"All {PrivateCrewCount} crews are here. Start when ready.",
            InternetLobbyStatus.Eligible => "Both crews are ready. Start your missions within the queue window.",
            InternetLobbyStatus.Matched or InternetLobbyStatus.Released => "Crews matched. Waiting for the original missions and saves.",
            _ when HasPrivateCode => $"Waiting for {PrivateCrewCount} private crews.",
            _ => exit.HasValue ? "Waiting for the other crew to start its mission." : "Waiting for both private crews to reach staging."
        };
        if (snapshot.Status is not (InternetLobbyStatus.Matched or InternetLobbyStatus.Released))
            return;
        if (sealedPlan is not null && sealedPlan != snapshot.Plan)
        {
            Stop("Internet lobby offered a conflicting match.");
            return;
        }
        if (invitation is null)
        {
            if (origin is not { } lobby || (lobby.Owner == local && !exit.HasValue) ||
                FixtureInvitation.Parse(snapshot.Plan, compatibility, now) is not { Mission: not null } incoming ||
                (HasPrivateCode && incoming.Parties.Count != PrivateCrewCount) ||
                (Searching && incoming.Parties.Any(crew => crew.Members.Count != 1)) ||
                !PreparedFixtureLaunch.TryOrigin(incoming, out _, out _, out var current) || !ReferenceEquals(current, originRoom))
            {
                Stop("Internet lobby did not match this private stock roster.");
                return;
            }
            sealedPlan = snapshot.Plan;
            invitation = incoming;
        }
        if (HasPrivateCode && privateLaunch is { } launch)
            StartPrivateMap(launch);
        if (!StockMissionBootstrap.InGeneratedStockMission())
            return;
        if (ready is null)
        {
            if (!PreparedFixtureLaunch.TryOrigin(invitation, out var party, out var member, out var room) ||
                invitation.Mission is not { } mission || !StockMissionBootstrap.Resolve(mission))
                return;
            checkpoint = member == party.SaveAuthority
                ? NativeOriginSaves.CaptureActiveOrigin(party, member, invitation.OriginRooms[party.Id]) : null;
            ready = invitation.CheckReadiness(member, Guid.NewGuid(), PreparedFixtureLaunch.StockRoomSeal(room, party.Region), checkpoint);
            if (ready is null)
                return;
        }
        if (!armed && ready is { } own && snapshot.Receipts.Contains(own) &&
            invitation.ReadyOffer(now, snapshot.Receipts, out var anchors) is { } offer)
        {
            var ownParty = invitation.Parties.Single(party => party.Members.Any(member => member.Id == own.Member));
            var transfer = PrivateTransfer.Prepare(offer, invitation.Creator, invitation.Room, anchors, now);
            if (transfer is null || plugin.TryStartPrivateFixture(transfer, own.Member, invitation.OriginRooms[ownParty.Id],
                invitation.Approved, checkpoint, invitation.Mission!.Value) is null)
            {
                Stop("Internet lobby could not protect the original run.");
                return;
            }
            armed = true;
        }
        if (armed && snapshot.Status == InternetLobbyStatus.Released &&
            (coordinator is null || coordinator.AllParticipantsExcept(local).All(releaseSent.Contains)))
        {
            moved = true;
            releaseAt = now;
            ClosePanel();
            log.LogInfo("Internet lobby verified both original missions and saves. Moving to the private Photon encounter.");
        }
    }

    private void TrackOrigin()
    {
        var current = PhotonNetwork.CurrentRoom;
        if (current is null || current.IsOffline || current.IsVisible || !ReferenceEquals(current, originRoom) ||
            (!StockMissionBootstrap.InMatchmakingStaging() && StockMissionBootstrap.SelectedStockMission() is null))
        {
            if (invitation is not null)
            {
                Stop("The original stock lobby or mission changed during internet pairing.");
                return;
            }
            origin = null;
            originRoom = null;
            exit = null;
        }
        if (current is { IsOffline: false, IsVisible: false } && StockMissionBootstrap.LocalLobbyMission() is { } mission)
        {
            origin = ReadLobby(current, mission);
            originRoom = current;
        }
    }

    private InternetLobby? ReadLobby(Room room, StockMissionSpec mission)
    {
        if (PhotonNetwork.CloudRegion is not { Length: > 0 } region ||
            !platform.TryReadSteamRoster(out var owner, out var members) || room.Players.Count is < 1 or > 6 ||
            members.Count != room.Players.Count)
            return null;
        var seats = new List<InternetLobbySeat>();
        foreach (var player in room.Players.Values)
        {
            if (player.IsInactive || player.UserId is not { Length: > 0 } id)
                return null;
            // The local Steam identity is available in the lobby before an avatar spawns.
            var steam = (ulong)SteamClient.SteamId;
            if (!player.IsLocal)
            {
                if (!GameDirector.instance)
                    return null;
                var observed = GameDirector.instance.PlayerList.Where(avatar => avatar &&
                    ReferenceEquals(avatar.GetComponent<PhotonView>()?.Owner, player)).ToArray();
                if (observed.Length != 1 || AvatarSteam.GetValue(observed[0]) is not string steamText ||
                    !ulong.TryParse(steamText, NumberStyles.None, CultureInfo.InvariantCulture, out steam))
                    return null;
            }
            if (!members.Contains(steam) || (steam == owner) != (player.ActorNumber == room.MasterClientId))
                return null;
            seats.Add(new InternetLobbySeat(steam, id));
        }
        var lobby = new InternetLobby(PreparedFixtureLaunch.StockRoomSeal(room, region), region, owner, mission,
            seats.OrderBy(seat => seat.Steam).ToArray());
        return lobby.Valid ? lobby : null;
    }

    private static bool ObserveMissionLaunch(bool __0, bool __1, RunManager.ChangeLevelType __2, out (Room Room, TimeSpan Timeout)? __state)
    {
        __state = null;
        if (__1 && active is { RunSearchActive: true } endingRun)
            endingRun.EndRunSearch();
        if (__1 && active is { HasPrivateCode: true } endingCode)
            endingCode.CancelPrivateRun();
        if (active is not { } launch || !PhotonNetwork.IsMasterClient ||
            StockMissionBootstrap.MissionLaunchTimeout(__0, __1, __2, launch.preGameTimeout, launch.queueTimeout) is not { } timeout ||
            PhotonNetwork.CurrentRoom is not { IsOffline: false, IsVisible: false } room)
            return true;
        if (launch.Split.Routing)
            return false;
        if (launch.Split.Recruiting)
        {
            launch.Split.Begin();
            return false;
        }
        if (launch.HasPrivateCode)
            return !launch.WaitForPrivateLaunch(room, __2);
        if (launch.stopped || launch.moved || launch.invitation is not null || launch.exit is not null ||
            (!launch.HasCode && !launch.Searching))
            return true;
        try
        {
            if (launch.friendSearch is { } friends)
            {
                if (friends.Ticket.Queued)
                    return true;
                if (!launch.ValidFriendOrigin(friends) || !LocalLobbyPool.AllowsEncounter(launch.chance(),
                    System.Security.Cryptography.RandomNumberGenerator.GetInt32(100)))
                    launch.Stop("Find rivals skipped. Your stock mission continues.");
                else
                    __state = (room, timeout);
                return true;
            }
            if (launch.localSearch is { } search)
            {
                if (!launch.ValidLocalOrigin(search) || !LocalLobbyPool.AllowsEncounter(launch.chance(),
                    System.Security.Cryptography.RandomNumberGenerator.GetInt32(100)))
                {
                    launch.Stop("Local search skipped. Your stock mission continues.");
                    return true;
                }
                __state = (room, timeout);
                return true;
            }
            launch.TrackOrigin();
            if (launch.origin is { } origin && ReferenceEquals(launch.originRoom, room) &&
                origin.Owner == (ulong)SteamClient.SteamId && LocalLobbyPool.AllowsEncounter(launch.chance(),
                    System.Security.Cryptography.RandomNumberGenerator.GetInt32(100)))
                __state = (room, timeout);
        }
        catch (Exception error)
        {
            launch.Stop("Internet lobby could not verify this mission launch. Continue your stock run.", error);
        }
        return true;
    }

    private static void QueueMissionLaunch((Room Room, TimeSpan Timeout)? __state)
    {
        if (active is not { stopped: false } launch || __state is not { } intent ||
            !ReferenceEquals(PhotonNetwork.CurrentRoom, intent.Room) || StockMissionBootstrap.SelectedStockMission() is null)
            return;
        if (launch.friendSearch is { } friends)
        {
            launch.QueueFriendSearch(friends, DateTimeOffset.UtcNow, intent.Timeout);
            return;
        }
        if (launch.localSearch is { } search)
        {
            search.Deadline ??= DateTimeOffset.UtcNow + intent.Timeout;
            launch.message = "Searching this Windows account for a second private crew.";
            return;
        }
        if (!launch.HasCode)
            return;
        launch.exit = new InternetQueueExit(Guid.NewGuid(), (int)intent.Timeout.TotalSeconds);
        launch.exitDeadline = DateTimeOffset.UtcNow + intent.Timeout;
        launch.nextReport = default;
    }

    private void Stop(string? reason, Exception? error = null)
    {
        stopped = true;
        message = reason ?? "";
        if (reason is not null)
            log.LogWarning(error is null ? reason : $"{reason} ({error.GetType().Name})");
        ClearRelay();
    }

    private void ClearRelay()
    {
        ClearInviteDiagnostics();
        ClearLocalSearch();
        ClearFriendSearch();
        relay?.Dispose();
        relay = null;
        coordinator = null;
        code = null;
        copiedCodeUntil = default;
        state = null;
        origin = null;
        originRoom = null;
        exit = null;
        invitation = null;
        sealedPlan = null;
        ready = null;
        checkpoint = null;
        peers.Clear();
        releaseSent.Clear();
    }

    public void Dispose()
    {
        menu.Dispose();
        Split.Dispose();
        SceneManager.activeSceneChanged -= OnSceneChanged;
        ClearRelay();
        harmony.UnpatchSelf();
        if (ReferenceEquals(active, this))
            active = null;
    }
}
