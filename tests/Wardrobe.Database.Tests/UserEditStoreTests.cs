using Microsoft.Data.Sqlite;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;

namespace Wardrobe.Database.Tests;

public sealed class UserEditStoreTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("wardrobe-edits-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ModId M = new("m");

    private (WardrobeDatabase Db, SqliteLibraryStore Library, SqliteUserEditStore Edits) Create()
    {
        var db = new WardrobeDatabase(Path.Combine(dir.FullName, "w.db"));
        db.Initialize();
        return (db, new SqliteLibraryStore(db), new SqliteUserEditStore(db));
    }

    private static IndexedMod Indexed(string mod) => new(new ModId(mod), mod, null, null, null, null, null, []);

    private static ModAnalysis Analysis(string fp) => new(M, fp, new ModContents(M, "x", 4, []), new Dictionary<string, GameResource>(),
        [new CategoryClaim("clothing/bottoms/pants", 0.95, true, 3, "A:resources", ["e"])], [], [new DerivedTag("body:yab", 0.5, "B:metadata", ["d"])]);

    [Fact]
    public async Task Edits_round_trip_and_survive_rescans_and_reanalysis()
    {
        var (db, library, edits) = Create();
        using var _ = db;
        await library.ApplyFullScanAsync([Indexed("m")], 0, DateTimeOffset.Now, Ct);
        await library.SaveAnalysesAsync([Analysis("fp1")], Ct);

        await edits.SetCategoryEditAsync(M, "clothing/bottoms/skirts", true, Ct);
        await edits.SetCategoryEditAsync(M, "clothing/bottoms/pants", false, Ct);
        await edits.SetTagEditAsync(M, "  Favourite ", true, Ct);
        await edits.SetTagEditAsync(M, "body:yab", false, Ct);
        await edits.SetReviewedAsync(M, true, Ct);

        await library.ApplyFullScanAsync([Indexed("m")], 0, DateTimeOffset.Now, Ct);
        await library.SaveAnalysesAsync([Analysis("fp2")], Ct);

        var e = (await edits.GetUserEditsAsync(Ct))[M];
        Assert.Equal([("clothing/bottoms/pants", false), ("clothing/bottoms/skirts", true)], e.Categories.Select(c => (c.CategoryKey, c.Include)));
        Assert.Equal([("body:yab", false), ("favourite", true)], e.Tags.Select(t => (t.Tag, t.Include)));
        Assert.NotNull(e.ReviewedAt);
    }

    [Fact]
    public async Task Clearing_one_edit_and_reset_remove_only_user_data()
    {
        var (db, library, edits) = Create();
        using var _ = db;
        await library.ApplyFullScanAsync([Indexed("m")], 0, DateTimeOffset.Now, Ct);
        await library.SaveAnalysesAsync([Analysis("fp1")], Ct);

        await edits.SetCategoryEditAsync(M, "clothing/bottoms/skirts", true, Ct);
        await edits.SetCategoryEditAsync(M, "clothing/dresses", true, Ct);
        await edits.SetCategoryEditAsync(M, "clothing/dresses", null, Ct);
        Assert.Equal(["clothing/bottoms/skirts"], (await edits.GetUserEditsAsync(Ct))[M].Categories.Select(c => c.CategoryKey));

        await edits.SetReviewedAsync(M, true, Ct);
        await edits.ClearUserEditsAsync(M, Ct);
        Assert.False((await edits.GetUserEditsAsync(Ct)).ContainsKey(M));
        Assert.Single((await library.GetClassificationsAsync(Ct))[M]); // automatic analysis untouched
    }

    [Fact]
    public async Task Edits_of_a_removed_mod_are_kept_and_come_back_with_it()
    {
        var (db, library, edits) = Create();
        using var _ = db;
        await library.ApplyFullScanAsync([Indexed("m")], 0, DateTimeOffset.Now, Ct);
        await edits.SetTagEditAsync(M, "favourite", true, Ct);

        await library.ApplyFullScanAsync([], 0, DateTimeOffset.Now, Ct);
        Assert.False((await edits.GetUserEditsAsync(Ct)).ContainsKey(M));

        await library.ApplyFullScanAsync([Indexed("m")], 0, DateTimeOffset.Now, Ct);
        Assert.Equal(["favourite"], (await edits.GetUserEditsAsync(Ct))[M].Tags.Select(t => t.Tag));
    }

    [Fact]
    public async Task Editing_an_unknown_mod_fails_clearly()
    {
        var (db, _, edits) = Create();
        using var __ = db;
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => edits.SetReviewedAsync(new ModId("nope"), true, Ct));
        Assert.Contains("not in the library index", e.Message);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { dir.Delete(recursive: true); } catch (IOException) { }
    }
}

