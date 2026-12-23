using System.Reflection.Emit;
using BepInEx.Logging;
using ExitGames.Client.Photon;
using HarmonyLib;
using Photon.Pun;
using Photon.Realtime;
using Rivals.Rules;
using UnityEngine;

namespace Rivals.Plugin;

// Each physical truck owns its seal and scoped native outcomes. The fixture
// currently releases a single departure wave at a time.
internal sealed class PhotonTruckDeparture : IDisposable
{
    public const byte EventCode = 172;
    private static readonly List<PhotonTruckDeparture> active = new();
    private static readonly Harmony harmony = new(RivalsPlugin.Id + ".truck-departure");
    private readonly PrivateRoom expectedRoom;
    private Room room;
    private IReadOnlyDictionary<Guid, Player> members;
    private readonly Dictionary<int, Guid> memberByActor;
    private readonly Guid local;
    private readonly int originalMaster;
    private readonly EncounterRoster roster;
    private readonly Guid truck;
    private readonly StockTruckSeal seal;
    private readonly StockStowawayEvidence native;
    private readonly DepartureAuthority authority;
    private readonly ManualLogSource log;
    private TruckDepartureBarrier? barrier;
    private TruckDepartureReplica? replica;
    private Departure? reconciled;
    private DateTimeOffset deadline;
    private bool startSent;
    private bool holdingDoor;
    private bool latched;
    private bool readyLogged;
    private bool executeReceived;
    private bool localInventorySent;
    private bool localDeathIssued;
    private int acknowledged;
    private double? localSealTime;
    private string? failure;

    private PhotonTruckDeparture(PrivateRoom expectedRoom, Room room, IReadOnlyDictionary<Guid, Player> members,
        Guid local, EncounterRoster roster, DepartureAuthority authority, Guid truck, StockTruckSeal seal,
        IReadOnlyDictionary<Guid, PlayerAvatar> avatars, ManualLogSource log)
    {
        this.expectedRoom = expectedRoom;
        this.room = room;
        this.members = members;
        memberByActor = members.ToDictionary(member => member.Value.ActorNumber, member => member.Key);
        this.local = local;
        originalMaster = room.MasterClientId;
        this.roster = roster;
        this.authority = authority;
        this.truck = truck;
        this.seal = seal;
        this.log = log;
        native = new StockStowawayEvidence(seal, expectedRoom.Encounter, avatars);
    }

    public static PhotonTruckDeparture? Bind(PrivateRoom expected, Room room, IReadOnlyDictionary<Guid, Player> members,
        Guid local, EncounterRoster roster, DepartureAuthority authority, Guid truck, StockTruckSeal seal,
        IReadOnlyDictionary<Guid, PlayerAvatar> avatars, ManualLogSource log)
    {
        if (active.Any(session => session.truck == truck || session.room != room) || !RunManager.instance || !SemiFunc.RunIsLevel() || PhotonNetwork.OfflineMode ||
            PhotonNetwork.AutomaticallySyncScene || room.IsOpen || !ReferenceEquals(room, PhotonNetwork.CurrentRoom) ||
            expected.Encounter != roster.Id || !authority.UsesRoster(roster) || roster.OwnerOf(truck) == Guid.Empty ||
            roster.MemberCount != members.Count || members.Count > expected.Seats ||
            !members.TryGetValue(local, out var localPlayer) || !ReferenceEquals(PhotonNetwork.LocalPlayer, localPlayer) ||
            !members.Values.Any(member => member.ActorNumber == room.MasterClientId) ||
            !avatars.Keys.ToHashSet().SetEquals(members.Keys) || !seal.IsPresent)
            return null;

        foreach (var (member, avatar) in avatars)
            if (roster.CrewOf(member) == Guid.Empty || !avatar || avatar.gameObject.scene != seal.Door.gameObject.scene ||
                !avatar.TryGetComponent<PhotonView>(out var view) || view.ViewID <= 0 ||
                !ReferenceEquals(PhotonView.Find(view.ViewID), view) || !ReferenceEquals(view.Owner, members[member]))
                return null;

        try
        {
            var session = new PhotonTruckDeparture(expected, room, members, local, roster, authority, truck, seal, avatars, log);
            session.Install();
            return session;
        }
        catch (Exception error)
        {
            log.LogWarning($"Stock truck binding stopped ({error.GetType().Name}).");
            return null;
        }
    }

