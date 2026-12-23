using System.Globalization;
using System.Runtime.Loader;
using System.Text.Json;
using Mono.Cecil;
using Rivals.Plugin;
using Rivals.Rules;

if (args is ["--reopen-fixture", var fixture])
{
    try { TransferChecks.ReopenFixture(fixture); }
    catch (Exception error) when (error is IOException or InvalidDataException or JsonException or InvalidOperationException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine("The fixture could not be verified against both captured saves.");
        Environment.ExitCode = 1;
    }
    return;
}
if (args is [var reopenMode, var settlements] && reopenMode is "--reopen-settlements" or "--reopen-recovery")
{
    try { SettlementChecks.ReopenPair(settlements, reopenedOrigin: reopenMode == "--reopen-recovery"); }
    catch (Exception error) when (error is IOException or InvalidDataException or JsonException or InvalidOperationException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine("The two origin files could not be verified against the recorded result.");
        Environment.ExitCode = 1;
    }
    return;
}
if (args.Length == 3)
    TransferChecks.FixtureRoot = Path.GetFullPath(args[2]);
else if (args.Length is not (0 or 2))
    throw new ArgumentException("Supply the managed directory, plugin DLL and optional fixture output directory, or --reopen-fixture <directory>.");

Check("D02/D03: physical latch, boundary, occupancy and repeated callbacks", LatchAndOccupancy);
Check("D04/D06: independent trucks, terminal phase and life revisions", ConcurrentTrucks);
Check("D05: delayed or reordered events and an authority change", OrderedBarrier);
Check("D05: safe abort preserves confirmed outcomes on retry", SafeRetry);
Check("D03/D05: no transition over any subset of unresolved rivals", AllConfirmationsRequired);
Check("D02/D03 stock truck: closed slab threshold and one authoritative occupancy sample", TruckChecks.PhysicalLatch);
Check("D01/M2 stock truck: owner cargo, exact death/head evidence and all witness acknowledgements", TruckChecks.DeathAndWitnesses);
Check("D05 stock truck: bounded wire events, ordered native reconciliation and conflict fencing", TruckChecks.ReplicaAndCodec);
Check("M0: normalized synthetic runs stay distinct", CompareSyntheticRuns);
Check("M0: trace limits and invariant numeric JSON", TraceLimits);
Check("Test release: first-run save isolation, profile separation and restart", TestReleaseChecks.RunDirectories);
Check("M1/N01: all-member private offer admission and actual room roster", PrivateOffers);
Check("Encounter presentation: teammate and rival identities use the original private crews", TransferChecks.CrewVisibility);
Check("M1 isolated: two-origin entry and non-host return", TransferChecks.NonHostReturnsFirst);
Check("M1/N02 isolated: failed creation recovers a moved party and retains an untouched party", TransferChecks.FormationRecovery);
Check("D01/M2 isolated: host-first exit waits for rival death, master change and peer continuity", TransferChecks.HostFirst);
Check("M2/N02 isolated: a different room, unexpected master or timeout cannot release the host", TransferChecks.HandoffFailure);
Check("M1/M2 disposable files: swapped, stale and changing saves fail closed", TransferChecks.ReopenFailures);
Check("Private callback codec: bounded packet round trips and malformed payloads", CallbackChecks.Codec);
Check("M1 callback fixture: two rooms enter and non-host saves return independently", CallbackChecks.NonHostReturn);
Check("M2 callback fixture: host switch waits for remote callback guards and continuity", CallbackChecks.HostFirst);
Check("D01/S01 callback fixture: both departure orders settle separate saves through the terminal truck", CallbackChecks.BothSuccessfulDepartureOrders);
Check("S01 run settlement: atomic replacement, interrupted staging, replay and foreign-save protection", SettlementChecks.AtomicSave);
Check("I01 crew loadouts: scoped gear custody, consumables, replay and bounded wire packets", LoadoutChecks.LedgerAndWire);
Check("I01 gear left on the map: survivors can use it without changing either run's settlement", LoadoutChecks.LeftBehindGear);
Check("G01 progression sizing: stage 1 and stage 10 budgets, host symmetry and pre-play minimums", LoadoutChecks.MixedProgression);
Check("G01 room scaling: largest base, rounded 150/175% targets, disabled expansion and structural minima", LoadoutChecks.RoomScaling);
Check("Enemy scaling: stage-one crews, host-independent baseline, capped bonus and local fallback", LoadoutChecks.CappedEnemySlots);
Check("Synthetic rivals: stage selection, native room scaling and curve boundaries", SyntheticRivalChecks.Stages);
Check("Synthetic rivals: stage one against two stage tens reserves exactly one local pad and eight rival pads", SyntheticRivalChecks.MixedStageExtractors);
Check("Synthetic rivals: next-mission settings snapshot", SyntheticRivalChecks.NextMission);
Check("Test modes: both directions, safe staging, pairing protection and cancellation", SyntheticRivalChecks.ModeSwitch);
Check("F8 debug opt-in: fresh and upgraded profiles default to F7; testers keep their mode preference", SyntheticRivalChecks.DebugOptIn);
Check("S01 private shop: settlement-bound offer, authenticated roster and scene readiness", SettlementChecks.ShopQuorum);
Check("M1 callback fixture: foreign and missing save seals, scoped disconnect", CallbackChecks.ForeignAndMissing);
Check("M1 disposable invitation: two-origin ready quorum and per-process guard barrier", CallbackChecks.InvitationQuorum);
Check("Pre-mission staging matchmaking: FIFO stock launches, distinct trials, passive discovery and expiry", MissionChecks.ExitOrder);
Check("Local lobby code: independent rosters, compatibility, FIFO and both origin seals", LocalCodeChecks.CodeCreatesTwoRunOffer);
Check("Local discovery: passive staging, FIFO reservations, compatibility, cancellation and bounded expiry", LocalDiscoveryChecks.Reservations);
Check("Local discovery: same-user private relay bootstrap and absent host timeout", LocalDiscoveryChecks.LocalBootstrap);
Check("Steam friends: opt-in presence, launch order, reciprocal reservations and expiry", FriendDiscoveryChecks.Reservations);
Check("Steam friends: exact relay peers, private key and original transfer fences", FriendDiscoveryChecks.PrivateBootstrap);
Check("Rivals pool: parallel FIFO, compatibility, leases, cancellation and bounded expiry", RivalPoolChecks.Reservations);
Check("Rivals pool: same loaded mod inventory and default endpoint for blank configs", RivalPoolChecks.CompatibleMods);
Check("Rivals compatibility: Thunderstore client-side tags and additional plugin exclusions", RivalPoolChecks.ClientSideMods);
Check("Rivals population: regional queue eligibility and cross-region loadout presence", RivalPoolChecks.Population);
Check("Rivals pool: independent accounts over real HTTP, no peers or Steam required", RivalPoolChecks.Loopback);
Check("Internet lobby code: authenticated crew rosters, FIFO, both save seals and all-member release", InternetLobbyChecks.BothCrewsArm);
Check("Rival lobby: private code waits for three full crews", ThreeCrewChecks.PrivateCode);
Check("Rival lobby: group capacity, persistent roster and deferred swaps", ThreeCrewChecks.GroupSwaps);
Check("Three crews: separate opening pads, reachable extraction quotas and disjoint loot", ThreeCrewChecks.ThreeCrewExtraction);
Check("Internet Join feedback: missing, malformed, connecting, unreachable and expired codes", InternetLobbyChecks.JoinFeedback);
Check("Invite diagnostics: reason-specific feedback and mutual consent for plugin lists", InternetLobbyChecks.InviteDiagnostics);
Check("Encounter reconnect: reserved identity, one timeout and bounded payout checkpoints", TransferChecks.ReconnectReservation);
Check("Internet lobby code: expiring exits, compatibility, disconnect and wire limits", InternetLobbyChecks.ExpirationAndIsolation);
Check("Internet lobby code: first missions match inside a 60-second queue and expire at its cutoff", InternetLobbyChecks.FirstMissionQueues);
Check("E04 crew rescue: scoped loss, survivor continuity and verified host transfer", CrewLifeChecks.BeamsAndRescues);
Check("E04 crew surrender: indefinite vote, retractable half-crew countdown and immediate unanimity", CrewLifeChecks.SurrenderVote);
Check("E04 crew surrender: confirmed revival clears votes, stale commands and the prior round", CrewLifeChecks.ReviveResetsSurrenderVote);
Check("M1 shared stock mission: exact scene quorum and generated truck readiness", MissionChecks.MissionQuorum);
Check("M1/N02 callback fixture: rejected startup returns both crews to unchanged saves", CallbackChecks.RejectedMissionReturn);
Check("M1/N02 origin scene: recovery preserves the stock mission and run level", MissionChecks.OriginMissionQuorum);
Check("M3 crew entrances: reserved truck bays and crew-specific spawn assignments", EntranceChecks.SeparatePlacement);
Check("M3 crew entrances: collision floor support across both doorway seams", EntranceChecks.WalkableSeam);
Check("Rival truck and extractor markers: hidden, distant dot, close label and occlusion", EntranceChecks.MarkerDistance);
Check("M3 crew entrances: authenticated geometry quorum and socket packet validation", EntranceChecks.ReadinessAndPackets);
Check("E01 crew extraction: distinct stock obligations and deterministic local ownership", ExtractionChecks.Assignments);
Check("E01 crew extraction: open starting pads, contestable cargo and owner-only credit", ExtractionChecks.OpenAtStart);
Check("E01 crew extraction: opening-room pads are exclusive, open first and required for release", ExtractionChecks.ReservedOpeningPads);
Check("G01 layout fixtures: optimal reachable extraction allocation across 128 synthetic seeds", ExtractionChecks.ReachableAssignments);
Check("E01 crew extraction: simultaneous pads, theft window, box reuse and physical surplus receipts", ExtractionChecks.Settlement);
Check("E01 bonus lift: activating crew gets one payout and required counts stay separate", ExtractionChecks.WeightedBonus);
Check("E01 baggage tram: carriages reserve and pay each crew independently", ExtractionChecks.TramBonus);
Check("E01 drawer shipments: one at a time, first-crew ownership, scaled receipts and retry fencing", ExtractionChecks.DrawerShipments);
Check("E01 scaled baggage tram: raw claims, split-crew credit and replay-safe replication", ExtractionChecks.ScaledTramBonus);
Check("E01/N02 crew extraction: bounded ordered replication and checkpoint continuity", ExtractionChecks.Replication);
Check("M2 survivor world: same damaged valuable, grip and moving enemy under the successor", MissionChecks.SurvivorWitness);
Check("Mission recap: both departure orders report the original crew sizes", MissionRecap);
Check("M1 callback fixture: automated transport-only round trip with both saves verified", CallbackChecks.ParkedTransport);

