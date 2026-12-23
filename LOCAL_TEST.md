# R.E.P.O Rivals two-client test

For one PC and one Steam account, use the configurable synthetic rivals test described below. For two friends on different PCs, use the [internet lobby guide](INTERNET_TEST.md).

## Synthetic rivals

Install **R.E.P.O Rivals 0.1.46** in your Thunderstore test profile. Test runs are isolated automatically. Launch through **Modded** once to create the configuration, then quit. Open `BepInEx/config/repo.rivals.cfg` in the Thunderstore profile and set this key under `[Testing]`. This guide uses the defaults from `[Hotkeys]`.

```ini
[Testing]
EnableDebugMenu = true
```

This setting defaults to `false` and is read when the game launches. While it is off, the saved `SimulateRivals` preference is ignored. After opting in and launching through **Modded**, press **F8** or select **Solo debug (F8)**, then choose **Single Player** and use a disposable run. The selected mode is saved for the next launch.

Press **F8** in solo mode to open the editor from the menu, staging, shop, or a generated mission. Choose one or two crews, enter their stages, and toggle their effects. Select **Apply to next mission**. Rivals saves the applied settings and takes a fresh snapshot when the next map generates. Any mission already loading or being played keeps its original settings.

The system pointer stays visible above F8 and lines up with the controls and text selection. Close with **F8** or **Close (F8)**. Check both over a stock menu, where the stock pointer should return, and during a mission, where mouse look should resume. If you switch scenes with F8 open, the editor closes and keeps only settings you applied.

For the three-crew example, set both rivals to **stage 1** and start a fresh run. Rivals requests three extractors, with one open pad for you and one for each rival. A rival pad can accept settled cargo and bank it for its owner. Removing cargo before the commit lowers that rival's haul. Your map and objective count show your own pads. F8 can show each simulated rival's assigned pads and progress for testing.

With truck placement enabled, Rivals reserves a vanilla opening room for each simulated crew before random room generation. Each room includes that crew's truck and first extractor. The F8 summary displays the reachable truck count. `KeepOwnQuota` estimates the original solo quota from your share of the expanded loot budget.

Switch to live lobby codes with **F7** at the main menu or in staging. Switch back with **F8**. A request made during a mission waits for safe staging. An active code or pairing must finish or be cancelled before switching. Hosting or joining a code requires a separate click after selecting live mode.

**Expand map for rival crews** targets 150% of the largest stock room budget for one rival or 175% for two. With a stage-one local crew and two stage-ten rivals, the base target is 18. The log reports the base target, the target after accounting for required routes and pads, and the number of rooms the game generated. Turning expansion off uses the local stock base with structural space still reserved. Loot and quotas use their own settings.

**Add capped rival enemy pressure** uses the strongest vanilla slot profile and adds at most one low plus one medium slot. At stage one the low/medium/high counts are `1/0/1` solo, `2/0/1` with one rival and `1/1/1` with two. Turning it off uses your exact local vanilla enemy slots.

Use one rival, then two. Confirm the F8 summary reports **1/1** or **2/2 rival trucks reachable**. Walk through each doorway in both directions and check that the Tab map follows the route you walked. Check that each stock truck has its open pad beside it. With added enemy pressure off, the same route should still work. For two stage-ten rivals and a stage-one local crew, look for one local pad and four pads per rival. Closed later rival pads should show the amber ownership warning within 5 m without displaying stock **Ready**. The dot fades in within 13 m, walls hide the cue, and you can still move cargo through the pad.

Read the expanded warning from the button side, then walk sideways while keeping the pad in view. The banner should hold its orientation. Repeat at a later pad that faces a different direction.

## Automatic local discovery

This experimental F7 mode discovers two one-player private crews running under the same Windows account. A live gameplay trial still requires two independently authenticated Steam game clients and disposable runs. The automated queue and pipe checks use test identities and can run without either client.

1. Quit the game, set `EnableLocalDiscoveryTest = true` under `[Matchmaking]` in `BepInEx/config/repo.rivals.cfg`, and relaunch both Rivals-only profiles. Use two separate mod profiles for independent test runs and leave `PrivateInvitationDirectory` blank for this trial.
2. Create one private stock lobby per client. In each lobby, open **Rivals multiplayer → Find rivals** and select **This PC**. If Steam friend discovery and the coordinator are both off, choose **Start search** instead. The opt-in covers the next launch. Both clients should see that another compatible crew is staging before either travels.
3. Start both missions within the queue window. The default is 60 seconds from **Start Game** and 10 seconds for truck staging launches. The first eligible launch gets host priority. Once the original maps are ready, the private transfer still needs the stock roster, region, readiness, and save checks. Leaving the lobby or missing the queue window returns the attempt to stock play.
4. Repeat with **Stop searching**, then with one client outside the window or with `EncounterChancePercent = 0`. Check that both clients continue their own runs. For another attempt, opt in again while staging.

The local queue stores short-lived ticket IDs, compatibility digests, region, and timing under `%LOCALAPPDATA%\REPO Rivals\LocalDiscovery-v1`. A same-user Windows pipe sends the temporary rendezvous code to the reserved process. Steam relay then checks the expected account, block/ignore state, and measured latency up to 180 ms before admitting the test pair. The local trial calls neither Steam lobby search nor Steam lobby creation.

## Shared-folder gameplay test

