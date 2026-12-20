namespace Wardrobe.Database.Tests;

public sealed class BackupPruningTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("wardrobe-backups-");
    private string DbPath => Path.Combine(dir.FullName, "wardrobe.db");

    private string Fake(string name)
    {
        var path = Path.Combine(dir.FullName, name);
        File.WriteAllText(path, "x");
        return path;
    }

    private string[] Names() => dir.EnumerateFiles().Select(f => f.Name).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void Keeps_the_newest_three_by_the_time_in_the_name_and_deletes_older_ones()
    {
        Fake("wardrobe.db.pre-v3.20261201-120856.bak");
        Fake("wardrobe.db.pre-v9.20261201-162432.bak");
        Fake("wardrobe.db.pre-v4.20261201-122411.bak");
        Fake("wardrobe.db.pre-v16.20261205-120953.bak");
        var justMade = Fake("wardrobe.db.pre-v17.20261205-154201.bak");
        // File times say nothing: the name's timestamp decides.
        File.SetLastWriteTimeUtc(Path.Combine(dir.FullName, "wardrobe.db.pre-v3.20261201-120856.bak"), DateTime.UtcNow.AddDays(1));

        using var db = new WardrobeDatabase(DbPath);
        var deleted = db.PruneBackups(justMade);

        Assert.Equal(2, deleted.Count);
        Assert.Equal(
            ["wardrobe.db.pre-v16.20261205-120953.bak", "wardrobe.db.pre-v17.20261205-154201.bak", "wardrobe.db.pre-v9.20261201-162432.bak"],
            Names());
    }

    [Fact]
    public void Never_deletes_the_backup_just_made_even_when_its_time_is_older()
    {
        Fake("wardrobe.db.pre-v5.20261210-100000.bak");
        Fake("wardrobe.db.pre-v6.20261211-100000.bak");
        Fake("wardrobe.db.pre-v7.20261212-100000.bak");
        var justMade = Fake("wardrobe.db.pre-v8.20261101-100000.bak"); // clock set back

        using var db = new WardrobeDatabase(DbPath, backupsToKeep: 2);
        db.PruneBackups(justMade);

        Assert.Equal(["wardrobe.db.pre-v7.20261212-100000.bak", "wardrobe.db.pre-v8.20261101-100000.bak"], Names());
    }

    [Fact]
    public void Never_touches_files_that_are_not_this_databases_backups()
    {
        string[] others =
        [
            "wardrobe.db",
            "wardrobe.db-wal",
            "other.db.pre-v2.20200101-000000.bak",
            "wardrobe.db.pre-v2.20200101-000000.bak.keep",
            "wardrobe.db.my backup.bak",
            "wardrobe.db.pre-v2.2020-01-01.bak",
            "notes.txt",
        ];
        foreach (var o in others)
            Fake(o);
        Fake("wardrobe.db.pre-v2.20200101-000000.bak");
        Fake("wardrobe.db.pre-v3.20200102-000000.bak");
        var justMade = Fake("wardrobe.db.pre-v4.20200103-000000.bak");

        using var db = new WardrobeDatabase(DbPath, backupsToKeep: 1);
        var deleted = db.PruneBackups(justMade).Select(Path.GetFileName).Order(StringComparer.Ordinal);

        Assert.Equal(["wardrobe.db.pre-v2.20200101-000000.bak", "wardrobe.db.pre-v3.20200102-000000.bak"], deleted);
        Assert.Equal(others.Append("wardrobe.db.pre-v4.20200103-000000.bak").Order(StringComparer.Ordinal), Names());
    }

    [Fact]
    public void An_upgrade_prunes_old_backups_and_keeps_the_new_one()
    {
        using (var db = new WardrobeDatabase(DbPath, Migrations.All.Take(1).ToList())) db.Initialize();
        Fake("wardrobe.db.pre-v1.20200101-000000.bak");
        Fake("wardrobe.db.pre-v1.20200102-000000.bak");
        Fake("wardrobe.db.pre-v1.20200103-000000.bak");

        using var upgraded = new WardrobeDatabase(DbPath);
        var made = upgraded.Initialize().BackupCreated;

        Assert.NotNull(made);
        Assert.True(File.Exists(made));
        var backups = Names().Where(n => n.EndsWith(".bak", StringComparison.Ordinal)).ToArray();
        Assert.Equal(3, backups.Length);
        Assert.Contains(Path.GetFileName(made), backups);
        Assert.DoesNotContain("wardrobe.db.pre-v1.20200101-000000.bak", backups);
    }

    [Fact]
    public void Keeping_fewer_than_one_backup_is_refused()
        => Assert.Throws<ArgumentOutOfRangeException>(() => new WardrobeDatabase(DbPath, backupsToKeep: 0));

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { dir.Delete(true); } catch (IOException) { }
    }
}
