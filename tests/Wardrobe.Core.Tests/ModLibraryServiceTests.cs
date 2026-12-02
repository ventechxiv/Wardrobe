using Wardrobe.Contracts.Engine;
using Wardrobe.Core.Library;

namespace Wardrobe.Core.Tests;

public class ModLibraryServiceTests
{
    private static readonly ModId A = new("Mod A");
    private static readonly ModId B = new("Mod B");

    private static FakeEngine EngineWithTwoMods()
    {
        var e = new FakeEngine();
        e.InstalledMods[A] = "Alpha";
        e.InstalledMods[B] = "Beta";
        e.SettingsStore[(e.LocalCollection!.Id, A)] = new ModSettings(true, 5, new Dictionary<string, IReadOnlyList<string>>(), Inherited: true, Temporary: false);
        return e;
    }

    [Fact]
    public async Task Refresh_merges_mods_with_collection_settings()
    {
        var e = EngineWithTwoMods();
        using var lib = new ModLibraryService(e);
        var snap = await lib.RefreshAsync(TestContext.Current.CancellationToken);

        Assert.Null(snap.Error);
        Assert.Equal("Self", snap.Collection!.Name);
        var a = snap.Mods.Single(m => m.Id == A);
        Assert.True(a.Enabled);
        Assert.Equal(5, a.Priority);
        Assert.True(a.Inherited);
        var b = snap.Mods.Single(m => m.Id == B);
        Assert.False(b.Enabled);
        Assert.False(b.HasSettings);
    }

    [Fact]
    public async Task Refresh_never_changes_settings()
    {
        var e = EngineWithTwoMods();
        using var lib = new ModLibraryService(e);
        await lib.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Empty(e.SetEnabledCalls);
    }

    [Fact]
    public async Task SetEnabled_goes_to_the_snapshot_collection_and_updates_row()
    {
        var e = EngineWithTwoMods();
        using var lib = new ModLibraryService(e);
        await lib.RefreshAsync(TestContext.Current.CancellationToken);

        var r = await lib.SetEnabledAsync(B, true, TestContext.Current.CancellationToken);

        Assert.True(r.IsSuccess);
        Assert.Equal([(e.LocalCollection!.Id, B, true)], e.SetEnabledCalls);
        Assert.True(lib.Snapshot.Mods.Single(m => m.Id == B).Enabled);
    }

    [Fact]
    public async Task SetEnabled_without_collection_is_refused()
    {
        var e = EngineWithTwoMods();
        e.LocalCollection = null;
        using var lib = new ModLibraryService(e);
        await lib.RefreshAsync(TestContext.Current.CancellationToken);

        var r = await lib.SetEnabledAsync(A, false, TestContext.Current.CancellationToken);
        Assert.False(r.IsSuccess);
        Assert.Empty(e.SetEnabledCalls);
    }

    [Fact]
    public async Task Engine_changes_mark_library_stale()
    {
        var e = EngineWithTwoMods();
        using var lib = new ModLibraryService(e);
        await lib.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.False(lib.IsStale);

        e.RaiseChanged(new ModChange(ModChangeKind.Added, new ModId("New"), null));
        Assert.True(lib.IsStale);
    }

    [Fact]
    public async Task Unavailable_engine_yields_error_not_exception()
    {
        var e = EngineWithTwoMods();
        var failing = new FailingCatalogEngine(e);
        using var lib = new ModLibraryService(failing);
        var snap = await lib.RefreshAsync(TestContext.Current.CancellationToken);
        Assert.Empty(snap.Mods);
        Assert.Equal("Penumbra not loaded", snap.Error);
    }

    /// <summary>Wraps FakeEngine but reports the catalog as unavailable.</summary>
    private sealed class FailingCatalogEngine(FakeEngine inner) : IModEngine, IModCatalog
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
            => Task.FromResult(EngineResult<IReadOnlyList<ModSummary>>.Unavailable("Penumbra not loaded"));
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
