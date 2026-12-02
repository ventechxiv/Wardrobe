using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Priority;

namespace Wardrobe.Database;

/// <summary>Protections, priority history and transactions (schema v9), plus mod contents rebuilt from the analysis tables.</summary>
public sealed class SqlitePriorityStore(WardrobeDatabase db) : IPriorityStore
{
    public Task<IReadOnlyList<ModProtection>> GetProtectionsAsync(CancellationToken ct = default)
        => Task.Run<IReadOnlyList<ModProtection>>(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                SELECT m.mod_dir, p.kind, p.created_at FROM mod_protections p JOIN mods m ON m.id = p.mod_id
                WHERE m.removed_at IS NULL ORDER BY m.mod_dir, p.kind;
                """;
            using var r = cmd.ExecuteReader();
            var list = new List<ModProtection>();
            while (r.Read())
                if (Enum.TryParse<ProtectionKind>(r.GetString(1), out var kind))
                    list.Add(new ModProtection(new ModId(r.GetString(0)), kind, Parse(r.GetString(2))));
            return list;
        }, ct);

    public Task SetProtectionAsync(ModId mod, ProtectionKind kind, bool on, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var find = c.CreateCommand();
            find.CommandText = "SELECT id FROM mods WHERE mod_dir = $dir;";
            find.Parameters.AddWithValue("$dir", mod.Directory);
            if (find.ExecuteScalar() is not long id)
                throw new InvalidOperationException($"Mod '{mod.Directory}' is not in the library index yet. Rescan and try again.");

            using var cmd = c.CreateCommand();
            cmd.CommandText = on
                ? "INSERT OR IGNORE INTO mod_protections (mod_id, kind, created_at) VALUES ($id, $kind, $now);"
                : "DELETE FROM mod_protections WHERE mod_id = $id AND kind = $kind;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$kind", kind.ToString());
            cmd.Parameters.AddWithValue("$now", Stamp(DateTimeOffset.Now));
            cmd.ExecuteNonQuery();
        }, ct);

    public Task<long> AddTransactionAsync(ModTransaction t, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var tx = c.BeginTransaction();
            using var ins = c.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO mod_transactions (kind, collection_id, collection_name, created_at, reason, automatic, conflicts_json, resources_json, undone_at)
                VALUES ($kind, $coll, $cname, $at, $reason, $auto, $conf, $res, $undone);
                SELECT last_insert_rowid();
                """;
            ins.Parameters.AddWithValue("$kind", t.Kind.ToString());
            ins.Parameters.AddWithValue("$coll", t.Collection.Value.ToString());
            ins.Parameters.AddWithValue("$cname", t.CollectionName);
            ins.Parameters.AddWithValue("$at", Stamp(t.CreatedAt));
            ins.Parameters.AddWithValue("$reason", t.Reason);
            ins.Parameters.AddWithValue("$auto", t.Automatic ? 1 : 0);
            ins.Parameters.AddWithValue("$conf", JsonSerializer.Serialize(t.ConflictingMods));
            ins.Parameters.AddWithValue("$res", JsonSerializer.Serialize(t.AffectedResources));
            ins.Parameters.AddWithValue("$undone", t.UndoneAt is { } u ? Stamp(u) : DBNull.Value);
            var id = (long)ins.ExecuteScalar()!;

            using var ch = c.CreateCommand();
            ch.Transaction = tx;
            ch.CommandText = """
                INSERT INTO priority_history (transaction_id, position, mod_dir, mod_name, previous_priority, new_priority,
                    previous_enabled, new_enabled, previous_inherited, previous_had_settings)
                VALUES ($tx, $pos, $dir, $name, $pp, $np, $pe, $ne, $pi, $ps);
                """;
            for (var i = 0; i < t.Changes.Count; i++)
            {
                var x = t.Changes[i];
                ch.Parameters.Clear();
                ch.Parameters.AddWithValue("$tx", id);
                ch.Parameters.AddWithValue("$pos", i);
                ch.Parameters.AddWithValue("$dir", x.Mod.Directory);
                ch.Parameters.AddWithValue("$name", x.ModName);
                ch.Parameters.AddWithValue("$pp", x.PreviousPriority);
                ch.Parameters.AddWithValue("$np", x.NewPriority);
                ch.Parameters.AddWithValue("$pe", x.PreviousEnabled ? 1 : 0);
                ch.Parameters.AddWithValue("$ne", x.NewEnabled ? 1 : 0);
                ch.Parameters.AddWithValue("$pi", x.PreviousInherited ? 1 : 0);
                ch.Parameters.AddWithValue("$ps", x.PreviousHadSettings ? 1 : 0);
                ch.ExecuteNonQuery();
            }

            tx.Commit();
            return id;
        }, ct);

    public Task<IReadOnlyList<ModTransaction>> GetTransactionsAsync(int limit = 200, CancellationToken ct = default)
        => Task.Run<IReadOnlyList<ModTransaction>>(() =>
        {
            using var c = db.Open();
            var changes = new Dictionary<long, List<PriorityChange>>();
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT transaction_id, mod_dir, mod_name, previous_priority, new_priority, previous_enabled, new_enabled,
                           previous_inherited, previous_had_settings
                    FROM priority_history WHERE transaction_id IN (SELECT id FROM mod_transactions ORDER BY id DESC LIMIT $limit)
                    ORDER BY transaction_id, position;
                    """;
                cmd.Parameters.AddWithValue("$limit", limit);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var id = r.GetInt64(0);
                    if (!changes.TryGetValue(id, out var list))
                        changes[id] = list = [];
                    list.Add(new PriorityChange(new ModId(r.GetString(1)), r.GetString(2), r.GetInt32(3), r.GetInt32(4),
                        r.GetInt64(5) != 0, r.GetInt64(6) != 0, r.GetInt64(7) != 0, r.GetInt64(8) != 0));
                }
            }

            using var t = c.CreateCommand();
            t.CommandText = """
                SELECT id, kind, collection_id, collection_name, created_at, reason, automatic, conflicts_json, resources_json, undone_at
                FROM mod_transactions ORDER BY id DESC LIMIT $limit;
                """;
            t.Parameters.AddWithValue("$limit", limit);
            using var tr = t.ExecuteReader();
            var result = new List<ModTransaction>();
            while (tr.Read())
            {
                var id = tr.GetInt64(0);
                result.Add(new ModTransaction(
                    id,
                    Enum.TryParse<TransactionKind>(tr.GetString(1), out var k) ? k : TransactionKind.Activation,
                    new CollectionId(Guid.Parse(tr.GetString(2))),
                    tr.GetString(3),
                    Parse(tr.GetString(4)),
                    tr.GetString(5),
                    tr.GetInt64(6) != 0,
                    changes.TryGetValue(id, out var ch) ? ch : [],
                    JsonSerializer.Deserialize<List<string>>(tr.GetString(7)) ?? [],
                    JsonSerializer.Deserialize<List<string>>(tr.GetString(8)) ?? [],
                    tr.IsDBNull(9) ? null : Parse(tr.GetString(9))));
            }

            return result;
        }, ct);

    public Task MarkUndoneAsync(long transactionId, DateTimeOffset at, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE mod_transactions SET undone_at = $at WHERE id = $id;";
            cmd.Parameters.AddWithValue("$at", Stamp(at));
            cmd.Parameters.AddWithValue("$id", transactionId);
            cmd.ExecuteNonQuery();
        }, ct);

    public Task<IReadOnlyDictionary<ModId, ModContents>> GetStoredContentsAsync(IReadOnlyCollection<ModId> mods, CancellationToken ct = default)
        => Task.Run<IReadOnlyDictionary<ModId, ModContents>>(() =>
        {
            var wanted = mods.Select(m => m.Directory).ToHashSet(StringComparer.OrdinalIgnoreCase);
            using var c = db.Open();

            // option key → (group, option, manipulations), per mod
            var options = new Dictionary<string, Dictionary<string, (string? Group, string? Option, int Pos, Dictionary<string, int> Manip, List<ResourceRedirect> Files)>>(StringComparer.OrdinalIgnoreCase);
            var fingerprints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT m.mod_dir, m.analysis_fingerprint, o.option_key, o.group_name, o.option_name, o.position, o.manipulations_json
                    FROM mod_options o JOIN mods m ON m.id = o.mod_id WHERE m.removed_at IS NULL;
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var dir = r.GetString(0);
                    if (!wanted.Contains(dir))
                        continue;
                    fingerprints[dir] = r.IsDBNull(1) ? string.Empty : r.GetString(1);
                    if (!options.TryGetValue(dir, out var map))
                        options[dir] = map = new(StringComparer.Ordinal);
                    map[r.GetString(2)] = (r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetInt32(5),
                        JsonSerializer.Deserialize<Dictionary<string, int>>(r.GetString(6)) ?? [], []);
                }
            }

            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT m.mod_dir, f.option_key, f.game_path, f.target, f.kind
                    FROM mod_files f JOIN mods m ON m.id = f.mod_id WHERE m.removed_at IS NULL;
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    ct.ThrowIfCancellationRequested();
                    if (!options.TryGetValue(r.GetString(0), out var map))
                        continue;
                    var key = r.GetString(1);
                    if (!map.TryGetValue(key, out var o))
                        map[key] = o = ("(unknown)", key, int.MaxValue, [], []); // no option row: never treated as active
                    o.Files.Add(new ResourceRedirect(r.GetString(2), r.GetString(3),
                        Enum.TryParse<RedirectKind>(r.GetString(4), out var k) ? k : RedirectKind.File));
                }
            }

            return options.ToDictionary(
                kv => new ModId(kv.Key),
                kv => new ModContents(new ModId(kv.Key), fingerprints[kv.Key], 4,
                    kv.Value.OrderBy(o => o.Value.Pos)
                        .Select(o => new ModOptionContents(o.Value.Group, o.Value.Group is null ? null : o.Value.Option, o.Value.Files, o.Value.Manip))
                        .ToList()));
        }, ct);

    private static string Stamp(DateTimeOffset t) => t.ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset Parse(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