if (args.Length >= 2)
{
    AssemblyLoadContext.Default.Resolving += (_, name) => name.Name is "PhotonRealtime" or "Photon3Unity3D"
        ? AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(Path.GetFullPath(args[0]), name.Name + ".dll"))
        : null;
    Check("M0: exact hook metadata and packaged plugin entry point", () => VerifyMetadata(args[0], args[1]));
    Check("Test release: packaged defaults and every pinned native run save route", () => TestReleaseChecks.PinnedRunPathsAndDefaults(args[0], args[1]));
    Check("E01 crew extraction: pinned stock generation, controls, value, HUD and map bindings", () => ExtractionChecks.NativeBindings(args[0], args[1]));
    Check("Crew carts: native grab path, owner-only powered steering and approach-facing warning", () => CartChecks.NativeBindings(args[0], args[1]));
    Check("S01 run settlement: pinned native dictionary, codec, load and shop bindings", () => SettlementChecks.NativeBindings(args[0], args[1]));
    Check("I01/G01: pinned native gear, inventory, sizing and value unit bindings", () => LoadoutChecks.NativeBindings(args[0]));
    Check("E04: installed stock healer, head rescue and arena bindings", () => CrewLifeChecks.PinnedStockBindings(args[0]));
    Check("E04 crew surrender: native pause menu and authenticated vote bindings", () => CrewLifeChecks.PinnedSurrenderMenu(args[0], args[1]));
    Check("M1 in-process SDK: private-room options and roster verification using bundled Photon", TransferChecks.PhotonRoomOptions);
    Check("Encounter reconnect: pinned Photon rejoin, retained objects and stock callback boundaries",
        () => TransferChecks.PinnedReconnectBindings(args[0], args[1]));
    Check("M1 internet lobby: pinned Steam Datagram Relay adapter", () => InternetLobbyChecks.PinnedSteamAdapter(args[0], args[1]));
    Check("Local discovery: stock Steam callback blocker and verified admission bindings", () => LocalDiscoveryChecks.PinnedDiscoveryBoundary(args[0], args[1]));
    Check("Steam friends: pinned presence isolation and authenticated relay bindings", () => FriendDiscoveryChecks.PinnedPresenceBoundary(args[0], args[1]));
    Check("Rivals pool: reserved peer admission isolated from stock Steam and Photon lobby operations", () => RivalPoolChecks.PinnedBoundary(args[1]));
    Check("M1 staging: pinned first start, truck launch, shop transition and initial stock save", () => InternetLobbyChecks.PinnedMissionLaunch(args[0], args[1]));
    Check("Synthetic rivals: pinned bay reservations, stock curve fields and local quota binding", () => SyntheticRivalChecks.NativeBindings(args[0], args[1]));
    Check("Synthetic rivals: native menus, cursor, input and teardown bindings", () => SyntheticRivalChecks.EditorInputBindings(args[0], args[1]));
    Check("Live and solo extraction: rival warning and native enemy patrol, pursuit and spawn bindings", () => SyntheticRivalChecks.ExtractorPresentationAndEnemies(args[0], args[1]));
    Check("Rival extractor warning keeps its installed button-side orientation as the camera moves", () => EntranceChecks.MarkerFacing(args[1]));
    Check("Test modes: stock scene gates, panel teardown and separate internet consent", () => SyntheticRivalChecks.ModeBindings(args[0], args[1]));
    Check("Rivals menu: default-off debug config, native private lobby entry, Host/Join and clipboard bindings", () => SyntheticRivalChecks.DebugAndLiveMenuBindings(args[0], args[1]));
    Check("Rivals Join: standalone page, separated rows and compact native highlights", () => SyntheticRivalChecks.JoinDialogLayout(args[1]));
    Check("Rivals Join confirmation: scoped native hook, retries in place and connection feedback", () => SyntheticRivalChecks.JoinConfirmationBindings(args[0], args[1]));
}

