using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;
using Wardrobe.Core.Library;

namespace Wardrobe.Core.Tests;

internal sealed class RecordingStore : ILibraryStore
{
    public readonly List<IReadOnlyList<IndexedMod>> FullScans = new();
    public readonly List<(IReadOnlyList<IndexedMod> Upserts, IReadOnlyList<ModId> Removed)> Incrementals = new();

    public Task<ScanResult> ApplyFullScanAsync(IReadOnlyList<IndexedMod> mods, int failed, DateTimeOffset startedAt, CancellationToken ct = default)
    {
        lock (this) FullScans.Add(mods);
        return Task.FromResult(new ScanResult(ScanKind.Full, startedAt, DateTimeOffset.Now, mods.Count, mods.Count - failed, failed, 0, null));
    }

    public Task<ScanResult> ApplyIncrementalAsync(IReadOnlyList<IndexedMod> upserts, IReadOnlyList<ModId> removed, int failed, DateTimeOffset startedAt, CancellationToken ct = default)
    {
        lock (this) Incrementals.Add((upserts, removed));
        return Task.FromResult(new ScanResult(ScanKind.Incremental, startedAt, DateTimeOffset.Now, upserts.Count, upserts.Count, failed, removed.Count, null));
    }

    public Task<IReadOnlyList<StoredMod>> GetModsAsync(bool includeRemoved = false, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<StoredMod>>([]);
    public Task<IReadOnlyList<ModId>> SearchAsync(string query, int limit = 200, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ModId>>([]);
    public Task<ScanResult?> GetLastScanAsync(CancellationToken ct = default) => Task.FromResult<ScanResult?>(null);

    public readonly List<ModAnalysis> SavedAnalyses = new();
    public readonly Dictionary<ModId, string> Fingerprints = new();
    public Task SyncCategoriesAsync(IReadOnlyList<CategoryDefinition> builtIn, CancellationToken ct = default) => Task.CompletedTask;
    public Task<IReadOnlyList<CategoryDefinition>> GetCategoriesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<CategoryDefinition>>([]);
    public Task AddUserCategoryAsync(CategoryDefinition category, CancellationToken ct = default) => Task.CompletedTask;
    public Task<int> DeleteUserCategoryAsync(string key, CancellationToken ct = default) => Task.FromResult(0);
    public Task<IReadOnlyDictionary<ModId, string>> GetAnalysisFingerprintsAsync(CancellationToken ct = default)
    {
        lock (this) return Task.FromResult<IReadOnlyDictionary<ModId, string>>(new Dictionary<ModId, string>(Fingerprints));
    }
    public Task SaveAnalysesAsync(IReadOnlyList<ModAnalysis> analyses, CancellationToken ct = default)
    {
        lock (this)
        {
            SavedAnalyses.AddRange(analyses);
            foreach (var a in analyses) Fingerprints[a.Mod] = a.Fingerprint;
        }
        return Task.CompletedTask;
    }
    public Task<IReadOnlyDictionary<ModId, IReadOnlyList<CategoryClaim>>> GetClassificationsAsync(CancellationToken ct = default)
    {
        lock (this) return Task.FromResult<IReadOnlyDictionary<ModId, IReadOnlyList<CategoryClaim>>>(SavedAnalyses.GroupBy(a => a.Mod).ToDictionary(g => g.Key, g => g.Last().Claims));
    }
    public Task<IReadOnlyDictionary<ModId, IReadOnlyList<AffectedItem>>> GetAffectedItemsAsync(CancellationToken ct = default)
    {
        lock (this) return Task.FromResult<IReadOnlyDictionary<ModId, IReadOnlyList<AffectedItem>>>(SavedAnalyses.GroupBy(a => a.Mod).ToDictionary(g => g.Key, g => g.Last().AffectedItems ?? []));
    }
    public readonly Dictionary<ModId, IReadOnlyList<Contracts.Equipment.ModelKey>> Rings = new();
    public Task<IReadOnlyDictionary<ModId, IReadOnlyList<Contracts.Equipment.ModelKey>>> GetRingModelsAsync(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyDictionary<ModId, IReadOnlyList<Contracts.Equipment.ModelKey>>>(Rings);
    public Task<IReadOnlyDictionary<ModId, IReadOnlyList<DerivedTag>>> GetTagsAsync(CancellationToken ct = default)
    {
        lock (this) return Task.FromResult<IReadOnlyDictionary<ModId, IReadOnlyList<DerivedTag>>>(SavedAnalyses.GroupBy(a => a.Mod).ToDictionary(g => g.Key, g => g.Last().Tags ?? []));
    }
}

public class LibraryIndexerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeEngine Engine()
    {
        var e = new FakeEngine();
        e.InstalledMods[new ModId("a")] = "Alpha";
        e.InstalledMods[new ModId("b")] = "Beta";
        return e;
    }

    [Fact]
    public async Task Full_scan_indexes_every_mod_even_without_metadata()
    {
        var e = Engine();
        var store = new RecordingStore();
        var r = await new LibraryIndexer(e, store).FullScanAsync(Ct);

        Assert.Equal(2, r.Discovered);
        Assert.Equal(0, r.Failed); // metadata capability not offered → not counted as failure
        Assert.Equal(["Alpha", "Beta"], store.FullScans.Single().Select(m => m.Name).Order());
    }

    [Fact]
    public async Task Failed_metadata_reads_are_counted_but_mod_still_indexed()
    {
        var e = Engine();
        e.Caps = new Contracts.Engine.EngineCapabilitySetBuilder()
            .Supported(EngineCapability.EnumerateMods)
            .Supported(EngineCapability.ReadModMetadata)
            .Build();
        var store = new RecordingStore();
        var r = await new LibraryIndexer(e, store).FullScanAsync(Ct);

        Assert.Equal(2, r.Failed);
        Assert.Equal(2, store.FullScans.Single().Count);
    }

    [Fact]
    public async Task Unavailable_engine_does_not_touch_the_store()
    {
        var e = Engine();
        e.Health = new EngineHealth(EngineHealthState.Unavailable, "gone", null);
        var store = new RecordingStore();
        var failing = new LibraryIndexer(new UnavailableCatalog(e), store);
        var r = await failing.FullScanAsync(Ct);
        Assert.NotNull(r.Error);
        Assert.Empty(store.FullScans); // never mark the whole library removed because Penumbra is away
    }

    [Fact]
    public async Task Changes_are_coalesced_into_one_incremental_update()
    {
        var e = Engine();
        e.InstalledMods[new ModId("new")] = "New";
        var store = new RecordingStore();
        var indexer = new LibraryIndexer(e, store);

        await indexer.ApplyChangesAsync(
        [
            new ModChange(ModChangeKind.Added, new ModId("new"), null),
            new ModChange(ModChangeKind.Deleted, new ModId("a"), null),
            new ModChange(ModChangeKind.Moved, new ModId("b"), null, "old-b"),
            new ModChange(ModChangeKind.SettingsChanged, new ModId("b"), new CollectionId(Guid.NewGuid())),
            new ModChange(ModChangeKind.Added, new ModId("ghost"), null), // added and gone again before we looked
        ], Ct);

        var (upserts, removed) = store.Incrementals.Single();
        Assert.Equal(["b", "new"], upserts.Select(u => u.Id.Directory).Order());
        Assert.Equal(["a", "old-b"], removed.Select(r => r.Directory).Order());
    }

    [Fact]
    public async Task Settings_only_changes_do_not_write()
    {
        var store = new RecordingStore();
        var r = await new LibraryIndexer(Engine(), store).ApplyChangesAsync(
            [new ModChange(ModChangeKind.SettingsChanged, new ModId("a"), new CollectionId(Guid.NewGuid()))], Ct);
        Assert.Null(r);
        Assert.Empty(store.Incrementals);
    }

    /// <summary>Reports the mod list as unavailable while delegating everything else.</summary>
    private sealed class UnavailableCatalog(FakeEngine inner) : IModEngine, IModCatalog
    {
        public string Id => inner.Id;
        public string DisplayName => inner.DisplayName;
        public EngineKind Kind => inner.Kind;
        public EngineCapabilitySet Capabilities => inner.Capabilities;
        public EngineHealth GetHealth() => inner.GetHealth();
        public Task<EngineHealth> InitializeAsync(CancellationToken ct = default) => inner.InitializeAsync(ct);
        public IModCatalog Mods => this;
        public IModSettingsService Settings => inner;
        public ICollectionService Collections => inner;
        public IResourceResolver Resolver => inner;
        public IRedrawService Redraw => inner;
        public event Action<ModChange>? Changed { add { } remove { } }
        public event Action<EngineHealth>? HealthChanged { add { } remove { } }
        public void Dispose() { }
        public Task<EngineResult<IReadOnlyList<ModSummary>>> GetModsAsync(CancellationToken ct = default)
            => Task.FromResult(EngineResult<IReadOnlyList<ModSummary>>.Unavailable("gone"));
        public Task<EngineResult<ModMetadata>> GetMetadataAsync(ModId mod, CancellationToken ct = default) => inner.GetMetadataAsync(mod, ct);
        public Task<EngineResult<IReadOnlyList<ModOptionGroup>>> GetOptionGroupsAsync(ModId mod, CancellationToken ct = default) => inner.GetOptionGroupsAsync(mod, ct);
        public Task<EngineResult<ModContents>> GetContentsAsync(ModId mod, CancellationToken ct = default) => inner.GetContentsAsync(mod, ct);
        public Task<EngineResult<IReadOnlyDictionary<ModId, string>>> GetOrganizationPathsAsync(CancellationToken ct = default) => inner.GetOrganizationPathsAsync(ct);
        public Task<EngineResult<IReadOnlyList<ModLocalData>>> GetLocalDataAsync(CancellationToken ct = default) => inner.GetLocalDataAsync(ct);
        public Task<EngineResult<IReadOnlyList<string>>> GetImagesAsync(ModId mod, CancellationToken ct = default) => inner.GetImagesAsync(mod, ct);
        public Task<EngineResult> ImportPackageAsync(string packagePath, CancellationToken ct = default) => inner.ImportPackageAsync(packagePath, ct);
        public Task<EngineResult> DeleteAsync(ModId mod, CancellationToken ct = default) => inner.DeleteAsync(mod, ct);
        public Task<EngineResult> ReloadAsync(ModId mod, CancellationToken ct = default) => inner.ReloadAsync(mod, ct);
    }
}

public class LibrarySyncServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Burst_of_events_results_in_a_single_incremental_update()
    {
        var e = new FakeEngine();
        e.InstalledMods[new ModId("a")] = "Alpha";
        var store = new RecordingStore();
        using var lib = new ModLibraryService(e);
        using var sync = new LibrarySyncService(e, lib, new LibraryIndexer(e, store), TimeSpan.FromMilliseconds(50));

        for (var i = 0; i < 10; i++)
            e.RaiseChanged(new ModChange(ModChangeKind.Added, new ModId("a"), null));

        await WaitUntil(() => store.Incrementals.Count > 0);
        await Task.Delay(200, Ct);
        Assert.Single(store.Incrementals);
        Assert.False(lib.IsStale);
    }

    [Fact]
    public async Task Engine_becoming_ready_triggers_one_full_scan()
    {
        var e = new FakeEngine();
        e.InstalledMods[new ModId("a")] = "Alpha";
        var store = new RecordingStore();
        using var lib = new ModLibraryService(e);
        using var sync = new LibrarySyncService(e, lib, new LibraryIndexer(e, store));

        e.RaiseHealth();
        await WaitUntil(() => store.FullScans.Count > 0);
        Assert.Single(lib.Snapshot.Mods);

        e.RaiseHealth(); // later health changes don't rescan the whole library
        await Task.Delay(100, Ct);
        Assert.Single(store.FullScans);

        e.Health = new EngineHealth(EngineHealthState.Unavailable, "away", null);
        e.RaiseHealth();
        e.Health = new EngineHealth(EngineHealthState.Ready, "ok", "test");
        e.RaiseHealth(); // mods may have changed while it was away
        await WaitUntil(() => store.FullScans.Count == 2);
    }

    [Fact]
    public async Task Auto_refresh_off_ignores_events()
    {
        var e = new FakeEngine();
        var store = new RecordingStore();
        using var lib = new ModLibraryService(e);
        using var sync = new LibrarySyncService(e, lib, new LibraryIndexer(e, store), TimeSpan.FromMilliseconds(10)) { AutoRefresh = false };
        e.RaiseChanged(new ModChange(ModChangeKind.Added, new ModId("a"), null));
        await Task.Delay(150, Ct);
        Assert.Empty(store.Incrementals);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("Condition not met within 5s.");
            await Task.Delay(10, Ct);
        }
    }
}
