using System.Globalization;
using System.Text.Json;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.GameData;
using Wardrobe.Contracts.Reassignment;

namespace Wardrobe.Database;

/// <summary>Item reassignments (schema v12). User data: written only by explicit user actions.</summary>
public sealed class SqliteReassignmentStore(WardrobeDatabase db) : IReassignmentStore
{
    public Task<IReadOnlyList<SavedReassignment>> GetAllAsync(CancellationToken ct = default)
        => Task.Run<IReadOnlyList<SavedReassignment>>(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                SELECT id, mod_dir, mod_name, fingerprint, source, target, option_keys, collection_id, created_at
                FROM item_reassignments ORDER BY id;
                """;
            using var r = cmd.ExecuteReader();
            var list = new List<SavedReassignment>();
            while (r.Read())
            {
                var source = JsonSerializer.Deserialize<EquipmentModel>(r.GetString(4));
                var target = JsonSerializer.Deserialize<EquipmentModel>(r.GetString(5));
                if (source is null || target is null || !Guid.TryParse(r.GetString(7), out var collection))
                    continue; // unreadable rows are kept in the table, not used
                list.Add(new SavedReassignment(
                    r.GetInt64(0), new ModId(r.GetString(1)), r.GetString(2), r.GetString(3), source, target,
                    JsonSerializer.Deserialize<List<string>>(r.GetString(6)) ?? [],
                    new CollectionId(collection),
                    DateTimeOffset.Parse(r.GetString(8), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
            }

            return list;
        }, ct);

    public Task<long> AddAsync(SavedReassignment x, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                INSERT INTO item_reassignments (mod_dir, mod_name, fingerprint, source, target, option_keys, collection_id, created_at)
                VALUES ($mod, $name, $fp, $src, $tgt, $opts, $coll, $now) RETURNING id;
                """;
            cmd.Parameters.AddWithValue("$mod", x.Mod.Directory);
            cmd.Parameters.AddWithValue("$name", x.ModName);
            cmd.Parameters.AddWithValue("$fp", x.Fingerprint);
            cmd.Parameters.AddWithValue("$src", JsonSerializer.Serialize(x.Source));
            cmd.Parameters.AddWithValue("$tgt", JsonSerializer.Serialize(x.Target));
            cmd.Parameters.AddWithValue("$opts", JsonSerializer.Serialize(x.OptionKeys));
            cmd.Parameters.AddWithValue("$coll", x.Collection.Value.ToString("D"));
            cmd.Parameters.AddWithValue("$now", x.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
            return (long)cmd.ExecuteScalar()!;
        }, ct);

    public Task DeleteAsync(long id, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DELETE FROM item_reassignments WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }, ct);
}
