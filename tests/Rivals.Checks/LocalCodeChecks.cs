using Rivals.Rules;

internal static class LocalCodeChecks
{
    public static void CodeCreatesTwoRunOffer()
    {
        var root = Directory.CreateDirectory(Path.Combine(TransferChecks.FixtureRoot, "local-codes-" + Guid.NewGuid().ToString("N"))).FullName;
        var code = LocalLobbyPool.NormalizeCode("rivals-a341981def67")!;
        Need(code == "RIVALS-A341981DEF67" && LocalLobbyPool.NormalizeCode("../rivals-a341981def67") is null &&
            Enumerable.Range(0, 100).All(roll => LocalLobbyPool.AllowsEncounter(100, roll) && !LocalLobbyPool.AllowsEncounter(0, roll)) &&
            Enumerable.Range(0, 100).Count(roll => LocalLobbyPool.AllowsEncounter(35, roll)) == 35,
            "Code validation or the configurable percent boundary failed.");
        var directory = Directory.CreateDirectory(Path.Combine(root, code)).FullName;
        var otherCode = Directory.CreateDirectory(Path.Combine(root, "RIVALS-B341981DEF67")).FullName;
        var compatibility = new string('A', 64);
        var now = DateTimeOffset.UnixEpoch.AddHours(1);
        LocalLobbyRegistration NewLobby(string user, int tier)
        {
            var owner = Guid.NewGuid();
            return new LocalLobbyRegistration(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), owner, "private",
                new StockMissionSpec("Stock map", tier), new Dictionary<Guid, string> { [owner] = user });
        }

        var a = NewLobby("stock-user-a", 1);
        var b = NewLobby("stock-user-b", 10);
        var c = NewLobby("stock-user-c", 3);
        var reject = NewLobby("different-build", 4);
        var pool = new FixtureShopPool(directory, compatibility);
        var writerA = new LocalLobbyPool(directory, compatibility);
        var writerB = new LocalLobbyPool(directory, compatibility);
        Need(writerA.Publish(a, now) && new LocalLobbyPool(otherCode, compatibility).Publish(b, now) &&
            new LocalLobbyPool(directory, new string('B', 64)).Publish(reject, now), "A test lobby could not publish its roster.");
        pool.Refresh(now);
        Need(!pool.Eligible(a.Members[a.Owner]).Any(), "A separate code or incompatible build entered the same lobby pool.");
        Need(writerB.Publish(b, now) && writerB.Publish(c, now), "The second process could not publish to the matching code.");
        pool.Refresh(now);
        var userA = a.Members[a.Owner];
        var userB = b.Members[b.Owner];
        var userC = c.Members[c.Owner];
        var left = pool.Eligible(userA).Select(invite => invite.Encounter).ToArray();
        var right = pool.Eligible(userB).Select(invite => invite.Encounter).ToArray();
        Need(left.Length == 2 && right.Length == 2, "Eligible pairs were not discovered before the shops exited.");
        Need(pool.RegisterExit(userB, Guid.NewGuid(), right, now.AddSeconds(10), now) &&
            pool.RegisterExit(userA, Guid.NewGuid(), left, now.AddSeconds(10), now.AddSeconds(1)) &&
            pool.RegisterExit(userC, Guid.NewGuid(), pool.Eligible(userC).Select(invite => invite.Encounter).ToArray(),
                now.AddSeconds(10), now.AddSeconds(2)), "The local stock exits could not be queued.");
        var invitation = pool.Match(userA);
        Need(invitation is not null && invitation.Encounter == pool.Match(userB)?.Encounter && pool.Match(userC) is null &&
            invitation.Mission == new StockMissionSpec("Stock map", 6), "The first two stock shop exits did not form the match.");
        foreach (var party in invitation!.Parties)
        {
            var proof = OriginCheckpoint.Capture(party, party.SaveAuthority, invitation.OriginRooms[party.Id],
                () => new RunSaveStamp(compatibility, compatibility), new CrewQuota(1, 10000),
                new MissionBudget(5, 25000, 1, 0, 0, 5, 5, 4, 2, 2, 1, 1));
            var process = Guid.NewGuid();
            var room = party.Id == a.Party ? new string('C', 64) : new string('D', 64);
            Need(invitation.PublishReady(party.SaveAuthority, process, room, proof) &&
                invitation.PublishArmed(party.SaveAuthority, process), "The code-derived run seal could not be armed.");
        }
        Need(invitation.ReadyOffer(now, out var origins) is not null && origins.Select(origin => origin.OriginRoom)
            .ToHashSet().SetEquals([a.Origin, b.Origin]) && invitation.AllArmed(now),
            "The code route did not reach the existing two-origin transfer quorum.");
    }

    private static void Need(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