static void Check(string name, Action test)
{
    test();
    Console.WriteLine($"PASS {name}");
}

static void Require(bool test, string detail)
{
    if (!test) throw new InvalidOperationException(detail);
}

static void MissionRecap()
{
    var firstCrew = Guid.NewGuid();
    var secondCrew = Guid.NewGuid();
    var solo = Guid.NewGuid();
    var pairLead = Guid.NewGuid();
    var partner = Guid.NewGuid();
    var original = new Dictionary<Guid, Guid> { [solo] = firstCrew, [pairLead] = secondCrew, [partner] = secondCrew };
    var soloRecap = new Rivals.Plugin.MissionCrewRecap(original, solo);
    var pairRecap = new Rivals.Plugin.MissionCrewRecap(original, pairLead);
    var soloTotals = new Rivals.Plugin.MissionCrewTotals(24000, 1500, 1);
    var pairTotals = new Rivals.Plugin.MissionCrewTotals(18000, 0, 2);
    soloRecap.RecordDeparture(firstCrew, soloTotals, lost: false);
    pairRecap.RecordDeparture(firstCrew, soloTotals, lost: false);
    pairRecap.RecordDeparture(secondCrew, pairTotals, lost: true);

    original.Remove(solo); // Only the pair is still in the shared room.
    Require(soloRecap.Lines(_ => pairTotals).SequenceEqual(["2 crews", "Your crew  /  1 player  /  Extracted",
            "$24,000 extracted · $1,500 bonus · 1 rescued", "Rival crew  /  2 players  /  Still in mission",
            "$18,000 extracted · $0 bonus · 2 rescued"]) &&
        pairRecap.Lines(_ => default).SequenceEqual(["2 crews", "Your crew  /  2 players  /  Crew lost",
            "$18,000 extracted · $0 bonus · 2 rescued", "Rival crew  /  1 player  /  Extracted",
            "$24,000 extracted · $1,500 bonus · 1 rescued"]),
        "The recap must preserve original crew sizes, separate payouts, rescues and confirmed departure outcomes.");
}

static void LatchAndOccupancy()
{
    var f = new Fixture();
    Require(f.Authority.Request(f.B1, f.TruckA, Guid.NewGuid(), true) is null, "Rivals cannot request another crew's truck.");
    Require(f.Authority.Request(f.A, f.TruckA, Guid.NewGuid(), false) is null, "Owning crew must be ready.");
    var departure = f.RequestA();
    var bodies = f.Bodies(); // B2's reference is at the doorway's exclusive face.
    Require(f.Authority.Latch(departure, false, true, f.Interior, bodies) is null, "Partial closure latched occupants.");
    Require(f.Authority.Latch(departure, true, false, f.Interior, bodies) is null, "Unsealed collision latched occupants.");
    Require(f.Authority.Latch(departure, true, true, f.Interior, bodies.Take(3)) is null, "Missing body evidence was accepted.");
    var disconnected = bodies.Select(body => body.Life.Member == f.B1 ? body with { State = LifeState.Unknown } : body);
    Require(f.Authority.Latch(departure, true, true, f.Interior, disconnected) is null, "Disconnected rival was treated as resolved.");
    Require(f.Authority.StartTransition(departure) is null, "Unclosed truck transitioned.");
    Require(f.Authority.Abort(departure) is not null, "Cancel before closure failed.");
    Require(!f.Authority.ClaimSelfDestruct(departure, bodies[1].Life), "Canceled close killed a rival.");

    departure = f.RequestA();
    Require(f.Authority.Latch(departure, true, true, f.Interior, bodies) is not null, "Valid latch failed.");
    Require(departure.Pending.SequenceEqual(new[] { bodies[1].Life }), "Latch did not isolate the single living rival.");
    Require(departure.TravelRoster.SequenceEqual(new[] { f.A }), "Travel roster included a rival.");
    Require(departure.CanApplyLeftBehind(f.A) && !departure.CanApplyLeftBehind(f.B1), "Left-behind eligibility included a rival.");
    Require(f.Authority.Latch(departure, true, true, f.Interior, bodies) is null, "Latch ran twice.");
    Require(!f.Authority.ClaimSelfDestruct(departure, bodies[2].Life), "Rival outside received a death command.");
    Require(!f.Authority.ClaimSelfDestruct(departure, bodies[3].Life), "Prior corpse received a death command.");
    Require(f.Authority.ClaimSelfDestruct(departure, bodies[1].Life), "First dispatch failed.");
    Require(!f.Authority.ClaimSelfDestruct(departure, bodies[1].Life), "Duplicate dispatch accepted.");
    Require(departure.BlocksRevive(bodies[1].Life, true) && !departure.BlocksRevive(bodies[1].Life, false), "Incorrect rescue gate.");
}

