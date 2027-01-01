using Wardrobe.Contracts.Engine;

namespace Wardrobe.Core.Tests;

/// <summary>In-memory engine for testing services against the IModEngine contract.</summary>
internal sealed class FakeEngine : IModEngine, IModCatalog, IModSettingsService, ICollectionService, IResourceResolver, IRedrawService, ITemporaryModService
{
    // Temporary mods (off unless a test turns them on).
    public bool TemporaryModsEnabled;
    public string? ModFolder;
    public readonly Dictionary<string, (CollectionId Collection, Dictionary<string, string> Paths, string Manipulations, int Priority)> TempMods = new();
    public Func<string, EngineResult>? OnAddTemporary;

    public ITemporaryModService? TemporaryMods => TemporaryModsEnabled ? this : null;

    public Task<EngineResult<string>> GetFolderAsync(ModId mod, CancellationToken ct = default)
        => Task.FromResult(ModFolder is null ? EngineResult<string>.Unsupported("fake") : EngineResult<string>.Ok(ModFolder));

    public Task<EngineResult> AddAsync(string tag, CollectionId collection, IReadOnlyDictionary<string, string> paths, string manipulations, int priority, CancellationToken ct = default)
    {
        if (OnAddTemporary?.Invoke(tag) is { IsSuccess: false } fail)
            return Task.FromResult(fail);
        TempMods[tag] = (collection, new Dictionary<string, string>(paths), manipulations, priority);
        return Task.FromResult(EngineResult.Ok());
    }

    public Task<EngineResult> RemoveAsync(string tag, CollectionId collection, int priority, CancellationToken ct = default)
        => Task.FromResult(RemoveNow(tag, collection, priority));

    public EngineResult RemoveNow(string tag, CollectionId collection, int priority)
        => TempMods.Remove(tag) ? EngineResult.Ok() : EngineResult.Unchanged();

    public readonly Dictionary<ModId, string> InstalledMods = new();
    public readonly Dictionary<(CollectionId, ModId), ModSettings> SettingsStore = new();
    public CollectionInfo? LocalCollection = new(new CollectionId(Guid.NewGuid()), "Self");
    public EngineHealth Health = new(EngineHealthState.Ready, "ok", "test");
    public EngineCapabilitySet Caps = new EngineCapabilitySetBuilder()
        .Supported(EngineCapability.EnumerateMods)
        .Supported(EngineCapability.ReadModSettings)
        .Supported(EngineCapability.SetModEnabled)
        .Supported(EngineCapability.ReadCollectionAssignments)
        .Build();
    public readonly List<(CollectionId, ModId, bool)> SetEnabledCalls = new();

    public string Id => "fake";
    public string DisplayName => "Fake";
    public EngineKind Kind => EngineKind.Penumbra;
    public EngineCapabilitySet Capabilities => Caps;
    public EngineHealth GetHealth() => Health;
    public Task<EngineHealth> InitializeAsync(CancellationToken ct = default) => Task.FromResult(Health);
    public IModCatalog Mods => this;
    public IModSettingsService Settings => this;
    public ICollectionService Collections => this;
    public IResourceResolver Resolver => this;
    public IRedrawService Redraw => this;
    public event Action<ModChange>? Changed;
    public event Action<EngineHealth>? HealthChanged;

    public void RaiseChanged(ModChange c) => Changed?.Invoke(c);
    public void RaiseHealth() => HealthChanged?.Invoke(Health);
    public void Dispose() { }

    public Task<EngineResult<IReadOnlyList<ModSummary>>> GetModsAsync(CancellationToken ct = default)
        => Task.FromResult(EngineResult<IReadOnlyList<ModSummary>>.Ok(InstalledMods.Select(kv => new ModSummary(kv.Key, kv.Value)).ToList()));

    public Task<EngineResult<ModMetadata>> GetMetadataAsync(ModId mod, CancellationToken ct = default)
        => Task.FromResult(MetadataNames.TryGetValue(mod, out var name)
            ? EngineResult<ModMetadata>.Ok(new ModMetadata(mod, name, null, null, null, null, [], null))
            : EngineResult<ModMetadata>.Unsupported("fake"));

    public Task<EngineResult<IReadOnlyList<ModOptionGroup>>> GetOptionGroupsAsync(ModId mod, CancellationToken ct = default)
        => Task.FromResult(OptionGroups.TryGetValue(mod, out var g)
            ? EngineResult<IReadOnlyList<ModOptionGroup>>.Ok(g)
            : EngineResult<IReadOnlyList<ModOptionGroup>>.Unsupported("fake"));

    public readonly Dictionary<ModId, IReadOnlyList<ModOptionGroup>> OptionGroups = new();

