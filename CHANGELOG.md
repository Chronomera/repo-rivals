# Changelog

## 1.0.0

- Added the native **REPO Rivals** lobby section with **Join Queue**, **Settings**, and **Create Rival Lobby**.
- The mission HUD shows eligible crews and whether a rival crew is present on your map.
- Private codes wait for two or three crews at each mission launch. **Continue without rivals** skips the private encounter for that map.
- **Create Rival Lobby** switches the existing lobby to three crew lists. The host can return to the standard lobby before starting. Players can request a crew swap for the next staging transition after the run starts. Each crew keeps a separate truck, shop, and save.
- The public queue can show **View mods** when an available crew only lacks mods on your profile and there are no exact matches available.

## 0.1.47

- Public rivals searches for the rest of the run after you opt in. Truck staging alerts and **Stop run search** remain available.
- Matchmaking, private invites and population counts skip packages tagged **Client-side** without **Server-side** in the bundled Thunderstore catalog. The profile config accepts additional client-only plugin IDs.
- Rivals uses stock menus for multiplayer, surrender, debug mode selection and solo settings. HUD notices use the game's HUD font and material.

## 0.1.46

- Added configurable multiplayer, solo debug, and surrender vote shortcuts under `[Hotkeys]`. The defaults are F7, F8, and F9.

## 0.1.45

- Opt into public matchmaking for the entire run and see a **Rival crew ready** alert in truck staging.
- Rejoin a reserved seat after a brief disconnect during an active shared mission. Rivals verifies the original room, crew and extraction ledger before resuming.
- See game build, Photon region and mod-loadout mismatches for private invites. Both players can agree to compare plugin IDs, versions and files.
- See each crew's extracted value, bonus payouts, rescues and departure outcome in **Last map**.
- See the eligible queue and compatible online session counts in F7. The hosted pool needs the updated Worker and population database migration to report these counts.

## 0.1.43

- Add optional More Extract Types support in Rivals shared missions. Install matching versions of both mods for every player to use the new bonus rooms.
- Preserve the activating crew's payout for bonus extracts and successive drawers. The expiring tram pays each crew for cargo on its own carriage.
- Keep optional payouts separate from mandatory extraction counts and quota. Rivals can run without More Extract Types.

## 0.1.41

- A crew can use powered controls on its own carts. Any crew can grab and move a cart with the normal grab beam.
- Added a small **RIVAL CART** warning above the control handle. Only opposing crews see it, from the side where they would approach the controls.
- Reworked the mod page's setup guide and added screenshots of the rival truck and extractor warnings.


## 0.1.36

- Added a top-right **Rival crew left** notification for crews still in the shared mission after a rival crew departs.
- Added a **Last map** recap when your crew leaves. It shows how many crews shared the map and how many players started in each crew, including crews that already left.
- Departure notifications are limited to the shared map and its exit. They clear before the next scene, including the shop, staging, and the private arena.