static void ConcurrentTrucks()
{
    var f = new Fixture();
    var a = f.RequestA();
    var b = f.Authority.Request(f.B1, f.TruckB, Guid.NewGuid(), true)!;
    var bodies = f.Bodies();
    Require(f.Authority.Latch(a, true, true, f.Interior, bodies) is not null, "First latch failed.");
    // The same physical sample expressed in B's separate frame. A is aboard the wrong truck.
    bodies[0] = bodies[0] with { Z = 1 };
    bodies[1] = bodies[1] with { Z = 8 };
    Require(f.Authority.Latch(b, true, true, f.Interior, bodies) is not null, "Second latch failed.");
    Require(b.Pending.SequenceEqual(new[] { bodies[0].Life }), "Wrong crew's teammate did not count as a stowaway.");
    Require(f.Authority.Confirm(new DeathEvidence(bodies[1].Life with { Revision = 2 }, true, true, Guid.NewGuid()), 1) == false,
        "Evidence for a different life was accepted.");
    Require(f.Authority.Confirm(new DeathEvidence(bodies[1].Life, true, true, Guid.NewGuid()), 1), "B1's death failed to resolve A's gate.");
    Require(f.Authority.StartTransition(a) is not null && f.Authority.StartTransition(a) is null, "Transition must occur exactly once.");
    Require(f.Authority.StartTransition(b) is null, "A's transition released B's gate.");
    Require(b.TravelRoster.ToHashSet().SetEquals(new[] { f.B1, f.B2 }), "Wrong crew traveled.");
}

static void OrderedBarrier()
{
    var f = new Fixture();
    var a = f.RequestA();
    var bodies = f.Bodies();
    var latch = f.Authority.Latch(a, true, true, f.Interior, bodies)!;
    var life = bodies[1].Life;
    Require(f.Authority.ClaimSelfDestruct(a, life), "First dispatch failed.");
    var proof = new DeathEvidence(life, true, true, Guid.NewGuid());
    Require(!f.Authority.Confirm(proof with { InventoryResolved = false }, 1), "Death without drops released the barrier.");
    Require(!f.Authority.Confirm(proof with { RecoverableHead = Guid.Empty }, 1), "Death without head released the barrier.");
    var checkpoint = f.Authority.Capture();
    Require(DepartureAuthority.RestoreVerifiedCheckpoint(checkpoint, 3) is null, "An epoch was skipped when restoring the checkpoint.");
    var newAuthority = DepartureAuthority.RestoreVerifiedCheckpoint(checkpoint, 2)!;
    var resumed = newAuthority.Find(a.Key)!;
    Require(resumed is { Phase: DeparturePhase.Sealed } && resumed.Pending.SequenceEqual(new[] { life }), "Fresh authority lost the pending death.");
    Require(!newAuthority.ClaimSelfDestruct(resumed!, life), "Authority change dispatched a duplicate death.");
    Require(!newAuthority.Confirm(proof, 1) && newAuthority.StartTransition(resumed!) is null, "Previous epoch or missing victim released the barrier.");

    var replica = Departure.CreateReplica(f.Roster, a.Key, 1);
    Require(replica.Apply(latch) == ApplyResult.Applied, "Replica could not apply the agreed latch.");
    Require(!replica.ResumeReplicaAtVerifiedCheckpoint(2, 0) && replica.ResumeReplicaAtVerifiedCheckpoint(2, 1), "Replica checkpoint fencing failed.");
    Require(replica.Apply(latch) == ApplyResult.AlreadyApplied, "Replica lost its verified latch when the epoch changed.");
    Require(resumed!.Apply(new DepartureEvent(a.Key, 2, 2, DepartureEventKind.DeathConfirmed, death: proof)) == ApplyResult.Rejected,
        "An inbound replica event bypassed the authority API.");
    var premature = new DepartureEvent(a.Key, 2, 2, DepartureEventKind.Transition);
    Require(replica.Apply(premature) == ApplyResult.Rejected && replica.Phase == DeparturePhase.Sealed, "Replica accepted early transition.");
    Require(newAuthority.Confirm(proof, 2), "Verified death failed to apply.");
    var transition = newAuthority.StartTransition(resumed)!;
    Require(replica.Apply(transition) == ApplyResult.Gap && replica.Phase == DeparturePhase.Sealed, "Replica advanced over a gap.");
    Require(replica.Apply(resumed.Events[1]) == ApplyResult.Applied && replica.Apply(transition) == ApplyResult.Applied, "Ordered application failed.");
    Require(replica.Apply(transition) == ApplyResult.AlreadyApplied, "Replay was applied twice.");
    Require(replica.Apply(premature) == ApplyResult.Rejected, "Conflicting duplicate was accepted.");
}

