using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;
using Wardrobe.Core.Classification;
using Wardrobe.Core.Formats.Penumbra;

namespace Wardrobe.Database.Tests;

public sealed class AnalysisStoreTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("wardrobe-analysis-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private (WardrobeDatabase Db, SqliteLibraryStore Store) Create()
    {
        var db = new WardrobeDatabase(Path.Combine(dir.FullName, "wardrobe.db"));
        db.Initialize();
        return (db, new SqliteLibraryStore(db));
    }

    private static ModAnalysis Analysis(string mod, params string[] paths)
    {
        var contents = new ModContents(new ModId(mod), $"fp-{mod}-{paths.Length}", 4,
        [
            new ModOptionContents(null, null, paths.Select(p => new ResourceRedirect(p, "file", RedirectKind.File)).ToList(), new Dictionary<string, int> { ["Eqdp"] = 1 }),
        ]);
        return ModAnalyzer.Analyze(contents);
    }

    private static IndexedMod Indexed(string mod) => new(new ModId(mod), mod, null, null, null, null, null, []);

    private static long Count(WardrobeDatabase db, string table)
    {
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM {table};";
        return (long)cmd.ExecuteScalar()!;
    }

    [Fact]
    public async Task Ring_models_list_every_hand_a_mod_has_files_for()
    {
        var (db, store) = Create();
        using var _ = db;
        await store.ApplyFullScanAsync([Indexed("both"), Indexed("left"), Indexed("top"), Indexed("gone")], 0, DateTimeOffset.Now, Ct);
        await store.SaveAnalysesAsync(
        [
            Analysis("both", "chara/accessory/a0053/model/c0101a0053_rir.mdl", "chara/accessory/a0053/model/c0101a0053_ril.mdl",
                "chara/accessory/a0053/material/v0001/mt_c0101a0053_ril_a.mtrl"),
            Analysis("left", "chara/accessory/a0053/model/c0101a0053_ril.mdl"),
            Analysis("top", "chara/equipment/e0100/model/c0101e0100_top.mdl"),
            Analysis("gone", "chara/accessory/a0099/model/c0101a0099_rir.mdl"),
        ], Ct);
        await store.ApplyIncrementalAsync([], [new ModId("gone")], 0, DateTimeOffset.Now, Ct);

        var rings = await store.GetRingModelsAsync(Ct);
        Assert.Equal(["a0053 ril", "a0053 rir"], rings[new ModId("both")].Select(k => k.ToString()));
        Assert.Equal(["a0053 ril"], rings[new ModId("left")].Select(k => k.ToString()));
        Assert.Equal(2, rings.Count);
    }

    [Fact]
    public async Task User_categories_are_added_kept_by_sync_and_deleted_with_their_children_and_assignments()
    {
        var (db, store) = Create();
        using var _ = db;
        await store.SyncCategoriesAsync(Taxonomy.BuiltIn, Ct);
        await store.ApplyFullScanAsync([Indexed("a")], 0, DateTimeOffset.Now, Ct);
        await store.AddUserCategoryAsync(new CategoryDefinition("clothing/tops/u-hoodies", "Hoodies", "clothing/tops", 900), Ct);
        await store.AddUserCategoryAsync(new CategoryDefinition("clothing/tops/u-hoodies/u-zip", "Zip hoodies", "clothing/tops/u-hoodies", 901), Ct);
        var edits = new SqliteUserEditStore(db);
        await edits.SetCategoryEditAsync(new ModId("a"), "clothing/tops/u-zip-placeholder", true, Ct);
        await edits.SetCategoryEditAsync(new ModId("a"), "clothing/tops/u-hoodies/u-zip", true, Ct);
        await store.SyncCategoriesAsync(Taxonomy.BuiltIn, Ct);
        Assert.Equal(Taxonomy.BuiltIn.Count + 2, (await store.GetCategoriesAsync(Ct)).Count);

        Assert.Equal(0, await store.DeleteUserCategoryAsync("clothing/tops", Ct)); // built-in: never deleted
        Assert.Equal(2, await store.DeleteUserCategoryAsync("clothing/tops/u-hoodies", Ct));

        var all = await store.GetCategoriesAsync(Ct);
        Assert.Equal(Taxonomy.BuiltIn.Count, all.Count);
        var left = (await edits.GetUserEditsAsync(Ct))[new ModId("a")].Categories.Select(e => e.CategoryKey).ToList();
        Assert.Equal(["clothing/tops/u-zip-placeholder"], left);
    }

    [Fact]
    public async Task Categories_sync_is_idempotent_and_keeps_user_categories()
    {
        var (db, store) = Create();
        using var _ = db;
        await store.SyncCategoriesAsync(Taxonomy.BuiltIn, Ct);
        using (var c = db.Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "INSERT INTO categories VALUES ('user/cottagecore', 'Cottagecore', NULL, 999, 0);";
            cmd.ExecuteNonQuery();
        }

        await store.SyncCategoriesAsync(Taxonomy.BuiltIn, Ct);
        var all = await store.GetCategoriesAsync(Ct);
        Assert.Equal(Taxonomy.BuiltIn.Count + 1, all.Count);
        Assert.Contains(all, c => c.Key == "user/cottagecore");
    }

    [Fact]
    public async Task Saving_analysis_stores_files_resources_and_claims_and_replaces_on_resave()
    {
        var (db, store) = Create();
        using var _ = db;
        await store.ApplyFullScanAsync([Indexed("a")], 0, DateTimeOffset.Now, Ct);

        await store.SaveAnalysesAsync([Analysis("a", "chara/equipment/e0001/model/c0201e0001_top.mdl", @"Chara\Equipment\E0001\Model\C0201E0001_DWN.mdl")], Ct);
        Assert.Equal(2, Count(db, "mod_files"));
        Assert.Equal(2, Count(db, "game_resources"));
        Assert.Equal($"A{ResourceClassifier.Version}B{MetadataClassifier.Version}C{CompatibilityAnalyzer.Version}:Gnone:fp-a-2", (await store.GetAnalysisFingerprintsAsync(Ct))[new ModId("a")]);
        var claims = (await store.GetClassificationsAsync(Ct))[new ModId("a")];
        Assert.Contains(claims, c => c.CategoryKey == "clothing/tops" && c.IsPrimary && c.Evidence.Count > 0);

        await store.SaveAnalysesAsync([Analysis("a", "chara/human/c0201/obj/hair/h0001/model/c0201h0001_hir.mdl")], Ct);
        Assert.Equal(1, Count(db, "mod_files"));
        Assert.Equal(["appearance/hair"], (await store.GetClassificationsAsync(Ct))[new ModId("a")].Select(c => c.CategoryKey));
    }

    [Fact]
    public async Task Analysis_for_unknown_mod_is_ignored()
    {
        var (db, store) = Create();
        using var _ = db;
        await store.SaveAnalysesAsync([Analysis("ghost", "vfx/a.avfx")], Ct);
        Assert.Equal(0, Count(db, "mod_files"));
    }

    [Fact]
    public async Task Removed_mods_drop_out_of_classifications_but_keep_their_rows()
    {
        var (db, store) = Create();
        using var _ = db;
        await store.ApplyFullScanAsync([Indexed("a"), Indexed("b")], 0, DateTimeOffset.Now, Ct);
        await store.SaveAnalysesAsync([Analysis("a", "vfx/x.avfx"), Analysis("b", "vfx/y.avfx")], Ct);
        await store.ApplyFullScanAsync([Indexed("a")], 0, DateTimeOffset.Now, Ct);

        Assert.Equal([new ModId("a")], (await store.GetClassificationsAsync(Ct)).Keys);
        Assert.Equal(2, Count(db, "mod_classifications"));
    }

    [Fact]
    public async Task Upgrade_from_v2_keeps_existing_mods()
    {
        var path = Path.Combine(dir.FullName, "wardrobe.db");
        using (var v2 = new WardrobeDatabase(path, Migrations.All.Where(m => m.Version <= 2).ToList()))
        {
            v2.Initialize();
            await new SqliteLibraryStore(v2).ApplyFullScanAsync([Indexed("kept")], 0, DateTimeOffset.Now, Ct);
        }

        using var v3 = new WardrobeDatabase(path);
        var d = v3.Initialize();
        Assert.Equal(Migrations.All.Max(m => m.Version), d.SchemaVersion);
        Assert.NotNull(d.BackupCreated);
        Assert.Single(await new SqliteLibraryStore(v3).GetModsAsync(ct: Ct));
    }

    /// <summary>Opt-in: full pipeline on a real library into a temporary database, with timing.</summary>
    [Fact]
    public async Task Real_library_end_to_end()
    {
        var root = Environment.GetEnvironmentVariable("WARDROBE_LIBRARY_PATH");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(root) || !Directory.Exists(root), "WARDROBE_LIBRARY_PATH not set.");

        var (db, store) = Create();
        using var _ = db;
        var sw = Stopwatch.StartNew();
        var analyses = Directory.EnumerateDirectories(root!)
            .Select(d => PenumbraContentsReader.TryReadFromDirectory(d, new ModId(Path.GetFileName(d))))
            .Where(c => c is not null)
            .Select(c => ModAnalyzer.Analyze(c!))
            .ToList();
        var analyzeTime = sw.Elapsed;

        await store.ApplyFullScanAsync(analyses.Select(a => Indexed(a.Mod.Directory)).ToList(), 0, DateTimeOffset.Now, Ct);
        sw.Restart();
        await store.SaveAnalysesAsync(analyses, Ct);
        var saveTime = sw.Elapsed;
        sw.Restart();
        var claims = await store.GetClassificationsAsync(Ct);
        var loadTime = sw.Elapsed;

        var message = $"{analyses.Count} mods, {Count(db, "mod_files")} files, {Count(db, "game_resources")} resources; " +
            $"analyse {analyzeTime.TotalMilliseconds:0} ms, save {saveTime.TotalMilliseconds:0} ms, load {loadTime.TotalMilliseconds:0} ms, " +
            $"db {new FileInfo(db.Path).Length / 1024} KB";
        TestContext.Current.SendDiagnosticMessage(message);
        if (Environment.GetEnvironmentVariable("WARDROBE_REPORT_PATH") is { Length: > 0 } report)
            File.WriteAllText(report, message);
        Assert.Equal(analyses.Count, claims.Count);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { dir.Delete(recursive: true); } catch (IOException) { }
    }
}

