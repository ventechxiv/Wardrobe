using System.Globalization;
using Wardrobe.Contracts.Profiles;

namespace Wardrobe.Database;

/// <summary>Character profiles (schema v10). User data: written only by explicit user actions.</summary>
public sealed class SqliteProfileStore(WardrobeDatabase db) : IProfileStore
{
    public Task<IReadOnlyList<CharacterProfile>> GetAllAsync(CancellationToken ct = default)
        => Task.Run<IReadOnlyList<CharacterProfile>>(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                SELECT id, name, content_id, character_name, world, collection_id, collection_name, body_framework, note, created_at, updated_at
                FROM character_profiles ORDER BY name COLLATE NOCASE;
                """;
            using var r = cmd.ExecuteReader();
            var list = new List<CharacterProfile>();
            while (r.Read())
                list.Add(new CharacterProfile(
                    r.GetInt64(0), r.GetString(1),
                    r.IsDBNull(2) ? null : ulong.Parse(r.GetString(2), CultureInfo.InvariantCulture),
                    Str(r, 3), Str(r, 4),
                    r.IsDBNull(5) ? null : Guid.Parse(r.GetString(5)),
                    Str(r, 6), Str(r, 7), Str(r, 8),
                    Parse(r.GetString(9)), Parse(r.GetString(10))));
            return list;
        }, ct);

    public Task<long> SaveAsync(CharacterProfile p, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = p.Id == 0
                ? """
                  -- Never the number of a deleted profile that automation rules or reservations still name: they would start to count for the new one.
                  INSERT INTO character_profiles (id, name, content_id, character_name, world, collection_id, collection_name, body_framework, note, created_at, updated_at)
                  VALUES (1 + max((SELECT ifnull(max(id), 0) FROM character_profiles), (SELECT ifnull(max(profile_id), 0) FROM outfit_automation),
                                  (SELECT ifnull(max(CAST(scope_ref AS INTEGER)), 0) FROM equipment_reservations WHERE scope = 'Profile')),
                          $name, $cid, $cname, $world, $coll, $collname, $body, $note, $now, $now) RETURNING id;
                  """
                : """
                  UPDATE character_profiles SET name = $name, content_id = $cid, character_name = $cname, world = $world, collection_id = $coll,
                      collection_name = $collname, body_framework = $body, note = $note, updated_at = $now
                  WHERE id = $id RETURNING id;
                  """;
            cmd.Parameters.AddWithValue("$id", p.Id);
            cmd.Parameters.AddWithValue("$name", p.Name.Trim());
            cmd.Parameters.AddWithValue("$cid", (object?)p.ContentId?.ToString(CultureInfo.InvariantCulture) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cname", (object?)p.CharacterName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$world", (object?)p.World ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$coll", (object?)p.CollectionId?.ToString("D") ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$collname", (object?)p.CollectionName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$body", (object?)p.BodyFramework ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$note", (object?)p.Note ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
            return cmd.ExecuteScalar() is long id ? id : throw new InvalidOperationException($"Profile {p.Id} does not exist.");
        }, ct);

    public Task DeleteAsync(long id, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var tx = c.BeginTransaction();
            foreach (var sql in new[] { "UPDATE outfits SET profile_id = NULL WHERE profile_id = $id;", "DELETE FROM character_profiles WHERE id = $id;" })
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("$id", id);
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }, ct);

    private static string? Str(Microsoft.Data.Sqlite.SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    private static DateTimeOffset Parse(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
