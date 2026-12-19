using System.Text;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using Rivals.Rules;

namespace Rivals.Plugin;

// This disposable launcher shares only invitations, explicit readiness and file
// seals before Photon entry. It does not advertise a match to the public service.
internal sealed class PreparedFixtureLaunch : IDisposable
{
    private static PreparedFixtureLaunch? active;
    private readonly Harmony harmony = new(RivalsPlugin.Id + ".mission-queue");
    private readonly FixtureShopPool shopPool;
    private readonly LocalLobbyPool? codePool;
    private readonly Func<int> encounterChance;
    private readonly ManualLogSource log;
    private readonly TimeSpan preGameTimeout;
    private readonly TimeSpan queueTimeout;
    private readonly Guid process = Guid.NewGuid();
    private OriginParty? party;
    private FixtureInvitation? invitation;
    private OriginCheckpoint? checkpoint;
    private Guid local;
    private DateTimeOffset pollAt;
    private bool armed;
    private bool stopped;
    private ExitIntent? queued;
    private bool exitRegistered;
    private DateTimeOffset refreshAt;
    private Room? advertisedRoom;
    private int advertisedScene;
    private LocalLobbyRegistration? registration;

    private PreparedFixtureLaunch(FixtureShopPool shopPool, LocalLobbyPool? codePool, Func<int> encounterChance,
        TimeSpan preGameTimeout, TimeSpan queueTimeout, ManualLogSource log)
    {
        this.shopPool = shopPool;
        this.codePool = codePool;
        this.encounterChance = encounterChance;
        this.preGameTimeout = preGameTimeout;
        this.queueTimeout = queueTimeout;
        this.log = log;
    }

    public bool MovementReleased { get; private set; }
    public bool Stopped => stopped;
    public bool BlocksModeSwitch => ReferenceEquals(active, this) && !stopped && (queued is not null || invitation is not null || armed);

    public static PreparedFixtureLaunch? Open(string directory, string code, Func<int> encounterChance, TimeSpan preGameTimeout,
        TimeSpan queueTimeout, DateTimeOffset now, ManualLogSource log)
    {
        if (active is not null || !NativeOriginSaves.IsDisposableProfile() || Chainloader.PluginInfos.Keys.Any(id => id != RivalsPlugin.Id))
            return null;

        directory = Path.GetFullPath(directory);
        var compatibility = Compatibility();
        LocalLobbyPool? localLobbies = null;
        if (LocalLobbyPool.NormalizeCode(code) is { } lobbyCode)
        {
            directory = Path.Combine(directory, lobbyCode);
            Directory.CreateDirectory(directory);
            localLobbies = new LocalLobbyPool(directory, compatibility);
        }
        else if (!string.IsNullOrWhiteSpace(code) || !Directory.Exists(directory))
            return null;
        var pool = new FixtureShopPool(directory, compatibility);
        pool.Refresh(now);
        var launch = new PreparedFixtureLaunch(pool, localLobbies, encounterChance, preGameTimeout, queueTimeout, log);
        active = launch;
        try
        {
            launch.harmony.Patch(GameMethods.Resolve(StockMissionBootstrap.StockAdvance),
                prefix: new HarmonyMethod(typeof(PreparedFixtureLaunch), nameof(BeforeMissionLaunch)),
                postfix: new HarmonyMethod(typeof(PreparedFixtureLaunch), nameof(AfterMissionLaunch)));
            return launch;
        }
        catch
        {
            launch.Dispose();
            throw;
        }
    }

    internal static string Compatibility()
    {
        using var plugin = File.OpenRead(typeof(RivalsPlugin).Assembly.Location);
        using var rules = File.OpenRead(typeof(PrivateTransfer).Assembly.Location);
        using var manifest = new MemoryStream(Encoding.UTF8.GetBytes(RunSaveStamp.Digest(plugin) + RunSaveStamp.Digest(rules)));
        return RunSaveStamp.Digest(manifest);
    }

    internal static string StockRoomSeal(Room room, string region)
    {
        using var identity = new MemoryStream(Encoding.UTF8.GetBytes(region + "\n" + room.Name));
        return RunSaveStamp.Digest(identity);
    }

