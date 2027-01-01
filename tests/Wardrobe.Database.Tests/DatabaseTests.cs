using Microsoft.Data.Sqlite;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;

namespace Wardrobe.Database.Tests;

public sealed class DatabaseTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("wardrobe-db-");
    private string DbPath => Path.Combine(dir.FullName, "wardrobe.db");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IndexedMod Mod(string dir, string name, string? author = null, params string[] tags)
        => new(new ModId(dir), name, Guid.NewGuid(), author, "1.0", null, $"{name} description", tags);

    private (WardrobeDatabase Db, SqliteLibraryStore Store) Create(IReadOnlyList<Migration>? migrations = null)
    {
        var db = new WardrobeDatabase(DbPath, migrations);
        db.Initialize();
        return (db, new SqliteLibraryStore(db));
    }

    [Fact]
    public void Initialize_creates_schema_with_fts5()
    {
        using var db = new WardrobeDatabase(DbPath);
        var d = db.Initialize();
        Assert.True(d.Fts5Available);
        Assert.Equal(Migrations.All.Max(m => m.Version), d.SchemaVersion);
        Assert.Empty(d.SkippedMigrations);
        Assert.Null(d.BackupCreated);
        using var c = db.Open();
        Assert.True(db.HasTable(c, "mods"));
        Assert.True(db.HasTable(c, "mods_fts"));
        Assert.True(db.HasTable(c, "user_overrides"));
    }

    [Fact]
    public void Initialize_is_idempotent_and_does_not_back_up_when_nothing_changes()
    {
        using (var db = new WardrobeDatabase(DbPath)) db.Initialize();
        using var again = new WardrobeDatabase(DbPath);
        var d = again.Initialize();
        Assert.Null(d.BackupCreated);
        Assert.Equal(Migrations.All.Max(m => m.Version), d.SchemaVersion);
    }

    [Fact]
    public void Upgrading_an_existing_database_creates_a_backup_first()
    {
        using (var db = new WardrobeDatabase(DbPath, Migrations.All.Take(1).ToList())) db.Initialize();
        using var upgraded = new WardrobeDatabase(DbPath);
        var d = upgraded.Initialize();
        Assert.NotNull(d.BackupCreated);
        Assert.True(File.Exists(d.BackupCreated));
        Assert.Equal(Migrations.All.Max(m => m.Version), d.SchemaVersion);
    }

    [Fact]
    public void Failing_migration_rolls_back_and_leaves_version_unchanged()
    {
        var broken = Migrations.All.Append(new Migration(99, "broken", "CREATE TABLE ok_part(x); THIS IS NOT SQL;")).ToList();
        using var db = new WardrobeDatabase(DbPath, broken);
        Assert.ThrowsAny<SqliteException>(() => db.Initialize());
        using var c = db.Open();
        Assert.False(db.HasTable(c, "ok_part"));
        using var check = new WardrobeDatabase(DbPath);
        Assert.Equal(Migrations.All.Max(m => m.Version), check.Initialize().SchemaVersion);
    }

    [Fact]
    public async Task Full_scan_inserts_then_marks_missing_mods_removed_without_deleting()
    {
        var (db, store) = Create();
        using var _ = db;

        var first = await store.ApplyFullScanAsync([Mod("a", "Alpha"), Mod("b", "Beta")], 0, DateTimeOffset.Now, Ct);
        Assert.Equal(2, first.Discovered);
        Assert.Equal(0, first.Removed);

        var second = await store.ApplyFullScanAsync([Mod("a", "Alpha v2")], 0, DateTimeOffset.Now, Ct);
        Assert.Equal(1, second.Removed);

        var active = await store.GetModsAsync(ct: Ct);
        Assert.Equal(["Alpha v2"], active.Select(m => m.Mod.Name));
        var all = await store.GetModsAsync(includeRemoved: true, Ct);
        Assert.Equal(2, all.Count);
        Assert.NotNull(all.Single(m => m.Mod.Id.Directory == "b").RemovedAt);
    }

    [Fact]
    public async Task Reappearing_mod_is_restored_and_keeps_first_seen()
    {
        var (db, store) = Create();
        using var _ = db;
        await store.ApplyFullScanAsync([Mod("a", "Alpha")], 0, DateTimeOffset.Now, Ct);
        var firstSeen = (await store.GetModsAsync(ct: Ct)).Single().FirstSeen;

        await store.ApplyFullScanAsync([], 0, DateTimeOffset.Now, Ct);
        await store.ApplyFullScanAsync([Mod("a", "Alpha")], 0, DateTimeOffset.Now, Ct);

        var m = (await store.GetModsAsync(ct: Ct)).Single();
        Assert.Null(m.RemovedAt);
        Assert.Equal(firstSeen, m.FirstSeen);
    }

    [Fact]
    public async Task Mod_folder_names_are_case_insensitive()
    {
        var (db, store) = Create();
        using var _ = db;
        await store.ApplyFullScanAsync([Mod("Some Mod", "x")], 0, DateTimeOffset.Now, Ct);
        await store.ApplyIncrementalAsync([Mod("some mod", "y")], [], 0, DateTimeOffset.Now, Ct);
        Assert.Single(await store.GetModsAsync(ct: Ct));
    }

    [Fact]
    public async Task A_folder_renamed_only_in_case_keeps_its_row_under_the_new_name()
    {
        var (db, store) = Create();
        using var _ = db;
        await store.ApplyFullScanAsync([Mod("Some Mod", "x")], 0, DateTimeOffset.Now, Ct);
        await store.ApplyIncrementalAsync([Mod("some mod", "x")], [new ModId("Some Mod")], 0, DateTimeOffset.Now, Ct);
        Assert.Equal("some mod", Assert.Single(await store.GetModsAsync(ct: Ct)).Mod.Id.Directory);
    }

    [Fact]
    public async Task User_overrides_survive_rescans_and_removal()
    {
        var (db, store) = Create();
        using var _ = db;
        await store.ApplyFullScanAsync([Mod("a", "Alpha")], 0, DateTimeOffset.Now, Ct);
        using (var c = db.Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "INSERT INTO user_overrides(mod_id, field, value, updated_at) SELECT id, 'category', 'Hair', 'now' FROM mods WHERE mod_dir = 'a';";
            cmd.ExecuteNonQuery();
        }

        await store.ApplyFullScanAsync([Mod("a", "Alpha renamed")], 0, DateTimeOffset.Now, Ct);
        await store.ApplyFullScanAsync([], 0, DateTimeOffset.Now, Ct);
        await store.ApplyFullScanAsync([Mod("a", "Alpha")], 0, DateTimeOffset.Now, Ct);

        using var c2 = db.Open();
        using var q = c2.CreateCommand();
        q.CommandText = "SELECT value FROM user_overrides;";
        Assert.Equal("Hair", q.ExecuteScalar());
    }

    [Fact]
    public async Task Incremental_touches_only_given_mods()
    {
        var (db, store) = Create();
        using var _ = db;
        await store.ApplyFullScanAsync([Mod("a", "Alpha"), Mod("b", "Beta")], 0, DateTimeOffset.Now, Ct);
        var r = await store.ApplyIncrementalAsync([Mod("c", "Gamma")], [new ModId("a")], 0, DateTimeOffset.Now, Ct);
        Assert.Equal(1, r.Removed);
        Assert.Equal(["Beta", "Gamma"], (await store.GetModsAsync(ct: Ct)).Select(m => m.Mod.Name));
    }

    [Fact]
    public async Task Search_matches_name_author_and_tags_by_prefix_and_follows_updates()
    {
        var (db, store) = Create();
        using var _ = db;
        await store.ApplyFullScanAsync(
        [
            Mod("a", "Lunar Regalia Dress", "Nyxxie", "dress", "gothic"),
            Mod("b", "Cat Ear Piercings", "Punk", "earrings"),
            Mod("c", "Demure Hair", "Odette", "hair"),
        ], 0, DateTimeOffset.Now, Ct);

        Assert.Equal(["a"], (await store.SearchAsync("lun", ct: Ct)).Select(i => i.Directory));
        Assert.Equal(["b"], (await store.SearchAsync("punk", ct: Ct)).Select(i => i.Directory));
        Assert.Equal(["a"], (await store.SearchAsync("goth dress", ct: Ct)).Select(i => i.Directory));
        Assert.Empty(await store.SearchAsync("gothic hair", ct: Ct));

        await store.ApplyIncrementalAsync([Mod("c", "Demure Hair", "Odette", "hair", "gothic")], [], 0, DateTimeOffset.Now, Ct);
        Assert.Equal(["c"], (await store.SearchAsync("gothic hair", ct: Ct)).Select(i => i.Directory));

        await store.ApplyIncrementalAsync([], [new ModId("a")], 0, DateTimeOffset.Now, Ct);
        Assert.DoesNotContain(new ModId("a"), await store.SearchAsync("lunar", ct: Ct));
    }

    [Theory]
    [InlineData("   ", null)]
    [InlineData("\"", "\"\"\"\"*")]
    [InlineData("a OR b", "\"a\"* \"OR\"* \"b\"*")]
    [InlineData("x\"y NEAR(", "\"x\"\"y\"* \"NEAR(\"*")]
    public void Fts_query_never_passes_user_syntax_through(string input, string? expected)
        => Assert.Equal(expected, SqliteLibraryStore.ToFtsQuery(input));

    [Fact]
    public async Task Hostile_search_input_does_not_throw()
    {
        var (db, store) = Create();
        using var _ = db;
        await store.ApplyFullScanAsync([Mod("a", "Alpha")], 0, DateTimeOffset.Now, Ct);
        foreach (var q in new[] { "\"", "*", "a\" OR \"", "NEAR(a b)", "-x", "col:val", "^", "'; DROP TABLE mods; --" })
            await store.SearchAsync(q, ct: Ct);
        Assert.Single(await store.GetModsAsync(ct: Ct));
    }

    [Fact]
    public async Task Scan_history_records_last_scan()
    {
        var (db, store) = Create();
        using var _ = db;
        Assert.Null(await store.GetLastScanAsync(Ct));
        await store.ApplyFullScanAsync([Mod("a", "Alpha")], 1, DateTimeOffset.Now, Ct);
        var s = await store.GetLastScanAsync(Ct);
        Assert.Equal(ScanKind.Full, s!.Kind);
        Assert.Equal(1, s.Failed);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { dir.Delete(recursive: true); } catch (IOException) { }
    }
}

public sealed class BackupDiscoveryTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("wardrobe-bak-");

    [Fact]
    public void Latest_backup_is_found_after_upgrade_in_a_previous_session()
    {
        var path = Path.Combine(dir.FullName, "wardrobe.db");
        using (var v1 = new WardrobeDatabase(path, Migrations.All.Take(1).ToList())) v1.Initialize();
        using (var upgrade = new WardrobeDatabase(path)) Assert.NotNull(upgrade.Initialize().BackupCreated);

        using var later = new WardrobeDatabase(path);
        Assert.Null(later.Initialize().BackupCreated);
        Assert.StartsWith("wardrobe.db.pre-v2.", later.LatestBackup());
        var rows = later.GetDiagnostics(out _)!;
        Assert.Contains(rows, r => r.Key == "Latest backup on disk" && r.Value.StartsWith("wardrobe.db.pre-v2."));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { dir.Delete(recursive: true); } catch (IOException) { }
    }
}
