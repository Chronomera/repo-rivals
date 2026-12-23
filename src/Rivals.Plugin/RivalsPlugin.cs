using System.Globalization;
using System.Security.Cryptography;
using BepInEx;
using HarmonyLib;
using Rivals.Rules;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Rivals.Plugin;

[BepInPlugin(Id, Name, Version)]
[BepInProcess("REPO.exe")]
public sealed class RivalsPlugin : BaseUnityPlugin
{
    public const string Id = "repo.rivals";
    public const string Name = "R.E.P.O Rivals";
    public const string Version = "1.0.0";
    internal const string SupportedGame = "FD720445EA0F5912062E71C9CABC90CDB17D95576112E48A4758BAA29B5E878A";
    private const string SupportedUnity = "6000.3.28f1";

    private StockObserver? observer;
    private PhotonTransferFixture? transferFixture;
    private PreparedFixtureLaunch? fixtureLaunch;
    private InternetFixtureLaunch? internetLobby;
    private RivalPoolPopulation? population;
    private RivalsHotkeys? hotkeys;
    private RivalsDebugModeMenu? debugModeMenu;
    private MissionDepartureHud? modeNotice;
    private MissionDepartureHud? matchStatus;
    private SyntheticRivalTest? syntheticTest;
    private TestModeSelection? testMode;
    private Func<SyntheticRivalTest?>? openSolo;
    private Func<InternetFixtureLaunch?>? openInternet;
    private Func<PreparedFixtureLaunch?>? openPrepared;
    private Action<RivalsTestMode>? saveMode;
    private string modeStatus = "";
    private float showModeStatusUntil;
    private (string A, string B)? nativeAudit;
    private float nextFlush;

