using Mono.Cecil;
using Rivals.DiscoveryHost;
using Rivals.Plugin;
using Rivals.Rules;

internal static class RivalPoolChecks
{
    private static readonly string Build = new('A', 64);
    private static readonly DateTimeOffset Start = DateTimeOffset.UnixEpoch.AddHours(1);

    public static void CompatibleMods()
    {
        var first = new LoadedMod("repo.rivals", "0.1.32", Build);
        var extra = new LoadedMod("other.plugin", "2.0", new string('B', 64));
        var manifest = ModInventory.Fingerprint([first, extra], Build);
        Need(manifest == ModInventory.Fingerprint([extra, first], Build) &&
            manifest != ModInventory.Fingerprint([first], Build) &&
            manifest != ModInventory.Fingerprint([first, extra with { Version = "2.1" }], Build) &&
            manifest != ModInventory.Fingerprint([first, extra with { BinaryDigest = Build }], Build) &&
            manifest != ModInventory.Fingerprint([first, extra with { Id = "replaced.plugin" }], Build) &&
            manifest != ModInventory.Fingerprint([first, extra], extra.BinaryDigest),
            "Mod inventory must match across load order while rejecting membership, version and binary differences.");
        Need(ModInventory.Fingerprint([first], Build, [Build, extra.BinaryDigest]) ==
            ModInventory.Fingerprint([first], Build, [extra.BinaryDigest, Build, Build]) &&
            ModInventory.Fingerprint([first], Build, [Build, extra.BinaryDigest]) !=
            ModInventory.Fingerprint([first], Build, [Build]),
            "Asset-only and dependency changes must differ without depending on directory or enumeration order.");

        var pool = new RivalPool();
        var a = Offer(41) with { Fingerprint = manifest, QueueMilliseconds = 10_000 };
        var b = Offer(42) with { Fingerprint = ModInventory.Fingerprint([extra, first], Build), QueueMilliseconds = 10_000 };
        var c = Offer(43) with { Fingerprint = ModInventory.Fingerprint([first], Build), QueueMilliseconds = 10_000 };
        Need(pool.Observe(a, Start).Peer == 0 && pool.Observe(c, Start).Peer == 0 &&
            pool.Observe(b, Start.AddSeconds(1)).Peer == a.Steam,
            "Compatibility grouping must admit identical multi-mod profiles, including reordered profiles.");

        const string origin = "https://pool.example.test";
        Need(RivalPoolHttp.ResolveEndpoint("", origin)?.Host == "pool.example.test" &&
            RivalPoolHttp.ResolveEndpoint("  ", origin)?.AbsolutePath == RivalPoolHttp.Route &&
            RivalPoolHttp.ResolveEndpoint("http://127.0.0.1:38751", origin)?.IsLoopback == true &&
            RivalPoolHttp.ResolveEndpoint("OFF", origin) is null &&
            RivalPoolHttp.ResolveEndpoint("http://manual.example.test", origin) is null,
            "Fresh and existing profiles must pick up the default endpoint with no config and preserve overrides.");
    }

