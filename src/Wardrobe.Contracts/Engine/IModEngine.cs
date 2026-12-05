namespace Wardrobe.Contracts.Engine;

/// <summary>
/// A resource-loading backend (Penumbra via IPC, or the native engine). Everything else in
/// Wardrobe talks to mod loading only through this interface and its facets.
/// Unsupported operations return <see cref="EngineStatus.Unsupported"/>; check
/// <see cref="Capabilities"/> before offering an action in the UI.
/// </summary>
public interface IModEngine : IDisposable
{
    string Id { get; }
    string DisplayName { get; }
    EngineKind Kind { get; }

    EngineCapabilitySet Capabilities { get; }
    EngineHealth GetHealth();

    /// <summary>Probe the backend and rebuild <see cref="Capabilities"/>. Safe to call repeatedly.</summary>
    Task<EngineHealth> InitializeAsync(CancellationToken ct = default);

    IModCatalog Mods { get; }
    IModSettingsService Settings { get; }
    ICollectionService Collections { get; }
    IResourceResolver Resolver { get; }
    IRedrawService Redraw { get; }

    /// <summary>Temporary mods; null for engines without them (check <see cref="EngineCapability.TemporaryMods"/>).</summary>
    ITemporaryModService? TemporaryMods => null;

    /// <summary>The backend's own window, for "Open in Penumbra"; null for engines without one (check <see cref="EngineCapability.OpenModInUi"/>).</summary>
    IEngineUi? Ui => null;

    /// <summary>Raised for mod/settings changes made anywhere (including directly in Penumbra).</summary>
    event Action<ModChange>? Changed;

    /// <summary>Raised when health or capabilities change (host plugin loaded/unloaded/updated).</summary>
    event Action<EngineHealth>? HealthChanged;
}

public interface IModCatalog
{
    Task<EngineResult<IReadOnlyList<ModSummary>>> GetModsAsync(CancellationToken ct = default);
    Task<EngineResult<ModMetadata>> GetMetadataAsync(ModId mod, CancellationToken ct = default);
    Task<EngineResult<IReadOnlyList<ModOptionGroup>>> GetOptionGroupsAsync(ModId mod, CancellationToken ct = default);

    /// <summary>Every game path the mod can affect, per option. Read-only.</summary>
    Task<EngineResult<ModContents>> GetContentsAsync(ModId mod, CancellationToken ct = default);

    /// <summary>
    /// The user's organisation path of every mod in the backend's own mod list (e.g. "Clothing/Legs/Skirts/My Mod").
    /// Read-only; used for reports and migration.
    /// </summary>
    Task<EngineResult<IReadOnlyDictionary<ModId, string>>> GetOrganizationPathsAsync(CancellationToken ct = default);

    /// <summary>The mod's own pictures (absolute paths of existing local files), best first. Empty when it has none.</summary>
    Task<EngineResult<IReadOnlyList<string>>> GetImagesAsync(ModId mod, CancellationToken ct = default);

    /// <summary>The user's notes, local tags, favourites and import dates kept by the backend. Read-only.</summary>
    Task<EngineResult<IReadOnlyList<ModLocalData>>> GetLocalDataAsync(CancellationToken ct = default);

    /// <summary>Hands a package to the backend. Completion is reported via <see cref="IModEngine.Changed"/>.</summary>
    Task<EngineResult> ImportPackageAsync(string packagePath, CancellationToken ct = default);

    /// <summary>Only ever called after explicit user confirmation.</summary>
    Task<EngineResult> DeleteAsync(ModId mod, CancellationToken ct = default);

    Task<EngineResult> ReloadAsync(ModId mod, CancellationToken ct = default);

    /// <summary>The mod's folder on disk, for reading its files (never for writing). Unsupported by backends without one.</summary>
    Task<EngineResult<string>> GetFolderAsync(ModId mod, CancellationToken ct = default)
        => Task.FromResult(EngineResult<string>.Unsupported("This engine does not expose mod folders."));
}

public interface IModSettingsService
{
    Task<EngineResult<ModSettings?>> GetAsync(CollectionId collection, ModId mod, bool ignoreInheritance = false, CancellationToken ct = default);