public sealed class ImportStoreTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("wardrobe-imports-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task History_round_trips_and_one_row_per_file_version()
    {
        using var db = new WardrobeDatabase(Path.Combine(dir.FullName, "w.db"));
        db.Initialize();
        var store = new SqliteImportStore(db);
        var path = Path.Combine(dir.FullName, "Downloads", "mod.pmp");
        var when = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

        var a = await store.GetOrAddAsync(path, 100, when, baseline: true, Ct);
        var again = await store.GetOrAddAsync(path, 100, when, baseline: false, Ct);
        Assert.Equal(a.Id, again.Id);
        Assert.True(again.Baseline);
        var redownload = await store.GetOrAddAsync(path, 120, when.AddHours(1), baseline: false, Ct);
        Assert.NotEqual(a.Id, redownload.Id);

        var result = new Wardrobe.Contracts.Imports.InspectionResult(Wardrobe.Contracts.Imports.PackageKind.Container, null,
            [new Wardrobe.Contracts.Imports.NestedPackage("x/a.pmp", 5)], null);
        await store.SaveInspectionAsync(a.Id, "abc", result, Wardrobe.Contracts.Imports.ImportState.NeedsChoice, null, Ct);
        await store.SetStateAsync(redownload.Id, Wardrobe.Contracts.Imports.ImportState.Ignored, "Ignored by you.", ct: Ct);

        var rows = (await store.GetRecentAsync(ct: Ct)).ToDictionary(r => r.Id);
        Assert.Equal("x/a.pmp", Assert.Single(rows[a.Id].Nested).EntryPath);
        Assert.Equal(when, rows[a.Id].LastWrite);
        Assert.Equal(Wardrobe.Contracts.Imports.ImportState.Ignored, rows[redownload.Id].State);
        Assert.Empty(await store.FindByHashAsync("abc", a.Id, Ct));
        Assert.True(await store.HasSeenFolderAsync(Path.Combine(dir.FullName, "Downloads"), Ct));
        Assert.False(await store.HasSeenFolderAsync(Path.Combine(dir.FullName, "Down"), Ct));
    }

    [Fact]
    public async Task Settings_round_trip()
    {
        using var db = new WardrobeDatabase(Path.Combine(dir.FullName, "s.db"));
        db.Initialize();
        var store = new SqliteImportStore(db);
        Assert.Null(await store.GetAsync("imports.folders", Ct));
        await store.SetAsync("imports.folders", "[1]", Ct);
        await store.SetAsync("imports.folders", "[2]", Ct);
        Assert.Equal("[2]", await store.GetAsync("imports.folders", Ct));
    }

    [Fact]
    public async Task Rapid_settings_writes_end_with_the_newest_value()
    {
        using var db = new WardrobeDatabase(Path.Combine(dir.FullName, "r.db"));
        db.Initialize();
        var store = new SqliteImportStore(db);
        for (var round = 0; round < 20; round++)
        {
            // Started without waiting, like UI changes in quick succession; the thread pool may run them in any order.
            var writes = Enumerable.Range(0, 50).Select(i => store.SetAsync("outfits.families", $"{round}:{i}", Ct)).ToList();
            await store.SetAsync("other", $"{round}", Ct);
            await Task.WhenAll(writes);
            Assert.Equal($"{round}:49", await store.GetAsync("outfits.families", Ct));
            Assert.Equal($"{round}", await store.GetAsync("other", Ct));
        }
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { dir.Delete(recursive: true); } catch (IOException) { }
    }
}