    public static void ClientSideMods()
    {
        var root = Directory.CreateDirectory(Path.Combine(TransferChecks.FixtureRoot, $"loadout-{Guid.NewGuid():N}")).FullName;
        var plugins = Directory.CreateDirectory(Path.Combine(root, "plugins")).FullName;
        var patchers = Path.Combine(root, "patchers");
        string Write(string parent, string name, string contents)
        {
            var path = Path.Combine(parent, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, contents);
            return path;
        }

        const string rivalsId = "repo.rivals";
        var rivals = (rivalsId, "1.0", Write(plugins, "Rivals.dll", "Rivals"));
        var rules = Write(plugins, "Rivals.Rules.dll", "rules");
        var inventory = new RivalsLoadoutInventory(true, "", rivalsId);
        var baseline = inventory.Fingerprint([rivals], patchers, plugins, rules);

        var config = ("nickklmao.repoconfig", "1.4.0", Write(plugins, "REPOConfig.dll", "config UI"));
        var menu = ("nickklmao.menulib", "2.7.0", Write(plugins, "MenuLib.dll", "menu UI"));
        var clear = ("soundedsquash.clearui", "0.2.1", Write(plugins, "soundedsquash-Clear_UI/ClearUI.dll", "clear UI"));
        Write(plugins, "soundedsquash-Clear_UI/extra/bundle", "UnityFS\0client visuals");
        Write(patchers, "BlueAmulet-REPO_HD/REPO_HD.dll", "client-side patcher fixture");
        var withClientMods = inventory.Fingerprint([rivals, config, menu, clear], patchers, plugins, rules);
        Need(baseline.Fingerprint == withClientMods.Fingerprint && withClientMods.Plugins.SequenceEqual(baseline.Plugins),
            "Automatic exclusions must apply to package assets and patchers and manually installed REPOConfig and MenuLib.");
        Need(new RivalsLoadoutInventory(false, "", rivalsId)
            .Fingerprint([rivals, config, menu, clear], patchers, plugins, rules).Fingerprint != baseline.Fingerprint,
            "Disabling automatic exclusions must count the installed client-side mods.");

        var extra = ("example.localui", "1.0", Write(plugins, "LocalUI.dll", "another local UI"));
        var custom = new RivalsLoadoutInventory(true, " , Example.LocalUI, repo.rivals ", rivalsId);
        var excluded = custom.Fingerprint([rivals, config, menu, clear, extra], patchers, plugins, rules);
        Need(excluded.Fingerprint == baseline.Fingerprint &&
            inventory.Fingerprint([rivals, config, menu, clear, extra], patchers, plugins, rules).Fingerprint != baseline.Fingerprint,
            "Additional plugin IDs should match exactly, ignore case and whitespace and keep the Rivals plugin.");
        var shared = ("example.shared", "1.0", extra.Item3);
        var sharedAssembly = custom.Fingerprint([rivals, config, menu, clear, extra, shared], patchers, plugins, rules);
        Need(sharedAssembly.Fingerprint != baseline.Fingerprint && sharedAssembly.Plugins.Any(mod => mod.Id == shared.Item1),
            "Excluding one plugin must retain a shared plugin in the same DLL.");
        File.Delete(extra.Item3);

        var extractTypes = ("example.extracts", "1.0", Write(plugins, "Mana_Engine-MoreExtractTypes/Extractions.dll", "shared rules"));
        Need(inventory.Fingerprint([rivals, config, menu, clear, extractTypes], patchers, plugins, rules).Fingerprint != baseline.Fingerprint,
            "A package with both client-side and server-side tags must remain in compatibility.");
        File.Delete(extractTypes.Item3);

        Write(plugins, "UnknownPackage/soundedsquash-Clear_UI/unrelated.bundle", "UnityFS\0shared content");
        Need(inventory.Fingerprint([rivals, config, menu, clear], patchers, plugins, rules).Fingerprint != baseline.Fingerprint,
            "Nested folders and unknown package assets must still be compared.");
    }