    /// <summary>All mods that have settings in the collection (including inherited unless ignored).</summary>
    Task<EngineResult<IReadOnlyDictionary<ModId, ModSettings>>> GetAllAsync(CollectionId collection, bool ignoreInheritance = false, CancellationToken ct = default);

    Task<EngineResult> SetEnabledAsync(CollectionId collection, ModId mod, bool enabled, CancellationToken ct = default);
    Task<EngineResult> SetPriorityAsync(CollectionId collection, ModId mod, int priority, CancellationToken ct = default);
    Task<EngineResult> SetOptionsAsync(CollectionId collection, ModId mod, string group, IReadOnlyList<string> options, CancellationToken ct = default);
    Task<EngineResult> SetInheritAsync(CollectionId collection, ModId mod, bool inherit, CancellationToken ct = default);
}

public interface ICollectionService
{
    Task<EngineResult<IReadOnlyList<CollectionInfo>>> GetCollectionsAsync(CancellationToken ct = default);
    Task<EngineResult<IReadOnlyList<CollectionAssignment>>> GetAssignmentsAsync(CancellationToken ct = default);
    Task<EngineResult<CollectionInheritance>> GetInheritanceAsync(CollectionId collection, CancellationToken ct = default);

    /// <summary>The collection that applies to the local player right now.</summary>
    Task<EngineResult<CollectionInfo>> GetLocalPlayerCollectionAsync(CancellationToken ct = default);
}

public interface IResourceResolver
{
    /// <summary>Returns the resolved file path, or the game path itself when nothing overrides it.</summary>
    Task<EngineResult<string>> ResolveAsync(CollectionId collection, string gamePath, CancellationToken ct = default);
    Task<EngineResult<IReadOnlyDictionary<string, object?>>> GetChangedItemsAsync(ModId mod, CancellationToken ct = default);

    /// <summary>
    /// The files the local player's character has loaded right now: each actual file (a mod's file, or a game path for vanilla and
    /// swapped files) with the game paths it serves and the mod it comes from, when it is a mod file. Read-only.
    /// </summary>
    Task<EngineResult<IReadOnlyList<LoadedResource>>> GetLocalPlayerResourcesAsync(CancellationToken ct = default)
        => Task.FromResult(EngineResult<IReadOnlyList<LoadedResource>>.Unsupported("This engine cannot list the character's loaded files."));
}

/// <summary>A file the character has loaded. <see cref="Mod"/> is the mod whose file it is (null for game files and file swaps).</summary>
public sealed record LoadedResource(string ActualPath, IReadOnlyList<string> GamePaths, ModId? Mod);

/// <summary>The backend's own interface.</summary>
public interface IEngineUi
{
    /// <summary>
    /// Opens the backend's window with the mod selected: by its stable directory first, then by <paramref name="name"/> when the
    /// directory is unknown. NotFound when neither exists (the window is then opened on its mod list).
    /// </summary>
    Task<EngineResult> OpenModAsync(ModId mod, string? name, CancellationToken ct = default);
}

/// <summary>
/// In-memory mods for one collection: game path -> file on disk or another game path, plus metadata manipulations. They exist only
/// until the backend restarts; nothing is written to the backend's mod folder.
/// </summary>
public interface ITemporaryModService
{
    /// <param name="manipulations">Backend's compressed manipulation string ("" for none).</param>
    Task<EngineResult> AddAsync(string tag, CollectionId collection, IReadOnlyDictionary<string, string> paths, string manipulations, int priority, CancellationToken ct = default);

    Task<EngineResult> RemoveAsync(string tag, CollectionId collection, int priority, CancellationToken ct = default);

    /// <summary>Removes immediately on the calling thread (for plugin shutdown, which already runs on the framework thread).</summary>
    EngineResult RemoveNow(string tag, CollectionId collection, int priority);
}

public interface IRedrawService
{
    Task<EngineResult> RedrawAsync(RedrawScope scope, CollectionId? collection = null, CancellationToken ct = default);
}

/// <summary>Marshals work onto the game's framework thread. Implemented by the plugin host.</summary>
public interface IGameThreadDispatcher
{
    Task RunAsync(Action action);
    Task<T> RunAsync<T>(Func<T> func);
}
