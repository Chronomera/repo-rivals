using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using Rivals.Rules;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Rivals.Plugin;

internal sealed class StockOriginContinuation : IDisposable
{
    private const string MainScene = "Main";
    private static StockOriginContinuation? loading;
    private static readonly FieldInfo CurrentLevel = Field("levelCurrent");
    private static readonly FieldInfo LevelCounter = Field("levelsCompleted");
    private static readonly FieldInfo ShopLevels = Field("levelShop");
    private static readonly FieldInfo ArenaLevels = Field("levelArena");
    private static readonly FieldInfo LastShop = Field("previousShopLevel");
    private static readonly FieldInfo LastMission = Field("previousRunLevel");
    private static readonly FieldInfo IsShop = Field("levelIsShop");
    private static readonly FieldInfo SaveLevel = Field("saveLevel");
    private static readonly FieldInfo LoadLevel = Field("loadLevel");
    private static readonly FieldInfo GameOver = Field("gameOver");
    private static readonly FieldInfo Restarting = Field("restarting");
    private static readonly FieldInfo Restarted = Field("restartingDone");
    private static readonly FieldInfo LastPlayerDied = Field("allPlayersDead");
    private static readonly FieldInfo Generated = AccessTools.DeclaredField(typeof(LevelGenerator), "Generated");
    private static readonly MethodInfo ChooseShop = AccessTools.DeclaredMethod(typeof(RunManager), "SetShopLevel");
    private static readonly MethodInfo ChooseArena = AccessTools.DeclaredMethod(typeof(RunManager), "SetArenaLevel");
    private static readonly MethodInfo StartGenerator = GameMethods.Resolve(StockMissionBootstrap.GenStart);
    private static readonly MethodInfo StartNetwork = GameMethods.Resolve(StockMissionBootstrap.NetStart);

    private readonly Harmony harmony = new(RivalsPlugin.Id + ".origin-continuation");
    private readonly PrivateRoom room;
    private readonly Room liveRoom;
    private readonly Guid local;
    private readonly Guid owner;
    private readonly int nextLevel;
    private readonly int sourceScene;
    private readonly StockMissionSpec origin;
    private readonly CrewSettlement? settlement;
    private readonly CrewLoadoutChanges? changes;
    private readonly IReadOnlyDictionary<Guid, string> nativeMembers;
    private readonly OriginSceneQuorum quorum;
    private readonly StockTransferFence fence;
    private readonly IPrivateRoomPort port;
    private readonly Action<string> fail;
    private readonly ManualLogSource log;
    private NativeRunRead? committed;
    private DateTimeOffset? deadline;
    private DateTimeOffset retrySaveAt;
    private int saveAttempts;
    private NetworkManager? network;
    private LevelGenerator? generator;
    private Level? destination;
    private bool loadRequested;
    private bool released;
    private bool restoredStats;

    public StockOriginContinuation(PrivateRoom room, Guid local, Guid owner, StockMissionSpec origin, CrewSettlement? settlement,
        CrewLoadoutChanges? changes, IReadOnlyDictionary<Guid, string> nativeMembers, IEnumerable<Guid> members,
        StockTransferFence fence, IPrivateRoomPort port, Action<string> fail, ManualLogSource log)
    {
        this.room = room;
        this.local = local;
        this.owner = owner;
        this.fence = fence;
        this.port = port;
        this.fail = fail;
        this.log = log;
        this.origin = origin;
        this.settlement = settlement;
        this.changes = changes;
        this.nativeMembers = nativeMembers;
        nextLevel = ReturningToShop ? checked(origin.Difficulty + 1) : origin.Difficulty;
        quorum = settlement is { } payout ? new OriginSceneQuorum(room, owner, payout, nextLevel, members)
            : new OriginSceneQuorum(room, owner, origin, members);
        sourceScene = SceneManager.GetActiveScene().handle;
        liveRoom = PhotonNetwork.CurrentRoom;
    }

