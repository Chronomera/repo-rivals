using Mono.Cecil;
using Rivals.Plugin;
using Rivals.Rules;

internal static class LocalDiscoveryChecks
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch.AddHours(1).AddTicks(13);
    private static readonly string Build = new('A', 64);
    private static readonly string Map = new('B', 64);

    public static void Reservations()
    {
        var root = Path.Combine(TransferChecks.FixtureRoot, "local-discovery-" + Guid.NewGuid().ToString("N"));
        var first = new LocalDiscoveryPool(root);
        var second = new LocalDiscoveryPool(root);
        var a = new DiscoveryOffer(Guid.NewGuid(), Build, "us", Map, 1);
        var b = a with { Id = Guid.NewGuid() };
        var c = a with { Id = Guid.NewGuid() };
        var until = Start.AddSeconds(10);
        Need(first.Observe(a, null, Start) is { Compatible: 0, Match: null } &&
            second.Observe(b, null, Start) is { Compatible: 1, Match: null }, "Staging must discover without reserving.");

        foreach (var rejected in new[] { a with { Region = "eu" }, a with { Build = new string('C', 64) }, a with { Map = new string('D', 64) } })
        {
            var rival = rejected with { Id = Guid.NewGuid() };
            Need(second.Observe(rival, until, Start) is { Compatible: 0, Match: null }, "Incompatible metadata entered the same queue.");
        }
        Need(second.Observe(a with { Players = 2 }, until, Start) is { Ended: true }, "A larger crew entered the solo-only trial.");
        Need(second.Observe(b, until, Start.AddSeconds(1)) is { Match: null } &&
            second.Observe(b, until, Start.AddSeconds(2)) is { Match: null }, "An exit matched a staging crew or its own duplicate.");
        var matched = first.Observe(a, until.AddSeconds(2), Start.AddSeconds(3))?.Match;
        Need(matched is { } selected && selected.Host == b.Id && selected.Guest == a.Id &&
            selected.Until.ToUnixTimeMilliseconds() == until.ToUnixTimeMilliseconds() &&
            second.Observe(b, until, Start.AddSeconds(4))?.Match == matched,
            "The earliest launcher must host exactly one reservation that both processes reopen.");
        Need(second.Observe(c, until, Start.AddSeconds(4)) is { Match: null } && first.Cancel(a.Id, Start.AddSeconds(5)) &&
            second.Observe(b, until, Start.AddSeconds(6)) is { Ended: true } &&
            second.Observe(c, until, Start.AddSeconds(6)) is { Match: null }, "Cancellation silently rematched an already reserved crew.");
        Need(first.Observe(a, until.AddSeconds(2), until.AddSeconds(1)) is { Ended: true } &&
            second.Observe(c, until, until) is { Ended: true }, "A cancelled or overdue ticket survived the launch window.");

        var disconnected = a with { Id = Guid.NewGuid() };
        var late = b with { Id = Guid.NewGuid() };
        first.Observe(disconnected, null, Start.AddSeconds(20));
        Need(second.Observe(late, null, Start.AddSeconds(33)) is { Compatible: 0, Match: null }, "Stale staging metadata became a live candidate.");
        var reservedRoot = Path.Combine(root, "timeout");
        var pool = new LocalDiscoveryPool(reservedRoot);
        pool.Observe(a, until, Start);
        Need(pool.Observe(b, until.AddSeconds(30), Start.AddSeconds(1))?.Match is not null &&
            pool.Observe(b, until.AddSeconds(30), until) is { Ended: true }, "A reservation extended the other crew's shorter queue.");
        Need(File.ReadAllLines(Path.Combine(reservedRoot, "offers.tsv")).All(line => line.Split('\t') is { Length: 7 } row && row[0] == "M"),
            "Discovery should keep only opaque reservation metadata after selecting a pair.");
    }

    public static void LocalBootstrap()
    {
        var reservation = Guid.NewGuid();
        using var host = new LocalDiscoveryBridge(reservation, host: true, local: 11, TimeSpan.FromSeconds(5));
        using var guest = new LocalDiscoveryBridge(reservation, host: false, local: 21, TimeSpan.FromSeconds(5));
        var initial = Task.WhenAny(host.Peer, host.Completed, guest.Completed).WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        initial.GetAwaiter().GetResult();
        Need(initial == host.Peer && host.Peer.Result == 21 && !guest.Completed.IsCompleted,
            "A guest must be bound to the local reservation before the host releases its private relay code.");
        var code = InternetLobbyCode.Create(11);
        host.Publish(code);
        Need(host.Completed.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult() == code &&
            guest.Completed.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult() == code,
            "The same-user pipe did not hand the invitation to the selected guest.");
        using var abandoned = new LocalDiscoveryBridge(Guid.NewGuid(), host: false, local: 21, TimeSpan.FromMilliseconds(150));
        try
        {
            abandoned.Completed.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            throw new InvalidOperationException("A nonexistent same-user host produced a code.");
        }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException or IOException) { }
    }

    public static void PinnedDiscoveryBoundary(string managed, string plugin)
    {
        using var game = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Assembly-CSharp.dll"));
        using var mod = AssemblyDefinition.ReadAssembly(plugin);
        static bool Uses(MethodDefinition method, string target) => method.Body.Instructions.Any(instruction =>
            instruction.Operand is MemberReference member && member.Name == target);
        MethodDefinition Plugin(string type, string name) => mod.MainModule.GetType("Rivals.Plugin." + type).Methods.Single(method => method.Name == name);
        var stock = game.MainModule.GetType("SteamLobbyManager");
        var enter = stock.Methods.Single(method => method.Name == "OnLobbyEntered");
        var leave = enter.Body.Instructions.Single(instruction => instruction.Operand is MethodReference { Name: "Leave" });
        Need(stock.Methods.Any(method => method.HasBody && Uses(method, "add_OnLobbyEntered")) &&
            enter.Body.Instructions.Any(instruction => instruction.Offset > leave.Offset && instruction.Operand is FieldReference { Name: "currentLobby" }),
            "The stock app-wide lobby callback replaces the original Steam lobby. Re-audit discovery before enabling a secondary Steam lobby.");
        Need(Uses(Plugin("InternetFixtureLaunch", "ObserveMissionLaunch"), "AllowsEncounter") &&
            Uses(Plugin("InternetFixtureLaunch", "PollLocalSearch"), "ValidLocalOrigin") &&
            Uses(Plugin("InternetFixtureLaunch", "OpenLocalRelay"), "AllowsLocalPeer") &&
            Uses(Plugin("InternetFixtureLaunch", "LocalRelayReady"), "Ping") &&
            Uses(mod.MainModule.GetType("Rivals.Plugin.SteamLobbyTransport").Methods.Single(method =>
                method.Name == "OnConnecting" && method.Parameters.Count == 2), "expectedGuest") &&
            Uses(Plugin("InternetFixtureLaunch", "Advance"), "TryStartPrivateFixture"),
            "The local prototype must keep launch gating, verified identity and latency, and existing guarded transport.");
    }

    private static void Need(bool condition, string error)
    {
        if (!condition)
            throw new InvalidOperationException(error);
    }
}
