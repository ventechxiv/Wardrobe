using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Reassignment;
using Wardrobe.Core.GameData;
using Wardrobe.Core.Library;
using Wardrobe.Core.Reassignment;

namespace Wardrobe.Core.Tests;

public sealed class ReassignmentApplyTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "wardrobe-tests-" + Guid.NewGuid().ToString("N"));
    private string ModFolder => Path.Combine(root, "mod");
    private string WorkFolder => Path.Combine(root, "work");

    public void Dispose()
    {
        if (Directory.Exists(root))
            Directory.Delete(root, true);
    }

    private sealed class MemoryStore : IReassignmentStore
    {
        public readonly List<SavedReassignment> Rows = [];
        private long next = 1;

        public Task<IReadOnlyList<SavedReassignment>> GetAllAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SavedReassignment>>(Rows.ToList());

        public Task<long> AddAsync(SavedReassignment r, CancellationToken ct = default)
        {
            Rows.Add(r with { Id = next });
            return Task.FromResult(next++);
        }

        public Task DeleteAsync(long id, CancellationToken ct = default)
        {
            Rows.RemoveAll(r => r.Id == id);
            return Task.CompletedTask;
        }
    }

    /// <summary>The test mod on disk: its files plus a FileVersion 4 meta.json (default files and one option group of its own).</summary>
    private void WriteMod(Dictionary<string, byte[]> mod, ModContents contents)
    {
        Directory.CreateDirectory(ModFolder);
        foreach (var (name, bytes) in mod)
            File.WriteAllBytes(Path.Combine(ModFolder, name), bytes);
        File.WriteAllBytes(Path.Combine(ModFolder, "extra.tex"), [9]);
        File.WriteAllBytes(Path.Combine(ModFolder, "old.json.bak"), [8]);
        var files = contents.Options.Single().Redirects.ToDictionary(r => r.GamePath, r => r.Target);
        var meta = new Dictionary<string, object?>
        {
            ["FileVersion"] = 4, ["Name"] = "Shirt", ["Author"] = "Author", ["Identifier"] = Guid.NewGuid().ToString(),
            ["DefaultData"] = new Dictionary<string, object>
            {
                ["Files"] = files,
                ["Manipulations"] = new object[]
                {
                    new { Type = "Eqdp", Manipulation = new { Gender = "Female", Race = "Midlander", SetId = 797, Slot = "Body", Entry = 12 } },
                    new { Type = "Eqdp", Manipulation = new { Gender = "Female", Race = "Midlander", SetId = 797, Slot = "Legs", Entry = 192 } },
                },
            },
            ["Groups"] = new[]
            {
                new Dictionary<string, object>
                {
                    ["Type"] = "Single", ["Id"] = Guid.NewGuid().ToString(), ["Name"] = "Colour",
                    ["Options"] = new[] { new Dictionary<string, object> { ["Id"] = Guid.NewGuid().ToString(), ["Name"] = "Red",
                        ["Files"] = new Dictionary<string, string> { ["chara/equipment/e0797/texture/v01_c0101e0797_top_s.tex"] = "extra.tex" } } },
                },
            },
        };
        File.WriteAllText(Path.Combine(ModFolder, "meta.json"), JsonSerializer.Serialize(meta));
    }

    private (FakeEngine Engine, MemoryStore Store, ReassignmentTests.FakeGame Game, ModContents Contents, LibrarySyncService Sync, ModLibraryService Lib) Setup()
    {
        var (game, mod, contents) = ReassignmentTests.Setup();
        WriteMod(mod, contents);
        var engine = new FakeEngine
        {
            TemporaryModsEnabled = true,
            ModFolder = ModFolder,
            Caps = new EngineCapabilitySetBuilder().Supported(EngineCapability.TemporaryMods).Supported(EngineCapability.ResolvePath).Build(),
        };
        engine.Contents[contents.Mod] = contents;
        // Penumbra stand-in: a path resolves to what the registered temporary mod maps it to.
        engine.Resolve = path => engine.TempMods.Values.Select(t => t.Paths.GetValueOrDefault(path)).FirstOrDefault(p => p is not null) ?? path;
        var lib = new ModLibraryService(engine);
        var sync = new LibrarySyncService(engine, lib, new LibraryIndexer(engine, new RecordingStore()));
        return (engine, new MemoryStore(), game, contents, sync, lib);
    }

    private ReassignmentService Service(FakeEngine engine, MemoryStore store, ReassignmentTests.FakeGame game, LibrarySyncService sync,
        OutfitTests.FakeGlamourer? glamourer = null)
        => new(engine, new GameTables(game), new GameDataHolder(), new CategoryIndex(new RecordingStore(), sync), store, glamourer, WorkFolder);

    [Fact]
    public async Task Change_and_wear_probes_glamourer_first_puts_the_item_on_and_remove_restores_the_look()
    {
        var (engine, store, game, contents, sync, lib) = Setup();
        using var _ = lib;
        using var __ = sync;
        // Regression (in game, 2026-12-01): the bridge reports "not available" until probed, so wearing was skipped.
        var glamourer = new OutfitTests.FakeGlamourer { NeedsRefresh = true };
        using var service = Service(engine, store, game, sync, glamourer);

        var (status, error) = await service.ApplyAsync(contents.Mod, "Shirt", ReassignmentTests.Source, ReassignmentTests.Target, wear: true, TestContext.Current.CancellationToken);

        Assert.Null(error);
        Assert.True(status!.Worn, status.Message);
        Assert.Contains($"item {Wardrobe.Contracts.Outfits.GearSlot.Body} {ReassignmentTests.Target.ItemId}", glamourer.Calls);

        Assert.Null(await service.RemoveAsync(status.Saved.Id, TestContext.Current.CancellationToken));
        Assert.Equal("LOOK-BEFORE", glamourer.State);
    }

    [Fact]
    public async Task Apply_registers_a_temporary_mod_checks_it_and_saves_it()
    {
        var (engine, store, game, contents, sync, lib) = Setup();
        using var _ = lib;
        using var __ = sync;
        using var service = Service(engine, store, game, sync);

        var (status, error) = await service.ApplyAsync(contents.Mod, "Shirt", ReassignmentTests.Source, ReassignmentTests.Target, wear: false, TestContext.Current.CancellationToken);

        Assert.Null(error);
        Assert.Equal(ReassignmentState.Applied, status!.State);
        Assert.True(status.Check!.AllMatched, status.Message);
        var saved = Assert.Single(store.Rows);
        Assert.Equal(("fp", 1L), (saved.Fingerprint, saved.Id));

        var (collection, paths, manips, priority) = engine.TempMods[service.Tag(1)];
        Assert.Equal((engine.LocalCollection!.Id, ReassignmentService.TemporaryPriority), (collection, priority));
        // Mod files are used in place, edited files come from Wardrobe's folder, game files by game path.
        Assert.Equal(Path.Combine(ModFolder, "n.tex"), paths["chara/equipment/e0120/texture/v01_c0101e0120_top_n.tex"]);
        var edited = paths["chara/equipment/e0120/model/c0101e0120_top.mdl"];
        Assert.StartsWith(WorkFolder, edited, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(edited));
        Assert.Equal("chara/equipment/e0797/model/c0201e0797_top.mdl", paths["chara/equipment/e0120/model/c0201e0120_top.mdl"]);
        Assert.DoesNotContain(paths.Values, p => p.StartsWith(ModFolder, StringComparison.OrdinalIgnoreCase) && p.EndsWith(".mdl", StringComparison.Ordinal));

        // The metadata string decodes the way Penumbra's ConvertManips does: Base64 → GZip → version 0 → JSON array.
        using var gz = new GZipStream(new MemoryStream(Convert.FromBase64String(manips)), CompressionMode.Decompress);
        using var raw = new MemoryStream();
        gz.CopyTo(raw);
        var bytes = raw.ToArray();
        Assert.Equal(0, bytes[0]);
        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(bytes, 1, bytes.Length - 1));
        Assert.Contains(doc.RootElement.EnumerateArray(), e => e.GetProperty("Type").GetString() == "Imc"
                                                               && e.GetProperty("Manipulation").GetProperty("PrimaryId").GetInt32() == 120);
    }

    [Fact]
    public async Task Saved_changes_are_reapplied_after_a_restart_unless_the_mod_changed_and_can_be_removed()
    {
        var (engine, store, game, contents, sync, lib) = Setup();
        using var _ = lib;
        using var __ = sync;
        using (var first = Service(engine, store, game, sync))
        {
            await first.ApplyAsync(contents.Mod, "Shirt", ReassignmentTests.Source, ReassignmentTests.Target, false, TestContext.Current.CancellationToken);
        } // unloading Wardrobe removes its temporary mods

        Assert.Empty(engine.TempMods);
        using var second = Service(engine, store, game, sync);
        await second.ReapplyAllAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ReassignmentState.Applied, Assert.Single(second.Statuses).State);
        Assert.Single(engine.TempMods);

        engine.Contents[contents.Mod] = contents with { Fingerprint = "changed" };
        await engine.TemporaryMods!.RemoveAsync(second.Tag(1), engine.LocalCollection!.Id, ReassignmentService.TemporaryPriority, TestContext.Current.CancellationToken);
        await second.ReapplyAllAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ReassignmentState.ModChanged, Assert.Single(second.Statuses).State);
        Assert.Empty(engine.TempMods);
        Assert.Single(store.Rows); // never dropped silently

        Assert.Null(await second.RemoveAsync(1, TestContext.Current.CancellationToken));
        Assert.Empty(store.Rows);
        Assert.Empty(second.Statuses);
        Assert.False(Directory.Exists(Path.Combine(WorkFolder, "1")));
    }

    [Fact]
    public async Task A_refused_temporary_mod_saves_nothing()
    {
        var (engine, store, game, contents, sync, lib) = Setup();
        using var _ = lib;
        using var __ = sync;
        engine.OnAddTemporary = _ => EngineResult.Fail(EngineStatus.Failed, "Penumbra returned InvalidManipulation.");
        using var service = Service(engine, store, game, sync);

        var (status, error) = await service.ApplyAsync(contents.Mod, "Shirt", ReassignmentTests.Source, ReassignmentTests.Target, false, TestContext.Current.CancellationToken);

        Assert.Null(status);
        Assert.Contains("InvalidManipulation", error);
        Assert.Empty(store.Rows);
        Assert.Empty(service.Statuses);
    }

    [Fact]
    public void Permanent_copy_is_the_whole_mod_with_the_item_moved()
    {
        var (game, mod, contents) = ReassignmentTests.Setup();
        WriteMod(mod, contents);
        var plan = ReassignmentPlanner.Plan(new ReassignmentRequest(contents.Mod, ReassignmentTests.Source, ReassignmentTests.Target, []), contents,
            new GameTables(game), rel => ReassignmentService.ReadModFile(ModFolder, rel));
        var info = new DerivedModInfo("Shirt on Target Shirt", "Author", "moved", "1.0", null, ["Wardrobe item change"]);
        var path = Path.Combine(root, "out", "x.pmp");

        var result = DerivedModPackage.Write(plan, ModFolder, info, path);

        using var zip = System.IO.Compression.ZipFile.OpenRead(path);
        using var metaStream = zip.GetEntry("meta.json")!.Open();
        using var ms = new MemoryStream();
        metaStream.CopyTo(ms);
        var read = Wardrobe.Core.Formats.Penumbra.PenumbraContentsReader.Parse(ms.ToArray(), new ModId("copy"));
        Assert.Equal((4, "Shirt on Target Shirt"), (read.FormatVersion, read.Text!.Name));
        // The rest of the mod is all there (its default data and its own option group, every file but backups), except the moved item:
        // its model, material and textures (default data and the mod's own option) and its metadata are gone, so it is vanilla again.
        Assert.Equal(["", "Colour/Red", $"{result.GroupName}/{result.OptionName}"], read.Options.Select(o => o.Key));
        Assert.Equal(["chara/equipment/e0797/model/c0101e0797_dwn.mdl", "mymod/glow.tex"], read.Options[0].Redirects.Select(r => r.GamePath).Order());
        Assert.Empty(read.Options[1].Redirects);  // Colour/Red only recoloured the moved item
        var keptMeta = Assert.Single(read.Options[0].Manipulations!);
        Assert.Contains("\"Legs\"", keptMeta);  // the legs' metadata stays, the body's went
        Assert.Equal(5, result.RemovedFromOriginal); // model, material, texture (default data), the option's texture, the body Eqdp
        Assert.Contains(plan.UsedSourcePaths, p => p.EndsWith("c0101e0797_top.mdl", StringComparison.Ordinal));
        Assert.NotNull(zip.GetEntry("extra.tex"));
        Assert.Null(zip.GetEntry("old.json.bak"));
        Assert.Equal([result.OptionName], read.DefaultSelections![result.GroupName]); // the added group is on by default
        var data = read.Options[2];
        Assert.Equal(plan.Meta.Count, data.Manipulations!.Count);
        // Every planned path is in the package: mod and edited files as files, game files as swaps.
        Assert.Equal(plan.Files.Select(f => f.GamePath).Order(), data.Redirects.Select(r => r.GamePath).Order());
        var swap = data.Redirects.Single(r => r.GamePath == "chara/equipment/e0120/model/c0201e0120_top.mdl");
        Assert.Equal((RedirectKind.Swap, "chara/equipment/e0797/model/c0201e0797_top.mdl"), (swap.Kind, swap.Target));
        // Files point at entries that exist, edited ones with the edited bytes; mod files are copied once.
        foreach (var r in data.Redirects.Where(r => r.Kind == RedirectKind.File))
            Assert.NotNull(zip.GetEntry(r.Target.Replace('\\', '/')));
        var model = data.Redirects.Single(r => r.GamePath == "chara/equipment/e0120/model/c0101e0120_top.mdl");
        using var entry = zip.GetEntry(model.Target.Replace('\\', '/'))!.Open();
        using var bytesOut = new MemoryStream();
        entry.CopyTo(bytesOut);
        Assert.Equal(plan.Files.Single(f => f.GamePath == model.GamePath).Data, bytesOut.ToArray());
        Assert.Equal(zip.Entries.Count - 1, result.Files);
        Assert.False(File.Exists(path + ".partial"));
    }

    [Fact]
    public async Task Wear_for_everyone_replaces_the_temporary_change_with_an_installed_copy()
    {
        var (engine, store, game, contents, sync, lib) = Setup();
        using var _ = lib;
        using var __ = sync;
        engine.Caps = new EngineCapabilitySetBuilder().Supported(EngineCapability.TemporaryMods).Supported(EngineCapability.ResolvePath)
            .Supported(EngineCapability.ImportPackage).Supported(EngineCapability.EnumerateMods).Build();
        engine.InstalledMods[contents.Mod] = "Shirt";
        engine.MetadataNames[contents.Mod] = "Shirt";
        // Penumbra stand-in: installing a package adds a mod named like the package, a moment later.
        engine.OnImport = path =>
        {
            Task.Delay(300).ContinueWith(t => engine.InstalledMods[new ModId("Shirt on Target Shirt")] = Path.GetFileNameWithoutExtension(path), TaskScheduler.Default);
            return EngineResult.Ok();
        };
        using var service = Service(engine, store, game, sync);
        await service.ApplyAsync(contents.Mod, "Shirt", ReassignmentTests.Source, ReassignmentTests.Target, false, TestContext.Current.CancellationToken);
        Assert.Single(engine.TempMods);

        var (newMod, message) = await service.PrepareForEveryoneAsync(contents.Mod, "Shirt", ReassignmentTests.Source, ReassignmentTests.Target,
            TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(new ModId("Shirt on Target Shirt"), newMod);
        Assert.Contains("Installed", message);
        Assert.Empty(engine.TempMods);  // the client-only change no longer competes with the copy
        Assert.Empty(store.Rows);
        Assert.True(File.Exists(Assert.Single(engine.ImportCalls)));
        Assert.Empty(engine.SetEnabledCalls); // turning it on is left to Smart Priority in the UI, after the user's click
    }

    [Fact]
    public void Package_refuses_files_outside_the_mod_folder()
    {
        Assert.Null(ReassignmentPackage.ModFilePath(ModFolder, "..\\other\\x.tex"));
        Assert.Equal(Path.Combine(ModFolder, "a", "b.tex"), ReassignmentPackage.ModFilePath(ModFolder, "a\\b.tex"));
    }
}
