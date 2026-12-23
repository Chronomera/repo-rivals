using System.Reflection;
using HarmonyLib;
using Photon.Pun;
using Rivals.Rules;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Rivals.Plugin;

internal sealed class RivalsLobbyMenu(InternetFixtureLaunch lobby) : IDisposable
{
    private const int CodeLimit = 80;
    private const float TitleY = 80f;
    private const float TitleHeight = 40f;
    private const float JoinHelpY = 25f;
    private const float JoinHelpHeight = 34f;
    private const float JoinFieldY = -18f;
    private const float JoinFieldHeight = 25f;
    private const float ActionsY = -80f;
    private const float ActionsHeight = 30f;
    private const float JoinPanelHeight = 230f;
    private const float HighlightWidth = 0.92f;
    private const float HighlightHeight = 0.88f;
    private static readonly FieldInfo LobbyInvite = Field<MenuPageLobby>("inviteButton");
    private static readonly FieldInfo LobbyPlayerList = Field<MenuPageLobby>("playerListTransform");
    private static readonly FieldInfo CurrentPage = Field<MenuManager>("currentMenuPage");
    private static readonly FieldInfo PageState = Field<MenuPage>("currentPageState");
    private static readonly FieldInfo Header = Field<MenuPage>("menuHeader");
    private static readonly FieldInfo HeaderName = Field<MenuPage>("menuHeaderName");
    private static readonly FieldInfo PopupAnimation = Field<MenuPage>("popUpAnimation");
    private static readonly FieldInfo First = Field<MenuPageTwoOptions>("option1Button");
    private static readonly FieldInfo Second = Field<MenuPageTwoOptions>("option2Button");
    private static readonly FieldInfo Body = Field<MenuPageTwoOptions>("bodyTextMesh");
    private static readonly FieldInfo OptionTwo = Field<MenuPageTwoOptions>("option2Event");
    private static readonly FieldInfo InputBack = Field<MenuPagePopUpTextInput>("backButton");
    private static readonly FieldInfo InputConfirm = Field<MenuPagePopUpTextInput>("confirmButton");
    private static readonly FieldInfo InputControl = Field<MenuPagePopUpTextInput>("menuTextInput");
    private static readonly FieldInfo InputBody = Field<MenuPagePopUpTextInput>("bodyTextMesh");
    private static readonly FieldInfo InputAllowEmpty = Field<MenuPagePopUpTextInput>("allowEmpty");
    private static readonly FieldInfo InputConfirmed = Field<MenuPagePopUpTextInput>("confirmEvent");
    private static readonly FieldInfo InputCancelled = Field<MenuPagePopUpTextInput>("cancelEvent");
    private static readonly FieldInfo InputValue = Field<MenuTextInput>("textCurrent");
    private static readonly FieldInfo InputLimit = Field<MenuTextInput>("maxLength");
    private static readonly FieldInfo InputUpperOnly = Field<MenuTextInput>("upperOnly");
    private static readonly FieldInfo ButtonLabel = Field<MenuButton>("buttonTextString");
    private static readonly FieldInfo ButtonAutoResize = Field<MenuButton>("resizeButton");
    private static readonly FieldInfo ButtonMiddleResize = Field<MenuButton>("middleAutoResize");
    private static readonly FieldInfo ButtonMiddleAlign = Field<MenuButton>("middleAlignFix");
    private static readonly FieldInfo ButtonRtlAdjust = Field<MenuButton>("autoRightToLeftAdjustment");
    private static readonly FieldInfo ButtonPopupDisabled = Field<MenuButtonPopUp>("disabled");
    private static readonly PropertyInfo PageInteractable = AccessTools.DeclaredProperty(typeof(MenuPage), "isInteractable");
    private static readonly PropertyInfo ButtonSelectable = AccessTools.DeclaredProperty(typeof(MenuButton), "menuSelectableElement");
    private static readonly PropertyInfo InputSelectable = AccessTools.DeclaredProperty(typeof(MenuTextInput), "menuSelectableElement");
    private static readonly MethodInfo RefreshInput = AccessTools.DeclaredMethod(typeof(MenuTextInput), "InputTextSet");
    private RectTransform? lobbySection;
    private MenuButton? queueEntry;
    private MenuButton? viewModsEntry;
    private MenuButton? splitEntry;
    private MenuButton? recruitEntry;
    private RivalGroupsMenu? groups;
    private MenuPageLobby? stockLobby;
    private TextMeshProUGUI? lobbyStatus;
    private MenuPage? page;
    private MenuPage? joinPage;
    private MenuButton? first;
    private MenuButton? second;
    private MenuButton? third;
    private MenuButton? discover;
    private MenuButton? friendsOnly;
    private MenuButton? sharePresence;
    private MenuButton? privateCrews;
    private MenuButton? localSearch;
    private MenuButton? paste;
    private TextMeshProUGUI? body;
    private TextMeshProUGUI? joinHelp;
    private bool showComparison;
    private bool showExtraMods;
    private int extraModsPage;
    private const int ModsPerPage = 7;

