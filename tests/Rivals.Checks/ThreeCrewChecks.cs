using Rivals.Rules;

internal static class ThreeCrewChecks
{
    public static void PrivateCode()
    {
        var now = DateTimeOffset.UnixEpoch.AddHours(2);
        var build = new string('A', 64);
        InternetLobby Crew(int index)
        {
            var owner = (ulong)(100 + 10 * index);
            return new InternetLobby(new string((char)('B' + index), 64), "us", owner, new StockMissionSpec("Museum", index + 1),
                Enumerable.Range(0, 6).Select(member => new InternetLobbySeat(owner + (ulong)member, $"crew-{index}-{member}")).ToArray());
        }
        var crews = new[] { Crew(0), Crew(1), Crew(2) };
        var code = InternetLobbyCode.Create(crews[0].Owner, 3);
        Need(InternetLobbyCode.Parse(code.ToString()) == code && InternetLobbyCode.Parse(code.ToString()[..^2] + "-4") is null,
            "The invite code must carry the configured crew count and reject unsupported values.");
        var coordinator = new InternetLobbyCoordinator(code, build, waitForPrivateCrews: true);
        var launches = crews.ToDictionary(crew => crew.Owner, _ => new InternetQueueExit(Guid.NewGuid(), 1));
        void SendCrew(InternetLobby crew, DateTimeOffset at)
        {
            foreach (var member in crew.Seats)
                Need(coordinator.Submit(member.Steam, new InternetLobbyReport(code.Secret, build, crew,
                    member.Steam == crew.Owner ? launches[crew.Owner] : null), at), "The private crew report must authenticate.");
        }
        SendCrew(crews[0], now);
        SendCrew(crews[1], now);
        SendCrew(crews[0], now.AddSeconds(10));
        SendCrew(crews[1], now.AddSeconds(10));
        Need(coordinator.StateFor(crews[0].Owner, now.AddSeconds(10)) is { Status: InternetLobbyStatus.Waiting },
            "A three-crew code must keep waiting when only two crews have joined and started.");
        SendCrew(crews[2], now.AddSeconds(10));
        var state = InternetLobbyWire.DecodeState(InternetLobbyWire.Encode(coordinator.StateFor(crews[0].Owner, now.AddSeconds(10))!));
        Need(state is { Status: InternetLobbyStatus.Matched } &&
            FixtureInvitation.Parse(state.Plan, build, now.AddSeconds(10)) is { Parties.Count: 3, Approved.Count: 18 },
            "All three full crews must receive one shared invitation after the third crew starts.");
    }

    public static void GroupSwaps()
    {
        var players = Enumerable.Range(1, RivalCrewRoster.Capacity).Select(index =>
            new RivalCrewSeat((ulong)index, $"seat-{index}", (index - 1) / RivalCrewRoster.CrewCapacity));
        var roster = RivalCrewRoster.Create(players)!;
        Need(RivalCrewRoster.Decode(roster.Encode())!.Seats.SequenceEqual(roster.Seats), "The recruiting roster must round trip.");
        Need(roster.ApplyRequests(new Dictionary<ulong, int> { [2] = 1 }, locked: false).Seats.SequenceEqual(roster.Seats),
            "A single request must not overfill a crew.");
        var requests = new Dictionary<ulong, int> { [1] = 2, [2] = 1, [8] = 0 };
        var next = roster.ApplyRequests(requests, locked: true, new ulong[] { 1, 7, 13 });
        Need(next.Seats.Single(seat => seat.Steam == 2).Crew == 1 && next.Seats.Single(seat => seat.Steam == 8).Crew == 0 &&
            next.Seats.Single(seat => seat.Steam == 1).Crew == 0 && roster.Seats.Single(seat => seat.Steam == 2).Crew == 0,
            "A next-transition swap must apply together, leave the original roster intact and retain the captain's save assignment.");
    }

    public static void ThreeCrewExtraction()
    {
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        var quotas = new[] { new CrewQuota(1, 150), new CrewQuota(2, 100), new CrewQuota(1, 120) };
        var origins = ids.Select((id, index) => new CrewExtractionOrigin(id, quotas[index], new ExtractionPosition(index * 1000, 0, 0))).ToArray();
        var sites = Enumerable.Range(1, 4).Select(index => new ExtractionSite(index, new ExtractionPosition(index * 500, 0, 0))).ToArray();
        var openings = ids.Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => pair.index + 1);
        var plan = CrewExtractionPlan.Assign(origins, sites, openingPoints: openings);
        Need(plan is { Points.Count: 4 } && ids.All(crew => plan.Points[openings[crew]].Crew == crew) &&
            plan.Digest == CrewExtractionPlan.Assign(origins.Reverse(), sites.Reverse(), openingPoints: openings)?.Digest,
            "Each crew needs its own deterministically allocated opening and enough points for its quota.");
        Need(CrewExtractionPlan.CanFundCrews(quotas, [200, 150, 120]) &&
            !CrewExtractionPlan.CanFundCrews(quotas, [470]) && !CrewExtractionPlan.CanFundCrews(quotas, [235, 235]),
            "Three crew quotas must be funded by three disjoint loot totals.");
    }

    private static void Need(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
