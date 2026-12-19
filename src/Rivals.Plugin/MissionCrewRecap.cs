namespace Rivals.Plugin;

internal static class MissionCrewRecap
{
    public static string[] Capture(IReadOnlyDictionary<Guid, Guid> crewByMember, Guid local)
    {
        var own = crewByMember[local];
        var rivals = crewByMember.Values.Where(crew => crew != own).GroupBy(crew => crew)
            .OrderBy(crew => crew.Key).ToArray();
        var lines = new List<string>
        {
            $"{1 + rivals.Length} crews",
            $"Your crew  /  {Players(crewByMember.Values.Count(crew => crew == own))}"
        };
        for (var i = 0; i < rivals.Length; i++)
        {
            var label = rivals.Length == 1 ? "Rival crew" : $"Rival crew {i + 1}";
            lines.Add($"{label}  /  {Players(rivals[i].Count())}");
        }
        return lines.ToArray();
    }

    private static string Players(int count) => count == 1 ? "1 player" : $"{count} players";
}
