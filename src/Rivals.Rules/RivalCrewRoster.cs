using System.Globalization;
using System.Text;

namespace Rivals.Rules;

public readonly record struct RivalCrewSeat(ulong Steam, string Photon, int Crew);

public sealed class RivalCrewRoster
{
    public const int CrewCapacity = 6;
    public const int CrewCount = 3;
    public const int Capacity = CrewCount * CrewCapacity;
    public IReadOnlyList<RivalCrewSeat> Seats { get; }

    private RivalCrewRoster(RivalCrewSeat[] seats) => Seats = Array.AsReadOnly(seats);

    public static RivalCrewRoster? Create(IEnumerable<RivalCrewSeat> players)
    {
        var seats = players.OrderBy(seat => seat.Steam).ToArray();
        return seats.Length is > 0 and <= Capacity &&
            seats.All(seat => seat.Steam != 0 && seat.Photon is { Length: > 0 and <= 128 } &&
                !seat.Photon.Any(char.IsControl) && seat.Crew is >= 0 and < CrewCount) &&
            seats.Select(seat => seat.Steam).Distinct().Count() == seats.Length &&
            seats.Select(seat => seat.Photon).Distinct(StringComparer.Ordinal).Count() == seats.Length &&
            seats.GroupBy(seat => seat.Crew).All(crew => crew.Count() <= CrewCapacity)
            ? new RivalCrewRoster(seats) : null;
    }

    public RivalCrewRoster ApplyRequests(IReadOnlyDictionary<ulong, int> requests, bool locked, IReadOnlyCollection<ulong>? captains = null)
    {
        var leaders = captains ?? Seats.GroupBy(seat => seat.Crew).Select(group => group.First().Steam).ToHashSet();
        var moved = Seats.Select(seat => (!locked || !leaders.Contains(seat.Steam)) &&
            requests.TryGetValue(seat.Steam, out var crew) && crew is >= 0 and < CrewCount &&
            (!locked || Seats.Any(member => member.Crew == crew)) ? seat with { Crew = crew } : seat).ToArray();
        // Apply paired swaps together so a crew at capacity can trade a seat.
        while (moved.GroupBy(seat => seat.Crew).FirstOrDefault(group => group.Count() > CrewCapacity) is { } overflow)
        {
            var index = Array.FindLastIndex(moved, seat => seat.Crew == overflow.Key &&
                Seats.Any(original => original.Steam == seat.Steam && original.Crew != seat.Crew));
            if (index < 0)
                return this;
            moved[index] = Seats[index];
        }
        return Create(moved)!;
    }

    public string Encode() => string.Join(",", Seats.Select(seat => FormattableString.Invariant(
        $"{seat.Steam}:{seat.Crew}:{Convert.ToBase64String(Encoding.UTF8.GetBytes(seat.Photon))}")));

    public static RivalCrewRoster? Decode(string? text)
    {
        if (text is not { Length: > 0 and <= 4096 })
            return null;
        var seats = new List<RivalCrewSeat>();
        foreach (var row in text.Split(','))
        {
            if (row.Split(':') is not [var account, var team, var identity] ||
                !ulong.TryParse(account, NumberStyles.None, CultureInfo.InvariantCulture, out var steam) ||
                !int.TryParse(team, NumberStyles.None, CultureInfo.InvariantCulture, out var crew))
                return null;
            try { seats.Add(new RivalCrewSeat(steam, Encoding.UTF8.GetString(Convert.FromBase64String(identity)), crew)); }
            catch (FormatException) { return null; }
        }
        return Create(seats);
    }
}