    public bool IsOpen => IsOpenPage(page) || IsOpenPage(joinPage) || groups?.IsOpen == true;
    internal bool ShowsPopulation => IsOpenPage(page) || lobbySection && lobbySection.gameObject.activeInHierarchy;

    public void AttachLobbyEntry(MenuPageLobby? stock)
    {
        var eligible = stock && PhotonNetwork.CurrentRoom is { IsOffline: false } && StockMissionBootstrap.InMatchmakingStaging();
        if (lobbySection && (!eligible || lobbySection.parent != stock!.transform))
            RemoveLobbyEntry();
        if (!eligible || lobbySection || !stock!.TryGetComponent<MenuPage>(out var native) ||
            LobbyInvite.GetValue(stock) is not MenuButton invite || !invite ||
            Header.GetValue(native) is not TextMeshProUGUI heading || !heading)
            return;

        lobbySection = (RectTransform)new GameObject("REPO Rivals", typeof(RectTransform)).transform;
        stockLobby = stock;
        lobbySection.SetParent(stock.transform, false);
        lobbySection.anchorMin = lobbySection.anchorMax = lobbySection.pivot = Vector2.one;
        lobbySection.anchoredPosition = new Vector2(-18f, -22f);
        lobbySection.sizeDelta = new Vector2(218f, 206f);
        var title = LobbyLabel(heading, "REPO Rivals", 15f);
        CentreRow(title.rectTransform, 85f, 204f, 26f);
        queueEntry = CloneOption(invite, lobbySection, "Join Queue", QueueAction, -53f, 58f, 100f);
        CloneOption(invite, lobbySection, "Settings", Open, 53f, 58f, 100f);
        lobbyStatus = LobbyLabel(heading, "", 11f);
        CentreRow(lobbyStatus.rectTransform, 1f, 208f, 34f);
        viewModsEntry = CloneOption(invite, lobbySection, "View mods", ShowExtraMods, 0f, -28f, 102f);
        splitEntry = CloneOption(invite, lobbySection, "Create Rival Lobby", SplitAction, 0f, 31f, 164f);
        recruitEntry = CloneOption(invite, lobbySection, "Join Rival Lobby", lobby.Split.JoinRecruitingLobby, 0f, -57f, 154f);
        RefreshLobbyEntry();
    }

