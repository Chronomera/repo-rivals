namespace Rivals.Rules;

public readonly record struct EncounterSeat(int Actor, string User, bool Inactive = false);

public sealed class EncounterReconnect
{
    public const int SeatLifetimeMs = 45_000;
    public static readonly TimeSpan AttemptWindow = TimeSpan.FromSeconds(32);
    private readonly Dictionary<int, string> seats;

    public EncounterReconnect(IEnumerable<EncounterSeat> players, int master)
    {
        seats = players.ToDictionary(player => player.Actor, player => player.User);
        if (!seats.ContainsKey(master) || seats.Keys.Any(actor => actor <= 0) ||
            seats.Values.Any(string.IsNullOrWhiteSpace) || seats.Values.Distinct(StringComparer.Ordinal).Count() != seats.Count)
            throw new ArgumentException("A reconnect reservation requires the original authenticated actors.");
        Master = master;
    }

    public int Master { get; }
    public DateTimeOffset? Deadline { get; private set; }
    public bool Contains(int actor, string user) => seats.TryGetValue(actor, out var expected) && expected == user;
    public bool Matches(IEnumerable<EncounterSeat> players, bool requireActive)
    {
        var present = new HashSet<int>();
        return players.All(player => Contains(player.Actor, player.User) && present.Add(player.Actor) &&
            (!requireActive || !player.Inactive)) && present.Count == seats.Count;
    }
    public void Begin(DateTimeOffset now) => Deadline ??= now + AttemptWindow;
    public bool Expired(DateTimeOffset now) => Deadline is { } until && now >= until;
    public void Finish() => Deadline = null;
}
