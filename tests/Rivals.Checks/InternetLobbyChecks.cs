using Mono.Cecil;
using Rivals.Plugin;
using Rivals.Rules;

internal static class InternetLobbyChecks
{
    private static readonly string Build = new('A', 64);
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch.AddHours(1);
    private static readonly InternetLobby A = new(new string('C', 64), "us", 11, new StockMissionSpec("Stock map", 1), [new(11, "a"), new(12, "a-friend")]);
    private static readonly InternetLobby B = new(new string('D', 64), "us", 21, new StockMissionSpec("Stock map", 10), [new(21, "b")]);

    public static void JoinFeedback()
    {
        var missing = InternetJoinFeedback.Submit(null);
        Need(missing.Code is null && missing.Message.Contains("Paste") && InternetJoinFeedback.Submit("  ") == missing,
            "An empty Join input must ask for a code before contacting a peer.");
        var malformed = InternetJoinFeedback.Submit("obviously-invalid");
        Need(malformed.Code is null && malformed.Message.Contains("Invalid lobby code format") && malformed.Message != missing.Message,
            "Malformed input must show a format error before contacting a peer.");
        var code = InternetLobbyCode.Create(21);
        var valid = InternetJoinFeedback.Submit($" {code} ");
        Need(valid.Code == code && valid.Message.StartsWith("Connecting", StringComparison.Ordinal),
            "A correctly formatted code must lead to connecting feedback without claiming the host accepted it.");
        Need(InternetJoinFeedback.HostUnavailable(false).StartsWith("No response", StringComparison.Ordinal) &&
            InternetJoinFeedback.HostUnavailable(true).StartsWith("Lost contact", StringComparison.Ordinal) &&
            InternetJoinFeedback.Expired.Contains("expired"),
            "An unanswered connection, a lost host, and explicit expiration need separate feedback.");
    }

    public static void InviteDiagnostics()
    {
        var secret = Guid.NewGuid();
        var own = new InviteCompatibility(secret, Build, Build, "us", Guid.NewGuid());
        var peer = own with { Consent = Guid.NewGuid() };
        Need(InternetLobbyWire.DecodeInviteCompatibility(InternetLobbyWire.Encode(own)) == own &&
            own.Difference(peer with { GameBuild = new string('B', 64) })?.Contains("builds") == true &&
            own.Difference(peer with { Region = "eu" })?.Contains("regions") == true &&
            own.Difference(peer with { Fingerprint = new string('B', 64) })?.Contains("loadouts") == true,
            "A private invite probe should identify build, region and loadout differences without sending plugin names.");
        var remote = new InviteModList(secret, peer.Consent, own.Consent,
            [new("repo.rivals", "0.1.44", Build), new("their.example", "1.0", Build)]);
        var decoded = InternetLobbyWire.DecodeInviteMods(InternetLobbyWire.Encode(remote));
        Need(decoded?.Agreed(own, peer) == true && !decoded.Agreed(own with { Consent = Guid.Empty }, peer) &&
            !decoded.Agreed(own, peer with { Consent = Guid.NewGuid() }) &&
            !decoded.Agreed(own, peer with { Secret = Guid.NewGuid() }),
            "An invite catalog requires two current, matching consent tokens and the correct code.");
        var diffs = InviteModList.Differences(
            [new("repo.rivals", "0.1.43", Build), new("my.example", "1.0", Build)], decoded!.Plugins);
        Need(diffs.Length == 3 && diffs.Any(item => item.Contains("Only on your profile") && item.Contains("my.example")) &&
            diffs.Any(item => item.Contains("Only on their profile") && item.Contains("their.example")) &&
            diffs.Any(item => item.Contains("0.1.43") && item.Contains("0.1.44")) &&
            InternetLobbyWire.DecodeInviteMods(InternetLobbyWire.Encode(remote with { Plugins = [remote.Plugins[0], remote.Plugins[0]] })) is null,
            "An agreed comparison must identify missing and different versions and reject ambiguous catalogs.");
    }

