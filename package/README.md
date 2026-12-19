# R.E.P.O Rivals

Separate private crews can meet in one R.E.P.O. mission. Each crew gets its own truck, extraction points, quota, and run progression. Rival crews can compete for loot, fight, or help each other.

## Experimental preview

Use R.E.P.O. v0.5.4 on Steam build `26893562` with BepInExPack `5.4.2305`. Use a throwaway save with Steam Cloud disabled. Rivals requires an empty `RivalsDisposable.fixture` file in the disposable Windows account's game data folder, next to `saves`. This is usually `%USERPROFILE%\AppData\LocalLow\semiwork\REPO`. Thunderstore profiles under the same Windows account share these saves. Use a separate Windows account if you want to keep that account's saves.

## Find a rival crew

1. Install the same mods and versions on both PCs. Start R.E.P.O. through **Modded**.
2. Create your own private lobby. Choose **Rivals multiplayer → Find rivals → Public rivals** to search the built-in pool for one mission. **F7** opens the same menu. Public rivals pairs two solo crews on the same Photon region. Steam friend matching and private invite codes are also available.
3. Start both missions within the queue window. By default you have 60 seconds from the private lobby and 10 seconds from truck staging. Searches that miss the window continue with stock play.

If your crew goes down while a rival is still alive, open **Esc → Vote surrender** or press **F9**. The 30-second countdown starts at 50 percent. You can retract your vote, and unanimity is immediate. A revive cancels that crew's vote. The other crew keeps playing, with a verified host handoff if the surrendered crew held the shared mission's host role.

The automated tests cover the coordinator, vote rules, and simulated host handoff. Shared Unity play, the live Steam and Photon handoff, and native save recovery with real peers still need a multiplayer playtest. Use the included `INTERNET_TEST.md` and `LOCAL_TEST.md` for setup and test cases.
