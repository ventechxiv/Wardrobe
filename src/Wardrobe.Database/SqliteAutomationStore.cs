using System.Globalization;
using System.Text.Json;
using Wardrobe.Contracts.Automation;

namespace Wardrobe.Database;

/// <summary>Outfit automation rules (schema v15). User data: written only by explicit user actions.</summary>
public sealed class SqliteAutomationStore(WardrobeDatabase db) : IAutomationStore
{
    public Task<IReadOnlyList<AutomationRule>> GetAllAsync(CancellationToken ct = default)
        => Task.Run<IReadOnlyList<AutomationRule>>(() =>
        {
            using var c = db.Open();
            using var q = c.CreateCommand();
            q.CommandText = """
                SELECT id, outfit_id, profile_id, trigger, jobs_json, enabled, apply_on_login, defer_combat, respect_manual, priority, created_at, updated_at
                FROM outfit_automation ORDER BY id;
                """;
            using var r = q.ExecuteReader();
            var list = new List<AutomationRule>();
            while (r.Read())
                list.Add(new AutomationRule(r.GetInt64(0), r.GetInt64(1), r.IsDBNull(2) ? null : r.GetInt64(2), (AutomationTrigger)r.GetInt32(3),
                    JsonSerializer.Deserialize<List<uint>>(r.GetString(4)) ?? [], r.GetInt64(5) != 0, r.GetInt64(6) != 0, r.GetInt64(7) != 0,
                    r.GetInt64(8) != 0, r.GetInt32(9), Parse(r.GetString(10)), Parse(r.GetString(11))));
            return list;
        }, ct);

    public Task<long> SaveAsync(AutomationRule rule, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            var now = Stamp(DateTimeOffset.Now);
            cmd.CommandText = rule.Id == 0
                ? """
                  INSERT INTO outfit_automation (outfit_id, profile_id, trigger, jobs_json, enabled, apply_on_login, defer_combat, respect_manual, priority, created_at, updated_at)
                  VALUES ($outfit, $profile, $trigger, $jobs, $enabled, $login, $combat, $manual, $priority, $now, $now) RETURNING id;
                  """
                : """
                  UPDATE outfit_automation SET outfit_id = $outfit, profile_id = $profile, trigger = $trigger, jobs_json = $jobs, enabled = $enabled,
                      apply_on_login = $login, defer_combat = $combat, respect_manual = $manual, priority = $priority, updated_at = $now
                  WHERE id = $id RETURNING id;
                  """;
            cmd.Parameters.AddWithValue("$id", rule.Id);
            cmd.Parameters.AddWithValue("$outfit", rule.OutfitId);
            cmd.Parameters.AddWithValue("$profile", (object?)rule.ProfileId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$trigger", (int)rule.Trigger);
            cmd.Parameters.AddWithValue("$jobs", JsonSerializer.Serialize(rule.JobIds.Distinct().Order().ToList()));
            cmd.Parameters.AddWithValue("$enabled", rule.Enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$login", rule.ApplyOnLogin ? 1 : 0);
            cmd.Parameters.AddWithValue("$combat", rule.DeferInCombat ? 1 : 0);
            cmd.Parameters.AddWithValue("$manual", rule.RespectManual ? 1 : 0);
            cmd.Parameters.AddWithValue("$priority", rule.Priority);
            cmd.Parameters.AddWithValue("$now", now);
            return cmd.ExecuteScalar() is long v ? v : throw new InvalidOperationException($"Automation rule {rule.Id} does not exist.");
        }, ct);

    public Task DeleteAsync(long id, CancellationToken ct = default)
        => Task.Run(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DELETE FROM outfit_automation WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }, ct);

    private static string Stamp(DateTimeOffset t) => t.ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset Parse(string s) => DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
