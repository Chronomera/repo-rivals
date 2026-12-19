namespace Rivals.Rules;

public readonly record struct CrewEntranceSite(int AnchorView, int InteriorSide, int FloorMillimetres)
{
    public bool Valid => AnchorView > 0 && InteriorSide is -1 or 1;
}

public static class CrewTruckLayout
{
    public const int ApproachRow = 1;
    public const int BayOffset = 3;
    public const int MinimumGridWidth = 2 * BayOffset + 3;
    public const int MinimumSeparation = 18;

    public static IReadOnlyList<int> BayColumns(int width, int rivals)
    {
        if (width < MinimumGridWidth || rivals is < 1 or > 2)
            throw new ArgumentOutOfRangeException(width < MinimumGridWidth ? nameof(width) : nameof(rivals));
        var centre = width / 2;
        return rivals == 1 ? [centre - BayOffset] : [centre - BayOffset, centre + BayOffset];
    }

    public static int ApproachModules(int rivals) => rivals == 0 ? 0 : (BayOffset * rivals) + 1 + rivals;

    public static int MinimumGrowthModules(int rivals, int laterExtractors) => ApproachModules(rivals) + Math.Max(1, laterExtractors);

    public static bool HasContinuousFloor(ReadOnlySpan<float> heights)
    {
        if (heights.Length < 2 || !TruckInterior.Finite(heights[0]))
            return false;
        for (var i = 1; i < heights.Length; i++)
            if (!TruckInterior.Finite(heights[i]) || Math.Abs(heights[i] - heights[i - 1]) > 0.35f)
                return false;
        return true;
    }
}

public static class CrewSpawnAssignments
{
    public static IReadOnlyDictionary<Guid, T>? Bind<T>(IReadOnlyDictionary<Guid, Guid> crewByMember,
        IReadOnlyDictionary<Guid, IReadOnlyList<T>> positions)
    {
        var result = new Dictionary<Guid, T>();
        var used = new HashSet<T>();
        foreach (var crew in crewByMember.GroupBy(member => member.Value))
        {
            var members = crew.Select(pair => pair.Key).OrderBy(id => id).ToArray();
            if (crew.Key == Guid.Empty || !positions.TryGetValue(crew.Key, out var slots) || slots.Count < members.Length)
                return null;
            for (var i = 0; i < members.Length; i++)
            {
                if (members[i] == Guid.Empty || !used.Add(slots[i]))
                    return null;
                result.Add(members[i], slots[i]);
            }
        }
        return result.Count == 0 ? null : result;
    }
}

public sealed class CrewEntranceQuorum
{
    private readonly HashSet<Guid> members;
    private readonly Guid authority;
    private readonly Dictionary<Guid, string> ready = new();
    public CrewEntranceSite? Site { get; private set; }
    public bool Released { get; private set; }
    public bool Conflict { get; private set; }

    public CrewEntranceQuorum(IEnumerable<Guid> members, Guid authority)
    {
        this.members = members.ToHashSet();
        this.authority = authority;
        if (authority == Guid.Empty || !this.members.Contains(authority))
            throw new ArgumentException("The entrance authority must be a participant.", nameof(authority));
    }

    public bool Propose(Guid sender, CrewEntranceSite proposal)
    {
        if (sender != authority || !proposal.Valid || Conflict || Released)
            return false;
        if (Site is { } previous && previous != proposal)
        {
            Conflict = true;
            return false;
        }
        Site = proposal;
        return true;
    }

    public bool Observe(Guid member, CrewEntranceSite site, string digest)
    {
        if (Released || Conflict || Site != site || !members.Contains(member) || !new RunSaveStamp(digest, digest).Valid)
            return false;
        if (ready.TryGetValue(member, out var previous) && digest != previous)
        {
            Conflict = true;
            return false;
        }
        ready[member] = digest;
        if (ready.Values.Distinct(StringComparer.Ordinal).Skip(1).Any())
            Conflict = true;
        return !Conflict;
    }

    public bool CanRelease => !Released && !Conflict && Site.HasValue && ready.Count == members.Count;

    public bool Release(Guid sender, CrewEntranceSite site, string digest)
    {
        if (sender != authority || !CanRelease || Site != site || ready[authority] != digest)
            return false;
        Released = true;
        return true;
    }
}
