using Mono.Cecil;
using Rivals.Rules;

internal static class FriendDiscoveryChecks
{
    private const long Now = 1_800_000_000_000;
    private static readonly string Build = new('A', 64);
    private static readonly FriendDiscoveryTicket Early = new(Guid.NewGuid(), Build, "us", Now, Now - 800, Now + 9_200);
    private static readonly FriendDiscoveryTicket Late = new(Guid.NewGuid(), Build, "us", Now, Now - 200, Now + 59_800);
    private static readonly FriendDiscoveryTicket Third = new(Guid.NewGuid(), Build, "us", Now, Now - 100, Now + 9_900);

    public static void Reservations()
    {
        var passive = Late with { Launch = 0, Until = 0 };
        var message = passive.Encode();
        Need(message.Length < 256 && FriendDiscoveryTicket.Decode(message, Now) == passive &&
            FriendDiscovery.Choose(Early, [(2, passive)], Now) is null &&
            FriendDiscovery.Choose(passive, [(1, Early)], Now) is null, "Staging should display discovery but never reserve.");
        Need(FriendDiscovery.Choose(Early, [(3, Third), (2, Late)], Now)?.Steam == 2 &&
            FriendDiscovery.Choose(Late, [(1, Early), (3, Third)], Now)?.Steam == 1 &&
            !Early.Matches(Late) && Early.Hosts(Late) && !Late.Hosts(Early),
            "Both queued crews should select by launch time and elect the earlier launch.");
        var early = Early with { Target = Late.Id };
        var late = Late with { Target = Early.Id };
        Need(early.Matches(late) && late.Matches(early) &&
            early.CanOpenRelay(late) && !late.CanOpenRelay(early) && late.CanOpenRelay(early with { Listening = true }) &&
            !early.CanOpenRelay(late with { Listening = true }) &&
            !early.Matches(Third with { Target = Early.Id }) &&
            FriendDiscovery.Choose(Third, [(1, early), (2, late)], Now) is null &&
            FriendDiscovery.Choose(Early, [(2, Late), (3, Late)], Now) is null,
            "Unilateral, overlapping and duplicated offers must not reserve a second connection.");
        var tie = late with { Launch = early.Launch };
        Need(early.Hosts(tie) != tie.Hosts(early), "Simultaneous launches must elect exactly one listener.");
        Need(FriendDiscovery.Choose(early, [], Now) is null &&
            FriendDiscovery.Choose(Early, [(2, Late with { Region = "eu" }), (3, Third with { BuildAndMap = new string('B', 64) })], Now) is null,
            "Withdrawal and incompatible offers cannot pair.");
        Need(FriendDiscoveryTicket.Decode(Early.Encode(), Early.Until) is null &&
            FriendDiscoveryTicket.Decode(passive.Encode(), Now + 15_001) is null &&
            FriendDiscoveryTicket.Decode(passive.Encode(), Now - 5_001) is null &&
            FriendDiscoveryTicket.Decode((Late with { Until = Now + 600_001 }).Encode(), Now) is null &&
            FriendDiscoveryTicket.Decode((passive with { Listening = true }).Encode(), Now) is null &&
            FriendDiscoveryTicket.Decode(message + "|extra", Now) is null,
            "Expiry, impossible timestamps and malformed presence must fail closed.");
    }