    public Guid Crew => roster.OwnerOf(truck);
    public Guid Truck => truck;
    public StockTruckSeal Seal => seal;
    public bool Closing => Current is { Phase: not DeparturePhase.Aborted };
    internal void RebindRoom(Room rebound, IReadOnlyDictionary<Guid, Player> actors)
    {
        room = rebound;
        members = actors;
    }

    private Departure? Request(Guid crewAuthority, bool crewReady, DateTimeOffset now)
    {
        if (!HasAuthority || !RosterPresent || Current is not null || failure is not null ||
            active.Any(session => session != this && session.Current is { Phase: not DeparturePhase.Aborted }) ||
            authority.Request(crewAuthority, truck, Guid.NewGuid(), crewReady) is not { } departure)
            return null;

        barrier = new TruckDepartureBarrier(authority, departure, members.Keys);
        deadline = now.AddSeconds(12);
        return departure;
    }

    public Departure? RequestReadyCrew(Guid crewAuthority, DateTimeOffset now)
    {
        if (!HasAuthority || Current is not null || !RosterPresent || failure is not null ||
            !members.ContainsKey(crewAuthority) || roster.CrewOf(crewAuthority) != Crew || native.Bodies() is not { } bodies)
            return null;

        return Request(crewAuthority, CrewAboard(bodies), now);
    }

    private bool CrewAboard(Body[] bodies)
    {
        var living = bodies.Where(body => roster.CrewOf(body.Life.Member) == Crew && body.State == LifeState.Alive).ToArray();
        return living.Length > 0 && living.All(seal.Bounds.Contains);
    }

    public bool CanStage(DepartureAuthority candidate, IReadOnlyList<Departure> wave) =>
        wave.Count == 1 && ReferenceEquals(candidate, authority) && VerifiedTransition is { } departure && ReferenceEquals(wave[0], departure);

    public Departure? VerifiedTransition => InRoom && RosterPresent && failure is null && room.MasterClientId == originalMaster &&
        authority.Epoch == Current?.Epoch && seal.Observe().Sealed
        ? barrier?.ReadyForHandoff == true ? barrier.Departure : reconciled
        : null;

    private Departure? Current => barrier?.Departure ?? replica?.Departure;
    private bool InRoom => seal.IsPresent && !room.IsOpen && ReferenceEquals(room, PhotonNetwork.CurrentRoom) &&
        PhotonRoomContract.Matches(room, expectedRoom, PhotonNetwork.CloudRegion);
    private bool RosterPresent => InRoom && room.Players.Count == members.Count && members.Values.All(player =>
        room.Players.TryGetValue(player.ActorNumber, out var live) && ReferenceEquals(player, live) && !live.IsInactive);
    private bool HasAuthority => InRoom && room.MasterClientId == originalMaster && room.MasterClientId == PhotonNetwork.LocalPlayer?.ActorNumber;
    private bool VitalsFenced => InRoom && holdingDoor && (latched || seal.AtClosedPose);

    public void Receive(EventData message, DateTimeOffset now)
    {
        if (!RosterPresent || room.MasterClientId != originalMaster || failure is not null ||
            message.CustomData is not byte[] data || !memberByActor.TryGetValue(message.Sender, out var sender) || sender == local ||
            TruckDeparturePacket.Decode(data) is not { } packet || packet.Key.Encounter != expectedRoom.Encounter ||
            packet.Key.Truck != truck || packet.Epoch != authority.Epoch)
            return;

        if (barrier is { } host && packet.Key == host.Departure.Key && HasAuthority)
        {
            if (packet.Kind == TruckPacketKind.Acknowledge)
                host.Acknowledge(sender, packet.Epoch, packet.Sequence);
            else if (packet.Kind == TruckPacketKind.Inventory && packet.Sequence == 1)
                host.RecordOwnerInventory(sender, packet.Stowaways[0]);
            return;
        }

        if (message.Sender != originalMaster || HasAuthority)
            return;
        if (packet.Kind == TruckPacketKind.Start && replica is null)
        {
            replica = new TruckDepartureReplica(roster, packet.Key, packet.Epoch);
            deadline = now.AddSeconds(45);
            holdingDoor = true;
        }
        else if (replica is { } peer && packet.Key == peer.Departure.Key)
        {
            if (packet.Kind == TruckPacketKind.Execute)
                executeReceived = true;
            else if (!peer.Receive(packet) && peer.Conflict)
                Stop("truck_event_conflict");
        }
    }