    private TextMeshProUGUI LobbyLabel(TextMeshProUGUI template, string copy, float size)
    {
        var label = new GameObject("Rivals text", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
        label.rectTransform.SetParent(lobbySection, false);
        label.font = template.font;
        label.fontSharedMaterial = template.fontSharedMaterial;
        label.color = template.color;
        label.alignment = TextAlignmentOptions.Center;
        label.text = copy;
        label.fontSizeMin = 9f;
        label.fontSizeMax = size;
        label.enableAutoSizing = true;
        label.raycastTarget = false;
        label.richText = false;
        return label;
    }

    private bool InQueue => lobby.Searching || lobby.RunSearchActive;

    private void RefreshLobbyEntry()
    {
        var hasExtra = lobby.ExtraQueueMods.Length > 0;
        SetButton(queueEntry, lobby.HasPrivateCode || lobby.Split.Active ? null : InQueue ? "Leave Queue" : lobby.QueueAvailable ? "Join Queue" : null);
        SetButton(viewModsEntry, hasExtra ? "View mods" : null);
        SetButton(splitEntry, lobby.Split.Recruiting ? lobby.Split.CanRevert ? "Return to Standard Lobby" : null :
            lobby.Split.Active ? "Rival Groups" :
            !lobby.HasPrivateCode && !InQueue && PhotonNetwork.IsMasterClient && PhotonNetwork.CurrentRoom is { IsVisible: false }
                ? "Create Rival Lobby" : null);
        SetButton(recruitEntry, lobby.Split.HasJoinOffer ? "Join Rival Lobby" : null);
        if (lobbyStatus)
        {
            var copy = hasExtra ? "Rivals found, but you have extra mods" : lobby.Split.Active ? lobby.Split.Status :
                lobby.HasPrivateCode ? $"Private code · {lobby.PrivateCrewCount} crews" :
                InQueue ? lobby.RunSearchActive ? (lobby.QueueFriendsOnly ? "Friends-only queue" : "Public queue is on") : lobby.Message :
                lobby.Message;
            if (lobbyStatus!.text != copy)
                lobbyStatus.text = copy;
        }
    }

    private void SplitAction()
    {
        if (lobby.Split.Recruiting)
            lobby.Split.Revert();
        else if (lobby.Split.Active)
            OpenGroups();
        else
            lobby.Split.Create();
        Refresh();
    }

    internal void OpenGroups()
    {
        if (groups?.IsOpen == true || lobby.Split.Recruiting)
            return;
        Close();
        (groups ??= new RivalGroupsMenu(lobby.Split)).Open();
    }

    private void ShowExtraMods()
    {
        showExtraMods = true;
        extraModsPage = 0;
        Open();
        Refresh();
    }

    private void QueueAction()
    {
        if (InQueue)
            lobby.StopSearch();
        else
            lobby.JoinQueue();
        Refresh();
    }

    public void Open()
    {
        if (IsOpen)
            return;
        page = OpenDialog(MenuPageIndex.PopUpTwoOptions);
        if (!ReadOptions(page, out var primary, out var secondary, out var content))
        {
            Close();
            return;
        }

        first = primary;
        second = secondary;
        body = content;
        SetTitle(page!, "Rivals Settings");
        LayoutOptions(page!, body, (RectTransform)second.transform.parent, 504f, height: 252f, bodyY: 25f, bodyHeight: 92f);
        BindButton(first, FirstAction);
        BindButton(second, SecondAction);
        third = CloneButton(second, second.transform.parent, "Back", ThirdAction);
        var row = (RectTransform)second.transform.parent;
        discover = CloneButton(second, row, "Find rivals", DiscoverAction);
        discover.transform.SetSiblingIndex(third.transform.GetSiblingIndex());
        friendsOnly = CloneOption(second, page!.transform, "Friends only",
            () => lobby.Preferences.FriendsOnly = !lobby.Preferences.FriendsOnly, -174f, -49f, 113f);
        sharePresence = CloneOption(second, page.transform, "Share presence",
            () => lobby.Preferences.SharePresence = !lobby.Preferences.SharePresence, -53f, -49f, 123f);
        privateCrews = CloneOption(second, page.transform, "Private crews",
            () => lobby.Preferences.PrivateCrews = 5 - lobby.Preferences.PrivateCrews, 75f, -49f, 117f);
        localSearch = CloneOption(second, page.transform, "This PC", lobby.BeginLocalSearch, 187f, -49f, 96f);
        CompactHighlight(page!);
        Refresh();
    }

    public void Refresh()
    {
        RefreshLobbyEntry();
        if (stockLobby && lobby.Split.Recruiting && LobbyPlayerList.GetValue(stockLobby) is RectTransform stockList && stockList)
            (groups ??= new RivalGroupsMenu(lobby.Split)).AttachLobby(stockLobby!, stockList);
        else
            groups?.DetachLobby();
        groups?.Refresh();
        if (!IsOpenPage(page))
            return;
        showComparison &= lobby.CanCompareInvite;
        var idle = !showExtraMods && !showComparison && !InQueue && !lobby.HasPrivateCode && !lobby.Split.Active;
        SetButton(friendsOnly, idle && lobby.FriendSearchEnabled && lobby.RivalPoolEnabled ?
            $"Friends only  {(lobby.Preferences.FriendsOnly ? "On" : "Off")}" : null);
        SetButton(sharePresence, !showExtraMods && !showComparison && lobby.RivalPoolEnabled ?
            $"Share presence  {(lobby.Preferences.SharePresence ? "On" : "Off")}" : null);
        SetButton(privateCrews, idle ? $"Private crews  {lobby.Preferences.PrivateCrews}" : null);
        SetButton(localSearch, idle && lobby.LocalSearchEnabled ? "This PC" : null);
        SetButton(discover, !showExtraMods && lobby.CanCompareInvite && !showComparison ? "Compare mods" :
            idle && lobby.QueueAvailable && StockMissionBootstrap.InMatchmakingStaging() ? "Join Queue" : null);
        if (showExtraMods)
        {
            var extras = lobby.ExtraQueueMods;
            extraModsPage = Math.Clamp(extraModsPage, 0, Math.Max(0, (extras.Length - 1) / ModsPerPage));
            SetButton(first, extraModsPage > 0 ? "Previous" : null);
            SetButton(second, "Back");
            SetButton(third, (extraModsPage + 1) * ModsPerPage < extras.Length ? "Next" : null);
            SetBody(extras.Length == 0 ? "No extra mods to show." :
                "Your extra mods\n" + string.Join("\n", extras.Skip(extraModsPage * ModsPerPage).Take(ModsPerPage)), includePopulation: false);
        }
        else if (showComparison)
        {
            var differences = lobby.InviteDifferences();
            SetButton(first, lobby.SharingInviteMods ? "Stop sharing" : "Share mod list");
            SetButton(second, "Back");
            SetButton(third, differences.Length > 0 ? "Copy details" : null);
            SetBody(differences.Length == 0 ? lobby.InviteComparisonStatus :
                string.Join("\n", differences.Take(4)) + (differences.Length > 4 ? "\nCopy details for the full list." : ""));
        }
        else if (InQueue)
        {
            SetButton(first, lobby.RunSearchActive || lobby.CanStopSearch ? "Leave Queue" : null);
            SetButton(second, "Close");
            SetButton(third, null);
            SetBody(lobby.Searching ? lobby.Message : "Queue resumes at the next truck stop.");
        }
        else if (lobby.HasPrivateCode)
        {
            var code = lobby.HostedCode;
            SetButton(first, code is not null ? "Copy code" : lobby.CanCancelCode ? "Cancel code" : null);
            SetButton(second, "Close");
            SetButton(third, lobby.CanContinueWithoutRivals ? "Continue without rivals" : code is not null && lobby.CanCancelCode ? "Cancel code" : null);
            var status = lobby.InviteMismatch ?? lobby.Message;
            SetBody(code is not null ? $"Share this code with the other crew.\n{code}\n\n{status}" : status);
        }
        else if (lobby.Split.Active)
        {
            SetButton(first, "Rival Groups");
            SetButton(second, "Close");
            SetButton(third, null);
            SetBody(lobby.Split.Status);
        }
        else
        {
            SetButton(first, "Host a code");
            SetButton(second, "Join a code");
            SetButton(third, "Close");
            var help = "Private codes wait for the selected number of crews.\nJoin Queue searches for the run from a one-player private lobby.";
            SetBody(string.IsNullOrEmpty(lobby.Message) ? help : lobby.Message);
        }
    }

    private void FirstAction()
    {
        if (showExtraMods)
            extraModsPage--;
        else if (showComparison)
            lobby.ToggleInviteMods();
        else if (InQueue)
            lobby.StopSearch();
        else if (lobby.Split.Active && !lobby.HasPrivateCode)
            OpenGroups();
        else if (!lobby.HasPrivateCode)
            lobby.HostCode();
        else if (lobby.HostedCode is not null)
            lobby.CopyCode();
        else
            lobby.CancelCode();
        Refresh();
    }

    private void SecondAction()
    {
        if (showExtraMods)
        {
            showExtraMods = false;
            Refresh();
        }
        else if (showComparison)
        {
            showComparison = false;
            Refresh();
        }
        else if (lobby.HasPrivateCode || InQueue || lobby.Split.Active)
            Close();
        else
            OpenJoin();
    }

    private void ThirdAction()
    {
        if (showExtraMods)
        {
            extraModsPage++;
            Refresh();
        }
        else if (showComparison)
            GUIUtility.systemCopyBuffer = string.Join("\n", lobby.InviteDifferences());
        else if (lobby.CanContinueWithoutRivals)
            lobby.ContinueWithoutRivals();
        else if (lobby.HasPrivateCode)
        {
            lobby.CancelCode();
            Refresh();
        }
        else
            Close();
    }

    private void DiscoverAction()
    {
        if (lobby.CanCompareInvite)
            showComparison = true;
        else
            QueueAction();
        Refresh();
    }

    private void OpenJoin()
    {
        if (!IsOpenPage(page) || IsOpenPage(joinPage))
            return;

        var animation = PopupAnimation.GetValue(page);
        ClosePage(page);
        page = null;
        joinPage = OpenDialog(MenuPageIndex.PopUpTextInput);
        if (!joinPage || !joinPage.TryGetComponent<MenuPagePopUpTextInput>(out var inputPage) ||
            InputBack.GetValue(inputPage) is not MenuButton back || !back ||
            InputConfirm.GetValue(inputPage) is not MenuButton confirm || !confirm ||
            InputControl.GetValue(inputPage) is not MenuTextInput input || !input)
        {
            ClosePage(joinPage);
            ReturnFromJoin();
            return;
        }

        var dialog = joinPage;
        PopupAnimation.SetValue(dialog, animation);
        InputValue.SetValue(input, "");
        InputLimit.SetValue(input, CodeLimit);
        InputUpperOnly.SetValue(input, false);
        InputAllowEmpty.SetValue(inputPage, false);
        var submitted = new UnityEvent<string>();
        submitted.AddListener(_ =>
        {
            if (joinPage == dialog)
                ReturnFromJoin();
        });
        InputConfirmed.SetValue(inputPage, submitted);
        var cancelled = new UnityEvent();
        cancelled.AddListener(() =>
        {
            if (joinPage == dialog)
                ReturnFromJoin();
        });
        InputCancelled.SetValue(inputPage, cancelled);
        SetButton(confirm, "Join");
        paste = CloneButton(back, back.transform.parent, "Paste code", () => PasteCode(input));
        paste.transform.SetSiblingIndex(back.transform.GetSiblingIndex() + 1);
        LayoutJoinDialog(dialog, inputPage, input, back);
        CompactHighlight(dialog);
    }

    internal bool BeforeJoinConfirm(MenuPagePopUpTextInput inputPage)
    {
        // Stock confirm closes the popup before invoking its event. Validate first for both the button and Enter.
        if (!joinPage || inputPage.gameObject != joinPage.gameObject)
            return true;
        if (!IsOpenPage(joinPage) || PageInteractable.GetValue(joinPage) is not true ||
            InputControl.GetValue(inputPage) is not MenuTextInput input || !input)
            return false;
        if (lobby.TryJoinCode(InputValue.GetValue(input) as string) is not { } problem)
            return true;
        if (joinHelp)
        {
            joinHelp.text = problem;
            joinHelp.color = new Color(1f, 0.65f, 0.52f);
        }
        return false;
    }

    internal static MenuPage? OpenDialog(MenuPageIndex index)
    {
        if (!MenuManager.instance || !MenuHolder.instance)
            return null;
        var manager = MenuManager.instance;
        return IsOpenPage(CurrentPage.GetValue(manager) as MenuPage) ? manager.PageOpenOnTop(index) : manager.PageOpen(index, false);
    }

    internal static bool ReadOptions(MenuPage? page, out MenuButton first, out MenuButton second, out TextMeshProUGUI body)
    {
        first = second = null!;
        body = null!;
        if (!page || !page.TryGetComponent<MenuPageTwoOptions>(out var options) ||
            First.GetValue(options) is not MenuButton left || !left ||
            Second.GetValue(options) is not MenuButton right || !right ||
            Body.GetValue(options) is not TextMeshProUGUI content || !content)
            return false;
        OptionTwo.SetValue(options, null); // Stock Back closes the page without invoking a replaced choice.
        first = left;
        second = right;
        body = content;
        return true;
    }

    internal static TextMeshProUGUI? SetTitle(MenuPage page, string title)
    {
        HeaderName.SetValue(page, title);
        if (Header.GetValue(page) is not TextMeshProUGUI label || !label)
            return null;
        label.text = title;
        return label;
    }

    internal static void LayoutOptions(MenuPage page, TextMeshProUGUI body, RectTransform actions,
        float width, float height = 224f, float bodyY = 5f, float bodyHeight = 100f)
    {
        if (page.transform.Find("Panel") is RectTransform panel && panel)
            CentreRow(panel, 0f, width, height);
        if (Header.GetValue(page) is TextMeshProUGUI title && title)
            CentreRow(title.rectTransform, height * 0.5f - 33f, width - 48f, 40f);
        if (body)
        {
            CentreRow(body.rectTransform, bodyY, width - 52f, bodyHeight);
            body.fontSizeMax = body.fontSize;
            body.fontSizeMin = Mathf.Min(11f, body.fontSizeMax);
            body.enableAutoSizing = true;
        }
        CentreRow(actions, 28f - height * 0.5f, width - 32f, 34f);
    }

    private void ReturnFromJoin()
    {
        joinPage = null;
        paste = null;
        joinHelp = null;
        Open();
    }

    private void LayoutJoinDialog(MenuPage native, MenuPagePopUpTextInput inputPage, MenuTextInput input, MenuButton back)
    {
        var title = SetTitle(native, "Join Rivals");
        if (native.transform.Find("Panel") is RectTransform panel && panel)
            CentreRow(panel, 0f, 370f, JoinPanelHeight);
        CentreRow((RectTransform)input.transform, JoinFieldY, 320f, JoinFieldHeight);
        CentreRow((RectTransform)back.transform.parent, ActionsY, 300f, ActionsHeight);

        if (!title)
            return;
        title!.rectTransform.SetParent(native.transform, false);
        CentreRow(title.rectTransform, TitleY, 320f, TitleHeight);
        var help = InputBody.GetValue(inputPage) as TextMeshProUGUI;
        // The stock text popup can share its title and body label. The helper needs its own row.
        if (!help || help == title || help.transform.IsChildOf(input.transform))
            help = UnityEngine.Object.Instantiate(title, native.transform, false);
        help.rectTransform.SetParent(native.transform, false);
        CentreRow(help.rectTransform, JoinHelpY, 320f, JoinHelpHeight);
        help.text = "Paste the code your friend shared.";
        help.enableAutoSizing = true;
        help.fontSizeMin = 10f;
        help.fontSizeMax = 12f;
        help.alignment = TextAlignmentOptions.Center;
        help.raycastTarget = false;
        joinHelp = help;
    }

    internal static void CentreRow(RectTransform row, float y, float width, float height)
    {
        row.anchorMin = row.anchorMax = row.pivot = new Vector2(0.5f, 0.5f);
        row.anchoredPosition = new Vector2(0f, y);
        row.sizeDelta = new Vector2(width, height);
    }

    internal static void CompactHighlight(MenuPage native)
    {
        // The stock box still tracks the original hit areas. Scale only its decorative image.
        if (native.GetComponentInChildren<MenuSelectionBox>(true) is { } box && box &&
            box.GetComponentInChildren<RawImage>(true) is { } image && image)
            image.rectTransform.localScale = Vector3.Scale(image.rectTransform.localScale, new Vector3(HighlightWidth, HighlightHeight, 1f));
    }

    internal void WireJoinNavigation(MenuPagePopUpTextInput inputPage)
    {
        if (!joinPage || inputPage.gameObject != joinPage.gameObject || !paste ||
            InputBack.GetValue(inputPage) is not MenuButton back || InputConfirm.GetValue(inputPage) is not MenuButton confirm ||
            InputControl.GetValue(inputPage) is not MenuTextInput field)
            return;
        var input = InputSelectable.GetValue(field) as MenuSelectableElement;
        var middle = ButtonSelectable.GetValue(paste) as MenuSelectableElement;
        var left = ButtonSelectable.GetValue(back) as MenuSelectableElement;
        var right = ButtonSelectable.GetValue(confirm) as MenuSelectableElement;
        if (!input || !middle || !left || !right)
            return;
        Connect(left, input, null, middle);
        Connect(middle, input, left, right);
        Connect(right, input, middle, null);
        input.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnDown = right };

        static void Connect(Selectable button, Selectable above, Selectable? left, Selectable? right) =>
            button.navigation = new Navigation { mode = Navigation.Mode.Explicit, selectOnUp = above, selectOnLeft = left, selectOnRight = right };
    }