    /// <summary>Makes SetOptionsAsync fail (Penumbra refusing), or runs something just before it.</summary>
    public Func<EngineResult>? OnSetOptions;
    public int Redraws;

    public readonly Dictionary<ModId, ModContents> Contents = new();

    public Task<EngineResult<ModContents>> GetContentsAsync(ModId mod, CancellationToken ct = default)
        => Task.FromResult(Contents.TryGetValue(mod, out var c)
            ? EngineResult<ModContents>.Ok(c)
            : EngineResult<ModContents>.Fail(EngineStatus.NotFound, "no contents"));

    public Dictionary<ModId, string> OrganizationPaths { get; } = [];

    public Task<EngineResult<IReadOnlyDictionary<ModId, string>>> GetOrganizationPathsAsync(CancellationToken ct = default)
        => Task.FromResult(EngineResult<IReadOnlyDictionary<ModId, string>>.Ok(new Dictionary<ModId, string>(OrganizationPaths)));

    public Dictionary<ModId, List<string>> Images { get; } = [];

    public Task<EngineResult<IReadOnlyList<string>>> GetImagesAsync(ModId mod, CancellationToken ct = default)
        => Task.FromResult(EngineResult<IReadOnlyList<string>>.Ok(Images.TryGetValue(mod, out var l) ? l : []));

    public List<ModLocalData> LocalData { get; } = [];

    public Task<EngineResult<IReadOnlyList<ModLocalData>>> GetLocalDataAsync(CancellationToken ct = default)
        => Task.FromResult(EngineResult<IReadOnlyList<ModLocalData>>.Ok(LocalData.ToList()));

    /// <summary>Simulates Penumbra's InstallMod: return value is the queue result; the test raises ModAdded separately.</summary>
    public Func<string, EngineResult>? OnImport;
    public readonly List<string> ImportCalls = new();
    public readonly Dictionary<ModId, string> MetadataNames = new();

    public Task<EngineResult> ImportPackageAsync(string packagePath, CancellationToken ct = default)
    {
        ImportCalls.Add(packagePath);
        return Task.FromResult(OnImport?.Invoke(packagePath) ?? EngineResult.Unsupported("fake"));
    }
    public Task<EngineResult> DeleteAsync(ModId mod, CancellationToken ct = default) => Task.FromResult(EngineResult.Unsupported("fake"));
    public Task<EngineResult> ReloadAsync(ModId mod, CancellationToken ct = default) => Task.FromResult(EngineResult.Unsupported("fake"));

    public Task<EngineResult<ModSettings?>> GetAsync(CollectionId collection, ModId mod, bool ignoreInheritance = false, CancellationToken ct = default)
        => Task.FromResult(EngineResult<ModSettings?>.Ok(SettingsStore.GetValueOrDefault((collection, mod))));

    public bool FailSettings;

    public Task<EngineResult<IReadOnlyDictionary<ModId, ModSettings>>> GetAllAsync(CollectionId collection, bool ignoreInheritance = false, CancellationToken ct = default)
        => Task.FromResult(FailSettings ? EngineResult<IReadOnlyDictionary<ModId, ModSettings>>.Fail(EngineStatus.Failed, "unreadable")
            : EngineResult<IReadOnlyDictionary<ModId, ModSettings>>.Ok(
            SettingsStore.Where(kv => kv.Key.Item1 == collection && !(HideInherited && ignoreInheritance && kv.Value.Inherited)).ToDictionary(kv => kv.Key.Item2, kv => kv.Value)));

    public Task<EngineResult> SetEnabledAsync(CollectionId collection, ModId mod, bool enabled, CancellationToken ct = default)
    {
        SetEnabledCalls.Add((collection, mod, enabled));
        if (FailEnable)
            return Task.FromResult(EngineResult.Fail(EngineStatus.Failed, "enable failed"));
        if (!InstalledMods.ContainsKey(mod))
            return Task.FromResult(EngineResult.Fail(EngineStatus.NotFound, "missing"));
        var old = SettingsStore.GetValueOrDefault((collection, mod));
        SettingsStore[(collection, mod)] = new ModSettings(enabled, old?.Priority ?? 0, old?.SelectedOptions ?? new Dictionary<string, IReadOnlyList<string>>(), false, false);
        return Task.FromResult(EngineResult.Ok());
    }

    public readonly List<(ModId Mod, int Priority)> SetPriorityCalls = new();
    public bool FailEnable;
    /// <summary>Like Penumbra: asking without inheritance leaves inherited settings out.</summary>
    public bool HideInherited;
    /// <summary>Settings a parent collection provides; SetInherit(true) falls back to these.</summary>
    public readonly Dictionary<ModId, ModSettings> ParentSettings = new();
    /// <summary>Overrides ResolveAsync (default: returns the game path, i.e. not overridden).</summary>
    public Func<string, string>? Resolve;

