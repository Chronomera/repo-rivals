using Rivals.Rules;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

namespace Rivals.Plugin;

internal sealed class StockCrewTruckGeometry
{
    internal const int NavMeshProxyLayer = 19;
    private const int PhysicalLayers = Physics.DefaultRaycastLayers & ~(1 << NavMeshProxyLayer);
    private static readonly System.Reflection.FieldInfo ModuleReady = StockExtractionHooks.Field<Module>("SetupDone");
    private static readonly System.Reflection.FieldInfo BottomOpen = StockExtractionHooks.Field<Module>("ConnectingBottom");
    private static readonly System.Reflection.FieldInfo TopOpen = StockExtractionHooks.Field<Module>("ConnectingTop");

    private StockCrewTruckGeometry(StockRivalStartRoom room, StockTruckSeal seal, Vector3 portal, Vector3 facing)
    {
        Room = room;
        Seal = seal;
        Portal = portal;
        Facing = facing;
    }

    public StockRivalStartRoom Room { get; }
    public StockTruckSeal Seal { get; }
    public Vector3 Portal { get; }
    public Vector3 Facing { get; }
    public RivalOwnershipMarker MarkAsRival() => RivalOwnershipMarker.ForTruck(Room.transform, Portal, Facing);

    public static (TruckScreenText Screen, Vector3 Portal, Vector3 Facing)? FindSource(Scene scene)
    {
        var screens = UnityEngine.Object.FindObjectsByType<TruckScreenText>(FindObjectsSortMode.None)
            .Where(screen => screen.gameObject.scene == scene && !screen.GetComponentInParent<StockRivalStartRoom>() &&
                StockTruckSeal.ReadStockParts(screen).HasValue).ToArray();
        return screens.Length == 1 && LocatePortal(screens[0]) is { } pose ? (screens[0], pose.Portal, pose.Facing) : null;
    }

    public static StockCrewTruckGeometry? Bind(StockRivalStartRoom room)
    {
        var screens = room.GetComponentsInChildren<TruckScreenText>(false);
        return room.Point && screens.Length == 1 && StockTruckSeal.Bind(screens[0]) is { } seal &&
            LocatePortal(screens[0]) is { } pose ? new StockCrewTruckGeometry(room, seal, pose.Portal, pose.Facing) : null;
    }

    private static (Vector3 Portal, Vector3 Facing)? LocatePortal(TruckScreenText screen)
    {
        if (StockTruckSeal.ReadStockParts(screen) is not { } stock ||
            screen.transform.parent.Find("Mesh/Truck Body Collider/Colliders/Floor") is not { } floor ||
            !floor.TryGetComponent<BoxCollider>(out var slab))
            return null;
        var facing = Vector3.ProjectOnPlane(stock.Volume.transform.forward, Vector3.up).normalized;
        var portal = stock.Closed;
        portal.y = slab.bounds.max.y;
        return (portal, facing);
    }

    public static string? ConnectionIssue(Scene scene, Vector3 start)
    {
        var width = StockTruckBays.CellWidth;
        var modules = UnityEngine.Object.FindObjectsByType<Module>(FindObjectsSortMode.None)
            .Where(module => module.gameObject.scene == scene && !module.GetComponent<StartRoom>()).ToArray();
        var first = FindModule(0.5f);
        var next = FindModule(1.5f);
        if (!first || ModuleReady.GetValue(first) is not true ||
            BottomOpen.GetValue(first) is not true || TopOpen.GetValue(first) is not true)
            return "the first stock floor module or one of its two open ports is missing";
        if (!next || ModuleReady.GetValue(next) is not true || BottomOpen.GetValue(next) is not true)
            return "the map approach has no open port toward the first module";
        if (!HasWalkableFloor(start))
            return "the stock opening-room doorway has no continuous collision floor";
        if (!HasWalkableFloor(start + Vector3.forward * width))
            return "the first module's doorway into the map has no continuous collision floor";
        return null;

        Module? FindModule(float row)
        {
            var centre = start + Vector3.forward * (row * width);
            var matches = modules.Where(module => StockTruckBays.SameLocation(module.transform.position, centre)).Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }
    }

    private static bool HasWalkableFloor(Vector3 seam)
    {
        Span<float> heights = stackalloc float[10];
        foreach (var lateral in new[] { -0.55f, 0, 0.55f })
        {
            for (var step = 0; step < heights.Length; step++)
            {
                // Sample both sides of the seam without landing exactly on a mesh edge.
                var point = seam + new Vector3(lateral, 1.3f, (step - 4.5f) * 0.3f);
                heights[step] = Physics.RaycastAll(point, Vector3.down, 2.6f, PhysicalLayers, QueryTriggerInteraction.Ignore)
                    .Where(hit => hit.normal.y >= 0.65f && !hit.collider.attachedRigidbody)
                    .OrderBy(hit => hit.distance).Select(hit => (float?)hit.point.y).FirstOrDefault() ?? float.NaN;
            }
            if (!CrewTruckLayout.HasContinuousFloor(heights))
                return false;
        }
        return true;
    }

    public static bool HasConnectedPath(Vector3 primaryPortal, Vector3 primaryFacing, StockCrewTruckGeometry secondary)
    {
        if (!NavMesh.SamplePosition(primaryPortal + primaryFacing * 1.2f, out var start, 0.75f, NavMesh.AllAreas) ||
            !NavMesh.SamplePosition(secondary.Portal + secondary.Facing * 1.2f, out var end, 0.75f, NavMesh.AllAreas))
            return false;
        var path = new NavMeshPath();
        if (!NavMesh.CalculatePath(start.position, end.position, NavMesh.AllAreas, path) || path.status != NavMeshPathStatus.PathComplete)
            return false;
        var distance = 0f;
        var corners = path.corners;
        for (var i = 1; i < corners.Length; i++)
            distance += Vector3.Distance(corners[i - 1], corners[i]);
        return distance >= CrewTruckLayout.MinimumSeparation &&
            NavMesh.CalculatePath(end.position, start.position, NavMesh.AllAreas, path) &&
            path.status == NavMeshPathStatus.PathComplete;
    }
}