    public void Poll(RivalsPlugin plugin, DateTimeOffset now)
    {
        if (stopped || MovementReleased || now < pollAt)
            return;
        pollAt = now.AddMilliseconds(250);
        if (invitation is null && queued is null && !StockMissionBootstrap.InMatchmakingStaging() &&
            !StockMissionBootstrap.InGeneratedStockMission())
            return;
        try
        {
            if (invitation is null)
            {
                if (now >= refreshAt)
                {
                    refreshAt = now.AddSeconds(1);
                    AdvertiseLocalStaging(now);
                    shopPool.Refresh(now);
                }
                if (queued is { } launch)
                    RegisterExit(launch, now);
                shopPool.PairExits(now);
                if (shopPool.Match(PhotonNetwork.LocalPlayer?.UserId) is { } matched &&
                    TryOrigin(matched, out _, out _, out _))
                    invitation = matched;
                else if (queued is { } pending && now >= pending.Until)
                {
                    queued = null;
                    exitRegistered = false;
                    log.LogInfo("The mission queue timed out. The current mission continues in its original room.");
                }
            }
            if (invitation is not { } selected)
                return;
            if (now >= selected.Deadline)
            {
                Stop("Disposable invitation expired.");
                return;
            }
            if (!StockMissionBootstrap.InGeneratedStockMission())
                return;
            if (party is null && !PublishLocalReadiness(selected))
                return;
            if (!armed)
            {
                if (selected.ReadyOffer(now, out var anchors) is not { } offer)
                    return;

                var transfer = PrivateTransfer.Prepare(offer, selected.Creator, selected.Room, anchors, now);
                if (transfer is null || party is null || plugin.TryStartPrivateFixture(transfer, local, selected.OriginRooms[party.Id],
                    selected.Approved, checkpoint, selected.Mission!.Value) is null || !selected.PublishArmed(local, process))
                {
                    Stop("Disposable origin fence could not be armed.");
                    return;
                }
                armed = true;
            }

            if (selected.AllArmed(now))
            {
                MovementReleased = true;
                Dispose();
                log.LogInfo("Every disposable participant armed its origin fence. Starting the private Photon move.");
            }
        }
        catch (Exception error)
        {
            Stop($"Disposable invitation stopped ({error.GetType().Name}).");
        }
    }

    private bool PublishLocalReadiness(FixtureInvitation invitation)
    {
        if (!StockMissionBootstrap.InGeneratedStockMission() || !TryOrigin(invitation, out var candidate, out var member, out var room) ||
            invitation.Mission is not { } mission || StockMissionBootstrap.Resolve(mission) is null)
            return false;

        checkpoint = member == candidate.SaveAuthority
            ? NativeOriginSaves.CaptureActiveOrigin(candidate, member, invitation.OriginRooms[candidate.Id])
            : null;
        if (member == candidate.SaveAuthority && checkpoint is null)
            return false;

        if (!invitation.PublishReady(member, process, StockRoomSeal(room, candidate.Region), checkpoint))
        {
            Stop("Disposable readiness could not be recorded. Use a fresh invitation for another attempt.");
            return false;
        }
        local = member;
        party = candidate;
        return true;
    }

    private void Stop(string message)
    {
        stopped = true;
        log.LogWarning(message);
        Dispose();
    }

    internal static bool TryOrigin(FixtureInvitation invitation, out OriginParty origin, out Guid member, out Room room)
    {
        room = PhotonNetwork.CurrentRoom;
        member = invitation.Approved.FirstOrDefault(pair => pair.Value == PhotonNetwork.LocalPlayer?.UserId).Key;
        var mapped = member;
        origin = invitation.Parties.SingleOrDefault(party => party.Members.Any(player => player.Id == mapped))!;
        if (room is not { IsVisible: false, IsOffline: false } || origin is null || origin.Region != PhotonNetwork.CloudRegion)
            return false;
        var originalIds = origin.Members.ToDictionary(m => invitation.Approved[m.Id], m => m.Id, StringComparer.Ordinal);
        var roster = PhotonRoomContract.ReadActors(room, originalIds);
        return roster is not null && originalIds.Values.ToHashSet().SetEquals(roster.Keys) &&
            roster[origin.SaveAuthority].ActorNumber == room.MasterClientId && new PlatformBindings().TryReadSteamOrigin(out _, out _);
    }

