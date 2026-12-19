namespace Rivals.Rules;

public readonly record struct EnemySlots(int Low, int Medium, int High)
{
    private long Score => Low + 2L * Medium + 3L * High;

    public static EnemySlots Combine(EnemySlots local, IEnumerable<EnemySlots> rivals, bool includeRivals = true)
    {
        if (!includeRivals)
            return local;

        var baseline = local;
        var totalScore = local.Score;
        foreach (var rival in rivals)
        {
            totalScore += rival.Score;
            if ((rival.Score, rival.High, rival.Medium, rival.Low)
                .CompareTo((baseline.Score, baseline.High, baseline.Medium, baseline.Low)) > 0)
                baseline = rival;
        }

        var bonus = (int)Math.Min(3, (totalScore - baseline.Score) / 4);
        return baseline with { Low = baseline.Low + bonus % 2, Medium = baseline.Medium + bonus / 2 };
    }
}