public sealed class OutfitStoreTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("wardrobe-outfits-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Outfits_round_trip_update_and_delete()
    {
        using var db = new WardrobeDatabase(Path.Combine(dir.FullName, "o.db"));
        db.Initialize();
        var store = new SqliteOutfitStore(db);
        var design = Guid.NewGuid();
        var outfit = new Wardrobe.Contracts.Outfits.Outfit(0, "Date night",
            [new Wardrobe.Contracts.Outfits.OutfitMod(new ModId("Skirt"), "Skirt", new Dictionary<string, IReadOnlyList<string>> { ["Length"] = ["Long", "Slit"] })],
            ["clothing"], design, "Evening", "note", DateTimeOffset.Now, DateTimeOffset.Now);

        var id = await store.SaveAsync(outfit, Ct);
        var loaded = Assert.Single(await store.GetAllAsync(Ct));
        Assert.Equal((id, "Date night", design, "Evening"), (loaded.Id, loaded.Name, loaded.DesignId, loaded.DesignName));
        Assert.Equal(["Long", "Slit"], Assert.Single(loaded.Mods).Options["Length"]);
        Assert.Equal(["clothing"], loaded.Scope);

        await store.SaveAsync(loaded with { Name = "Renamed", Mods = [], DesignId = null, DesignName = null }, Ct);
        var updated = Assert.Single(await store.GetAllAsync(Ct));
        Assert.Equal(("Renamed", 0, (Guid?)null), (updated.Name, updated.Mods.Count, updated.DesignId));

        await store.DeleteAsync(id, Ct);
        Assert.Empty(await store.GetAllAsync(Ct));
        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM outfit_mods;";
        Assert.Equal(0L, (long)cmd.ExecuteScalar()!);
    }

    [Fact]
    public async Task A_star_changes_nothing_else_about_an_outfit()
    {
        using var db = new WardrobeDatabase(Path.Combine(dir.FullName, "f.db"));
        db.Initialize();
        var store = new SqliteOutfitStore(db);
        var id = await store.SaveAsync(new Wardrobe.Contracts.Outfits.Outfit(0, "Gown",
            [new Wardrobe.Contracts.Outfits.OutfitMod(new ModId("Gown"), "Gown", new Dictionary<string, IReadOnlyList<string>>(), 3)],
            ["clothing"], null, null, "note", DateTimeOffset.Now, DateTimeOffset.Now), Ct);
        var before = Assert.Single(await store.GetAllAsync(Ct));

        await Task.Delay(20, Ct); // a rewritten date would differ
        await store.SetFavouriteAsync(id, true, Ct);
        var starred = Assert.Single(await store.GetAllAsync(Ct));
        Assert.True(starred.Favourite);
        Assert.Equal((before.UpdatedAt, "Gown", "note", 3), (starred.UpdatedAt, starred.Name, starred.Note, Assert.Single(starred.Mods).Priority));

        await store.SaveAsync(before with { Name = "Ball gown" }, Ct); // a save that read the outfit before the star click
        var renamed = Assert.Single(await store.GetAllAsync(Ct));
        Assert.Equal(("Ball gown", true), (renamed.Name, renamed.Favourite));

        await store.SetFavouriteAsync(id, false, Ct);
        var after = Assert.Single(await store.GetAllAsync(Ct));
        Assert.Equal((renamed.UpdatedAt, false), (after.UpdatedAt, after.Favourite));
    }

    [Fact]
    public async Task Snapshot_category_tags_picture_and_priorities_round_trip()
    {
        using var db = new WardrobeDatabase(Path.Combine(dir.FullName, "s.db"));
        db.Initialize();
        var store = new SqliteOutfitStore(db);
        const string look = """{"Equipment":{"Body":{"ItemId":5,"Apply":true}},"Materials":{"0103020F":{"Enabled":true}}}""";
        var parts = Wardrobe.Contracts.Outfits.LookParts.Equipment | Wardrobe.Contracts.Outfits.LookParts.AdvancedDyes | Wardrobe.Contracts.Outfits.LookParts.ModPriorities;
        var outfit = new Wardrobe.Contracts.Outfits.Outfit(0, "Winter",
            [new Wardrobe.Contracts.Outfits.OutfitMod(new ModId("Sweater"), "Sweater", new Dictionary<string, IReadOnlyList<string>>(), 42)],
            ["clothing"], null, null, null, DateTimeOffset.Now, DateTimeOffset.Now, null, "Casual", ["cozy", "winter"], "abc.png",
            new Wardrobe.Contracts.Outfits.OutfitSnapshot(Wardrobe.Contracts.Outfits.CaptureMode.FullCollection, parts, look, ["Sweater of Warmth"], "Main"), true);

        await store.SaveAsync(outfit, Ct);
        var loaded = Assert.Single(await store.GetAllAsync(Ct));
        Assert.Equal(("Casual", "abc.png", 42, true), (loaded.Category, loaded.ImageFile, Assert.Single(loaded.Mods).Priority, loaded.Favourite));
        Assert.Equal(["cozy", "winter"], loaded.Tags);
        var s = Assert.IsType<Wardrobe.Contracts.Outfits.OutfitSnapshot>(loaded.Snapshot);
        Assert.Equal((Wardrobe.Contracts.Outfits.CaptureMode.FullCollection, parts, look, "Main"), (s.Mode, s.Parts, s.GlamourerState, s.CollectionName));
        Assert.Equal(["Sweater of Warmth"], s.ChangedItems);

        // Outfits saved before v13 (no snapshot) still load, with nulls.
        await store.SaveAsync(loaded with { Snapshot = null, Tags = null, Category = null, ImageFile = null, Mods = [] }, Ct);
        var old = Assert.Single(await store.GetAllAsync(Ct));
        Assert.Equal((null, null, null, (Wardrobe.Contracts.Outfits.OutfitSnapshot?)null), (old.Category, old.Tags, old.ImageFile, old.Snapshot));
    }

    [Fact]
    public async Task Complete_appearance_snapshot_round_trips_and_legacy_rows_stay_legacy()
    {
        using var db = new WardrobeDatabase(Path.Combine(dir.FullName, "a.db"));
        db.Initialize();
        var store = new SqliteOutfitStore(db);
        var cats = Wardrobe.Contracts.Outfits.AppearanceCategory.Hair | Wardrobe.Contracts.Outfits.AppearanceCategory.Clothing;
        var appearance = new Wardrobe.Contracts.Outfits.ModAppearance(Wardrobe.Contracts.Outfits.AppearanceCategory.Hair,
            Wardrobe.Contracts.Outfits.ModEvidence.Verified, 3, ["chara/human/c1801/obj/hair/h0101/model/c1801h0101_hir.mdl"], "1.2");
        var profile = Guid.NewGuid();
        var body = new Wardrobe.Contracts.Outfits.BodyScaleSnapshot(Wardrobe.Contracts.Outfits.ExternalCapture.Complete, profile, "Tall",
            [new Wardrobe.Contracts.Outfits.BodyScaleTemplate(Guid.NewGuid(), "Legs", true, 4)], """{"Bones":{"j_asi_a_l":{}}}""", 1, "abc", null, DateTimeOffset.Now);
        var heels = new Wardrobe.Contracts.Outfits.HeelsSnapshot(Wardrobe.Contracts.Outfits.ExternalCapture.Complete, "{}", 0f, false, 0, null, DateTimeOffset.Now);
        var parts = Wardrobe.Contracts.Outfits.LookParts.EnabledMods | Wardrobe.Contracts.Outfits.LookParts.External;
        var outfit = new Wardrobe.Contracts.Outfits.Outfit(0, "Complete",
            [new Wardrobe.Contracts.Outfits.OutfitMod(new ModId("Hair"), "Hair", new Dictionary<string, IReadOnlyList<string>>(), 5, appearance),
             new Wardrobe.Contracts.Outfits.OutfitMod(new ModId("Old"), "Old", new Dictionary<string, IReadOnlyList<string>>())],
            ["clothing"], null, null, null, DateTimeOffset.Now, DateTimeOffset.Now,
            Snapshot: new Wardrobe.Contracts.Outfits.OutfitSnapshot(Wardrobe.Contracts.Outfits.CaptureMode.CompleteOutfit, parts, null, [], "Main",
                cats, body, heels, ["Example gap"]));

        await store.SaveAsync(outfit, Ct);
        var loaded = Assert.Single(await store.GetAllAsync(Ct));
        var hair = loaded.Mods.Single(m => m.Mod == new ModId("Hair")).Appearance!;
        Assert.Equal((appearance.Categories, appearance.Evidence, 3, "1.2"), (hair.Categories, hair.Evidence, hair.WinningFiles, hair.Version));
        Assert.Equal(appearance.SamplePaths, hair.SamplePaths);
        Assert.Null(loaded.Mods.Single(m => m.Mod == new ModId("Old")).Appearance);

        var s = loaded.Snapshot!;
        Assert.Equal((cats, parts, false), (s.Categories, s.Parts, s.IsLegacy));
        Assert.Equal((profile, "Tall", body.BonesJson, "abc"), (s.BodyScale!.ProfileId, s.BodyScale.ProfileName, s.BodyScale.BonesJson, s.BodyScale.Hash));
        Assert.Equal("Legs", Assert.Single(s.BodyScale.Templates).Name);
        // A captured zero heel offset stays a captured value, not "not captured".
        Assert.Equal((Wardrobe.Contracts.Outfits.ExternalCapture.Complete, 0f, true), (s.Heels!.State, s.Heels.Offset, s.RestoresHeels));
        Assert.Equal(["Example gap"], s.Gaps);

        // A v13-style snapshot row without the new fields reads as a legacy snapshot with nothing external to restore.
        using (var c = db.Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = """UPDATE outfits SET snapshot_json = '{"Mode":"CompleteOutfit","Parts":"All","GlamourerState":null,"ChangedItems":[],"CollectionName":"Main"}';""";
            cmd.ExecuteNonQuery();
        }

        var legacy = Assert.Single(await store.GetAllAsync(Ct)).Snapshot!;
        Assert.True(legacy.IsLegacy);
        Assert.False(legacy.RestoresBodyScale || legacy.RestoresHeels);
    }

    [Fact]
    public async Task Picture_edit_round_trips_and_is_optional()
    {
        using var db = new WardrobeDatabase(Path.Combine(dir.FullName, "p.db"));
        db.Initialize();
        var store = new SqliteOutfitStore(db);
        var edit = new Wardrobe.Contracts.Outfits.PictureEdit("orig.png", 0.1f, 0.2f, 0.5f, 0.6f, Wardrobe.Contracts.Outfits.PictureAspect.Portrait2x3, true, 3, true, false, 4);
        var outfit = new Wardrobe.Contracts.Outfits.Outfit(0, "Cropped", [], ["clothing"], null, null, null, DateTimeOffset.Now, DateTimeOffset.Now,
            ImageFile: "cropped.jpg", PictureEdit: edit);

        await store.SaveAsync(outfit, Ct);
        var loaded = Assert.Single(await store.GetAllAsync(Ct));
        Assert.Equal(edit, loaded.PictureEdit);
        Assert.Equal(("cropped.jpg", "orig.png"), (loaded.ImageFile, loaded.OriginalImage));
        Assert.Equal(["cropped.jpg", "orig.png"], loaded.PictureFiles);

        await store.SaveAsync(loaded with { PictureEdit = null }, Ct);
        var plain = Assert.Single(await store.GetAllAsync(Ct));
        Assert.Null(plain.PictureEdit);
        Assert.Equal("cropped.jpg", plain.OriginalImage);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { dir.Delete(recursive: true); } catch (IOException) { }
    }
}