    public static void Reservations()
    {
        var pool = new RivalPool();
        var a = Offer(11);
        var b = Offer(12);
        var c = Offer(13);
        Need(pool.Observe(a, Start) == new RivalPoolReply(RivalPoolStatus.Waiting) &&
            pool.Observe(b, Start) == new RivalPoolReply(RivalPoolStatus.Compatible) &&
            pool.Observe(c with { Region = "eu" }, Start) == new RivalPoolReply(RivalPoolStatus.Waiting),
            "Staging must keep identities out of responses, respect regions and never reserve.");
        Need(pool.Observe(a with { QueueMilliseconds = 10_000 }, Start).Status == RivalPoolStatus.Compatible &&
            pool.Observe(b with { QueueMilliseconds = 60_000 }, Start.AddSeconds(1)) ==
                new RivalPoolReply(RivalPoolStatus.Reserved, a.Steam, a.Id),
            "Only two launched crews should reserve, with the first launch listening.");
        Need(pool.Observe(a with { QueueMilliseconds = 10_000, Listening = true }, Start.AddSeconds(2)) ==
                new RivalPoolReply(RivalPoolStatus.Reserved, b.Steam, b.Id, true, true) &&
            pool.Observe(b, Start.AddSeconds(2)) == new RivalPoolReply(RivalPoolStatus.Reserved, a.Steam, a.Id, false, true),
            "The guest should see the host's listening state without a credential in the reply.");
        Need(pool.Observe(Offer(14) with { QueueMilliseconds = 9_000 }, Start.AddSeconds(2)).Peer == 0 &&
            pool.Observe(b with { Lease = Guid.NewGuid(), Cancel = true }, Start.AddSeconds(3)).Status == RivalPoolStatus.Rejected &&
            pool.Observe(Offer(b.Steam), Start.AddSeconds(3)).Status == RivalPoolStatus.Rejected,
            "A third crew, a mismatched lease or a duplicate account must not consume a reservation.");
        Need(pool.Observe(b with { Cancel = true }, Start.AddSeconds(4)).Status == RivalPoolStatus.Ended &&
            pool.Observe(a, Start.AddSeconds(4)).Status == RivalPoolStatus.Ended &&
            pool.Observe(b with { QueueMilliseconds = 10_000 }, Start.AddSeconds(5)).Status == RivalPoolStatus.Ended,
            "Cancelling must close both sides once and fence retransmissions.");

        var deadline = new RivalPool();
        Need(deadline.Observe(a with { QueueMilliseconds = 10_000 }, Start).Peer == 0 &&
            deadline.Observe(a with { QueueMilliseconds = 10_000 }, Start.AddSeconds(9)).Peer == 0 &&
            deadline.Observe(b with { QueueMilliseconds = 60_000 }, Start.AddSeconds(10)).Peer == 0 &&
            deadline.Observe(a, Start.AddSeconds(10)).Status == RivalPoolStatus.Ended,
            "A repeated heartbeat must not extend the launch deadline.");
        Need(deadline.Observe(c with { Cancel = true }, Start.AddSeconds(11)).Status == RivalPoolStatus.Ended &&
            deadline.Observe(c with { QueueMilliseconds = 8_000 }, Start.AddSeconds(12)).Status == RivalPoolStatus.Ended,
            "A cancellation arriving before its first observer must fence the pending request.");
        var stale = Offer(15);
        Need(deadline.Observe(stale, Start.AddSeconds(12)).Status == RivalPoolStatus.Compatible &&
            deadline.Observe(stale, Start.AddSeconds(24)).Status == RivalPoolStatus.Ended &&
            deadline.Observe(Offer(16) with { Fingerprint = new string('B', 64) }, Start.AddSeconds(24)).Status == RivalPoolStatus.Waiting,
            "Missing heartbeats and incompatible builds must fail without a stale match.");

        var parallel = new RivalPool();
        var offers = new[] { Offer(21), Offer(22), Offer(23), Offer(24), Offer(25) };
        Parallel.ForEach(offers, offer => parallel.Observe(offer with { QueueMilliseconds = 10_000 }, Start));
        var replies = offers.Select(offer => parallel.Observe(offer, Start)).ToArray();
        Need(replies.Count(reply => reply.Status == RivalPoolStatus.Reserved) == 4 &&
            replies.Where(reply => reply.Status == RivalPoolStatus.Reserved).Select(reply => reply.Peer).Distinct().Count() == 4 &&
            replies.Count(reply => reply.Hosting) == 2, "Concurrent launches must create exclusive pairs.");
    }

    public static void Loopback() => RunLoopback().GetAwaiter().GetResult();

    public static void Population()
    {
        var pool = new RivalPool();
        var a = Offer(61);
        var b = Offer(62);
        var otherRegion = Offer(63) with { Region = "eu" };
        var otherBuild = Offer(64) with { Fingerprint = new string('B', 64) };
        var observer = new RivalPoolPopulationRequest(Build, Guid.NewGuid(), true, "us");
        var player = observer with { Session = Guid.NewGuid(), Region = "eu" };
        var readOnly = observer with { Publish = false };
        Need(pool.Population(observer, Start) == new RivalPoolPopulationCounts(0, 0) &&
            pool.Population(player, Start) == new RivalPoolPopulationCounts(0, 1) &&
            pool.Population(player, Start.AddSeconds(5)) == new RivalPoolPopulationCounts(0, 1) &&
            pool.Population(player with { Session = Guid.NewGuid(), Fingerprint = otherBuild.Fingerprint }, Start) == new RivalPoolPopulationCounts(0, 0),
            "Presence must count distinct other sessions on the same loadout across regions, including those outside the queue.");

        pool.Observe(a, Start);
        pool.Observe(b with { QueueMilliseconds = 10_000 }, Start);
        pool.Observe(otherRegion with { QueueMilliseconds = 10_000 }, Start);
        pool.Observe(otherBuild with { QueueMilliseconds = 10_000 }, Start);
        Need(pool.Population(readOnly, Start.AddSeconds(1)) == new RivalPoolPopulationCounts(1, 1) &&
            pool.Population(readOnly with { OwnOffer = b.Id }, Start.AddSeconds(1)) == new RivalPoolPopulationCounts(0, 1) &&
            pool.Population(readOnly with { Region = "" }, Start.AddSeconds(1)) == new RivalPoolPopulationCounts(null, 1),
            "Queue counts must exclude staging, other builds, other regions and the viewer's ticket.");
        pool.Observe(a with { QueueMilliseconds = 60_000 }, Start.AddSeconds(2));
        Need(pool.Population(readOnly, Start.AddSeconds(2)) == new RivalPoolPopulationCounts(0, 1) &&
            pool.Population(readOnly with { Region = "eu" }, Start.AddSeconds(10)) == new RivalPoolPopulationCounts(0, 1),
            "Reserved and expired tickets must leave the queue count without removing online players.");
        Need(pool.Population(readOnly with { Session = Guid.Empty }, Start.AddSeconds(30)) == new RivalPoolPopulationCounts(0, 1) &&
            pool.Population(readOnly, Start.AddSeconds(35)) == new RivalPoolPopulationCounts(0, 0),
            "Presence heartbeats must expire on their own, and read-only queries must never refresh them.");
    }

