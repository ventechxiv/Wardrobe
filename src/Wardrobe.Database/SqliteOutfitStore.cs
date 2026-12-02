using System.Globalization;
using System.Text.Json;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;

namespace Wardrobe.Database;

/// <summary>Outfits (schema v8, profile link v10). User data: written only by explicit user actions.</summary>
public sealed class SqliteOutfitStore(WardrobeDatabase db) : IOutfitStore
{
    public Task<IReadOnlyList<Outfit>> GetAllAsync(CancellationToken ct = default)
        => Task.Run<IReadOnlyList<Outfit>>(() =>
        {
            using var c = db.Open();
            var mods = new Dictionary<long, List<OutfitMod>>();
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT outfit_id, mod_dir, mod_name, options_json FROM outfit_mods ORDER BY outfit_id, position;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (!mods.TryGetValue(r.GetInt64(0), out var list))
                        mods[r.GetInt64(0)] = list = [];
                    var options = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(r.GetString(3)) ?? [];
                    list.Add(new OutfitMod(new ModId(r.GetString(1)), r.GetString(2),
                        options.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value)));
                }
            }

            using var q = c.CreateCommand();
            q.CommandText = "SELECT id, name, scope_json, design_id, design_name, note, created_at, updated_at, profile_id FROM outfits ORDER BY name COLLATE NOCASE;";
            using var rr = q.ExecuteReader();
            var result = new List<Outfit>();
            while (rr.Read())
            {
                var id = rr.GetInt64(0);
                result.Add(new Outfit(id, rr.GetString(1),
                    mods.TryGetValue(id, out var m) ? m : [],
                    JsonSerializer.Deserialize<List<string>>(rr.GetString(2)) ?? [],
                    rr.IsDBNull(3) ? null : Guid.Parse(rr.GetString(3)),
                    rr.IsDBNull(4) ? null : rr.GetString(4),
                    rr.IsDBNull(5) ? null : rr.GetString(5),
                    Parse(rr.GetString(6)), Parse(rr.GetString(7)),
                    rr.IsDBNull(8) ? null : rr.GetInt64(8)));
            }

            return result;
        }, ct);

    public Task<long> SaveAsync(Outfit outfit, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var tx = c.BeginTransaction();
            var now = Stamp(DateTimeOffset.Now);
            long id;
            using (var cmd = c.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = outfit.Id == 0
                    ? """
                      INSERT INTO outfits (name, scope_json, design_id, design_name, note, created_at, updated_at, profile_id)
                      VALUES ($name, $scope, $did, $dname, $note, $now, $now, $profile) RETURNING id;
                      """
                    : """
                      UPDATE outfits SET name = $name, scope_json = $scope, design_id = $did, design_name = $dname, note = $note, updated_at = $now, profile_id = $profile
                      WHERE id = $id RETURNING id;
                      """;
                cmd.Parameters.AddWithValue("$id", outfit.Id);
                cmd.Parameters.AddWithValue("$name", outfit.Name);
                cmd.Parameters.AddWithValue("$scope", JsonSerializer.Serialize(outfit.Scope));
                cmd.Parameters.AddWithValue("$did", (object?)outfit.DesignId?.ToString("D") ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$dname", (object?)outfit.DesignName ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$note", (object?)outfit.Note ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$now", now);
                cmd.Parameters.AddWithValue("$profile", (object?)outfit.ProfileId ?? DBNull.Value);
                id = cmd.ExecuteScalar() is long v ? v : throw new InvalidOperationException($"Outfit {outfit.Id} does not exist.");
            }

            using (var del = c.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM outfit_mods WHERE outfit_id = $id;";
                del.Parameters.AddWithValue("$id", id);
                del.ExecuteNonQuery();
            }

            var position = 0;
            foreach (var m in outfit.Mods.DistinctBy(m => m.Mod))
            {
                using var ins = c.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = "INSERT INTO outfit_mods (outfit_id, mod_dir, mod_name, options_json, position) VALUES ($id, $dir, $name, $opt, $pos);";
                ins.Parameters.AddWithValue("$id", id);
                ins.Parameters.AddWithValue("$dir", m.Mod.Directory);
                ins.Parameters.AddWithValue("$name", m.Name);
                ins.Parameters.AddWithValue("$opt", JsonSerializer.Serialize(m.Options));
                ins.Parameters.AddWithValue("$pos", position++);
                ins.ExecuteNonQuery();
            }

            tx.Commit();
            return id;
        }, ct);

    public Task DeleteAsync(long id, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var tx = c.BeginTransaction();
            foreach (var sql in new[] { "DELETE FROM outfit_mods WHERE outfit_id = $id;", "DELETE FROM outfits WHERE id = $id;" })
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = sql; // explicit: does not depend on foreign-key enforcement being on
                cmd.Parameters.AddWithValue("$id", id);
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }, ct);

    private static string Stamp(DateTimeOffset t) => t.ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset Parse(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
