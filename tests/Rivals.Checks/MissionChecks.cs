using Rivals.Rules;

internal static class MissionChecks
{
    public static void ExitOrder()
    {
        var now = DateTimeOffset.UnixEpoch;
        var compatibility = new string('A', 64);
        var one = (Owner: Guid.NewGuid(), Party: Guid.NewGuid(), User: "captain-one");
        var two = (Owner: Guid.NewGuid(), Party: Guid.NewGuid(), User: "captain-two");
        var three = (Owner: Guid.NewGuid(), Party: Guid.NewGuid(), User: "captain-three");

        void Trial(bool firstExpires)
        {
            var root = Directory.CreateDirectory(Path.Combine(TransferChecks.FixtureRoot, $"shop-order-{Guid.NewGuid():N}")).FullName;
            var earlier = Write("z-earlier-exit", two);
            var later = Write("a-later-exit", three);
            var peers = Enumerable.Range(0, 3).Select(_ => new FixtureShopPool(root, compatibility)).ToArray();
            foreach (var pool in peers)
                pool.Refresh(now);
            Check(peers[0].Eligible(one.User).Count() == 2 && peers[0].Match(one.User) is null,
                "Passive shop discovery reserved a lobby before anyone left.");
            Check(!peers[1].RegisterExit(two.User, Guid.NewGuid(), [later], now.AddSeconds(10), now),
                "An ineligible lobby entered a rival invitation.");
            Check(peers[1].RegisterExit(two.User, Guid.NewGuid(), [earlier], now.AddSeconds(firstExpires ? 2 : 10), now),
                "The first stock exit did not queue.");
            Check(peers[2].RegisterExit(three.User, Guid.NewGuid(), [later], now.AddSeconds(11), now.AddSeconds(1)),
                "The second stock exit did not queue.");
            peers[2].PairExits(now.AddSeconds(1));
            Check(peers[0].Match(one.User) is null, "A one-sided queue formed a match.");
            Check(peers[0].RegisterExit(one.User, Guid.NewGuid(), [later, earlier], now.AddSeconds(13), now.AddSeconds(3)),
                "The last stock exit did not queue.");
            peers[1].PairExits(now.AddSeconds(3));
            var winner = firstExpires ? later : earlier;
            Check(peers.All(pool => pool.Match(one.User)?.Encounter == winner) &&
                peers[0].Match(firstExpires ? two.User : three.User) is null,
                "Matching ignored shop exit order, timed-out lobbies or exclusive pairing.");

            Guid Write(string folderName, (Guid Owner, Guid Party, string User) other)
            {
                var folder = Directory.CreateDirectory(Path.Combine(root, folderName)).FullName;
                var encounter = Guid.NewGuid();
                File.WriteAllLines(Path.Combine(folder, "rivals-invitation.tsv"),
                [
                    $"RIVALS1\t{encounter:N}\t{Guid.NewGuid():N}\t{one.Owner:N}\t60\tprivate",
                    "MAP\tLevel - Arctic\t4",
                    $"PARTY\t{one.Party:N}\t{Guid.NewGuid():N}\t{Guid.NewGuid():N}\t{one.Owner:N}\t1",
                    $"PARTY\t{other.Party:N}\t{Guid.NewGuid():N}\t{Guid.NewGuid():N}\t{other.Owner:N}\t1",
                    $"PEER\t{one.Party:N}\t{one.Owner:N}\t{one.User}",
                    $"PEER\t{other.Party:N}\t{other.Owner:N}\t{other.User}"
                ]);
                return encounter;
            }
        }

        Trial(firstExpires: false);
        Trial(firstExpires: true);
    }

