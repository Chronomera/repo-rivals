# R.E.P.O Rivals

Version 0.1.34 is a test build for R.E.P.O. v0.5.4, Steam build `26893562`, Unity Mono `6000.3.28f1`. On a disposable profile, choose **Rivals multiplayer** in your private lobby or press **F7**. **Find rivals → Public rivals** uses the build's shared pool. It pairs crews with the same loaded mods and keeps matchmaking separate from the regular R.E.P.O. lobby. Lobby codes, Steam friends, and same-PC discovery are also available. See the [internet lobby guide](INTERNET_TEST.md) and the [local test guide](LOCAL_TEST.md).

## Build and stage

From PowerShell 7 with the .NET 11 SDK:

```powershell
./tools/Build.ps1 -DownloadDependencies
```

After the first download, `./tools/Build.ps1` uses the pinned local archive. Steam library discovery is automatic. For a machine-local override, pass `-GameDirectory 'D:\SteamLibrary\steamapps\common\REPO'` or set `REPO_GAME_DIR`. The script checks the installed game hash, builds the plugin and rules assembly, verifies the stock hook signatures, runs deterministic checks and inspects the resulting ZIP. Outputs are staged under `artifacts/`.

Builds include the verified shared HTTPS pool by default. Operators can override its bare HTTPS origin with `-RivalsPublicPoolOrigin`. Hosted coordinator source and its peer-free checks are in `src/Rivals.PublicPool`. Run the Worker checks with `node src/Rivals.PublicPool/scripts/check.mjs`.

The plugin targets .NET Standard 2.1. The sole mod dependency is BepInExPack `5.4.2305` with BepInEx `5.4.23.5` and HarmonyX `2.9.0`. It uses the game’s bundled Facepunch Steamworks, Photon PUN and Photon Voice assemblies. REPOLib is unnecessary for the observer. Other mods are outside the baseline test profile.

## Run the two-origin fixture locally

`./tools/Build.ps1` generates separate level 4 and level 9 saves, records their file and gameplay hashes, and exercises both departure orders. The saves contain different balances, health, upgrades and charges on tools with identical names. Each includes an absent historical member. The fixture checks both scopes after the first crew returns and independently reopens both saves after the second return.

The build prints a `DISPOSABLE FIXTURE` directory under `artifacts/fixtures/` and reopens its files in a fresh process. To repeat that read, pass the printed directory:

```powershell
dotnet ./tests/Rivals.Checks/bin/Release/net11.0/Rivals.Checks.dll --reopen-fixture '<printed fixture directory>'
```

The `.rivals-run` files use the transport fixture format. The build also writes saves with the shape of the stock run dictionaries. In fresh processes it reopens a pair for each departure order and checks payout, HP, inventory slots, item ownership and charge. It also reopens the unchanged pair from a rejected shared map.

## Disposable private profile

Use a separate Windows user or VM, a test game installation and authorized Steam test accounts with access to R.E.P.O. Turn off Steam Cloud for the game on those test accounts before generating saves. Start with a fresh private profile and only the pinned loader. Keep generated runs and diagnostic files under that test profile. The R.E.P.O. mod-manager profile separates plugins and their configuration. Windows user and Steam account isolation are also needed for game saves, preferences and Cloud state.

Copy the two DLLs from `BepInEx/plugins/R.E.P.O Rivals/` in the ZIP into the equivalent folder of the disposable profile. Boot once to create `BepInEx/config/repo.rivals.cfg`. To enable diagnostics, set `ObserveStock = true` under `[Diagnostics]` and restart. Look for `Stock diagnostics active` in the loader log. The plugin's NDJSON trace is written to `BepInEx/RivalsDiagnostics/`. Collect the Rivals trace files and your test notes. The general game and loader logs can contain account information.

For the native audit, generate both stock saves through the game in the disposable profile. Put an empty `RivalsDisposable.fixture` marker in that profile's Unity persistent data directory, alongside `saves`. In `[Fixture]`, set `AuditTwoNativeSaves = true` and set `OriginSlotA` and `OriginSlotB` to the two stock save folder names. Restart. The audit calls the stock read-only getters for level, balance, haul and lives, and checks the complete save bytes before and after each read. It reports the four values and whether both reopens agreed. Use the stock save menu in the disposable profile for trials that need to load a save into gameplay.

## Disposable private mission trial

Use the same trusted, writable invitation directory on all disposable clients. Set `EnablePrivateTransport = true` and `PrivateInvitationDirectory` in `[Fixture]`, then restart with Rivals as the only plugin. The invitation uses the exact test accounts' authenticated Photon user IDs. Keep those IDs in the private directory.

Place `rivals-invitation.tsv` in that directory. For several eligible pairings, place one invitation per immediate subdirectory under the same root. Use tabs between columns, fresh GUIDs in 32-character format without dashes, and a UTC expiry expressed as Unix seconds. The creator must be one of the two original save authorities. The clients use their existing Photon region and a fresh invitation for each attempt.