    private static void PasteCode(MenuTextInput input)
    {
        var clipboard = GUIUtility.systemCopyBuffer.Trim();
        if (!input || clipboard.Length == 0 || clipboard.Length > CodeLimit)
            return;
        InputValue.SetValue(input, clipboard);
        RefreshInput.Invoke(input, null);
    }

    internal static MenuButton CloneOption(MenuButton template, Transform parent, string label, Action action,
        float x, float y, float width) => CloneButton(template, parent, label, action, (new Vector2(x, y), width));

    internal static MenuButton CloneButton(MenuButton template, Transform parent, string label, Action action,
        (Vector2 Location, float Width)? placement = null)
    {
        // Replace the stock UnityEvent before enabling the clone, so it never performs the source button's action.
        var staging = new GameObject("Rivals menu setup", typeof(RectTransform));
        staging.SetActive(false);
        staging.transform.SetParent(parent, false);
        var clone = UnityEngine.Object.Instantiate(template, staging.transform, false);
        clone.name = label;
        if (placement is { } option)
        {
            ButtonAutoResize.SetValue(clone, false);
            ButtonMiddleResize.SetValue(clone, false);
            ButtonMiddleAlign.SetValue(clone, false);
            ButtonRtlAdjust.SetValue(clone, false);
            var bounds = (RectTransform)clone.transform;
            CentreRow(bounds, option.Location.y, option.Width, 26f);
            bounds.anchoredPosition = option.Location;
        }
        if (clone.GetComponentInChildren<TextMeshProUGUI>(true) is { } text && text)
        {
            foreach (var binding in text.GetComponents<Behaviour>().Where(component =>
                component.GetType().Name is "LocalizationChangedEvent" or "LocalizeChangedUI"))
            {
                binding.enabled = false;
                UnityEngine.Object.Destroy(binding);
            }
            text.enableAutoSizing = true;
            if (placement.HasValue)
            {
                var rect = text.rectTransform;
                rect.SetParent(clone.transform, false);
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = Vector2.one;
                rect.pivot = new Vector2(0.5f, 0.5f);
                rect.offsetMin = new Vector2(4f, 1f);
                rect.offsetMax = new Vector2(-4f, -1f);
                rect.localScale = Vector3.one;
                text.alignment = TextAlignmentOptions.Center;
                text.margin = Vector4.zero;
                text.fontSizeMin = 10f;
                text.fontSizeMax = 15f;
                text.raycastTarget = false;
            }
        }
        BindButton(clone, action);
        SetButton(clone, label);
        if (clone.GetComponentInChildren<MenuSelectableElement>(true) is { } selectable && selectable)
            selectable.navigation = new Navigation { mode = Navigation.Mode.Automatic };
        clone.transform.SetParent(parent, false);
        UnityEngine.Object.Destroy(staging);
        return clone;
    }

