# REPuzzle supplementary-generation compatibility (draft)

This opt-in API excludes explicitly registered additional modules and valuables from the mandatory generation counts in StockExtractionHooks.HasSpawnedBudget and the crew-funding check in StockCrewExtraction.VerifySpawnedValue. No content is registered by RIVALS itself.

- Register each actual Module and ValuableObject instance, on each peer that evaluates the checks, before the checks run. A marker is attached to the instance, not its current location.
- On placement rollback, unregister retained objects; destroyed Unity objects are not counted and weak keys do not retain managed wrappers.
- Preserve native and required MoreExtractTypes room behavior; do not mark required content as supplementary.
- Layout digest and normal extraction settlement stay unchanged. Bonus valuables can be extracted normally when reachable.
- If API version 1 is missing or registration fails, REPuzzle must not inject supplementary content ahead of mandatory budget checks.
- This is not a reservation API or a multiplayer handshake; REPuzzle still needs to implement both and prove that game generation, stock loot checks, navigation and crew settlement are correct.
- Verify in game with one, two and three crews: bonus-only loot must never rescue a failed base budget; unmarked native loot still qualifies; bonus valuables remain extractable after unlock; layout digests agree; rollback and reconnect do not lose classification.

Build and runtime validation are pending the pinned R.E.P.O. assembly and a multiplayer test fixture. Do not merge as a verified compatibility release yet.
