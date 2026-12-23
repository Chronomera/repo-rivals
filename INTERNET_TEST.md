# R.E.P.O Rivals internet test

Rivals **0.1.47** uses Steam Datagram Relay to exchange private invitations and readiness between PCs. Each player uses their own Steam account and copy of R.E.P.O. The game uses its existing Photon connection for the shared mission. **Public rivals** uses the coordinator configured in the release package. This guide uses the default F7 multiplayer shortcut. [Local automatic discovery trial](LOCAL_TEST.md#automatic-local-discovery).

## Install on both PCs

1. Use R.E.P.O. Steam build `26893562` with BepInExPack `5.4.2305`. Import the ZIP into a Thunderstore test profile. To install manually, select **Settings → Browse profile folder** and copy the ZIP's `BepInEx/plugins/R.E.P.O Rivals/` folder into the same path in the profile, replacing any earlier Rivals DLLs.
2. Launch with **Modded**. The configuration and an empty test save list are created automatically. Test runs are stored in `BepInEx/RivalsTestData/saves` within that mod profile. Create a fresh test run on each PC.

Earlier preview runs remain in the disposable profile where they were created. Testers who explicitly marked a Windows save folder with `RivalsDisposable.fixture` can use those runs by setting `UseIsolatedTestSaves = false` under `[Testing]` and restarting. Use this option on the disposable account originally used for the fixture.

## Public rivals preview

Use the regular game menus to make a private lobby. **Rivals multiplayer → Find rivals → Public rivals** opts into the default Rivals pool for the current run, including players outside your Steam friends list. Search resumes at each eligible truck stop until you pick **Stop run search**, leave the run or lose it. Leave `RivalsPoolUrl` blank to use the release build's default. Choose **Steam friends** for friend-only matching, or **Host a code** to invite a particular crew.

Use matching shared mod packages on both PCs. Rivals excludes package folders tagged **Client-side** without **Server-side** in the Thunderstore catalog bundled with the build. Manually installed REPOConfig and MenuLib are recognized by plugin ID. Rivals fingerprints the remaining loaded BepInEx plugin IDs, versions and binaries, installed DLLs and Unity asset bundles, and its rules assembly. Load order is irrelevant. The pool compares fingerprints from two one-player private crews on the supported game build in the same Photon region.

Start searching from each private lobby, then press **Start Game** during the same 60-second window. Use the 10-second window on later truck launches. The first launch registered by the coordinator gets host priority. Try a normal match, then cancel on one side before the other launches. Check that an unavailable pool or an expired window leaves both runs in stock play. Set `RivalsPoolUrl = off` and restart if you want to hide Public rivals.

The shared pool stores expiring queue records with Steam IDs, region and mod fingerprints. Only reserved peers receive each other's Steam ID and offer ID. The pool sees claimed Steam IDs and the relay verifies identities before game data is exchanged. Rivals also checks blocks, measured latency and the private room and save fences during transfer. Keep using disposable runs until real Steam and Photon transfer has been verified. [Public pool health](https://repo-rivals-matchmaking.daringniche5.chatgpt.site/healthz).

The F7 panel refreshes **Eligible queue** every two seconds while open. It counts compatible, unreserved tickets that have launched in your Photon region. **Compatible online** counts other sessions with a matching shared loadout across all regions. Presence uses a random session ID and mod fingerprint, refreshes every ten seconds, and expires after 30 seconds. `ShareOnlinePresence = false` keeps the counts available while disabling presence uploads. The hosted Worker needs `src/Rivals.PublicPool/drizzle/0001_presence.sql` applied before deploying its new population route.

For a local operator trial, run `dotnet ./Rivals.DiscoveryHost.dll` from the separate coordinator ZIP using the ASP.NET Core 11 runtime. Set `RivalsPoolUrl = http://127.0.0.1:38751` under `[Matchmaking]` and restart the modded game. The coordinator stays on loopback. Leave the setting blank on the release build for the hosted pool.

## Find Steam friends without exchanging codes

1. Add each other as Steam friends and confirm you can see each other playing R.E.P.O. Use one private stock lobby per PC, each with just its owner present. Use the same Rivals build and Photon region.
2. In each lobby, open **Rivals multiplayer → Find rivals → Steam friends**. If Public rivals is disabled, choose **Start search**. The consent covers the next mission. The panel shows when a compatible Steam friend is searching. Closing the panel keeps searching. Use **Stop searching** to cancel before the transfer is accepted.
3. Press **Start Game** on each PC within 60 seconds of each other. For later missions, opt in again in truck staging and launch within 10 seconds of each other. The earlier launch gets host priority using the PCs' system clocks. Allow time within the window for Steam discovery and relay setup.
4. Confirm that each crew stays with its original private lobby while staging. Both original missions generate and the existing save checks run before either crew can enter the shared map. If discovery, the relay or readiness fails, check that both stock runs continue independently.

`EnableFriendDiscovery` under `[Matchmaking]` defaults to `true` and controls whether the option is offered. Clicking **Start search** is required on both PCs. Steam rich presence shares a short-lived availability record among friends playing the same game. The private relay admits the reserved pair and checks latency up to 180 ms. [Steam rich presence](https://partner.steamgames.com/doc/api/ISteamFriends#SetRichPresence) · [Steam relay](https://partner.steamgames.com/doc/api/ISteamNetworkingSockets#ConnectP2P).

For a no-peer check, opt in and verify the panel waits without listing a match. Cancel from the panel and verify it returns to the Rivals choices. Opt in again and launch without a friend searching to check the normal stock start. Then try a two-PC match, a cancellation before the second launch, and a launch after the first window expires. The real cross-PC Steam presence update, relay timing and Photon handoff still need a live check.

## Pair with a lobby code

1. Create **two separate private stock lobbies**, one per PC. Each lobby can have just one player. To test the first mission, stay on the lobby screen with the **Start** button visible while you exchange the code.
2. On one PC, select **Rivals multiplayer** in the private lobby menu. **F7** opens the same panel and is available in truck staging. Choose **Host a code**, then **Copy code**. Send the generated code privately to your friend.
3. On the other PC, open **Rivals multiplayer**, then select **Join a code** to open the Join dialog. Choose **Paste code**, then confirm with **Join**. An empty or malformed code shows an error in the dialog and leaves your entry editable. A correctly formatted code starts the connection and shows **Connecting**. **Back** returns to the Rivals menu. For a test with more players, have everyone except the code host join the same code from their assigned stock crew.
4. Wait for **Both private crews are ready** in the panel. Close the panels and press the stock **Start Game** button within **60 seconds** of each other. For a later mission, finish shopping and go to your own truck staging area. Pair there and launch from the trucks within **10 seconds** of each other. The first crew to queue becomes the shared mission's initial host.

Matchmaking discovers crews passively in the private lobby and in truck staging. Each crew's queue window starts when it launches a mission. Crews match as soon as both are eligible and queued. Rivals waits for both original missions to generate and both saves to be verified before it moves either crew into the shared map. An expired queue leaves that crew in its original mission.

Under `[Matchmaking]`, `PreGameQueueTimeoutSeconds` defaults to **60**, `QueueTimeoutSeconds` defaults to **10** for truck launches, and `EncounterChancePercent` defaults to **100**. Each crew's stock host controls its own settings. The relay preview pairs a single two-crew encounter per code. Generate a fresh code for another trial.

If **Rivals multiplayer** is unavailable, verify both lobbies are private and open `BepInEx/LogOutput.log` inside the active Thunderstore profile. Look for `Rivals internet lobby` setup messages. If the panel reports different Photon regions, those stock lobbies cannot pair in this build. If the host fails to respond, check that your friend is still hosting. If the lobby expires, ask for a fresh code. Share the last Rivals log message from each PC when reporting a failure. Keep the lobby code and disposable save files private.

After the first successful pairing, use the [gameplay checklist](LOCAL_TEST.md#playtest-checklist) for extraction, truck beams, rescues, loss, and both departure orders. The offline suite exercises the invitation and consent protocol. The live Steam relay and Photon handoff still need a two-PC playtest.
