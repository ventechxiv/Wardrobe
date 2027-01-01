using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.GameData;
using Wardrobe.Contracts.Equipment;
using Wardrobe.Contracts.Library;

namespace Wardrobe.Database;

/// <summary>SQLite implementation of the library index. All work runs on the thread pool.</summary>
public sealed class SqliteLibraryStore(WardrobeDatabase db) : ILibraryStore
{
    private const string UpsertSql = """
        INSERT INTO mods (mod_dir, engine_guid, name, author, version, website, description, tags_json, first_seen, last_seen, removed_at)
        VALUES ($dir, $guid, $name, $author, $version, $website, $desc, $tags, $now, $now, NULL)
        ON CONFLICT(mod_dir) DO UPDATE SET
            mod_dir     = excluded.mod_dir, -- the same folder in other capitals: everything else looks it up by this exact name
            engine_guid = excluded.engine_guid,
            name        = excluded.name,
            author      = excluded.author,
            version     = excluded.version,
            website     = excluded.website,
            description = excluded.description,
            tags_json   = excluded.tags_json,
            last_seen   = excluded.last_seen,
            removed_at  = NULL;
        """;

    private bool FtsAvailable => db.Diagnostics?.Fts5Available == true && db.Diagnostics.SchemaVersion >= 2;

