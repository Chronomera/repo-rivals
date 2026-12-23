# R.E.P.O Rivals

Up to three crews can loot the same building in separate R.E.P.O. runs. Each crew brings its own truck, extractors, quota, and save. Help rivals haul valuables, race them to the good loot, or fight over it.

## Get started

1. In **Thunderstore Mod Manager**, select **R.E.P.O.** and install **Rivals** by **Mana_Engine**. The manager installs BepInExPack with it.
2. Everyone playing needs **the same Rivals version and shared mods**. Rivals ignores client-only packages described below. Launch with **Modded**.
3. In a private lobby, look for **REPO Rivals** in the top right. Press **F7** to open **Rivals Settings** or the group roster once a Rival Lobby run starts.

## Hotkeys

With the game closed, edit `[Hotkeys]` in your profile's `BepInEx/config/repo.rivals.cfg`.

| Setting | Default | Action |
| --- | --- | --- |
| `Multiplayer` | `F7` | Open Rivals Settings or Rival Groups |
| `SoloDebug` | `F8` | Open solo debug when enabled |
| `SurrenderVote` | `F9` | Open the surrender vote when eligible |

Use Unity key names such as `F10` or `Home`. Set a shortcut to `None` to disable it.

## Find another crew

| Who you want to meet | What to choose |
| --- | --- |
| Anyone | **Join Queue** in a one-player private lobby. Public queue searches for the rest of your run. |
| Steam friends | Turn on **Friends only** in **Settings**, then choose **Join Queue**. Friends can opt in from their own one-player lobbies. |
| Private crews | Choose **Private crews 2** or **3** in **Settings**, then **Host a code → Copy code**. The other crews choose **Join a code** from their own private lobbies. |
| Players in one recruiting lobby | Choose **Create Rival Lobby** to switch the current lobby to three rosters. Pick a crew, then the host starts the run. |

Start your missions close together. From **Start Game**, the first crew waits up to **60 seconds** by default. On later missions, search while you're in the truck before launch. The wait there is **10 seconds** by default. If the window runs out, you continue your own mission. Your regular lobbies stay private.

The queue resumes at eligible truck stops until you choose **Leave Queue**, leave the run, or lose it. **Rival crew ready** appears when a compatible crew is searching. A solo player in the queue can also choose **Join Rival Lobby** when a compatible recruiting lobby is offered.

Private codes wait for the chosen number of crews again at each map. **Continue without rivals** lets your crew load the current map on its own while the code is waiting.

A Rival Lobby holds up to six players in each of its three crews. While recruiting, the host can choose **Return to Standard Lobby** once everyone fits within the normal player cap. Each group gets a separate crew lobby for staging and shops. Press **F7** to open **Rival Groups** and request a swap at the next shared staging transition. The crew captain stays with the crew that owns the save.

Private codes show build, Photon region, and mod-loadout mismatches. Open **Compare mods → Share mod list** on both clients to compare plugin IDs, versions, and files. **Copy details** copies the differences.

The top-right mission HUD shows eligible groups in your Photon region and whether any rivals are on your map. **Rivals Settings** shows compatible online sessions across regions. Use **Share presence** to control whether your own session contributes to the online count.

**Rivals found, but you have extra mods** appears when a crew in the public queue has a subset of your shared loadout and no exact match is available. **View mods** lists the extra items on your profile for the closest match.

## Client-side mods

Rivals skips mod-manager packages that its bundled Thunderstore catalog lists as **Client-side** only. That includes REPOConfig, MenuLib, Clear UI, and REPO HD. Packages also tagged **Server-side** still need to match. Rivals also recognizes the REPOConfig and MenuLib plugin IDs in manual installs. The same compatibility rules apply to matchmaking, private codes, and the player counts.

In `[Compatibility]` in `BepInEx/config/repo.rivals.cfg`, add other known client-only BepInEx plugin IDs to `AdditionalClientOnlyPluginIds` as a comma-separated list. This skips those plugins and their DLLs. Extra dependencies and asset bundles still go through package or file matching. Set `ExcludeClientSideMods = false` to disable automatic exclusions. Restart after editing either setting.

## In a shared mission

- **Follow your own objectives.** Your map and quota tracker show your crew’s extractors. Nearby rival equipment has an ownership warning. Carry your loot to your own pad for credit.
- **Cart controls belong to their crew.** You can still grab and move a rival cart. The small **RIVAL CART** label identifies its powered handle.
- **Leave in your own truck.** Once your crew finishes its quota, you can leave and progress your run. The other crew can keep playing.
- **If your whole crew goes down**, you can wait for a rescue or open **Esc → Vote surrender**. You can retract your vote. Half the crew starts a 30-second countdown, everyone voting yes ends the run immediately, and a revive clears the vote.
- **Return after a brief disconnect.** Rivals holds your original seat and attempts to rejoin while the game stays open. The shared mission pauses until the room and payouts are verified. Rejoining is available during active play, before a crew starts departing.
- **See how each crew did.** **Rival crew left** appears when the other crew leaves. **Last map** shows each crew's starting size, extracted value, bonus payouts, rescued players, and departure outcome.

### Rival warnings

**Rival truck**

![The DO NOT ENTER warning across a rival truck doorway](https://raw.githubusercontent.com/Chronomera/repo-rivals/7605d75daf410560b51d4bea31fd79aef327a2b0/media/thunderstore/rival-truck.jpg)

**Rival extractor**

![The yellow RIVAL EXTRACTOR warning above a rival crew’s extraction pad](https://raw.githubusercontent.com/Chronomera/repo-rivals/7605d75daf410560b51d4bea31fd79aef327a2b0/media/thunderstore/rival-extractor.jpg)


## Compatibility and feedback

This preview targets **R.E.P.O. v0.5.4** on Steam build `26893562`. Live multiplayer still needs more playtesting. If something goes wrong, share your Rivals version, mod list, and what happened. [Report an issue on GitHub](https://github.com/Chronomera/repo-rivals/issues)

## Optional bonus extracts

Install matching versions of More Extract Types and Rivals on every participant's client to enable compatible bonus rooms in a shared mission. The activating crew receives the bonus payout, including later drawers in the same room. The expiring tram instead pays each crew for its own carriage. Bonus payouts do not satisfy mandatory extraction quota.