    public static void BothCrewsArm()
    {
        // A teammate hosts the rendezvous. The stock authority of B leaves first.
        var code = InternetLobbyCode.Create(12);
        Need(InternetLobbyCode.Parse(" " + code.ToString().ToLowerInvariant() + " ") == code &&
            InternetLobbyCode.Parse("RIVALS-NET1-0-" + code.Secret.ToString("N")) is null,
            "The code did not preserve the Steam host and private token.");
        var router = new InternetLobbyCoordinator(code, Build);
        InternetLobbyReport Report(InternetLobby lobby, InternetQueueExit? exit = null) => new(code.Secret, Build, lobby, exit);
        bool Send(ulong steam, InternetLobbyReport report, int at = 0) =>
            InternetLobbyWire.DecodeReport(InternetLobbyWire.Encode(report)) is { } decoded &&
            router.Submit(steam, decoded, Start.AddSeconds(at));
        InternetLobbyState Snapshot(ulong steam, int at = 0) =>
            InternetLobbyWire.DecodeState(InternetLobbyWire.Encode(router.StateFor(steam, Start.AddSeconds(at))!))!;

        Need(!Send(99, Report(A)) && !Send(11, Report(A) with { Secret = Guid.NewGuid() }) &&
            !Send(11, Report(A) with { Compatibility = new string('F', 64) }),
            "A stranger, invalid code or different build enrolled.");
        Need(Send(11, Report(A)) && Send(21, Report(B)) && Snapshot(11).Status == InternetLobbyStatus.Waiting,
            "An incomplete Steam crew was advertised as eligible.");
        Need(Send(12, Report(A)) && Snapshot(12).Status == InternetLobbyStatus.Eligible &&
            !Send(12, Report(A, new InternetQueueExit(Guid.NewGuid(), 10))) &&
            Snapshot(21).Status == InternetLobbyStatus.Eligible, "A complete private lobby or its real stock owner was not recognized.");

        var aExit = new InternetQueueExit(Guid.NewGuid(), 10);
        var bExit = new InternetQueueExit(Guid.NewGuid(), 10);
        Need(Send(21, Report(B, bExit), 1) && Snapshot(12, 1).Status == InternetLobbyStatus.Eligible &&
            Send(11, Report(A, aExit), 2), "The second eligible mission launch could not pair.");
        var plan = Snapshot(21, 2);
        var trial = FixtureInvitation.Parse(plan.Plan, Build, Start.AddSeconds(2))!;
        Need(plan.Status == InternetLobbyStatus.Matched && plan.Plan == Snapshot(12, 2).Plan && trial.Approved[trial.Creator] == "b" &&
            trial.Mission == new StockMissionSpec("Stock map", 6) && !plan.Receipts.Any(),
            "The code did not lock the same private match, preserve exit order, or wait for native readiness.");

        InternetLobbyReport Ready(string user, InternetLobby lobby, InternetQueueExit? exit)
        {
            var member = trial.Approved.Single(entry => entry.Value == user).Key;
            var party = trial.Parties.Single(group => group.Members.Any(seat => seat.Id == member));
            var checkpoint = member == party.SaveAuthority ? OriginCheckpoint.Capture(party, member, trial.OriginRooms[party.Id],
                () => new RunSaveStamp(lobby.RoomSeal, Build), new CrewQuota(1, 10000),
                new MissionBudget(5, 25000, 1, 0, 0, 5, 5, 4, 2, 2, 1, 1)) : null;
            return Report(lobby, exit) with
            {
                Encounter = trial.Encounter,
                Ready = trial.CheckReadiness(member, Guid.NewGuid(), lobby.RoomSeal, checkpoint)
            };
        }

        var a = Ready("a", A, aExit);
        var friend = Ready("a-friend", A, null);
        var b = Ready("b", B, bExit);
        Need(!Send(21, b with { Ready = a.Ready }, 3) && !Send(21, b with { Encounter = Guid.NewGuid() }, 3) &&
            Send(21, b, 3) && Send(12, friend, 3) &&
            trial.ReadyOffer(Start.AddSeconds(3), Snapshot(12, 3).Receipts, out _) is null,
            "A foreign receipt or a partial crew armed the encounter.");
        Need(Send(11, a, 4), "The final origin save receipt was rejected.");
        var receipts = Snapshot(12, 4).Receipts;
        Need(trial.ReadyOffer(Start.AddSeconds(4), receipts, out var origins) is { } offer &&
            PrivateTransfer.Prepare(offer, trial.Creator, trial.Room, origins, Start.AddSeconds(4)) is not null,
            "Internet receipts could not start the same protected two-run Photon transfer.");
        Need(Send(11, a with { Armed = true }, 5) && Send(21, b with { Armed = true }, 5) &&
            Snapshot(21, 5).Status == InternetLobbyStatus.Matched &&
            Send(12, friend with { Armed = true }, 6) && Snapshot(21, 6).Status == InternetLobbyStatus.Released &&
            Snapshot(12, 6).Status == InternetLobbyStatus.Released &&
            router.AllParticipantsExcept(12).ToHashSet().SetEquals([11UL, 21UL]),
            "Release did not wait for every crew member.");
    }