public sealed class AffectedItemStoreTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("wardrobe-affected-");

    [Fact]
    public async Task Affected_items_round_trip_and_are_replaced_on_reanalysis()
    {
        var ct = TestContext.Current.CancellationToken;
        using var db = new WardrobeDatabase(Path.Combine(dir.FullName, "w.db"));
        db.Initialize();
        var store = new SqliteLibraryStore(db);
        await store.ApplyFullScanAsync([new IndexedMod(new ModId("m"), "m", null, null, null, null, null, [])], 0, DateTimeOffset.Now, ct);

        ModAnalysis A(params AffectedItem[] items) => new(new ModId("m"), $"fp{items.Length}",
            new ModContents(new ModId("m"), "x", 4, []), new Dictionary<string, GameResource>(), [], items);

        await store.SaveAnalysesAsync([A(new AffectedItem(Contracts.GameData.GameEntityKind.Minion, 200, "Chigoe larva", "m8009"), new AffectedItem(Contracts.GameData.GameEntityKind.Item, 1, "Parka", "e9071 top"))], ct);
        var stored = (await store.GetAffectedItemsAsync(ct))[new ModId("m")];
        Assert.Equal(["Parka", "Chigoe larva"], stored.Select(i => i.Name));

        await store.SaveAnalysesAsync([A(new AffectedItem(Contracts.GameData.GameEntityKind.Mount, 5, "Hybodus", "m0651"))], ct);
        Assert.Equal(["Hybodus"], (await store.GetAffectedItemsAsync(ct))[new ModId("m")].Select(i => i.Name));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { dir.Delete(recursive: true); } catch (IOException) { }
    }
}

