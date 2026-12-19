using HarmonyLib;
using Rivals.Rules;
using UnityEngine;
using UnityEngine.AI;

namespace Rivals.Plugin;

// Binds the mission TruckDoor's solid child, not the screen animation or trigger mesh.
// The stock Start method records the true closed world Y before opening this assembly.
internal sealed class StockTruckSeal
{
    private static readonly System.Reflection.FieldInfo StartY = AccessTools.DeclaredField(typeof(TruckDoor), "startYPosition");
    private static readonly System.Reflection.FieldInfo FullyOpen = AccessTools.DeclaredField(typeof(TruckDoor), "fullyOpen");
    private static readonly System.Reflection.FieldInfo IsTruck = AccessTools.DeclaredField(typeof(RoomVolume), "Truck");
    private readonly BoxCollider blockingDoor;
    private readonly BoxCollider interior;
    private readonly Vector3 closedPosition;
    private readonly Vector3 openPosition;
    private readonly Quaternion frontRotation;
    private readonly float[] insets = [0.08f, 0.5f, 0.92f];

    private StockTruckSeal(Transform door, TruckDoor? nativeDoor, TruckScreenText? screen, BoxCollider blockingDoor, BoxCollider interior,
        Vector3 closedPosition, TruckInterior bounds)
    {
        Door = door;
        NativeDoor = nativeDoor;
        Screen = screen;
        this.blockingDoor = blockingDoor;
        this.interior = interior;
        this.closedPosition = closedPosition;
        openPosition = door.position;
        frontRotation = door.rotation;
        Bounds = bounds;
    }

    public Transform Door { get; }
    public TruckDoor? NativeDoor { get; }
    public TruckScreenText? Screen { get; }
    internal BoxCollider InteriorCollider => interior;
    public TruckInterior Bounds { get; }
    public bool IsPresent => Door && blockingDoor && interior && Door.gameObject.scene.IsValid();
    public bool AtClosedPose => IsPresent && (Door.position - closedPosition).sqrMagnitude <= 0.000001f &&
        Quaternion.Angle(Door.rotation, frontRotation) <= 0.1f;

    public static StockTruckSeal? Bind(TruckScreenText screen)
    {
        if (ReadStockParts(screen) is not { } stock || FullyOpen.GetValue(stock.Door) is not true)
            return null;
        return BindPortal(stock.Door.transform, stock.Door, screen, stock.Blocker, stock.Volume, stock.Closed);
    }

    internal static bool ConfigureRivalDoor(TruckScreenText screen)
    {
        // The prefab is still inactive. Its serialized door pose is the stock closed pose.
        var doors = screen.transform.parent.GetComponentsInChildren<TruckDoor>(true);
        if (doors.Length != 1)
            return false;
        var door = doors[0];
        door.enabled = false;
        StartY.SetValue(door, door.transform.position.y);
        door.transform.position += Vector3.up * 2.5f;
        FullyOpen.SetValue(door, true);
        return true;
    }

    internal static (TruckDoor Door, BoxCollider Blocker, BoxCollider Volume, Vector3 Closed)? ReadStockParts(TruckScreenText screen)
    {
        if (!screen || !screen.transform.parent)
            return null;
        var root = screen.transform.parent;
        var doors = root.GetComponentsInChildren<TruckDoor>(false);
        var volumes = root.GetComponentsInChildren<RoomVolume>(false)
            .Where(volume => volume.transform.parent == root && IsTruck.GetValue(volume) is true).ToArray();
        if (doors.Length != 1 || volumes.Length != 1 || doors[0].transform.parent != root ||
            StartY.GetValue(doors[0]) is not float startY ||
            !volumes[0].TryGetComponent<BoxCollider>(out var inside) || !inside.isTrigger || !inside.enabled)
            return null;

        var door = doors[0];
        var solids = door.GetComponentsInChildren<BoxCollider>(false).Where(collider => !collider.isTrigger && collider.enabled).ToArray();
        if (solids.Length != 1 || solids[0].transform.parent != door.transform ||
            Mathf.Abs(Vector3.Dot(door.transform.right, inside.transform.forward)) < 0.999f)
            return null;

        var closed = door.transform.position;
        closed.y = startY;
        return float.IsNaN(startY) || float.IsInfinity(startY) ? null : (door, solids[0], inside, closed);
    }