static void SafeRetry()
{
    var f = new Fixture();
    var bodies = f.Bodies();
    bodies[2] = bodies[2] with { Z = 1 };
    var a = f.RequestA();
    f.Authority.Latch(a, true, true, f.Interior, bodies);
    var original = new DeathEvidence(bodies[1].Life, true, true, Guid.NewGuid());
    Require(f.Authority.Confirm(original, 1), "Death race did not resolve.");
    Require(f.Authority.Abort(a) is not null && f.Authority.StartTransition(a) is null, "An aborted attempt transitioned.");
    var recovered = DepartureAuthority.RestoreVerifiedCheckpoint(f.Authority.Capture(), 2)!;
    var retry = recovered.Request(f.A, f.TruckA, Guid.NewGuid(), crewReady: true)!;
    recovered.Latch(retry, true, true, f.Interior, bodies);
    Require(retry.Pending.SequenceEqual(new[] { bodies[2].Life }), "Retry forgot the confirmed death.");
    Require(!recovered.ClaimSelfDestruct(retry, bodies[1].Life), "Already confirmed death reran.");
    Require(recovered.StartTransition(retry) is null, "Retry skipped a pending life.");
    Require(recovered.Confirm(new DeathEvidence(bodies[2].Life, true, true, Guid.NewGuid()), 2), "Remaining death failed to resolve.");
    Require(recovered.StartTransition(retry) is not null, "Retry failed after all deaths resolved.");
}

static void AllConfirmationsRequired()
{
    for (var mask = 0; mask < 8; mask++)
    {
        var f = new Fixture();
        var departure = f.RequestA();
        var bodies = f.Bodies();
        for (var i = 1; i < 4; i++)
            bodies[i] = bodies[i] with { State = LifeState.Alive, Z = 1 };
        f.Authority.Latch(departure, true, true, f.Interior, bodies);
        for (var i = 0; i < 3; i++)
        {
            if ((mask & (1 << i)) != 0)
                Require(f.Authority.Confirm(new DeathEvidence(bodies[i + 1].Life, true, true, Guid.NewGuid()), 1), "Valid evidence failed.");
        }
        Require((f.Authority.StartTransition(departure) is not null) == (mask == 7), $"Incorrect barrier for mask {mask}.");
    }

    var empty = new Fixture();
    var a = empty.RequestA();
    var outside = empty.Bodies().Select(body => body with { Z = 5 });
    empty.Authority.Latch(a, true, true, empty.Interior, outside);
    Require(empty.Authority.StartTransition(a) is not null, "A clear truck failed to transition.");
}

static void CompareSyntheticRuns()
{
    var a = new[] { new RunMember(Guid.NewGuid(), 100, 2, 4), new RunMember(Guid.NewGuid(), 45, 2, 1) };
    var first = new RunSlot(Guid.NewGuid(), a[0].Id, 0, "Tracker", 11);
    var second = new RunSlot(Guid.NewGuid(), a[1].Id, 0, "Tracker", 89);
    var id = Guid.NewGuid();
    var b = new[] { new RunMember(Guid.NewGuid(), 55, 1, 3) };
    var runB = new RunSnapshot(Guid.NewGuid(), 8, 9, 25, 123, 2, 99, ["Museum"], b, [new RunSlot(Guid.NewGuid(), b[0].Id, 0, "Tracker", 63)]);
    var initialB = runB.Fingerprint();
    RunSnapshot Snapshot(IEnumerable<RunMember> members, IEnumerable<RunSlot> tools, IEnumerable<string> history, int level = 4, int currency = 13) =>
        new(id, 4, level, currency, 63, 4, 70, history, members, tools);

    var original = Snapshot(a, [first, second], ["Museum", "School"]).Fingerprint();
    Require(original == Snapshot(a.Reverse(), [second, first], ["Museum", "School"]).Fingerprint(), "Unordered data changed the hash.");
    Require(original != Snapshot(a, [first, second], ["School", "Museum"]).Fingerprint(), "Map history ordering was lost.");
    Require(original != Snapshot(a, [first with { Charge = 89 }, second with { Charge = 11 }], ["Museum", "School"]).Fingerprint(),
        "Identically named tools were conflated.");
    Require(original != Snapshot(a, [first, second], ["Museum", "School"], 5, 18).Fingerprint(), "Progress delta was missed.");
    Require(original != initialB && runB.Fingerprint() == initialB, "Synthetic origin runs were conflated.");
}

static void TraceLimits()
{
    using var text = new StringWriter(CultureInfo.GetCultureInfo("fr-FR"));
    using var trace = new Trace(text, 3);
    for (var i = 0; i < 10; i++)
        trace.Write("test", "sample", "offline", i, 0, 0, 0, 0, 0, 0, ("counter", i));
    var lines = text.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    Require(lines.Length == 3 && !trace.HasSpace, "Trace did not stop at its bound.");
    for (var i = 0; i < lines.Length; i++)
    {
        using var row = JsonDocument.Parse(lines[i]);
        Require(row.RootElement.GetProperty("seq").GetInt32() == i + 1, "Sequence is not contiguous.");
        Require(row.RootElement.GetProperty("event").GetString() == (i == 2 ? "trace_limit" : "test"), "Trace cap marker missing.");
    }
}

