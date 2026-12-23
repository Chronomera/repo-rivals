using System.Collections.ObjectModel;

namespace Rivals.Rules;

public readonly record struct CrewQuota(int Points, int PerPoint)
{
    public bool Valid => Points is > 0 and <= 32 && PerPoint is > 0 and <= 10_000_000;
    public int Total => checked(Points * PerPoint);

    public static CrewQuota FromStock(int points, int roundGoal) =>
        points is > 0 and <= 32 && roundGoal > 0 ? new CrewQuota(points, roundGoal / points) : default;
}

public readonly record struct ExtractionPosition(int X, int Y, int Z)
{
    internal long DistanceSquared(ExtractionPosition other)
    {
        var x = (long)X - other.X;
        var y = (long)Y - other.Y;
        var z = (long)Z - other.Z;
        return x * x + y * y + z * z;
    }

    internal bool Valid => Math.Abs((long)X) <= 1_000_000 && Math.Abs((long)Y) <= 1_000_000 && Math.Abs((long)Z) <= 1_000_000;
}

public readonly record struct CrewExtractionOrigin(Guid Crew, CrewQuota Quota, ExtractionPosition Door);
public readonly record struct ExtractionSite(int View, ExtractionPosition Position);
public readonly record struct CrewExtractionPoint(int View, Guid Crew, int Goal);

public sealed class CrewExtractionPlan
{
    private CrewExtractionPlan(Dictionary<Guid, CrewQuota> quotas, Dictionary<int, CrewExtractionPoint> points,
        IReadOnlyDictionary<Guid, int>? openingPoints)
    {
        Quotas = new ReadOnlyDictionary<Guid, CrewQuota>(quotas);
        Points = new ReadOnlyDictionary<int, CrewExtractionPoint>(points);
        OpeningPoints = new ReadOnlyDictionary<Guid, int>(openingPoints is null
            ? points.Values.GroupBy(point => point.Crew).ToDictionary(crew => crew.Key, crew => crew.Min(point => point.View))
            : new Dictionary<Guid, int>(openingPoints));
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(quotas.Count);
        foreach (var (crew, quota) in quotas.OrderBy(pair => pair.Key))
        {
            writer.Write(crew.ToByteArray());
            writer.Write(quota.Points);
            writer.Write(quota.PerPoint);
            writer.Write(OpeningPoints[crew]);
        }
        foreach (var (view, point) in points.OrderBy(pair => pair.Key))
        {
            writer.Write(view);
            writer.Write(point.Crew.ToByteArray());
        }
        writer.Flush();
        bytes.Position = 0;
        Digest = RunSaveStamp.Digest(bytes);
    }

    public IReadOnlyDictionary<Guid, CrewQuota> Quotas { get; }
    public IReadOnlyDictionary<int, CrewExtractionPoint> Points { get; }
    public IReadOnlyDictionary<Guid, int> OpeningPoints { get; }
    public string Digest { get; }