public sealed class ReportStoreTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("wardrobe-report-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ModAnalysis Analysis(string mod, params string[] paths)
    {
        var contents = new ModContents(new ModId(mod), "fp-" + mod, 4,
            [new ModOptionContents(null, null, paths.Select(p => new ResourceRedirect(p, "file", RedirectKind.File)).ToList(), new Dictionary<string, int>())]);
        return Core.Classification.ModAnalyzer.Analyze(contents);
    }

    [Fact]
    public async Task Overlaps_count_shared_real_paths_and_skip_custom_paths_and_removed_mods()
    {
        using var db = new WardrobeDatabase(Path.Combine(dir.FullName, "w.db"));
        db.Initialize();
        var library = new SqliteLibraryStore(db);
        IndexedMod I(string m) => new(new ModId(m), m, null, null, null, null, null, []);
        await library.ApplyFullScanAsync([I("a"), I("b"), I("c"), I("gone")], 0, DateTimeOffset.Now, Ct);

        const string top = "chara/equipment/e0001/model/c0201e0001_top.mdl";
        const string dwn = "chara/equipment/e0001/model/c0201e0001_dwn.mdl";
        const string custom = "chara/bibo_xaela_base.tex";
        await library.SaveAnalysesAsync(
        [
            Analysis("a", top, dwn, custom),
            Analysis("b", top, dwn, custom),
            Analysis("c", top, "chara/equipment/e0002/model/c0201e0002_top.mdl"),
            Analysis("gone", top),
        ], Ct);
        await library.ApplyFullScanAsync([I("a"), I("b"), I("c")], 0, DateTimeOffset.Now, Ct);

        var overlaps = await new SqliteReportStore(db).GetFileOverlapsAsync(Ct);

        var ab = overlaps[0];
        Assert.Equal((new ModId("a"), new ModId("b"), 2, 2, 2), (ab.A, ab.B, ab.Shared, ab.FilesA, ab.FilesB));
        Assert.True(ab.Identical); // custom path ignored on both sides
        Assert.Equal(3, overlaps.Count); // a-b, a-c, b-c; nothing with the removed mod
        Assert.All(overlaps.Skip(1), o => Assert.Equal((1, false), (o.Shared, o.Identical)));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { dir.Delete(recursive: true); } catch (IOException) { }
    }
}