    public bool Completed { get; private set; }
    private bool ReturningToShop => settlement is { CrewLost: false };
    private bool ReturningToArena => settlement is { CrewLost: true };
    private bool InRoom => ReferenceEquals(PhotonNetwork.CurrentRoom, liveRoom) && !liveRoom.IsOpen && !liveRoom.IsVisible;
    private bool InNewScene => SceneManager.GetActiveScene() is { name: MainScene } scene && scene.handle != sourceScene;

    public void Receive(Guid sender, PrivateControlPacket packet)
    {
        if (InRoom && !quorum.Accept(sender, packet) && quorum.Conflict)
            fail("origin_scene_offer_conflict");
    }

    public void Tick(DateTimeOffset now)
    {
        if (Completed)
            return;
        deadline ??= now.AddSeconds(90);
        if (now >= deadline.Value)
        {
            fail("origin_scene_timeout");
            return;
        }
        if (!InRoom)
            return;
        if (released)
        {
            Completed = InNewScene && generator && Generated.GetValue(generator) is true && RunManager.instance &&
                LevelCounter.GetValue(RunManager.instance) is int tier && tier == nextLevel &&
                SemiFunc.RunIsShop() == ReturningToShop && SemiFunc.RunIsArena() == ReturningToArena &&
                ReferenceEquals(CurrentLevel.GetValue(RunManager.instance), destination);
            if (Completed)
                log.LogInfo(ReturningToShop ? "The crew loaded its stock shop at the next run level."
                    : ReturningToArena ? "The defeated crew loaded its private stock arena."
                    : "The crew resumed its original stock mission at the sealed run level.");
            return;
        }
        if (port.Observe(room) is not { Open: false } view || view.Master != owner || !quorum.MatchesRoster(view.Members))
            return;

        if (quorum.Offer is null && local == owner)
            OfferOriginScene(now);
        if (quorum.Offer is not { } proposed || !PrepareOriginScene(proposed.Shop))
            return;
        if (!quorum.Prepared(local))
            Send(PrivateControlKind.ShopReady);
        if (!quorum.Travel && local == owner && quorum.CanSendTravel)
            Send(PrivateControlKind.ShopTravel);
        if (quorum.Travel && quorum.Prepared(local) && !loadRequested)
            BeginLoad();
        if (!InNewScene || !network || !generator)
            return;
        if (!quorum.Loaded(local))
            Send(PrivateControlKind.ShopLoaded);
        if (!quorum.CanRelease || !fence.ReleaseVerifiedOrigin(room, committed, ReturningToArena ? settlement : null))
            return;

        released = true;
        Dispose();
        PhotonNetwork.AutomaticallySyncScene = true;
        StartGenerator.Invoke(generator, null);
        StartNetwork.Invoke(network, null);
    }

    private void OfferOriginScene(DateTimeOffset now)
    {
        if (!PhotonNetwork.IsMasterClient || !RunManager.instance)
            return;
        if (settlement is not { } payout)
        {
            if (StockMissionBootstrap.Resolve(origin))
                Send(PrivateControlKind.ShopOffered, origin.Asset);
            else
                fail("origin_mission_missing");
            return;
        }
        if (payout.CrewLost)
        {
            ChooseArena.Invoke(RunManager.instance, null);
            if (CurrentLevel.GetValue(RunManager.instance) is Level arena && arena && SemiFunc.IsLevelArena(arena))
                Send(PrivateControlKind.ShopOffered, arena.name);
            else
                fail("native_return_arena_missing");
            return;
        }
        if (committed is null)
        {
            if (now < retrySaveAt)
                return;
            committed = changes is not null ? fence.CommitSettlement(room, payout, nextLevel, changes, nativeMembers) : null;
            if (committed is null)
            {
                if (++saveAttempts >= 4)
                    fail("native_origin_settlement_refused");
                retrySaveAt = now.AddMilliseconds(500);
                return;
            }
            if (committed.Level != nextLevel || !fence.ReloadSettledRun(room, committed))
            {
                fail("native_origin_reload_refused");
                return;
            }
            if (CurrentLevel.GetValue(RunManager.instance) is Level mission && mission && SemiFunc.RunIsLevel(mission))
                LastMission.SetValue(RunManager.instance, mission);
            ChooseShop.Invoke(RunManager.instance, null);
            if (CurrentLevel.GetValue(RunManager.instance) is not Level shop || !shop || !SemiFunc.IsLevelShop(shop))
            {
                fail("native_return_shop_missing");
                return;
            }
            destination = shop;
            log.LogInfo("The original save authority committed and independently reopened the crew's native run payout.");
        }
        if (destination)
            Send(PrivateControlKind.ShopOffered, destination!.name);
    }

