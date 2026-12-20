using Mono.Cecil;
using Mono.Cecil.Cil;

internal static class CartChecks
{
    public static void NativeBindings(string managed, string plugin)
    {
        using var stock = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Assembly-CSharp.dll"));
        using var compiled = AssemblyDefinition.ReadAssembly(plugin);
        var cart = stock.MainModule.GetType("PhysGrabCart");
        var steer = cart.Methods.Single(method => method.Name == "CartSteer");
        var authority = steer.Body.Instructions.Single(instruction =>
            instruction.Operand is MethodReference { Name: "IsMasterClientOrSingleplayer" });
        var firstHostInput = steer.Body.Instructions.First(instruction =>
            instruction.Offset > authority.Offset && instruction.OpCode.Code == Code.Ldloc_0);
        Need(firstHostInput.Next.Operand is MethodReference { Name: "GetEnumerator" } &&
            steer.Body.Instructions.Any(instruction => instruction.Offset < authority.Offset &&
                instruction.Operand is MethodReference { Name: "OverrideGrabPoint" }) &&
            steer.Body.Instructions.Any(instruction => instruction.Offset > firstHostInput.Offset &&
                instruction.OpCode.Code == Code.Stfld && instruction.Operand is FieldReference { Name: "cartActive" }),
            "The stock cart must position grab beams before its separate host-only control loop.");

        MethodDefinition Method(string type, string name) => compiled.MainModule.GetType("Rivals.Plugin." + type)
            .Methods.Single(method => method.Name == name);
        bool Calls(MethodDefinition method, string type, string name) => method.Body.Instructions.Any(instruction =>
            instruction.Operand is MethodReference call && call.DeclaringType.Name == type && call.Name == name);
        var binding = Method("CrewCartControl", "Bind");
        var filter = Method("CrewCartControl", "CrewOperators");
        var marker = Method("CrewCartControl", "AddWarning");
        Need(Calls(Method("CrewCartControl", "Install"), "Harmony", "Patch") &&
            Calls(Method("StockCrewLoadouts", "Bind"), "StockCrewLoadouts", "BindCartControls") &&
            Calls(filter, "HashSet`1", "Contains") && !Calls(filter, "PhysGrabber", "ReleaseObject") &&
            !Calls(filter, "PhysGrabObject", "DestroyPhysGrabObject"),
            "Cart input must use the original crew membership and leave ordinary grab handles available.");
        Need(Calls(binding, "CrewCartControl", "AddWarning") &&
            binding.Body.Instructions.Any(instruction => instruction.OpCode.FlowControl == FlowControl.Cond_Branch) &&
            marker.Body.Instructions.Any(instruction => Equals(instruction.Operand, "RIVAL CART")) &&
            Calls(marker, "Quaternion", "LookRotation") && !Calls(marker, "Camera", "get_main") &&
            Calls(Method("CrewCartControl", "LateUpdate"), "Physics", "Linecast"),
            "Only rivals should get a small handle-facing warning with line-of-sight visibility.");
    }

    private static void Need(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
