using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Rivals.Plugin;

internal sealed class MissionDepartureHud : MonoBehaviour
{
    private static readonly Color Signal = new(1f, 0.80f, 0.47f);
    private static readonly Color TextInk = new(1f, 0.94f, 0.81f);
    private Scene mapScene;
    private CanvasGroup opacity = null!;
    private float openedAt;
    private float lifetime;

    public static MissionDepartureHud? Show(Scene map, string heading, IReadOnlyList<string> lines, float seconds, float width = 160f)
    {
        if (SceneManager.GetActiveScene() != map || !HUDCanvas.instance)
            return null;

        var root = new GameObject("Rivals departure notice", typeof(RectTransform), typeof(CanvasGroup), typeof(Image));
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
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.one;
            rect.anchoredPosition = new Vector2(-18f, -75f);
            rect.sizeDelta = new Vector2(width, 24f + 12f * lines.Count);

            var backing = root.GetComponent<Image>();
            backing.color = new Color(0.055f, 0.042f, 0.027f, 0.95f);
            backing.raycastTarget = false;

            var rail = new GameObject("Signal", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            rail.transform.SetParent(rect, false);
            rail.rectTransform.anchorMin = Vector2.zero;
            rail.rectTransform.anchorMax = Vector2.up;
            rail.rectTransform.pivot = new Vector2(0f, 0.5f);
            rail.rectTransform.anchoredPosition = Vector2.zero;
            rail.rectTransform.sizeDelta = new Vector2(2f, 0f);
            rail.color = Signal;
            rail.raycastTarget = false;

            var stockText = HaulUI.instance ? HaulUI.instance.GetComponent<TextMeshProUGUI>() : null;
            var font = stockText && stockText!.font ? stockText.font : TMP_Settings.defaultFontAsset;
            AddText(rect, font, heading, 5f, 14f, Signal, FontStyles.Bold);
            for (var i = 0; i < lines.Count; i++)
                AddText(rect, font, lines[i], 22f + 12f * i, 10f, TextInk, FontStyles.Normal);

            root.SetActive(true);
            return panel;
        }
        catch
        {
            Destroy(root);
            throw;
        }
    }

    private static void AddText(RectTransform parent, TMP_FontAsset font, string copy, float y, float size,
        Color ink, FontStyles style)
    {
        var text = new GameObject("Notice text", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
        text.transform.SetParent(parent, false);
        var rect = text.rectTransform;
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = Vector2.one;
        rect.pivot = new Vector2(0.5f, 1f);
        rect.anchoredPosition = new Vector2(2f, -y);
        rect.sizeDelta = new Vector2(-18f, size + 4f);
        if (font)
            text.font = font;
        text.text = copy;
        text.richText = false;
        text.alignment = TextAlignmentOptions.TopLeft;
        text.fontSize = size;
        text.fontStyle = style;
        text.color = ink;
        text.raycastTarget = false;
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
