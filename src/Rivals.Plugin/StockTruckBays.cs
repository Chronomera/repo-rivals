using System.Reflection;
using HarmonyLib;
using Rivals.Rules;
using UnityEngine;

namespace Rivals.Plugin;

internal sealed class StockTruckBays(int count)
{
    private static readonly FieldInfo Grid = StockExtractionHooks.Field<LevelGenerator>("LevelGrid");
    private static readonly FieldInfo Active = AccessTools.DeclaredField(Grid.FieldType.GetElementType(), "active");
    private static readonly FieldInfo First = AccessTools.DeclaredField(Grid.FieldType.GetElementType(), "first");
    private static readonly FieldInfo ModuleWidth = StockExtractionHooks.Field<LevelGenerator>("ModuleWidth");
    private static readonly FieldInfo TileSize = StockExtractionHooks.Field<LevelGenerator>("TileSize");
    private static readonly MethodInfo TileCentre = AccessTools.DeclaredMethod(typeof(LevelGenerator), "GridGetTilePosition");
    private readonly HashSet<object> bayTiles = new();
    private readonly HashSet<object> approaches = new();
    private object[] entryTiles = [];
    private Vector3[] starts = [];

    public IReadOnlyList<Vector3> Starts => starts;
    public int Count { get; } = count;
    public string? Failure { get; set; }
    public static float CellWidth => (float)ModuleWidth.GetValue(null) * (float)TileSize.GetValue(null);

    public int Reserve(LevelGenerator generator, int rooms)
    {
        var grid = StockExtractionHooks.Read<Array>(Grid, generator);
        var width = grid.GetLength(0);
        var columns = CrewTruckLayout.BayColumns(width, Count);
        bayTiles.Clear();
        approaches.Clear();
        for (var column = 0; column < width; column++)
            bayTiles.Add(grid.GetValue(column, 0)!);
        entryTiles = columns.Select(column => grid.GetValue(column, 0)!).ToArray();
        starts = columns.Select((column, index) =>
        {
            var start = entryTiles[index];
            Active.SetValue(start, true);
            First.SetValue(start, true);
            // The native opening room is behind row zero. Keep the ordinary
            // first module in front of it, with its south port (first) open.
            approaches.Add(start);
            approaches.Add(grid.GetValue(column, CrewTruckLayout.ApproachRow)!);
            var centre = (Vector3)TileCentre.Invoke(generator, [column, 0]);
            return centre - Vector3.forward * (CellWidth / 2);
        }).ToArray();
        // Connect the stock entry to the reserved doors before the random walk.
        var first = columns[0];
        var last = Math.Max(width / 2, columns[columns.Count - 1]);
        for (var column = first; column <= last; column++)
            Active.SetValue(grid.GetValue(column, CrewTruckLayout.ApproachRow), true);
        return rooms - CrewTruckLayout.ApproachModules(Count);
    }

    public bool Reserves(object tile) => bayTiles.Contains(tile);
    public bool RequiresNormalRoom(object tile) => approaches.Contains(tile);
    public bool IsOpenStartBoundary(Vector3 position)
    {
        for (var index = 0; index < starts.Length; index++)
            if (SameLocation(starts[index], position) && IsActive(entryTiles[index]))
                return true;
        return false;
    }
    public void CloseUnbuiltEntries(int firstUnbuilt)
    {
        foreach (var tile in entryTiles.Skip(firstUnbuilt))
        {
            Active.SetValue(tile, false);
            First.SetValue(tile, false);
        }
    }
    public static bool IsActive(object tile) => StockExtractionHooks.Read<bool>(Active, tile);
    public static bool IsRivalStart(Vector3 position) =>
        Mathf.Abs(Mathf.Abs(position.x) - CrewTruckLayout.BayOffset * CellWidth) < 0.02f &&
        Mathf.Abs(position.y) < 0.02f && Mathf.Abs(position.z) < 0.02f;
    public static bool SameLocation(Vector3 left, Vector3 right) =>
        Mathf.Abs(left.x - right.x) < 0.02f && Mathf.Abs(left.z - right.z) < 0.02f;
}