    private static async Task RunLoopback()
    {
        Need(RivalPoolHttp.Endpoint("http://192.0.2.1:38751") is null &&
            RivalPoolHttp.Endpoint("https://user:pass@example.test") is null &&
            RivalPoolHttp.Endpoint("https://example.test/path") is null &&
            RivalPoolHttp.Endpoint("https://example.test")?.AbsolutePath == RivalPoolHttp.Route,
            "Only loopback HTTP or a configured HTTPS origin may carry pool leases.");
        await using var app = Rivals.DiscoveryHost.Program.Create(0);
        await app.StartAsync();
        var endpoint = RivalPoolHttp.Endpoint(app.Urls.Single())!;
        var a = Offer(31);
        var b = Offer(32);
        Need(endpoint.Host == "127.0.0.1" && RivalPoolOffer.Decode(a.Encode()) == a, "The coordinator must bind loopback.");
        Task<RivalPoolReply?> Send(RivalPoolOffer offer) => RivalPoolHttp.Send(endpoint, offer, CancellationToken.None);
        var presence = new RivalPoolPopulationRequest(Build, Guid.NewGuid(), true);
        Need(RivalPoolPopulationRequest.Decode(presence.Encode()) == presence &&
            RivalPoolPopulationRequest.Decode((presence with { Session = Guid.Empty }).Encode()) is null &&
            RivalPoolPopulationCounts.Decode("1|0|-1") is null &&
            await RivalPoolHttp.Population(endpoint, presence, CancellationToken.None) == new RivalPoolPopulationCounts(null, 0) &&
            await RivalPoolHttp.Population(endpoint, presence with { Session = Guid.Empty, Region = "us", Publish = false },
                CancellationToken.None) == new RivalPoolPopulationCounts(0, 1),
            "Population HTTP must round-trip counts without exposing individual identities.");
        Need(await Send(a) is { Status: RivalPoolStatus.Waiting, Peer: 0 } &&
            await Send(b) is { Status: RivalPoolStatus.Compatible, Peer: 0 } &&
            await Send(a with { QueueMilliseconds = 10_000 }) is { Status: RivalPoolStatus.Compatible, Peer: 0 } &&
            await Send(b with { QueueMilliseconds = 10_000 }) is { Status: RivalPoolStatus.Reserved, Hosting: false, HostListening: false } reservation &&
            reservation.Peer == a.Steam && reservation.PeerOffer == a.Id &&
            !reservation.Encode().Contains(a.Lease.ToString("N")) && !reservation.Encode().Contains(b.Lease.ToString("N")),
            "Independent synthetic accounts should discover each other over HTTP without public rosters or leases.");
        Need(await Send(a with { QueueMilliseconds = 10_000, Listening = true }) is { Hosting: true, HostListening: true } &&
            await Send(b with { QueueMilliseconds = 10_000 }) is { Hosting: false, HostListening: true } &&
            await Send(a with { Cancel = true }) is { Status: RivalPoolStatus.Ended } &&
            await Send(b) is { Status: RivalPoolStatus.Ended },
            "The loopback coordinator must expose listening only to the pair and withdraw on cancellation.");
        using var client = new HttpClient();
        foreach (var content in new[] { "malformed", new string('X', 321) })
        {
            using var body = new StringContent(content);
            using var reply = await client.PostAsync(endpoint, body);
            Need(!reply.IsSuccessStatusCode, "Malformed or oversized input should not enter the queue.");
        }
        await app.StopAsync();
        Need(await Send(a) is null, "An unavailable coordinator must fail closed.");
    }