    public void Tick(float seconds, DateTimeOffset now)
    {
        if (!InRoom || Current is not { } departure || departure.Epoch != authority.Epoch)
            return;
        // After a legitimate master handoff, keep the physical seal in its pose until
        // teardown. The old epoch cannot issue any more death or progress commands.
        if (room.MasterClientId != originalMaster || !RosterPresent)
        {
            if (barrier?.ReadyForHandoff != true && reconciled is null)
                Stop("truck_authority_or_roster_changed");
            return;
        }

        try
        {
            if (failure is null && now >= deadline && barrier?.ReadyForHandoff != true && reconciled is null)
                Stop("truck_evidence_timeout");
            if (barrier is { } host && HasAuthority)
                TickHost(host, seconds, now);
            else if (replica is { } peer && failure is null)
                TickPeer(peer, seconds);
            if (VerifiedTransition is not null && !readyLogged)
            {
                readyLogged = true;
                log.LogInfo("Stock truck seal and stowaway outcomes reconciled through transition.");
            }
        }
        catch (Exception error)
        {
            Stop($"truck_native_{error.GetType().Name}");
        }
    }

    private void TickHost(TruckDepartureBarrier host, float seconds, DateTimeOffset now)
    {
        var departure = host.Departure;
        if (!startSent)
        {
            if (failure is not null)
                return;
            startSent = Send(new TruckDeparturePacket(departure.Key, departure.Epoch, 0, TruckPacketKind.Start));
            if (!startSent)
                return;
            holdingDoor = true;
        }

        if (departure.Phase == DeparturePhase.Closing)
        {
            CloseDoor(seconds, snap: false);
            var closure = seal.Observe();
            if (closure.Sealed)
            {
                if (!native.LocalEntryBlocked(local) || native.Bodies() is not { } bodies || !CrewAboard(bodies))
                {
                    Stop("crew_outside_before_latch");
                    return;
                }
                latched = host.ObserveClosure(closure, seal.Bounds, bodies, native.Capture);
                if (latched)
                    deadline = now.AddSeconds(30);
                else
                    Stop(host.Failure ?? "truck_closure_rejected");
            }
        }

        if (!Publish(host))
            return;
        if (departure.Phase == DeparturePhase.Aborted)
        {
            ReleaseUnlatchedDoor();
            return;
        }
        if (!latched)
            return;
        if (!seal.Observe().Sealed)
        {
            Stop("truck_seal_lost");
            return;
        }

        host.Acknowledge(local, departure.Epoch, host.Published);
        if (failure is not null || departure.Phase != DeparturePhase.Sealed)
            return;
        var owned = host.Captured.SingleOrDefault(victim => victim.Life.Member == local);
        if (owned is not null)
            VerifyLocalInventory(owned, departure);

        if (host.ReadyToExecute && Send(new TruckDeparturePacket(departure.Key, departure.Epoch, 1, TruckPacketKind.Execute)))
            host.MarkExecutionPublished();
        if (host.ExecutionPublished)
        {
            if (owned is not null)
                IssueLocalDeath(owned, departure);
            foreach (var life in departure.Pending)
            {
                var expected = host.Captured.Single(victim => victim.Life == life);
                if (native.Observe(expected, relocate: true) is { } observed)
                    host.Confirm(observed, native.HeadIdentity(expected));
            }
        }
        // Newly confirmed deaths must first be published and applied by everyone.
        host.TryEnterTransition();
    }

