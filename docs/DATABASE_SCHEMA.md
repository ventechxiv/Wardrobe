# Database schema (draft)

SQLite via `Microsoft.Data.Sqlite`, file at `<plugin config dir>/wardrobe.db`, WAL mode,
versioned migrations in `Wardrobe.Database/Migrations/NNNN_name.sql`, `schema_version` table.
Backups: before each schema upgrade the database is copied to `wardrobe.db.pre-v<version>.<yyyyMMdd-HHmmss>.bak` next to it (`VACUUM INTO`); only the newest 3 of these are kept (constructor parameter `backupsToKeep`), the one just made is never deleted, and no other file is touched. Plus user-triggered export.

Separation rule: tables prefixed `user_` hold user-owned data and are never written by scans.

## Planned tables
| Table | Owner | Purpose |
|---|---|---|
| `mods` | derived | id (int), mod_dir (unique), penumbra_guid, name, author, version, website, description, content_hash, first_seen, last_scanned |
| `mod_versions` | derived | history of content hashes/versions per mod |
| `mod_files` | derived | mod_id, option_id (nullable), game_path, relative_file, size, hash |
| `mod_options` | derived | mod_id, group_name, group_type, option_name, position |
| `game_resources` | derived | game_path, resource_type, parsed ids (model set, slot, race code, variant) |
| `affected_items` | derived | mod_id, option_id, item kind, item id, resolved name; one-to-many |
| `categories` | system + user | hierarchical (parent_id), is_builtin |
| `mod_categories` | derived | mod_id/option_id, category_id, confidence, source |
| `tags`, `mod_tags` | derived | auto tags with confidence |
| `classification_evidence` | derived | mod_id, stage (A/B/C), claim, confidence, evidence json |
| `compatibility` | derived | mod_id, dimension (race/body/slot…), value, level (verified/declared/inferred/incompatible/unknown) |
| `dependencies`, `conflicts` | derived | edges with verified/inferred flag |
| `source_records` | derived + user | url, site, creator, version, release date, association method |
| `collections_cache` | engine mirror | id, name, inheritance json, captured_at |
| `user_overrides` | **user** | mod_id, field, value — wins over derived data, survives rescans |
| `user_tags`, `user_categories`, `user_favorites`, `user_notes` | **user** | |
| `character_profiles` | **user** | name, world, race, body framework, collection id, filters |
| `outfit_presets`, `outfit_items` | **user** | per profile; mod + options + priority + collection |
| `download_history` | system | file path, hash, status, import result |
| `scan_history` | system | started, finished, counts, errors |
| `engine_migration_history` | system | mode transitions, backups, validation reports |
| `mods_fts` | derived | FTS5 over name, author, description, tags (verify FTS5 availability in M1) |

## Implemented (schema v3, 2026-12-01)
v1 `mods`, `scan_history`, `user_overrides` · v2 `mods_fts` (optional, needs FTS5) · v3 `categories` (built-ins synced from code, `is_builtin = 0` for user rows), `mod_options`, `mod_files` (normalised game path, target, File/Swap), `game_resources` (decoded path, shared across mods, WITHOUT ROWID), `mod_classifications` (combines the planned ModCategories + ClassificationEvidence: key, stage, confidence, primary flag, file count, evidence JSON), `mods.analysis_fingerprint`. Measured on 407 mods: 40k mod_files rows, 13k resources, 16 MB.
v4 `mod_affected_items` (mod, kind, entity id, name, via; indexed by kind+id and name).
v5 `mod_tags` (derived tags: tag, stage, confidence, evidence JSON; user tags will be a separate table).
v6 user corrections (user-owned; scans never write here): `user_category_edits` (mod, category key, include 1/0 = added/hidden), `user_tag_edits` (mod, normalised tag, include), `mod_reviews` (mod, reviewed_at). Edits are stored relative to the automatic result; the effective view is computed in Core (`EffectiveClassification`). The v1 `user_overrides` table stays unused for now.
v7 `settings` (key/value) and `import_history` (one row per downloaded file version: path + size + write time; sha256, detected kind, name/author/version JSON, nested packages JSON, state, message, baseline flag, installed mod, chosen entry). User data: never pruned by scans.
v9 Smart Priority (user data, never written by scans): `mod_protections` (mod, kind, created_at; covers the spec's ProtectedMods and PriorityLocks), `mod_transactions` (kind Activation/Normalization/Undo/Restore, collection id + name, reason, automatic flag, conflicting mods JSON, contested files JSON, undone_at; covers ModTransactions and ConflictResolutionHistory), `priority_history` (per change: mod folder + name, previous/new priority and enabled state, previously inherited, previously had settings). History is keyed by folder name so it outlives the mod. Conflicts are computed live, not stored. Reassignment tables come with the step that uses them.
v8 (used again since the user restored outfits on 2026-12-01) `outfits` (name, scope JSON, Glamourer design id/name, note) and `outfit_mods` (outfit, mod folder name, mod name, options JSON, position). Mods are referenced by folder name so an outfit still names an uninstalled mod.

v10 `character_profiles` (name, content id as text, character name, world, expected collection id/name, body framework tag, note) and `outfits.profile_id` (NULL = shared by every character; deleting a profile clears it, never deletes outfits).

v11 `equipment_reservations` (model kind e/a, set, slot, picked item id + name, scope Global/Profile/Collection/Outfit, scope_ref, note). User data.
v12 `item_reassignments` (mod folder + name, the mod definition's fingerprint, source and target item as JSON, option keys JSON, collection GUID, created). User data: rows are added by "Apply" / "Change and Wear" and removed by "Remove"; re-applied as temporary mods when Penumbra connects; a row whose mod changed is kept and flagged, never dropped.

v13 `outfit_snapshots`: `outfits.category`, `outfits.tags_json` (JSON array), `outfits.image_file` (file name in `<config>/outfit-images`), `outfits.snapshot_json` (capture mode and included parts by name, Glamourer state JSON, changed item names, collection name), `outfit_mods.priority` (nullable). All nullable, so outfits from before v13 load unchanged. User data: written only by Save Outfit / Edit.
v14 `outfit_favourites`: `outfits.favourite` (0/1, default 0), the star on a gallery card.
v15 `outfit_automation` (id, outfit_id, profile_id NULL = every character, trigger 0 = job, jobs_json = sorted ClassJob ids, enabled, apply_on_login, defer_combat, respect_manual, priority (kept for later conditional rules), created_at, updated_at) + index on outfit_id. User data: written only by the Automate window and the Automation Rules window; rules point at outfits by id, and deleting an outfit removes its rules first.
v16 `outfits.picture_edit_json` (NULL = the picture is the screenshot as imported): JSON of `PictureEdit` — OriginalFile (the untouched screenshot in outfit-images), crop X/Y/Width/Height (0–1 of the turned and mirrored picture), Aspect preset, Swapped (portrait↔landscape), Rotation (quarter turns clockwise), FlipH, FlipV, Revision. `image_file` stays the picture shown in the gallery (made from the original with these settings). User data: written only by the screenshot editor; an outfit keeps both files, and they are deleted only when no outfit uses them.

Indexes: `mod_files(game_path)`, `affected_items(item_kind, item_id)`, `mod_categories(category_id)`,
`mods(content_hash)`.
