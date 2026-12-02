using System.Globalization;
using Wardrobe.Contracts.Equipment;

namespace Wardrobe.Database;

/// <summary>Equipment reservations (schema v11). User data: written only by explicit user actions.</summary>
public sealed class SqliteReservationStore(WardrobeDatabase db) : IReservationStore
{
    public Task<IReadOnlyList<EquipmentReservation>> GetAllAsync(CancellationToken ct = default)
        => Task.Run<IReadOnlyList<EquipmentReservation>>(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                SELECT id, model_kind, model_set, model_slot, item_id, item_name, scope, scope_ref, note, created_at
                FROM equipment_reservations ORDER BY model_kind, model_set, model_slot, id;
                """;
            using var r = cmd.ExecuteReader();
            var list = new List<EquipmentReservation>();
            while (r.Read())
                list.Add(new EquipmentReservation(
                    r.GetInt64(0),
                    new ModelKey(r.GetString(1)[0], r.GetInt32(2), r.GetString(3)),
                    r.IsDBNull(4) ? null : (uint)r.GetInt64(4),
                    r.IsDBNull(5) ? null : r.GetString(5),
                    Enum.TryParse<ReservationScope>(r.GetString(6), out var s) ? s : ReservationScope.Global,
                    r.IsDBNull(7) ? null : r.GetString(7),
                    r.IsDBNull(8) ? null : r.GetString(8),
                    DateTimeOffset.Parse(r.GetString(9), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
            return list;
        }, ct);

    public Task<long> AddAsync(EquipmentReservation x, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                INSERT INTO equipment_reservations (model_kind, model_set, model_slot, item_id, item_name, scope, scope_ref, note, created_at)
                VALUES ($k, $set, $slot, $item, $name, $scope, $ref, $note, $now) RETURNING id;
                """;
            cmd.Parameters.AddWithValue("$k", x.Model.Kind.ToString());
            cmd.Parameters.AddWithValue("$set", x.Model.Set);
            cmd.Parameters.AddWithValue("$slot", x.Model.Slot);
            cmd.Parameters.AddWithValue("$item", (object?)(long?)x.ItemId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$name", (object?)x.ItemName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$scope", x.Scope.ToString());
            cmd.Parameters.AddWithValue("$ref", (object?)x.ScopeRef ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$note", (object?)x.Note ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture));
            return (long)cmd.ExecuteScalar()!;
        }, ct);

    public Task DeleteAsync(long id, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DELETE FROM equipment_reservations WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }, ct);
}
