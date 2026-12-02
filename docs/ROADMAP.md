# Roadmap

Each milestone ends with: solution builds, tests pass, `PROGRESS.md` + `CHANGELOG.md` updated.

## M0 — Research and architecture ✅
Environment inspected, APIs verified (`API_COMPATIBILITY.md`), licenses reviewed, native feasibility
documented, architecture + engine abstraction designed.

## M1 — Working plugin foundation ✅ (completed 2026-12-01)
1. Solution skeleton: Contracts, Core, Engine.Penumbra, UI, Plugin, Core.Tests ✅
2. `IModEngine` contracts + capability model + `EngineModeController` with tests ✅
3. `PenumbraEngine`: version check, capability discovery, enumerate mods, read settings, enable/disable, collections ✅ (verified in game)
4. Minimal ImGui window: engine health, capability report, mod list with enabled state + toggle for the current collection ✅ (verified in game)
5. `Wardrobe.Database`: Microsoft.Data.Sqlite, migration runner, first schema (Mods, ScanHistory, UserOverrides), FTS5 probe ✅ (verified in game)
6. Persist enumerated mods; incremental refresh from `ModAdded/ModDeleted/ModMoved/ModSettingChanged` ✅ (verified in game)

## M2 — Existing library organisation
Step 1 ✅ (2026-12-01, verified in game): contents reader, game path parser, taxonomy, stage-A resource classifier with evidence, schema v3, category sidebar.
Step 2 ✅ (2026-12-01, verified offline and in game): game data via Lumina, affected items, mounts/minions/fashion accessories.
Step 3 ✅ (2026-12-01, verified offline and in game): stage B metadata classification, derived tags (body frameworks), schema v5.
Step 4 ✅ (2026-12-01, verified in game): manual category/tag corrections that survive rescans, review list, schema v6.
Step 5 ✅ (2026-12-01, verified offline and in game): read-only library report (duplicates, file overlaps, Penumbra folders), stage C body compatibility from files. Penumbra notes/local tags/favourites/import dates via LiteDB (read-only copy).
Read-only library scan (meta.json, option groups, file lists), resource analysis, Lumina item
resolution (`Wardrobe.GameData`), category taxonomy, manual corrections, compatibility evidence,
search/filter, migration report. Scans tested against fixture copies before the live library.

## M3 — Automatic download imports
Folder watchers + reconciliation, download-complete detection, format sniffing, hashing, duplicate
detection, safe archive inspection (`Wardrobe.Archives`; zip-slip/bomb limits), classification,
`InstallMod` through the engine, verify disabled, import history, notifications. Design: `IMPORTS.md`.
Step 1 ✅ (2026-12-01, verified in game): watched folders, completion detection, content sniffing, zip safety limits, SHA-256, import history (schema v7), Imports tab.
Step 2 ✅ (2026-12-01, verified in game except auto-import): install through the engine one at a time (link `ModAdded` by name), choose a package from a container (staged copy), confirm before a second copy, verify disabled in every collection, opt-in auto-import with strict rules, toasts.

## M4 — Visual wardrobe
Thumbnail grid (virtualised, lazy textures, cache), inspector, favourites/tags, Affected Items
browser, character profiles, outfit presets with preview/undo, Glamourer integration.
Step 1 ✅ (2026-12-01, verified in game): grid view with the mod's own picture (meta.json Image, option images, cover.*) or the game icon of what it changes, inspector pane, favourites.
Step 3 ✅ code (2026-12-01, not yet tested in game): outfits + Glamourer integration. Built, removed, then **brought back by the user** the same day together with character profiles.
Step 4 ✅ code (2026-12-01, not yet tested in game): character profiles (per character, body framework, expected collection), outfits per profile.
Step 2 ✅ (2026-12-01, verified in game): Affected Items browser (Items tab): every game entity mods change, the mods per entity, who shows by enabled state and priority, jump to the mod.

## Smart Priority and item reassignment (added by the user 2026-12-01; replaces M5–M6 for now)
Design and status: `SMART_PRIORITY.md`.
Step 1 ✅ code (2026-12-01, not yet tested in game): Smart Priority — minimum sufficient priority on enable, conflict analysis per active option, protections and priority locks, confirmation for side effects, verification with ResolvePath, history, undo, restore, reset, normalisation. Priority tab + inspector section.
Step 2a ✅ code (2026-12-01, not yet tested in game): conflict dashboard (Conflicts tab).
Step 2a verified in game (user, 2026-12-01).
Step 2b ✅ code (2026-12-01, not yet tested in game): equipment availability index and Equipment browser (since merged into the Items tab as "Gear") (items → models → mods, shared models, reservations).
Step 3: reassignment planning and validated same-slot transfer. Research ✅ (2026-12-01): `ITEM_REASSIGNMENT.md` (temporary mod per collection by default, derived `.pmp` as a permanent option). Step 3.1 ✅ (2026-12-01): game-file readers (EQP, GMP, EQDP, EST, IMC) and the same-length .mdl/.mtrl name editor, verified on the game files and the user's library. Step 3.2 ✅ (2026-12-01): same-slot planner and "Change item…" preview (nothing applied). Step 3.3 ✅ code (2026-12-01, not tested in game): apply as a temporary mod, re-apply on connect, resolve check, "Change and Wear" (applied and resolve-checked in game). Step 3.4 ✅ code (2026-12-01): permanent copy as a .pmp, optional import (disabled).
Step 4 ✅ code (2026-12-01): "Wear this" (Smart Priority + Glamourer SetItem, undo wear), outfits use Smart Priority when applied, profiles flag mods for another body. "Change and Wear" waits for item reassignment (step 3).

**M5 and M6 skipped for now by the user (2026-12-01).** Conflict detection from M6 is covered by Smart Priority.

## M5 — Intelligent classification
Metadata dictionaries/synonyms, confidence + evidence, review queue, optional local ONNX image
tagging (download only with approval; CPU default, GPU optional), advanced search.

## M6 — Advanced management
Conflict detection (validated with `ResolvePath`), dependencies, source providers, version tracking,
backup/export/restore.

## M7 — Native engine research (shadow mode)
Pure-logic mod/collection/option/priority resolver in Core; shadow comparison against Penumbra;
discrepancy log.

## M8 — Native engine implementation
Hooks via FFXIVClientStructs signatures, cache/invalidation, meta manipulations one type at a time,
safe init/shutdown, patch self-disable, opt-in standalone mode.

## M9 — Independent mod manager
Parity report per feature with test evidence, full migration workflow, rollback, Penumbra optional.

## M10 — Browser extension
Narrow localhost channel, permitted metadata capture, download association.
