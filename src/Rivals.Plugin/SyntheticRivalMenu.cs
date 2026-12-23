using Rivals.Rules;
using TMPro;
using UnityEngine;

namespace Rivals.Plugin;

internal sealed class SyntheticRivalMenu(Func<SyntheticRivalOptions, string> apply, Action<bool> showSummary)
{
    private MenuPage? page;
    private MenuPage? stagePage;
    private TextMeshProUGUI? body;
    private MenuButton[] controls = [];
    private SyntheticRivalOptions draft;
    private bool summaryVisible;
    private string status = "";

    internal bool IsOpen => RivalsLobbyMenu.IsOpenPage(page) || RivalsLobbyMenu.IsOpenPage(stagePage);

    internal bool Open(SyntheticRivalOptions next, bool summary)
    {
        if (IsOpen)
            return true;
        page = RivalsLobbyMenu.OpenDialog(MenuPageIndex.PopUpTwoOptions);
        if (!RivalsLobbyMenu.ReadOptions(page, out var save, out var back, out var content))
        {
            Close();
            return false;
        }

        draft = next;
        summaryVisible = summary;
        status = "Changes apply to the next mission.";
        body = content;
        RivalsLobbyMenu.SetTitle(page!, "Solo rivals");
        RivalsLobbyMenu.LayoutOptions(page!, content, (RectTransform)back.transform.parent,
            520f, height: 328f, bodyY: 80f, bodyHeight: 56f);
        RivalsLobbyMenu.SetButton(save, "Apply");
        RivalsLobbyMenu.SetButton(back, "Close");
        RivalsLobbyMenu.BindButton(save, () => status = apply(draft));
        RivalsLobbyMenu.BindButton(back, Close);

        var grid = new GameObject("Solo rival settings", typeof(RectTransform));
        grid.transform.SetParent(page!.transform, false);
        RivalsLobbyMenu.CentreRow((RectTransform)grid.transform, -24f, 486f, 132f);
        Action[] actions =
        [
            OpenStages,
            () => draft = draft with { ExpandMap = !draft.ExpandMap },
            () => draft = draft with { AddLoot = !draft.AddLoot },
            () => draft = draft with { AddEnemies = !draft.AddEnemies },
            () => draft = draft with { PlaceTrucks = !draft.PlaceTrucks },
            () => draft = draft with { AddExtracts = !draft.AddExtracts },
            () => draft = draft with { KeepOwnQuota = !draft.KeepOwnQuota },
            () => { summaryVisible = !summaryVisible; showSummary(summaryVisible); }
        ];
        controls = new MenuButton[actions.Length];
        for (var i = 0; i < controls.Length; i++)
        {
            var button = RivalsLobbyMenu.CloneButton(back, grid.transform, "Rivals setting", actions[i]);
            var rect = (RectTransform)button.transform;
            RivalsLobbyMenu.CentreRow(rect, 48f - i / 2 * 32f, 228f, 28f);
            rect.anchoredPosition += new Vector2(i % 2 == 0 ? -121f : 121f, 0f);
            controls[i] = button;
        }
        RivalsLobbyMenu.CompactHighlight(page);
        Refresh("");
        return true;
    }

    internal void Refresh(string missionStatus)
    {
        if (!RivalsLobbyMenu.IsOpenPage(page) || !body)
            return;
        var copy = missionStatus.Length == 0 ? status : $"{status}\n{missionStatus}";
        if (body!.text != copy)
            body.text = copy;
        RivalsLobbyMenu.SetButton(controls[0], $"Rival stages  {string.Join(", ", draft.Stages)}");
        RivalsLobbyMenu.SetButton(controls[1], Toggle("Expand map", draft.ExpandMap));
        RivalsLobbyMenu.SetButton(controls[2], Toggle("Add loot", draft.AddLoot));
        RivalsLobbyMenu.SetButton(controls[3], Toggle("Add enemies", draft.AddEnemies));
        RivalsLobbyMenu.SetButton(controls[4], Toggle("Place rival trucks", draft.PlaceTrucks));
        RivalsLobbyMenu.SetButton(controls[5], Toggle("Add rival extractors", draft.AddExtracts));
        RivalsLobbyMenu.SetButton(controls[6], Toggle("Keep solo quota", draft.KeepOwnQuota));
        RivalsLobbyMenu.SetButton(controls[7], Toggle("Mission summary", summaryVisible));
    }

    private void OpenStages()
    {
        if (!MenuManager.instance || RivalsLobbyMenu.IsOpenPage(stagePage))
            return;
        MenuManager.instance.PagePopUpTextInput("Rival stages", null, Color.white,
            "Enter one or two positive stage numbers, separated by a comma.", null,
            string.Join(", ", draft.Stages), "Done", null, false, 22, false, SetStages, null);
        // A popup added on top is registered before the manager switches its current page.
        if (MenuPagePopUpTextInput.instance is { } input && input)
            stagePage = input.GetComponent<MenuPage>();
    }

    private void SetStages(string text)
    {
        if (SyntheticRivalStages.Parse(text) is not { } stages)
        {
            status = "Enter one or two positive stage numbers.";
            return;
        }
        draft = draft with { FirstStage = stages[0], SecondStage = stages.Length == 2 ? stages[1] : null };
        status = "Apply to use these stages in the next mission.";
    }

    private static string Toggle(string label, bool enabled) => $"{label}  {(enabled ? "On" : "Off")}";

    internal void Close()
    {
        RivalsLobbyMenu.ClosePage(stagePage);
        RivalsLobbyMenu.ClosePage(page);
        stagePage = page = null;
        body = null;
        controls = [];
    }
}