    public static CrewExtractionPlan? Assign(IEnumerable<CrewExtractionOrigin> origins, IEnumerable<ExtractionSite> locations,
        Func<CrewExtractionOrigin, ExtractionSite, long?>? routeCost = null,
        IReadOnlyDictionary<Guid, int>? openingPoints = null)
    {
        var crews = origins.OrderBy(origin => origin.Crew).ToArray();
        var sites = locations.OrderBy(site => site.View).ToArray();
        if (crews.Length is < 2 or > 3 || crews.Any(crew => crew.Crew == Guid.Empty || !crew.Quota.Valid || !crew.Door.Valid) ||
            crews.Select(crew => crew.Crew).Distinct().Count() != crews.Length || sites.Length < crews.Sum(crew => crew.Quota.Points) ||
            sites.Any(site => site.View <= 0 || !site.Position.Valid) || sites.Select(site => site.View).Distinct().Count() != sites.Length)
            return null;

        routeCost ??= (crew, site) => site.Position.DistanceSquared(crew.Door);
        var openingOwners = new Dictionary<int, Guid>();
        if (openingPoints is not null)
        {
            if (!openingPoints.Keys.ToHashSet().SetEquals(crews.Select(crew => crew.Crew)))
                return null;
            foreach (var (crew, view) in openingPoints)
                if (!sites.Any(site => site.View == view) || !openingOwners.TryAdd(view, crew))
                    return null;
        }
        var sizes = crews.Select(crew => crew.Quota.Points + 1).ToArray();
        var steps = new int[crews.Length];
        var stateCount = 1;
        for (var crew = 0; crew < crews.Length; crew++)
        {
            steps[crew] = stateCount;
            stateCount *= sizes[crew];
        }
        var future = new long[stateCount];
        var current = new long[stateCount];
        Array.Fill(future, long.MaxValue);
        future[0] = 0;
        var choice = new byte[sites.Length, stateCount];
        var costs = new long?[crews.Length];

        for (var i = sites.Length - 1; i >= 0; i--)
        {
            var reserved = openingOwners.TryGetValue(sites[i].View, out var owner);
            for (var crew = 0; crew < crews.Length; crew++)
                costs[crew] = !reserved || owner == crews[crew].Crew ? routeCost(crews[crew], sites[i]) : null;
            for (var state = 0; state < stateCount; state++)
            {
                var best = reserved ? long.MaxValue : future[state];
                byte selected = 0;
                for (var crew = 0; crew < crews.Length; crew++)
                {
                    if (state / steps[crew] % sizes[crew] == 0)
                        continue;
                    var route = WithRoute(costs[crew], future[state - steps[crew]]);
                    if (route < best || route == best && route != long.MaxValue && selected == 0)
                    {
                        best = route;
                        selected = (byte)(crew + 1);
                    }
                }
                current[state] = best;
                choice[i, state] = selected;
            }
            (current, future) = (future, current);
        }

        var remaining = stateCount - 1;
        if (future[remaining] == long.MaxValue)
            return null;
        var points = new Dictionary<int, CrewExtractionPoint>();
        for (var i = 0; i < sites.Length; i++)
        {
            var assignment = choice[i, remaining];
            if (assignment == 0)
                continue;
            var crew = crews[assignment - 1];
            var view = sites[i].View;
            points.Add(view, new CrewExtractionPoint(view, crew.Crew, crew.Quota.PerPoint));
            remaining -= steps[assignment - 1];
        }
        return new CrewExtractionPlan(crews.ToDictionary(crew => crew.Crew, crew => crew.Quota), points, openingPoints);
    }

    private static long WithRoute(long? cost, long remainder) => cost is >= 0 && remainder < long.MaxValue - cost.Value
        ? remainder + cost.Value : long.MaxValue;

    public static bool CanFundCrews(IEnumerable<CrewQuota> quotas, IEnumerable<int> startingLoot)
    {
        var crews = quotas.ToArray();
        if (crews.Length == 2)
            return CanFundBoth(crews, startingLoot);
        if (crews.Length != 3 || crews.Any(quota => !quota.Valid))
            return false;
        var goals = crews.Select(quota => (long)quota.Total).OrderBy(goal => goal).ToArray();
        var values = startingLoot.Where(value => value > 0).OrderByDescending(value => value).ToArray();
        var available = values.Sum(value => (long)value);
        if (available < goals.Sum())
            return false;

        var remaining = goals.ToArray();
        foreach (var value in values)
        {
            var poorest = Array.IndexOf(remaining, remaining.Max());
            remaining[poorest] -= value;
            if (remaining.All(goal => goal <= 0))
                return true;
        }

        // The third crew gets what is left after funding the other two with disjoint items.
        var maximumSpent = available - goals[2];
        var spentByFunding = new Dictionary<(long First, long Second), long> { [(0, 0)] = 0 };
        foreach (var value in values)
        {
            foreach (var (funded, spent) in spentByFunding.ToArray())
            {
                var nextSpent = spent + value;
                if (nextSpent > maximumSpent)
                    continue;
                if (funded.First < goals[0])
                    Record((Math.Min(goals[0], funded.First + value), funded.Second), nextSpent);
                if (funded.Second < goals[1])
                    Record((funded.First, Math.Min(goals[1], funded.Second + value)), nextSpent);
            }
            if (spentByFunding.ContainsKey((goals[0], goals[1])))
                return true;
            if (spentByFunding.Count > 50_000)
                return false;
        }
        return false;

        void Record((long First, long Second) funded, long spent)
        {
            if (!spentByFunding.TryGetValue(funded, out var prior) || spent < prior)
                spentByFunding[funded] = spent;
        }
    }