    internal static StockTruckSeal? BindBuiltPortal(Transform door, BoxCollider blocker, BoxCollider volume, Vector3 closed) =>
        BindPortal(door, null, null, blocker, volume, closed);

    private static StockTruckSeal? BindPortal(Transform door, TruckDoor? nativeDoor, TruckScreenText? screen,
        BoxCollider blocker, BoxCollider inside, Vector3 closed)
    {
        var openToClosed = closed - door.position;
        if (openToClosed.y >= -0.25f || openToClosed.y < -4f)
            return null;

        var leadingFace = SlabInInterior(blocker, inside.transform, openToClosed);
        var min = inside.center - inside.size * 0.5f;
        var max = inside.center + inside.size * 0.5f;
        var volume = new TruckInterior(min.x, min.y, min.z, max.x, max.y, max.z);
        var slab = new TruckInterior(leadingFace.Min.x, leadingFace.Min.y, leadingFace.Min.z,
            leadingFace.Max.x, leadingFace.Max.y, leadingFace.Max.z);
        return TruckClosure.InteriorAtDoor(volume, slab) is { } bounds
            ? new StockTruckSeal(door, nativeDoor, screen, blocker, inside, closed, bounds) : null;
    }

    public Vector3 InTruck(Vector3 point) => interior.transform.InverseTransformPoint(point);

    public void Close(float seconds, bool snap)
    {
        if (!IsPresent)
            return;
        Door.position = snap ? closedPosition : Vector3.MoveTowards(Door.position, closedPosition, 3.75f * seconds);
        Physics.SyncTransforms();
    }

    public void Reopen()
    {
        if (!IsPresent)
            return;
        Door.position = openPosition;
        Physics.SyncTransforms();
    }

    public TruckClosure Observe()
    {
        if (!AtClosedPose)
            return default;

        if (!blockingDoor.enabled || blockingDoor.isTrigger || !blockingDoor.gameObject.activeInHierarchy)
            return new TruckClosure(true, false, false);

        var box = SlabInInterior(blockingDoor, interior.transform, Vector3.zero);
        var near = Bounds.MaxZ - interior.size.z * 0.05f;
        var far = box.Max.z + interior.size.z * 0.05f;
        var blocks = true;
        foreach (var width in insets)
            foreach (var height in insets)
            {
                var x = Mathf.Lerp(Bounds.MinX, Bounds.MaxX, width);
                var y = Mathf.Lerp(Bounds.MinY, Bounds.MaxY, height);
                var from = interior.transform.TransformPoint(new Vector3(x, y, far));
                var to = interior.transform.TransformPoint(new Vector3(x, y, near));
                if (!blockingDoor.Raycast(new Ray(from, to - from), out _, Vector3.Distance(from, to)))
                    blocks = false;
            }
        return new TruckClosure(true, true, blocks);
    }

    public bool Contains(Vector3 world)
    {
        var local = InTruck(world);
        return Bounds.Contains(new Body(default, LifeState.Alive, local.x, local.y, local.z));
    }

    public bool BlocksLayer(Collider? body) => body && body!.enabled && !body.isTrigger && body.gameObject.activeInHierarchy &&
        !Physics.GetIgnoreLayerCollision(body.gameObject.layer, blockingDoor.gameObject.layer) &&
        !Physics.GetIgnoreCollision(body, blockingDoor);

