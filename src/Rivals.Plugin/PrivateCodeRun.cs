using Photon.Pun;
using Photon.Realtime;
using Rivals.Rules;
using Steamworks;
using UnityEngine.SceneManagement;

namespace Rivals.Plugin;

internal sealed partial class InternetFixtureLaunch
{
    private InternetLobbyCode? privateRunCode;
    private string? privateRunSlot;
    private (Room Room, RunManager.ChangeLevelType Destination)? privateLaunch;
    private DateTimeOffset nextCodeAttempt;
    private int? codeSkippedScene;
    private bool replayingCodeLaunch;

    internal bool HasPrivateCode => privateRunCode.HasValue;
    internal int PrivateCrewCount => privateRunCode?.CrewCount ?? Preferences.PrivateCrews;
    internal bool CanContinueWithoutRivals => HasPrivateCode && !armed && !moved &&
        (privateLaunch.HasValue || exit.HasValue);

    private void PollPrivateCode(DateTimeOffset now)
    {
        if (privateRunCode is not { } key || !canSelectInternet())
            return;
        var slot = NativeOriginSaves.SelectedRunSlot;
        if (StockMissionBootstrap.AtMainMenu() || (privateRunSlot is not null && slot is not null && privateRunSlot != slot))
        {
            CancelPrivateRun();
            return;
        }
        privateRunSlot ??= slot;
        if (privateLaunch is { } launch && !ReferenceEquals(PhotonNetwork.CurrentRoom, launch.Room))
            privateLaunch = null;
        if (!HasCode && !Searching && now >= nextCodeAttempt && codeSkippedScene != SceneManager.GetActiveScene().handle &&
            StockMissionBootstrap.InMatchmakingStaging() && PhotonNetwork.CurrentRoom is { IsOffline: false, IsVisible: false } &&
            SteamClient.IsValid && SteamClient.IsLoggedOn)
        {
            nextCodeAttempt = now.AddSeconds(3);
            if (ReadModCompatibility(refresh: false))
                OpenRelay(key, key.Host == (ulong)SteamClient.SteamId, $"Waiting for {key.CrewCount} private crews.", waitForPrivateCrews: true);
        }
        if (HasCode && !exit.HasValue && privateLaunch is { } waiting)
            RegisterPrivateLaunch(waiting.Room);
    }

    private bool WaitForPrivateLaunch(Room room, RunManager.ChangeLevelType destination)
    {
        if (!HasPrivateCode || replayingCodeLaunch || codeSkippedScene == SceneManager.GetActiveScene().handle ||
            !canSelectInternet() || moved || armed)
            return false;
        if (privateLaunch is null)
        {
            privateLaunch = (room, destination);
            if (HasCode)
                RegisterPrivateLaunch(room);
            message = $"Waiting for {PrivateCrewCount} private crews to start. Your crew is ready.";
        }
        OpenPanel();
        return true;
    }

    private void RegisterPrivateLaunch(Room room)
    {
        if (Split.HasPendingSwap)
            return;
        TrackOrigin();
        if (origin is not { } current || !ReferenceEquals(originRoom, room) || current.Owner != (ulong)SteamClient.SteamId)
            return;
        // The private coordinator keeps this readiness until the relay disconnects.
        exit = new InternetQueueExit(Guid.NewGuid(), 600);
        nextReport = default;
    }

    internal void ContinueWithoutRivals()
    {
        if (!CanContinueWithoutRivals)
            return;
        codeSkippedScene = SceneManager.GetActiveScene().handle;
        var pending = privateLaunch;
        privateLaunch = null;
        Stop("Continuing without rivals on this map.");
        ClosePanel();
        if (pending is { } launch)
            StartPrivateMap(launch);
    }

    private void StartPrivateMap((Room Room, RunManager.ChangeLevelType Destination) launch)
    {
        if (!ReferenceEquals(PhotonNetwork.CurrentRoom, launch.Room) || !PhotonNetwork.IsMasterClient ||
            !RunManager.instance || !StockMissionBootstrap.InMatchmakingStaging())
            return;
        privateLaunch = null;
        ClosePanel();
        replayingCodeLaunch = true;
        try { RunManager.instance.ChangeLevel(true, false, launch.Destination); }
        finally { replayingCodeLaunch = false; }
    }

    internal void CancelPrivateRun()
    {
        privateRunCode = null;
        privateRunSlot = null;
        privateLaunch = null;
        nextCodeAttempt = default;
        codeSkippedScene = null;
        if (!moved && !armed && !Searching)
            Stop(null);
    }

    internal void PrepareSplitRoute()
    {
        privateLaunch = null;
        Stop(null);
        ClosePanel();
    }

    internal void EnterSplitCode(InternetLobbyCode key)
    {
        privateRunCode = key;
        privateRunSlot = NativeOriginSaves.SelectedRunSlot;
        nextCodeAttempt = default;
        codeSkippedScene = null;
    }
}
