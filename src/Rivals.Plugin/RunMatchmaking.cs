using Photon.Pun;
using UnityEngine.SceneManagement;

namespace Rivals.Plugin;

internal sealed partial class InternetFixtureLaunch
{
    private string? matchmakingRunSlot;
    private DateTimeOffset nextRunSearch;
    private MissionDepartureHud? runReadyNotice;

    internal bool RunSearchActive => matchmakingRunSlot is not null;

    internal void BeginRunSearch()
    {
        if (RivalPoolEndpoint is not { } endpoint || HasCode || Searching || BlocksMovement)
            return;
        if (NativeOriginSaves.SelectedRunSlot is not { } slot)
        {
            message = "Select a private run before enabling run matchmaking.";
            return;
        }
        if (BeginAutomaticSearch(endpoint))
            matchmakingRunSlot = slot;
    }

    internal void EndRunSearch()
    {
        matchmakingRunSlot = null;
        nextRunSearch = default;
        if (runReadyNotice)
            runReadyNotice!.Dismiss();
        runReadyNotice = null;
        if (friendSearch?.Pool is not null && CanStopSearch)
            Stop(null);
    }

    private void PollRunSearch(DateTimeOffset now)
    {
        if (matchmakingRunSlot is not { } slot)
            return;
        if (StockMissionBootstrap.AtMainMenu() ||
            NativeOriginSaves.SelectedRunSlot is { } selected && selected != slot)
        {
            EndRunSearch();
            return;
        }
        if (now < nextRunSearch || HasCode || Searching || BlocksMovement || !canSelectInternet() ||
            NativeOriginSaves.SelectedRunSlot != slot || !StockMissionBootstrap.InModeSwitchStaging() ||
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
