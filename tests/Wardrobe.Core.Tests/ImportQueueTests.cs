using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Imports;
using Wardrobe.Core.Imports;
using Wardrobe.Core.Library;

namespace Wardrobe.Core.Tests;

public sealed class ImportQueueTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("wardrobe-queue-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Notes : IUserNotifier
    {
        public readonly List<(string Title, string Content, NoticeKind Kind)> All = [];
        public void Notify(string title, string content, NoticeKind kind) => All.Add((title, content, kind));
    }

    private sealed class Rig(FakeEngine engine, DownloadWatcher watcher, DownloadWatcherTests.MemoryHistory history, ImportQueue queue, ModLibraryService library, Notes notes, string staging) : IDisposable
    {
        public FakeEngine Engine => engine;
        public DownloadWatcher Watcher => watcher;
        public DownloadWatcherTests.MemoryHistory History => history;
        public ImportQueue Queue => queue;
        public ModLibraryService Library => library;
        public Notes Notes => notes;
        public string Staging => staging;

        public void Dispose()
        {
            queue.Dispose();
            watcher.Dispose();
            library.Dispose();
        }
    }

    private Rig Create(TimeSpan? timeout = null, Action<FakeEngine>? setup = null)
    {
        var engine = new FakeEngine
        {
            Caps = new EngineCapabilitySetBuilder()
                .Supported(EngineCapability.EnumerateMods)
                .Supported(EngineCapability.ReadModSettings)
                .Supported(EngineCapability.ListCollections)
                .Supported(EngineCapability.ImportPackage)
                .Supported(EngineCapability.ChangeNotifications)
                .Build(),
        };
        setup?.Invoke(engine);
        var history = new DownloadWatcherTests.MemoryHistory();
        var downloads = Directory.CreateDirectory(Path.Combine(dir.FullName, "downloads"));
        var watcher = new DownloadWatcher(history, history, null, () => downloads.FullName, settle: TimeSpan.Zero, reconcileEvery: TimeSpan.FromHours(1));
        var library = new ModLibraryService(engine);
        var notes = new Notes();
        var staging = Path.Combine(dir.FullName, "staging");
        var queue = new ImportQueue(engine, watcher, history, history, library, notes, staging, timeout ?? TimeSpan.FromSeconds(5));
        return new Rig(engine, watcher, history, queue, library, notes, staging);
    }

    /// <summary>Behaves like Penumbra: InstallMod queues and reports success; the mod appears a little later via ModAdded.</summary>
    private static void PenumbraAdds(FakeEngine engine, string folder, string name)
        => engine.OnImport = path =>
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(50);
                engine.InstalledMods[new ModId(folder)] = name;
                engine.MetadataNames[new ModId(folder)] = name;
                engine.RaiseChanged(new ModChange(ModChangeKind.Added, new ModId(folder), null));
            });
            return EngineResult.Ok();
        };

    private async Task<ImportRecord> Download(Rig rig, string file, byte[] data)
    {
        if (!rig.Watcher.IsRunning)
            await rig.Watcher.StartAsync(Ct);
        await FileClock.WaitUntilPastAsync(rig.Watcher.Folders[0].AddedAt, Ct); // or the download could look older than the watched folder
        var path = Path.Combine(dir.FullName, "downloads", file);
        await File.WriteAllBytesAsync(path, data, Ct);
        rig.Watcher.Reconcile();
        await rig.Watcher.TickAsync(Ct);
        await rig.Watcher.TickAsync(Ct);
        return (await rig.History.GetRecentAsync(ct: Ct)).Single(r => r.FileName == file);
    }

    private async Task<ImportRecord> Get(Rig rig, long id) => (await rig.History.GetRecentAsync(ct: Ct)).Single(r => r.Id == id);

    [Fact]
    public async Task Installs_through_the_engine_links_mod_added_and_verifies_disabled()
    {
        using var rig = Create();
        PenumbraAdds(rig.Engine, "Fireworks - by Solona", "Fireworks - by Solona");
        var rec = await Download(rig, "Fireworks.pmp", Zips.PenumbraV4());

        await rig.Queue.InstallAsync(new ImportQueue.Request(rec.Id, null, false), Ct);

        var done = await Get(rig, rec.Id);
        Assert.Equal(ImportState.Installed, done.State);
        Assert.Contains("disabled in every collection", done.Message);
        Assert.Equal(rec.SourcePath, Assert.Single(rig.Engine.ImportCalls));
        Assert.Empty(rig.Engine.SetEnabledCalls); // never enables (or disables) anything
        Assert.True(File.Exists(rec.SourcePath)); // download untouched
        Assert.Equal(NoticeKind.Success, Assert.Single(rig.Notes.All).Kind);
    }

    [Fact]
    public async Task Enabled_somewhere_is_reported_but_never_changed()
    {
        using var rig = Create();
        PenumbraAdds(rig.Engine, "Fireworks", "Fireworks - by Solona");
        rig.Engine.SettingsStore[(rig.Engine.LocalCollection!.Id, new ModId("Fireworks"))] =
            new ModSettings(true, 0, new Dictionary<string, IReadOnlyList<string>>(), Inherited: true, false);
        var rec = await Download(rig, "Fireworks.pmp", Zips.PenumbraV4());

        await rig.Queue.InstallAsync(new ImportQueue.Request(rec.Id, null, false), Ct);

        var done = await Get(rig, rec.Id);
        Assert.Equal(ImportState.Installed, done.State);
        Assert.Contains("enabled in: Self", done.Message);
        Assert.Empty(rig.Engine.SetEnabledCalls);
        Assert.Equal(NoticeKind.Warning, rig.Notes.All.Single().Kind);
    }

    [Fact]
    public async Task Chosen_package_is_staged_imported_and_the_staging_copy_removed()
    {
        using var rig = Create();
        PenumbraAdds(rig.Engine, "Wrist", "Wrist");
        string? stagedPath = null;
        var inner = rig.Engine.OnImport!;
        rig.Engine.OnImport = p =>
        {
            stagedPath = p;
            Assert.True(File.Exists(p));
            return inner(p);
        };
        var zip = Zips.Make(("visor/Facewear.pmp", Zips.PenumbraV4("Facewear")), ("visor/Wrist.pmp", Zips.PenumbraV4("Wrist")));
        var rec = await Download(rig, "visor.zip", zip);
        Assert.Equal(ImportState.Ready, rec.State);

        // Choosing one package of an archive still works (Imports tab: "Import only this").
        await rig.Queue.InstallAsync(new ImportQueue.Request(rec.Id, "visor/Wrist.pmp", false), Ct);

        var done = await Get(rig, rec.Id);
        Assert.Equal(ImportState.Installed, done.State);
        Assert.StartsWith(rig.Staging, stagedPath);
        Assert.Equal("Wrist.pmp", Path.GetFileName(stagedPath));
        Assert.False(File.Exists(stagedPath));
        Assert.True(File.Exists(rec.SourcePath));
    }

    [Fact]
    public async Task Unknown_or_unsafe_entries_are_refused()
    {
        using var rig = Create();
        PenumbraAdds(rig.Engine, "x", "x");
        var rec = await Download(rig, "visor.zip", Zips.Make(("a.pmp", Zips.PenumbraV4("A")), ("b.pmp", Zips.PenumbraV4("B"))));

        await rig.Queue.InstallAsync(new ImportQueue.Request(rec.Id, "../../evil.pmp", false), Ct);

        Assert.Equal(ImportState.Failed, (await Get(rig, rec.Id)).State);
        Assert.Empty(rig.Engine.ImportCalls);
    }

    [Fact]
    public async Task No_mod_added_within_the_timeout_fails_with_a_clear_message()
    {
        using var rig = Create(timeout: TimeSpan.FromMilliseconds(200));
        rig.Engine.OnImport = _ => EngineResult.Ok(); // queued, but Penumbra never reports a new mod
        var rec = await Download(rig, "Fireworks.pmp", Zips.PenumbraV4());

        await rig.Queue.InstallAsync(new ImportQueue.Request(rec.Id, null, false), Ct);

        var done = await Get(rig, rec.Id);
        Assert.Equal(ImportState.Failed, done.State);
        Assert.Contains("did not report a new mod", done.Message);
        Assert.Equal(NoticeKind.Error, rig.Notes.All.Single().Kind);
    }

    [Fact]
    public async Task A_file_changed_after_checking_is_not_imported()
    {
        using var rig = Create();
        PenumbraAdds(rig.Engine, "x", "x");
        var rec = await Download(rig, "Fireworks.pmp", Zips.PenumbraV4());
        await File.WriteAllBytesAsync(rec.SourcePath, Zips.TexTools(), Ct);

        await rig.Queue.InstallAsync(new ImportQueue.Request(rec.Id, null, false), Ct);

        Assert.Equal(ImportState.Failed, (await Get(rig, rec.Id)).State);
        Assert.Empty(rig.Engine.ImportCalls);
    }

    [Fact]
    public async Task Auto_import_takes_only_new_packages_and_archives_without_an_installed_name()
    {
        using var rig = Create(setup: e => e.InstalledMods[new ModId("Wedding Rings")] = "Wedding Rings");
        await rig.Library.RefreshAsync(Ct);
        PenumbraAdds(rig.Engine, "Fireworks", "Fireworks - by Solona");

        // Present before watching starts → baseline.
        var downloads = Directory.CreateDirectory(Path.Combine(dir.FullName, "downloads"));
        var old = Path.Combine(downloads.FullName, "old.pmp");
        await File.WriteAllBytesAsync(old, Zips.PenumbraV4("Old"), Ct);
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-1));
        File.SetCreationTimeUtc(old, DateTime.UtcNow.AddDays(-1));
        await rig.Watcher.StartAsync(Ct);
        await rig.Queue.StartAsync(Ct);
        await rig.Queue.SetAutoImportAsync(true, Ct);

        rig.Watcher.Reconcile(); // picks up old.pmp without touching it
        await rig.Watcher.TickAsync(Ct);
        await rig.Watcher.TickAsync(Ct);
        var rings = await Download(rig, "rings.pmp", Zips.PenumbraV4("Wedding Rings"));
        var fresh = await Download(rig, "Fireworks.pmp", Zips.PenumbraV4());

        for (var i = 0; i < 100 && (await Get(rig, fresh.Id)).State != ImportState.Installed; i++)
            await Task.Delay(50, Ct);

        Assert.Equal(ImportState.Installed, (await Get(rig, fresh.Id)).State);
        Assert.Equal(fresh.SourcePath, Assert.Single(rig.Engine.ImportCalls));
        var held = await Get(rig, rings.Id);
        Assert.Equal(ImportState.AlreadyImported, held.State); // held back for good, with the reason
        Assert.Contains("An installed mod has this name", held.Message);
        var oldRec = (await rig.History.GetRecentAsync(ct: Ct)).Single(r => r.FileName == "old.pmp");
        Assert.True(oldRec.Baseline, $"{oldRec.State} {oldRec.Message} baseline={oldRec.Baseline}");
        Assert.Contains("already in the folder", rig.Queue.AutoImportBlocker(oldRec) ?? "");
    }

    [Fact]
    public async Task An_archive_of_packages_is_imported_whole_one_package_at_a_time()
    {
        using var rig = Create();
        // Penumbra stand-in: each install adds a mod named like the package's own meta.json.
        rig.Engine.OnImport = path =>
        {
            var name = PackageInspector.Inspect(path).Info!.Name!;
            Assert.StartsWith(rig.Staging, path); // copied out to Wardrobe's staging, never extracted into Downloads
            _ = Task.Run(async () =>
            {
                await Task.Delay(30);
                rig.Engine.InstalledMods[new ModId(name)] = name;
                rig.Engine.MetadataNames[new ModId(name)] = name;
                rig.Engine.RaiseChanged(new ModChange(ModChangeKind.Added, new ModId(name), null));
            });
            return EngineResult.Ok();
        };
        var rec = await Download(rig, "set.zip", Zips.Make(("Bibo/Top.pmp", Zips.PenumbraV4("Top")), ("Gen3/Top.pmp", Zips.PenumbraV4("Top Gen3")),
            ("readme.txt", "hi"u8.ToArray()), ("broken.pmp", "not a zip"u8.ToArray())));

        await rig.Queue.InstallAsync(new ImportQueue.Request(rec.Id, null, false), Ct);

        var done = await Get(rig, rec.Id);
        Assert.Equal(ImportState.Installed, done.State);
        Assert.Equal(2, rig.Engine.ImportCalls.Count); // both packages (same file name, different folders); the broken one never reaches Penumbra...
        Assert.Contains("Installed 2 of 3", done.Message);
        Assert.Contains("broken.pmp", done.Message);      // ...which is reported, not fatal
        Assert.Empty(rig.Engine.SetEnabledCalls);
        Assert.Empty(Directory.EnumerateFiles(rig.Staging, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Clicking_import_twice_installs_once()
    {
        using var rig = Create();
        PenumbraAdds(rig.Engine, "Fireworks", "Fireworks - by Solona");
        await rig.Library.RefreshAsync(Ct);
        var rec = await Download(rig, "Fireworks.pmp", Zips.PenumbraV4());
        await rig.Queue.StartAsync(Ct);
        rig.Queue.Enqueue(rec.Id);
        rig.Queue.Enqueue(rec.Id);
        for (var i = 0; i < 100 && (await Get(rig, rec.Id)).State != ImportState.Installed; i++)
            await Task.Delay(50, Ct);
        await Task.Delay(200, Ct);
        Assert.Equal(ImportState.Installed, (await Get(rig, rec.Id)).State);
        Assert.Single(rig.Engine.ImportCalls);
    }

    [Fact]
    public async Task Automatic_import_of_an_archive_skips_what_is_installed_and_waits_for_the_library()
    {
        using var rig = Create(setup: e => e.InstalledMods[new ModId("Top")] = "Top");
        rig.Engine.OnImport = path =>
        {
            var name = PackageInspector.Inspect(path).Info!.Name!;
            _ = Task.Run(async () =>
            {
                await Task.Delay(30);
                rig.Engine.InstalledMods[new ModId(name)] = rig.Engine.MetadataNames[new ModId(name)] = name;
                rig.Engine.RaiseChanged(new ModChange(ModChangeKind.Added, new ModId(name), null));
            });
            return EngineResult.Ok();
        };
        await rig.Watcher.StartAsync(Ct);
        await rig.Queue.StartAsync(Ct);
        await rig.Queue.SetAutoImportAsync(true, Ct);
        var rec = await Download(rig, "set.zip", Zips.Make(("Top.pmp", Zips.PenumbraV4("Top")), ("Skirt.pmp", Zips.PenumbraV4("Skirt"))));
        await Task.Delay(200, Ct);
        Assert.Empty(rig.Engine.ImportCalls); // the mod list is not read yet, so "already installed" cannot be told

        await rig.Library.RefreshAsync(Ct);
        for (var i = 0; i < 100 && (await Get(rig, rec.Id)).State != ImportState.Installed; i++)
            await Task.Delay(50, Ct);
        Assert.Equal(ImportState.Installed, (await Get(rig, rec.Id)).State);
        Assert.Contains("Skirt", Assert.Single(rig.Engine.ImportCalls));
    }

    [Fact]
    public async Task A_file_no_longer_ignored_waits_for_the_user()
    {
        using var rig = Create();
        PenumbraAdds(rig.Engine, "Fireworks", "Fireworks - by Solona");
        await rig.Library.RefreshAsync(Ct);
        var rec = await Download(rig, "Fireworks.pmp", Zips.PenumbraV4());
        await rig.Watcher.SetIgnoredAsync(rec.Id, true, Ct);
        await rig.Queue.StartAsync(Ct);
        await rig.Queue.SetAutoImportAsync(true, Ct);
        await rig.Watcher.SetIgnoredAsync(rec.Id, false, Ct);
        await Task.Delay(200, Ct);
        Assert.Equal(ImportState.Ready, (await Get(rig, rec.Id)).State);
        Assert.Empty(rig.Engine.ImportCalls);
    }

    [Fact]
    public async Task Automatic_import_sees_the_mod_the_import_before_it_added()
    {
        using var rig = Create();
        PenumbraAdds(rig.Engine, "Dress", "Dress");
        await rig.Library.RefreshAsync(Ct);
        var one = await Download(rig, "one.pmp", Zips.PenumbraV4("Dress"));
        var two = await Download(rig, "two.pmp", [.. Zips.Make(("meta.json", """{"FileVersion":4,"Name":"Dress","Version":"2"}"""u8.ToArray()))]);
        await rig.Queue.InstallAsync(new ImportQueue.Request(one.Id, null, true), Ct);
        await rig.Queue.InstallAsync(new ImportQueue.Request(two.Id, null, true), Ct);
        Assert.Equal(ImportState.AlreadyImported, (await Get(rig, two.Id)).State);
        Assert.Single(rig.Engine.ImportCalls);
    }

    [Fact]
    public async Task Nothing_is_imported_automatically_from_a_folder_no_longer_watched()
    {
        using var rig = Create();
        await rig.Library.RefreshAsync(Ct);
        var rec = await Download(rig, "Fireworks.pmp", Zips.PenumbraV4());
        Assert.Null(rig.Queue.AutoImportBlocker(rec));
        await rig.Watcher.RemoveFolderAsync(rig.Watcher.Folders[0].Path, Ct);
        Assert.Contains("no longer watched", rig.Queue.AutoImportBlocker(rec));
    }

    [Fact]
    public async Task Deleting_a_mod_never_brings_in_a_download_that_was_held_back_for_its_name()
    {
        using var rig = Create();
        rig.Engine.InstalledMods[new ModId("Dress")] = "Dress";
        await rig.Library.RefreshAsync(Ct);
        await rig.Queue.StartAsync(Ct);
        await rig.Queue.SetAutoImportAsync(true, Ct);
        var rec = await Download(rig, "new.pmp", Zips.PenumbraV4("Dress"));
        await rig.Library.RefreshAsync(Ct);
        for (var i = 0; i < 100 && (await Get(rig, rec.Id)).State != ImportState.AlreadyImported; i++)
            await Task.Delay(20, Ct);
        Assert.Equal(ImportState.AlreadyImported, (await Get(rig, rec.Id)).State);
        rig.Engine.InstalledMods.Remove(new ModId("Dress"));
        await rig.Library.RefreshAsync(Ct);
        await Task.Delay(200, Ct);
        Assert.Empty(rig.Engine.ImportCalls);
    }

    [Fact]
    public async Task A_7z_archive_is_imported_through_the_same_path()
    {
        using var rig = Create();
        PenumbraAdds(rig.Engine, "Seven Top", "Seven Top");
        var rec = await Download(rig, "set.7z", PackageInspectorTests.SevenZipFixture);
        Assert.Equal(ImportState.Ready, rec.State);

        await rig.Queue.InstallAsync(new ImportQueue.Request(rec.Id, null, false), Ct);

        var done = await Get(rig, rec.Id);
        Assert.Equal(ImportState.Installed, done.State);
        Assert.Contains("Installed 1 of 1", done.Message);
        Assert.Equal("Seven Top.pmp", Path.GetFileName(Assert.Single(rig.Engine.ImportCalls)));
    }

    /// <summary>Regression: the UI reads Pending every frame while an import runs; it threw NotSupportedException in game.</summary>
    [Fact]
    public async Task Pending_and_current_can_be_read_while_imports_run()
    {
        using var rig = Create(timeout: TimeSpan.FromSeconds(2));
        var release = new TaskCompletionSource();
        rig.Engine.OnImport = p =>
        {
            var name = Path.GetFileNameWithoutExtension(p);
            _ = Task.Run(async () =>
            {
                await release.Task;
                rig.Engine.MetadataNames[new ModId(name)] = name;
                rig.Engine.RaiseChanged(new ModChange(ModChangeKind.Added, new ModId(name), null));
            });
            return EngineResult.Ok();
        };
        var a = await Download(rig, "A.pmp", Zips.PenumbraV4("A"));
        var b = await Download(rig, "B.pmp", Zips.PenumbraV4("B"));
        await rig.Queue.StartAsync(Ct);

        rig.Queue.Enqueue(a.Id);
        rig.Queue.Enqueue(b.Id);
        for (var i = 0; i < 100 && rig.Queue.Current is null; i++)
            await Task.Delay(10, Ct);

        Assert.Equal(a.Id, rig.Queue.Current);
        Assert.Equal(1, rig.Queue.Pending);

        release.SetResult();
        for (var i = 0; i < 200 && (await Get(rig, b.Id)).State != ImportState.Installed; i++)
            await Task.Delay(20, Ct);
        Assert.Equal(0, rig.Queue.Pending);
        Assert.Equal(ImportState.Installed, (await Get(rig, a.Id)).State);
        Assert.Equal(ImportState.Installed, (await Get(rig, b.Id)).State);
    }

    [Fact]
    public async Task Interrupted_imports_are_marked_failed_on_start_not_retried()
    {
        using var rig = Create();
        PenumbraAdds(rig.Engine, "x", "x");
        var rec = await Download(rig, "Fireworks.pmp", Zips.PenumbraV4());
        await rig.History.SetStateAsync(rec.Id, ImportState.Installing, null, ct: Ct);
        Directory.CreateDirectory(Path.Combine(rig.Staging, "import-1-leftover"));

        await rig.Queue.StartAsync(Ct);
        await rig.Queue.SetAutoImportAsync(true, Ct);
        await Task.Delay(100, Ct);

        var r = await Get(rig, rec.Id);
        Assert.Equal(ImportState.Failed, r.State);
        Assert.Contains("Interrupted", r.Message);
        Assert.Empty(rig.Engine.ImportCalls);
        Assert.Empty(Directory.EnumerateDirectories(rig.Staging));
    }

    public void Dispose()
    {
        try { dir.Delete(recursive: true); } catch (IOException) { }
    }
}