public sealed class PriorityStoreTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("wardrobe-priority-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IndexedMod I(string m) => new(new ModId(m), m, null, null, null, null, null, []);

    [Fact]
    public async Task Protections_survive_removal_and_history_round_trips()
    {
        using var db = new WardrobeDatabase(Path.Combine(dir.FullName, "w.db"));
        db.Initialize();
        var library = new SqliteLibraryStore(db);
        var store = new SqlitePriorityStore(db);
        await library.ApplyFullScanAsync([I("a"), I("b")], 0, DateTimeOffset.Now, Ct);

        await store.SetProtectionAsync(new ModId("a"), Wardrobe.Contracts.Priority.ProtectionKind.BodyFramework, true, Ct);
        await store.SetProtectionAsync(new ModId("a"), Wardrobe.Contracts.Priority.ProtectionKind.PriorityLocked, true, Ct);
        await store.SetProtectionAsync(new ModId("a"), Wardrobe.Contracts.Priority.ProtectionKind.PriorityLocked, false, Ct);
        await library.ApplyFullScanAsync([I("b")], 0, DateTimeOffset.Now, Ct);
        Assert.Empty(await store.GetProtectionsAsync(Ct));
        await library.ApplyFullScanAsync([I("a"), I("b")], 0, DateTimeOffset.Now, Ct);
        Assert.Equal(Wardrobe.Contracts.Priority.ProtectionKind.BodyFramework, Assert.Single(await store.GetProtectionsAsync(Ct)).Kind);

        var coll = new CollectionId(Guid.NewGuid());
        var change = new Wardrobe.Contracts.Priority.PriorityChange(new ModId("gone-later"), "Gone", -3, 16, false, true, true, false);
        var id = await store.AddTransactionAsync(new Wardrobe.Contracts.Priority.ModTransaction(0, Wardrobe.Contracts.Priority.TransactionKind.Activation,
            coll, "Self", DateTimeOffset.Now, "why", true, [change], ["B"], ["chara/x.mdl"], null), Ct);
        await store.MarkUndoneAsync(id, DateTimeOffset.Now, Ct);

        var t = Assert.Single(await store.GetTransactionsAsync(ct: Ct));
        Assert.Equal((id, coll, "Self", true), (t.Id, t.Collection, t.CollectionName, t.Automatic));
        Assert.Equal(change, Assert.Single(t.Changes));
        Assert.Equal(["B"], t.ConflictingMods);
        Assert.NotNull(t.UndoneAt);
    }

    [Fact]
    public async Task Stored_contents_rebuild_options_and_files()
    {
        using var db = new WardrobeDatabase(Path.Combine(dir.FullName, "c.db"));
        db.Initialize();
        var library = new SqliteLibraryStore(db);
        await library.ApplyFullScanAsync([I("m"), I("other")], 0, DateTimeOffset.Now, Ct);
        var contents = new ModContents(new ModId("m"), "fp", 4,
        [
            new ModOptionContents(null, null, [new ResourceRedirect("chara/a.mdl", "a.mdl", RedirectKind.File)], new Dictionary<string, int>()),
            new ModOptionContents("Len", "Long", [new ResourceRedirect("chara/b.mdl", "chara/c.mdl", RedirectKind.Swap)], new Dictionary<string, int> { ["Eqp"] = 2 }),
        ]);
        await library.SaveAnalysesAsync([Core.Classification.ModAnalyzer.Analyze(contents)], Ct);

        var stored = await new SqlitePriorityStore(db).GetStoredContentsAsync([new ModId("m"), new ModId("other")], Ct);

        var m = Assert.Single(stored).Value;
        Assert.Equal([(null, null), ("Len", "Long")], m.Options.Select(o => (o.Group, o.Option)));
        Assert.Equal(RedirectKind.Swap, m.Options[1].Redirects[0].Kind);
        Assert.Equal(2, m.Options[1].ManipulationCounts["Eqp"]);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { dir.Delete(recursive: true); } catch (IOException) { }
    }
}