    private void Awake()
    {
        hotkeys = new RivalsHotkeys(Config);
        var enabled = Config.Bind("Diagnostics", "ObserveStock", false,
            "Enable stock diagnostics for this process. Use a disposable private test profile. Restart to change.");
        var audit = Config.Bind("Fixture", "AuditTwoNativeSaves", false, "Read and independently reopen two stock saves in a disposable profile.");
        var isolatedSaves = Config.Bind("Testing", "UseIsolatedTestSaves", true,
            "Use this BepInEx profile's separate RivalsTestData/saves folder. Turn off only to use an existing disposable native save profile. Restart to change.");
        var debugMenu = Config.Bind("Testing", "EnableDebugMenu", false,
            "Enable the solo simulation debug menu in a disposable profile. Restart the game after editing this setting.");
        var simulate = Config.Bind("Testing", "SimulateRivals", false, "Saved startup preference for solo debugging. Requires EnableDebugMenu.");
        var stages = Config.Bind("Testing", "RivalStages", "10", "One or two comma-separated rival stages. Stage 1 is the first playable mission.");
        var expandMap = Config.Bind("Testing", "ExpandMap", true, "Target 150% of the largest stock room budget for one rival or 175% for two, with room for routes and required pads.");
        var addLoot = Config.Bind("Testing", "AddLoot", true, "Add the simulated crews' stock loot value and item-count budgets.");
        var addEnemies = Config.Bind("Testing", "AddEnemies", true, "Use the strongest native enemy profile with at most one bonus low and one bonus medium slot. Off uses the local vanilla profile.");
        var placeTrucks = Config.Bind("Testing", "PlaceRivalTrucks", true, "Give each simulated crew a stock opening room with its truck and first extractor.");
        var addExtracts = Config.Bind("Testing", "AddRivalExtracts", true, "Generate and reserve separate extractors for the simulated crews.");
        var keepQuota = Config.Bind("Testing", "KeepOwnQuota", true, "Estimate the original solo quota from the local share of the expanded loot budget.");
        var live = Config.Bind("Fixture", "EnablePrivateTransport", false,
            "Use prepared private fixtures at startup when configured. Also records the live startup preference if the debug menu is enabled.");
        var invitation = Config.Bind("Fixture", "PrivateInvitationDirectory", "",
            "Trusted disposable directory containing rivals-invitation.tsv and the trial's consent files.");
        var queueRange = new BepInEx.Configuration.AcceptableValueRange<int>(1, 600);
        var preGameSeconds = Config.Bind("Matchmaking", "PreGameQueueTimeoutSeconds", 60,
            new BepInEx.Configuration.ConfigDescription("Seconds to wait for a match after Start Game in the private lobby.", queueRange));
        var queueSeconds = Config.Bind("Matchmaking", "QueueTimeoutSeconds", 10,
            new BepInEx.Configuration.ConfigDescription("Seconds to wait for a match when launching from the truck staging area.", queueRange));
        var chance = Config.Bind("Matchmaking", "EncounterChancePercent", 100,
            new BepInEx.Configuration.ConfigDescription("Chance to enter the eligible queue on each stock mission launch.",
                new BepInEx.Configuration.AcceptableValueRange<int>(0, 100)));
        var lobbyCode = Config.Bind("Matchmaking", "LocalLobbyCode", "",
            "Optional code shared by the test lobbies on the same PC. Use RIVALS- followed by 12 hexadecimal characters.");
        var localDiscovery = Config.Bind("Matchmaking", "EnableLocalDiscoveryTest", false,
            "Show the same-Windows-account automatic discovery trial in Rivals multiplayer. Each one-player private lobby must opt in before launch.");
        var friendDiscovery = Config.Bind("Matchmaking", "EnableFriendDiscovery", true,
            "Enable Friends only matchmaking through Steam for private one-player crews.");
        var rivalPool = Config.Bind("Matchmaking", "RivalsPoolUrl", "",
            "Leave blank for this build's public pool. Set off to hide Public rivals, or use a test coordinator URL. Restart after editing.");
        var matchmakingPreferences = new RivalsMatchmakingPreferences(Config);
        var excludeClientSide = Config.Bind("Compatibility", "ExcludeClientSideMods", true,
            "Ignore packages tagged Client-side without Server-side in this build's Thunderstore catalog, plus REPOConfig and MenuLib. Restart after editing.");
        var clientOnlyPlugins = Config.Bind("Compatibility", "AdditionalClientOnlyPluginIds", "",
            "Comma-separated BepInEx plugin IDs for additional client-only mods. Excludes the plugin and its DLL if no shared plugin uses it. Restart after editing.");
        var a = Config.Bind("Fixture", "OriginSlotA", "", "Stock save slot for the first disposable run. Use only the folder name.");
        var b = Config.Bind("Fixture", "OriginSlotB", "", "Stock save slot for the second disposable run. Use only the folder name.");
        if (!enabled.Value && !audit.Value && !isolatedSaves.Value && !NativeOriginSaves.IsDisposableProfile())
            return;

        try
        {
            if (!SupportedBuild())
            {
                Logger.LogWarning("Rivals preview disabled for an unsupported game or loader build.");
                return;
            }

            if (isolatedSaves.Value)
            {
                StockRunSaveScope.Install(Paths.BepInExRootPath);
                Logger.LogInfo($"Rivals test runs are stored in {Path.Combine(StockRunSaveScope.ActiveRoot!, "saves")}.");
            }
            var disposable = NativeOriginSaves.IsDisposableProfile();

            if (audit.Value)
            {
                if (!disposable || string.IsNullOrWhiteSpace(a.Value) || string.IsNullOrWhiteSpace(b.Value) ||
                    string.Equals(a.Value, b.Value, StringComparison.OrdinalIgnoreCase))
                    Logger.LogWarning("Native save audit requires a Rivals test save folder and two distinct save slots.");
                else
                    nativeAudit = (a.Value, b.Value);
            }

            if (disposable)
            {
                var modes = new TestModeSelection(debugMenu.Value);
                testMode = modes;
                if (modes.DebugMenuEnabled)
                {
                    debugModeMenu = new RivalsDebugModeMenu(mode => RequestTestMode(mode, StockMissionBootstrap.InModeSwitchStaging()));
                    openSolo = () => SyntheticRivalTest.Open(stages.Value, expandMap.Value, addLoot.Value, addEnemies.Value,
                        placeTrucks.Value, keepQuota.Value, addExtracts.Value, SaveTestSettings, Logger);
                }
                if ((live.Value || modes.DebugMenuEnabled) && !string.IsNullOrWhiteSpace(invitation.Value))
                    openPrepared = () => PreparedFixtureLaunch.Open(invitation.Value, lobbyCode.Value, () => chance.Value,
                        TimeSpan.FromSeconds(preGameSeconds.Value), TimeSpan.FromSeconds(queueSeconds.Value), DateTimeOffset.UtcNow, Logger);
                var loadout = new RivalsModLoadout(Logger, new RivalsLoadoutInventory(excludeClientSide.Value, clientOnlyPlugins.Value, Id));
                if (RivalPoolHttp.ResolveEndpoint(rivalPool.Value, PublicPoolOrigin()) is { } endpoint)
                    population = new RivalPoolPopulation(endpoint, loadout, () => matchmakingPreferences.SharePresence);
                openInternet = () => InternetFixtureLaunch.Open(TimeSpan.FromSeconds(preGameSeconds.Value), TimeSpan.FromSeconds(queueSeconds.Value),
                    () => chance.Value, () => transferFixture is null && fixtureLaunch?.BlocksModeSwitch != true, SelectInternetLobby, Logger,
                    localDiscovery.Value, friendDiscovery.Value, loadout, population, matchmakingPreferences);
                saveMode = mode =>
                {
                    var autoSave = Config.SaveOnConfigSet;
                    try
                    {
                        Config.SaveOnConfigSet = false;
                        simulate.Value = mode == RivalsTestMode.Solo;
                        live.Value = mode == RivalsTestMode.Live;
                        Config.Save();
                    }
                    finally { Config.SaveOnConfigSet = autoSave; }
                };
                var startup = modes.StartupMode(simulate.Value, live.Value);
                if (startup != RivalsTestMode.Off)
                    ApplyTestMode(startup);
            }

            if (enabled.Value)
            {
                observer = new StockObserver(Logger);
                observer.Start();
                SceneManager.sceneLoaded += OnSceneLoaded;
                Logger.LogInfo("Stock diagnostics active. See RivalsDiagnostics in the test profile's BepInEx directory.");
            }
        }
        catch (Exception error)
        {
            observer?.Dispose();
            observer = null;
            Logger.LogWarning($"Rivals could not start ({error.GetType().Name}): {error.Message}");
        }

        void SaveTestSettings(SyntheticRivalOptions next)
        {
            var autoSave = Config.SaveOnConfigSet;
            try
            {
                Config.SaveOnConfigSet = false;
                stages.Value = string.Join(",", next.Stages.Select(stage => stage.ToString(CultureInfo.InvariantCulture)));
                expandMap.Value = next.ExpandMap;
                addLoot.Value = next.AddLoot;
                addEnemies.Value = next.AddEnemies;
                placeTrucks.Value = next.PlaceTrucks;
                keepQuota.Value = next.KeepOwnQuota;
                addExtracts.Value = next.AddExtracts;
                Config.Save();
            }
            finally { Config.SaveOnConfigSet = autoSave; }
        }
    }