    internal static void BindButton(MenuButton menuButton, Action action)
    {
        if (menuButton.TryGetComponent<MenuButtonPopUp>(out var popUp))
            ButtonPopupDisabled.SetValue(popUp, true);
        var button = menuButton.GetComponent<Button>();
        button.onClick = new Button.ButtonClickedEvent();
        button.onClick.AddListener(() => action());
    }

    internal static void SetButton(MenuButton? button, string? label)
    {
        if (!button)
            return;
        if (label is not null && (string?)ButtonLabel.GetValue(button) != label)
        {
            ButtonLabel.SetValue(button, label);
            if (button.GetComponentInChildren<TextMeshProUGUI>(true) is { } text && text)
                text.text = label;
        }
        if (button.gameObject.activeSelf != (label is not null))
            button.gameObject.SetActive(label is not null);
    }

    private void SetBody(string text, bool includePopulation = true)
    {
        if (includePopulation && lobby.PopulationStatus is { } population)
            text = $"{text}\n\n{population}";
        if (body && body.text != text)
            body.text = text;
    }

    internal static bool IsOpenPage(MenuPage? native) => native && PageState.GetValue(native) is not
        (MenuPage.PageState.Closing or MenuPage.PageState.Closed);

    internal static void ClosePage(MenuPage? native)
    {
        if (!IsOpenPage(native) || !MenuManager.instance)
            return;
        MenuManager.instance.PageReactivatePageUnderThisPage(native!);
        native!.PageStateSet(MenuPage.PageState.Closing);
    }

    public void Close()
    {
        groups?.Close();
        ClosePage(joinPage);
        ClosePage(page);
        joinPage = null;
        paste = null;
        joinHelp = null;
        page = null;
        showComparison = false;
        showExtraMods = false;
    }

    private void RemoveLobbyEntry()
    {
        groups?.DetachLobby();
        if (lobbySection)
            UnityEngine.Object.Destroy(lobbySection.gameObject);
        lobbySection = null;
        stockLobby = null;
        queueEntry = null;
        viewModsEntry = null;
        splitEntry = recruitEntry = null;
        lobbyStatus = null;
    }

    public void Dispose()
    {
        Close();
        RemoveLobbyEntry();
    }

    private static FieldInfo Field<T>(string name) => AccessTools.DeclaredField(typeof(T), name);
}
