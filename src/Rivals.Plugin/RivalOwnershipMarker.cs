using Rivals.Rules;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Rivals.Plugin;

internal sealed class RivalOwnershipMarker : MonoBehaviour
{
    private const int OcclusionLayers = Physics.DefaultRaycastLayers & ~(1 << StockCrewTruckGeometry.NavMeshProxyLayer);
    private static readonly Color Ink = new(1f, 0.76f, 0.46f);
    private TextMeshPro dot = null!;
    private CanvasGroup? warning;
    private Image? upperRail;
    private Image? lowerRail;
    private Vector3 entryFacing;
    private Transform? extractorScreen;
    private bool isTruck;

    public static RivalOwnershipMarker ForTruck(Transform parent, Vector3 portal, Vector3 towardsMap)
    {
        var marker = Create(parent, portal + towardsMap * RivalMarkerVisibility.TruckDoorOffset + Vector3.up * 1.6f,
            "Rival truck", TMP_Settings.defaultFontAsset);
        marker.AddWarning(portal + towardsMap * 0.45f + Vector3.up * 2.2f, towardsMap, truck: true);
        return marker;
    }

    public static void ForExtractor(Transform parent, Vector3 approach, Vector3 facing, Transform screen, TMP_FontAsset font)
    {
        var position = approach + Vector3.up * 1.55f;
        var marker = Create(parent, position, "Rival extractor", font);
        marker.extractorScreen = screen;
        marker.AddWarning(position, facing, truck: false);
    }

    private static RivalOwnershipMarker Create(Transform parent, Vector3 position, string caption, TMP_FontAsset font)
    {
        var root = new GameObject(caption + " marker");
        root.transform.SetParent(parent, worldPositionStays: false);
        root.transform.position = position;
        var marker = root.AddComponent<RivalOwnershipMarker>();
        marker.dot = marker.AddText("Dot", "\u2022", font, 1.75f);
        return marker;
    }

