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
    private static readonly PropertyInfo PageInteractable = AccessTools.DeclaredProperty(typeof(MenuPage), "isInteractable");
    private static readonly PropertyInfo ButtonSelectable = AccessTools.DeclaredProperty(typeof(MenuButton), "menuSelectableElement");
    private static readonly PropertyInfo InputSelectable = AccessTools.DeclaredProperty(typeof(MenuTextInput), "menuSelectableElement");
    private static readonly MethodInfo RefreshInput = AccessTools.DeclaredMethod(typeof(MenuTextInput), "InputTextSet");
    private MenuButton? lobbyEntry;
    private MenuPage? page;
    private MenuPage? joinPage;
    private MenuButton? first;
    private MenuButton? second;
    private MenuButton? third;
    private MenuButton? discover;
    private MenuButton? paste;
    private TextMeshProUGUI? body;
    private TextMeshProUGUI? joinHelp;
    private bool showSearchConsent;
    private bool showComparison;

    public bool IsOpen => IsOpenPage(page) || IsOpenPage(joinPage);
    internal bool ShowsPopulation => IsOpenPage(page);

    public void AttachLobbyEntry(MenuPageLobby? stock)
    {
        var eligible = stock && PhotonNetwork.CurrentRoom is { IsOffline: false, IsVisible: false };
        if (lobbyEntry && (!eligible || lobbyEntry.GetComponentInParent<MenuPageLobby>() != stock))
            RemoveLobbyEntry();
        if (!eligible || lobbyEntry || LobbyInvite.GetValue(stock) is not MenuButton invite || !invite ||
            invite.transform.parent?.parent?.Find("CenterGroup") is not { } column || !column ||
            !column.TryGetComponent<VerticalLayoutGroup>(out _) ||
            column.GetComponentInChildren<MenuButton>(true) is not { } template || !template)
            return;

        // The centre column has one stock button. The neighbouring columns already have two rows.
        lobbyEntry = CloneButton(template, column, "Rivals multiplayer", Open);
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
        SetTitle(page!, "Rivals multiplayer");
        LayoutOptions(page!, body, (RectTransform)second.transform.parent, 490f);
        BindButton(first, FirstAction);
        BindButton(second, SecondAction);
        third = CloneButton(second, second.transform.parent, "Back", ThirdAction);
        var row = (RectTransform)second.transform.parent;
        discover = CloneButton(second, row, "Find rivals", DiscoverAction);
        discover.transform.SetSiblingIndex(third.transform.GetSiblingIndex());
        CompactHighlight(page!);
        Refresh();
    }

    public void Refresh()
    {
        if (!IsOpenPage(page))
            return;
        showComparison &= lobby.CanCompareInvite;
        SetButton(discover, showComparison || lobby.Searching || lobby.RunSearchActive ? null :
            lobby.CanCompareInvite ? "Compare mods" : lobby.HasCode ? null :
            !showSearchConsent && (lobby.RivalPoolEnabled || lobby.FriendSearchEnabled || lobby.LocalSearchEnabled) ? "Find rivals" :
            showSearchConsent && lobby.RivalPoolEnabled && lobby.FriendSearchEnabled && lobby.LocalSearchEnabled ? "This PC" : null);
        if (showComparison)
        {
            var differences = lobby.InviteDifferences();
            SetButton(first, lobby.SharingInviteMods ? "Stop sharing" : "Share mod list");
            SetButton(second, "Back");
            SetButton(third, differences.Length > 0 ? "Copy details" : null);
            SetBody(differences.Length == 0 ? lobby.InviteComparisonStatus :
                string.Join("\n", differences.Take(4)) + (differences.Length > 4 ? "\nCopy details for the full list." : ""));
        }
        else if (lobby.Searching)
        {
            SetButton(first, lobby.RunSearchActive ? "Stop run search" : lobby.CanStopSearch ? "Stop searching" : null);
            SetButton(second, "Close");
            SetButton(third, null);
            SetBody(lobby.RunSearchActive ? $"Run matchmaking is on.\n{lobby.Message}" : lobby.Message);
        }
        else if (lobby.RunSearchActive)
        {
            SetButton(first, "Stop run search");
            SetButton(second, "Close");
            SetButton(third, null);
            SetBody("Run matchmaking is on. Search resumes in eligible truck staging.");
        }
        else if (showSearchConsent)
        {
            SetButton(first, lobby.RivalPoolEnabled ? "Public rivals" : "Start search");
            SetButton(second, "Back");
            SetButton(third, lobby.RivalPoolEnabled && lobby.FriendSearchEnabled ? "Steam friends"
                : (lobby.RivalPoolEnabled || lobby.FriendSearchEnabled) && lobby.LocalSearchEnabled ? "This PC" : null);
            SetBody(lobby.RivalPoolEnabled
                ? "Search at each truck stop for the rest of your run. Public rivals shares your Steam ID with the pool. Your lobby stays private. PvP and stolen loot can end your run."
                : lobby.FriendSearchEnabled
                ? "Steam friends playing R.E.P.O. can see that you're searching. Two private solo crews can share the next mission. PvP and stolen loot can end your run."
                : "This Windows account only. Two private solo crews can share the next mission. PvP and stolen loot can end your run.");
        }
        else if (lobby.HasCode)
        {
            var code = lobby.HostedCode;
            SetButton(first, code is not null ? "Copy code" : lobby.CanCancelCode ? "Cancel code" : null);
            SetButton(second, "Close");
            SetButton(third, code is not null && lobby.CanCancelCode ? "Cancel code" : null);
            var status = lobby.InviteMismatch ?? lobby.Message;
            SetBody(code is not null ? $"Share this code with the other crew.\n{code}\n\n{status}" : status);
        }
        else
        {
            SetButton(first, "Host a code");
            SetButton(second, "Join a code");
            SetButton(third, "Back");
            var help = "Host generates a shareable code. Join uses your friend's code.\nBoth crews need separate private R.E.P.O. lobbies to pair.";
            SetBody(string.IsNullOrEmpty(lobby.Message) ? help : lobby.Message);
        }
    }

    private void FirstAction()
    {
        if (showComparison)
            lobby.ToggleInviteMods();
        else if (lobby.Searching || lobby.RunSearchActive)
            lobby.StopSearch();
        else if (showSearchConsent)
        {
            showSearchConsent = false;
            if (lobby.RivalPoolEnabled)
                lobby.BeginRivalPoolSearch();
            else if (lobby.FriendSearchEnabled)
                lobby.BeginFriendSearch();
            else
                lobby.BeginLocalSearch();
        }
        else if (!lobby.HasCode)
            lobby.HostCode();
        else if (lobby.HostedCode is not null)
            lobby.CopyCode();
        else
            lobby.CancelCode();
        Refresh();
    }

    private void SecondAction()
    {
        if (showComparison)
        {
            showComparison = false;
            Refresh();
        }
        else if (lobby.HasCode || lobby.Searching || lobby.RunSearchActive)
            Close();
        else if (showSearchConsent)
        {
            showSearchConsent = false;
            Refresh();
        }
        else
            OpenJoin();
    }

    private void ThirdAction()
    {
        if (showComparison)
            GUIUtility.systemCopyBuffer = string.Join("\n", lobby.InviteDifferences());
        else if (showSearchConsent)
        {
            showSearchConsent = false;
            if (lobby.RivalPoolEnabled && lobby.FriendSearchEnabled)
                lobby.BeginFriendSearch();
            else if (lobby.LocalSearchEnabled)
                lobby.BeginLocalSearch();
            Refresh();
        }
        else if (lobby.HasCode)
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
        else if (showSearchConsent)
        {
            showSearchConsent = false;
            lobby.BeginLocalSearch();
        }
        else
            showSearchConsent = true;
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

    internal static MenuButton CloneButton(MenuButton template, Transform parent, string label, Action action)
    {
        // Replace the stock UnityEvent before enabling the clone, so it never performs the source button's action.
        var staging = new GameObject("Rivals menu setup", typeof(RectTransform));
        staging.SetActive(false);
        staging.transform.SetParent(parent, false);
        var clone = UnityEngine.Object.Instantiate(template, staging.transform, false);
        clone.name = label;
        if (clone.GetComponentInChildren<TextMeshProUGUI>(true) is { } text && text)
        {
            foreach (var binding in text.GetComponents<Behaviour>().Where(component =>
                component.GetType().Name is "LocalizationChangedEvent" or "LocalizeChangedUI"))
            {
                binding.enabled = false;
                UnityEngine.Object.Destroy(binding);
            }
            text.enableAutoSizing = true;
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

    private void SetBody(string text)
    {
        if (lobby.PopulationStatus is { } population)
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
        ClosePage(joinPage);
        ClosePage(page);
        joinPage = null;
        paste = null;
        joinHelp = null;
        page = null;
        showSearchConsent = false;
        showComparison = false;
    }

    private void RemoveLobbyEntry()
    {
        if (lobbyEntry)
            UnityEngine.Object.Destroy(lobbyEntry.gameObject);
        lobbyEntry = null;
    }

    public void Dispose()
    {
        Close();
        RemoveLobbyEntry();
    }

    private static FieldInfo Field<T>(string name) => AccessTools.DeclaredField(typeof(T), name);
}