    public static void MissionQuorum()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var room = new PrivateRoom(Guid.NewGuid(), Guid.NewGuid(), "private", 2);
        var spec = new StockMissionSpec("Level - Arctic", 4);
        var gate = new SharedMissionQuorum(room, spec, [a, b]);
        var layout = new string('B', 64);
        Check(gate.BindAuthority(a) && !gate.BindAuthority(b) &&
            gate.Accept(a, gate.LoadedPacket) && !gate.ScenesLoaded &&
            !gate.Accept(b, gate.LoadedPacket with { Room = Guid.NewGuid() }) &&
            !gate.Accept(b, gate.LoadedPacket with { Digest = (spec with { Difficulty = 5 }).Digest(room) }) &&
            !gate.Accept(Guid.NewGuid(), gate.LoadedPacket), "Wrong map, room or participant passed the scene barrier.");
        Check(gate.Accept(b, gate.BoundPacket(layout)) && !gate.TruckReady && gate.Accept(b, gate.LoadedPacket) &&
            gate.ScenesLoaded && !gate.TruckReady && gate.Accept(a, gate.BoundPacket(layout)) && gate.TruckReady && !gate.Released,
            "Scene loading and agreed generated truck did not gate startup separately.");
        var release = gate.Packet(a, PrivateControlKind.MissionReleased)!.Value;
        Check(!gate.Accept(b, release) && gate.Accept(a, release) && gate.Released &&
            gate.Packet(b, PrivateControlKind.MissionRefused) is null && !gate.Accept(b, gate.BoundPacket(new string('F', 64))) &&
            gate.Released, "A rival could release the mission or a late packet could override accepted play.");
        var late = new SharedMissionQuorum(room, spec, [a, b]);
        Check(late.BindAuthority(a) && late.Accept(a, release) && !late.Released &&
            late.Accept(a, late.LoadedPacket) && late.Accept(b, late.LoadedPacket) &&
            late.Accept(a, late.BoundPacket(layout)) && late.Accept(b, late.BoundPacket(layout)) && late.Released,
            "A release from the master bypassed local geometry verification.");
        var conflict = new SharedMissionQuorum(room, spec, [a, b]);
        Check(conflict.BindAuthority(a) && conflict.Accept(a, conflict.LoadedPacket) && conflict.Accept(b, conflict.LoadedPacket) &&
            conflict.Accept(a, conflict.BoundPacket(layout)) && conflict.Accept(b, conflict.BoundPacket(new string('D', 64))) &&
            !conflict.Accept(b, conflict.BoundPacket(layout)) && !conflict.TruckReady && conflict.NeedsRollback,
            "Different generated layouts or a conflicting duplicate armed the truck.");
    }

    public static void OriginMissionQuorum()
    {
        var owner = Guid.NewGuid();
        var peer = Guid.NewGuid();
        var room = new PrivateRoom(Guid.NewGuid(), Guid.NewGuid(), "fixture", 2);
        var origin = new StockMissionSpec("Level - Arctic", 0);
        var quorum = new OriginSceneQuorum(room, owner, origin, [owner, peer]);
        var offer = quorum.Packet(PrivateControlKind.ShopOffered, origin.Asset);
        Check(PrivateControlPacket.Decode(offer.Encode()) == offer &&
            !quorum.Accept(owner, offer with { Shop = "Other mission" }) &&
            !quorum.Accept(owner, offer with { Level = 1 }) &&
            !quorum.Accept(owner, offer with { Room = Guid.NewGuid() }) &&
            quorum.Accept(owner, offer), "Recovery could change the origin map, run level or private room.");
        Check(quorum.Accept(owner, quorum.Packet(PrivateControlKind.ShopReady)) &&
            quorum.Accept(peer, quorum.Packet(PrivateControlKind.ShopReady)) && quorum.CanSendTravel &&
            quorum.Accept(owner, quorum.Packet(PrivateControlKind.ShopTravel)) &&
            quorum.Accept(peer, quorum.Packet(PrivateControlKind.ShopLoaded)) && !quorum.CanRelease &&
            quorum.Accept(owner, quorum.Packet(PrivateControlKind.ShopLoaded)) && quorum.CanRelease,
            "Recovery released without its full original crew.");
    }

    public static void SurvivorWitness()
    {
        var snapshot = new SurvivorWorldWitness(200, 201, Guid.NewGuid(), 150, 230, new(0, 0, 0), new(2, 0, 1));
        var layout = new string('A', 64);
        var mobile = snapshot with { CargoPosition = new(0.7f, 0, 0), EnemyPosition = new(2.2f, 0, 1) };
        Check(snapshot.Digest(layout) is { Length: 64 } && snapshot.Digest(layout) == mobile.Digest(layout) &&
            snapshot.Digest(layout) != (snapshot with { DamageValue = 151 }).Digest(layout) &&
            snapshot.Digest(layout) != mobile.Digest(new string('B', 64)), "World hash lost layout, identity or damage.");
        Check(!snapshot.ResumedFrom(snapshot, true) && !mobile.ResumedFrom(snapshot, false) &&
            !((mobile with { EnemyPosition = snapshot.EnemyPosition }).ResumedFrom(snapshot, true)) &&
            !(mobile with { Valuable = 202 }).ResumedFrom(snapshot, true) &&
            !(mobile with { Enemy = 204 }).ResumedFrom(snapshot, true) &&
            !(mobile with { Holder = Guid.NewGuid() }).ResumedFrom(snapshot, true) &&
            !(mobile with { DamageValue = 111 }).ResumedFrom(snapshot, true) &&
            mobile.ResumedFrom(snapshot, true),
            "Authority alone, a replaced object, changed damage or missing simulation movement passed continuity.");
    }

    private static void Check(bool condition, string detail)
    {
        if (!condition)
            throw new InvalidOperationException(detail);
    }
}
