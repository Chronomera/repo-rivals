using Photon.Pun;
using Photon.Realtime;
using UnityEngine.SceneManagement;

namespace Rivals.Plugin;

internal sealed partial class InternetFixtureLaunch
{
    private string? matchmakingRunSlot;
    private Room? matchmakingStartingRoom;
    private bool matchmakingFriendsOnly;
    private DateTimeOffset nextRunSearch;
    private MissionDepartureHud? runReadyNotice;

    internal bool RunSearchActive => matchmakingRunSlot is not null || matchmakingStartingRoom is not null;
    internal bool QueueFriendsOnly => RunSearchActive ? matchmakingFriendsOnly :
        FriendSearchEnabled && (Preferences.FriendsOnly || !RivalPoolEnabled);
    internal bool QueueAvailable => RivalPoolEnabled || FriendSearchEnabled || LocalSearchEnabled;

    internal void JoinQueue()
    {
        if (Split.Active || HasPrivateCode || HasCode || RunSearchActive || Searching)
            return;
        if (QueueFriendsOnly)
            BeginRunSearch(friendsOnly: true);
        else if (RivalPoolEnabled)
            BeginRivalPoolSearch();
        else if (LocalSearchEnabled)
            BeginLocalSearch();
    }

    private void BeginRivalPoolSearch() => BeginRunSearch(friendsOnly: false);

    private void BeginRunSearch(bool friendsOnly)
    {
        if (!BeginAutomaticSearch(friendsOnly ? null : RivalPoolEndpoint) || friendSearch is not { } search)
            return;
        matchmakingFriendsOnly = friendsOnly;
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
        if (friendSearch is not null && CanStopSearch)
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
            !PhotonNetwork.IsMasterClient || PhotonNetwork.CurrentRoom is not { IsOffline: false, IsVisible: false, PlayerCount: 1 })
            return;

        nextRunSearch = now.AddSeconds(3);
        BeginAutomaticSearch(matchmakingFriendsOnly ? null : RivalPoolEndpoint, refreshLoadout: false);
    }

    private void ReportStagingAvailability(FriendSearch search, bool ready)
    {
        if (!ready)
            search.AnnouncedReady = false;
        else if (RunSearchActive && !search.AnnouncedReady && !search.Ticket.Queued && StockMissionBootstrap.InTruckStaging())
        {
            if (runReadyNotice)
                runReadyNotice!.Dismiss();
            runReadyNotice = MissionDepartureHud.Show(SceneManager.GetActiveScene(), "RIVAL CREW READY",
                ["Launch from the truck to queue."], 7f);
            search.AnnouncedReady = runReadyNotice;
        }
    }
}
