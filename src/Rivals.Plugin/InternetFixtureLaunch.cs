using System.Globalization;
using System.Reflection;
using BepInEx.Bootstrap;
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
        Uri? rivalPoolEndpoint)
    {
        this.preGameTimeout = preGameTimeout;
        this.queueTimeout = queueTimeout;
        this.chance = chance;
        this.canSelectInternet = canSelectInternet;
        this.selectedInternet = selectedInternet;
        this.log = log;
        LocalSearchEnabled = localSearchEnabled;
        FriendSearchEnabled = friendSearchEnabled;
        RivalPoolEndpoint = rivalPoolEndpoint;
        menu = new RivalsLobbyMenu(this);
    }

    public static InternetFixtureLaunch? Open(TimeSpan preGameTimeout, TimeSpan queueTimeout, Func<int> chance,
        Func<bool> canSelectInternet, Action selectedInternet, ManualLogSource log, bool localSearchEnabled, bool friendSearchEnabled,
        Uri? rivalPoolEndpoint)
    {
        if (active is not null)
            return null;
        if (!NativeOriginSaves.IsDisposableProfile())
        {
            log.LogWarning("Rivals internet lobby disabled. The disposable Windows save profile needs RivalsDisposable.fixture alongside its saves folder.");
            return null;
        }
        var control = new InternetFixtureLaunch(preGameTimeout, queueTimeout, chance,
            canSelectInternet, selectedInternet, log, localSearchEnabled, friendSearchEnabled, rivalPoolEndpoint);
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
    public bool BlocksModeSwitch => BlocksMovement || ((relay is not null || Searching) && !moved);
    public bool NeedsOriginRestored => stopped && BlocksMovement;
    internal bool HasCode => relay is not null;
    internal bool CanCancelCode => HasCode && invitation is null;
    internal string? HostedCode => coordinator is not null && !Searching ? code?.ToString() : null;
    internal string Message => HasCode && DateTimeOffset.UtcNow < copiedCodeUntil ? $"{message}\nCode copied." : message;
    public void OriginRestored() => armed = false;

    public void Draw(bool activeTransfer)
    {
        if (activeTransfer)
        {
            ClosePanel();
            return;
        }
        if (Event.current is { type: EventType.KeyUp, keyCode: KeyCode.F7 } key)
        {
            if (menu.IsOpen)
                ClosePanel();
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

    internal void HostCode() => Start(null, "Code ready. Pair in the private lobby or truck staging area.");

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
            Stop(null);
    }

    private bool Start(InternetLobbyCode? join, string startedMessage)
    {
        if (HasCode || Searching)
            return false;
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
        var key = join ?? InternetLobbyCode.Create(local);
        if (join.HasValue && key.Host == local)
        {
            message = "This code belongs to your Steam account. Paste a code from another player.";
            return false;
        }
        return ReadModCompatibility() && OpenRelay(key, !join.HasValue, startedMessage);
    }

    private bool ReadModCompatibility()
    {
        try
        {
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string Digest(string path)
            {
                if (!files.TryGetValue(path, out var value))
                {
                    using var stream = File.OpenRead(path);
                    files[path] = value = RunSaveStamp.Digest(stream);
                }
                return value;
            }
            // Read after the player opts in, once the loader has registered the profile.
            var mods = Chainloader.PluginInfos.Values.Select(info =>
                new LoadedMod(info.Metadata.GUID, info.Metadata.Version.ToString(), Digest(info.Location))).ToList();
            var patchers = Path.Combine(BepInEx.Paths.BepInExRootPath, "patchers");
            var content = Directory.Exists(patchers) ? InventoryFiles(patchers, "*.dll").Select(Digest).ToList() : [];
            content.AddRange(InventoryFiles(BepInEx.Paths.PluginPath, "*").Where(IsModPayload).Select(Digest));
            compatibility = ModInventory.Fingerprint(mods, Digest(typeof(ModInventory).Assembly.Location), content);
            return true;
        }
        catch (Exception error)
        {
            message = "Rivals could not read the loaded mod list. Your private lobby can continue.";
            log.LogWarning($"Rivals mod inventory could not be read ({error.GetType().Name}).");
            return false;
        }
    }

    private static IEnumerable<string> InventoryFiles(string path, string pattern) =>
        Directory.EnumerateFiles(path, pattern, new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        });

    private static bool IsModPayload(string path)
    {
        if (string.Equals(Path.GetExtension(path), ".dll", StringComparison.OrdinalIgnoreCase))
            return true;
        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[9];
        var read = stream.Read(header);
        var magic = header[..read];
        return magic.StartsWith("UnityFS\0"u8) || magic.StartsWith("UnityRaw\0"u8) || magic.StartsWith("UnityWeb\0"u8);
    }

    private bool OpenRelay(InternetLobbyCode key, bool hosting, string startedMessage, ulong? expectedGuest = null)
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
            coordinator = hosting ? new InternetLobbyCoordinator(key, compatibility) : null;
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
                coordinator?.Disconnect(disconnected);
            }
            while (transport.Read(out var frame))
            {
                if (coordinator is { } host)
                {
                    if (InternetLobbyWire.DecodeReport(frame.Packet) is not { } incoming ||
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
                TrackOrigin();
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
            if (!stopped && invitation is null && exit.HasValue && now >= exitDeadline)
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
            InternetLobbyStatus.DifferentRegion => "The two stock lobbies are in different Photon regions.",
            InternetLobbyStatus.DifferentMission => "The two lobbies have no compatible stock mission.",
            InternetLobbyStatus.Eligible => "Both private crews are ready. Start your missions within the queue window.",
            InternetLobbyStatus.Matched or InternetLobbyStatus.Released => "Paired. Waiting for both original missions and saves.",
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
                (Searching && incoming.Parties.Any(crew => crew.Members.Count != 1)) ||
                !PreparedFixtureLaunch.TryOrigin(incoming, out _, out _, out var current) || !ReferenceEquals(current, originRoom))
            {
                Stop("Internet lobby did not match this private stock roster.");
                return;
            }
            sealedPlan = snapshot.Plan;
            invitation = incoming;
        }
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

    private static void ObserveMissionLaunch(bool __0, bool __1, RunManager.ChangeLevelType __2, out (Room Room, TimeSpan Timeout)? __state)
    {
        __state = null;
        if (active is not { stopped: false, moved: false, invitation: null, exit: null } launch ||
            (!launch.HasCode && !launch.Searching) ||
            !PhotonNetwork.IsMasterClient ||
            StockMissionBootstrap.MissionLaunchTimeout(__0, __1, __2, launch.preGameTimeout, launch.queueTimeout) is not { } timeout ||
            PhotonNetwork.CurrentRoom is not { IsOffline: false, IsVisible: false } room)
            return;
        try
        {
            if (launch.friendSearch is { } friends)
            {
                if (friends.Ticket.Queued)
                    return;
                if (!launch.ValidFriendOrigin(friends) || !LocalLobbyPool.AllowsEncounter(launch.chance(),
                    System.Security.Cryptography.RandomNumberGenerator.GetInt32(100)))
                    launch.Stop("Find rivals skipped. Your stock mission continues.");
                else
                    __state = (room, timeout);
                return;
            }
            if (launch.localSearch is { } search)
            {
                if (!launch.ValidLocalOrigin(search) || !LocalLobbyPool.AllowsEncounter(launch.chance(),
                    System.Security.Cryptography.RandomNumberGenerator.GetInt32(100)))
                {
                    launch.Stop("Local search skipped. Your stock mission continues.");
                    return;
                }
                __state = (room, timeout);
                return;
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
        SceneManager.activeSceneChanged -= OnSceneChanged;
        ClearRelay();
        harmony.UnpatchSelf();
        if (ReferenceEquals(active, this))
            active = null;
    }
}
