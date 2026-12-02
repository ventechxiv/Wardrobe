using Microsoft.Data.Sqlite;
using Wardrobe.Contracts.Library;

namespace Wardrobe.Database;

public sealed record DatabaseDiagnostics(
    string Path,
    string SqliteVersion,
    bool Fts5Available,
    int SchemaVersion,
    IReadOnlyList<int> SkippedMigrations,
    string? BackupCreated);

/// <summary>
/// Owns the SQLite file: opening, migrations, backups and diagnostics.
/// All methods are synchronous and must be called off the framework thread.
/// </summary>
public sealed class WardrobeDatabase : IDisposable, IStorageDiagnostics
{
    public string? InitializationError { get; private set; }

    /// <summary>Initialize, capturing failure instead of throwing (e.g. native SQLite failed to load).</summary>
    public DatabaseDiagnostics? TryInitialize()
    {
        try
        {
            InitializationError = null;
            return Initialize();
        }
        catch (Exception ex)
        {
            InitializationError = $"{ex.GetType().Name}: {ex.GetBaseException().Message}";
            return null;
        }
    }

    public IReadOnlyList<KeyValuePair<string, string>>? GetDiagnostics(out string? error)
    {
        error = InitializationError;
        if (Diagnostics is not { } d)
            return null;
        return
        [
            new("Database file", d.Path),
            new("SQLite version", d.SqliteVersion),
            new("Full-text search (FTS5)", d.Fts5Available ? "available" : "NOT available"),
            new("Schema version", d.SchemaVersion.ToString()),
            new("Skipped migrations", d.SkippedMigrations.Count == 0 ? "none" : string.Join(", ", d.SkippedMigrations)),
            new("Backup this session", d.BackupCreated ?? "none (no schema upgrade needed)"),
            new("Latest backup on disk", LatestBackup() ?? "none"),
        ];
    }

    private readonly string connectionString;
    private readonly IReadOnlyList<Migration> migrations;

    public WardrobeDatabase(string path, IReadOnlyList<Migration>? migrations = null)
    {
        Path = System.IO.Path.GetFullPath(path);
        this.migrations = (migrations ?? Database.Migrations.All).OrderBy(m => m.Version).ToList();
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            ForeignKeys = true,
            // Pooling stays on; pools are cleared on Dispose so the file is released when the plugin unloads.
        }.ToString();
    }

    public string Path { get; }
    public DatabaseDiagnostics? Diagnostics { get; private set; }

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(connectionString);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA busy_timeout = 5000;";
        cmd.ExecuteNonQuery();
        return c;
    }

    /// <summary>Creates or upgrades the schema. Backs up an existing database before changing it.</summary>
    public DatabaseDiagnostics Initialize()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        using var c = Open();
        Exec(c, "PRAGMA journal_mode = WAL;");
        Exec(c, """
            CREATE TABLE IF NOT EXISTS schema_migrations (
                version     INTEGER PRIMARY KEY,
                name        TEXT NOT NULL,
                applied_at  TEXT NOT NULL
            );
            """);

        var fts5 = ProbeFts5(c);
        var applied = new HashSet<int>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT version FROM schema_migrations;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                applied.Add(r.GetInt32(0));
        }

        var toApply = migrations.Where(m => !applied.Contains(m.Version) && (!m.RequiresFts5 || fts5)).ToList();
        var skipped = migrations.Where(m => !applied.Contains(m.Version) && m.RequiresFts5 && !fts5).Select(m => m.Version).ToList();

        string? backup = null;
        if (toApply.Count > 0 && applied.Count > 0)
            backup = Backup(c, $"pre-v{toApply[0].Version}");

        foreach (var m in toApply)
        {
            using var tx = c.BeginTransaction();
            using (var cmd = c.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = m.Sql;
                cmd.ExecuteNonQuery();
            }

            using (var cmd = c.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO schema_migrations(version, name, applied_at) VALUES ($v, $n, $t);";
                cmd.Parameters.AddWithValue("$v", m.Version);
                cmd.Parameters.AddWithValue("$n", m.Name);
                cmd.Parameters.AddWithValue("$t", DateTimeOffset.Now.ToString("O"));
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
            applied.Add(m.Version);
        }

        Diagnostics = new DatabaseDiagnostics(
            Path,
            Scalar<string>(c, "SELECT sqlite_version();") ?? "?",
            fts5,
            applied.Count == 0 ? 0 : applied.Max(),
            skipped,
            backup);
        return Diagnostics;
    }

    public bool HasTable(SqliteConnection c, string name)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE name = $n;";
        cmd.Parameters.AddWithValue("$n", name);
        return cmd.ExecuteScalar() is not null;
    }

    /// <summary>Consistent copy of the live database (works in WAL mode). Returns the backup path.</summary>
    public string Backup(SqliteConnection c, string label)
    {
        var target = $"{Path}.{label}.{DateTime.Now:yyyyMMdd-HHmmss}.bak";
        using var cmd = c.CreateCommand();
        cmd.CommandText = "VACUUM INTO $p;";
        cmd.Parameters.AddWithValue("$p", target);
        cmd.ExecuteNonQuery();
        return target;
    }

    /// <summary>Newest backup next to the database file (created by <see cref="Backup"/>).</summary>
    public string? LatestBackup()
    {
        var dir = System.IO.Path.GetDirectoryName(Path);
        if (dir is null || !Directory.Exists(dir))
            return null;
        var latest = new DirectoryInfo(dir)
            .EnumerateFiles(System.IO.Path.GetFileName(Path) + ".*.bak")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault();
        return latest is null ? null : $"{latest.Name} ({latest.LastWriteTime:g}, {latest.Length / 1024} KB)";
    }

    private static bool ProbeFts5(SqliteConnection c)
    {
        try
        {
            Exec(c, "CREATE VIRTUAL TABLE temp.fts5_probe USING fts5(x); DROP TABLE temp.fts5_probe;");
            return true;
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    private static void Exec(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static T? Scalar<T>(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return (T?)cmd.ExecuteScalar();
    }

    public void Dispose() => SqliteConnection.ClearAllPools();
}
