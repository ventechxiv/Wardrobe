using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;

namespace Wardrobe.Database;

/// <summary>Outfits (schema v8, profile link v10, gallery and snapshots v13, mod appearance v17). User data: written only by explicit user actions.</summary>
public sealed class SqliteOutfitStore(WardrobeDatabase db) : IOutfitStore
{
    public Task<IReadOnlyList<Outfit>> GetAllAsync(CancellationToken ct = default)
        => Task.Run<IReadOnlyList<Outfit>>(() =>
        {
            using var c = db.Open();
            var mods = new Dictionary<long, List<OutfitMod>>();
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT outfit_id, mod_dir, mod_name, options_json, priority, appearance_json FROM outfit_mods ORDER BY outfit_id, position;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (!mods.TryGetValue(r.GetInt64(0), out var list))
                        mods[r.GetInt64(0)] = list = [];
                    var options = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(r.GetString(3)) ?? [];
                    list.Add(new OutfitMod(new ModId(r.GetString(1)), r.GetString(2),
                        options.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value), r.IsDBNull(4) ? null : r.GetInt32(4),
                        r.IsDBNull(5) ? null : ReadAppearance(r.GetString(5))));
                }
            }

            using var q = c.CreateCommand();
            q.CommandText = "SELECT id, name, scope_json, design_id, design_name, note, created_at, updated_at, profile_id, category, tags_json, image_file, snapshot_json, favourite, picture_edit_json FROM outfits ORDER BY name COLLATE NOCASE;";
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
                    rr.IsDBNull(8) ? null : rr.GetInt64(8),
                    rr.IsDBNull(9) ? null : rr.GetString(9),
                    rr.IsDBNull(10) ? null : JsonSerializer.Deserialize<List<string>>(rr.GetString(10)),
                    rr.IsDBNull(11) ? null : rr.GetString(11),
                    rr.IsDBNull(12) ? null : ReadSnapshot(rr.GetString(12)),
                    rr.GetInt64(13) != 0,
                    rr.IsDBNull(14) ? null : ReadPictureEdit(rr.GetString(14))));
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
                      INSERT INTO outfits (name, scope_json, design_id, design_name, note, created_at, updated_at, profile_id, category, tags_json, image_file, snapshot_json, favourite, picture_edit_json)
                      VALUES ($name, $scope, $did, $dname, $note, $now, $now, $profile, $cat, $tags, $img, $snap, $fav, $edit) RETURNING id;
                      """
                    : """
                      UPDATE outfits SET name = $name, scope_json = $scope, design_id = $did, design_name = $dname, note = $note, updated_at = $now, profile_id = $profile,
                          category = $cat, tags_json = $tags, image_file = $img, snapshot_json = $snap, picture_edit_json = $edit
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
                cmd.Parameters.AddWithValue("$cat", (object?)outfit.Category ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$tags", outfit.Tags is null ? DBNull.Value : JsonSerializer.Serialize(outfit.Tags));
                cmd.Parameters.AddWithValue("$img", (object?)outfit.ImageFile ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$fav", outfit.Favourite ? 1 : 0);
                cmd.Parameters.AddWithValue("$edit", outfit.PictureEdit is null ? DBNull.Value : JsonSerializer.Serialize(outfit.PictureEdit));
                cmd.Parameters.AddWithValue("$snap", outfit.Snapshot is null ? DBNull.Value : WriteSnapshot(outfit.Snapshot));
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
                ins.CommandText = "INSERT INTO outfit_mods (outfit_id, mod_dir, mod_name, options_json, position, priority, appearance_json) VALUES ($id, $dir, $name, $opt, $pos, $prio, $app);";
                ins.Parameters.AddWithValue("$id", id);
                ins.Parameters.AddWithValue("$dir", m.Mod.Directory);
                ins.Parameters.AddWithValue("$name", m.Name);
                ins.Parameters.AddWithValue("$opt", JsonSerializer.Serialize(m.Options));
                ins.Parameters.AddWithValue("$pos", position++);
                ins.Parameters.AddWithValue("$prio", (object?)m.Priority ?? DBNull.Value);
                ins.Parameters.AddWithValue("$app", m.Appearance is null ? DBNull.Value : JsonSerializer.Serialize(m.Appearance, Json));
                ins.ExecuteNonQuery();
            }

            tx.Commit();
            return id;
        }, ct);

    public Task SetFavouriteAsync(long id, bool favourite, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE outfits SET favourite = $fav WHERE id = $id;";
            cmd.Parameters.AddWithValue("$fav", favourite ? 1 : 0);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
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

    /// <summary>Stored shape of <see cref="OutfitSnapshot"/>; enums by name so the column stays readable.</summary>
    // Categories, BodyScale, Heels and Gaps were added with complete appearance capture; older rows read them as null (a legacy snapshot).
    private sealed record SnapshotRow(string Mode, string Parts, string? GlamourerState, List<string>? ChangedItems, string? CollectionName,
        string? Categories = null, BodyScaleSnapshot? BodyScale = null, HeelsSnapshot? Heels = null, List<string>? Gaps = null);

    // Enums by name, so the stored JSON stays readable and survives reordered enum values.
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    private static string WriteSnapshot(OutfitSnapshot s)
        => JsonSerializer.Serialize(new SnapshotRow(s.Mode.ToString(), s.Parts.ToString(), s.GlamourerState, s.ChangedItems.ToList(), s.CollectionName,
            s.Categories?.ToString(), s.BodyScale, s.Heels, s.Gaps?.ToList()), Json);

    // An unreadable appearance entry is dropped: the mod stays in the outfit, it just shows as a legacy (unclassified) entry.
    private static ModAppearance? ReadAppearance(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<ModAppearance>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static OutfitSnapshot? ReadSnapshot(string json)
    {
        var row = JsonSerializer.Deserialize<SnapshotRow>(json, Json);
        if (row is null)
            return null;
        return new OutfitSnapshot(
            Enum.TryParse<CaptureMode>(row.Mode, out var mode) ? mode : CaptureMode.CompleteOutfit,
            Enum.TryParse<LookParts>(row.Parts, out var parts) ? parts : LookParts.All,
            row.GlamourerState, row.ChangedItems ?? [], row.CollectionName,
            row.Categories is not null && Enum.TryParse<AppearanceCategory>(row.Categories, out var cats) ? cats : null,
            row.BodyScale, row.Heels, row.Gaps);
    }

    // An unreadable crop is dropped (the picture itself still shows; it just re-opens uncropped).
    private static PictureEdit? ReadPictureEdit(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<PictureEdit>(json) is { OriginalFile.Length: > 0 } e ? e : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Stamp(DateTimeOffset t) => t.ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset Parse(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