    private void TickPeer(TruckDepartureReplica peer, float seconds)
    {
        var departure = peer.Departure;
        if (holdingDoor && !latched)
            CloseDoor(seconds, snap: false);

        var applied = peer.Reconcile(
            captured =>
            {
                CloseDoor(seconds, snap: true);
                latched = seal.Observe().Sealed;
                return latched && native.LocalEntryBlocked(local) && captured.All(native.TrackFromLatch);
            },
            (expected, proof) => executeReceived && native.HeadIdentity(expected) == proof.RecoverableHead &&
                native.Observe(expected, relocate: false) is { DeathCompleted: true, HeadRecoverable: true } observed &&
                observed.ConfirmedDrops.Count == expected.Drops.Count && expected.Drops.ToHashSet().SetEquals(observed.ConfirmedDrops));

        if (peer.Conflict)
        {
            Stop("truck_event_conflict");
            return;
        }
        if (departure.Phase == DeparturePhase.Aborted)
        {
            Stop("truck_authority_aborted");
            return;
        }
        if (latched && !seal.Observe().Sealed)
        {
            Stop("truck_seal_lost");
            return;
        }

        if (departure.Phase == DeparturePhase.Sealed && peer.Captured.SingleOrDefault(victim => victim.Life.Member == local) is { } owned)
        {
            VerifyLocalInventory(owned, departure);
            if (executeReceived)
                IssueLocalDeath(owned, departure);
        }
        if (applied > acknowledged && Send(new TruckDeparturePacket(departure.Key, departure.Epoch, applied, TruckPacketKind.Acknowledge)))
            acknowledged = applied;
        if (departure.Phase == DeparturePhase.Transition && acknowledged == applied && reconciled is null)
        {
            reconciled = authority.AdoptReconciledTruck(peer);
            if (reconciled is null)
                Stop("truck_handoff_history_rejected");
        }
    }

    private void CloseDoor(float seconds, bool snap)
    {
        seal.Close(seconds, snap);
        if (localSealTime is null && seal.Observe().Sealed)
            localSealTime = Time.realtimeSinceStartupAsDouble;
    }

    private void VerifyLocalInventory(StowawayObjects expected, Departure departure)
    {
        if (localInventorySent || !native.VerifyOwnerInventory(expected))
            return;
        localInventorySent = barrier is { } host ? host.RecordOwnerInventory(local, expected) :
            Send(new TruckDeparturePacket(departure.Key, departure.Epoch, 1, TruckPacketKind.Inventory, [expected]));
    }

    private void IssueLocalDeath(StowawayObjects expected, Departure departure)
    {
        if (!localInventorySent || localDeathIssued)
            return;
        if (barrier is not null && !authority.ClaimSelfDestruct(departure, expected.Life))
            return;

        // Record the claim before executing the victim owner's real stock call.
        localDeathIssued = true;
        if (!native.DispatchOwnerDeath(expected))
            Stop("truck_victim_owner_changed");
    }

    private bool Publish(TruckDepartureBarrier host)
    {
        var departure = host.Departure;
        while (host.Published < departure.Sequence)
        {
            var entry = departure.Events[host.Published];
            var kind = entry.Kind switch
            {
                DepartureEventKind.Latched => TruckPacketKind.Latch,
                DepartureEventKind.DeathConfirmed => TruckPacketKind.Death,
                DepartureEventKind.Transition => TruckPacketKind.Transition,
                DepartureEventKind.Aborted => TruckPacketKind.Abort,
                _ => throw new InvalidOperationException("Unknown truck departure event.")
            };
            var occupants = kind == TruckPacketKind.Latch ? entry.Captured.Select(life => host.Captured.Single(body => body.Life == life)) : null;
            if (!Send(new TruckDeparturePacket(entry.Key, entry.Epoch, entry.Sequence, kind, occupants, entry.Death)))
                return false;
            host.MarkPublished(entry.Sequence);
        }
        return true;
    }

    private bool Send(TruckDeparturePacket packet) => RosterPresent && room.MasterClientId == originalMaster &&
        PhotonNetwork.RaiseEvent(EventCode, packet.Encode(),
            new RaiseEventOptions { Receivers = ReceiverGroup.Others, CachingOption = EventCaching.DoNotCache },
            new SendOptions { Reliability = true, Encrypt = true });

    public void Stop(string reason)
    {
        if (failure is not null)
            return;
        failure = reason;
        if (HasAuthority)
            barrier?.Abort(reason);
        ReleaseUnlatchedDoor();
        log.LogWarning($"Stock truck departure stopped ({reason}).");
    }

    private void ReleaseUnlatchedDoor()
    {
        if (!holdingDoor || latched)
            return;
        seal.Reopen();
        holdingDoor = false;
    }