Use two live game clients with R.E.P.O. Steam build `26893562`, BepInExPack `5.4.2305`, and the same Rivals `0.1.46` files. Give each client its own mod profile and Steam test account. The Rivals code coordinates two stock private lobbies. Each Steam session still handles its own game login.

## Set up the pair

1. Install both DLLs from the package's `BepInEx/plugins/R.E.P.O Rivals/` directory into each test installation. Run each once to generate its configuration, then exit. Use a Rivals-only mod profile.
2. Start a fresh run in each profile. The log should show the separate `BepInEx/RivalsTestData/saves` directories. Restart and confirm each profile reopens its own run.
3. Pick one local folder that both test profiles can write to. Generate a fresh code in PowerShell and copy it to both clients' configuration files.

   ```powershell
   'RIVALS-' + [Guid]::NewGuid().ToString('N').Substring(0, 12).ToUpperInvariant()
   ```

   In both copies of `BepInEx/config/repo.rivals.cfg`, set the same folder and code. Replace the sample values with yours.

   ```ini
   [Fixture]
   EnablePrivateTransport = true
   PrivateInvitationDirectory = C:\Users\Public\Documents\RivalsLocalTest

   [Matchmaking]
   LocalLobbyCode = RIVALS-A341981DEF67
   EncounterChancePercent = 100
   PreGameQueueTimeoutSeconds = 60
   QueueTimeoutSeconds = 10
   ```

4. Restart both clients and host **two separate private stock lobbies** in the same Photon region. A one-player crew is sufficient for the first trial. Join teammates to their own stock lobby through the game's usual Steam invite flow.
5. Wait in your separate lobby menus or truck staging areas so both crews can advertise. Press **Start Game** in the lobby within 60 seconds of each other, or launch the next mission from the trucks within 10 seconds of each other. Launching the mission sets queue priority. Both crews generate their original missions before Rivals moves them into the same private mission. They should arrive at different trucks.

Launch from staging again for a test with `EncounterChancePercent = 0` or with mismatched codes. A missed match should leave each crew playing its own mission. For clean repeat trials, restart both test clients with a fresh code and use disposable saves.

## Playtest checklist

- [ ] Use the same code in two new private lobby menus. Press **Start Game** in client A first and B second, with a gap between 10 and 60 seconds. Confirm that the first mission is shared, the crews start at separate trucks, and the two new saves reopen independently.
- [ ] On another trial, leave the shops several seconds apart and wait in the trucks for more than the queue timeout. Launch the missions within 10 seconds of each other. Confirm that truck launch determines host priority. Swap truck launch order on a fresh trial.
- [ ] Let the window expire, use different codes, and set the chance to zero on one crew. Confirm the original missions continue. Restore the 100% default for the remaining tests.
- [ ] Watch both quotas and maps. Finish one crew's extraction first. Try carrying the same valuable from both clients to check that they share the same physical item.
- [ ] Finish A's quota and keep A outside. Enter A's truck as a full-health B player when its healer is open. Check for one hostile stock-strength pulse. Enter as A and check for friendly healing. Try standing outside and at B's unfinished truck.
- [ ] Down a crew while the other crew is alive. Wait and attempt a rescue using a stock revive item, or place the dead player's head on the surviving crew's extractor before completing its haul. Check that the revived player still belongs to their original crew.
- [ ] With the whole crew down and a rival still alive, open **Esc → Vote surrender** or press **F9**. Check the native dialog with mouse and gamepad. **Back** leaves the current vote in place. **Retract vote** withdraws it.
- [ ] With three crew members, cast one vote and wait more than 30 seconds. The crew should stay on the map without a countdown. With two crew members, one vote starts the countdown. Retract it, verify the clock clears, and vote again to restart at 30 seconds. For the unanimous case, have every member vote and check immediate resolution.
- [ ] Rescue a member while their crew has an active surrender vote. The dialog and countdown should close as soon as the player revives. If the entire crew goes down again, open the dialog and confirm it starts with zero votes and no countdown.
- [ ] Surrender the shared mission's host crew, then repeat with the other crew surrendering first. The surviving crew stays in the same map with its extraction progress and world state. A surviving player takes over host duties before a surrendered host leaves. The surrendered crew enters its own stock arena without advancing its run.
- [ ] With two clients, keep the surviving rival out of the departing truck. Try the host's crew leaving first, then the other crew leaving first. The survivor should keep the same map and be able to finish their run.
- [ ] In both departure orders, look at the top-right corner. The remaining crew should see **Rival crew left** once. Each crew should see **Last map** when leaving, including the original crew sizes after the first crew is gone. Try surrender too and confirm the notices clear before the shop, staging or private arena appears.
- [ ] With an optional third client, put two players in one crew. Leave one of them alive inside the other crew's truck as its door closes, and keep their teammate outside. Check that the stowaway's death and recoverable drops resolve before the truck leaves. The outside player should survive and keep using the same world.
- [ ] Leave a borrowed gun behind and use it after its owner has left. Reopen both disposable saves after the second return. Only the gear's original run should retain its saved ownership.
- [ ] Check the returning crew's balance, level, health, and gear after reopening its disposable save. Compare the other crew's run. Repeat the baseline with the mod disabled.

If a trial stalls, record which lobby left first, the last Rivals message on both clients, and whether each client reached the shared map, the private return room, the shop, or the arena. Keep lobby-code files, Photon IDs, and saves out of shared logs.
