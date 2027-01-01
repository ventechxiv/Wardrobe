using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Imports;

namespace Wardrobe.Database;

/// <summary>Import history and settings (schema v7).</summary>
public sealed class SqliteImportStore(WardrobeDatabase db) : IImportHistoryStore, ISettingsStore
{
    private readonly Lock settingsGate = new(); // held for a moment only: callers may be drawing
    private readonly Lock settingsWrite = new();
    private readonly Dictionary<string, long> latestSetting = [];
    private long settingsSequence;

    private const string Columns = """
        id, source_path, file_name, size, last_write, sha256, kind, info_json, nested_json, state, message,
        baseline, detected_at, updated_at, installed_mod, chosen_entry
        """;

    public Task<ImportRecord> GetOrAddAsync(string path, long size, DateTimeOffset lastWrite, bool baseline, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            var write = Stamp(lastWrite.ToUniversalTime());
            using (var insert = c.CreateCommand())
            {
                insert.CommandText = """
                    INSERT INTO import_history (source_path, file_name, size, last_write, state, baseline, detected_at, updated_at)
                    VALUES ($p, $n, $s, $w, $state, $b, $now, $now)
                    ON CONFLICT(source_path, size, last_write) DO NOTHING;
                    """;
                insert.Parameters.AddWithValue("$p", Path.GetFullPath(path));
                insert.Parameters.AddWithValue("$n", Path.GetFileName(path));
                insert.Parameters.AddWithValue("$s", size);
                insert.Parameters.AddWithValue("$w", write);
                insert.Parameters.AddWithValue("$state", ImportState.Detected.ToString());
                insert.Parameters.AddWithValue("$b", baseline ? 1 : 0);
                insert.Parameters.AddWithValue("$now", Stamp(DateTimeOffset.Now));
                insert.ExecuteNonQuery();
            }

            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT {Columns} FROM import_history WHERE source_path = $p AND size = $s AND last_write = $w;";
            cmd.Parameters.AddWithValue("$p", Path.GetFullPath(path));
            cmd.Parameters.AddWithValue("$s", size);
            cmd.Parameters.AddWithValue("$w", write);
            using var r = cmd.ExecuteReader();
            return r.Read() ? Read(r) : throw new InvalidOperationException("Import record vanished after insert.");
        }, ct);

    public Task SaveInspectionAsync(long id, string? sha256, InspectionResult result, ImportState state, string? message, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                UPDATE import_history SET sha256 = $h, kind = $k, info_json = $i, nested_json = $n, state = $state, message = $m, updated_at = $now
                WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$h", (object?)sha256 ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$k", result.Kind.ToString());
            cmd.Parameters.AddWithValue("$i", result.Info is null ? DBNull.Value : JsonSerializer.Serialize(result.Info));
            cmd.Parameters.AddWithValue("$n", JsonSerializer.Serialize(result.Nested));
            cmd.Parameters.AddWithValue("$state", state.ToString());
            cmd.Parameters.AddWithValue("$m", (object?)(message ?? result.Problem) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$now", Stamp(DateTimeOffset.Now));
            cmd.ExecuteNonQuery();
        }, ct);

    public Task SetStateAsync(long id, ImportState state, string? message, ModId? installedMod = null, string? chosenEntry = null, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                UPDATE import_history SET state = $state, message = $m, updated_at = $now,
                    installed_mod = COALESCE($mod, installed_mod), chosen_entry = COALESCE($entry, chosen_entry)
                WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$state", state.ToString());
            cmd.Parameters.AddWithValue("$m", (object?)message ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$mod", (object?)installedMod?.Directory ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$entry", (object?)chosenEntry ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$now", Stamp(DateTimeOffset.Now));
            cmd.ExecuteNonQuery();
        }, ct);

    public Task<IReadOnlyList<ImportRecord>> GetRecentAsync(int limit = 500, CancellationToken ct = default)
        => Query($"SELECT {Columns} FROM import_history ORDER BY detected_at DESC, id DESC LIMIT $limit;", p => p.AddWithValue("$limit", limit), ct);

    public Task<IReadOnlyList<ImportRecord>> FindByHashAsync(string sha256, long exceptId, CancellationToken ct = default)
        => Query($"SELECT {Columns} FROM import_history WHERE sha256 = $h AND id <> $id AND state IN ('Installed', 'Ignored') ORDER BY updated_at DESC;",
            p =>
            {
                p.AddWithValue("$h", sha256);
                p.AddWithValue("$id", exceptId);
            }, ct);

    public Task<bool> HasSeenFolderAsync(string folder, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
            cmd.CommandText = "SELECT EXISTS(SELECT 1 FROM import_history WHERE substr(source_path, 1, length($p)) = $p COLLATE NOCASE);";
            cmd.Parameters.AddWithValue("$p", prefix);
            return (long)cmd.ExecuteScalar()! != 0;
        }, ct);

    public Task<string?> GetAsync(string key, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT value FROM settings WHERE key = $k;";
            cmd.Parameters.AddWithValue("$k", key);
            return cmd.ExecuteScalar() as string;
        }, ct);

    /// <summary>
    /// Saves a setting off the calling thread. Writes run one at a time, and a write that has been overtaken by a newer one for the same
    /// key is skipped, so quick successive changes always end with the newest value stored (thread-pool work does not keep its order).
    /// </summary>
    public Task SetAsync(string key, string value, CancellationToken ct = default)
    {
        long ticket;
        lock (settingsGate)
        {
            ticket = ++settingsSequence;
            latestSetting[key] = ticket;
        }

        return Task.Run(() =>
        {
            lock (settingsWrite)
            {
                lock (settingsGate)
                    if (latestSetting.GetValueOrDefault(key) != ticket)
                        return; // a newer value for this key is stored by its own write
                using var c = db.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "INSERT INTO settings (key, value) VALUES ($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value;";
                cmd.Parameters.AddWithValue("$k", key);
                cmd.Parameters.AddWithValue("$v", value);
                cmd.ExecuteNonQuery();
            }
        }, ct);
    }

    private Task<IReadOnlyList<ImportRecord>> Query(string sql, Action<SqliteParameterCollection> bind, CancellationToken ct)
        => Task.Run<IReadOnlyList<ImportRecord>>(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            bind(cmd.Parameters);
            using var r = cmd.ExecuteReader();
            var list = new List<ImportRecord>();
            while (r.Read())
                list.Add(Read(r));
            return list;
        }, ct);

    private static ImportRecord Read(SqliteDataReader r)
    {
        string? S(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        return new ImportRecord(
            r.GetInt64(0),
            r.GetString(1),
            r.GetString(2),
            r.GetInt64(3),
            Parse(r.GetString(4)),
            S(5),
            S(6) is { } k && Enum.TryParse<PackageKind>(k, out var kind) ? kind : null,
            S(7) is { } info ? JsonSerializer.Deserialize<PackageInfo>(info) : null,
            JsonSerializer.Deserialize<List<NestedPackage>>(r.GetString(8)) ?? [],
            Enum.TryParse<ImportState>(r.GetString(9), out var state) ? state : ImportState.Detected,
            S(10),
            r.GetInt64(11) != 0,
            Parse(r.GetString(12)),
            Parse(r.GetString(13)),
            S(14) is { } mod ? new ModId(mod) : null,
            S(15));
    }

    private static string Stamp(DateTimeOffset t) => t.ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset Parse(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
