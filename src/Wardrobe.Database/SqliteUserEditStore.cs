using System.Globalization;
using Microsoft.Data.Sqlite;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;

namespace Wardrobe.Database;

/// <summary>
/// User corrections (schema v6). Only explicit user actions call the setters; scans never touch these tables,
/// and because mods are marked removed rather than deleted, edits survive a mod disappearing and coming back.
/// </summary>
public sealed class SqliteUserEditStore(WardrobeDatabase db) : IUserEditStore
{
    public Task<IReadOnlyDictionary<ModId, UserModEdits>> GetUserEditsAsync(CancellationToken ct = default)
        => Task.Run<IReadOnlyDictionary<ModId, UserModEdits>>(() =>
        {
            using var c = db.Open();
            var cats = new Dictionary<ModId, List<UserCategoryEdit>>();
            var tags = new Dictionary<ModId, List<UserTagEdit>>();
            var reviewed = new Dictionary<ModId, DateTimeOffset>();

            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT m.mod_dir, e.category_key, e.include, e.updated_at
                    FROM user_category_edits e JOIN mods m ON m.id = e.mod_id
                    WHERE m.removed_at IS NULL ORDER BY m.mod_dir, e.category_key;
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    Add(cats, new ModId(r.GetString(0)), new UserCategoryEdit(r.GetString(1), r.GetInt64(2) != 0, Parse(r.GetString(3))));
            }

            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT m.mod_dir, e.tag, e.include, e.updated_at
                    FROM user_tag_edits e JOIN mods m ON m.id = e.mod_id
                    WHERE m.removed_at IS NULL ORDER BY m.mod_dir, e.tag;
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    Add(tags, new ModId(r.GetString(0)), new UserTagEdit(r.GetString(1), r.GetInt64(2) != 0, Parse(r.GetString(3))));
            }

            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT m.mod_dir, v.reviewed_at
                    FROM mod_reviews v JOIN mods m ON m.id = v.mod_id
                    WHERE m.removed_at IS NULL;
                    """;
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    reviewed[new ModId(r.GetString(0))] = Parse(r.GetString(1));
            }

            return cats.Keys.Concat(tags.Keys).Concat(reviewed.Keys).Distinct().ToDictionary(
                id => id,
                id => new UserModEdits(
                    cats.TryGetValue(id, out var cl) ? cl : [],
                    tags.TryGetValue(id, out var tl) ? tl : [],
                    reviewed.TryGetValue(id, out var at) ? at : null));
        }, ct);

    public Task SetCategoryEditAsync(ModId mod, string categoryKey, bool? include, CancellationToken ct = default)
        => Task.Run(() => SetEdit(mod, "user_category_edits", "category_key", categoryKey, include), ct);

    public Task SetTagEditAsync(ModId mod, string tag, bool? include, CancellationToken ct = default)
        => Task.Run(() => SetEdit(mod, "user_tag_edits", "tag", NormalizeTag(tag), include), ct);

    public Task SetReviewedAsync(ModId mod, bool reviewed, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            var id = ModRowId(c, mod);
            cmd.CommandText = reviewed
                ? "INSERT OR REPLACE INTO mod_reviews (mod_id, reviewed_at) VALUES ($id, $now);"
                : "DELETE FROM mod_reviews WHERE mod_id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$now", Stamp(DateTimeOffset.Now));
            cmd.ExecuteNonQuery();
        }, ct);

    public Task ClearUserEditsAsync(ModId mod, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var tx = c.BeginTransaction();
            var id = ModRowId(c, mod, tx);
            foreach (var table in new[] { "user_category_edits", "user_tag_edits", "mod_reviews" })
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = $"DELETE FROM {table} WHERE mod_id = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }, ct);

    /// <summary>Tags are stored trimmed and lowercase so "Bibo+" and "bibo+" are one tag.</summary>
    public static string NormalizeTag(string tag) => tag.Trim().ToLowerInvariant();

    private void SetEdit(ModId mod, string table, string keyColumn, string key, bool? include)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("Key must not be empty.", nameof(key));

        using var c = db.Open();
        using var cmd = c.CreateCommand();
        var id = ModRowId(c, mod);
        cmd.CommandText = include is null
            ? $"DELETE FROM {table} WHERE mod_id = $id AND {keyColumn} = $key;"
            : $"INSERT OR REPLACE INTO {table} (mod_id, {keyColumn}, include, updated_at) VALUES ($id, $key, $inc, $now);";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$inc", include == true ? 1 : 0);
        cmd.Parameters.AddWithValue("$now", Stamp(DateTimeOffset.Now));
        cmd.ExecuteNonQuery();
    }

    private static long ModRowId(SqliteConnection c, ModId mod, SqliteTransaction? tx = null)
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT id FROM mods WHERE mod_dir = $dir;";
        cmd.Parameters.AddWithValue("$dir", mod.Directory);
        return cmd.ExecuteScalar() is long id
            ? id
            : throw new InvalidOperationException($"Mod '{mod.Directory}' is not in the library index yet. Rescan and try again.");
    }

    private static void Add<T>(Dictionary<ModId, List<T>> map, ModId id, T item)
    {
        if (!map.TryGetValue(id, out var list))
            map[id] = list = [];
        list.Add(item);
    }

    private static string Stamp(DateTimeOffset t) => t.ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset Parse(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