static void PrivateOffers()
{
    const string digest = "REVIEWED-FIXTURE";
    var now = DateTimeOffset.UnixEpoch;
    var deadline = now.AddSeconds(15);
    var a = new OriginMember(Guid.NewGuid(), digest);
    var b1 = new OriginMember(Guid.NewGuid(), digest);
    var b2 = new OriginMember(Guid.NewGuid(), digest);
    var reviewed = new HashSet<string> { digest };
    var partyA = new OriginParty(Guid.NewGuid(), Guid.NewGuid(), a.Id, 4, "region", [a]);
    var partyB = new OriginParty(Guid.NewGuid(), Guid.NewGuid(), b1.Id, 9, "region", [b1, b2]);
    var id = Guid.NewGuid();
    (PrivateOffer? Offer, OfferRefusal Refusal) MakeOffer(int playerCap = 3, ISet<string>? digests = null, OriginParty? other = null) =>
        PrivateOffer.Create(id, now, deadline, 4, playerCap, digests ?? reviewed, partyA, other ?? partyB);

    Require(MakeOffer(2).Refusal == OfferRefusal.Capacity, "Over-capacity party was split or accepted.");
    Require(MakeOffer(digests: new HashSet<string>()).Refusal == OfferRefusal.Compatibility, "Matching unknown profile was admitted.");
    Require(MakeOffer(other: new OriginParty(partyB.Id, partyB.OriginRun, b1.Id, 9, "other", [b1, b2])).Refusal == OfferRefusal.Region,
        "Mismatched regions were admitted.");
    Require(MakeOffer(other: new OriginParty(partyB.Id, partyB.OriginRun, b1.Id, 9, "region", [b1, b2 with { CompatibilityDigest = "changed" }])).Refusal == OfferRefusal.Compatibility,
        "A mismatched peer was ignored.");

    PrivateOffer Accepted()
    {
        var offer = MakeOffer().Offer!;
        Require(!offer.Acknowledge(Guid.NewGuid(), a.Id, 4, digest, true, now), "A stale offer was acknowledged.");
        Require(offer.Acknowledge(id, a.Id, 4, digest, true, now), "First crew acknowledgement failed.");
        Require(offer.Acknowledge(id, b1.Id, 9, digest, true, now) && offer.State == OfferState.AwaitingAcknowledgements,
            "Party owner alone released the full roster.");
        Require(offer.Acknowledge(id, b2.Id, 9, digest, true, now) && offer.State == OfferState.ReadyToTransfer,
            "The exact acknowledged group was not released.");
        return offer;
    }

    var partial = Accepted();
    Require(!partial.VerifyRoomRoster([a, b1], now) && partial.Refusal == OfferRefusal.WrongRoomRoster,
        "The partial room roster was allowed to generate.");
    var complete = Accepted();
    Require(complete.VerifyRoomRoster([b2, a, b1], now) && complete.State == OfferState.RoomVerified, "Complete private roster failed.");
    var changed = MakeOffer().Offer!;
    Require(!changed.Acknowledge(id, a.Id, 5, digest, true, now) && changed.Refusal == OfferRefusal.Roster, "Roster change was ignored.");
    var expired = MakeOffer().Offer!;
    Require(!expired.Acknowledge(id, b1.Id, 9, digest, true, deadline) && expired.Refusal == OfferRefusal.Deadline, "Expired offer succeeded.");
    var decline = MakeOffer().Offer!;
    Require(!decline.Acknowledge(id, b1.Id, 9, digest, false, now) && decline.Refusal == OfferRefusal.Declined, "Declined offer succeeded.");

    OriginParty ExtraParty()
    {
        var member = new OriginMember(Guid.NewGuid(), digest);
        return new OriginParty(Guid.NewGuid(), Guid.NewGuid(), member.Id, 0, "region", [member]);
    }
    var fourParties = new[] { partyA, partyB, ExtraParty(), ExtraParty() };
    Require(PrivateOffer.Create(id, now, deadline, 4, 5, reviewed, fourParties).Offer is not null, "Fourth crew slot was lost.");
    Require(PrivateOffer.Create(id, now, deadline, 3, 5, reviewed, fourParties).Refusal == OfferRefusal.Capacity,
        "Configured crew cap was ignored.");
}