    private void AddWarning(Vector3 position, Vector3 facing, bool truck)
    {
        isTruck = truck;
        entryFacing = facing;
        var panel = new GameObject("Rival ownership banner", typeof(RectTransform), typeof(Canvas), typeof(CanvasGroup));
        panel.transform.SetParent(transform, false);
        panel.transform.SetPositionAndRotation(position, Quaternion.LookRotation(-facing, Vector3.up));
        panel.transform.localScale = Vector3.one * (truck ? 0.0054f : 0.0032f);
        ((RectTransform)panel.transform).sizeDelta = new Vector2(820f, 190f);
        panel.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
        warning = panel.GetComponent<CanvasGroup>();
        warning.alpha = 0f;
        warning.interactable = warning.blocksRaycasts = false;

        AddPanel("Backing", 0f, 820f, 190f).color = new Color(0.045f, 0.031f, 0.02f, 0.95f);
        upperRail = AddPanel("Upper rail", 88f, 820f, 14f);
        lowerRail = AddPanel("Lower rail", -88f, 820f, 14f);
        AddWarningText("Instruction", truck ? "DO NOT ENTER" : "RIVAL EXTRACTOR", 17f, truck ? 77f : 65f,
            truck ? Color.white : new Color(1f, 0.87f, 0.3f));
        AddWarningText("Ownership", truck ? "RIVAL TRUCK" : "CAUTION", -52f, 33f, Ink);
        if (!truck)
        {
            for (var x = -360f; x <= 360f; x += 90f)
            {
                foreach (var y in new[] { -88f, 88f })
                {
                    var stripe = AddPanel("Caution stripe", y, 12f, 15f);
                    stripe.rectTransform.anchoredPosition += Vector2.right * x;
                    stripe.rectTransform.localRotation = Quaternion.Euler(0f, 0f, 32f);
                    stripe.color = new Color(0.045f, 0.031f, 0.02f);
                }
            }
        }

        Image AddPanel(string name, float y, float width, float height)
        {
            var graphic = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image)).GetComponent<Image>();
            graphic.transform.SetParent(panel.transform, false);
            graphic.rectTransform.sizeDelta = new Vector2(width, height);
            graphic.rectTransform.anchoredPosition = new Vector2(0f, y);
            graphic.raycastTarget = false;
            return graphic;
        }

        void AddWarningText(string name, string copy, float y, float size, Color color)
        {
            var box = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
            box.transform.SetParent(panel.transform, false);
            var text = box.GetComponent<TextMeshProUGUI>();
            text.rectTransform.sizeDelta = new Vector2(790f, size + 4f);
            text.rectTransform.anchoredPosition = new Vector2(0f, y);
            text.alignment = TextAlignmentOptions.Center;
            text.fontSize = size;
            text.fontStyle = FontStyles.Bold;
            text.color = color;
            text.text = copy;
            text.raycastTarget = false;
        }
    }

    private TextMeshPro AddText(string name, string content, TMP_FontAsset font, float fontSize)
    {
        var display = new GameObject(name, typeof(RectTransform));
        display.transform.SetParent(transform, worldPositionStays: false);
        var text = display.AddComponent<TextMeshPro>();
        if (font)
            text.font = font;
        text.rectTransform.sizeDelta = new Vector2(18f, 3f);
        text.rectTransform.localScale = Vector3.one * 0.15f;
        text.alignment = TextAlignmentOptions.Center;
        text.fontSize = fontSize;
        text.color = Ink;
        text.text = content;
        text.enabled = false;
        return text;
    }

    private void LateUpdate()
    {
        var camera = Camera.main;
        if (!camera)
        {
            Hide();
            return;
        }

        var view = camera.transform;
        var anchor = transform.position;
        var (dotOpacity, labelOpacity) = RivalMarkerVisibility.At(Vector3.Distance(anchor, view.position), clearView: true);
        if (!isTruck)
        {
            var clear = (dotOpacity > 0f || labelOpacity > 0f) && CanSee(view, anchor);
            if (!clear && extractorScreen)
            {
                anchor = extractorScreen.position - extractorScreen.forward * 0.4f;
                (dotOpacity, labelOpacity) = RivalMarkerVisibility.At(Vector3.Distance(anchor, view.position), clearView: true);
                clear = (dotOpacity > 0f || labelOpacity > 0f) && CanSee(view, anchor);
            }
            if (!clear)
            {
                Hide();
                return;
            }
        }
        if (dotOpacity == 0f && labelOpacity == 0f)
        {
            Hide();
            return;
        }

        dot.transform.SetPositionAndRotation(anchor, view.rotation);
        dot.alpha = dotOpacity > 0f && (!isTruck || CanSee(view, anchor)) ? dotOpacity : 0f;
        dot.enabled = dot.alpha > 0f;
        dot.transform.localScale = Vector3.one * Mathf.Lerp(0.15f, 0.24f, labelOpacity);
        if (warning && upperRail && lowerRail)
        {
            if (isTruck)
            {
                var toViewer = view.position - warning.transform.position;
                warning.alpha = labelOpacity > 0f && Vector3.Dot(toViewer, entryFacing) > 0f && CanSee(view, warning.transform.position)
                    ? labelOpacity : 0f;
            }
            else
            {
                warning.alpha = labelOpacity;
                warning.transform.position = anchor;
            }
            var phase = Time.unscaledTime * 4f;
            var dark = isTruck ? new Color(0.7f, 0.048f, 0.034f) : new Color(0.77f, 0.41f, 0.035f);
            var bright = isTruck ? new Color(1f, 0.4f, 0.13f) : new Color(1f, 0.78f, 0.12f);
            upperRail.color = Color.Lerp(dark, bright, 0.5f + 0.5f * Mathf.Sin(phase));
            lowerRail.color = Color.Lerp(dark, bright, 0.5f - 0.5f * Mathf.Sin(phase));
        }
    }

    private static bool CanSee(Transform view, Vector3 target) => Vector3.Dot(view.forward, target - view.position) > 0f &&
        !Physics.Linecast(view.position, target, OcclusionLayers, QueryTriggerInteraction.Ignore);

    private void Hide()
    {
        dot.enabled = false;
        if (warning)
            warning.alpha = 0f;
    }
}
