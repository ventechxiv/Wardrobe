namespace Wardrobe.Database;

/// <summary>
/// A schema step. Migrations never change once released: add a new one instead.
/// Optional migrations (e.g. FTS5) must be self-contained so later migrations never depend on them.
/// </summary>
public sealed record Migration(int Version, string Name, string Sql, bool RequiresFts5 = false);

public static class Migrations
{
    public static readonly IReadOnlyList<Migration> All =
    [
        new(1, "initial", """
            CREATE TABLE mods (
                id           INTEGER PRIMARY KEY,
                mod_dir      TEXT NOT NULL UNIQUE COLLATE NOCASE,
                engine_guid  TEXT NULL,
                name         TEXT NOT NULL,
                author       TEXT NULL,
                version      TEXT NULL,
                website      TEXT NULL,
                description  TEXT NULL,
                tags_json    TEXT NOT NULL DEFAULT '[]',
                first_seen   TEXT NOT NULL,
                last_seen    TEXT NOT NULL,
                removed_at   TEXT NULL
            );
            CREATE INDEX ix_mods_engine_guid ON mods(engine_guid);
            CREATE INDEX ix_mods_removed ON mods(removed_at);

            CREATE TABLE scan_history (
                id           INTEGER PRIMARY KEY,
                kind         TEXT NOT NULL,
                started_at   TEXT NOT NULL,
                finished_at  TEXT NOT NULL,
                discovered   INTEGER NOT NULL,
                indexed      INTEGER NOT NULL,
                failed       INTEGER NOT NULL,
                removed      INTEGER NOT NULL,
                error        TEXT NULL
            );

            -- User-owned. Scans never write here.
            CREATE TABLE user_overrides (
                id          INTEGER PRIMARY KEY,
                mod_id      INTEGER NOT NULL REFERENCES mods(id) ON DELETE CASCADE,
                field       TEXT NOT NULL,
                value       TEXT NULL,
                updated_at  TEXT NOT NULL,
                UNIQUE (mod_id, field)
            );
            """),

        new(2, "mods_fts", """
            CREATE VIRTUAL TABLE mods_fts USING fts5(
                name, author, description, tags_json,
                content='mods', content_rowid='id', tokenize='unicode61 remove_diacritics 2');

            CREATE TRIGGER mods_fts_ai AFTER INSERT ON mods BEGIN
                INSERT INTO mods_fts(rowid, name, author, description, tags_json)
                VALUES (new.id, new.name, new.author, new.description, new.tags_json);
            END;
            CREATE TRIGGER mods_fts_ad AFTER DELETE ON mods BEGIN
                INSERT INTO mods_fts(mods_fts, rowid, name, author, description, tags_json)
                VALUES ('delete', old.id, old.name, old.author, old.description, old.tags_json);
            END;
            CREATE TRIGGER mods_fts_au AFTER UPDATE OF name, author, description, tags_json ON mods BEGIN
                INSERT INTO mods_fts(mods_fts, rowid, name, author, description, tags_json)
                VALUES ('delete', old.id, old.name, old.author, old.description, old.tags_json);
                INSERT INTO mods_fts(rowid, name, author, description, tags_json)
                VALUES (new.id, new.name, new.author, new.description, new.tags_json);
            END;

            INSERT INTO mods_fts(mods_fts) VALUES ('rebuild');
            """, RequiresFts5: true),

        new(3, "resource_analysis", """
            ALTER TABLE mods ADD COLUMN analysis_fingerprint TEXT NULL;
            ALTER TABLE mods ADD COLUMN analysis_warning TEXT NULL;

            -- Built-in rows are synced from code; user-created categories get is_builtin = 0.
            CREATE TABLE categories (
                key         TEXT PRIMARY KEY,
                name        TEXT NOT NULL,
                parent_key  TEXT NULL,
                sort_order  INTEGER NOT NULL,
                is_builtin  INTEGER NOT NULL
            );

            -- Derived from the mod definition. Rewritten on every analysis.
            CREATE TABLE mod_options (
                mod_id              INTEGER NOT NULL REFERENCES mods(id) ON DELETE CASCADE,
                option_key          TEXT NOT NULL,
                group_name          TEXT NULL,
                option_name         TEXT NULL,
                position            INTEGER NOT NULL,
                manipulations_json  TEXT NOT NULL DEFAULT '{}',
                PRIMARY KEY (mod_id, option_key)
            );

            CREATE TABLE mod_files (
                mod_id      INTEGER NOT NULL REFERENCES mods(id) ON DELETE CASCADE,
                option_key  TEXT NOT NULL,
                game_path   TEXT NOT NULL,
                target      TEXT NOT NULL,
                kind        TEXT NOT NULL
            );
            CREATE INDEX ix_mod_files_mod ON mod_files(mod_id);
            CREATE INDEX ix_mod_files_path ON mod_files(game_path);

            -- What each game path refers to, decoded from the path. Shared across mods.
            CREATE TABLE game_resources (
                path        TEXT PRIMARY KEY,
                domain      TEXT NOT NULL,
                extension   TEXT NOT NULL,
                race_code   TEXT NULL,
                primary_id  INTEGER NULL,
                slot        TEXT NULL,
                part        TEXT NULL,
                section     TEXT NULL,
                name        TEXT NULL
            ) WITHOUT ROWID;
            CREATE INDEX ix_game_resources_item ON game_resources(domain, primary_id, slot);

            -- Automatic classification with evidence (stage A = resources). User corrections live elsewhere.
            CREATE TABLE mod_classifications (
                mod_id         INTEGER NOT NULL REFERENCES mods(id) ON DELETE CASCADE,
                category_key   TEXT NOT NULL,
                stage          TEXT NOT NULL,
                confidence     REAL NOT NULL,
                is_primary     INTEGER NOT NULL,
                file_count     INTEGER NOT NULL,
                evidence_json  TEXT NOT NULL,
                PRIMARY KEY (mod_id, category_key, stage)
            );
            CREATE INDEX ix_mod_classifications_category ON mod_classifications(category_key);
            """),

        new(4, "affected_items", """
            -- Named game entities each mod changes (items, mounts, minions, fashion accessories, emotes).
            -- Derived from mod_files + game data; rewritten on analysis. Reverse index for the Affected Items browser.
            CREATE TABLE mod_affected_items (
                mod_id     INTEGER NOT NULL REFERENCES mods(id) ON DELETE CASCADE,
                kind       TEXT NOT NULL,
                entity_id  INTEGER NOT NULL,
                name       TEXT NOT NULL,
                via        TEXT NOT NULL,
                PRIMARY KEY (mod_id, kind, entity_id)
            );
            CREATE INDEX ix_mod_affected_items_entity ON mod_affected_items(kind, entity_id);
            CREATE INDEX ix_mod_affected_items_name ON mod_affected_items(name COLLATE NOCASE);
            """),

        new(5, "derived_tags", """
            -- Automatically derived tags (e.g. body:bibo+, feature:scales) with evidence. User tags will live separately.
            CREATE TABLE mod_tags (
                mod_id         INTEGER NOT NULL REFERENCES mods(id) ON DELETE CASCADE,
                tag            TEXT NOT NULL,
                stage          TEXT NOT NULL,
                confidence     REAL NOT NULL,
                evidence_json  TEXT NOT NULL,
                PRIMARY KEY (mod_id, tag)
            );
            CREATE INDEX ix_mod_tags_tag ON mod_tags(tag);
            """),

        new(6, "user_edits", """
            -- User-owned corrections. Scans and analysis never write or delete here.
            -- include = 1 adds a category/tag, 0 hides an automatic one.
            CREATE TABLE user_category_edits (
                mod_id        INTEGER NOT NULL REFERENCES mods(id) ON DELETE CASCADE,
                category_key  TEXT NOT NULL,
                include       INTEGER NOT NULL,
                updated_at    TEXT NOT NULL,
                PRIMARY KEY (mod_id, category_key)
            );

            CREATE TABLE user_tag_edits (
                mod_id      INTEGER NOT NULL REFERENCES mods(id) ON DELETE CASCADE,
                tag         TEXT NOT NULL,
                include     INTEGER NOT NULL,
                updated_at  TEXT NOT NULL,
                PRIMARY KEY (mod_id, tag)
            );
            CREATE INDEX ix_user_tag_edits_tag ON user_tag_edits(tag);

            CREATE TABLE mod_reviews (
                mod_id       INTEGER PRIMARY KEY REFERENCES mods(id) ON DELETE CASCADE,
                reviewed_at  TEXT NOT NULL
            );
            """),

        new(7, "imports", """
            CREATE TABLE settings (
                key    TEXT PRIMARY KEY,
                value  TEXT NOT NULL
            ) WITHOUT ROWID;

            -- Every downloaded package Wardrobe has seen and what happened to it. User data: never pruned by scans.
            -- One row per file version (path + size + write time); the download itself is never moved or deleted.
            CREATE TABLE import_history (
                id             INTEGER PRIMARY KEY,
                source_path    TEXT NOT NULL,
                file_name      TEXT NOT NULL,
                size           INTEGER NOT NULL,
                last_write     TEXT NOT NULL,
                sha256         TEXT NULL,
                kind           TEXT NULL,
                info_json      TEXT NULL,
                nested_json    TEXT NOT NULL DEFAULT '[]',
                state          TEXT NOT NULL,
                message        TEXT NULL,
                baseline       INTEGER NOT NULL DEFAULT 0,
                detected_at    TEXT NOT NULL,
                updated_at     TEXT NOT NULL,
                installed_mod  TEXT NULL,
                chosen_entry   TEXT NULL,
                UNIQUE (source_path, size, last_write)
            );
            CREATE INDEX ix_import_history_sha ON import_history(sha256);
            CREATE INDEX ix_import_history_updated ON import_history(updated_at);
            """),

        new(8, "outfits", """
            -- User-owned outfits. Mods are referenced by folder name (not mods.id) so an outfit keeps naming a mod
            -- even while it is uninstalled; applying reports it as missing.
            CREATE TABLE outfits (
                id           INTEGER PRIMARY KEY,
                name         TEXT NOT NULL,
                scope_json   TEXT NOT NULL DEFAULT '[]',
                design_id    TEXT NULL,
                design_name  TEXT NULL,
                note         TEXT NULL,
                created_at   TEXT NOT NULL,
                updated_at   TEXT NOT NULL
            );

            CREATE TABLE outfit_mods (
                outfit_id     INTEGER NOT NULL REFERENCES outfits(id) ON DELETE CASCADE,
                mod_dir       TEXT NOT NULL,
                mod_name      TEXT NOT NULL,
                options_json  TEXT NOT NULL DEFAULT '{}',
                position      INTEGER NOT NULL,
                PRIMARY KEY (outfit_id, mod_dir)
            );
            """),

        new(9, "smart_priority", """
            -- User protection marks (Protected, PriorityLocked, EssentialDependency, BodyFramework, SharedResource).
            -- User data: scans never write here; rows survive a mod being marked removed.
            CREATE TABLE mod_protections (
                mod_id      INTEGER NOT NULL REFERENCES mods(id) ON DELETE CASCADE,
                kind        TEXT NOT NULL,
                created_at  TEXT NOT NULL,
                PRIMARY KEY (mod_id, kind)
            );

            -- Every settings change Wardrobe makes in a collection (activation, undo, restore, normalisation).
            -- Keyed by folder name, not mods.id, so history outlives the mod.
            CREATE TABLE mod_transactions (
                id               INTEGER PRIMARY KEY,
                kind             TEXT NOT NULL,
                collection_id    TEXT NOT NULL,
                collection_name  TEXT NOT NULL,
                created_at       TEXT NOT NULL,
                reason           TEXT NOT NULL,
                automatic        INTEGER NOT NULL,
                conflicts_json   TEXT NOT NULL DEFAULT '[]',
                resources_json   TEXT NOT NULL DEFAULT '[]',
                undone_at        TEXT NULL
            );
            CREATE INDEX ix_mod_transactions_collection ON mod_transactions(collection_id);

            CREATE TABLE priority_history (
                transaction_id      INTEGER NOT NULL REFERENCES mod_transactions(id) ON DELETE CASCADE,
                position            INTEGER NOT NULL,
                mod_dir             TEXT NOT NULL,
                mod_name            TEXT NOT NULL,
                previous_priority   INTEGER NOT NULL,
                new_priority        INTEGER NOT NULL,
                previous_enabled    INTEGER NOT NULL,
                new_enabled         INTEGER NOT NULL,
                previous_inherited  INTEGER NOT NULL,
                previous_had_settings INTEGER NOT NULL,
                PRIMARY KEY (transaction_id, position)
            );
            CREATE INDEX ix_priority_history_mod ON priority_history(mod_dir);
            """),

        new(10, "character_profiles", """
            -- User-owned character profiles. content_id identifies the character (the game's content id); name/world are for display.
            CREATE TABLE character_profiles (
                id               INTEGER PRIMARY KEY,
                name             TEXT NOT NULL,
                content_id       TEXT NULL,
                character_name   TEXT NULL,
                world            TEXT NULL,
                collection_id    TEXT NULL,
                collection_name  TEXT NULL,
                body_framework   TEXT NULL,
                note             TEXT NULL,
                created_at       TEXT NOT NULL,
                updated_at       TEXT NOT NULL
            );
            CREATE INDEX ix_character_profiles_content ON character_profiles(content_id);

            -- NULL = the outfit is shared by every character. Deleting a profile clears this (done explicitly by the store).
            ALTER TABLE outfits ADD COLUMN profile_id INTEGER NULL;
            """),

        new(11, "equipment_reservations", """
            -- User-owned reservations of equipment models (set + slot: every item sharing it shares the files).
            -- scope: Global / Profile / Collection / Outfit; scope_ref: profile id, collection GUID or outfit id (NULL for Global).
            CREATE TABLE equipment_reservations (
                id          INTEGER PRIMARY KEY,
                model_kind  TEXT NOT NULL,
                model_set   INTEGER NOT NULL,
                model_slot  TEXT NOT NULL,
                item_id     INTEGER NULL,
                item_name   TEXT NULL,
                scope       TEXT NOT NULL,
                scope_ref   TEXT NULL,
                note        TEXT NULL,
                created_at  TEXT NOT NULL
            );
            CREATE INDEX ix_equipment_reservations_model ON equipment_reservations(model_kind, model_set, model_slot);
            """),
        new(12, "item_reassignments", """
            -- Mods shown on another item (applied by the user; re-applied as temporary mods when the engine connects).
            -- source/target: JSON of the game item (item id, name, slot code, set, variant). option_keys: JSON array.
            CREATE TABLE item_reassignments (
                id            INTEGER PRIMARY KEY,
                mod_dir       TEXT NOT NULL,
                mod_name      TEXT NOT NULL,
                fingerprint   TEXT NOT NULL,
                source        TEXT NOT NULL,
                target        TEXT NOT NULL,
                option_keys   TEXT NOT NULL,
                collection_id TEXT NOT NULL,
                created_at    TEXT NOT NULL
            );
            CREATE INDEX ix_item_reassignments_mod ON item_reassignments(mod_dir);
            """),
        new(13, "outfit_snapshots", """
            -- Outfit gallery and appearance snapshots: category, tags (JSON array), picture file name (in Wardrobe's outfit-images folder),
            -- snapshot (JSON: capture mode, included parts, Glamourer state, changed items), and each mod's saved priority.
            ALTER TABLE outfits ADD COLUMN category TEXT NULL;
            ALTER TABLE outfits ADD COLUMN tags_json TEXT NULL;
            ALTER TABLE outfits ADD COLUMN image_file TEXT NULL;
            ALTER TABLE outfits ADD COLUMN snapshot_json TEXT NULL;
            ALTER TABLE outfit_mods ADD COLUMN priority INTEGER NULL;
            """),
        new(14, "outfit_favourites", """
            -- Gallery favourites (the star on an outfit card).
            ALTER TABLE outfits ADD COLUMN favourite INTEGER NOT NULL DEFAULT 0;
            """),
        new(15, "outfit_automation", """
            -- Outfit automation rules: wear an outfit when switching to one of the listed jobs. outfit_id points at outfits.id (renaming is safe);
            -- profile_id null = every character. trigger: 0 = job (others later). jobs_json: JSON array of ClassJob ids.
            CREATE TABLE outfit_automation (
                id             INTEGER PRIMARY KEY,
                outfit_id      INTEGER NOT NULL,
                profile_id     INTEGER NULL,
                trigger        INTEGER NOT NULL DEFAULT 0,
                jobs_json      TEXT NOT NULL,
                enabled        INTEGER NOT NULL DEFAULT 1,
                apply_on_login INTEGER NOT NULL DEFAULT 1,
                defer_combat   INTEGER NOT NULL DEFAULT 1,
                respect_manual INTEGER NOT NULL DEFAULT 1,
                priority       INTEGER NOT NULL DEFAULT 0,
                created_at     TEXT NOT NULL,
                updated_at     TEXT NOT NULL
            );
            CREATE INDEX ix_outfit_automation_outfit ON outfit_automation(outfit_id);
            """),
        new(16, "outfit_picture_edit", """
            -- Non-destructive screenshot crops: JSON with the original picture file, the crop (0-1), shape preset, rotation, flips and revision.
            -- image_file stays the picture shown in the gallery (made from the original with these settings).
            ALTER TABLE outfits ADD COLUMN picture_edit_json TEXT NULL;
            """),
        new(17, "outfit_mod_appearance", """
            -- Complete appearance capture: per outfit mod, what it contributes (JSON: appearance categories, evidence verified/inferred/manual,
            -- winning file count, sample game paths, version). Null for mods saved before (legacy, clothing-only looks).
            ALTER TABLE outfit_mods ADD COLUMN appearance_json TEXT NULL;
            """),
    ];
}
