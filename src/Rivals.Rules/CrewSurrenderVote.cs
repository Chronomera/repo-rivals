namespace Rivals.Rules;

public sealed class CrewSurrenderVote(Guid id, IEnumerable<Guid> roster, int lifeRevision = 0)
{
    public const int WindowMilliseconds = 30_000;
    private readonly HashSet<Guid> members = roster.ToHashSet();
    private readonly Dictionary<Guid, (int Revision, bool Yes)> ballots = new();

    public Guid Id { get; } = id;
    public int Members => members.Count;
    public int Needed => (Members + 1) / 2;
    public int Yes => ballots.Values.Count(ballot => ballot.Yes);
    public bool HasThreshold => Members > 0 && Yes >= Needed;
    public bool Cancelled { get; private set; }
    public int ThresholdRevision { get; private set; }
    public int? Deadline { get; private set; }
    public bool Includes(Guid member) => members.Contains(member);
    public bool MatchesRoster(IEnumerable<Guid> current) => members.SetEquals(current);
    public (int Revision, bool Yes) VoteOf(Guid member) => ballots.GetValueOrDefault(member);

    public bool Cast(Guid member, int revision, bool yes)
    {
        if (Cancelled || !Includes(member) || revision <= VoteOf(member).Revision)
            return false;
        var hadThreshold = HasThreshold;
        ballots[member] = (revision, yes);
        if (!HasThreshold)
            Deadline = null;
        else if (!hadThreshold)
            ThresholdRevision++;
        return true;
    }

    public bool Start(int thresholdRevision, int deadline)
    {
        if (Cancelled || !HasThreshold || ThresholdRevision != thresholdRevision || Deadline.HasValue)
            return false;
        Deadline = deadline;
        return true;
    }

    public int? MillisecondsRemaining(int now) => Deadline is { } deadline ? Math.Max(0, unchecked(deadline - now)) : null;

    public bool ObserveRevival(int revision)
    {
        if (Cancelled || revision <= lifeRevision)
            return false;
        Cancelled = true;
        ballots.Clear();
        Deadline = null;
        return true;
    }

    public bool CanPass(int now) => !Cancelled && HasThreshold && (Yes == Members || MillisecondsRemaining(now) == 0);
}
