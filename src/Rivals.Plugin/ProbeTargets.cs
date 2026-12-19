namespace Rivals.Plugin;

internal sealed class ProbeTarget(string type, string method, string signal, params string[] parameters)
{
    public string Type { get; } = type;
    public string Method { get; } = method;
    public string Signal { get; } = signal;
    public string[] Parameters { get; } = parameters;
}

internal static class ProbeTargets
{
    public const string PhotonMessage = "Photon.Pun.PhotonMessageInfo";
    private const string Player = "Photon.Realtime.Player";
    private const string DisconnectCause = "Photon.Realtime.DisconnectCause";
    private const string VoiceState = "Photon.Realtime.ClientState";
    private const string Bool = "System.Boolean";
    private const string Int = "System.Int32";
    private const string String = "System.String";
    public static readonly ProbeTarget JoinNoticeSource = new("NetworkManager", "OnPlayerEnteredRoom", "room_peer_entered", Player);
    public static readonly ProbeTarget JoinNotice = new("MenuPageLobby", "JoiningPlayer", "stock_join_notice", String);
    public static readonly ProbeTarget SpectatorList = new("MenuSpectateList", "Update", "stock_spectator_list");
    public static readonly ProbeTarget SpectatorSwitch = new("SpectateCamera", "PlayerSwitch", "stock_spectator_switch", Bool);
    public static readonly ProbeTarget SpectatorOverride = new("SpectateCamera", "UpdatePlayer", "stock_spectator_override", "PlayerAvatar");
    public static readonly ProbeTarget StockAvatarList = new("SemiFunc", "PlayerGetList", "stock_avatar_list");
    public static readonly ProbeTarget CustomMapMarker = new("Map", "AddCustom", "stock_custom_map_marker", "MapCustom", "UnityEngine.Sprite", "UnityEngine.Color");

