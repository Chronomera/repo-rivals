using System.Globalization;
using System.Text;

namespace Rivals.Rules;

// Invitations and claims stay in the trusted shared fixture directory. The lock serializes
// departure admission across independent game processes on the same rendezvous filesystem.
public sealed class FixtureShopPool(string directory, string compatibility)
{
    private const string TicketPrefix = "rivals-exit-";
    private FixtureInvitation[] candidates = [];

    public void Refresh(DateTimeOffset now)
    {
        candidates = Directory.EnumerateDirectories(directory).Prepend(directory)
            .Select(folder => FixtureInvitation.Open(folder, compatibility, now))
            .OfType<FixtureInvitation>().Where(invitation => invitation.Mission.HasValue)
            .GroupBy(invitation => invitation.Encounter).Where(group => group.Count() == 1).Select(group => group.Single()).ToArray();
    }

    public IEnumerable<FixtureInvitation> Eligible(string? userId) =>
        candidates.Where(invitation => userId is not null && invitation.Approved.Values.Contains(userId, StringComparer.Ordinal));

    public FixtureInvitation? Match(string? userId) => Eligible(userId).SingleOrDefault(invitation => invitation.ShopMatchReserved);

    public bool RegisterExit(string owner, Guid ticket, IReadOnlyCollection<Guid> eligible, DateTimeOffset until, DateTimeOffset now)
    {
        if (ticket == Guid.Empty || until <= now || eligible.Count == 0 || !Eligible(owner).Any(invitation =>
            eligible.Contains(invitation.Encounter) && invitation.Parties.Any(party => invitation.Approved[party.SaveAuthority] == owner)))
            return false;
        try
        {
            using var gate = OpenGate();
            Refresh(now);
            var pending = Tickets();
            var key = OwnerKey(owner);
            if (pending.TryGetValue(key, out var previous) && previous.Id == ticket)
                return true;
            if (Match(owner) is not null)
                return false;
            var order = pending.Values.Select(exit => exit.Order).DefaultIfEmpty().Max() + 1;
            var path = Path.Combine(directory, TicketPrefix + key);
            var temporary = path + "." + ticket.ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, FormattableString.Invariant(
                    $"{ticket:N}\t{order}\t{until.ToUnixTimeMilliseconds()}\t{string.Join(",", eligible.OrderBy(id => id).Select(id => id.ToString("N")))}"));
                if (File.Exists(path))
                    File.Replace(temporary, path, null);
                else
                    File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            pending[key] = new ExitTicket(ticket, order, until.ToUnixTimeMilliseconds(), eligible.ToHashSet());
            PairUnderLock(pending, now);
            return true;
        }
        catch (IOException) { return false; }
    }

    public void PairExits(DateTimeOffset now)
    {
        try
        {
            using var gate = OpenGate();
            Refresh(now);
            PairUnderLock(Tickets(), now);
        }
        catch (IOException) { /* Another process holds the queue lock. Polling retries. */ }
    }

    private void PairUnderLock(IReadOnlyDictionary<string, ExitTicket> pending, DateTimeOffset now)
    {
        var reserved = candidates.Where(invitation => invitation.ShopMatchReserved)
            .SelectMany(invitation => invitation.Approved.Values).ToHashSet(StringComparer.Ordinal);
        var time = now.ToUnixTimeMilliseconds();
        var eligible = candidates.Where(invitation => !invitation.ShopMatchReserved && invitation.Deadline > now)
            .Select(invitation => (Invitation: invitation, Tickets: invitation.Parties.Select(party =>
                pending.GetValueOrDefault(OwnerKey(invitation.Approved[party.SaveAuthority]))).OfType<ExitTicket>().ToArray()))
            .Where(match => match.Tickets.Length == 2 && match.Tickets.All(exit => exit.Until > time && exit.Invited.Contains(match.Invitation.Encounter)))
            .OrderBy(match => match.Tickets.Max(exit => exit.Order)).ThenBy(match => match.Tickets.Min(exit => exit.Order))
            .ThenBy(match => match.Invitation.Encounter);
        foreach (var match in eligible)
            if (!match.Invitation.Approved.Values.Any(reserved.Contains) && match.Invitation.ReserveShopMatch())
                reserved.UnionWith(match.Invitation.Approved.Values);
    }

    private FileStream OpenGate() => new(Path.Combine(directory, "rivals-exit.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    private Dictionary<string, ExitTicket> Tickets()
    {
        var result = new Dictionary<string, ExitTicket>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(directory, TicketPrefix + "*"))
        {
            var key = Path.GetFileName(path)[TicketPrefix.Length..];
            if (key.Length != 64 || new FileInfo(path).Length > 8192 ||
                File.ReadAllText(path).Split('\t') is not [var id, var order, var until, var choices] ||
                !Guid.TryParseExact(id, "N", out var ticket) || ticket == Guid.Empty ||
                !long.TryParse(order, NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal) || ordinal is <= 0 or long.MaxValue ||
                !long.TryParse(until, NumberStyles.None, CultureInfo.InvariantCulture, out var cutoff))
                continue;
            var ids = choices.Split(',').Select(value => Guid.TryParseExact(value, "N", out var choice) ? choice : Guid.Empty).ToHashSet();
            if (!ids.Contains(Guid.Empty))
                result.Add(key, new ExitTicket(ticket, ordinal, cutoff, ids));
        }
        return result;
    }

    private static string OwnerKey(string user)
    {
        using var bytes = new MemoryStream(Encoding.UTF8.GetBytes(user));
        return RunSaveStamp.Digest(bytes);
    }

    private sealed record ExitTicket(Guid Id, long Order, long Until, HashSet<Guid> Invited);
}