public sealed class DerivedTagStoreTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("wardrobe-tags-");

    [Fact]
    public async Task Tags_round_trip_and_are_replaced_on_reanalysis()
    {
        var ct = TestContext.Current.CancellationToken;
        using var db = new WardrobeDatabase(Path.Combine(dir.FullName, "w.db"));
        db.Initialize();
        var store = new SqliteLibraryStore(db);
        await store.ApplyFullScanAsync([new IndexedMod(new ModId("m"), "m", null, null, null, null, null, [])], 0, DateTimeOffset.Now, ct);

        ModAnalysis A(params DerivedTag[] tags) => new(new ModId("m"), $"fp{tags.Length}",
            new ModContents(new ModId("m"), "x", 4, []), new Dictionary<string, GameResource>(), [], [], tags);

        await store.SaveAnalysesAsync([A(new DerivedTag("body:bibo+", 0.85, "B:metadata", ["Mod name \"x\" mentions \"Bibo+\""]), new DerivedTag("body:yab", 0.5, "B:metadata", ["d"]))], ct);
        Assert.Equal(["body:bibo+", "body:yab"], (await store.GetTagsAsync(ct))[new ModId("m")].Select(t => t.Tag));

        await store.SaveAnalysesAsync([A(new DerivedTag("feature:scales", 0.85, "B:metadata", ["e"]))], ct);
        Assert.Equal(["feature:scales"], (await store.GetTagsAsync(ct))[new ModId("m")].Select(t => t.Tag));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { dir.Delete(recursive: true); } catch (IOException) { }
    }
}