public sealed class ProfileStoreTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("wardrobe-profiles-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Profiles_round_trip_and_deleting_one_keeps_its_outfits_as_shared()
    {
        using var db = new WardrobeDatabase(Path.Combine(dir.FullName, "p.db"));
        db.Initialize();
        var profiles = new SqliteProfileStore(db);
        var outfits = new SqliteOutfitStore(db);
        var coll = Guid.NewGuid();
        var p = new Wardrobe.Contracts.Profiles.CharacterProfile(0, "Main", ulong.MaxValue - 5, "Miqo Te", "Lich", coll, "Self", "body:bibo+", "n",
            DateTimeOffset.Now, DateTimeOffset.Now);

        var id = await profiles.SaveAsync(p, Ct);
        var loaded = Assert.Single(await profiles.GetAllAsync(Ct));
        Assert.Equal((id, ulong.MaxValue - 5, coll, "body:bibo+", "Lich"), (loaded.Id, loaded.ContentId!.Value, loaded.CollectionId!.Value, loaded.BodyFramework, loaded.World));

        await profiles.SaveAsync(loaded with { BodyFramework = null, Name = "Renamed" }, Ct);
        Assert.Equal(("Renamed", (string?)null), (Assert.Single(await profiles.GetAllAsync(Ct)).Name, (await profiles.GetAllAsync(Ct))[0].BodyFramework));

        var outfitId = await outfits.SaveAsync(new Wardrobe.Contracts.Outfits.Outfit(0, "Look", [], ["clothing"], null, null, null,
            DateTimeOffset.Now, DateTimeOffset.Now, id), Ct);
        Assert.Equal(id, Assert.Single(await outfits.GetAllAsync(Ct)).ProfileId);

        await profiles.DeleteAsync(id, Ct);
        Assert.Empty(await profiles.GetAllAsync(Ct));
        var kept = Assert.Single(await outfits.GetAllAsync(Ct));
        Assert.Equal((outfitId, (long?)null), (kept.Id, kept.ProfileId));
    }

    [Fact]
    public async Task A_new_profile_never_inherits_a_deleted_ones_automation()
    {
        using var db = new WardrobeDatabase(Path.Combine(dir.FullName, "r.db"));
        db.Initialize();
        var profiles = new SqliteProfileStore(db);
        var rules = new SqliteAutomationStore(db);
        var p = new Wardrobe.Contracts.Profiles.CharacterProfile(0, "A", null, null, null, null, null, null, null, DateTimeOffset.Now, DateTimeOffset.Now);
        var old = await profiles.SaveAsync(p, Ct);
        await rules.SaveAsync(new Wardrobe.Contracts.Automation.AutomationRule(0, 7, old, Wardrobe.Contracts.Automation.AutomationTrigger.Job, [25u], true, false, true,
            false, 0, DateTimeOffset.Now, DateTimeOffset.Now), Ct);
        await profiles.DeleteAsync(old, Ct);
        Assert.NotEqual(old, await profiles.SaveAsync(p with { Name = "B" }, Ct));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { dir.Delete(recursive: true); } catch (IOException) { }
    }
}

