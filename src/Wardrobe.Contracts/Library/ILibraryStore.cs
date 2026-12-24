using Wardrobe.Contracts.Engine;

namespace Wardrobe.Contracts.Library;

/// <summary>Derived (re-computable) facts about an installed mod. Never contains user organisation.</summary>
public sealed record IndexedMod(
    ModId Id,
    string Name,
    Guid? EngineIdentifier,
    string? Author,
    string? Version,
    string? Website,
    string? Description,
    IReadOnlyList<string> Tags);

public sealed record StoredMod(IndexedMod Mod, DateTimeOffset FirstSeen, DateTimeOffset LastSeen, DateTimeOffset? RemovedAt);

public enum ScanKind
{
    Full,
    Incremental,
}

public sealed record ScanResult(
    ScanKind Kind,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    int Discovered,
    int Indexed,
    int Failed,
    int Removed,
    string? Error,
    int Analyzed = 0);

/// <summary>
/// Persistent library index. Mods that disappear are marked removed, never deleted, so user data
/// attached to them survives a temporary disappearance (rename, reinstall).
/// </summary>
public interface ILibraryStore
{
    /// <summary>Upserts every mod and marks any previously known mod not in the list as removed.</summary>
    Task<ScanResult> ApplyFullScanAsync(IReadOnlyList<IndexedMod> mods, int failed, DateTimeOffset startedAt, CancellationToken ct = default);

    /// <summary>Upserts the given mods and marks the given ids removed, without touching other mods.</summary>
    Task<ScanResult> ApplyIncrementalAsync(IReadOnlyList<IndexedMod> upserts, IReadOnlyList<ModId> removed, int failed, DateTimeOffset startedAt, CancellationToken ct = default);

    Task<IReadOnlyList<StoredMod>> GetModsAsync(bool includeRemoved = false, CancellationToken ct = default);

    /// <summary>Full-text search over name, author, description and tags. Empty when search is unavailable.</summary>
    Task<IReadOnlyList<ModId>> SearchAsync(string query, int limit = 200, CancellationToken ct = default);

    Task<ScanResult?> GetLastScanAsync(CancellationToken ct = default);

    /// <summary>Adds missing built-in categories and updates their names; never touches user categories.</summary>
    Task SyncCategoriesAsync(IReadOnlyList<CategoryDefinition> builtIn, CancellationToken ct = default);

    Task<IReadOnlyList<CategoryDefinition>> GetCategoriesAsync(CancellationToken ct = default);

    /// <summary>Adds a category the user made (is_builtin = 0). Fails if the key exists.</summary>
    Task AddUserCategoryAsync(CategoryDefinition category, CancellationToken ct = default);

    /// <summary>
    /// Deletes a user-made category, the user-made categories below it and every mod assignment to them. Built-in categories are never
    /// deleted. Returns the number of categories removed.
    /// </summary>
    Task<int> DeleteUserCategoryAsync(string key, CancellationToken ct = default);

    /// <summary>Fingerprint of the last stored analysis per mod (absent = never analysed).</summary>
    Task<IReadOnlyDictionary<ModId, string>> GetAnalysisFingerprintsAsync(CancellationToken ct = default);

    /// <summary>Replaces derived analysis (options, files, resources, classifications) for each given mod.</summary>
    Task SaveAnalysesAsync(IReadOnlyList<ModAnalysis> analyses, CancellationToken ct = default);

    /// <summary>Stored classifications for active (not removed) mods.</summary>
    Task<IReadOnlyDictionary<ModId, IReadOnlyList<CategoryClaim>>> GetClassificationsAsync(CancellationToken ct = default);

    /// <summary>Stored affected items for active mods.</summary>
    Task<IReadOnlyDictionary<ModId, IReadOnlyList<AffectedItem>>> GetAffectedItemsAsync(CancellationToken ct = default);

    /// <summary>Ring models (one per hand) active mods have files for. Affected items keep a ring once, whichever hand was found first.</summary>
    Task<IReadOnlyDictionary<ModId, IReadOnlyList<Equipment.ModelKey>>> GetRingModelsAsync(CancellationToken ct = default);

    /// <summary>Stored derived tags for active mods.</summary>
    Task<IReadOnlyDictionary<ModId, IReadOnlyList<DerivedTag>>> GetTagsAsync(CancellationToken ct = default);
}