    private void Install()
    {
        if (active.Count != 0)
        {
            active.Add(this);
            return;
        }
        try
        {
            foreach (var (target, hook, postfix) in ProbeTargets.TruckDepartureHooks)
            {
                var method = new HarmonyMethod(typeof(PhotonTruckDeparture), hook);
                harmony.Patch(GameMethods.Resolve(target), prefix: postfix ? null : method, postfix: postfix ? method : null);
            }
            harmony.Patch(GameMethods.Resolve(ProbeTargets.StockDeathRpc),
                transpiler: new HarmonyMethod(typeof(PhotonTruckDeparture), nameof(ApplyCrewDeathBonus)));
            active.Add(this);
        }
        catch
        {
            harmony.UnpatchSelf();
            throw;
        }
    }

    internal static bool AllowStockScreen(TruckScreenText __instance) =>
        !active.Any(session => session.InRoom && session.seal.Screen == __instance);
    internal static bool AllowStockDoor(TruckDoor __instance) =>
        !active.Any(session => session.InRoom && session.holdingDoor && session.seal.NativeDoor == __instance);
    internal static bool AllowDeath(PlayerAvatar __instance) =>
        !active.Any(session => session.InRoom && session.latched && session.native.DuplicateCapturedDeath(__instance));

    private static IEnumerable<CodeInstruction> ApplyCrewDeathBonus(IEnumerable<CodeInstruction> instructions)
    {
        var bonus = AccessTools.DeclaredMethod(typeof(ProgressionManager), nameof(ProgressionManager.BonusNoDeathsFailed));
        var replacement = AccessTools.DeclaredMethod(typeof(PhotonTruckDeparture), nameof(RecordCrewDeathBonus));
        var code = instructions.ToList();
        var index = code.Select((instruction, i) => (instruction, i)).Single(entry => entry.instruction.Calls(bonus)).i;
        code[index].opcode = OpCodes.Ldarg_0;
        code[index].operand = null;
        code.Insert(index + 1, new CodeInstruction(OpCodes.Call, replacement));
        return code;
    }

    private static void RecordCrewDeathBonus(ProgressionManager progression, PlayerAvatar victim)
    {
        if (!active.Any(session => session.InRoom && session.latched && session.native.CapturedMember(victim) is { } member &&
            session.roster.CrewOf(member) != session.roster.CrewOf(session.local)))
            progression.BonusNoDeathsFailed();
    }
    internal static void DeathStarted(PlayerAvatar __instance)
    {
        foreach (var session in active)
            if (session.InRoom)
                session.native.DeathStarted(__instance);
    }
    internal static void DeathFinished(PlayerAvatar __instance)
    {
        foreach (var session in active)
            if (session.InRoom && session.native.DeathFinished(__instance) && session.localSealTime is double sealedAt)
                session.log.LogInfo(FormattableString.Invariant(
                    $"Stock stowaway owner observed {(Time.realtimeSinceStartupAsDouble - sealedAt) * 1000:F0} ms from local physical closure to native death completion."));
    }
    internal static void Revived(PlayerAvatar __instance)
    {
        foreach (var session in active)
            if (session.InRoom)
                session.native.Revived(__instance);
    }
    internal static bool AllowAvatarRevive(PlayerAvatar __instance) =>
        !active.Any(session => session.InRoom && session.latched && session.native.BlockRevive(__instance, session.KeepCustody));
    internal static bool AllowHeadRevive(PlayerDeathHead __instance) =>
        !active.Any(session => session.InRoom && session.latched && session.native.BlockRevive(__instance, session.KeepCustody));
    internal static bool AllowHealth(PlayerHealth __instance) =>
        !active.Any(session => session.VitalsFenced && session.native.BlockDamageOrBeam(__instance));
    internal static bool AllowFinalHeal(PlayerAvatar __instance) =>
        !active.Any(session => session.VitalsFenced && session.native.BlockDamageOrBeam(__instance));
    internal static bool AllowTruckHeal(PlayerAvatar __0) => AllowFinalHeal(__0);

    private bool KeepCustody => barrier is { } host ? !host.ReadyForHandoff : reconciled is null;

    public void Dispose()
    {
        if (!active.Remove(this))
            return;
        if (InRoom)
            ReleaseUnlatchedDoor();
        if (active.Count == 0)
            harmony.UnpatchSelf();
    }
}