    public Task<EngineResult> SetPriorityAsync(CollectionId collection, ModId mod, int priority, CancellationToken ct = default)
    {
        SetPriorityCalls.Add((mod, priority));
        if (!InstalledMods.ContainsKey(mod))
            return Task.FromResult(EngineResult.Fail(EngineStatus.NotFound, "missing"));
        var old = SettingsStore.GetValueOrDefault((collection, mod));
        SettingsStore[(collection, mod)] = new ModSettings(old?.Enabled ?? false, priority, old?.SelectedOptions ?? new Dictionary<string, IReadOnlyList<string>>(), false, false);
        return Task.FromResult(EngineResult.Ok());
    }
    public readonly List<(ModId Mod, string Group, IReadOnlyList<string> Options)> SetOptionsCalls = new();

    public Task<EngineResult> SetOptionsAsync(CollectionId collection, ModId mod, string group, IReadOnlyList<string> options, CancellationToken ct = default)
    {
        SetOptionsCalls.Add((mod, group, options));
        if (OnSetOptions?.Invoke() is { IsSuccess: false } refused)
            return Task.FromResult(refused);
        if (!InstalledMods.ContainsKey(mod))
            return Task.FromResult(EngineResult.Fail(EngineStatus.NotFound, "missing"));
        var old = SettingsStore.GetValueOrDefault((collection, mod));
        var opts = new Dictionary<string, IReadOnlyList<string>>(old?.SelectedOptions ?? new Dictionary<string, IReadOnlyList<string>>()) { [group] = options.ToList() };
        SettingsStore[(collection, mod)] = new ModSettings(old?.Enabled ?? false, old?.Priority ?? 0, opts, false, false);
        return Task.FromResult(EngineResult.Ok());
    }
    public Task<EngineResult> SetInheritAsync(CollectionId collection, ModId mod, bool inherit, CancellationToken ct = default)
    {
        if (!inherit)
            return Task.FromResult(EngineResult.Unsupported("fake"));
        if (ParentSettings.TryGetValue(mod, out var parent))
            SettingsStore[(collection, mod)] = parent with { Inherited = true };
        else
            SettingsStore.Remove((collection, mod));
        return Task.FromResult(EngineResult.Ok());
    }

    public Task<EngineResult<IReadOnlyList<CollectionInfo>>> GetCollectionsAsync(CancellationToken ct = default)
        => Task.FromResult(EngineResult<IReadOnlyList<CollectionInfo>>.Ok(LocalCollection is null ? [] : [LocalCollection]));

    public Task<EngineResult<IReadOnlyList<CollectionAssignment>>> GetAssignmentsAsync(CancellationToken ct = default)
        => Task.FromResult(EngineResult<IReadOnlyList<CollectionAssignment>>.Ok([]));

    public Task<EngineResult<CollectionInheritance>> GetInheritanceAsync(CollectionId collection, CancellationToken ct = default)
        => Task.FromResult(EngineResult<CollectionInheritance>.Unsupported("fake"));

    public Task<EngineResult<CollectionInfo>> GetLocalPlayerCollectionAsync(CancellationToken ct = default)
        => Task.FromResult(LocalCollection is null
            ? EngineResult<CollectionInfo>.Fail(EngineStatus.NotFound, "none")
            : EngineResult<CollectionInfo>.Ok(LocalCollection));

    /// <summary>The character's loaded files (null = cannot be read).</summary>
    public List<LoadedResource>? Loaded;

    public Task<EngineResult<IReadOnlyList<LoadedResource>>> GetLocalPlayerResourcesAsync(CancellationToken ct = default)
        => Task.FromResult(Loaded is null
            ? EngineResult<IReadOnlyList<LoadedResource>>.Unsupported("fake")
            : EngineResult<IReadOnlyList<LoadedResource>>.Ok(Loaded));

    public IEngineUi? UiFacet;

    IEngineUi? IModEngine.Ui => UiFacet;

    public Task<EngineResult<string>> ResolveAsync(CollectionId collection, string gamePath, CancellationToken ct = default)
        => Task.FromResult(EngineResult<string>.Ok(Resolve?.Invoke(gamePath) ?? gamePath));

    public Task<EngineResult<IReadOnlyDictionary<string, object?>>> GetChangedItemsAsync(ModId mod, CancellationToken ct = default)
        => Task.FromResult(EngineResult<IReadOnlyDictionary<string, object?>>.Unsupported("fake"));

    public Task<EngineResult> RedrawAsync(RedrawScope scope, CollectionId? collection = null, CancellationToken ct = default)
    {
        Redraws++;
        return Task.FromResult(EngineResult.Unsupported("fake"));
    }
}
