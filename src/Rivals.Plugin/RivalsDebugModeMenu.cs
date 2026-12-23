using System.Reflection;
using HarmonyLib;
using Rivals.Rules;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Rivals.Plugin;

internal sealed class RivalsDebugModeMenu(Action<RivalsTestMode> select) : IDisposable
{
    private static readonly FieldInfo Customize = AccessTools.DeclaredField(typeof(MenuPageMain), "customizeButton");
    private static readonly FieldInfo Quit = AccessTools.DeclaredField(typeof(MenuPageEsc), "quitButton");
    private MenuButton? mainEntry;
    private MenuButton? pauseEntry;
    private MenuPage? page;
    private TextMeshProUGUI? body;
    private Scene scene;
    private string status = "";

    internal void Refresh(bool available, string message)
    {
        var activeScene = SceneManager.GetActiveScene();
        if (!available || scene != activeScene)
            Dispose();
        scene = activeScene;
        if (!available)
            return;

        status = message;
        if (body && body!.text != status)
            body.text = status;

        var main = MenuPageMain.instance;
        if (mainEntry && (!main || mainEntry!.GetComponentInParent<MenuPageMain>(true) != main))
            Remove(ref mainEntry);
        if (main && !mainEntry && Customize.GetValue(main) is MenuButton customize && customize &&
            customize.transform.parent.TryGetComponent<VerticalLayoutGroup>(out _))
            mainEntry = RivalsLobbyMenu.CloneButton(customize, customize.transform.parent, "Rivals debug", Open);

        var pause = MenuPageEsc.instance;
        if (pauseEntry && (!pause || pauseEntry!.GetComponentInParent<MenuPageEsc>(true) != pause))
            Remove(ref pauseEntry);
        if (pause && !pauseEntry && Quit.GetValue(pause) is MenuButton quit && quit &&
            quit.transform.parent.Find("Menu Button - Settings") is { } settings && settings.TryGetComponent<MenuButton>(out var template))
        {
            pauseEntry = RivalsLobbyMenu.CloneButton(template, quit.transform.parent, "Rivals debug", Open);
            var row = (RectTransform)pauseEntry.transform;
            var anchor = (RectTransform)quit.transform;
            row.anchoredPosition = anchor.anchoredPosition + new Vector2(0f, 28f);
            row.sizeDelta = new Vector2(anchor.sizeDelta.x, 26f);
        }
    }

    private void Open()
    {
        if (RivalsLobbyMenu.IsOpenPage(page))
            return;
        page = RivalsLobbyMenu.OpenDialog(MenuPageIndex.PopUpTwoOptions);
        if (!RivalsLobbyMenu.ReadOptions(page, out var solo, out var live, out var content))
        {
            Close();
            return;
        }
        body = content;
        body.text = status;
        RivalsLobbyMenu.SetTitle(page!, "Rivals debug");
        RivalsLobbyMenu.LayoutOptions(page!, content, (RectTransform)solo.transform.parent, 372f);
        RivalsLobbyMenu.SetButton(solo, "Solo rivals");
        RivalsLobbyMenu.SetButton(live, "Live matchmaking");
        RivalsLobbyMenu.BindButton(solo, () => Choose(RivalsTestMode.Solo));
        RivalsLobbyMenu.BindButton(live, () => Choose(RivalsTestMode.Live));
        RivalsLobbyMenu.CompactHighlight(page!);
    }

    private void Choose(RivalsTestMode mode)
    {
        Close();
        select(mode);
    }

    private void Close()
    {
        RivalsLobbyMenu.ClosePage(page);
        page = null;
        body = null;
    }

    private static void Remove(ref MenuButton? entry)
    {
        if (entry)
            UnityEngine.Object.Destroy(entry!.gameObject);
        entry = null;
    }

    public void Dispose()
    {
        Close();
        Remove(ref mainEntry);
        Remove(ref pauseEntry);
    }
}