static void VerifyMetadata(string managed, string plugin)
{
    using var game = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "Assembly-CSharp.dll"));
    using var pun = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "PhotonUnityNetworking.dll"));
    using var voice = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "PhotonVoice.dll"));
    using var voicePun = AssemblyDefinition.ReadAssembly(Path.Combine(managed, "PhotonVoice.PUN.dll"));
    using var source = AssemblyDefinition.ReadAssembly(plugin);
    var modules = new[] { game.MainModule, pun.MainModule, voice.MainModule, voicePun.MainModule };
    TypeDefinition Type(string name) => modules.Select(module => module.GetType(name)).Single(type => type is not null)!;

    var targets = ProbeTargets.Calls.Concat([ProbeTargets.Door, ProbeTargets.Screen, ProbeTargets.Extractor, ProbeTargets.Wipe, ProbeTargets.LeftBehind, ProbeTargets.StockCapsule]).ToArray();
    var fenceTargets = ProbeTargets.TransferFence.Concat([ProbeTargets.MasterSwitch, ProbeTargets.VoiceRoomName, ProbeTargets.NativeRunStat,
        ProbeTargets.JoinNotice, ProbeTargets.SpectatorList, ProbeTargets.SpectatorSwitch, ProbeTargets.SpectatorOverride,
        ProbeTargets.StockAvatarList, ProbeTargets.CustomMapMarker]).ToArray();
    var truckTargets = ProbeTargets.TruckDepartureHooks.Select(binding => binding.Target).Append(ProbeTargets.StockDeathEntry).ToArray();
    var missionTargets = new[]
    {
        new ProbeTarget("NetworkManager", "Start", "mission_start_network"),
        new ProbeTarget("LevelGenerator", "Start", "mission_start_generator"),
        new ProbeTarget("SemiFunc", "RunIsLevel", "stock_mission_type", "Level"),
        new ProbeTarget("ReloadScene", "Update", "stock_load_mission_scene"),
        new ProbeTarget("LevelGenerator", "GenerateBlockObjects", "crew_truck_site_pass"),
        new ProbeTarget("LevelGenerator", "PlayerSpawn", "crew_spawn_pass"),
        new ProbeTarget("PlayerAvatar", "Spawn", "crew_spawn_position", "UnityEngine.Vector3", "UnityEngine.Quaternion", "System.Boolean"),
        new ProbeTarget("LevelGenerator", "GenerateCancel", "crew_site_generation_cancel"),
        new ProbeTarget("Map", "GenerationAdd", "crew_truck_minimap", "UnityEngine.Component"),
        new ProbeTarget("PlayerController", "FixedUpdate", "crew_mission_hold"),
        new ProbeTarget("PlayerController", "InputDisable", "crew_mission_input_override", "System.Single"),
        new ProbeTarget("PhysGrabber", "GrabInputActiveGet", "crew_mission_hold", "System.Boolean", "System.Boolean", "System.Boolean")
    };
    foreach (var probe in targets.Concat(fenceTargets).Concat(truckTargets).Concat(missionTargets))
    {
        var method = Type(probe.Type).Methods.SingleOrDefault(method => method.Name == probe.Method &&
            method.Parameters.Select(parameter => Signature(parameter.ParameterType)).SequenceEqual(probe.Parameters));
        Require(method is { HasBody: true }, $"Missing managed method body for {probe.Type}.{probe.Method}.");
    }

    var fields = ProbeTargets.ReadFields.Concat(ProbeTargets.InjectedFields).Concat(ProbeTargets.PlatformFields).Concat(
        [("StatsManager", "saveFileCurrent", "System.String"), ("StatsManager", "saveFileReady", "System.Boolean")]).Concat(
        [
            ("TruckDoor", "startYPosition", "System.Single"), ("RoomVolume", "Truck", "System.Boolean"),
            ("PlayerAvatar", "deadTimer", "System.Single"), ("PlayerAvatar", "playerHealth", "PlayerHealth"),
            ("PlayerAvatar", "physGrabber", "PhysGrabber"), ("PlayerAvatar", "isLocal", "System.Boolean"),
            ("PlayerAvatar", "isTumbling", "System.Boolean"), ("PlayerAvatar", "tumble", "PlayerTumble"),
            ("PlayerAvatar", "playerAvatarCollision", "PlayerAvatarCollision"),
            ("PlayerDeathHead", "playerAvatar", "PlayerAvatar"), ("PlayerDeathHead", "triggered", "System.Boolean"),
            ("PlayerDeathHead", "triggeredTimer", "System.Single"), ("PlayerDeathHead", "physGrabObject", "PhysGrabObject"),
            ("PlayerController", "col", "UnityEngine.Collider"), ("PlayerAvatarCollision", "Collider", "UnityEngine.CapsuleCollider"),
            ("PlayerTumble", "colliders", "UnityEngine.Collider[]"), ("Inventory", "playerAvatar", "PlayerAvatar"),
            ("PhysGrabber", "grabbedPhysGrabObject", "PhysGrabObject"),
            ("PhysGrabObject", "isPlayer", "System.Boolean"),
            ("PhysGrabObject", "grabDisableTimer", "System.Single"),
            ("PhysGrabObject", "playerGrabbing", "System.Collections.Generic.List`1<PhysGrabber>"),
            ("ItemEquippable", "ownerPlayerId", "System.Int32"), ("ItemEquippable", "isEquipped", "System.Boolean"),
            ("ItemEquippable", "isEquipping", "System.Boolean"), ("ItemEquippable", "isUnequipping", "System.Boolean"),
            ("ItemEquippable", "isForceUnequipping", "System.Boolean"), ("ItemEquippable", "physGrabObject", "PhysGrabObject"),
            ("RunManager", "levelCurrent", "Level"), ("RunManager", "levels", "System.Collections.Generic.List`1<Level>"),
            ("RunManager", "levelsCompleted", "System.Int32"), ("RunManager", "levelIsShop", "System.Boolean"),
            ("LevelGenerator", "Generated", "System.Boolean"), ("LevelGenerator", "Level", "Level"),
            ("LevelGenerator", "LevelParent", "UnityEngine.GameObject"), ("Level", "BlockObject", "PrefabRef"),
            ("DirtFinderMapFloor", "Type", "DirtFinderMapFloor+FloorType"),
            ("GameManager", "connectRandom", "System.Boolean"), ("RoundDirector", "allExtractionPointsCompleted", "System.Boolean"),
            ("PhysGrabber", "playerAvatar", "PlayerAvatar"), ("ValuableObject", "dollarValueOriginal", "System.Single"),
            ("EnemyParent", "Enemy", "Enemy"), ("EnemyParent", "Spawned", "System.Boolean")
        ]).ToArray();
    foreach (var (type, field, name) in fields)
        Require(Type(type).Fields.Any(candidate => candidate.Name == field && candidate.FieldType.FullName.Replace('/', '+') == name),
            $"Missing or mismatched field {type}.{field}.");

    // Verify stock-scene handoff code still exists in both distinct paths. The state machine
    // is discovered by its declaring method attribute, never by a generated name or ordinal.
    var iterator = Type("TruckScreenOpen").Methods.Single(method => method.Name == "DelayedLevelSwitch");
    var stateMachine = iterator.CustomAttributes.Single(a => a.AttributeType.Name == "IteratorStateMachineAttribute");
    var implementation = ((TypeReference)stateMachine.ConstructorArguments[0].Value).Resolve().Methods.Single(m => m.Name == "MoveNext");
    Require(implementation.Body.Instructions.Any(i => i.Operand is MethodReference m && m.DeclaringType.Name == "RunManager" && m.Name == "ChangeLevel"),
        "Delayed stock truck scene path changed.");

    void MustCall(string type, string method, params string[] expected)
    {
        var stock = Type(type).Methods.Single(candidate => candidate.Name == method);
        var calls = stock.Body.Instructions.Select(instruction => instruction.Operand).OfType<MethodReference>().Select(callee => callee.Name).ToHashSet();
        Require(expected.All(calls.Contains), $"The inspected stock callback changed: {type}.{method}.");
    }

    MustCall("NetworkConnect", "OnJoinedRoom", "set_AutomaticallySyncScene", "SaveFileCreate", "LoadLevel");
    MustCall("NetworkManager", "OnPlayerEnteredRoom", "JoiningPlayer", "PlayerCameraRemoteRevisionImpulse");
    MustCall("MenuSpectateList", "Update", "PlayerGetList", "PlayerAdd");
    var spectator = Type("SpectateCamera").Methods.Single(method => method.Name == "PlayerSwitch");
    Require(spectator.Body.Instructions.Count(instruction => instruction.OpCode == Mono.Cecil.Cil.OpCodes.Ldfld &&
        instruction.Operand is FieldReference { Name: "PlayerList", DeclaringType.Name: "GameDirector" }) == 3,
        "The stock spectator camera's player list reads changed.");
    MustCall("NetworkManager", "OnMasterClientSwitched", "TriggerLeavePhotonRoomForced");
    MustCall("RunManager", "RestartScene", "DestroyRunObjects", "LoadLevel");
    MustCall("SemiFunc", "OnSceneSwitch", "SaveFileSave", "SaveDeleteCheck");
    MustCall("StatsManager", "SaveFileGetRunLevel", "SaveFileGetRunStat");
    MustCall("StatsManager", "SaveFileGetRunCurrency", "SaveFileGetRunStat");
    MustCall("StatsManager", "SaveFileGetTotalHaul", "SaveFileGetRunStat");
    MustCall("StatsManager", "SaveFileGetRunStat", "get_persistentDataPath", "Exists", "KeyExists", "Load");
    MustCall("TruckDoor", "Start", "get_position");
    MustCall("TruckDoor", "Update", "set_position");
    MustCall("RoomVolumeCheck", "TryGetPlayerCapsule", "CapsuleColliderGetWorldPoints");
    MustCall("PlayerAvatar", "PlayerDeath", "PlayerDeathRPC", "RPC");
    MustCall("PlayerAvatar", "PlayerDeathRPC", "MasterAndOwnerOnlyRPC", "Death", "ReleaseObject", "BonusNoDeathsFailed");
    MustCall("PlayerAvatar", "PlayerDeathDone", "ForceUnequip", "Trigger", "SetActive");
    MustCall("Inventory", "ForceUnequip", "IsOccupied", "get_CurrentItem", "ForceUnequip");
    MustCall("PlayerDeathHead", "Trigger", "SetColliders");
    MustCall("PhysGrabObject", "Teleport", "IsMasterClient", "SetPositionLogic");
    MustCall("NetworkManager", "Start", "Instantiate", "InstantiatePersistent");
    MustCall("LevelGenerator", "Start", "Generate", "GenerateRun");
    MustCall("LevelGenerator", "GenerateDoneApply", "SetStart");
    MustCall("LevelGenerator", "SpawnBlockObject", "InstantiateRoomObject");
    MustCall("LevelGenerator", "PlayerSpawn", "Spawn", "Instantiate");
    MustCall("PlayerAvatar", "SpawnRPC", "MasterOnlyRPC");
    MustCall("LevelGenerator", "NavMeshSetupRPC", "NavMeshBuildStart");
    MustCall("LevelGenerator", "GenerateCancel", "StopAllCoroutines");
    MustCall("DirtFinderMapFloor", "Start", "GenerationAdd");
    MustCall("Map", "AddCustom", "Instantiate");
    MustCall("PlayerNameChecker", "Update", "SphereCastAll", "LayerMaskGetVisionObstruct", "Raycast", "Show");
    MustCall("ReloadScene", "Update", "LoadLevel", "LoadLevelScopedLocal");
    var reload = Type("ReloadScene").Methods.Single(method => method.Name == "Update");
    Require(reload.Body.Instructions.Any(instruction => instruction.Operand is string text && text == "Main"),
        "The stock mission scene name changed.");

    var truckBridge = source.MainModule.GetType("Rivals.Plugin.PhotonTruckDeparture");
    foreach (var (probe, hook, postfix) in ProbeTargets.TruckDepartureHooks)
    {
        var method = truckBridge.Methods.SingleOrDefault(candidate => candidate.Name == hook);
        Require(method is { IsStatic: true, HasBody: true } &&
            method.ReturnType.FullName == (postfix ? "System.Void" : "System.Boolean") &&
            method.Parameters.Count == 1 && method.Parameters[0].ParameterType.FullName ==
            (method.Parameters[0].Name == "__instance" ? probe.Type : probe.Parameters[0]),
            $"Invalid stock truck hook {hook} for {probe.Type}.{probe.Method}.");
    }

    var attribute = source.MainModule.GetType("Rivals.Plugin.RivalsPlugin").CustomAttributes.Single(a => a.AttributeType.Name == "BepInPlugin");
    Require((string)attribute.ConstructorArguments[0].Value == "repo.rivals", "Incorrect plugin ID.");
    Require((string)attribute.ConstructorArguments[1].Value == "R.E.P.O Rivals", "Incorrect plugin title.");
    Console.WriteLine($"  Validated {targets.Length} observer methods, {fenceTargets.Length} private-adapter methods, " +
        $"{truckTargets.Length} truck methods, {missionTargets.Length} mission methods and {fields.Length} fields.");
}