    public static void ExpirationAndIsolation()
    {
        var code = InternetLobbyCode.Create(11);
        var a = new InternetLobbyReport(code.Secret, Build, A with { Seats = [new(11, "a")] });
        var b = new InternetLobbyReport(code.Secret, Build, B);
        var router = new InternetLobbyCoordinator(code, Build);
        Need(router.Submit(11, a, Start) && router.Submit(21, b with { Origin = B with { Region = "eu" } }, Start) &&
            router.StateFor(11, Start)?.Status == InternetLobbyStatus.DifferentRegion &&
            router.Submit(21, b with { Origin = B with { Mission = B.Mission with { Asset = "Other map" } } }, Start) &&
            router.StateFor(11, Start)?.Status == InternetLobbyStatus.DifferentMission,
            "Cross-region or mismatched mission lobbies were eligible.");
        a = a with { Exit = new InternetQueueExit(Guid.NewGuid(), 10) };
        b = b with { Exit = new InternetQueueExit(Guid.NewGuid(), 10) };
        Need(router.Submit(11, a, Start) && router.Submit(11, a, Start.AddSeconds(11)) &&
            router.Submit(21, b, Start.AddSeconds(11)) && router.StateFor(11, Start.AddSeconds(11))?.Status == InternetLobbyStatus.Eligible,
            "A retransmission extended an expired 10-second exit.");
        a = a with { Exit = new InternetQueueExit(Guid.NewGuid(), 10) };
        Need(router.Submit(11, a, Start.AddSeconds(12)) && router.StateFor(11, Start.AddSeconds(12))?.Status == InternetLobbyStatus.Matched,
            "A fresh exit did not produce an isolated match.");
        router.Disconnect(21);
        Need(router.StateFor(11, Start.AddSeconds(13))?.Status == InternetLobbyStatus.Expired,
            "A lost relay participant could release the other crew.");

        var valid = InternetLobbyWire.Encode(a);
        Need(InternetLobbyWire.DecodeReport(valid[..^1]) is null && InternetLobbyWire.DecodeState(valid) is null &&
            InternetLobbyWire.DecodeReport([.. valid, 0]) is null &&
            InternetLobbyWire.DecodeReport(new byte[InternetLobbyWire.MaxBytes + 1]) is null &&
            InternetLobbyWire.DecodeState(InternetLobbyWire.Encode(new InternetLobbyState(InternetLobbyStatus.Waiting, "unexpected data", []))) is null,
            "A malformed, oversized or wrong-direction packet was accepted.");
    }

    public static void FirstMissionQueues()
    {
        var code = InternetLobbyCode.Create(11);
        var firstA = A with { Mission = A.Mission with { Difficulty = 0 }, Seats = [new(11, "a")] };
        var firstB = B with { Mission = B.Mission with { Difficulty = 0 } };
        var a = new InternetLobbyReport(code.Secret, Build, firstA);
        var b = new InternetLobbyReport(code.Secret, Build, firstB);
        var router = new InternetLobbyCoordinator(code, Build);
        Need(router.Submit(11, a, Start) && router.Submit(21, b, Start) &&
            router.StateFor(11, Start)?.Status == InternetLobbyStatus.Eligible,
            "Fresh runs should discover each other passively in their private starting lobbies.");
        var opened = b with { Exit = new InternetQueueExit(Guid.NewGuid(), 60) };
        var launched = a with { Exit = new InternetQueueExit(Guid.NewGuid(), 60) };
        var expired = new InternetLobbyCoordinator(code, Build);
        for (var seconds = 1; seconds <= 51; seconds += 10)
        {
            var now = Start.AddSeconds(seconds);
            Need(router.Submit(21, opened, now) && router.Submit(11, a, now) &&
                router.StateFor(11, now)?.Status == InternetLobbyStatus.Eligible &&
                expired.Submit(21, opened, now) && expired.Submit(11, a, now),
                "One crew can wait through the first-mission window without forming a match alone.");
        }

        var beforeCutoff = Start.AddSeconds(59);
        Need(router.Submit(11, launched, beforeCutoff), "The second fresh crew's launch was rejected inside the 60-second window.");
        var state = router.StateFor(11, beforeCutoff)!;
        var plan = FixtureInvitation.Parse(state.Plan, Build, beforeCutoff);
        Need(state.Status == InternetLobbyStatus.Matched && state.Receipts.Length == 0 &&
            plan is { } trial && trial.Mission == firstA.Mission && trial.Approved[trial.Creator] == "b",
            "First-mission matchmaking must keep level zero, preserve launch order and wait for both origin saves.");

        var cutoff = Start.AddSeconds(61);
        Need(expired.Submit(21, opened, cutoff) && expired.Submit(11, launched, cutoff) &&
            expired.StateFor(11, cutoff)?.Status == InternetLobbyStatus.Eligible,
            "The first-mission ticket should expire after 60 seconds even when the owner is still reporting.");
    }