    public bool Accessible(PhysGrabObject target)
    {
        if (!target || Contains(target.transform.position) || !TryDock(0, out var dock))
            return false;
        var from = dock + Vector3.up * 0.7f;
        foreach (var collider in SolidColliders(target))
        {
            var offset = collider.bounds.center - from;
            var distance = offset.magnitude;
            if (distance <= 4f && Physics.Raycast(from, offset, out var hit, distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
                (hit.collider.transform == target.transform || hit.collider.transform.IsChildOf(target.transform)))
                return true;
        }
        return false;
    }

    public bool TryRelocateToDock(PhysGrabObject target, int slot)
    {
        if (!target || !TryDock(slot, out var dock))
            return false;
        return TryPlaceCargo(target, dock);
    }

    internal bool TryRelocateCargo(PhysGrabObject target, int index)
    {
        if (!target || !IsPresent)
            return false;
        const int columns = 5;
        const int rows = 5;
        for (var offset = 0; offset < columns * rows; offset++)
        {
            var position = (index + offset) % (columns * rows);
            var x = Mathf.Lerp(Bounds.MinX, Bounds.MaxX, (position % columns + 1f) / (columns + 1));
            var z = Mathf.Lerp(Bounds.MinZ, Bounds.MaxZ, (position / columns + 1f) / (rows + 1));
            var floor = interior.transform.TransformPoint(new Vector3(x, Bounds.MinY, z));
            if (Physics.Raycast(floor + Vector3.up * 0.4f, Vector3.down, out var hit, 0.7f, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore) && TryPlaceCargo(target, hit.point))
                return true;
        }
        return false;
    }

    private static bool TryPlaceCargo(PhysGrabObject target, Vector3 floor)
    {
        var solids = SolidColliders(target).ToArray();
        if (solids.Length == 0)
            return false;
        var box = solids[0].bounds;
        foreach (var solid in solids.Skip(1)) box.Encapsulate(solid.bounds);
        var position = floor + Vector3.up * (box.extents.y + 0.12f);
        var overlap = Physics.OverlapBox(position, box.extents, Quaternion.identity, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        if (overlap.Any(collider => collider.transform != target.transform && !collider.transform.IsChildOf(target.transform)))
            return false;

        target.Teleport(position + target.transform.position - box.center, target.transform.rotation);
        return true;
    }

    private static IEnumerable<Collider> SolidColliders(PhysGrabObject target) =>
        target.GetComponentsInChildren<Collider>(false).Where(collider => collider.enabled && !collider.isTrigger);

    internal bool TryDock(int slot, out Vector3 dock)
    {
        var width = Bounds.MaxX - Bounds.MinX;
        var offset = slot == 0 ? 0 : ((slot % 2) == 0 ? 1 : -1) * (1 + (slot - 1) / 2) * width * 0.1f;
        var x = Mathf.Clamp((Bounds.MinX + Bounds.MaxX) * 0.5f + offset, Bounds.MinX + width * 0.1f, Bounds.MaxX - width * 0.1f);
        // This fixture requires a walkable point on the exterior side of the closed plane.
        // No transform is synthesized if the map has no such dock.
        var z = Bounds.MaxZ + 1.0f / interior.transform.TransformVector(Vector3.forward).magnitude;
        var point = interior.transform.TransformPoint(new Vector3(x, Bounds.MinY, z));
        dock = default;
        if (!NavMesh.SamplePosition(point, out var hit, 0.6f, NavMesh.AllAreas) ||
            InTruck(hit.position).z <= Bounds.MaxZ + 0.015f)
            return false;
        dock = hit.position;
        return true;
    }

    private static (Vector3 Min, Vector3 Max) SlabInInterior(BoxCollider slab, Transform frame, Vector3 delta)
    {
        var minimum = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        var maximum = -minimum;
        var half = slab.size * 0.5f;
        for (var i = 0; i < 8; i++)
        {
            var point = slab.center + new Vector3((i & 1) == 0 ? -half.x : half.x,
                (i & 2) == 0 ? -half.y : half.y, (i & 4) == 0 ? -half.z : half.z);
            var local = frame.InverseTransformPoint(slab.transform.TransformPoint(point) + delta);
            minimum = Vector3.Min(minimum, local);
            maximum = Vector3.Max(maximum, local);
        }
        return (minimum, maximum);
    }
}
