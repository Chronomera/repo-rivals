using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace Rivals.Plugin;

internal sealed class F8EditorInput : IDisposable
{
    private static readonly FieldInfo CursorMesh = AccessTools.DeclaredField(typeof(MenuCursor), "mesh");
    private static readonly MethodInfo SetCursorLock = AccessTools.PropertySetter(typeof(Cursor), nameof(Cursor.lockState));
    private static readonly MethodInfo SetCursorVisibility = AccessTools.PropertySetter(typeof(Cursor), nameof(Cursor.visible));
    private static readonly MethodInfo SetObjectActive = AccessTools.DeclaredMethod(typeof(GameObject), nameof(GameObject.SetActive));
    private static F8EditorInput? editor;
    private static int closedFrame = -1;
    private CursorLockMode stockLock;
    private bool stockVisible;
    private bool ownsPointer;

    private static bool BlockStockInput => editor?.ownsPointer == true || closedFrame == Time.frameCount;

    public static void Install(Harmony patches)
    {
        foreach (var method in new[] { "Awake", "Unlock", "Update" })
            patches.Patch(AccessTools.DeclaredMethod(typeof(CursorManager), method), transpiler: Hook(nameof(ProjectStockCursor)));
        patches.Patch(AccessTools.DeclaredMethod(typeof(MenuCursor), "Update"), transpiler: Hook(nameof(ProjectMenuCursor)));

        // The stock action maps and their timers keep running. Only reads by
        // gameplay and the menu beneath the editor are suspended.
        patches.Patch(AccessTools.DeclaredMethod(typeof(InputManager), "GamepadTextInputBlocked"), prefix: Hook(nameof(BlockKeys)));
        foreach (var method in new[] { "GetMovementX", "GetMovementY", "GetMouseX", "GetMouseY", "KeyPullAndPush",
            "VehicleThrottleGet", "VehicleSteeringGet", "VehicleGamepadLookGet", "VehicleGamepadActionValueGet" })
            patches.Patch(AccessTools.DeclaredMethod(typeof(InputManager), method), prefix: Hook(nameof(BlockAxis)));
        foreach (var method in new[] { "GetMovement", "GetRawMouseDelta", "GetUINavigate", "VehicleGamepadLookInputGet" })
            patches.Patch(AccessTools.DeclaredMethod(typeof(InputManager), method), prefix: Hook(nameof(BlockVector)));
        foreach (var method in new[] { "NoExternalTextInputActive", "NoTextInputsActive" })
            patches.Patch(AccessTools.DeclaredMethod(typeof(SemiFunc), method), prefix: Hook(nameof(ExternalTextInput)));
        patches.Patch(AccessTools.DeclaredMethod(typeof(MenuButton), "OnSelect"), prefix: Hook(nameof(AllowStockControl)));
        patches.Patch(AccessTools.DeclaredMethod(typeof(MenuTextInput), "Update"), prefix: Hook(nameof(AllowStockControl)));
    }

    public void Open()
    {
        stockLock = Cursor.lockState;
        stockVisible = Cursor.visible;
        editor = this;
        Application.focusChanged += FocusChanged;
        Refresh();
    }

    public void Refresh() => FocusChanged(Application.isFocused);

    private void FocusChanged(bool focused)
    {
        if (editor != this)
            return;
        if (!focused)
        {
            RestoreStockPointer();
            return;
        }
        ownsPointer = true;
        if (Cursor.lockState != CursorLockMode.None)
            Cursor.lockState = CursorLockMode.None;
        if (!Cursor.visible)
            Cursor.visible = true;
        if (MenuCursor.instance && CursorMesh.GetValue(MenuCursor.instance) is GameObject mesh && mesh && mesh.activeSelf)
            mesh.SetActive(false);
    }

    public void Dispose()
    {
        if (editor != this)
            return;
        editor = null;
        closedFrame = Time.frameCount;
        Application.focusChanged -= FocusChanged;
        RestoreStockPointer();
    }

    private void RestoreStockPointer()
    {
        if (!ownsPointer)
            return;
        ownsPointer = false;
        Cursor.lockState = stockLock;
        Cursor.visible = stockVisible;
    }

    private static void StockLock(CursorLockMode mode)
    {
        if (editor is { } lease)
        {
            lease.stockLock = mode;
            if (lease.ownsPointer)
                return;
        }
        Cursor.lockState = mode;
    }

    private static void StockVisibility(bool visible)
    {
        if (editor is { } lease)
        {
            lease.stockVisible = visible;
            if (lease.ownsPointer)
                return;
        }
        Cursor.visible = visible;
    }

    private static void StockMenuCursorActive(GameObject mesh, bool visible)
    {
        if (editor?.ownsPointer == true)
            visible = false;
        if (mesh.activeSelf != visible)
            mesh.SetActive(visible);
    }

    private static bool BlockKeys(ref bool __result)
    {
        if (!BlockStockInput)
            return true;
        __result = true;
        return false;
    }

    private static bool BlockAxis(ref float __result)
    {
        if (!BlockStockInput)
            return true;
        __result = 0f;
        return false;
    }

    private static bool BlockVector(ref Vector2 __result)
    {
        if (!BlockStockInput)
            return true;
        __result = Vector2.zero;
        return false;
    }

    private static bool ExternalTextInput(ref bool __result)
    {
        if (!BlockStockInput)
            return true;
        __result = false;
        return false;
    }

    private static bool AllowStockControl() => !BlockStockInput;

    private static IEnumerable<CodeInstruction> ProjectStockCursor(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(SetCursorLock))
                instruction.operand = Hook(nameof(StockLock)).method;
            else if (instruction.Calls(SetCursorVisibility))
                instruction.operand = Hook(nameof(StockVisibility)).method;
            yield return instruction;
        }
    }

    private static IEnumerable<CodeInstruction> ProjectMenuCursor(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(SetObjectActive))
            {
                instruction.operand = Hook(nameof(StockMenuCursorActive)).method;
                instruction.opcode = OpCodes.Call;
            }
            yield return instruction;
        }
    }

    private static HarmonyMethod Hook(string name) => new(typeof(F8EditorInput), name);
}
