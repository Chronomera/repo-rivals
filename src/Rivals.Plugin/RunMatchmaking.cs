using Photon.Pun;
using Photon.Realtime;
using UnityEngine.SceneManagement;

namespace Rivals.Plugin;

internal sealed partial class InternetFixtureLaunch
{
    private string? matchmakingRunSlot;
    private Room? matchmakingStartingRoom;
    private DateTimeOffset nextRunSearch;
    private MissionDepartureHud? runReadyNotice;

    internal bool RunSearchActive => matchmakingRunSlot is not null || matchmakingStartingRoom is not null;

    internal void BeginRivalPoolSearch()
    {
        if (RivalPoolEndpoint is not { } endpoint || !BeginAutomaticSearch(endpoint) || friendSearch is not { } search)
            return;
        matchmakingRunSlot = NativeOriginSaves.SelectedRunSlot;
        // A new private lobby can opt in before the stock game assigns a save slot.
        matchmakingStartingRoom = matchmakingRunSlot is null ? search.Room : null;
    }

    internal void EndRunSearch()
    {
        matchmakingRunSlot = null;
        matchmakingStartingRoom = null;
        nextRunSearch = default;
        if (runReadyNotice)
            runReadyNotice!.Dismiss();
        runReadyNotice = null;
        if (friendSearch?.Pool is not null && CanStopSearch)
            Stop(null);
    }

    private void PollRunSearch(DateTimeOffset now)
    {
        if (!RunSearchActive)
            return;
        var selected = NativeOriginSaves.SelectedRunSlot;
        if (StockMissionBootstrap.AtMainMenu() ||
            (matchmakingStartingRoom is { } room && !ReferenceEquals(PhotonNetwork.CurrentRoom, room)) ||
            (matchmakingRunSlot is { } slot && selected is not null && selected != slot))
        {
            EndRunSearch();
            return;
        }
        if (matchmakingStartingRoom is not null && selected is not null)
        {
            matchmakingRunSlot = selected;
            matchmakingStartingRoom = null;
        }
        if (now < nextRunSearch || HasCode || Searching || BlocksMovement || !canSelectInternet() ||
            (matchmakingStartingRoom is null && selected != matchmakingRunSlot) || !StockMissionBootstrap.InModeSwitchStaging() ||
            !PhotonNetwork.IsMasterClient || PhotonNetwork.CurrentRoom is not { IsOffline: false, IsVisible: false, PlayerCount: 1 } ||
            RivalPoolEndpoint is not { } endpoint)
            return;

        nextRunSearch = now.AddSeconds(3);
        BeginAutomaticSearch(endpoint, refreshLoadout: false);
    }

    private void ReportStagingAvailability(FriendSearch search, RivalPoolSearch pool, bool ready)
    {
        if (!ready)
            pool.AnnouncedReady = false;
        else if (RunSearchActive && !pool.AnnouncedReady && !search.Ticket.Queued && StockMissionBootstrap.InTruckStaging())
        {
            if (runReadyNotice)
                runReadyNotice!.Dismiss();
            runReadyNotice = MissionDepartureHud.Show(SceneManager.GetActiveScene(), "RIVAL CREW READY",
                ["Launch from the truck to queue."], 7f);
            pool.AnnouncedReady = runReadyNotice;
        }
    }
}