public sealed class RealConflictTimingTests
{
    /// <summary>Opt-in: WARDROBE_DB_COPY = path to a COPY of wardrobe.db. Treats every mod as enabled at priority 0 (worst case).</summary>
    [Fact]
    public async Task Whole_library_conflict_analysis_is_fast()
    {
        var path = Environment.GetEnvironmentVariable("WARDROBE_DB_COPY");
        Assert.SkipWhen(string.IsNullOrEmpty(path), "WARDROBE_DB_COPY not set.");
        using var db = new WardrobeDatabase(path!);
        var mods = await new SqliteLibraryStore(db).GetModsAsync(ct: TestContext.Current.CancellationToken);
        var ids = mods.Select(m => m.Mod.Id).ToHashSet();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var contents = await new SqlitePriorityStore(db).GetStoredContentsAsync(ids, TestContext.Current.CancellationToken);
        var load = sw.ElapsedMilliseconds;
        var enabled = mods.Select(m => new Core.Priority.EnabledMod(m.Mod.Id, m.Mod.Name,
            new ModSettings(true, 0, new Dictionary<string, IReadOnlyList<string>>(), false, false), contents.GetValueOrDefault(m.Mod.Id))).ToList();
        var report = Core.Priority.ConflictAnalyzer.Analyze(new CollectionInfo(new CollectionId(Guid.NewGuid()), "copy"), enabled,
            new Dictionary<ModId, IReadOnlyList<Wardrobe.Contracts.Priority.ProtectionKind>>());
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(path)!, "conflict-timing.txt"),
            $"{mods.Count} mods, {contents.Count} with contents, load {load} ms, analyse {sw.ElapsedMilliseconds - load} ms, {report.Pairs.Count} pairs, {report.FullyHidden.Count()} fully hidden");
        Assert.True(sw.ElapsedMilliseconds < 10_000);
    }
}