    public static void PinnedBoundary(string plugin)
    {
        using var mod = AssemblyDefinition.ReadAssembly(plugin);
        var launch = mod.MainModule.GetType("Rivals.Plugin.InternetFixtureLaunch");
        var names = new[] { "PollRivalPool", "ApplyPoolReply", "WithdrawRivalPool", "OpenSearchRelay" };
        var calls = launch.Methods.Where(method => names.Contains(method.Name))
            .SelectMany(method => method.Body.Instructions).Select(instruction => instruction.Operand).OfType<MethodReference>().ToArray();
        Need(calls.Any(call => call.Name == "AllowsLocalPeer") && calls.Any(call => call.Name == "OpenReservedFriend") &&
            calls.All(call => call.DeclaringType.FullName is not ("Steamworks.SteamMatchmaking" or "Photon.Pun.PhotonNetwork")),
            "The pool path must check the reserved Steam account without writing to the stock Steam or Photon lobby.");
        var loadout = mod.MainModule.GetType("Rivals.Plugin.RivalsModLoadout");
        var inventory = loadout.Methods.Where(method => method.HasBody).SelectMany(method => method.Body.Instructions);
        var compatibility = launch.Methods.Single(method => method.Name == "ReadModCompatibility").Body.Instructions;
        var population = mod.MainModule.GetType("Rivals.Plugin.RivalPoolPopulation").Methods.Single(method => method.Name == "Poll");
        var startSearch = launch.Methods.Single(method => method.Name == "BeginAutomaticSearch").Body.Instructions;
        Need(inventory.Any(i => i.Operand is MethodReference { Name: "get_PluginInfos" }) &&
            inventory.Any(i => i.Operand is MethodReference { DeclaringType.Name: "RivalsLoadoutInventory", Name: "Fingerprint" }) &&
            compatibility.Any(i => i.Operand is MethodReference { DeclaringType.Name: "RivalsModLoadout", Name: "Read" }) &&
            population.Body.Instructions.Any(i => i.Operand is MethodReference { DeclaringType.Name: "RivalsModLoadout", Name: "Read" }) &&
            startSearch.Any(i => i.Operand is MethodReference { Name: "ReadModCompatibility" }),
            "Search and population must share the fingerprint of the active loader inventory.");
        bool Calls(string method, string target) => launch.Methods.Single(candidate => candidate.Name == method)
            .Body.Instructions.Any(instruction => instruction.Operand is MethodReference reference && reference.Name == target);
        Need(Calls("Poll", "PollRunSearch") && Calls("PollRunSearch", "get_SelectedRunSlot") &&
            Calls("PollRunSearch", "InModeSwitchStaging") && Calls("PollRunSearch", "BeginAutomaticSearch") &&
            Calls("ApplyPoolReply", "ReportStagingAvailability") && Calls("ReportStagingAvailability", "InTruckStaging"),
            "Run consent must reuse the normal staged search and show compatible availability at the truck.");
        var publicAction = mod.MainModule.GetType("Rivals.Plugin.RivalsLobbyMenu").Methods.Single(method => method.Name == "QueueAction");
        Need(publicAction.Body.Instructions.Any(i => i.Operand is MethodReference { Name: "JoinQueue" }) &&
            Calls("JoinQueue", "BeginRivalPoolSearch") && Calls("BeginRivalPoolSearch", "BeginRunSearch") &&
            Calls("BeginRunSearch", "BeginAutomaticSearch") && Calls("BeginRunSearch", "get_SelectedRunSlot") &&
            Calls("StopSearch", "EndRunSearch") && Calls("ObserveMissionLaunch", "EndRunSearch"),
            "The public queue button must opt into the run search and preserve both explicit and crew-loss cancellation.");
        var origin = mod.CustomAttributes.Single(attribute => attribute.AttributeType.FullName == "System.Reflection.AssemblyMetadataAttribute" &&
            attribute.ConstructorArguments[0].Value is "RivalsPublicPoolOrigin");
        Need(origin.ConstructorArguments[1].Value is string value &&
            RivalPoolHttp.ResolveEndpoint("", value) is { Scheme: "https", IsLoopback: false },
            "The packaged build must include its default HTTPS coordinator.");
    }

    private static RivalPoolOffer Offer(ulong steam) => new(Guid.NewGuid(), Guid.NewGuid(), steam, Build, "us");

    private static void Need(bool condition, string error)
    {
        if (!condition)
            throw new InvalidOperationException(error);
    }
}