static string Signature(TypeReference type) => type is GenericInstanceType generic
    ? generic.ElementType.FullName.Replace('/', '+') + "[" + string.Join(",", generic.GenericArguments.Select(Signature)) + "]"
    : type.FullName.Replace('/', '+');

internal sealed class Fixture
{
    public Guid A { get; } = Guid.NewGuid();
    public Guid B1 { get; } = Guid.NewGuid();
    public Guid B2 { get; } = Guid.NewGuid();
    public Guid C { get; } = Guid.NewGuid();
    public Guid TruckA { get; } = Guid.NewGuid();
    public Guid TruckB { get; } = Guid.NewGuid();
    public EncounterRoster Roster { get; }
    public DepartureAuthority Authority { get; }
    public TruckInterior Interior { get; } = new(-2, 0, 0, 2, 2, 4);

    public Fixture()
    {
        var crewA = Guid.NewGuid();
        var crewB = Guid.NewGuid();
        var crewC = Guid.NewGuid();
        Roster = new EncounterRoster(Guid.NewGuid(), [(A, crewA), (B1, crewB), (B2, crewB), (C, crewC)],
            [(TruckA, crewA), (TruckB, crewB), (Guid.NewGuid(), crewC)]);
        Authority = new DepartureAuthority(Roster);
    }

    public Departure RequestA() => Authority.Request(A, TruckA, Guid.NewGuid(), true)!;
    public Body[] Bodies() => [new(new(A, 1), LifeState.Alive, 0, 1, 1), new(new(B1, 1), LifeState.Alive, 0, 1, 3.999f),
        new(new(B2, 1), LifeState.Alive, 0, 1, 4), new(new(C, 1), LifeState.Dead, 0, 1, 1)];
}
