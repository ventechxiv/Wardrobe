# Smart Priority, conflict resolution and item reassignment

Requested by the user on 2026-12-01 (spec: "Smart Priority and Automatic Conflict Resolution" +
"Dynamic Item Reassignment and Equipment Association Management"). This page records the design and
what is actually built. Nothing here is claimed to work in game until `PROGRESS.md` says it was tested.

## Smart Priority (built, step 1)

Turning a mod on (All Mods grid, list, inspector or Items tab) goes through `SmartPriorityService`:

1. Collection = the local player's effective collection (`ModLibraryService.Snapshot.Collection`).
   Character profiles exist (dropped, then brought back by the user on 2026-12-01; see `ROADMAP.md`), but Smart Priority does not
   read them: it always works on your character's effective collection.
2. Effective settings of every mod (`GetAllModSettings`, inheritance included, temporary settings included).
3. The selected mod's contents are read fresh from its `meta.json`; other enabled mods come from the
   stored analysis (`mod_options` + `mod_files`, `IPriorityStore.GetStoredContentsAsync`).
4. Active resources = default data + selected options (or the definition's `DefaultSettings` when the mod
   has never been configured). File redirects and file swaps both count.
5. `SmartPriorityPlanner` (pure, unit-tested) finds enabled mods sharing active game paths and classifies each:
   - **MutuallyExclusive** (identical files), **Direct** (the other mod is fully covered), **Partial** (it keeps some files: mixed look).
   - Shared dependency paths (body/skin, skeletons, `chara/common`, custom paths) and **cross-slot** paths
     (an equipment slot the selected mod has no model for) are listed separately.
   - **Potential conflicts**: files only used by options that are not selected now.
   - Metadata manipulations are only counted by type (meta.json gives no comparable identity cheaply yet), so they are reported, not used.
6. Priority: **highest conflicting priority + 1**, only if the mod does not already beat every conflicting mod.
   Ties are never treated as winning (Penumbra's tie order is not part of its API). Unrelated or disabled mods
   never raise the result. `int.MaxValue` → "cannot win". Example: A 10, B 15, C 0 → C 16.
7. Blocked when the mod is **priority locked**, or when a mod that would lose is marked Protected /
   Essential dependency / Body framework / Shared resource. The user can override after reviewing.
   **Always on** blocks the same way, and also binds outfits and automation: they never switch the mod off, change its
   settings while it is on, or give an outfit mod sharing its files a priority at or above it (`OutfitPlanner.Ceilings`).
8. Confirmation popup when there are side effects (shared body/skin files, cross-slot files, protection override),
   or the plan is blocked / cannot win. Straightforward plans apply at once.
9. Apply: the plan is **recomputed** first; if anything changed since the preview, nothing is applied.
   Then `TrySetModPriority` → `TrySetMod(enabled)`. If enabling fails the priority is put back.
   Conflicting mods are never disabled or re-prioritised; no other collection is touched.
10. Verify: settings are read back, and up to 10 contested file redirects are resolved with `ResolvePath`;
    the result says how many now come from the mod. Then redraw the local player and refresh the list.
11. Recorded as a transaction (schema v9) for undo.

Undo / restore (`UndoAsync`, `RestoreOriginalAsync`, `ResetAutomaticAsync`) first read the current settings and
**skip anything the user changed since** (shown as "left alone"), unless forced. A previously inherited setting is
restored by turning inheritance back on (`TryInheritMod`).

Normalisation (optional, confirmed, undoable): maps a collection's own priorities onto consecutive values
(negatives stay negative, 0 stays 0), so every comparison — and therefore every winner and tie — is unchanged.
Inherited settings are left alone; priority-locked mods block it.

Settings (`settings` table, key `priority.settings`): Smart Priority on/off, last selected wins, keep history,
redraw after changes. (`ProtectEssentialDependencies` is stored but there is no automatic body-framework detection yet,
so only user marks protect.)

### Open questions to verify in game
- Does `TrySetModPriority` on an inherited setting create a local copy and leave the parent untouched?
  (Penumbra.Api docs say only "Try to set the priority of a mod in a collection"; `TrySetModSetting` is documented to remove
  inheritance.) The plan says so as a note; the read-back verification reports what actually happened.
- How soon after a settings change does `ResolvePath` reflect it? Wardrobe waits 500 ms before verifying.

## Later steps and their status

Open in-game checks for everything below are listed in `STATUS.md`.

| Spec part | Plan | Status |
|---|---|---|
| Conflict dashboard | Conflicts tab: `ConflictAnalyzer` (pure) over every enabled mod's active files → pairs (winner by priority, ties undecided, identical files, body/skin count, protections), per-mod state (wins / partly hidden / changes nothing / undecided), a suggestion per pair. Actions: "Make … win" (Smart Priority with preview), "Disable…" (confirmation, this collection only), "Ask Penumbra who shows" (`ResolvePath` on up to 3 shared files). Rebuilt automatically after changes. History stays in the Priority tab. Worst case on the user's library copy (all 403 mods on): 0.18 s load + 0.05 s analysis, 150 pairs | Built; verified in game by the user 2026-12-01 (`ROADMAP.md` step 2a) |
| ConflictResolutionService strategies | A priority (built) · B reassignment · C option adjustment (planner already finds potential conflicts per option) · D disable conflicting mod (confirmation) · E manual | B–E not built |
| Equipment availability index | Equipment tab: `EquipmentAvailability` (pure) from game data (every gear item, model = e/a set + slot, items sharing a model), affected items (mods per model) and reservations in effect → status Available / Has mods / In use / Conflict / Reserved; "free items in this slot"; reservations (Global, Profile, Collection; Outfit scope stored for later) on the model, since every item sharing it shares the files. Per-variant texture changes are counted per model (stated in the UI). Race/body compatibility of targets is not computed yet. Since merged into the Items tab as "Gear" | Built, not tested in game |
| Item reassignment ("Change item") | Design and status in `ITEM_REASSIGNMENT.md`. Penumbra.Api has **no** item-transfer or file-mapping edit endpoint, so Wardrobe builds the change itself: game-file readers, a same-length .mdl/.mtrl name editor (structured parsing, never string replacement in binary files), a same-slot planner and preview | Built (step 3.1–3.2) |
| Temporary per-collection reassignment | Applied as a Penumbra temporary mod in your collection (`AddTemporaryMod`), re-applied when Penumbra reconnects; a permanent copy can be saved as a new `.pmp` (imported disabled) | Built (step 3.3–3.4); apply not yet tested in game, see `ITEM_REASSIGNMENT.md` |
| Outfit presets, character profiles, Glamourer | User brought them back (2026-12-01). Applying an outfit runs Smart Priority for its mods (conflicts among the outfit's own mods ignored; anything needing a decision reported, not changed); outfit undo undoes those priorities first. "Wear this" = Smart Priority enable + Glamourer `SetItem` for an item the mod replaces, with undo wear | Built; in use, open checks in `STATUS.md` |
| "Change and Wear" | Item change + wear in one step (Change item window) | Built (step 3.3) |
| Tables | Added by the migration of the step that first uses them (released migrations never change): `equipment_reservations` and `item_reassignments` exist; `ItemAssociations`, `DerivedModVariants`, `EquipmentResourceAliases`, `ResourceConflicts` | Not created |