    public Task<ScanResult> ApplyFullScanAsync(IReadOnlyList<IndexedMod> mods, int failed, DateTimeOffset startedAt, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var tx = c.BeginTransaction();
            var now = Stamp(DateTimeOffset.Now);
            Upsert(c, tx, mods, now, ct);

            int removed;
            using (var cmd = c.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE mods SET removed_at = $now WHERE removed_at IS NULL AND last_seen <> $now;";
                cmd.Parameters.AddWithValue("$now", now);
                removed = cmd.ExecuteNonQuery();
            }

            var result = new ScanResult(ScanKind.Full, startedAt, DateTimeOffset.Now, mods.Count, mods.Count - failed, failed, removed, null);
            RecordScan(c, tx, result);
            tx.Commit();
            return result;
        }, ct);

    public Task<ScanResult> ApplyIncrementalAsync(IReadOnlyList<IndexedMod> upserts, IReadOnlyList<ModId> removedIds, int failed, DateTimeOffset startedAt, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var tx = c.BeginTransaction();
            var now = Stamp(DateTimeOffset.Now);
            var removed = 0;
            using (var cmd = c.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE mods SET removed_at = $now WHERE mod_dir = $dir AND removed_at IS NULL;";
                var pNow = cmd.Parameters.AddWithValue("$now", now);
                var pDir = cmd.Parameters.Add("$dir", SqliteType.Text);
                foreach (var id in removedIds)
                {
                    pDir.Value = id.Directory;
                    removed += cmd.ExecuteNonQuery();
                }
            }

            Upsert(c, tx, upserts, now, ct); // after the removals: a folder renamed only in capitals is both

            var result = new ScanResult(ScanKind.Incremental, startedAt, DateTimeOffset.Now, upserts.Count, upserts.Count - failed, failed, removed, null);
            RecordScan(c, tx, result);
            tx.Commit();
            return result;
        }, ct);

    public Task<IReadOnlyList<StoredMod>> GetModsAsync(bool includeRemoved = false, CancellationToken ct = default)
        => Task.Run<IReadOnlyList<StoredMod>>(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                SELECT mod_dir, engine_guid, name, author, version, website, description, tags_json, first_seen, last_seen, removed_at
                FROM mods
                """ + (includeRemoved ? "" : " WHERE removed_at IS NULL") + " ORDER BY name COLLATE NOCASE;";
            using var r = cmd.ExecuteReader();
            var list = new List<StoredMod>();
            while (r.Read())
            {
                var mod = new IndexedMod(
                    new ModId(r.GetString(0)),
                    r.GetString(2),
                    r.IsDBNull(1) ? null : Guid.Parse(r.GetString(1)),
                    Str(r, 3), Str(r, 4), Str(r, 5), Str(r, 6),
                    JsonSerializer.Deserialize<List<string>>(r.GetString(7)) ?? []);
                list.Add(new StoredMod(mod, Parse(r.GetString(8)), Parse(r.GetString(9)), r.IsDBNull(10) ? null : Parse(r.GetString(10))));
            }

            return list;
        }, ct);

    public Task<IReadOnlyList<ModId>> SearchAsync(string query, int limit = 200, CancellationToken ct = default)
        => Task.Run<IReadOnlyList<ModId>>(() =>
        {
            var match = ToFtsQuery(query);
            if (!FtsAvailable || match is null)
                return [];

            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                SELECT m.mod_dir FROM mods_fts f JOIN mods m ON m.id = f.rowid
                WHERE mods_fts MATCH $q AND m.removed_at IS NULL
                ORDER BY f.rank LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$q", match);
            cmd.Parameters.AddWithValue("$limit", limit);
            using var r = cmd.ExecuteReader();
            var ids = new List<ModId>();
            while (r.Read())
                ids.Add(new ModId(r.GetString(0)));
            return ids;
        }, ct);

    public Task<ScanResult?> GetLastScanAsync(CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT kind, started_at, finished_at, discovered, indexed, failed, removed, error FROM scan_history ORDER BY id DESC LIMIT 1;";
            using var r = cmd.ExecuteReader();
            if (!r.Read())
                return (ScanResult?)null;
            return new ScanResult(Enum.Parse<ScanKind>(r.GetString(0)), Parse(r.GetString(1)), Parse(r.GetString(2)),
                r.GetInt32(3), r.GetInt32(4), r.GetInt32(5), r.GetInt32(6), Str(r, 7));
        }, ct);

    public Task SyncCategoriesAsync(IReadOnlyList<CategoryDefinition> builtIn, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var tx = c.BeginTransaction();
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO categories (key, name, parent_key, sort_order, is_builtin) VALUES ($k, $n, $p, $s, 1)
                ON CONFLICT(key) DO UPDATE SET name = excluded.name, parent_key = excluded.parent_key, sort_order = excluded.sort_order
                WHERE categories.is_builtin = 1;
                """;
            var k = cmd.Parameters.Add("$k", SqliteType.Text);
            var n = cmd.Parameters.Add("$n", SqliteType.Text);
            var p = cmd.Parameters.Add("$p", SqliteType.Text);
            var s = cmd.Parameters.Add("$s", SqliteType.Integer);
            foreach (var def in builtIn)
            {
                k.Value = def.Key;
                n.Value = def.Name;
                p.Value = (object?)def.ParentKey ?? DBNull.Value;
                s.Value = def.SortOrder;
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }, ct);

    public Task<IReadOnlyList<CategoryDefinition>> GetCategoriesAsync(CancellationToken ct = default)
        => Task.Run<IReadOnlyList<CategoryDefinition>>(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT key, name, parent_key, sort_order FROM categories ORDER BY sort_order, name;";
            using var r = cmd.ExecuteReader();
            var list = new List<CategoryDefinition>();
            while (r.Read())
                list.Add(new CategoryDefinition(r.GetString(0), r.GetString(1), Str(r, 2), r.GetInt32(3)));
            return list;
        }, ct);

    public Task AddUserCategoryAsync(CategoryDefinition category, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO categories (key, name, parent_key, sort_order, is_builtin) VALUES ($k, $n, $p, $s, 0);";
            cmd.Parameters.AddWithValue("$k", category.Key);
            cmd.Parameters.AddWithValue("$n", category.Name);
            cmd.Parameters.AddWithValue("$p", (object?)category.ParentKey ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$s", category.SortOrder);
            cmd.ExecuteNonQuery();
        }, ct);

    public Task<int> DeleteUserCategoryAsync(string key, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var tx = c.BeginTransaction();

            // The category and every user-made category below it (built-in rows are never removed).
            var keys = new List<string>();
            using (var find = c.CreateCommand())
            {
                find.Transaction = tx;
                find.CommandText = """
                    WITH RECURSIVE sub(key) AS (
                        SELECT key FROM categories WHERE key = $k AND is_builtin = 0
                        UNION SELECT categories.key FROM categories JOIN sub ON categories.parent_key = sub.key WHERE categories.is_builtin = 0)
                    SELECT key FROM sub;
                    """;
                find.Parameters.AddWithValue("$k", key);
                using var r = find.ExecuteReader();
                while (r.Read())
                    keys.Add(r.GetString(0));
            }

            using var del = c.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM user_category_edits WHERE category_key = $k; DELETE FROM categories WHERE key = $k AND is_builtin = 0;";
            var p = del.Parameters.Add("$k", SqliteType.Text);
            foreach (var k in keys)
            {
                p.Value = k;
                del.ExecuteNonQuery();
            }

            tx.Commit();
            return keys.Count;
        }, ct);

    public Task<IReadOnlyDictionary<ModId, string>> GetAnalysisFingerprintsAsync(CancellationToken ct = default)
        => Task.Run<IReadOnlyDictionary<ModId, string>>(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT mod_dir, analysis_fingerprint FROM mods WHERE analysis_fingerprint IS NOT NULL;";
            using var r = cmd.ExecuteReader();
            var map = new Dictionary<ModId, string>();
            while (r.Read())
                map[new ModId(r.GetString(0))] = r.GetString(1);
            return map;
        }, ct);

    public Task SaveAnalysesAsync(IReadOnlyList<ModAnalysis> analyses, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var tx = c.BeginTransaction();

            SqliteCommand Cmd(string sql)
            {
                var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = sql;
                return cmd;
            }

            using var findMod = Cmd("SELECT id FROM mods WHERE mod_dir = $dir;");
            var pFindDir = findMod.Parameters.Add("$dir", SqliteType.Text);

            using var clear = Cmd("""
                DELETE FROM mod_options WHERE mod_id = $id;
                DELETE FROM mod_files WHERE mod_id = $id;
                DELETE FROM mod_classifications WHERE mod_id = $id;
                DELETE FROM mod_affected_items WHERE mod_id = $id;
                DELETE FROM mod_tags WHERE mod_id = $id;
                """);

            using var insTag = Cmd("""
                INSERT OR REPLACE INTO mod_tags (mod_id, tag, stage, confidence, evidence_json) VALUES ($id, $tag, $stage, $conf, $evidence);
                """);
            var tId = insTag.Parameters.Add("$id", SqliteType.Integer);
            var tTag = insTag.Parameters.Add("$tag", SqliteType.Text);
            var tStage = insTag.Parameters.Add("$stage", SqliteType.Text);
            var tConf = insTag.Parameters.Add("$conf", SqliteType.Real);
            var tEvidence = insTag.Parameters.Add("$evidence", SqliteType.Text);

            using var insAffected = Cmd("""
                INSERT OR IGNORE INTO mod_affected_items (mod_id, kind, entity_id, name, via) VALUES ($id, $kind, $eid, $name, $via);
                """);
            var aId = insAffected.Parameters.Add("$id", SqliteType.Integer);
            var aKind = insAffected.Parameters.Add("$kind", SqliteType.Text);
            var aEid = insAffected.Parameters.Add("$eid", SqliteType.Integer);
            var aName = insAffected.Parameters.Add("$name", SqliteType.Text);
            var aVia = insAffected.Parameters.Add("$via", SqliteType.Text);
            var pClearId = clear.Parameters.Add("$id", SqliteType.Integer);

            using var insOption = Cmd("""
                INSERT OR IGNORE INTO mod_options (mod_id, option_key, group_name, option_name, position, manipulations_json)
                VALUES ($id, $key, $g, $o, $pos, $m);
                """);
            var oId = insOption.Parameters.Add("$id", SqliteType.Integer);
            var oKey = insOption.Parameters.Add("$key", SqliteType.Text);
            var oG = insOption.Parameters.Add("$g", SqliteType.Text);
            var oO = insOption.Parameters.Add("$o", SqliteType.Text);
            var oPos = insOption.Parameters.Add("$pos", SqliteType.Integer);
            var oM = insOption.Parameters.Add("$m", SqliteType.Text);

            using var insFile = Cmd("INSERT INTO mod_files (mod_id, option_key, game_path, target, kind) VALUES ($id, $key, $path, $target, $kind);");
            var fId = insFile.Parameters.Add("$id", SqliteType.Integer);
            var fKey = insFile.Parameters.Add("$key", SqliteType.Text);
            var fPath = insFile.Parameters.Add("$path", SqliteType.Text);
            var fTarget = insFile.Parameters.Add("$target", SqliteType.Text);
            var fKind = insFile.Parameters.Add("$kind", SqliteType.Text);

            using var insResource = Cmd("""
                INSERT OR IGNORE INTO game_resources (path, domain, extension, race_code, primary_id, slot, part, section, name)
                VALUES ($path, $domain, $ext, $race, $pid, $slot, $part, $section, $name);
                """);
            var rPath = insResource.Parameters.Add("$path", SqliteType.Text);
            var rDomain = insResource.Parameters.Add("$domain", SqliteType.Text);
            var rExt = insResource.Parameters.Add("$ext", SqliteType.Text);
            var rRace = insResource.Parameters.Add("$race", SqliteType.Text);
            var rPid = insResource.Parameters.Add("$pid", SqliteType.Integer);
            var rSlot = insResource.Parameters.Add("$slot", SqliteType.Text);
            var rPart = insResource.Parameters.Add("$part", SqliteType.Text);
            var rSection = insResource.Parameters.Add("$section", SqliteType.Text);
            var rName = insResource.Parameters.Add("$name", SqliteType.Text);

            using var insClaim = Cmd("""
                INSERT OR REPLACE INTO mod_classifications (mod_id, category_key, stage, confidence, is_primary, file_count, evidence_json)
                VALUES ($id, $cat, $stage, $conf, $primary, $files, $evidence);
                """);
            var cId = insClaim.Parameters.Add("$id", SqliteType.Integer);
            var cCat = insClaim.Parameters.Add("$cat", SqliteType.Text);
            var cStage = insClaim.Parameters.Add("$stage", SqliteType.Text);
            var cConf = insClaim.Parameters.Add("$conf", SqliteType.Real);
            var cPrimary = insClaim.Parameters.Add("$primary", SqliteType.Integer);
            var cFiles = insClaim.Parameters.Add("$files", SqliteType.Integer);
            var cEvidence = insClaim.Parameters.Add("$evidence", SqliteType.Text);

            using var mark = Cmd("UPDATE mods SET analysis_fingerprint = $fp, analysis_warning = $w WHERE id = $id;");
            var mFp = mark.Parameters.Add("$fp", SqliteType.Text);
            var mW = mark.Parameters.Add("$w", SqliteType.Text);
            var mId = mark.Parameters.Add("$id", SqliteType.Integer);

            static object Db(object? v) => v ?? DBNull.Value;

            foreach (var a in analyses)
            {
                ct.ThrowIfCancellationRequested();
                pFindDir.Value = a.Mod.Directory;
                if (findMod.ExecuteScalar() is not long modId)
                    continue; // not indexed (yet); analysis will be retried on the next scan

                pClearId.Value = modId;
                clear.ExecuteNonQuery();

                var position = 0;
                foreach (var o in a.Contents.Options)
                {
                    oId.Value = modId;
                    oKey.Value = o.Key;
                    oG.Value = Db(o.Group);
                    oO.Value = Db(o.Option);
                    oPos.Value = position++;
                    oM.Value = JsonSerializer.Serialize(o.ManipulationCounts);
                    insOption.ExecuteNonQuery();

                    foreach (var f in o.Redirects)
                    {
                        fId.Value = modId;
                        fKey.Value = o.Key;
                        fPath.Value = GamePaths.Normalize(f.GamePath);
                        fTarget.Value = f.Target;
                        fKind.Value = f.Kind.ToString();
                        insFile.ExecuteNonQuery();
                    }
                }

                foreach (var res in a.Resources.Values)
                {
                    rPath.Value = res.Path;
                    rDomain.Value = res.Domain.ToString();
                    rExt.Value = res.Extension;
                    rRace.Value = Db(res.RaceCode);
                    rPid.Value = Db(res.PrimaryId);
                    rSlot.Value = Db(res.Slot);
                    rPart.Value = Db(res.Part);
                    rSection.Value = Db(res.Section);
                    rName.Value = Db(res.Name);
                    insResource.ExecuteNonQuery();
                }

                foreach (var claim in a.Claims)
                {
                    cId.Value = modId;
                    cCat.Value = claim.CategoryKey;
                    cStage.Value = claim.Stage;
                    cConf.Value = claim.Confidence;
                    cPrimary.Value = claim.IsPrimary ? 1 : 0;
                    cFiles.Value = claim.FileCount;
                    cEvidence.Value = JsonSerializer.Serialize(claim.Evidence);
                    insClaim.ExecuteNonQuery();
                }

                foreach (var item in a.AffectedItems ?? [])
                {
                    aId.Value = modId;
                    aKind.Value = item.Kind.ToString();
                    aEid.Value = (long)item.Id;
                    aName.Value = item.Name;
                    aVia.Value = item.Via;
                    insAffected.ExecuteNonQuery();
                }

                foreach (var tag in a.Tags ?? [])
                {
                    tId.Value = modId;
                    tTag.Value = tag.Tag;
                    tStage.Value = tag.Stage;
                    tConf.Value = tag.Confidence;
                    tEvidence.Value = JsonSerializer.Serialize(tag.Evidence);
                    insTag.ExecuteNonQuery();
                }

                mFp.Value = a.Fingerprint;
                mW.Value = Db(a.Contents.Warning);
                mId.Value = modId;
                mark.ExecuteNonQuery();
            }

            tx.Commit();
        }, ct);

    public Task<IReadOnlyDictionary<ModId, IReadOnlyList<CategoryClaim>>> GetClassificationsAsync(CancellationToken ct = default)
        => Task.Run<IReadOnlyDictionary<ModId, IReadOnlyList<CategoryClaim>>>(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                SELECT m.mod_dir, k.category_key, k.stage, k.confidence, k.is_primary, k.file_count, k.evidence_json
                FROM mod_classifications k JOIN mods m ON m.id = k.mod_id
                WHERE m.removed_at IS NULL
                ORDER BY m.mod_dir, k.is_primary DESC, k.confidence DESC;
                """;
            using var r = cmd.ExecuteReader();
            var map = new Dictionary<ModId, List<CategoryClaim>>();
            while (r.Read())
            {
                var id = new ModId(r.GetString(0));
                if (!map.TryGetValue(id, out var list))
                    map[id] = list = new List<CategoryClaim>();
                list.Add(new CategoryClaim(r.GetString(1), r.GetDouble(3), r.GetInt64(4) != 0, r.GetInt32(5), r.GetString(2),
                    JsonSerializer.Deserialize<List<string>>(r.GetString(6)) ?? []));
            }

            return map.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<CategoryClaim>)kv.Value);
        }, ct);

    public Task<IReadOnlyDictionary<ModId, IReadOnlyList<AffectedItem>>> GetAffectedItemsAsync(CancellationToken ct = default)
        => Task.Run<IReadOnlyDictionary<ModId, IReadOnlyList<AffectedItem>>>(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                SELECT m.mod_dir, a.kind, a.entity_id, a.name, a.via
                FROM mod_affected_items a JOIN mods m ON m.id = a.mod_id
                WHERE m.removed_at IS NULL
                ORDER BY m.mod_dir, a.kind, a.name COLLATE NOCASE;
                """;
            using var r = cmd.ExecuteReader();
            var map = new Dictionary<ModId, List<AffectedItem>>();
            while (r.Read())
            {
                if (!Enum.TryParse<GameEntityKind>(r.GetString(1), out var kind))
                    continue;
                var id = new ModId(r.GetString(0));
                if (!map.TryGetValue(id, out var list))
                    map[id] = list = new List<AffectedItem>();
                list.Add(new AffectedItem(kind, (uint)r.GetInt64(2), r.GetString(3), r.GetString(4)));
            }

            return map.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<AffectedItem>)kv.Value);
        }, ct);

    public Task<IReadOnlyDictionary<ModId, IReadOnlyList<ModelKey>>> GetRingModelsAsync(CancellationToken ct = default)
        => Task.Run<IReadOnlyDictionary<ModId, IReadOnlyList<ModelKey>>>(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                SELECT DISTINCT m.mod_dir, r.primary_id, r.slot
                FROM game_resources r JOIN mod_files f ON f.game_path = r.path JOIN mods m ON m.id = f.mod_id
                WHERE r.slot IN ('rir', 'ril') AND r.domain = 'Accessory' AND r.primary_id IS NOT NULL AND m.removed_at IS NULL
                ORDER BY m.mod_dir, r.primary_id, r.slot;
                """;
            using var r = cmd.ExecuteReader();
            var map = new Dictionary<ModId, List<ModelKey>>();
            while (r.Read())
            {
                var id = new ModId(r.GetString(0));
                if (!map.TryGetValue(id, out var list))
                    map[id] = list = new List<ModelKey>();
                list.Add(new ModelKey('a', r.GetInt32(1), r.GetString(2)));
            }

            return map.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<ModelKey>)kv.Value);
        }, ct);

    public Task<IReadOnlyDictionary<ModId, IReadOnlyList<DerivedTag>>> GetTagsAsync(CancellationToken ct = default)
        => Task.Run<IReadOnlyDictionary<ModId, IReadOnlyList<DerivedTag>>>(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                SELECT m.mod_dir, t.tag, t.stage, t.confidence, t.evidence_json
                FROM mod_tags t JOIN mods m ON m.id = t.mod_id
                WHERE m.removed_at IS NULL
                ORDER BY m.mod_dir, t.confidence DESC, t.tag;
                """;
            using var r = cmd.ExecuteReader();
            var map = new Dictionary<ModId, List<DerivedTag>>();
            while (r.Read())
            {
                var id = new ModId(r.GetString(0));
                if (!map.TryGetValue(id, out var list))
                    map[id] = list = new List<DerivedTag>();
                list.Add(new DerivedTag(r.GetString(1), r.GetDouble(3), r.GetString(2), JsonSerializer.Deserialize<List<string>>(r.GetString(4)) ?? []));
            }

            return map.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<DerivedTag>)kv.Value);
        }, ct);

    /// <summary>
    /// Turns free text into a safe FTS5 query: every word becomes a quoted prefix term, all must match.
    /// User input is never interpreted as FTS syntax.
    /// </summary>
    public static string? ToFtsQuery(string text)
    {
        var terms = text
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.Replace("\"", "\"\""))
            .Where(t => t.Length > 0)
            .Select(t => $"\"{t}\"*")
            .ToList();
        return terms.Count == 0 ? null : string.Join(' ', terms);
    }

    private static void Upsert(SqliteConnection c, SqliteTransaction tx, IReadOnlyList<IndexedMod> mods, string now, CancellationToken ct)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = UpsertSql;
        var p = new Dictionary<string, SqliteParameter>();
        foreach (var name in new[] { "$dir", "$guid", "$name", "$author", "$version", "$website", "$desc", "$tags" })
            p[name] = cmd.Parameters.Add(name, SqliteType.Text);
        cmd.Parameters.AddWithValue("$now", now);
        cmd.Prepare();

        foreach (var m in mods)
        {
            ct.ThrowIfCancellationRequested();
            p["$dir"].Value = m.Id.Directory;
            p["$guid"].Value = (object?)m.EngineIdentifier?.ToString("D") ?? DBNull.Value;
            p["$name"].Value = m.Name;
            p["$author"].Value = (object?)m.Author ?? DBNull.Value;
            p["$version"].Value = (object?)m.Version ?? DBNull.Value;
            p["$website"].Value = (object?)m.Website ?? DBNull.Value;
            p["$desc"].Value = (object?)m.Description ?? DBNull.Value;
            p["$tags"].Value = JsonSerializer.Serialize(m.Tags);
            cmd.ExecuteNonQuery();
        }
    }

    private static void RecordScan(SqliteConnection c, SqliteTransaction tx, ScanResult s)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO scan_history (kind, started_at, finished_at, discovered, indexed, failed, removed, error)
            VALUES ($k, $s, $f, $d, $i, $x, $r, $e);
            """;
        cmd.Parameters.AddWithValue("$k", s.Kind.ToString());
        cmd.Parameters.AddWithValue("$s", Stamp(s.StartedAt));
        cmd.Parameters.AddWithValue("$f", Stamp(s.FinishedAt));
        cmd.Parameters.AddWithValue("$d", s.Discovered);
        cmd.Parameters.AddWithValue("$i", s.Indexed);
        cmd.Parameters.AddWithValue("$x", s.Failed);
        cmd.Parameters.AddWithValue("$r", s.Removed);
        cmd.Parameters.AddWithValue("$e", (object?)s.Error ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private static string Stamp(DateTimeOffset t) => t.ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset Parse(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
    private static string? Str(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
}
