using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;

namespace Wardrobe.Database;

/// <summary>Read-only report queries over the analysis tables.</summary>
public sealed class SqliteReportStore(WardrobeDatabase db) : ILibraryReportStore
{
    public Task<IReadOnlyList<FileOverlap>> GetFileOverlapsAsync(CancellationToken ct = default)
        => Task.Run<IReadOnlyList<FileOverlap>>(() =>
        {
            using var c = db.Open();
            using var cmd = c.CreateCommand();
            // ~0.3 s on 407 mods / 40k file rows (measured on a copy of the user's database).
            cmd.CommandText = """
                WITH f AS (
                    SELECT DISTINCT mf.mod_id, mf.game_path
                    FROM mod_files mf
                    JOIN mods m ON m.id = mf.mod_id
                    JOIN game_resources g ON g.path = mf.game_path
                    WHERE m.removed_at IS NULL AND g.domain <> 'Custom'
                ),
                totals AS (SELECT mod_id, COUNT(*) AS n FROM f GROUP BY mod_id)
                SELECT ma.mod_dir, mb.mod_dir, COUNT(*) AS shared, ta.n, tb.n, MIN(a.game_path)
                FROM f a
                JOIN f b ON b.game_path = a.game_path AND a.mod_id < b.mod_id
                JOIN mods ma ON ma.id = a.mod_id
                JOIN mods mb ON mb.id = b.mod_id
                JOIN totals ta ON ta.mod_id = a.mod_id
                JOIN totals tb ON tb.mod_id = b.mod_id
                GROUP BY a.mod_id, b.mod_id
                ORDER BY shared DESC, ma.mod_dir, mb.mod_dir;
                """;
            using var r = cmd.ExecuteReader();
            var list = new List<FileOverlap>();
            while (r.Read())
            {
                ct.ThrowIfCancellationRequested();
                list.Add(new FileOverlap(new ModId(r.GetString(0)), new ModId(r.GetString(1)), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4), r.GetString(5)));
            }

            return list;
        }, ct);
}