    private static string PublicPoolOrigin() => typeof(RivalsPlugin).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .OfType<System.Reflection.AssemblyMetadataAttribute>()
        .SingleOrDefault(attribute => attribute.Key == "RivalsPublicPoolOrigin")?.Value ?? "";

    internal static bool SupportedBuild()
    {
        using var game = File.OpenRead(Path.Combine(Application.dataPath, "Managed", "Assembly-CSharp.dll"));
        using var sha = SHA256.Create();
        var fingerprint = BitConverter.ToString(sha.ComputeHash(game)).Replace("-", "");
        return fingerprint == SupportedGame && Application.unityVersion == SupportedUnity &&
            typeof(BaseUnityPlugin).Assembly.GetName().Version == new System.Version(5, 4, 23, 5) &&
            typeof(Harmony).Assembly.GetName().Version == new System.Version(2, 9, 0, 0);
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode) => observer?.SceneLoaded(scene, mode);

    private void FixedUpdate() => transferFixture?.TickStockTruck(Time.fixedDeltaTime);
    private void OnGUI()
    {
        if (hotkeys is not { } keys)
            return;
        transferFixture?.DrawSurrenderMenu(keys.SurrenderVote);
        DrawTestMode(keys.Multiplayer, keys.SoloDebug);
        syntheticTest?.Draw(keys.SoloDebug);
        internetLobby?.Draw(transferFixture is not null, keys.Multiplayer);
    }

    private bool Pairing => transferFixture is not null || fixtureLaunch?.BlocksModeSwitch == true || internetLobby?.BlocksModeSwitch == true;

    private void DrawTestMode(KeyCode multiplayerKey, KeyCode soloKey)
    {
        if (testMode is not { DebugMenuEnabled: true } modes)
            return;
        if ((RivalsHotkeys.Released(soloKey) ?? RivalsHotkeys.Released(multiplayerKey)) is { } key)
        {
            var requested = key.keyCode == soloKey && (soloKey != multiplayerKey || modes.Current == RivalsTestMode.Solo)
                ? RivalsTestMode.Solo : RivalsTestMode.Live;
            if (requested != modes.Current)
            {
                RequestTestMode(requested, StockMissionBootstrap.InModeSwitchStaging());
                key.Use();
            }
            else if (modes.Pending.HasValue)
            {
                modes.Request(requested, Pairing);
                ShowModeStatus("Pending mode change cancelled.");
            }
        }
    }

