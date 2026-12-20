using Mono.Cecil;
using Mono.Cecil.Cil;
using Rivals.Rules;

internal static class ExtractionChecks
{
    private static readonly Guid CrewA = new("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid CrewB = new("00000000-0000-0000-0000-00000000000b");
    private static readonly Guid MemberA = Guid.NewGuid();
    private static readonly Guid MemberB = Guid.NewGuid();
    private static readonly Guid Room = Guid.NewGuid();
    private static readonly Guid Encounter = Guid.NewGuid();
    private static readonly CrewExtractionOrigin[] Origins =
        [new(CrewA, CrewQuota.FromStock(2, 20001), new(0, 0, 0)), new(CrewB, CrewQuota.FromStock(1, 12000), new(10000, 0, 0))];
    private static readonly ExtractionSite[] Sites =
        [new(1, new(500, 0, 0)), new(2, new(1500, 200, 0)), new(3, new(9200, 0, 0)), new(4, new(4500, 0, 0))];

    public static void Assignments()
    {
        var plan = CrewExtractionPlan.Assign(Origins, Sites)!;
        var peer = CrewExtractionPlan.Assign(Origins.Reverse(), Sites.Reverse())!;
        Check(plan.Digest == peer.Digest && plan.Quotas[CrewA].Total == 20000 && plan.Quotas[CrewB].Total == 12000 &&
            plan.Points[1].Crew == CrewA && plan.Points[2].Crew == CrewA && plan.Points[3].Crew == CrewB && !plan.Points.ContainsKey(4),
            "Stock rounding, crew point count or deterministic nearest assignment changed.");
        Check(CrewExtractionPlan.Assign(Origins, Sites.Take(2)) is null &&
            CrewExtractionPlan.Assign(Origins, [.. Sites, Sites[0]]) is null &&
            CrewExtractionPlan.Assign([Origins[0], Origins[1] with { Quota = default }], Sites) is null,
            "An undersupplied layout or missing origin obligation was accepted.");
        var quotas = new[] { new CrewQuota(2, 100), new CrewQuota(1, 120) };
        Check(!CrewExtractionPlan.CanFundBoth(quotas, [320]) && !CrewExtractionPlan.CanFundBoth(quotas, [175, 175]) &&
            CrewExtractionPlan.CanFundBoth(quotas, [50, 70, 200]) && CrewExtractionPlan.CanFundBoth(quotas, [42, 60, 65, 165]),
            "Generation accepted value that cannot fund both crews or rejected a viable indivisible split.");
        var ledger = NewLedger();
        Check(ledger.Objective(CrewA) is { Points: 2, Quota: 20000 } && ledger.Objective(CrewB) is { Points: 1, Quota: 12000 } &&
            ledger.Objective(Guid.NewGuid()) == default && !ledger.CanControl(1, MemberB) && ledger.CanControl(3, MemberB),
            "An objective or button permission escaped the assigned crew.");
    }

    public static void OpenAtStart()
    {
        var plan = CrewExtractionPlan.Assign([Origins[0] with { Quota = new CrewQuota(1, 10_000) }, Origins[1]], Sites)!;
        var ledger = new CrewExtractionLedger(plan, new Dictionary<Guid, Guid> { [MemberA] = CrewA, [MemberB] = CrewB }, MemberA, openFirst: true);
        var own = ledger.Objective(CrewA).ActivePoint;
        var rival = ledger.Objective(CrewB).ActivePoint;
        Check(own != rival && ledger.Phase(own) == CrewExtractionPhase.Open && ledger.Phase(rival) == CrewExtractionPhase.Open,
            "Both crews must start with a distinct open pad before any control packet.");
        Check(!Apply(ledger, rival, CrewExtractionAction.Cancel, MemberA) &&
            Apply(ledger, rival, CrewExtractionAction.Sample, amount: 12_500) &&
            Apply(ledger, rival, CrewExtractionAction.Sample, amount: 4_000) &&
            !Apply(ledger, rival, CrewExtractionAction.Reserve, loot: [new(40, 4000)]) &&
            ledger.Objective(CrewB).VisibleHaul == 4_000 && ledger.Objective(CrewA).VisibleHaul == 0,
            "Moving goods into or out of a rival pad must change only that rival's uncredited haul.");
        Check(Apply(ledger, rival, CrewExtractionAction.Reserve, loot: [new(41, 12_500)]) &&
            Apply(ledger, rival, CrewExtractionAction.Credit) && ledger.Objective(CrewB) is { Ready: true, Banked: 12_500 } &&
            ledger.Objective(CrewA) is { Ready: false, Credited: 0 }, "The pad owner must receive all credit regardless of who placed the cargo.");
    }

    public static void ReservedOpeningPads()
    {
        var first = new Dictionary<Guid, int> { [CrewA] = 4, [CrewB] = 3 };
        var plan = CrewExtractionPlan.Assign(Origins, Sites, openingPoints: first);
        Check(plan is not null && plan.Points[4].Crew == CrewA && plan.Points[3].Crew == CrewB &&
            plan.Points.ContainsKey(1), "A reserved opening point must count toward its crew's quota even when another point is nearer.");
        var ledger = new CrewExtractionLedger(plan!, new Dictionary<Guid, Guid> { [MemberA] = CrewA, [MemberB] = CrewB }, MemberA, openFirst: true);
        Check(ledger.Objective(CrewA).ActivePoint == 4 && ledger.Objective(CrewB).ActivePoint == 3 &&
            ledger.Phase(1) == CrewExtractionPhase.Available, "The same-room pads must start open before any lower-numbered extra pad.");
        Check(CrewExtractionPlan.Assign(Origins, Sites, (_, site) => site.View == 4 ? null : 1, first) is null &&
            CrewExtractionPlan.Assign(Origins, Sites, openingPoints: new Dictionary<Guid, int> { [CrewA] = 4, [CrewB] = 4 }) is null,
            "A blocked or duplicated opening pad must reject the shared layout.");
    }

    public static void ReachableAssignments()
    {
        var origins = new[] { Origins[0] with { Quota = new CrewQuota(1, 1000) }, Origins[1] };
        var two = Sites.Take(2).ToArray();
        long? OnlyOneExit(CrewExtractionOrigin crew, ExtractionSite site) =>
            site.View == 1 ? crew.Crew == CrewA ? 1 : 2 : crew.Crew == CrewA ? 3 : null;
        var forced = CrewExtractionPlan.Assign(origins, two, OnlyOneExit);
        Check(forced is not null && forced.Points[1].Crew == CrewB && forced.Points[2].Crew == CrewA,
            "The nearest allocation took the other crew's only reachable point.");
        Check(CrewExtractionPlan.Assign(origins, two, (crew, _) => crew.Crew == CrewB ? null : 1) is null,
            "An unreachable crew was assigned someone else's route.");

        var accepted = 0;
        var rejected = 0;
        for (var seed = 0; seed < 128; seed++)
        {
            var random = new Random(seed);
            var countA = random.Next(1, 4);
            var countB = random.Next(1, 4);
            var candidates = Enumerable.Range(1, random.Next(2, 9)).Select(view => new ExtractionSite(view, default)).ToArray();
            var costs = candidates.ToDictionary(site => site.View, _ =>
                new long?[] { random.Next(3) == 0 ? null : random.Next(1, 20), random.Next(3) == 0 ? null : random.Next(1, 20) });
            var crews = new[] { Origins[0] with { Quota = new CrewQuota(countA, 700) }, Origins[1] with { Quota = new CrewQuota(countB, 950) } };
            long? Cost(CrewExtractionOrigin crew, ExtractionSite site) => costs[site.View][crew.Crew == CrewA ? 0 : 1];

            long? Cheapest(int index, int a, int b)
            {
                if (a == 0 && b == 0)
                    return 0;
                if (index == candidates.Length)
                    return null;
                var options = new[]
                {
                    Cheapest(index + 1, a, b),
                    a > 0 && Cost(crews[0], candidates[index]) is { } first ? first + Cheapest(index + 1, a - 1, b) : null,
                    b > 0 && Cost(crews[1], candidates[index]) is { } second ? second + Cheapest(index + 1, a, b - 1) : null
                };
                return options.Min();
            }

            var result = CrewExtractionPlan.Assign(crews, candidates, Cost);
            var reordered = CrewExtractionPlan.Assign(crews.Reverse(), candidates.Reverse(), Cost);
            var expected = Cheapest(0, countA, countB);
            Check(result?.Digest == reordered?.Digest && result?.Points.Values.Sum(point => costs[point.View][point.Crew == CrewA ? 0 : 1]) == expected,
                $"Determinism or the minimum reachable allocation differed on seed {seed}.");
            if (result is null)
                rejected++;
            else
            {
                Check(result.Points.Values.Count(point => point.Crew == CrewA && point.Goal == 700) == countA &&
                    result.Points.Values.Count(point => point.Crew == CrewB && point.Goal == 950) == countB,
                    $"A crew's exact point count or per-point quota changed on seed {seed}.");
                accepted++;
            }
        }
        Check(accepted > 0 && rejected > 0, "The synthetic sweep missed either a rejection or a viable allocation.");
        Console.WriteLine($"  Seeded route fixtures 128 total, {accepted} viable and {rejected} rejected.");
    }

    public static void Settlement()
    {
        var ledger = NewLedger();
        Check(!Apply(ledger, 1, CrewExtractionAction.Open, MemberB) && Apply(ledger, 1, CrewExtractionAction.Open, MemberA) &&
            !Apply(ledger, 2, CrewExtractionAction.Open, MemberA) && Apply(ledger, 3, CrewExtractionAction.Open, MemberB),
            "Independent crews could not open simultaneously, or a rival opened someone else's pad.");
        Check(Apply(ledger, 1, CrewExtractionAction.Sample, amount: 13500) && Apply(ledger, 1, CrewExtractionAction.Sample, amount: 2000) &&
            !Apply(ledger, 1, CrewExtractionAction.Reserve, loot: [new(20, 2000)]) &&
            ledger.Objective(CrewB).VisibleHaul == 0 && ledger.Objective(CrewA).Credited == 0,
            "Last-second removal or damage was counted toward the other crew or permanently credited.");
        Check(!Apply(ledger, 1, CrewExtractionAction.Cancel, MemberB) && Apply(ledger, 1, CrewExtractionAction.Cancel, MemberA) &&
            ledger.Objective(CrewA).ActivePoint == 0 && ledger.Objective(CrewB).ActivePoint == 3 &&
            Apply(ledger, 1, CrewExtractionAction.Open, MemberA), "Cancellation affected the wrong crew.");
        Check(Apply(ledger, 1, CrewExtractionAction.Reserve, loot: [new(70, 8500), new(71, 4500, true)]) &&
            !Apply(ledger, 3, CrewExtractionAction.Reserve, loot: [new(70, 13000)]) && !ledger.Settled &&
            !Apply(ledger, 1, CrewExtractionAction.Credit) && !Apply(ledger, 1, CrewExtractionAction.Credit, amount: 3000, surplus: 70),
            "A physical load was double-claimed or booked without its surplus receipt.");
        Check(!ledger.Consumed(1, item => item.View == 70) && ledger.Consumed(1, _ => true) &&
            !ledger.CanCredit(1, new ExtractionLoot(92, 2999)) && !ledger.CanCredit(1, new ExtractionLoot(92, 3000, true)) &&
            ledger.CanCredit(1, new ExtractionLoot(92, 3000)),
            "The native credit gate accepted partial removal, an incorrect bag amount or the wrong object type.");
        Check(Apply(ledger, 3, CrewExtractionAction.Reserve, loot: [new(91, 12000)]) &&
            Apply(ledger, 3, CrewExtractionAction.Credit) && ledger.Objective(CrewB) is { Ready: true, Credited: 12000, Banked: 12000 } &&
            ledger.Objective(CrewA).Banked == 0, "Exact goal on one pad credited the other crew.");
        Check(Apply(ledger, 1, CrewExtractionAction.Credit, amount: 3000, surplus: 92) &&
            ledger.Objective(CrewA) is { Ready: false, Credited: 10000, Banked: 10000 } && !ledger.Claimed(71) &&
            !Apply(ledger, 1, CrewExtractionAction.Credit, amount: 3000, surplus: 92),
            "A physical bag paid twice or a drained reusable box stayed locked.");
        Check(Apply(ledger, 2, CrewExtractionAction.Open, MemberA) &&
            Apply(ledger, 2, CrewExtractionAction.Reserve, loot: [new(71, 8100, true), new(92, 3000)]) &&
            Apply(ledger, 2, CrewExtractionAction.Credit) &&
            ledger.Objective(CrewA) is { Ready: true, Credited: 20000, Banked: 21100 } && ledger.Settled,
            "The final pad did not bank surplus separately from quota or failed to accept a physical bag and refilled box.");
    }

    public static void TramBonus()
    {
        var host = NewLedger();
        var peer = NewLedger();
        const int point = CrewExtractionPacket.BonusPoint;
        var first = new ExtractionLoot[] { new(401, 6_750) };
        var second = new ExtractionLoot[] { new(402, 13_400) };

        void Both(CrewExtractionAction action, Guid actor, ExtractionLoot[]? cargo = null)
        {
            var packet = Packet(host, point, action, actor, loot: cargo);
            Check(host.Accept(MemberA, packet) && peer.Accept(MemberA, CrewExtractionPacket.Decode(packet.Encode())!),
                "A valid carriage event did not replicate on both peers.");
        }

        Both(CrewExtractionAction.TramReserve, MemberA, first);
        Check(!host.CanReserveTram(MemberB, first) && !host.CanReserveTram(MemberA, second) &&
            !host.CanReserveBonus(MemberB, second) && !host.TramPaid(MemberA),
            "The tram accepted already claimed cargo, duplicate carriages or a simultaneous Weighted room.");
        Both(CrewExtractionAction.TramReserve, MemberB, second);
        Check(host.TramConsumed(MemberA, item => item.View == 401) && !host.TramConsumed(MemberB, item => item.View == 401),
            "Consumption evidence must belong to the carriage being credited.");
        Both(CrewExtractionAction.TramCredit, MemberA);
        Check(!host.Settled && host.TramPaid(MemberA) && host.Objective(CrewA).Banked == 6_750 && host.Objective(CrewB).Banked == 0,
            "One carriage credited the wrong crew or settled the second carriage early.");
        Both(CrewExtractionAction.TramCredit, MemberB);
        Check(host.Settled && !Apply(host, point, CrewExtractionAction.TramCredit, MemberA) &&
            host.Objective(CrewA) is { Complete: 0, Banked: 6_750 } && host.Objective(CrewB) is { Complete: 0, Banked: 13_400 } &&
            host.CheckpointDigest() == peer.CheckpointDigest(), "Tram payouts should be independent, replay-safe and match across peers.");
    }

    public static void WeightedBonus()
    {
        var host = NewLedger();
        var peer = NewLedger();
        var lift = CrewExtractionPacket.BonusPoint;
        var cargo = new ExtractionLoot[] { new(301, 8_500), new(302, 7_750) };
        var reserve = Packet(host, lift, CrewExtractionAction.BonusReserve, MemberB, loot: cargo);
        Check(!host.Accept(MemberB, reserve) && host.Accept(MemberA, reserve) &&
            peer.Accept(MemberA, CrewExtractionPacket.Decode(reserve.Encode())!) &&
            host.BonusCrew == CrewB && !host.Settled && host.Objective(CrewB).Banked == 0,
            "The host must reserve a bonus for the activating rival crew before crediting it.");
        Check(!host.BonusConsumed(item => item.View == 301) && host.BonusConsumed(_ => true) &&
            !host.CanReserveBonus(MemberA, [new(303, 2_000)]) && host.Claimed(301),
            "A partial removal, reassignment or duplicate cargo claim escaped the bonus reservation.");
        var credit = Packet(host, lift, CrewExtractionAction.BonusCredit);
        Check(host.Accept(MemberA, credit) && peer.Accept(MemberA, CrewExtractionPacket.Decode(credit.Encode())!) &&
            !peer.Accept(MemberA, credit) && !Apply(host, lift, CrewExtractionAction.BonusCredit) &&
            host.Objective(CrewA) is { Points: 2, Complete: 0, Credited: 0, Banked: 0 } &&
            host.Objective(CrewB) is { Points: 1, Complete: 0, Ready: false, Credited: 0, Banked: 16_250 } &&
            host.Settled && host.CheckpointDigest() == peer.CheckpointDigest(),
            "The bonus changed a required extractor count or failed to pay the activating crew exactly once.");
        Check(Apply(host, 3, CrewExtractionAction.Open, MemberB) &&
            !Apply(host, 3, CrewExtractionAction.Reserve, loot: [new(301, 12_000)]) &&
            Apply(host, 3, CrewExtractionAction.Reserve, loot: [new(304, 12_000)]) &&
            Apply(host, 3, CrewExtractionAction.Credit) &&
            host.Objective(CrewB) is { Points: 1, Complete: 1, Ready: true, Credited: 12_000, Banked: 28_250 },
            "A regular chute must keep its quota and cannot settle the lift's cargo again.");
    }

    public static void DrawerShipments()
    {
        var host = NewLedger();
        var peer = NewLedger();
        const int point = CrewExtractionPacket.BonusPoint;
        const int factor = 15 * CrewExtractionPacket.FullPayout;
        ExtractionLoot[] first = [new(601, 250), new(602, 250)];
        ExtractionLoot[] second = [new(603, 1_000), new(604, 500)];

        Check(!host.CanStartShipment(MemberB, 1) && host.CanStartShipment(MemberB, 0) &&
            !host.CanReserveShipment(MemberB, 0, first, CrewExtractionPacket.MaximumPayoutFactor + 1) &&
            !host.CanReserveShipment(MemberB, 0, [new(605, 8_000_000)], factor) &&
            !Packet(host, point, CrewExtractionAction.ShipmentReserve, MemberB, factor, -1, first).Valid,
            "Shipment eligibility accepted a skipped sequence, overflowing factor or invalid cargo value.");

        Replicate(CrewExtractionAction.ShipmentReserve, 0, MemberB, factor, first);
        Check(host.ShipmentCrew(0) == CrewB && host.ShipmentDollars(0) == 7_500 && host.Claimed(601) && host.Claimed(602) &&
            !host.CanReserveShipment(MemberB, 1, second, factor) && !host.CanReserveBonus(MemberA, second) &&
            !host.CanReserveTram(MemberA, second) && !host.Promote(MemberB, 2) && host.Objective(CrewB).Banked == 0 &&
            !host.ShipmentConsumed(0, item => item.View == 601) && host.ShipmentConsumed(0, _ => true),
            "The first drawer did not reserve its real items, fence settlement or block a second outstanding drawer.");
        Replicate(CrewExtractionAction.ShipmentCredit, 0);
        Check(host.Settled && host.ShipmentPaid(0) && host.NextShipmentSequence == 1 && !host.CanStartShipment(MemberA, 1) &&
            !host.CanReserveShipment(MemberB, 1, first, factor) && host.CanReserveShipment(MemberB, 1, second, factor),
            "A paid shipment lost its owner or allowed a rival, a replay or a repeated item to take the next drawer.");

        Replicate(CrewExtractionAction.ShipmentReserve, 1, MemberB, factor, second);
        Check(!Apply(host, point, CrewExtractionAction.ShipmentCredit, surplus: 0) && host.ShipmentConsumed(1, _ => true),
            "A paid drawer index could incorrectly complete a later drawer.");
        Replicate(CrewExtractionAction.ShipmentCredit, 1);
        Check(host.Settled && host.Objective(CrewB) is { Banked: 30_000, Credited: 0, Complete: 0 } &&
            host.Objective(CrewA).Banked == 0 && host.CheckpointDigest() == peer.CheckpointDigest(),
            "Drawer payouts diverged, paid a rival or changed required round quota.");

        Check(Apply(host, 3, CrewExtractionAction.Open, MemberB) &&
            !Apply(host, 3, CrewExtractionAction.Reserve, loot: [new(603, 12_000)]) &&
            Apply(host, 3, CrewExtractionAction.Reserve, loot: [new(606, 12_000)]) && Apply(host, 3, CrewExtractionAction.Credit),
            "Optional claims were reused by a mandatory extraction or interfered with its existing payout.");
        var truckA = Guid.NewGuid();
        var truckB = Guid.NewGuid();
        var roster = new EncounterRoster(Encounter, [(MemberA, CrewA), (MemberB, CrewB)], [(truckA, CrewA), (truckB, CrewB)]);
        var key = new DepartureKey(Encounter, truckB, Guid.NewGuid());
        var departure = Departure.CreateReplica(roster, key, host.Epoch);
        Check(departure.Apply(new DepartureEvent(key, host.Epoch, 1, DepartureEventKind.Latched)) == ApplyResult.Applied &&
            departure.Apply(new DepartureEvent(key, host.Epoch, 2, DepartureEventKind.Transition)) == ApplyResult.Applied,
            "Could not verify drawer payout in a departed crew's save receipt.");
        var origin = new OriginBoundary(CrewB, Guid.NewGuid(), MemberB, Guid.NewGuid(), 1, default, Origins[1].Quota);
        Check(host.Settlement(origin, departure) is { Valid: true, BankedDollars: 42_000, EarnedThousands: 41 },
            "The save receipt must floor each drawer's payout separately before adding it to the required payout.");

        void Replicate(CrewExtractionAction action, int sequence, Guid actor = default, int amount = 0, ExtractionLoot[]? loot = null)
        {
            var packet = Packet(host, point, action, actor, amount, sequence, loot);
            var decoded = CrewExtractionPacket.Decode(packet.Encode());
            Check(decoded is not null && decoded.Amount == amount && decoded.SurplusView == sequence &&
                decoded.Loot.SequenceEqual(loot ?? []) && !peer.Accept(MemberB, decoded) && host.Accept(MemberA, packet) &&
                peer.Accept(MemberA, decoded) && !peer.Accept(MemberA, decoded),
                "A drawer shipment did not round-trip its raw cargo and payout factor under the host's authority.");
        }
    }

    public static void ScaledTramBonus()
    {
        var host = NewLedger();
        var peer = NewLedger();
        const int point = CrewExtractionPacket.BonusPoint;
        const int factor = 12_500;
        ExtractionLoot[] first = [new(701, 6_751)];
        ExtractionLoot[] second = [new(702, 13_402)];
        Check(!Packet(host, point, CrewExtractionAction.TramScaledReserve, MemberA, -1, loot: first).Valid &&
            !host.CanReserveTram(MemberA, first, -1) && host.CanReserveTram(MemberA, first, factor),
            "A scaled carriage accepted an invalid factor or excluded a legitimate fractional multiplier.");
        Replicate(CrewExtractionAction.TramScaledReserve, MemberA, factor, first);
        Check(!host.CanReserveTram(MemberB, first, factor) && !host.CanStartShipment(MemberA, 0) && !host.Settled,
            "A competing carriage or drawer shared an existing tram claim.");
        Replicate(CrewExtractionAction.TramScaledReserve, MemberB, factor, second);
        Replicate(CrewExtractionAction.TramCredit, MemberB);
        Check(host.Objective(CrewA).Banked == 0 && host.Objective(CrewB).Banked == 16_752 && !host.Settled,
            "The second carriage credited the wrong crew or waited on the first carriage.");
        Replicate(CrewExtractionAction.TramCredit, MemberA);
        Check(host.Settled && host.Objective(CrewA) is { Banked: 8_438, Complete: 0, Credited: 0 } &&
            host.Objective(CrewB) is { Banked: 16_752, Complete: 0, Credited: 0 } &&
            host.CheckpointDigest() == peer.CheckpointDigest(),
            "The split carriage payouts changed quota, rounded incorrectly or diverged across replicas.");

        void Replicate(CrewExtractionAction action, Guid actor, int amount = 0, ExtractionLoot[]? loot = null)
        {
            var packet = Packet(host, point, action, actor, amount, loot: loot);
            Check(host.Accept(MemberA, packet) && CrewExtractionPacket.Decode(packet.Encode()) is { } decoded &&
                decoded.Loot.SequenceEqual(loot ?? []) && peer.Accept(MemberA, decoded) && !peer.Accept(MemberA, decoded),
                "A scaled tram event lost the original dollar values or replayed across peers.");
        }
    }

    public static void Replication()
    {
        var host = NewLedger();
        var peer = NewLedger();
        var first = Packet(host, 3, CrewExtractionAction.Open, MemberB);
        var encoded = first.Encode();
        foreach (var length in Enumerable.Range(0, encoded.Length))
            Check(CrewExtractionPacket.Decode(encoded[..length]) is null, "A truncated extraction packet decoded.");
        Check(CrewExtractionPacket.Decode([.. encoded, 0]) is null && !peer.Accept(MemberB, first) &&
            !peer.Accept(MemberA, first with { Sequence = 3 }), "Spoofed, reordered or oversized commands were accepted.");
        Check(host.Accept(MemberA, first) && peer.Accept(MemberA, CrewExtractionPacket.Decode(encoded)!) &&
            !peer.Accept(MemberA, first) && host.CheckpointDigest() == peer.CheckpointDigest(),
            "Peers did not reach the same checkpoint or applied a replay.");
        var reserved = Packet(host, 3, CrewExtractionAction.Reserve, loot: [new(100, 12000)]);
        var reserveBytes = reserved.Encode();
        reserveBytes[^1] = 2;
        Check(CrewExtractionPacket.Decode(reserveBytes) is null && host.Accept(MemberA, reserved) &&
            !host.Promote(MemberB, 2) && host.CheckpointDigest() != peer.CheckpointDigest(),
            "An unsettled or divergent checkpoint could have been promoted.");
        Check(peer.Accept(MemberA, CrewExtractionPacket.Decode(reserved.Encode())!) &&
            host.CheckpointDigest() == peer.CheckpointDigest(), "The received cargo receipt differed from the authority.");
        var paid = Packet(host, 3, CrewExtractionAction.Credit);
        Check(host.Accept(MemberA, paid) && peer.Accept(MemberA, paid) &&
            host.Promote(MemberB, 2) && peer.Promote(MemberB, 2) && !host.Promote(MemberB, 2) &&
            !peer.Accept(MemberA, Packet(peer, 1, CrewExtractionAction.Open, MemberA)) &&
            !peer.Accept(MemberB, Packet(peer, 1, CrewExtractionAction.Open, MemberA) with { Epoch = 1 }) &&
            peer.Accept(MemberB, Packet(peer, 1, CrewExtractionAction.Open, MemberA)) &&
            peer.Objective(CrewB) is { Ready: true, Banked: 12000 },
            "Releasing authority did not preserve credit or fence earlier commands.");

        var continued = NewLedger();
        Check(Apply(continued, 3, CrewExtractionAction.Open, MemberB) &&
            Apply(continued, 3, CrewExtractionAction.Sample, amount: 4500) && continued.Promote(MemberB, 2) &&
            continued.Objective(CrewB) is { ActivePoint: 3, VisibleHaul: 4500, Ready: false } &&
            continued.Accept(MemberB, Packet(continued, 3, CrewExtractionAction.Reserve, loot: [new(101, 12300)])) &&
            continued.Accept(MemberB, Packet(continued, 3, CrewExtractionAction.Credit)) &&
            continued.Objective(CrewB) is { Ready: true, Banked: 12300 } && continued.Objective(CrewA).Banked == 0,
            "The survivor lost its open point or changed the outgoing crew's tally after the handoff.");
    }

    public static void NativeBindings(string managed, string plugin)
    {
        using var installed = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Assembly-CSharp.dll"));
        using var compiled = AssemblyDefinition.ReadAssembly(plugin);
        var game = installed.MainModule;
        MethodDefinition Method(string type, string name) => game.GetType(type).Methods.Single(method => method.Name == name);
        MethodDefinition Iterator(string type, string name) =>
            ((TypeReference)Method(type, name).CustomAttributes.Single(attribute => attribute.AttributeType.Name == "IteratorStateMachineAttribute")
            .ConstructorArguments[0].Value).Resolve().Methods.Single(method => method.Name == "MoveNext");
        int Accesses(MethodDefinition method, OpCode opcode, string type, string field) => method.Body.Instructions.Count(instruction =>
            instruction.OpCode == opcode && instruction.Operand is FieldReference member && member.Name == field && member.DeclaringType.Name == type);
        bool Calls(MethodDefinition method, string type, string target) => method.Body.Instructions.Any(instruction =>
            instruction.Operand is MethodReference call && call.Name == target && call.DeclaringType.Name == type);

        Check(Accesses(Iterator("LevelGenerator", "TileGeneration"), OpCodes.Ldfld, "LevelGenerator", "ExtractionAmount") == 1 &&
            Accesses(Iterator("ValuableDirector", "SetupHost"), OpCodes.Stfld, "ValuableDirector", "totalMaxValue") == 3,
            "The pinned generator no longer exposes the extraction count and value budget patch sites.");
        var goal = Method("GoalUI", "Update");
        var haul = Method("HaulUI", "Update");
        var backtrack = Iterator("MapBacktrack", "Backtrack");
        Check(Accesses(goal, OpCodes.Ldfld, "RoundDirector", "extractionPoints") == 1 &&
            Accesses(goal, OpCodes.Ldfld, "RoundDirector", "extractionPointsCompleted") == 1 &&
            new[] { "currentHaul", "extractionHaulGoal", "extractionPointActive" }.All(field =>
                Accesses(haul, OpCodes.Ldfld, "RoundDirector", field) == 1) &&
            Accesses(backtrack, OpCodes.Ldfld, "RoundDirector", "allExtractionPointsCompleted") == 1 &&
            Accesses(backtrack, OpCodes.Ldfld, "RoundDirector", "extractionPointCurrent") == 2 &&
            Accesses(backtrack, OpCodes.Ldfld, "MapBacktrack", "truckDestination") == 1,
            "The pinned HUD or map could read an uncovered field.");
        Check(Calls(Method("Map", "GenerationTick"), "Map", "AddFloor") &&
            game.GetType("DirtFinderMapFloor").Fields.Single(field => field.Name == "MapObject").FieldType.Name == "MapObject" &&
            Calls(Method("Map", "AddFloor"), "Map", "MapObjectSetup") &&
            Calls(Method("PhysGrabObject", "DestroyPhysGrabObject"), "PhotonNetwork", "Destroy") &&
            Calls(Method("ItemValuableBox", "StateExtracting"), "ItemValuableBox", "UpdateValue") &&
            Accesses(Method("ValuableObject", "DollarValueSetLogic"), OpCodes.Stfld, "ValuableObject", "dollarValueCurrent") == 2 &&
            Calls(Method("ExtractionPoint", "StateComplete"), "SemiFunc", "StatSetRunCurrency") &&
            Calls(Method("ExtractionPoint", "StateTaxReturn"), "ExtractionPoint", "SpawnTaxReturn"),
            "The pinned native map, destroy, box drain or payout path changed.");
        var screen = Method("TruckScreenText", "TypingUpdate");
        Check(Accesses(screen, OpCodes.Ldflda, "RoundDirector", "extractionPoints") == 1 &&
            Accesses(screen, OpCodes.Ldfld, "RoundDirector", "haulGoal") == 1 &&
            Calls(Method("TruckScreenText", "ChatMessageLevel"), "SemiFunc", "PlayersAllInTruck") &&
            Calls(Method("ItemTracker", "ExtractionTarget"), "SemiFunc", "ExtractionPointGetNearestNotActivated") &&
            Calls(Iterator("TruckDoor", "DelayedStart"), "SemiFunc", "ExtractionPointGetNearest") &&
            game.GetType("ItemValuableBox").Fields.Single(field => field.Name == "claimedValuables").IsStatic,
            "The pinned truck screen, extraction tracker or box ownership contract changed.");
        var surplusPath = compiled.MainModule.GetType("Rivals.Plugin.StockCrewExtraction").Fields.Single(field => field.Name == "SurplusPath").Constant;
        Check(Method("ExtractionPoint", "SpawnTaxReturn").Body.Instructions.Any(instruction =>
            instruction.OpCode == OpCodes.Ldstr && Equals(instruction.Operand, surplusPath)), "The pinned surplus bag resource path changed.");
    }

    private static CrewExtractionLedger NewLedger() => new(CrewExtractionPlan.Assign(Origins, Sites)!,
        new Dictionary<Guid, Guid> { [MemberA] = CrewA, [MemberB] = CrewB }, MemberA);

    private static bool Apply(CrewExtractionLedger ledger, int point, CrewExtractionAction action, Guid actor = default,
        int amount = 0, int surplus = 0, ExtractionLoot[]? loot = null) =>
        ledger.Accept(MemberA, Packet(ledger, point, action, actor, amount, surplus, loot));

    private static CrewExtractionPacket Packet(CrewExtractionLedger ledger, int point, CrewExtractionAction action, Guid actor = default,
        int amount = 0, int surplus = 0, ExtractionLoot[]? loot = null) =>
        new(Encounter, Room, ledger.Epoch, ledger.Revision + 1, point, action, actor, amount, surplus, loot ?? []);

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
