# R.E.P.O Rivals 1.0.0 multiplayer playtest

Use R.E.P.O. Steam build `26893562`, BepInExPack `5.4.2305`, and separate Steam accounts with the same Rivals version. Import the Thunderstore ZIP into a test profile and launch with **Modded**. Use fresh disposable runs. With `UseIsolatedTestSaves = true` under `[Testing]`, Rivals saves them in `BepInEx/RivalsTestData/saves` inside each profile.

Use the same Photon region and shared mods on all clients. Rivals excludes packages tagged **Client-side** without **Server-side** in its bundled Thunderstore catalog. It also recognizes manually installed REPOConfig and MenuLib by plugin ID. A shared mod present on one side needs to be present at the same version on the others.

## Whole-run queue and population

1. Make one private lobby per player. Use **REPO Rivals → Join Queue** in each. Leave `RivalsPoolUrl` blank to use the hosted pool.
2. Check that **Leave Queue** cancels the search. Queue again, then press **Start Game** on both clients within 60 seconds. Later truck launches use a 10-second window by default. Verify the queue resumes at the next eligible truck stop and **Rival crew ready** appears while a compatible crew is searching.
3. Check the mission HUD for the compatible regional queue count and whether rivals are on the current map. **Settings** also shows compatible online sessions across regions. Turn off **Share presence** on one client and check that it can still see the counts.
4. Repeat after turning on **Friends only** in both clients' settings. Both players must be Steam friends and visible as playing R.E.P.O.
5. Give the viewing profile one additional shared mod. Check for **Rivals found, but you have extra mods** and confirm **View mods** lists the extra mod. Check the reverse direction, then add a third profile with an exact match. The warning should be hidden in both cases.
6. Repeat a queue attempt with the second client outside the launch window and check that stock play continues.

The public pool counts compatible, unreserved crews that have launched within the window. Presence refreshes every ten seconds and expires after 30 seconds. The pool stores expiring queue records with Steam IDs, region, and loadout fingerprints. Steam Datagram Relay checks identities before private rendezvous data is exchanged.

## Private join codes

1. Make two or three separate private lobbies. In the code host's **Settings**, select **Private crews 2** or **3**, then **Host a code → Copy code**. All other players open **Join a code**, paste the code, and confirm. Keep this code private.
2. For a three-crew trial, start on two crews and check that they stay in staging. Start the third crew and verify that the teams arrive at separate trucks in the same mission.
3. Finish the map, shop separately, and start the next map with the same code. Confirm each crew waits for the selected count again. On another start, choose **Continue without rivals** and confirm the current map loads independently.
4. Try a malformed code and a shared-mod mismatch. Check that the client reports the problem and remains in its own lobby.

## Rival Lobby

1. From an ordinary private lobby, use **Create Rival Lobby**. Check that the lobby screen displays three crew columns and keeps its stock controls. Join and change crews. Choose **Return to Standard Lobby** as the host and confirm the original player list returns. Repeat with more players than the normal lobby cap and confirm the lobby waits for enough players to leave before reverting.
2. Leave a second solo player in a compatible queue and verify **Join Rival Lobby** appears while recruitment is open. Repeat using friends-only settings with a Steam friend. Confirm a mismatched profile receives no offer.
3. Press **Start Game** with a single crew and verify recruitment stays open. Form two or three crews, then start again. Check that each crew has separate staging and shops and rejoins the others only on shared maps. Verify the roster persists through multiple missions.
4. Press **F7** to open **Rival Groups**. Request a swap, check that the player remains in the current group through the current map, then verify the swap at the next shared truck transition. Try two members swapping between full crews and verify that the crews remain within six players each. The captains stay with their saves.
5. Follow the [gameplay checklist](LOCAL_TEST.md#playtest-checklist) for extractors, truck doors, rescues, surrender, reconnect, and separate departures.

## Local coordinator

Run `dotnet ./Rivals.DiscoveryHost.dll` from the separate coordinator ZIP using the ASP.NET Core 11 runtime. Set `RivalsPoolUrl = http://127.0.0.1:38751` under `[Matchmaking]` and restart the modded game. This instance stays on loopback. See the [local automatic discovery trial](LOCAL_TEST.md#automatic-local-discovery) for the named-pipe fixture.

For matchmaking failures, check the last Rivals lines in each profile's `BepInEx/LogOutput.log` and record what each crew did before the error. Keep invitation codes and save files private.