    public static readonly ProbeTarget[] Calls =
    [
        new("NetworkConnect", "OnConnectedToMaster", "room_service_connected"),
        new("NetworkConnect", "TryJoiningRoom", "room_join_intent"),
        new("NetworkConnect", "OnCreatedRoom", "stock_room_created"),
        new("NetworkConnect", "OnJoinedRoom", "stock_room_join"),
        new("NetworkConnect", "OnCreateRoomFailed", "stock_room_create_failed", "System.Int16", String),
        new("NetworkConnect", "OnJoinRoomFailed", "stock_room_join_failed", "System.Int16", String),
        new("NetworkConnect", "OnDisconnected", "connect_disconnected", DisconnectCause),
        JoinNoticeSource,
        new("NetworkManager", "OnPlayerLeftRoom", "room_peer_left", Player),
        new("NetworkManager", "PlayerObjectsLeave", "peer_object_cleanup", Player),
        new("NetworkManager", "OnMasterClientSwitched", "master_switched", Player),
        new("NetworkManager", "TriggerLeavePhotonRoomForced", "stock_room_forced_exit"),
        new("NetworkManager", "OnDisconnected", "room_disconnected", DisconnectCause),
        new("NetworkManager", "DestroyRunObjects", "run_objects_teardown"),
        new("Photon.Pun.PhotonNetwork", "SetMasterClient", "pun_master_request", Player),
        new("Photon.Pun.PhotonNetwork", "LeaveRoom", "pun_leave_request", Bool),
        new("Photon.Pun.PhotonNetwork", "OnClientStateChanged", "pun_state", VoiceState, VoiceState),
        new("Photon.Pun.PhotonNetwork", "LoadLevel", "pun_load_level", String),
        new("Photon.Pun.PhotonNetwork", "LoadLevelScopedLocal", "pun_load_scoped_local", String),
        new("SteamLobbyManager", "OnLobbyEntered", "steam_lobby_entered", "Steamworks.Data.Lobby"),
        new("SteamLobbyManager", "OnLobbyMemberJoined", "steam_member_joined", "Steamworks.Data.Lobby", "Steamworks.Friend"),
        new("SteamLobbyManager", "OnLobbyMemberLeft", "steam_member_left", "Steamworks.Data.Lobby", "Steamworks.Friend"),
        new("SteamLobbyManager", "LeaveLobby", "stock_steam_leave"),
        new("SteamLobbyManager", "OnLobbyMemberDataChanged", "steam_member_data_changed", "Steamworks.Data.Lobby", "Steamworks.Friend"),
        new("Photon.Voice.PUN.PunVoiceClient", "OnPunStateChange", "voice_pun_state", VoiceState, VoiceState),
        new("Photon.Voice.Unity.VoiceConnection", "OnVoiceStateChanged", "voice_state", VoiceState, VoiceState),
        new("RunManager", "LeavePhotonRoom", "stock_leave_room"),
        new("RunManager", "ChangeLevel", "change_level", Bool, Bool, "RunManager+ChangeLevelType"),
        new("RunManager", "RestartScene", "restart_scene"),
        new("RunManager", "SceneSwitchCompleted", "scene_switch_completed"),
        new("SemiFunc", "OnSceneSwitch", "scene_switch_save_intent", Bool, Bool),
        new("SemiFunc", "StatSetRunCurrency", "run_currency_set", Int),
        new("SemiFunc", "StatSetRunTotalHaul", "run_total_haul_set", Int),
        new("StatsManager", "SaveFileCreate", "save_create_intent", String, Bool),
        new("StatsManager", "SaveFileSave", "save_intent"),
        new("StatsManager", "SaveGame", "save_path_called", String),
        new("StatsManager", "SaveFileDelete", "save_delete_called", String),
        new("DataDirector", "SaveDeleteCheck", "save_delete_check", Bool),
        new("LevelGenerator", "StartRoomGeneration", "generation_iterator_created"),
        new("LevelGenerator", "ModulesReadyRPC", "modules_ready_rpc", PhotonMessage),
        new("LevelGenerator", "EnemyReadyRPC", "enemies_ready_rpc", PhotonMessage),
        new("LevelGenerator", "PlayerSpawnedRPC", "player_spawn_ready_rpc", PhotonMessage),
        new("LevelGenerator", "GenerateDoneApply", "generation_done"),
        new("ValuableDirector", "PlayerReadyValuableRPC", "valuables_ready_rpc", PhotonMessage),
        new("RoundDirector", "StartRoundLogic", "round_started", Int),
        new("ExtractionPoint", "StateSet", "extraction_state_set", "ExtractionPoint+State"),
        new("ExtractionPoint", "StateSetRPC", "extraction_state_rpc", "ExtractionPoint+State", PhotonMessage),
        new("TruckScreenText", "SelfDestructPlayersOutsideTruckRPC", "truck_left_behind_rpc", PhotonMessage),
        new("TruckScreenText", "GotoNextLevel", "truck_screen_advance"),
        new("TruckScreenOpen", "TruckScreenCloseStart", "truck_screen_close_start"),
        new("TruckScreenOpen", "DelayedLevelSwitch", "truck_delayed_switch_created"),
        new("ChatManager", "PossessLeftBehind", "left_behind_chat"),
        new("PlayerAvatar", "PlayerDeathRPC", "death_rpc", Int, PhotonMessage),
        new("PlayerAvatar", "PlayerDeathDone", "death_done"),
        new("PlayerAvatar", "ReviveRPC", "revive_rpc", Bool, PhotonMessage),
        new("Inventory", "ForceUnequip", "inventory_force_unequip"),
        new("PlayerDeathHead", "Trigger", "death_head_trigger"),
        new("PlayerDeathHead", "TriggerDoneRPC", "death_head_trigger_rpc", PhotonMessage),
        new("PhysGrabObject", "GrabStarted", "valuable_grab", "PhysGrabber"),
        new("PhysGrabObject", "GrabEnded", "valuable_release", "PhysGrabber"),
        new("PhysGrabObject", "OnDestroy", "valuable_destroy"),
        new("PhysGrabObjectImpactDetector", "BreakRPC", "valuable_break_rpc", "System.Single", "UnityEngine.Vector3", Int, Bool, PhotonMessage)
    ];

    public static readonly ProbeTarget Door = new("TruckDoor", "Update", "truck_door_open_sample");
    public static readonly ProbeTarget Screen = new("TruckScreenOpen", "Update", "truck_screen_motion_sample");
    public static readonly ProbeTarget Extractor = new("ExtractionPoint", "Update", "extraction_state_sample");
    public static readonly ProbeTarget Wipe = new("RunManager", "AllPlayersDeadSet", "all_players_dead_sample", Bool);
    public static readonly ProbeTarget LeftBehind = new("TruckScreenText", "PlayerSelfDestruction", "truck_left_behind_sample");

