using LiteDB;
using Wardrobe.Contracts.Engine;
using Wardrobe.Core.Formats.Penumbra;
using Wardrobe.Core.Library;

namespace Wardrobe.Core.Tests;

public sealed class PenumbraLocalDataTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("wardrobe-litedb-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Document shape copied from the user's Penumbra 1.7.2.1 mod_data.db (field names and types only).</summary>
    private static BsonDocument Doc(string id, bool fav = false, string note = "", string[]? tags = null, long? imported = 1789855031308)
    {
        var d = new BsonDocument
        {
            ["_id"] = id,
            ["LastConfigEdit"] = 1789920645185L,
            ["Favorite"] = fav,
            ["IgnorePages"] = false,
            ["Note"] = note,
            ["LocalTags"] = new BsonArray((tags ?? []).Select(t => new BsonValue(t))),
            ["PreferredChangedItems"] = new BsonArray(),
            ["Folder"] = "Body/Hair/Short",
        };
        if (imported is { } i)
            d["ImportDate"] = i;
        return d;
    }

    private string CreateDb(params BsonDocument[] docs)
    {
        var path = Path.Combine(dir.FullName, "mod_data.db");
        using var db = new LiteDatabase(path);
        db.GetCollection("PresetData");
        db.GetCollection("LocalModData").InsertBulk(docs);
        return path;
    }

    [Fact]
    public void Parses_notes_tags_favourites_and_import_dates()
    {
        var path = CreateDb(
            Doc("Plain"),
            Doc("Fav", fav: true, note: "my go-to", tags: [" summer ", "", "gpose"]),
            Doc("NoDate", imported: null));

        var data = PenumbraLocalDataReader.ReadFile(path).ToDictionary(d => d.Mod.Directory);

        Assert.Equal(3, data.Count);
        Assert.Equal((false, null, 0), (data["Plain"].Favorite, data["Plain"].Note, data["Plain"].LocalTags.Count));
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1789855031308), data["Plain"].ImportDate);
        Assert.True(data["Fav"].Favorite);
        Assert.Equal("my go-to", data["Fav"].Note);
        Assert.Equal(["summer", "gpose"], data["Fav"].LocalTags);
        Assert.Null(data["NoDate"].ImportDate);
    }

    [Fact]
    public void Copy_is_read_while_the_original_is_open_and_the_copy_is_removed()
    {
        var path = CreateDb(Doc("A", fav: true));
        var temp = Path.Combine(dir.FullName, "tmp");
        var before = File.ReadAllBytes(path);

        using (var penumbra = new LiteDatabase(new ConnectionString { Filename = path, Connection = ConnectionType.Direct }))
        {
            penumbra.GetCollection("LocalModData").Count(); // hold the file open like Penumbra does
            var data = PenumbraLocalDataReader.ReadCopy(path, temp);
            Assert.True(Assert.Single(data).Favorite);
        }

        Assert.Empty(Directory.EnumerateFileSystemEntries(temp));
        Assert.Equal(before, File.ReadAllBytes(path)); // original never modified
    }

    [Fact]
    public void Missing_collection_returns_nothing_and_bad_ids_are_skipped()
    {
        var path = Path.Combine(dir.FullName, "empty.db");
        using (var db = new LiteDatabase(path))
            db.GetCollection("PresetData").Insert(new BsonDocument { ["_id"] = 1 });
        Assert.Empty(PenumbraLocalDataReader.ReadFile(path));

        Assert.Null(PenumbraLocalDataReader.Parse(new BsonDocument { ["_id"] = 5 }));
    }

    [Fact]
    public async Task Report_summarises_local_data_for_installed_mods_only()
    {
        var engine = new FakeEngine();
        var store = new RecordingStore();
        using var lib = new ModLibraryService(engine);
        using var sync = new LibrarySyncService(engine, lib, new LibraryIndexer(engine, store));
        using var index = new CategoryIndex(store, sync);
        await index.ReloadAsync(Ct);

        IReadOnlyList<ModRow> mods = [new(new ModId("a"), "A", true, 0, false, true), new(new ModId("b"), "B", false, 0, false, true)];
        IReadOnlyList<ModLocalData> local =
        [
            new(new ModId("a"), "note", ["x"], true, DateTimeOffset.FromUnixTimeMilliseconds(2_000)),
            new(new ModId("b"), null, [], false, DateTimeOffset.FromUnixTimeMilliseconds(3_000)),
            new(new ModId("deleted"), "old", [], true, null),
        ];

        var r = LibraryReportBuilder.Build(mods, index, [], null, null, 0, DateTimeOffset.Now, local);

        var l = r.PenumbraLocal!;
        Assert.Equal((3, 2, 1, 1, 1), (l.Entries, l.ForInstalledMods, l.Favorites, l.WithNotes, l.WithTags));
        Assert.Equal("A", Assert.Single(l.Rows).Name);
        Assert.Equal(["B", "A"], l.RecentImports.Select(i => i.Name));
        Assert.Contains("1 favourites", LibraryReportText.Format(r));

        var unavailable = LibraryReportBuilder.Build(mods, index, [], null, null, 0, DateTimeOffset.Now, null, "Penumbra's mod_data.db was not found.");
        Assert.Equal("Penumbra's mod_data.db was not found.", unavailable.PenumbraLocalUnavailable);
    }

    public void Dispose()
    {
        try { dir.Delete(recursive: true); } catch (IOException) { }
    }
}
