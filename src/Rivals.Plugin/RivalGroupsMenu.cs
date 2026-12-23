using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Rivals.Plugin;

internal sealed class RivalGroupsMenu(SplitRivalLobby split)
{
    private MenuPage? page;
    private TextMeshProUGUI? status;
    private CrewColumns? popup;
    private CrewColumns? inline;
    private RectTransform? playerList;
    private bool playerListWasVisible;

    private sealed class CrewColumns(RectTransform root, TextMeshProUGUI[] names, MenuButton[] choices)
    {
        public RectTransform Root { get; } = root;
        public TextMeshProUGUI[] Names { get; } = names;
        public MenuButton[] Choices { get; } = choices;
    }

    internal bool IsOpen => RivalsLobbyMenu.IsOpenPage(page);

    internal void Open()
    {
        if (IsOpen || !split.Active)
            return;
        page = RivalsLobbyMenu.OpenDialog(MenuPageIndex.PopUpTwoOptions);
        if (!RivalsLobbyMenu.ReadOptions(page, out var first, out var back, out var content))
        {
            Close();
            return;
        }
        status = content;
        var template = RivalsLobbyMenu.SetTitle(page!, "Rival Groups") ?? content;
        RivalsLobbyMenu.LayoutOptions(page!, content, (RectTransform)back.transform.parent,
            658f, height: 328f, bodyY: -85f, bodyHeight: 32f);
        RivalsLobbyMenu.SetButton(first, null);
        RivalsLobbyMenu.BindButton(back, Close);
        RivalsLobbyMenu.SetButton(back, "Close");
        popup = Build((RectTransform)page!.transform, template, content, back, inLobby: false);
        RivalsLobbyMenu.CompactHighlight(page!);
        Refresh();
    }

    internal void AttachLobby(MenuPageLobby lobby, RectTransform stockList)
    {
        if (inline?.Root)
            return;
        var template = lobby.GetComponentsInChildren<TextMeshProUGUI>(true).FirstOrDefault(label => label.font && label.gameObject.activeSelf);
        var button = lobby.GetComponentsInChildren<MenuButton>(true).FirstOrDefault(candidate => candidate.gameObject.activeSelf);
        if (!template || !button)
            return;
        playerList = stockList;
        playerListWasVisible = stockList.gameObject.activeSelf;
        stockList.gameObject.SetActive(false);
        inline = Build((RectTransform)lobby.transform, template!, template!, button!, inLobby: true);
    }

    internal void DetachLobby()
    {
        if (inline?.Root)
            UnityEngine.Object.Destroy(inline.Root.gameObject);
        if (playerList)
            playerList!.gameObject.SetActive(playerListWasVisible);
        inline = null;
        playerList = null;
    }

    private CrewColumns Build(RectTransform pageRoot, TextMeshProUGUI heading, TextMeshProUGUI content, MenuButton button, bool inLobby)
    {
        var root = NewRect("Rival crew columns", pageRoot);
        root.anchorMin = Vector2.zero;
        root.anchorMax = Vector2.one;
        root.offsetMin = root.offsetMax = Vector2.zero;
        var names = new TextMeshProUGUI[Rivals.Rules.RivalCrewRoster.CrewCount];
        var choices = new MenuButton[names.Length];
        for (var crew = 0; crew < names.Length; crew++)
        {
            var index = crew;
            var column = NewRect($"Crew {crew + 1}", root);
            if (inLobby)
            {
                var left = 0.037f + 0.312f * crew;
                column.anchorMin = new Vector2(left, 0.28f);
                column.anchorMax = new Vector2(left + 0.298f, 0.70f);
                column.offsetMin = column.offsetMax = Vector2.zero;
                var background = column.gameObject.AddComponent<Image>();
                background.color = new Color(0f, 0f, 0f, 0.83f);
                background.raycastTarget = false;
            }
            else
            {
                RivalsLobbyMenu.CentreRow(column, 12f, 190f, 168f);
                column.anchoredPosition += new Vector2((crew - 1) * 203f, 0f);
            }
            Label(column, heading, $"Crew {crew + 1}", 70f, 19f, 25f);
            names[crew] = Label(column, content, "", 6f, 15f, 100f);
            choices[crew] = RivalsLobbyMenu.CloneOption(button, column, "Join crew",
                () => split.ChooseCrew(index), 0f, -66f, 152f);
        }
        return new CrewColumns(root, names, choices);
    }

    private static RectTransform NewRect(string name, Transform parent)
    {
        var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
        rect.SetParent(parent, false);
        return rect;
    }

    private static TextMeshProUGUI Label(RectTransform parent, TextMeshProUGUI style, string text, float y, float size, float height)
    {
        var label = new GameObject("Crew roster text", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
        label.rectTransform.SetParent(parent, false);
        RivalsLobbyMenu.CentreRow(label.rectTransform, y, 166f, height);
        label.font = style.font;
        label.fontSharedMaterial = style.fontSharedMaterial;
        label.color = style.color;
        label.fontSizeMin = 10f;
        label.fontSizeMax = size;
        label.enableAutoSizing = true;
        label.alignment = TextAlignmentOptions.Top;
        label.richText = false;
        label.raycastTarget = false;
        label.text = text;
        return label;
    }

    internal void Refresh()
    {
        if (!split.Active)
        {
            Close();
            DetachLobby();
            return;
        }
        if (status && status!.text != split.Status)
            status.text = split.Status;
        if (inline is { } lobbyColumns)
            UpdateColumns(lobbyColumns);
        if (IsOpen && popup is { } popupColumns)
            UpdateColumns(popupColumns);
    }

    private void UpdateColumns(CrewColumns columns)
    {
        var roster = split.Roster;
        var local = roster?.Seats.FirstOrDefault(seat => seat.Steam == split.LocalSteam);
        for (var crew = 0; crew < columns.Names.Length; crew++)
        {
            var members = roster?.Seats.Where(seat => seat.Crew == crew).ToArray() ?? [];
            var text = string.Join("\n", members.Select(seat => split.DisplayName(seat.Steam)));
            if (columns.Names[crew].text != text)
                columns.Names[crew].text = text;
            RivalsLobbyMenu.SetButton(columns.Choices[crew], split.Routing || (local is { Steam: > 0 } self && self.Crew == crew) ? null :
                split.Recruiting ? "Join crew" : !split.LocalIsCaptain && members.Length > 0 ? "Request swap" : null);
        }
    }

    internal void Close()
    {
        RivalsLobbyMenu.ClosePage(page);
        page = null;
        status = null;
        popup = null;
    }
}
