using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Rivals.Plugin;

internal sealed class MissionDepartureHud : MonoBehaviour
{
    private Scene mapScene;
    private CanvasGroup opacity = null!;
    private float openedAt;
    private float lifetime;
    private TextMeshProUGUI[] details = [];

    public static MissionDepartureHud? Show(Scene map, string heading, IReadOnlyList<string> lines, float seconds,
        float width = 160f, bool topLeft = false, float top = 75f)
    {
        if (SceneManager.GetActiveScene() != map || !HUDCanvas.instance)
            return null;

        var root = new GameObject("Rivals notice", typeof(RectTransform), typeof(CanvasGroup), typeof(Image));
        root.SetActive(false);
        try
        {
            var panel = root.AddComponent<MissionDepartureHud>();
            panel.mapScene = map;
            panel.openedAt = Time.unscaledTime;
            panel.lifetime = seconds;
            panel.opacity = root.GetComponent<CanvasGroup>();
            panel.opacity.interactable = panel.opacity.blocksRaycasts = false;
            panel.opacity.alpha = 0f;

            var rect = (RectTransform)root.transform;
            rect.SetParent(HUDCanvas.instance.transform, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = topLeft ? Vector2.up : Vector2.one;
            rect.anchoredPosition = new Vector2(topLeft ? 18f : -18f, -top);
            rect.sizeDelta = new Vector2(width, 25f + 13f * lines.Count);

            var backing = root.GetComponent<Image>();
            backing.color = new Color(0f, 0f, 0f, 0.74f);
            backing.raycastTarget = false;

            var stockText = HaulUI.instance ? HaulUI.instance.GetComponentInChildren<TextMeshProUGUI>(true) : null;
            AddText(rect, stockText, heading, 5f, 14f, FontStyles.Bold);
            panel.details = new TextMeshProUGUI[lines.Count];
            for (var i = 0; i < lines.Count; i++)
                panel.details[i] = AddText(rect, stockText, lines[i], 22f + 13f * i, 11f, FontStyles.Normal);

            root.SetActive(true);
            return panel;
        }
        catch
        {
            Destroy(root);
            throw;
        }
    }

    private static TextMeshProUGUI AddText(RectTransform parent, TextMeshProUGUI? template, string copy, float y, float size, FontStyles style)
    {
        var text = new GameObject("Notice text", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
        text.transform.SetParent(parent, false);
        var rect = text.rectTransform;
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = Vector2.one;
        rect.pivot = new Vector2(0.5f, 1f);
        rect.anchoredPosition = new Vector2(0f, -y);
        rect.sizeDelta = new Vector2(-18f, size + 4f);
        if (template && template!.font)
        {
            text.font = template.font;
            text.fontSharedMaterial = template.fontSharedMaterial;
        }
        else
            text.font = TMP_Settings.defaultFontAsset;
        text.text = copy;
        text.richText = false;
        text.alignment = TextAlignmentOptions.TopLeft;
        text.fontSizeMin = 8f;
        text.fontSizeMax = size;
        text.enableAutoSizing = true;
        text.overflowMode = TextOverflowModes.Ellipsis;
        text.fontStyle = style;
        text.color = Color.white;
        text.raycastTarget = false;
        return text;
    }

    internal void SetLine(int index, string text)
    {
        if (details[index].text != text)
            details[index].text = text;
    }

    private void LateUpdate()
    {
        var age = Time.unscaledTime - openedAt;
        if (SceneManager.GetActiveScene() != mapScene || age >= lifetime)
        {
            Dismiss();
            return;
        }
        opacity.alpha = Mathf.Min(Mathf.Clamp01(age / 0.16f), Mathf.Clamp01((lifetime - age) / 0.35f));
    }

    public void Dismiss()
    {
        gameObject.SetActive(false);
        Destroy(gameObject);
    }
}