| Row | Fields after the row name, in order |
| --- | --- |
| `RIVALS1` | Encounter GUID, private room GUID, creator member GUID, expiry, Photon region |
| `MAP` | Exact stock mission asset name from the installed game's run level list, shared difficulty level |
| `PARTY` | Party GUID, run GUID, origin-room GUID, save-authority member GUID, roster revision |
| `PEER` | Party GUID, member GUID, authenticated Photon user ID |

Use two `PARTY` rows and a `PEER` row for each consenting account. Each party enters its own private stock lobby or truck staging area. The fixture checks potential matches passively in staging. Priority comes from the order in which crews launch their missions. Under `[Matchmaking]`, `PreGameQueueTimeoutSeconds` defaults to `60` and `QueueTimeoutSeconds` defaults to `10` for truck launches. When the window expires without a pairing, that crew continues its original mission.

The shared Photon connection begins only after both crews have loaded actual missions in their original rooms. The ready files bind each member to the observed origin room and hold the two save seals and each origin's stock extraction requirement. Every peer arms its save and scene guard before movement starts. The origin save authority waits for its companions to leave first.

The new hidden room confirms closed admission and the origin seals. Each client loads the configured stock scene with scene synchronization disabled. The game clients exchange scene readiness and layout fingerprints automatically behind the loading screen.

## Crew entrances and discovery

Each crew starts in its own vanilla opening room with its truck and first extractor together. Rivals reserves the opening-room positions before other rooms grow and uses the current level's stock room pool for the additional instances. Each opening connects through a regular first module. Collision floors at both doorways, a complete walking route, and clear stock spawn positions gate shared play.

With one rival, the map targets 150% of the largest single stock room budget. F8 with two rivals targets 175%. The generator rounds up and allows room for the stock truck approaches and required extraction rooms. Value and loot counts by size still combine both crews' stock budgets, and each crew keeps its own quota. If the generated map cannot support both quotas or misses the shared size or value minimum, both crews return to their original mission.

Enemy generation starts from the strongest complete vanilla crew profile by weighted low, medium and high slots. Additional crews can add up to one low and one medium slot, with no bonus high slots. The game still chooses enemy types and groups from its stock pool. Patrol and pursuit use stock paths. Shared final-extraction pressure begins after every crew still on the map meets its extraction quota.

Purchased gear starts at its owning crew's truck. At departure, that crew's save settles its equipment and remaining charge. A rival's consumption or destruction before departure restores the pre-theft state to the owning run. Gear left in the building stays available for ordinary stock use, including an item a surviving rival already holds. When the rival leaves, that borrowed item stays out of their save. The remaining crew receives only the digest needed to acknowledge the departing crew's settlement. Live Photon and native ES3 verification require two disposable crews.

Stock join notices, spectator targets, truck map markings and player or death-head markers are scoped to the local crew. The stock nameplate checks line of sight, so players can still identify someone they see in the mission.

## Crew extraction

Each party brings the number of points and per-point target from its own generated stock mission. The shared map requests enough points and value for both crews. The allocator uses complete stock NavMesh routes to both trucks and chooses the shortest combined walking distance while meeting both point counts. It also checks that the spawned loot can be divided into two loads sufficient for the two obligations before enabling extraction. Each crew starts with one open assigned pad. Every crew can move loot through the physical pads, and credit follows the pad's owner.

An amber dot appears near a rival truck or extractor when you have a clear view. Up close, a pulsing red **DO NOT ENTER** banner spans the rival truck doorway. The amber-and-black **RIVAL EXTRACTOR** caution faces the stock button approach. These warnings are presentation cues. Your own trucks and pads use the usual objectives and interactions.

## Rejected shared missions

Movement and grabbing are held during shared startup. The Photon master releases play after every participant has reported the same layout. With an unresolved truck, incompatible routing, missing loot or conflicting layout receipts, the startup can instead authorize the original parties to return to separate private rooms. Once each room verifies its unchanged save, the mod regenerates its original stock mission asset at the original run level. The map geometry can reroll through normal generation. The rejected attempt grants no payout or progress. This fallback covers synchronized startup with the original roster present. Live recovery and unexpected disconnect handling remain open.

Each crew can open or cancel its own point while the other crew extracts. A point credits its assigned crew after the room confirms that its cargo was consumed. Loose valuables remain shared until commitment, including money bags returned by earlier extractions. Before the final point, excess value returns as a physical stock bag. The crew banks excess on its final point. The HUD shows local points and quota progress or the load and target at the local active point. Map markers and return guidance follow the local crew. A held extraction tracker searches the holding crew's available points. The trial disables the stock Sunstone replacement loop for shared missions so it cannot replace destroyed quota loot.

The replicated ledger records quota credit and banked dollars for each crew. At successful departure it also records the native whole-thousands earnings from each machine. Full stock extraction effects, cosmetics and head revival through the extractor remain open. Coverage includes offline transactions and installed-game binding checks. Live Unity presentation, cargo physics and Photon extraction remain unverified.

## Crew departure and native payout

