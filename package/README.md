# R.E.P.O Rivals

Separate private crews can meet in one R.E.P.O. mission. Each crew gets its own truck, extraction points, quota, and run progression. Rival crews can compete for loot, fight, or help each other.

## Experimental preview

Install the ZIP with BepInExPack `5.4.2305` and launch **Modded**. This test release supports R.E.P.O. v0.5.4 on Steam build `26893562`. Rivals creates its configuration and a fresh set of test save slots automatically. The test runs live under `BepInEx/RivalsTestData/saves` in that mod profile. Launch vanilla for the regular game save list.

## Find a rival crew

1. Install the same mods and versions on both PCs. Launch **Modded** and start a fresh test run.
2. Create your own private lobby. Choose **Rivals multiplayer → Find rivals → Public rivals** to search the built-in pool for one mission. **F7** opens the same menu. Public rivals pairs two solo crews on the same Photon region. Steam friend matching and private invite codes are also available.
3. Start both missions within the queue window. The encounter chance defaults to 100% for eligible launches. The window is 60 seconds from the private lobby and 10 seconds from truck staging. Searches that miss the window continue the original mission.

If your crew goes down while a rival is still alive, open **Esc → Vote surrender** or press **F9**. The 30-second countdown starts at 50 percent. You can retract your vote, and unanimity is immediate. A revive cancels that crew's vote. The other crew keeps playing, with a verified host handoff if the surrendered crew held the shared mission's host role.

The automated tests cover save routing, the coordinator, vote rules, and simulated host handoff. The first in-game save, shared Unity play, and native save recovery with real peers still need a playtest. Use the included `INTERNET_TEST.md` and `LOCAL_TEST.md` for test cases and optional settings.
