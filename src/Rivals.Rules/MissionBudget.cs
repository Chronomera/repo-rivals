namespace Rivals.Rules;

public readonly record struct MissionBudget(int Modules, int Value, int LowThreats, int MediumThreats, int HighThreats,
    int Tiny, int Small, int Medium, int Big, int Wide, int Tall, int VeryTall)
{
    public bool ValidOrigin => Modules is >= 2 and <= 24 && Value is > 0 and <= 2_000_000 &&
        Counts.Skip(2).All(count => count is >= 0 and <= 120);

    public int[] Counts => [Modules, Value, LowThreats, MediumThreats, HighThreats, Tiny, Small, Medium, Big, Wide, Tall, VeryTall];
    public EnemySlots Enemies => new(LowThreats, MediumThreats, HighThreats);

    public static MissionBudget FromCounts(int[] counts) =>
        counts.Length == 12
            ? new(counts[0], counts[1], counts[2], counts[3], counts[4], counts[5], counts[6], counts[7], counts[8], counts[9], counts[10], counts[11])
            : default;

    public static MissionBudget? Combine(IEnumerable<OriginBoundary> origins)
    {
        var crews = origins.ToArray();
        if (crews.Length is < 2 or > 3 || crews.Select(crew => crew.Party).Distinct().Count() != crews.Length ||
            crews.Any(crew => !crew.Quota.Valid || !crew.Budget.ValidOrigin))
            return null;
        var counts = crews.Select(crew => crew.Budget.Counts).ToArray();
        var sum = Enumerable.Range(0, counts[0].Length).Select(index => counts.Sum(crew => crew[index])).ToArray();
        sum[0] = RoomTarget(crews[0].Budget.Modules, crews.Skip(1).Select(crew => crew.Budget.Modules).ToArray());
        var quota = crews.Sum(crew => (long)crew.Quota.Total);
        // Leave the same planning margin above the sum of the stock obligations.
        var minimum = (quota * 10 + 6) / 7;
        if (minimum > 4_000_000)
            return null;
        sum[1] = Math.Max(sum[1], (int)minimum);
        var enemies = EnemySlots.Combine(crews[0].Budget.Enemies, crews.Skip(1).Select(crew => crew.Budget.Enemies).ToArray());
        return FromCounts(sum) with { LowThreats = enemies.Low, MediumThreats = enemies.Medium, HighThreats = enemies.High };
    }

    public static int RoomTarget(int local, IReadOnlyList<int> rivals, bool expand = true)
    {
        if (!expand || rivals.Count == 0)
            return local;
        var largest = Math.Max(local, rivals.Max());
        var quarters = rivals.Count == 1 ? 6L : 7L;
        return checked((int)((largest * quarters + 3) / 4));
    }

    public bool CanRelease(int observedModules, long spawnedValue, long quota) =>
        observedModules >= Modules && spawnedValue >= Math.Max(quota, (Value * 85L + 99) / 100);
}
