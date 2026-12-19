using System.Globalization;

namespace Rivals.Rules;

public static class SyntheticRivalStages
{
    public static int[]? Parse(string value)
    {
        var stages = value.Split(',');
        if (stages.Length is < 1 or > 2)
            return null;

        var result = new int[stages.Length];
        for (var i = 0; i < stages.Length; i++)
            if (!int.TryParse(stages[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out result[i]) || result[i] < 1)
                return null;
        return result;
    }

    public static int StockModules(int baseModules, int stage) => baseModules <= 4 ? baseModules :
        5 + Math.Min(stage - 1, 5) + Math.Clamp(stage - 10, 0, 5);

    public static (int Curve, float Position) StockDifficulty(int stage) => stage <= 10
        ? (1, (stage - 1) / 9f)
        : (2, Math.Clamp((stage - 10) / 10f, 0f, 1f));

    public static int StockExtractionPoints(int modules) => modules switch
    {
        >= 15 => 5,
        >= 10 => 4,
        >= 8 => 3,
        >= 6 => 2,
        _ => 1
    };

    public static IEnumerable<(int Point, int Crew)> ReserveExtractors(int total, int localCount, IReadOnlyList<int> rivalCounts)
    {
        var next = localCount;
        for (var crew = 0; crew < rivalCounts.Count; crew++)
            for (var reserved = 0; reserved < rivalCounts[crew] && next < total; reserved++)
                yield return (next++, crew);
    }
}

public readonly record struct SyntheticRivalOptions(int FirstStage, int? SecondStage, bool ExpandMap, bool AddLoot, bool AddEnemies,
    bool PlaceTrucks, bool KeepOwnQuota, bool AddExtracts)
{
    public int[] Stages => SecondStage is { } second ? [FirstStage, second] : [FirstStage];
    public int CrewCount => SecondStage.HasValue ? 2 : 1;
}

public sealed class SyntheticRivalMissionSettings(SyntheticRivalOptions initial)
{
    private int? mission;
    public SyntheticRivalOptions Next { get; set; } = initial;
    public SyntheticRivalOptions Current { get; private set; } = initial;

    public bool Begin(int missionId)
    {
        if (mission == missionId)
            return false;
        mission = missionId;
        Current = Next;
        return true;
    }
}
