using System.Reflection;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace Rivals.Plugin;

internal sealed class CrewSurrenderMenu(Action toggleVote)
{
    internal readonly struct State(int yes, int members, int needed, bool voted, int? millisecondsRemaining)
    {
        public int Yes { get; } = yes;
        public int Members { get; } = members;
        public int Needed { get; } = needed;
        public bool Voted { get; } = voted;
        public int? MillisecondsRemaining { get; } = millisecondsRemaining;
    }

    private static readonly FieldInfo Quit = AccessTools.DeclaredField(typeof(MenuPageEsc), "quitButton");
    private static readonly FieldInfo Header = AccessTools.DeclaredField(typeof(MenuPage), "menuHeader");
    private static readonly FieldInfo HeaderName = AccessTools.DeclaredField(typeof(MenuPage), "menuHeaderName");
    private static readonly FieldInfo First = AccessTools.DeclaredField(typeof(MenuPageTwoOptions), "option1Button");
    private static readonly FieldInfo Second = AccessTools.DeclaredField(typeof(MenuPageTwoOptions), "option2Button");
    private static readonly FieldInfo Body = AccessTools.DeclaredField(typeof(MenuPageTwoOptions), "bodyTextMesh");
    private static readonly FieldInfo Back = AccessTools.DeclaredField(typeof(MenuPageTwoOptions), "option2Event");
    private MenuButton? entry;
    private MenuPage? dialog;
    private MenuButton? voteButton;
    private TextMeshProUGUI? body;
    private State? current;

    public void Draw(State? state, KeyCode hotkey = KeyCode.None)
    {
        current = state;
        if (state is null)
        {
            Close();
            if (entry)
                UnityEngine.Object.Destroy(entry.gameObject);
            entry = null;
            return;
        }
        AttachEscapeEntry();
        if (RivalsHotkeys.Released(hotkey) is { } key)
        {
            if (RivalsLobbyMenu.IsOpenPage(dialog))
                Close();
            else
                Open();
            key.Use();
        }
        Refresh();
    }

    private void AttachEscapeEntry()
    {
        var page = MenuPageEsc.instance;
        if (!page || entry || Quit.GetValue(page) is not MenuButton quit || !quit ||
            quit.transform.parent.Find("Menu Button - Settings") is not { } settings || !settings ||
            !settings.TryGetComponent<MenuButton>(out var template))
            return;
        entry = RivalsLobbyMenu.CloneButton(template, quit.transform.parent, "Vote surrender", Open);
        var anchor = (RectTransform)quit.transform;
        var row = (RectTransform)entry.transform;
        // The stock menu leaves a 56-unit gap above Quit. The shorter row fits within it.
        row.anchoredPosition = anchor.anchoredPosition + new Vector2(0f, 28f);
        row.sizeDelta = new Vector2(anchor.sizeDelta.x, 26f);
    }

    private void Open()
    {
        if (current is null || RivalsLobbyMenu.IsOpenPage(dialog))
            return;
        dialog = RivalsLobbyMenu.OpenDialog(MenuPageIndex.PopUpTwoOptions);
        if (!dialog || !dialog.TryGetComponent<MenuPageTwoOptions>(out var options) ||
            First.GetValue(options) is not MenuButton vote || !vote || Second.GetValue(options) is not MenuButton back || !back ||
            Body.GetValue(options) is not TextMeshProUGUI content || !content)
        {
            Close();
            return;
        }
        HeaderName.SetValue(dialog, "Crew surrender");
        if (Header.GetValue(dialog) is TextMeshProUGUI title && title)
            title.text = "Crew surrender";
        Back.SetValue(options, null);
        voteButton = vote;
        body = content;
        RivalsLobbyMenu.BindButton(vote, toggleVote);
        RivalsLobbyMenu.BindButton(back, Close);
        RivalsLobbyMenu.SetButton(back, "Back");
        RivalsLobbyMenu.CompactHighlight(dialog);
        Refresh();
    }

    private void Refresh()
    {
        if (current is not { } state || !RivalsLobbyMenu.IsOpenPage(dialog))
            return;
        RivalsLobbyMenu.SetButton(voteButton, state.Voted ? "Retract vote" : "Vote surrender");
        var time = state.MillisecondsRemaining is { } left
            ? $"{Math.Ceiling(left / 1000d):0}s remaining" : "30s countdown starts at 50%";
        var text = $"Your crew can wait for rescue.\n{state.Yes}/{state.Members} votes · {state.Needed} needed\n{time}";
        if (body && body.text != text)
            body.text = text;
    }

    private void Close()
    {
        RivalsLobbyMenu.ClosePage(dialog);
        dialog = null;
        voteButton = null;
        body = null;
    }
}
