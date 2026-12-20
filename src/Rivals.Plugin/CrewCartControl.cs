using System.Reflection.Emit;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Rivals.Plugin;

internal sealed class CrewCartControl : MonoBehaviour
{
    private const int OcclusionLayers = Physics.DefaultRaycastLayers & ~(1 << StockCrewTruckGeometry.NavMeshProxyLayer);
    private static readonly System.Reflection.FieldInfo GrabberAvatar = StockExtractionHooks.Field<PhysGrabber>("playerAvatar");
    private static readonly System.Reflection.FieldInfo Button = StockExtractionHooks.Field<PhysGrabCart>("buttonObject");
    private static readonly System.Reflection.FieldInfo GrabPoint = StockExtractionHooks.Field<PhysGrabCart>("cartGrabPoint");
    private static readonly System.Reflection.FieldInfo PoweredSteering = StockExtractionHooks.Field<PhysGrabCart>("cartBeingPulled");
    private static readonly System.Reflection.MethodInfo StockAuthority =
        AccessTools.DeclaredMethod(typeof(SemiFunc), "IsMasterClientOrSingleplayer");
    private readonly List<PhysGrabber> operators = new();
    private HashSet<PlayerAvatar> crew = null!;
    private Func<bool> inMission = null!;
    private CanvasGroup? warning;

    internal static void Install(Harmony harmony) =>
        harmony.Patch(AccessTools.DeclaredMethod(typeof(PhysGrabCart), "CartSteer"),
            transpiler: new HarmonyMethod(typeof(CrewCartControl), nameof(FilterStockSteering)));

    internal static void Bind(PhysGrabCart cart, HashSet<PlayerAvatar> crew, bool rival, Func<bool> inMission)
    {
        var control = cart.gameObject.AddComponent<CrewCartControl>();
        control.crew = crew;
        control.inMission = inMission;
        if (rival)
            control.AddWarning(cart);
        else
            control.enabled = false;
    }

    private static IEnumerable<CodeInstruction> FilterStockSteering(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        var authority = code.FindIndex(instruction => instruction.Calls(StockAuthority));
        if (authority < 0)
            throw new InvalidOperationException("The stock cart authority check was not found.");
        // Keep the first loop that positions grab beams. Filter the second
        // loop, which activates and steers the powered cart on the host.
        var steering = code.FindIndex(authority + 1, instruction => instruction.opcode == OpCodes.Ldloc_0);
        var enumerate = AccessTools.DeclaredMethod(typeof(List<PhysGrabber>), nameof(List<PhysGrabber>.GetEnumerator));
        if (steering < 0 || steering + 1 >= code.Count || !code[steering + 1].Calls(enumerate))
            throw new InvalidOperationException("The stock cart steering loop was not found.");
        code.InsertRange(steering + 1,
        [
            new CodeInstruction(OpCodes.Ldarg_0),
            CodeInstruction.Call(typeof(CrewCartControl), nameof(CrewOperators)),
            new CodeInstruction(OpCodes.Stloc_0),
            new CodeInstruction(OpCodes.Ldloc_0)
        ]);
        return code;
    }

    private static List<PhysGrabber> CrewOperators(List<PhysGrabber> grabbers, PhysGrabCart cart)
    {
        if (!cart.TryGetComponent<CrewCartControl>(out var control) || !control.inMission())
            return grabbers;
        control.operators.Clear();
        foreach (var grabber in grabbers)
            if (grabber && GrabberAvatar.GetValue(grabber) is PlayerAvatar avatar && avatar && control.crew.Contains(avatar))
                control.operators.Add(grabber);
        if (control.operators.Count == 0)
            PoweredSteering.SetValue(cart, false);
        return control.operators;
    }

    private void AddWarning(PhysGrabCart cart)
    {
        var button = Button.GetValue(cart) is GameObject native && native ? native.transform : GrabPoint.GetValue(cart) as Transform;
        if (!button)
            return;
        var facing = Vector3.ProjectOnPlane(button!.position - transform.position, transform.up);
        facing = facing.sqrMagnitude > 0.01f ? facing.normalized : -transform.forward;
        var panel = new GameObject("Rival cart warning", typeof(RectTransform), typeof(Canvas), typeof(CanvasGroup));
        panel.transform.SetParent(transform, false);
        panel.transform.SetPositionAndRotation(button.position + transform.up * 0.22f + facing * 0.05f,
            Quaternion.LookRotation(-facing, transform.up));
        panel.transform.localScale = Vector3.one * 0.0018f;
        ((RectTransform)panel.transform).sizeDelta = new Vector2(330f, 70f);
        panel.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
        warning = panel.GetComponent<CanvasGroup>();
        warning.alpha = 0f;
        warning.interactable = warning.blocksRaycasts = false;

        var backing = new GameObject("Backing", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image)).GetComponent<Image>();
        backing.transform.SetParent(panel.transform, false);
        backing.rectTransform.sizeDelta = new Vector2(330f, 70f);
        backing.color = new Color(0.06f, 0.04f, 0.025f, 0.94f);
        backing.raycastTarget = false;

        var label = new GameObject("Label", typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI))
            .GetComponent<TextMeshProUGUI>();
        label.transform.SetParent(panel.transform, false);
        label.rectTransform.sizeDelta = new Vector2(312f, 64f);
        label.text = "RIVAL CART";
        label.fontSize = 42f;
        label.fontStyle = FontStyles.Bold;
        label.alignment = TextAlignmentOptions.Center;
        label.color = new Color(1f, 0.82f, 0.38f);
        label.raycastTarget = false;
    }

    private void LateUpdate()
    {
        if (!warning)
            return;
        var camera = Camera.main;
        var panel = warning!.transform;
        if (!camera || !inMission())
        {
            warning.alpha = 0f;
            return;
        }
        var view = camera.transform.position;
        var toViewer = view - panel.position;
        warning.alpha = toViewer.sqrMagnitude <= 16f && Vector3.Dot(toViewer, -panel.forward) > 0 &&
            !Physics.Linecast(view, panel.position, OcclusionLayers, QueryTriggerInteraction.Ignore) ? 1f : 0f;
    }
}