public sealed class ReservationStoreTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("wardrobe-res-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Reservations_round_trip_and_delete()
    {
        using var db = new WardrobeDatabase(Path.Combine(dir.FullName, "r.db"));
        db.Initialize();
        var store = new SqliteReservationStore(db);
        var r = new Wardrobe.Contracts.Equipment.EquipmentReservation(0, new Wardrobe.Contracts.Equipment.ModelKey('a', 50, "rir"), 5, "Lucky Ring",
            Wardrobe.Contracts.Equipment.ReservationScope.Profile, "7", "for Moonlight", DateTimeOffset.Now);
        var id = await store.AddAsync(r, Ct);
        var loaded = Assert.Single(await store.GetAllAsync(Ct));
        Assert.Equal(r with { Id = id, CreatedAt = loaded.CreatedAt }, loaded);
        await store.DeleteAsync(id, Ct);
        Assert.Empty(await store.GetAllAsync(Ct));
    }

    [Fact]
    public async Task Item_reassignments_round_trip_and_delete()
    {
        using var db = new WardrobeDatabase(Path.Combine(dir.FullName, "ia.db"));
        db.Initialize();
        var store = new SqliteReassignmentStore(db);
        var r = new Wardrobe.Contracts.Reassignment.SavedReassignment(0, new Wardrobe.Contracts.Engine.ModId("Shirt"), "Shirt", "fp",
            new Wardrobe.Contracts.GameData.EquipmentModel(1, "Source", "top", 797, 1), new Wardrobe.Contracts.GameData.EquipmentModel(2, "Target", "top", 120, 2),
            ["Group/Option"], new Wardrobe.Contracts.Engine.CollectionId(Guid.NewGuid()), DateTimeOffset.Now);
        var id = await store.AddAsync(r, Ct);
        var loaded = Assert.Single(await store.GetAllAsync(Ct));
        Assert.Equal((id, r.Mod, r.Fingerprint, r.Source, r.Target, r.Collection, r.CreatedAt), (loaded.Id, loaded.Mod, loaded.Fingerprint, loaded.Source, loaded.Target, loaded.Collection, loaded.CreatedAt));
        Assert.Equal(["Group/Option"], loaded.OptionKeys);
        await store.DeleteAsync(id, Ct);
        Assert.Empty(await store.GetAllAsync(Ct));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { dir.Delete(recursive: true); } catch (IOException) { }
    }
}

public sealed class AutomationStoreTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("wardrobe-automation-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Automation_rules_round_trip_update_and_delete()
    {
        using var db = new WardrobeDatabase(Path.Combine(dir.FullName, "a.db"));
        db.Initialize();
        var store = new SqliteAutomationStore(db);
        var created = new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
        var rule = new Wardrobe.Contracts.Automation.AutomationRule(0, 7, 3, Wardrobe.Contracts.Automation.AutomationTrigger.Job, [25u, 19u], true, false, true, false,
            2, created, created);

        var id = await store.SaveAsync(rule, Ct);
        var loaded = Assert.Single(await store.GetAllAsync(Ct));
        Assert.Equal(rule with { Id = id }, loaded with { JobIds = rule.JobIds, CreatedAt = created, UpdatedAt = created }); // the store stamps times
        Assert.Equal([19u, 25u], loaded.JobIds); // stored sorted

        await store.SaveAsync(loaded with { ProfileId = null, Enabled = false, JobIds = [8u] }, Ct);
        var updated = Assert.Single(await store.GetAllAsync(Ct));
        Assert.Equal((id, (long?)null, false), (updated.Id, updated.ProfileId, updated.Enabled));
        Assert.Equal([8u], updated.JobIds);

        await store.DeleteAsync(id, Ct);
        Assert.Empty(await store.GetAllAsync(Ct));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        dir.Delete(true);
    }
}