    public static bool CanFundBoth(IEnumerable<CrewQuota> quotas, IEnumerable<int> startingLoot)
    {
        var crews = quotas.ToArray();
        if (crews.Length != 2 || crews.Any(quota => !quota.Valid))
            return false;
        var first = crews.Min(quota => quota.Total);
        var second = crews.Max(quota => quota.Total);
        var loot = startingLoot.Where(value => value > 0).OrderBy(value => value).ToArray();
        var upper = loot.Sum(value => (long)value) - second;
        if (upper < first)
            return false;

        // Each crew can carry its own balance across the non-final pads as physical surplus.
        // Find two disjoint loads before releasing the map so an indivisible item never funds both.
        long sum = 0;
        foreach (var value in loot)
        {
            sum += value;
            if (sum >= first)
            {
                if (sum <= upper)
                    return true;
                break;
            }
        }
        var reachable = new HashSet<long> { 0 };
        foreach (var value in loot.Reverse())
        {
            foreach (var previous in reachable.ToArray())
            {
                var next = previous + value;
                if (next >= first && next <= upper)
                    return true;
                if (next < first)
                    reachable.Add(next);
            }
            if (reachable.Count > 50_000)
                return false;
        }
        return false;
    }
}

public enum CrewExtractionPhase : byte { Available, Open, Committing, Complete }
public enum CrewExtractionAction : byte
{
    Open = 1, Cancel, Sample, Reserve, Credit, BonusReserve, BonusCredit, TramReserve, TramCredit,
    ShipmentReserve, ShipmentCredit, TramScaledReserve
}
public readonly record struct ExtractionLoot(int View, int Dollars, bool Container = false)
{
    public bool Valid => View > 0 && Dollars is > 0 and <= 100_000_000;
}

public readonly record struct CrewObjective(int Points, int Complete, int Quota, int Credited, int Banked,
    int ActivePoint, int ActiveGoal, int VisibleHaul)
{
    public bool Ready => Points > 0 && Points == Complete;
}

public sealed class CrewExtractionLedger
{
    private sealed record Bonus(Guid Crew, ExtractionLoot[] Cargo, int Dollars, bool Paid,
        int PayoutFactor = CrewExtractionPacket.FullPayout);
    private sealed class Entry(CrewExtractionPoint point)
    {
        public CrewExtractionPoint Point { get; } = point;
        public CrewExtractionPhase Phase { get; set; }
        public int Sample { get; set; }
        public ExtractionLoot[] Contents { get; set; } = Array.Empty<ExtractionLoot>();
        public int Payout { get; set; }
        public int Returned { get; set; }
    }