    public static readonly (ProbeTarget Method, int Calls)[] RunSaveRoots =
    [
        (new("StatsManager", "Start", "run_save_initialization"), 1),
        (new("StatsManager", "SaveFileGetPlayerNames", "run_save_names", String, String), 1),
        (new("StatsManager", "SaveFileGetTimePlayed", "run_save_time", String, String), 1),
        (new("StatsManager", "SaveFileGetTeamName", "run_save_team", String, String), 1),
        (new("StatsManager", "SaveFileGetRenamed", "run_save_rename_status", String, String), 1),
        (new("StatsManager", "SaveFileGetDateAndTime", "run_save_date", String, String), 1),
        (new("StatsManager", "SaveFileGetRunStat", "run_save_stats", String, String, String), 1),
        (new("StatsManager", "SaveFileDelete", "run_save_delete", String), 1),
        (new("StatsManager", "SaveGame", "run_save_write", String), 1),
        (new("StatsManager", "LoadGame", "run_save_load", String, "System.Collections.Generic.List`1[System.String]"), 2),
        (new("StatsManager+<SaveFileGetAllAsync>d__126", "MoveNext", "run_save_list"), 1),
        (new("MenuElementSaveFile", "Update", "run_save_entry"), 1),
        (new("MenuPageMain", "InitDebugSaveFile", "run_save_debug_initialize"), 1),
        (new("MenuPageSaves", "OnRestoreSave", "run_save_restore"), 1),
        (new("MenuPageSaves+<>c__DisplayClass62_0", "<OnRenameGame>b__0", "run_save_rename", String), 1),
        (new("DebugCommandHandler", "ResetLevelProgress", "run_save_debug_reset"), 1),
        (new("DebugCommandHandler", "<Start>b__56_16", "run_save_debug_location", Bool, "System.String[]"), 1)
    ];

    public static readonly (string Type, string Name, string FieldType)[] ReadFields =
    [
        ("LevelGenerator", "ModulesReadyPlayers", Int),
        ("LevelGenerator", "EnemyReadyPlayers", Int),
        ("LevelGenerator", "playerSpawned", Int),
        ("ValuableDirector", "valuableSpawnPlayerReady", Int),
        ("PlayerAvatar", "isDisabled", Bool),
        ("PlayerAvatar", "deadSet", Bool),
        ("PlayerAvatar", "RoomVolumeCheck", "RoomVolumeCheck"),
        ("PlayerAvatar", "playerDeathHead", "PlayerDeathHead"),
        ("RoomVolumeCheck", "inTruck", Bool),
        ("RoomVolumeCheck", "player", "PlayerAvatar"),
        ("PhysGrabObjectImpactDetector", "valuableObject", "ValuableObject"),
        ("ValuableObject", "dollarValueCurrent", "System.Single")
    ];

    public static readonly ProbeTarget StockCapsule = new("RoomVolumeCheck", "TryGetPlayerCapsule", "truck_body_sample",
        "UnityEngine.Vector3&", "UnityEngine.Vector3&", "System.Single&");

    public static readonly ProbeTarget StockDeathEntry = new("PlayerAvatar", "PlayerDeath", "truck_victim_owner_death", Int);
    public static readonly ProbeTarget StockDeathRpc = new("PlayerAvatar", "PlayerDeathRPC", "truck_victim_stock_rpc", Int, PhotonMessage);

    public static readonly (ProbeTarget Target, string Hook, bool Postfix)[] TruckDepartureHooks =
    [
        (Door, "AllowStockDoor", false),
        (new("TruckScreenText", "GotoNextLevel", "truck_stock_advance"), "AllowStockScreen", false),
        (new("TruckScreenText", "SelfDestructPlayersOutsideTruck", "truck_stock_left_behind"), "AllowStockScreen", false),
        (new("TruckScreenText", "SelfDestructPlayersOutsideTruckRPC", "truck_stock_left_behind_rpc", PhotonMessage), "AllowStockScreen", false),
        (LeftBehind, "AllowStockScreen", false),
        (StockDeathRpc, "AllowDeath", false),
        (StockDeathRpc, "DeathStarted", true),
        (new("PlayerAvatar", "PlayerDeathDone", "truck_death_finished"), "DeathFinished", true),
        (new("PlayerAvatar", "ReviveRPC", "truck_avatar_revive", Bool, PhotonMessage), "AllowAvatarRevive", false),
        (new("PlayerAvatar", "ReviveRPC", "truck_avatar_revived", Bool, PhotonMessage), "Revived", true),
        (new("PlayerDeathHead", "Revive", "truck_head_revive"), "AllowHeadRevive", false),
        (new("PlayerHealth", "Hurt", "truck_body_damage", Int, Bool, Int, Bool), "AllowHealth", false),
        (new("PlayerHealth", "Heal", "truck_body_heal", Int, Bool), "AllowHealth", false),
        (new("PlayerAvatar", "FinalHealRPC", "truck_avatar_beam", PhotonMessage), "AllowFinalHeal", false),
        (new("TruckHealer", "Heal", "truck_healer", "PlayerAvatar"), "AllowTruckHeal", false)
    ];