After shared mission generation, either crew can depart once its extraction is complete and all its living members are in its own truck. The adapter moves the solid door to its closed pose, checks the portal, then samples the stock body capsule centers once. The inward face of the solid door is the exclusive threshold.

Only captured living rivals' clients execute the stock death. The room waits for each victim's inventory receipt, witnesses' closure acknowledgements, stock death completion, the exact released drops and the recoverable head. The stock no-death bonus follows the victim's crew for this event. Everyone applies the ordered transition before the host can request fresh save reopens or submit a master switch. A runtime log measures local closure to stock death completion when the victim owner sees both.

The handoff binds the generated layout and both crews' settled extraction ledger. When the simulation master leaves first, the successor retains the same world. The adapter checks the damaged valuable and active enemy when that witness is available. Otherwise it checks stock room-module authority and continued fixed simulation with a live survivor. When the current master stays or the last crew leaves, the departure proceeds without electing a new master.

The returning crew verifies its sealed origin in a fresh private room. Its original save authority stages and reopens a native ES3 copy with the crew's payout, health, equipment updates, one level advance and the stock shop checkpoint. A durable receipt covers the atomic replacement and repeated attempts. The crew waits for its own stock shop scene before starting stock generation. The settlement preserves saved lives, upgrades and historical members. Live save reopens, charge transfers and disconnect recovery remain open.

## Private test checklist

1. **Stock control.** Run an unmodified disposable game through a private mission, extraction, truck departure, shop and next mission. Repeat for a wipe, exit and reopen. Record normalized checkpoints for level, money, haul, HP, upgrades and gear slots/charges. Repeat with the observer installed and disabled, then with it enabled. Use equivalent starting fixtures and actions. Compare results and check that the disabled profile creates no new Rivals trace.
2. **Connection loss.** With two private test clients, repeat the enabled run. Disconnect one during generation, then repeat in a fresh run with the stock host disconnecting during play. Capture Photon, Steam, voice and scene events on both sides. Verify the ordinary exit and save results after reopening. Mark a trace that reaches `trace_limit` as incomplete.
3. **Closure calibration.** Record the mission truck and doorway collision using different frame rates. Align the footage with `truck_door_open_sample`, `truck_screen_motion_sample`, `truck_screen_advance`, `truck_body_sample`, `change_level` and scene events. Establish separate evidence for the screen cue, animation endpoint and physical closure. Check the stock capsule reference for crouched, tumbling, carried and mounted avatars, then measure the exclusive doorway face against the real truck volume.
4. **Transfer feasibility.** Use two separately hosted generated runs at levels 4 and 9, with two players each and identically named tools with different charges. In the live fixture, have both parties move the same damaged valuable in one private stock-map room. Let the non-host party return to its origin first. Repeat with roles reversed and then with the current master party leaving first. Reopen the local save on each origin host before the handoff and again after verifying each closed return room. Compare Steam ownership, Photon master changes, voice and object continuity. Keep every live run private.
5. **D01.** After shared stock-map startup can bind the truck and world, keep B2 outside A’s truck grabbing a damaged valuable while B1 is trapped inside at full closure. Confirm B1’s single death, dropped inventory and reachable head before A enters transition or hands off authority. Check B2 remains on the same map, can rescue B1 and can complete B’s run. Reopen both saves and check exactly one advancement per successful crew. Repeat with A losing and with comparable roles reversed.

Trace rows have a per-process sequence, monotonic timestamp, frame, scene ordinal, room ordinal, Photon master actor number, role and bounded numerical observations. Object IDs are process-local. Photon view IDs are room-scoped. `crew`, `encounter` and `epoch` are empty in stock mode. Confirm persistence by reopening the save after a method records its `enter` or `return` event. `runPhase` uses `0` for other, `1` for mission, `2` for shop, `3` for arena and `4` for lobby. Door sample flags are bit 0 opening and bit 1 fully open. Screen sample flags are bit 0 closing, bit 1 animation cue, bit 2 active and bit 3 timer at its endpoint. A sample counts enabled solid colliders on each component and its active descendants. Body samples use the midpoint of the stock avatar capsule in the observed component's local coordinate system. The observation records the stock `inTruck` flag separately so it can be compared with the physical doorway.

The private adapter prepares hidden Photon rooms and uses expected users to reserve slots. The callback target checks server-assigned senders against the authenticated room roster and exchanges bounded save proofs over reliable room events. Starting a host handoff also requires a fresh reopen from each active origin, every active peer to arm its master-change guard, and the survivors to confirm continuity before the outgoing crew leaves. [Photon matchmaking and slot reservation](https://doc.photonengine.com/pun/current/lobby-and-matchmaking/matchmaking-and-lobby) · [Photon room events](https://doc.photonengine.com/pun/current/gameplay/rpcsandraiseevent)

## Disable and recover

Set `ObserveStock = false` and restart to disable the observer. For removal, delete the two Rivals DLLs from the disposable profile and restart. Keep trace files separately if needed. To repeat a failed test or recover interrupted stock testing, reopen the verified disposable checkpoint or regenerate the fixture.