    private void RequestTestMode(RivalsTestMode requested, bool staging)
    {
        var modes = testMode!;
        if (!modes.Request(requested, Pairing))
        {
            ShowModeStatus(transferFixture is not null ? "Finish or return from the shared run before switching modes." :
                fixtureLaunch?.BlocksModeSwitch == true ? "Wait for the prepared pairing to finish or expire before switching." :
                "Finish the pairing or stop the active search or code before switching modes.");
            return;
        }
        if (requested == modes.Current)
        {
            OpenModePanel(requested);
            return;
        }
        if (staging)
        {
            syntheticTest?.CloseEditor();
            internetLobby?.ClosePanel();
        }
        else
            ShowModeStatus($"{ModeName(requested)} will open at the next menu or staging area.");
    }

    private bool ApplyTestMode(RivalsTestMode requested)
    {
        if (requested == RivalsTestMode.Off || testMode is not { } modes || !modes.Allows(requested))
            return false;
        try
        {
            if (requested == RivalsTestMode.Solo)
            {
                if (openSolo?.Invoke() is not { } solo)
                    return false;
                fixtureLaunch?.Dispose();
                fixtureLaunch = null;
                internetLobby?.Dispose();
                internetLobby = null;
                syntheticTest = solo;
            }
            else
            {
                if (openInternet?.Invoke() is not { } internet)
                    return false;
                syntheticTest?.Dispose();
                syntheticTest = null;
                internetLobby = internet;
                if (openPrepared is not null)
                {
                    try { fixtureLaunch = openPrepared(); }
                    catch (Exception error) { Logger.LogWarning($"Prepared fixture could not start ({error.GetType().Name})."); }
                    if (fixtureLaunch is null)
                        Logger.LogWarning("Prepared transport requires a current invitation in a disposable Rivals-only profile.");
                }
            }
            modes.Applied(requested);
            return true;
        }
        catch (Exception error)
        {
            Logger.LogWarning($"Rivals {ModeName(requested)} could not start ({error.GetType().Name}): {error.Message}");
            return false;
        }
    }

    private void ApplyPendingMode()
    {
        if (testMode is not { Pending: not null } modes || modes.Ready(StockMissionBootstrap.InModeSwitchStaging(), Pairing) is not { } requested)
            return;
        if (!ApplyTestMode(requested))
        {
            modes.Request(modes.Current, false);
            ShowModeStatus($"{ModeName(requested)} could not start. Check the BepInEx log.");
            return;
        }
        try { saveMode?.Invoke(requested); }
        catch (Exception error) { Logger.LogWarning($"The active mode could not be saved for the next launch ({error.GetType().Name})."); }
        OpenModePanel(requested);
    }

    private void OpenModePanel(RivalsTestMode mode)
    {
        if (mode == RivalsTestMode.Live && transferFixture is null)
        {
            internetLobby?.OpenPanel();
            ShowModeStatus("Live lobby codes selected. Host or join a code from Rivals multiplayer.");
        }
        else if (mode == RivalsTestMode.Solo)
        {
            ShowModeStatus(syntheticTest?.OpenPanel() == true ? "Solo debug selected." :
                "Solo debug selected. Choose Single Player to open the debug editor.");
        }
    }

    private void ShowModeStatus(string message)
    {
        modeStatus = message;
        showModeStatusUntil = Time.unscaledTime + 7f;
        if (modeNotice)
            modeNotice!.Dismiss();
        modeNotice = MissionDepartureHud.Show(SceneManager.GetActiveScene(), "RIVALS MODE", [message], 7f, width: 365f);
    }

    private static string ModeName(RivalsTestMode mode) => mode switch
    {
        RivalsTestMode.Solo => "Solo debug",
        RivalsTestMode.Live => "Live lobby codes",
        _ => "Choose solo debug or live lobby codes"
    };

    private void SelectInternetLobby()
    {
        fixtureLaunch?.Dispose();
        fixtureLaunch = null;
    }

