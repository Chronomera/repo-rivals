# R.E.P.O Rivals

Two crews can loot the same building in separate R.E.P.O. runs. Each crew brings its own truck, extractors, quota, and save. Help the other crew haul valuables, race them to the good loot, or fight over it.

## Get started

1. In **Thunderstore Mod Manager**, select **R.E.P.O.** and install **Rivals** by **Mana_Engine**. The manager installs BepInExPack with it.
2. Everyone playing needs **Rivals and the same other mods and versions**. Launch with **Modded**.
3. Each crew makes **its own private lobby**. Open **Rivals multiplayer** in that lobby, or press **F7**.

## Hotkeys

With the game closed, edit `[Hotkeys]` in your profile's `BepInEx/config/repo.rivals.cfg`.

| Setting | Default | Action |
| --- | --- | --- |
| `Multiplayer` | `F7` | Open Rivals multiplayer |
| `SoloDebug` | `F8` | Open solo debug when enabled |
| `SurrenderVote` | `F9` | Open the surrender vote when eligible |

Use Unity key names such as `F10` or `Home`. Set a shortcut to `None` to disable it.

## Find another crew

| Who you want to meet | What to choose |
| --- | --- |
| Anyone | **Find rivals → Public rivals**. The built-in pool pairs two one-player crews with matching mods. |
| Steam friends | **Find rivals → Steam friends**. Both players start searching from their own one-player lobbies. |
| A specific crew | One crew chooses **Host a code → Copy code** and shares it privately. On the other crew, choose **Join a code → Paste code → Join**. Wait for **Both private crews are ready**. |

Start your missions close together. From **Start Game**, the first crew waits up to **60 seconds** by default. On later missions, search while you're in the truck before launch. The wait there is **10 seconds** by default. If the window runs out, you continue your own mission. Your regular lobbies stay private.

Choose **Find rivals → Public rivals** for the next mission or **Find rivals → Entire run** to search at each eligible truck staging stop. **Rival crew ready** appears when a compatible crew is searching. Launch from the truck to queue. **Stop run search** turns off the opt-in. Leaving the run or losing it also clears the opt-in.

Private codes show build, Photon region, and mod-loadout mismatches. Open **Compare mods → Share mod list** on both clients to compare plugin IDs, versions, and files. **Copy details** copies the differences.

The **Rivals multiplayer** panel (F7) shows **Eligible queue** for other players with your exact mod loadout who are waiting for a match in your Photon region. **Compatible online** counts other active Rivals sessions with that loadout across all regions, including players who are outside the queue. While Rivals is enabled, it sends a temporary session ID and mod fingerprint to the configured pool. Set `ShareOnlinePresence = false` under `[Matchmaking]` in `BepInEx/config/repo.rivals.cfg` to view counts without contributing your session.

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