    private static void BeforeMissionLaunch(bool __0, bool __1, RunManager.ChangeLevelType __2, out ExitIntent? __state)
    {
        __state = null;
        if (active is not { stopped: false, MovementReleased: false, invitation: null, queued: null } launch ||
            !PhotonNetwork.IsMasterClient ||
            StockMissionBootstrap.MissionLaunchTimeout(__0, __1, __2, launch.preGameTimeout, launch.queueTimeout) is not { } timeout ||
            PhotonNetwork.LocalPlayer?.UserId is not { } user || PhotonNetwork.CurrentRoom is not { IsOffline: false, IsVisible: false } room)
            return;
        try
        {
            var chance = launch.encounterChance();
            if (chance < 100 && !LocalLobbyPool.AllowsEncounter(chance, System.Security.Cryptography.RandomNumberGenerator.GetInt32(100)))
                return;
            var now = DateTimeOffset.UtcNow;
            launch.AdvertiseLocalStaging(now);
            launch.shopPool.Refresh(now);
            var eligible = launch.shopPool.Eligible(user).Where(candidate => candidate.Mission is { } mission &&
                StockMissionBootstrap.Resolve(mission) is not null && TryOrigin(candidate, out var party, out var owner, out _) && party.SaveAuthority == owner)
                .Select(candidate => candidate.Encounter).ToArray();
            if (eligible.Length != 0)
                __state = new ExitIntent(room, user, Guid.NewGuid(), eligible, now + timeout);
        }
        catch (Exception error)
        {
            launch.Stop($"Mission matchmaking observation stopped ({error.GetType().Name}).");
        }
    }

    private static void AfterMissionLaunch(ExitIntent? __state)
    {
        if (active is not { } launch || __state is not { } exit || !ReferenceEquals(PhotonNetwork.CurrentRoom, exit.Room) ||
            StockMissionBootstrap.SelectedStockMission() is null)
            return;
        launch.queued = exit;
        try { launch.RegisterExit(exit, DateTimeOffset.UtcNow); }
        catch (Exception error) { launch.Stop($"Mission queue stopped ({error.GetType().Name})."); }
        if (!launch.stopped)
            launch.log.LogInfo("Mission launch entered the private matchmaking queue.");
    }

    private void RegisterExit(ExitIntent exit, DateTimeOffset now)
    {
        if (!exitRegistered && ReferenceEquals(PhotonNetwork.CurrentRoom, exit.Room))
            exitRegistered = shopPool.RegisterExit(exit.Owner, exit.Ticket, exit.Eligible, exit.Until, now);
    }

    private void AdvertiseLocalStaging(DateTimeOffset now)
    {
        if (codePool is null || !PhotonNetwork.IsMasterClient || PhotonNetwork.LocalPlayer?.UserId is not { } owner ||
            PhotonNetwork.CloudRegion is not { Length: > 0 } region ||
            PhotonNetwork.CurrentRoom is not { IsOffline: false, IsVisible: false } room ||
            StockMissionBootstrap.LocalLobbyMission() is not { } spec || !new PlatformBindings().TryReadSteamOrigin(out _, out _))
            return;
        var users = room.Players.Values.Where(player => !player.IsInactive).Select(player => player.UserId).ToArray();
        if (users.Length is < 1 or > 6 || users.Any(string.IsNullOrWhiteSpace) ||
            users.Distinct(StringComparer.Ordinal).Count() != users.Length || !users.Contains(owner))
            return;
        var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle;
        if (registration is null || !ReferenceEquals(advertisedRoom, room) || advertisedScene != scene ||
            !registration.Members.Values.ToHashSet(StringComparer.Ordinal).SetEquals(users))
        {
            var approved = users.ToDictionary(_ => Guid.NewGuid(), user => user, EqualityComparer<Guid>.Default);
            registration = new LocalLobbyRegistration(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
                approved.Single(pair => pair.Value == owner).Key, region, spec, approved);
            advertisedRoom = room;
            advertisedScene = scene;
        }
        codePool.Publish(registration, now);
    }

    private sealed class ExitIntent(Room room, string owner, Guid ticket, Guid[] eligible, DateTimeOffset until)
    {
        public Room Room { get; } = room;
        public string Owner { get; } = owner;
        public Guid Ticket { get; } = ticket;
        public Guid[] Eligible { get; } = eligible;
        public DateTimeOffset Until { get; } = until;
    }

    public void Dispose()
    {
        if (!ReferenceEquals(active, this))
            return;
        active = null;
        harmony.UnpatchSelf();
    }
}