    private readonly CrewExtractionPlan plan;
    private readonly IReadOnlyDictionary<Guid, Guid> crews;
    private readonly Dictionary<int, Entry> entries;
    private readonly Dictionary<Guid, CrewObjective> objectives;
    private readonly HashSet<int> claims = new();
    private readonly HashSet<int> usedSurplus = new();
    private Bonus? bonus;
    private readonly Dictionary<Guid, Bonus> tram = new();
    private readonly List<Bonus> shipments = new();
    public int Epoch { get; private set; } = 1;
    public int Revision { get; private set; }
    public Guid Authority { get; private set; }
    public bool Settled => bonus is not { Paid: false } && tram.Values.All(shipment => shipment.Paid) &&
        (shipments.Count == 0 || shipments[^1].Paid) &&
        entries.Values.All(entry => entry.Phase != CrewExtractionPhase.Committing);
    public Guid BonusCrew => bonus?.Crew ?? Guid.Empty;
    public int BonusDollars => bonus?.Dollars ?? 0;
    public bool BonusPaid => bonus is { Paid: true };
    public int NextShipmentSequence => shipments.Count;
    public string CheckpointDigest()
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(plan.Digest);
        writer.Write(Epoch);
        writer.Write(Revision);
        foreach (var (view, entry) in entries.OrderBy(pair => pair.Key))
        {
            writer.Write(view);
            writer.Write((byte)entry.Phase);
            writer.Write(entry.Sample);
            writer.Write(entry.Payout);
            writer.Write(entry.Returned);
            writer.Write(entry.Contents.Length);
            foreach (var item in entry.Contents)
            {
                writer.Write(item.View);
                writer.Write(item.Dollars);
                writer.Write(item.Container);
            }
        }
        foreach (var view in usedSurplus.OrderBy(id => id))
            writer.Write(view);
        if (bonus is { } lift)
        {
            writer.Write(lift.Crew.ToByteArray());
            writer.Write(lift.Paid);
            writer.Write(lift.Dollars);
            writer.Write(lift.Cargo.Length);
            foreach (var objectView in lift.Cargo.Select(item => item.View).OrderBy(view => view))
                writer.Write(objectView);
        }
        if (tram.Count > 0)
        {
            writer.Write(tram.Count);
            foreach (var shipment in tram.Values.OrderBy(value => value.Crew))
            {
                writer.Write(shipment.Crew.ToByteArray());
                writer.Write(shipment.Paid);
                writer.Write(shipment.Cargo.Length);
                foreach (var item in shipment.Cargo.OrderBy(value => value.View))
                {
                    writer.Write(item.View);
                    writer.Write(item.Dollars);
                }
            }
        }
        var scaledTrams = tram.Values.Where(shipment => shipment.PayoutFactor != CrewExtractionPacket.FullPayout)
            .OrderBy(shipment => shipment.Crew).ToArray();
        if (shipments.Count > 0 || scaledTrams.Length > 0)
        {
            writer.Write("bonus-payout-v2");
            writer.Write(shipments.Count);
            foreach (var shipment in shipments)
            {
                writer.Write(shipment.Crew.ToByteArray());
                writer.Write(shipment.Paid);
                writer.Write(shipment.PayoutFactor);
                writer.Write(shipment.Dollars);
                writer.Write(shipment.Cargo.Length);
                foreach (var item in shipment.Cargo.OrderBy(value => value.View))
                {
                    writer.Write(item.View);
                    writer.Write(item.Dollars);
                }
            }
            writer.Write(scaledTrams.Length);
            foreach (var shipment in scaledTrams)
            {
                writer.Write(shipment.Crew.ToByteArray());
                writer.Write(shipment.PayoutFactor);
                writer.Write(shipment.Dollars);
            }
        }
        writer.Flush();
        bytes.Position = 0;
        return RunSaveStamp.Digest(bytes);
    }

    public CrewExtractionLedger(CrewExtractionPlan plan, IReadOnlyDictionary<Guid, Guid> crews, Guid authority, bool openFirst = false)
    {
        if (!crews.ContainsKey(authority) || !plan.Quotas.Keys.ToHashSet().SetEquals(crews.Values))
            throw new ArgumentException("The extraction ledger needs both crews and an authorized host.");
        this.plan = plan;
        this.crews = new Dictionary<Guid, Guid>(crews);
        Authority = authority;
        entries = plan.Points.ToDictionary(pair => pair.Key, pair => new Entry(pair.Value));
        if (openFirst)
            foreach (var first in plan.OpeningPoints.Values)
                entries[first].Phase = CrewExtractionPhase.Open;
        objectives = plan.Quotas.ToDictionary(pair => pair.Key, pair => Project(pair.Key, pair.Value));
    }

    public bool Promote(Guid successor, int epoch)
    {
        if (!Settled || successor == Authority || !crews.ContainsKey(successor) || epoch != Epoch + 1)
            return false;
        Authority = successor;
        Epoch = epoch;
        return true;
    }

    public CrewExtractionPhase Phase(int view) => entries[view].Phase;
    public bool Claimed(int view) => claims.Contains(view);
    public CrewSettlement? Settlement(OriginBoundary origin, Departure departure)
    {
        var objective = Objective(origin.Party);
        if (!Settled || (!departure.CrewLost && !objective.Ready) || !origin.Quota.Valid || origin.Quota.Total != objective.Quota ||
            departure.Epoch != Epoch || departure.Phase != DeparturePhase.Transition ||
            departure.Pending.Count != 0 || !crews.TryGetValue(origin.SaveAuthority, out var owner) || owner != origin.Party ||
            !departure.TravelRoster.ToHashSet().SetEquals(crews.Where(pair => pair.Value == origin.Party).Select(pair => pair.Key)))
            return null;
        if (departure.CrewLost)
            return new CrewSettlement(departure.Key.Encounter, origin.Party, origin.OriginRun, departure.Key.Attempt,
                Epoch, Revision, objective.Quota, 0, 0, CheckpointDigest(), CrewLost: true);
        // Stock converts each individual payout to whole thousands before adding it to either stat.
        var thousands = entries.Values.Where(entry => entry.Point.Crew == origin.Party).Sum(entry => entry.Payout / 1000);
        if (bonus is { Paid: true } lift && lift.Crew == origin.Party)
            thousands += lift.Dollars / 1000;
        if (tram.TryGetValue(origin.Party, out var shipment) && shipment.Paid)
            thousands += shipment.Dollars / 1000;
        thousands += shipments.Where(cargo => cargo.Paid && cargo.Crew == origin.Party).Sum(cargo => cargo.Dollars / 1000);
        return new CrewSettlement(departure.Key.Encounter, origin.Party, origin.OriginRun, departure.Key.Attempt,
            Epoch, Revision, objective.Quota, objective.Banked, thousands, CheckpointDigest());
    }
    public bool CanControl(int view, Guid member) => entries.TryGetValue(view, out var entry) &&
        crews.TryGetValue(member, out var crew) && crew == entry.Point.Crew;
    public int Returned(int view) => entries[view].Returned;
    public bool Consumed(int point, Func<ExtractionLoot, bool> confirmed) =>
        entries.TryGetValue(point, out var entry) && entry.Phase == CrewExtractionPhase.Committing && entry.Contents.All(confirmed);

    public bool CanCredit(int point, ExtractionLoot? bag) =>
        entries.TryGetValue(point, out var entry) && entry.Phase == CrewExtractionPhase.Committing &&
        (entry.Returned == 0 ? bag is null : bag is { Valid: true, Container: false } item &&
            item.Dollars == entry.Returned && !claims.Contains(item.View) && !usedSurplus.Contains(item.View));

    public bool CanReserveBonus(Guid member, IReadOnlyList<ExtractionLoot> cargo) => bonus is null && tram.Count == 0 && shipments.Count == 0 &&
        crews.ContainsKey(member) && ValidBonusCargo(cargo);

    public bool CanReserveTram(Guid member, IReadOnlyList<ExtractionLoot> cargo, int factor = CrewExtractionPacket.FullPayout) =>
        bonus is null && shipments.Count == 0 && crews.TryGetValue(member, out var crew) && !tram.ContainsKey(crew) &&
        ValidBonusCargo(cargo) && ScaledDollars(cargo, factor) >= 0;

    public bool CanStartShipment(Guid member, int sequence) => bonus is null && tram.Count == 0 &&
        sequence == shipments.Count && sequence < CrewExtractionPacket.MaximumShipments &&
        crews.TryGetValue(member, out var crew) && (sequence == 0 || shipments[^1].Paid && shipments[0].Crew == crew);

    public bool CanReserveShipment(Guid member, int sequence, IReadOnlyList<ExtractionLoot> cargo, int factor)
    {
        if (!CanStartShipment(member, sequence) || !ValidBonusCargo(cargo))
            return false;
        var dollars = ScaledDollars(cargo, factor);
        return dollars >= 0 && shipments.Sum(shipment => (long)shipment.Dollars) + dollars <= CrewExtractionPacket.MaximumHaul;
    }

    public Guid ShipmentCrew(int sequence) => sequence >= 0 && sequence < shipments.Count ? shipments[sequence].Crew : Guid.Empty;
    public int ShipmentDollars(int sequence) => sequence >= 0 && sequence < shipments.Count ? shipments[sequence].Dollars : 0;
    public bool ShipmentPaid(int sequence) => sequence >= 0 && sequence < shipments.Count && shipments[sequence].Paid;
    public bool ShipmentConsumed(int sequence, Func<ExtractionLoot, bool> confirmed) =>
        sequence >= 0 && sequence == shipments.Count - 1 && !shipments[sequence].Paid && shipments[sequence].Cargo.All(confirmed);

    public bool TramPaid(Guid member) => crews.TryGetValue(member, out var crew) && tram.TryGetValue(crew, out var shipment) && shipment.Paid;

    public bool TramConsumed(Guid member, Func<ExtractionLoot, bool> confirmed) =>
        crews.TryGetValue(member, out var crew) && tram.TryGetValue(crew, out var shipment) && !shipment.Paid && shipment.Cargo.All(confirmed);

    private bool ValidBonusCargo(IReadOnlyList<ExtractionLoot> cargo) => cargo.Count is > 0 and <= CrewExtractionPacket.MaximumLoot &&
        cargo.All(item => item.Valid && !item.Container && !claims.Contains(item.View)) &&
        cargo.Select(item => item.View).Distinct().Count() == cargo.Count &&
        cargo.Sum(item => (long)item.Dollars) <= CrewExtractionPacket.MaximumHaul;

    private static int ScaledDollars(IReadOnlyList<ExtractionLoot> cargo, int factor)
    {
        if (factor is < 0 or > CrewExtractionPacket.MaximumPayoutFactor)
            return -1;
        var paid = cargo.Sum(item => (long)item.Dollars) * factor / CrewExtractionPacket.FullPayout;
        return paid is >= 0 and <= CrewExtractionPacket.MaximumHaul ? (int)paid : -1;
    }

    public bool BonusConsumed(Func<ExtractionLoot, bool> confirmed) =>
        bonus is { Paid: false } lift && lift.Cargo.All(confirmed);

    public CrewObjective Objective(Guid crew) => objectives.TryGetValue(crew, out var objective) ? objective : default;

    public int PaidBonus(Guid crew)
    {
        var dollars = bonus is { Paid: true } lift && lift.Crew == crew ? lift.Dollars : 0;
        if (tram.TryGetValue(crew, out var shipment) && shipment.Paid)
            dollars += shipment.Dollars;
        return dollars + shipments.Where(cargo => cargo.Crew == crew && cargo.Paid).Sum(cargo => cargo.Dollars);
    }

    private CrewObjective Project(Guid crew, CrewQuota quota)
    {
        var points = entries.Values.Where(entry => entry.Point.Crew == crew).ToArray();
        var complete = points.Where(entry => entry.Phase == CrewExtractionPhase.Complete).ToArray();
        var active = points.SingleOrDefault(entry => entry.Phase is CrewExtractionPhase.Open or CrewExtractionPhase.Committing);
        return new CrewObjective(quota.Points, complete.Length, quota.Total, complete.Length * quota.PerPoint,
            complete.Sum(entry => entry.Payout) + PaidBonus(crew), active?.Point.View ?? 0, active?.Point.Goal ?? 0, active?.Sample ?? 0);
    }

    public bool Accept(Guid sender, CrewExtractionPacket packet)
    {
        if (sender != Authority || !packet.Valid || packet.Epoch != Epoch || packet.Sequence != Revision + 1)
            return false;
        if (packet.Action is CrewExtractionAction.BonusReserve or CrewExtractionAction.BonusCredit)
            return AcceptBonus(packet);
        if (packet.Action is CrewExtractionAction.TramReserve or CrewExtractionAction.TramScaledReserve or CrewExtractionAction.TramCredit)
            return AcceptTram(packet);
        if (packet.Action is CrewExtractionAction.ShipmentReserve or CrewExtractionAction.ShipmentCredit)
            return AcceptShipment(packet);
        if (!entries.TryGetValue(packet.Point, out var entry))
            return false;

        switch (packet.Action)
        {
            case CrewExtractionAction.Open when entry.Phase == CrewExtractionPhase.Available &&
                CanControl(packet.Point, packet.Actor) && Objective(entry.Point.Crew).ActivePoint == 0:
                entry.Phase = CrewExtractionPhase.Open;
                break;
            case CrewExtractionAction.Cancel when entry.Phase == CrewExtractionPhase.Open && CanControl(packet.Point, packet.Actor):
                entry.Phase = CrewExtractionPhase.Available;
                entry.Sample = 0;
                break;
            case CrewExtractionAction.Sample when entry.Phase == CrewExtractionPhase.Open:
                entry.Sample = packet.Amount;
                break;
            case CrewExtractionAction.Reserve when entry.Phase == CrewExtractionPhase.Open:
                var total = packet.Loot.Sum(item => (long)item.Dollars);
                if (total < entry.Point.Goal || total > CrewExtractionPacket.MaximumHaul ||
                    packet.Loot.Any(item => claims.Contains(item.View)))
                    return false;
                var objective = Objective(entry.Point.Crew);
                var last = objective.Complete + 1 == objective.Points;
                entry.Contents = packet.Loot.ToArray();
                foreach (var item in entry.Contents)
                    claims.Add(item.View);
                entry.Sample = (int)total;
                entry.Payout = last ? (int)total : entry.Point.Goal;
                entry.Returned = (int)total - entry.Payout;
                entry.Phase = CrewExtractionPhase.Committing;
                break;
            case CrewExtractionAction.Credit when entry.Phase == CrewExtractionPhase.Committing:
                ExtractionLoot? bag = packet.Amount == 0 ? null : new ExtractionLoot(packet.SurplusView, packet.Amount);
                if (!CanCredit(packet.Point, bag))
                    return false;
                if (bag is { } returned)
                    usedSurplus.Add(returned.View);
                foreach (var item in entry.Contents.Where(item => item.Container))
                    claims.Remove(item.View);
                entry.Phase = CrewExtractionPhase.Complete;
                break;
            default:
                return false;
        }
        objectives[entry.Point.Crew] = Project(entry.Point.Crew, plan.Quotas[entry.Point.Crew]);
        Revision = packet.Sequence;
        return true;
    }

    private bool AcceptBonus(CrewExtractionPacket packet)
    {
        if (packet.Action == CrewExtractionAction.BonusReserve && CanReserveBonus(packet.Actor, packet.Loot))
        {
            var crew = crews[packet.Actor];
            bonus = new Bonus(crew, packet.Loot.ToArray(), packet.Loot.Sum(item => item.Dollars), Paid: false);
            foreach (var item in bonus.Cargo)
                claims.Add(item.View);
        }
        else if (packet.Action == CrewExtractionAction.BonusCredit && bonus is { Paid: false } lift)
        {
            bonus = lift with { Paid = true };
            objectives[lift.Crew] = Project(lift.Crew, plan.Quotas[lift.Crew]);
        }
        else
            return false;

        Revision = packet.Sequence;
        return true;
    }

    private bool AcceptTram(CrewExtractionPacket packet)
    {
        if (!crews.TryGetValue(packet.Actor, out var crew))
            return false;
        var factor = packet.Action == CrewExtractionAction.TramScaledReserve ? packet.Amount : CrewExtractionPacket.FullPayout;
        if (packet.Action is CrewExtractionAction.TramReserve or CrewExtractionAction.TramScaledReserve &&
            CanReserveTram(packet.Actor, packet.Loot, factor))
        {
            var shipment = new Bonus(crew, packet.Loot.ToArray(), ScaledDollars(packet.Loot, factor), Paid: false, factor);
            tram.Add(crew, shipment);
            foreach (var item in shipment.Cargo)
                claims.Add(item.View);
        }
        else if (packet.Action == CrewExtractionAction.TramCredit && tram.TryGetValue(crew, out var shipment) && !shipment.Paid)
        {
            tram[crew] = shipment with { Paid = true };
            objectives[crew] = Project(crew, plan.Quotas[crew]);
        }
        else
            return false;
        Revision = packet.Sequence;
        return true;
    }

    private bool AcceptShipment(CrewExtractionPacket packet)
    {
        var sequence = packet.SurplusView;
        if (packet.Action == CrewExtractionAction.ShipmentReserve && CanReserveShipment(packet.Actor, sequence, packet.Loot, packet.Amount))
        {
            var shipment = new Bonus(crews[packet.Actor], packet.Loot.ToArray(), ScaledDollars(packet.Loot, packet.Amount),
                Paid: false, packet.Amount);
            shipments.Add(shipment);
            foreach (var item in shipment.Cargo)
                claims.Add(item.View);
        }
        else if (packet.Action == CrewExtractionAction.ShipmentCredit && sequence == shipments.Count - 1 && !shipments[sequence].Paid)
        {
            var shipment = shipments[sequence];
            shipments[sequence] = shipment with { Paid = true };
            objectives[shipment.Crew] = Project(shipment.Crew, plan.Quotas[shipment.Crew]);
        }
        else
            return false;

        Revision = packet.Sequence;
        return true;
    }

}
