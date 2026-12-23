namespace Rivals.Plugin;

internal readonly struct MissionCrewTotals(int extracted, int bonus, int rescued)
{
    public int Extracted { get; } = extracted;
    public int Bonus { get; } = bonus;
    public int Rescued { get; } = rescued;
}

internal sealed class MissionCrewRecap
{
    private readonly Guid own;
    private readonly (Guid Crew, int Players)[] roster;
    private readonly Dictionary<Guid, (MissionCrewTotals Totals, bool Lost)> outcomes = new();

    public MissionCrewRecap(IReadOnlyDictionary<Guid, Guid> crewByMember, Guid local)
    {
        own = crewByMember[local];
        roster = crewByMember.Values.GroupBy(crew => crew).OrderByDescending(crew => crew.Key == own)
            .ThenBy(crew => crew.Key).Select(crew => (crew.Key, crew.Count())).ToArray();
    }

    public void RecordDeparture(Guid crew, MissionCrewTotals totals, bool lost) => outcomes.TryAdd(crew, (totals, lost));

    public string[] Lines(Func<Guid, MissionCrewTotals> current)
    {
        var lines = new List<string> { $"{roster.Length} crews" };
        for (var i = 0; i < roster.Length; i++)
        {
            var (crew, count) = roster[i];
            var label = crew == own ? "Your crew" : roster.Length == 2 ? "Rival crew" : $"Rival crew {i}";
            var players = count == 1 ? "1 player" : $"{count} players";
            var finished = outcomes.TryGetValue(crew, out var departure);
            var outcome = !finished ? "Still in mission" : departure.Lost ? "Crew lost" : "Extracted";
            var totals = finished ? departure.Totals : current(crew);
            lines.Add($"{label}  /  {players}  /  {outcome}");
            lines.Add(FormattableString.Invariant(
                $"${totals.Extracted:N0} extracted · ${totals.Bonus:N0} bonus · {totals.Rescued} rescued"));
        }
        return lines.ToArray();
    }
}