    private void Update()
    {
        if (nativeAudit is { } slots && StatsManager.instance)
        {
            nativeAudit = null;
            AuditNativeSaves(slots.A, slots.B);
        }

        var now = DateTimeOffset.UtcNow;
        var playingMission = internetLobby is not null && StockMissionBootstrap.InGeneratedStockMission();
        population?.Poll(now, internetLobby?.PopulationView(playingMission));
        syntheticTest?.Update();
        fixtureLaunch?.Poll(this, now);
        internetLobby?.Poll(this, now);
        if ((fixtureLaunch is null || fixtureLaunch.MovementReleased) && internetLobby?.BlocksMovement != true)
        {
            transferFixture?.Update(now);
            if (transferFixture?.ReturnedToStock == true)
            {
                if (transferFixture.OwnCrewLost)
                {
                    internetLobby?.EndRunSearch();
                    internetLobby?.CancelPrivateRun();
                }
                transferFixture.Dispose();
                transferFixture = null;
            }
        }
        else if ((fixtureLaunch?.Stopped == true || internetLobby?.NeedsOriginRestored == true) &&
            transferFixture?.RestoreUnmovedOrigin() == true)
        {
            transferFixture.Dispose();
            transferFixture = null;
            internetLobby?.OriginRestored();
        }
        ApplyPendingMode();
        UpdateMatchStatus(now, playingMission);
        if (debugModeMenu is not null && testMode is { } modes)
        {
            var status = Time.unscaledTime < showModeStatusUntil ? modeStatus : modes.Pending.HasValue
                ? "Mode change queued for the next safe staging area." : $"Current mode  {ModeName(modes.Current)}";
            debugModeMenu.Refresh(transferFixture is null, status);
        }
        if (observer is null || Time.unscaledTime < nextFlush)
            return;

        nextFlush = Time.unscaledTime + 0.5f;
        observer.Flush();
    }

    private void UpdateMatchStatus(DateTimeOffset now, bool playing)
    {
        if (!playing || internetLobby is not { } lobby)
        {
            if (matchStatus)
                matchStatus!.Dismiss();
            matchStatus = null;
            return;
        }
        if (!matchStatus)
            matchStatus = MissionDepartureHud.Show(SceneManager.GetActiveScene(), "REPO RIVALS", ["", ""],
                float.PositiveInfinity, width: 170f, top: 17f);
        if (matchStatus)
        {
            var eligible = lobby.EligibleGroups(now);
            matchStatus!.SetLine(0, $"Eligible groups  {eligible?.ToString(CultureInfo.InvariantCulture) ?? "—"}");
            matchStatus.SetLine(1, transferFixture?.RivalsOnMap == true ? "Rivals on map  Yes" : "Rivals on map  No");
        }
    }

    internal PhotonTransferFixture? TryStartPrivateFixture(PrivateTransfer transfer, Guid local, Guid originRoom,
        IReadOnlyDictionary<Guid, string> approvedIds, OriginCheckpoint? checkpoint, StockMissionSpec mission)
    {
        if (testMode?.Current != RivalsTestMode.Live || transferFixture is not null)
            return null;

        transferFixture = PhotonTransferFixture.TryAttach(transfer, local, originRoom, approvedIds, checkpoint, mission, Logger);
        return transferFixture;
    }

    private void AuditNativeSaves(string first, string second)
    {
        try
        {
            var a = NativeOriginSaves.Read(first);
            var b = NativeOriginSaves.Read(second);
            if (a is null || b is null || NativeOriginSaves.Read(first)?.Stamp != a.Stamp || NativeOriginSaves.Read(second)?.Stamp != b.Stamp)
            {
                Logger.LogWarning("Native two-run audit could not verify both disposable saves on reopen.");
                return;
            }

            Logger.LogInfo($"Native two-run audit reopened A (level {a.Level}, currency {a.Currency}, haul {a.Haul}, lives {a.Lives}) and " +
                $"B (level {b.Level}, currency {b.Currency}, haul {b.Haul}, lives {b.Lives}). Both file and stat seals matched.");
        }
        catch (Exception error)
        {
            Logger.LogWarning($"Native two-run audit stopped ({error.GetType().Name}).");
        }
    }

    private void OnDisable()
    {
        debugModeMenu?.Dispose();
        if (modeNotice)
            modeNotice!.Dismiss();
        modeNotice = null;
        if (matchStatus)
            matchStatus!.Dismiss();
        matchStatus = null;
        syntheticTest?.CloseEditor();
        internetLobby?.ClosePanel();
    }

    private void OnDestroy()
    {
        population?.Dispose();
        syntheticTest?.Dispose();
        fixtureLaunch?.Dispose();
        internetLobby?.Dispose();
        transferFixture?.Dispose();
        SceneManager.sceneLoaded -= OnSceneLoaded;
        observer?.Dispose();
        observer = null;
    }
}