    public static void PrivateBootstrap()
    {
        var host = new FriendRelayBootstrap(2, Early.Id, Late.Id);
        var guest = new FriendRelayBootstrap(1, Early.Id, Late.Id);
        var old = new FriendRelayBootstrap(1, Early.Id, Third.Id);
        var key = InternetLobbyCode.Create(1);
        var hello = guest.Hello();
        var reply = host.Key(key.Secret);
        Need(host.AcceptsHello(2, hello) && !host.AcceptsHello(3, hello) && !host.AcceptsHello(2, old.Hello()) &&
            guest.AcceptKey(1, reply) == key.Secret && guest.AcceptKey(3, reply) is null && old.AcceptKey(1, reply) is null &&
            guest.AcceptKey(1, reply[..^1]) is null && guest.AcceptKey(1, host.Key(Guid.Empty)) is null &&
            guest.AcceptKey(1, hello) is null && !Early.Encode().Contains(key.Secret.ToString("N")) &&
            InternetLobbyWire.DecodeReport(hello) is null && InternetLobbyWire.DecodeState(reply) is null,
            "Bootstrap must bind both opt-ins to the two Steam identities and only send the key on the relay.");

        var coordinator = new InternetLobbyCoordinator(key, Build);
        var now = DateTimeOffset.FromUnixTimeMilliseconds(Now);
        var a = new InternetLobby(new string('C', 64), "us", 1, new StockMissionSpec("Stock", 0), [new(1, "a")]);
        var b = new InternetLobby(new string('D', 64), "us", 2, new StockMissionSpec("Stock", 0), [new(2, "b")]);
        var report = new InternetLobbyReport(key.Secret, Build, a, new InternetQueueExit(Guid.NewGuid(), 10));
        var other = new InternetLobbyReport(guest.AcceptKey(1, reply)!.Value, Build, b, new InternetQueueExit(Guid.NewGuid(), 60));
        Need(coordinator.Submit(1, report, now) && coordinator.Submit(2, other, now.AddSeconds(1)),
            "Both reserved solo origins should reach the existing transfer coordinator.");
        var paired = coordinator.StateFor(2, now.AddSeconds(1));
        Need(paired is { Status: InternetLobbyStatus.Matched, Receipts.Length: 0 } &&
            FixtureInvitation.Parse(paired.Plan, Build, now.AddSeconds(1)) is { } invitation &&
            invitation.Approved[invitation.Creator] == "a",
            "A private relay may match two origins, but must keep first-launch priority and wait for both save receipts.");
        coordinator.Disconnect(2);
        Need(coordinator.StateFor(1, now.AddSeconds(2))?.Status == InternetLobbyStatus.Expired,
            "A disconnected reserved friend must not release the other crew.");
    }

    public static void PinnedPresenceBoundary(string managed, string plugin)
    {
        using var game = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Assembly-CSharp.dll"));
        using var mod = AssemblyDefinition.ReadAssembly(plugin);
        static IEnumerable<Mono.Cecil.Cil.Instruction> Instructions(TypeDefinition type) =>
            type.Methods.Where(method => method.HasBody).SelectMany(method => method.Body.Instructions);
        var stock = game.MainModule.GetTypes().SelectMany(Instructions).ToArray();
        Need(!stock.Any(i => i.Operand is MethodReference { Name: "ClearRichPresence" or "GetFriendRichPresence" or "add_OnFriendRichPresenceUpdate",
                DeclaringType.FullName: "Steamworks.SteamFriends" }) &&
            !stock.Any(i => i.Operand is string key && key == FriendDiscovery.PresenceKey),
            "The pinned game now observes or removes the Rivals presence channel. Re-audit stock behavior.");

        var launch = mod.MainModule.GetType("Rivals.Plugin.InternetFixtureLaunch");
        var search = launch.Methods.Where(m => m.Name.Contains("Friend") || m.Name == "OpenSearchRelay").Where(m => m.HasBody)
            .SelectMany(m => m.Body.Instructions).ToArray();
        Need(search.Count(i => i.Operand is MethodReference { Name: "SetRichPresence", DeclaringType.FullName: "Steamworks.SteamFriends" }) == 2 &&
            !search.Any(i => i.Operand is MethodReference { Name: "ClearRichPresence" } ||
                i.Operand is MethodReference { DeclaringType.FullName: "Steamworks.SteamMatchmaking" }) &&
            !search.Any(i => i.Operand is string key && key is "connect" or "steam_display" or "steam_player_group" or "steam_player_group_size"),
            "Find rivals must only set/remove its own presence key and never use Steam matchmaking.");
        Need(search.Any(i => i.Operand is MethodReference { Name: "OpenReservedFriend" }) &&
            search.Any(i => i.Operand is MethodReference { Name: "AcceptsHello" }) &&
            search.Any(i => i.Operand is MethodReference { Name: "AcceptKey" }) &&
            search.Any(i => i.Operand is MethodReference { Name: "Ping" }) &&
            search.Any(i => i.Operand is MethodReference { Name: "TryReadSteamOrigin" }),
            "The friend adapter must recheck the private origin and use authenticated, latency-checked relay bootstrap.");
    }

    private static void Need(bool condition, string error)
    {
        if (!condition)
            throw new InvalidOperationException(error);
    }
}