    private bool PrepareOriginScene(string asset)
    {
        if (!RunManager.instance)
            return false;
        if (!destination)
        {
            if (ReturningToShop && ShopLevels.GetValue(RunManager.instance) is List<Level> shops)
                destination = shops.SingleOrDefault(shop => shop && shop.name == asset && SemiFunc.IsLevelShop(shop));
            else if (ReturningToArena && ArenaLevels.GetValue(RunManager.instance) is List<Level> arenas)
                destination = arenas.SingleOrDefault(arena => arena && arena.name == asset && SemiFunc.IsLevelArena(arena));
            else if (settlement is null && asset == origin.Asset)
                destination = StockMissionBootstrap.Resolve(origin);
        }
        if (!destination || destination!.name != asset)
            return false;
        if (quorum.Prepared(local))
            return true;
        if ((!ReturningToShop || local != owner) && !restoredStats)
        {
            if (!fence.RestoreReturnStats(room))
                return false;
            if (settlement is { CrewLost: false } payout && !NativeOriginSaves.RestoreMemberHealth(local, payout, changes, nativeMembers))
                return false;
            restoredStats = true;
        }

        var run = RunManager.instance;
        if (ReturningToShop)
        {
            if (CurrentLevel.GetValue(run) is Level prior && prior && SemiFunc.RunIsLevel(prior))
                LastMission.SetValue(run, prior);
            LastShop.SetValue(run, destination);
        }
        CurrentLevel.SetValue(run, destination);
        LevelCounter.SetValue(run, nextLevel);
        IsShop.SetValue(run, ReturningToShop);
        SaveLevel.SetValue(run, ReturningToShop ? 1 : 0);
        LoadLevel.SetValue(run, 0);
        GameOver.SetValue(run, false);
        Restarting.SetValue(run, false);
        Restarted.SetValue(run, false);
        LastPlayerDied.SetValue(run, ReturningToArena);
        return true;
    }

    private void BeginLoad()
    {
        if (loading is not null || PhotonNetwork.AutomaticallySyncScene || !Application.CanStreamedLevelBeLoaded(MainScene))
        {
            fail("stock_origin_scene_load_refused");
            return;
        }
        try
        {
            harmony.Patch(StartGenerator, prefix: new HarmonyMethod(typeof(StockOriginContinuation), nameof(DeferGenerator)));
            harmony.Patch(StartNetwork, prefix: new HarmonyMethod(typeof(StockOriginContinuation), nameof(DeferNetwork)));
            loading = this;
            loadRequested = true;
            PhotonNetwork.SceneLoadScopeCancelPending();
            PhotonNetwork.LoadLevel(MainScene);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void Send(PrivateControlKind kind, string shop = "")
    {
        var packet = quorum.Packet(kind, shop);
        if (port.Send(packet))
            Receive(local, packet);
    }

    private bool Defers(Component component) => InRoom && InNewScene && !released &&
        component.gameObject.scene == SceneManager.GetActiveScene();
    private static bool DeferGenerator(LevelGenerator __instance)
    {
        if (loading is not { } shop || !shop.Defers(__instance))
            return true;
        shop.generator = __instance;
        return false;
    }
    private static bool DeferNetwork(NetworkManager __instance)
    {
        if (loading is not { } shop || !shop.Defers(__instance))
            return true;
        shop.network = __instance;
        return false;
    }
    private static FieldInfo Field(string name) => AccessTools.DeclaredField(typeof(RunManager), name);

    public void Dispose()
    {
        if (ReferenceEquals(loading, this))
            loading = null;
        harmony.UnpatchSelf();
    }
}