    public static void PinnedMissionLaunch(string managed, string plugin)
    {
        using var game = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Assembly-CSharp.dll"));
        using var mod = AssemblyDefinition.ReadAssembly(plugin);
        MethodDefinition Stock(string type, string name) => game.MainModule.GetType(type).Methods.Single(method => method.Name == name);
        MethodDefinition Rivals(string type, string name) => mod.MainModule.GetType("Rivals.Plugin." + type).Methods.Single(method => method.Name == name);
        static bool Calls(MethodDefinition caller, string type, string name) => caller.Body.Instructions.Any(instruction =>
            instruction.Operand is MethodReference called && called.DeclaringType.Name == type && called.Name == name);
        static bool Advances(MethodDefinition method, string destination) => method.Body.Instructions.Any(instruction =>
            instruction.Operand is MethodReference { Name: "ChangeLevel", DeclaringType.Name: "RunManager" } &&
            instruction.Previous.OpCode.Name == destination && instruction.Previous.Previous.OpCode.Name == "ldc.i4.0" &&
            instruction.Previous.Previous.Previous.OpCode.Name == "ldc.i4.1");

        Need(Advances(Stock("MenuPageLobby", "ButtonStart"), "ldc.i4.1") &&
            Advances(Stock("TruckScreenOpen/<DelayedLevelSwitch>d__20", "MoveNext"), "ldc.i4.0") &&
            Advances(Stock("TruckScreenText/<ShopGotoNextLevel>d__121", "MoveNext"), "ldc.i4.0"),
            "The stock first start, truck launch or shop-to-truck transition changed.");
        var staging = Rivals("StockMissionBootstrap", "InMatchmakingStaging");
        var launch = Rivals("StockMissionBootstrap", "MissionLaunchTimeout");
        Need(Calls(staging, "SemiFunc", "RunIsLobbyMenu") && Calls(staging, "SemiFunc", "RunIsLobby") &&
            Calls(launch, "SemiFunc", "RunIsLobbyMenu") && Calls(launch, "SemiFunc", "RunIsLobby") &&
            Calls(Rivals("InternetFixtureLaunch", "ObserveMissionLaunch"), "StockMissionBootstrap", "MissionLaunchTimeout") &&
            Calls(Rivals("PreparedFixtureLaunch", "BeforeMissionLaunch"), "StockMissionBootstrap", "MissionLaunchTimeout") &&
            Calls(Rivals("InternetFixtureLaunch", "QueueMissionLaunch"), "StockMissionBootstrap", "SelectedStockMission") &&
            Calls(Rivals("PreparedFixtureLaunch", "AfterMissionLaunch"), "StockMissionBootstrap", "SelectedStockMission"),
            "Both matchmaking paths must observe staging and queue only a real mission transition.");
        Need(Calls(Rivals("NativeOriginSaves", "CaptureActiveOrigin"), "StatsManager", "SaveFileSave") &&
            Calls(Stock("StatsManager", "SaveFileSave"), "StatsManager", "SaveGame"),
            "The first disposable mission cannot checkpoint an unwritten stock save slot.");
    }

    public static void PinnedSteamAdapter(string managed, string plugin)
    {
        using var steam = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Facepunch.Steamworks.Win64.dll"));
        using var mod = AssemblyDefinition.ReadAssembly(plugin);
        var module = steam.MainModule;
        var sockets = module.GetType("Steamworks.SteamNetworkingSockets");
        var adapter = mod.MainModule.GetType("Rivals.Plugin.SteamLobbyTransport");
        Need(sockets.Methods.Any(method => method.IsPublic && method.Name == "CreateRelaySocket" && method.Parameters.Count == 2) &&
            sockets.Methods.Any(method => method.IsPublic && method.Name == "ConnectRelay" && method.Parameters.Count == 3) &&
            adapter.Interfaces.Select(implementation => implementation.InterfaceType.Name).OrderBy(name => name)
                .SequenceEqual(new[] { "IConnectionManager", "IDisposable", "ISocketManager" }.OrderBy(name => name)),
            "The installed game no longer provides the bound Steam Datagram Relay adapter.");
    }

    private static void Need(bool condition, string detail)
    {
        if (!condition)
            throw new InvalidOperationException(detail);
    }
}