    // The private transport fixture parks stock scene and save paths until the origin is
    // verified. The observer never installs these prefixes.
    public static readonly ProbeTarget[] TransferFence =
    [
        new("NetworkConnect", "OnConnectedToMaster", "stock_master_service"),
        new("NetworkConnect", "TryJoiningRoom", "stock_join_intent"),
        new("NetworkConnect", "OnCreatedRoom", "stock_created"),
        new("NetworkConnect", "OnJoinedRoom", "stock_join"),
        new("NetworkConnect", "OnJoinRoomFailed", "stock_join_failed", "System.Int16", String),
        new("NetworkConnect", "OnCreateRoomFailed", "stock_create_failed", "System.Int16", String),
        new("RunManager", "LeavePhotonRoom", "stock_leave"),
        new("RunManager", "ChangeLevel", "stock_change_level", Bool, Bool, "RunManager+ChangeLevelType"),
        new("RunManager", "RestartScene", "stock_restart_scene"),
        new("SemiFunc", "OnSceneSwitch", "stock_scene_switch", Bool, Bool),
        new("StatsManager", "SaveFileCreate", "stock_save_create", String, Bool),
        new("StatsManager", "SaveFileSave", "stock_save_intent"),
        new("StatsManager", "SaveGame", "stock_save_write", String),
        new("StatsManager", "SaveFileDelete", "stock_save_delete", String),
        new("StatsManager", "LoadGame", "stock_save_load", String, "System.Collections.Generic.List`1[System.String]"),
        new("DataDirector", "SaveDeleteCheck", "stock_save_delete_check", Bool),
        new("PunManager", "SyncAllDictionaries", "stock_sync_send", Bool),
        new("PunManager", "ReceiveSyncData", "stock_sync_receive", "ExitGames.Client.Photon.Hashtable", Bool, PhotonMessage),
        new("PlayerAvatar", "AddToStatsManagerForced", "stock_player_stats", String, String)
    ];

    public static readonly ProbeTarget MasterSwitch = new("NetworkManager", "OnMasterClientSwitched", "stock_master_change", Player);
    public static readonly ProbeTarget VoiceRoomName = new("Photon.Voice.PUN.PunVoiceClient", "GetVoiceRoomName", "stock_voice_route");
    public static readonly ProbeTarget NativeRunStat = new("StatsManager", "SaveFileGetRunStat", "stock_origin_read", String, String, String);
    public static readonly (string Type, string Name, string FieldType)[] PlatformFields =
    [
        ("SteamLobbyManager", "currentLobby", "Steamworks.Data.Lobby"),
        ("Photon.Voice.PUN.PunVoiceClient", "instance", "Photon.Voice.PUN.PunVoiceClient")
    ];

    public static readonly (string Type, string Name, string FieldType)[] InjectedFields =
    [
        ("TruckDoor", "fullyOpen", Bool),
        ("TruckDoor", "doorOpen", Bool),
        ("TruckDoor", "doorEval", "System.Single"),
        ("TruckScreenOpen", "doorClose", Bool),
        ("TruckScreenOpen", "doorDone", Bool),
        ("TruckScreenOpen", "openScreenActive", Bool),
        ("TruckScreenOpen", "openScreenCurveTimer", "System.Single"),
        ("ExtractionPoint", "currentState", "ExtractionPoint+State"),
        ("ExtractionPoint", "haulGoal", Int),
        ("ExtractionPoint", "extractionHaul", Int),
        ("RunManager", "allPlayersDead", Bool),
        ("TruckScreenText", "selfDestructingPlayers", Bool)
    ];
}
