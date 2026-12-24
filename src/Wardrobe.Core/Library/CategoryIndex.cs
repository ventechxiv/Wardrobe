using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Equipment;
using Wardrobe.Contracts.Library;
using Wardrobe.Core.Classification;

namespace Wardrobe.Core.Library;

/// <summary>
/// In-memory view of stored classifications for the UI: automatic analysis merged with the user's
/// corrections (<see cref="EffectiveClassification"/>), counts per category (a mod counts once towards
/// each of its primary categories and their ancestors) and the review list.
/// Reloaded after every scan; user edits reload only the edit layer.
/// </summary>
public sealed class CategoryIndex : IDisposable
{
    private readonly ILibraryStore store;
    private readonly IUserEditStore? edits;
    private readonly LibrarySyncService sync;
    private volatile Snapshot current = Snapshot.Empty;
    private readonly SemaphoreSlim reloadGate = new(1, 1);

    public CategoryIndex(ILibraryStore store, LibrarySyncService sync, IUserEditStore? edits = null)
    {
        this.store = store;
        this.sync = sync;
        this.edits = edits;
        sync.ScanCompleted += OnScanCompleted;
    }

    public event Action? Updated;

    public IReadOnlyList<CategoryDefinition> Categories => current.Categories;

    /// <summary>Affected items of every active mod.</summary>
    public IReadOnlyDictionary<ModId, IReadOnlyList<AffectedItem>> AllAffected => current.Affected;

    public IReadOnlyList<AffectedItem> AffectedFor(ModId mod)
        => current.Affected.TryGetValue(mod, out var a) ? a : [];

    /// <summary>Ring models the mod has files for, one per hand (<see cref="AffectedFor"/> lists a ring under one hand only).</summary>
    public IReadOnlyList<ModelKey> RingModelsFor(ModId mod)
        => current.Rings.TryGetValue(mod, out var r) ? r : [];

    /// <summary>Every game entity at least one active mod changes, with those mods (reverse of <see cref="AffectedFor"/>).</summary>
    public IReadOnlyList<AffectedEntity> Entities => current.Entities;

    /// <summary>Effective tags: automatic ones the user has not hidden, plus the user's own.</summary>
    public IReadOnlyList<DerivedTag> TagsFor(ModId mod)
        => current.Tags.TryGetValue(mod, out var t) ? t : [];

    public IReadOnlyList<DerivedTag> AutoTagsFor(ModId mod)
        => current.AutoTags.TryGetValue(mod, out var t) ? t : [];

    public UserModEdits EditsFor(ModId mod)
        => current.Edits.TryGetValue(mod, out var e) ? e : UserModEdits.None;

    /// <summary>
    /// True when the text appears in an affected item name, a tag (e.g. "bibo") or a category name
    /// of the mod (e.g. "skirt"). Case-insensitive.
    /// </summary>
    public bool MatchesText(ModId mod, string text)
        => AffectedFor(mod).Any(i => i.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
           || TagsFor(mod).Any(t => t.Tag.Contains(text, StringComparison.OrdinalIgnoreCase))
           || PrimaryFor(mod).Any(c => NameOf(c.CategoryKey).Contains(text, StringComparison.OrdinalIgnoreCase));

    /// <summary>Effective claims (user corrections applied).</summary>
    public IReadOnlyList<CategoryClaim> ClaimsFor(ModId mod)
        => current.Claims.TryGetValue(mod, out var c) ? c : [];

    /// <summary>Claims exactly as the automatic analysis stored them.</summary>
    public IReadOnlyList<CategoryClaim> AutoClaimsFor(ModId mod)
        => current.AutoClaims.TryGetValue(mod, out var c) ? c : [];

    public IEnumerable<CategoryClaim> PrimaryFor(ModId mod) => ClaimsFor(mod).Where(c => c.IsPrimary);

    /// <summary>
    /// Primary categories without redundant ancestors: "Tops" is dropped when "Crop tops" is present.
    /// </summary>
    public IReadOnlyList<CategoryClaim> MostSpecificPrimary(ModId mod)
    {
        var primary = PrimaryFor(mod).ToList();
        var keys = primary.Select(c => c.CategoryKey).ToHashSet();
        return primary
            .Where(c => !keys.Any(k => k != c.CategoryKey && k.StartsWith(c.CategoryKey + "/", StringComparison.Ordinal)))
            .DistinctBy(c => c.CategoryKey)
            .ToList();
    }

    public int Count(string key) => current.Counts.GetValueOrDefault(key);

    /// <summary>Mods with no stored analysis yet (e.g. scan still running).</summary>
    public bool IsAnalyzed(ModId mod) => current.AutoClaims.ContainsKey(mod);

    /// <summary>True when one of the mod's primary categories is <paramref name="key"/> or below it.</summary>
    public bool Matches(ModId mod, string key)
        => PrimaryFor(mod).Any(c => Taxonomy.SelfAndAncestors(c.CategoryKey).Contains(key));

    /// <summary>Why the mod is on the review list, or null.</summary>
    public string? ReviewReason(ModId mod) => current.Review.GetValueOrDefault(mod);

    public int ReviewCount => current.Review.Count;

    public string NameOf(string key)
        => current.Names.TryGetValue(key, out var n) ? n : Taxonomy.NameOf(key);

    public async Task ReloadAsync(CancellationToken ct = default)
    {
        var categories = await store.GetCategoriesAsync(ct).ConfigureAwait(false);
        var claims = await store.GetClassificationsAsync(ct).ConfigureAwait(false);
        var affected = await store.GetAffectedItemsAsync(ct).ConfigureAwait(false);
        var rings = await store.GetRingModelsAsync(ct).ConfigureAwait(false);
        var tags = await store.GetTagsAsync(ct).ConfigureAwait(false);
        var userEdits = await LoadEditsAsync(ct).ConfigureAwait(false);

        await Publish(s => Build(
            categories.Count > 0 ? categories : Taxonomy.BuiltIn,
            categories.ToDictionary(c => c.Key, c => c.Name),
            claims, affected, rings, tags, userEdits), ct).ConfigureAwait(false);
    }

    /// <summary>Reloads only the user's corrections (after an edit) on top of the current analysis.</summary>
    public async Task ReloadEditsAsync(CancellationToken ct = default)
    {
        var userEdits = await LoadEditsAsync(ct).ConfigureAwait(false);
        await Publish(s => Build(s.Categories, s.Names, s.AutoClaims, s.Affected, s.Rings, s.AutoTags, userEdits), ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyDictionary<ModId, UserModEdits>> LoadEditsAsync(CancellationToken ct)
        => edits is null ? new Dictionary<ModId, UserModEdits>() : await edits.GetUserEditsAsync(ct).ConfigureAwait(false);

    private async Task Publish(Func<Snapshot, Snapshot> build, CancellationToken ct)
    {
        await reloadGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            current = build(current);
        }
        finally
        {
            reloadGate.Release();
        }

        Updated?.Invoke();
    }

    private static Snapshot Build(
        IReadOnlyList<CategoryDefinition> categories,
        IReadOnlyDictionary<string, string> names,
        IReadOnlyDictionary<ModId, IReadOnlyList<CategoryClaim>> autoClaims,
        IReadOnlyDictionary<ModId, IReadOnlyList<AffectedItem>> affected,
        IReadOnlyDictionary<ModId, IReadOnlyList<ModelKey>> rings,
        IReadOnlyDictionary<ModId, IReadOnlyList<DerivedTag>> autoTags,
        IReadOnlyDictionary<ModId, UserModEdits> userEdits)
    {
        var claims = new Dictionary<ModId, IReadOnlyList<CategoryClaim>>();
        var review = new Dictionary<ModId, string>();
        foreach (var (mod, auto) in autoClaims)
        {
            var e = userEdits.GetValueOrDefault(mod) ?? UserModEdits.None;
            claims[mod] = EffectiveClassification.Categories(auto, e);
            if (EffectiveClassification.ReviewReason(auto, e) is { } reason)
                review[mod] = reason;
        }

        var tags = new Dictionary<ModId, IReadOnlyList<DerivedTag>>();
        foreach (var mod in autoTags.Keys.Concat(userEdits.Keys).Distinct())
        {
            var t = EffectiveClassification.Tags(autoTags.GetValueOrDefault(mod) ?? [], userEdits.GetValueOrDefault(mod) ?? UserModEdits.None);
            if (t.Count > 0)
                tags[mod] = t;
        }

        var counts = new Dictionary<string, int>();
        foreach (var (_, list) in claims)
        {
            var keys = list.Where(c => c.IsPrimary).SelectMany(c => Taxonomy.SelfAndAncestors(c.CategoryKey)).ToHashSet();
            foreach (var k in keys)
                counts[k] = counts.GetValueOrDefault(k) + 1;
        }

        return new Snapshot(categories, names, autoClaims, claims, counts, affected, rings, autoTags, tags, userEdits, review,
            AffectedEntities.Invert(affected));
    }

    private void OnScanCompleted(ScanResult result)
    {
        _ = ReloadAsync().ContinueWith(_ => { }, TaskScheduler.Default); // failures leave the previous snapshot in place
    }

    public void Dispose() => sync.ScanCompleted -= OnScanCompleted;

    private sealed record Snapshot(
        IReadOnlyList<CategoryDefinition> Categories,
        IReadOnlyDictionary<string, string> Names,
        IReadOnlyDictionary<ModId, IReadOnlyList<CategoryClaim>> AutoClaims,
        IReadOnlyDictionary<ModId, IReadOnlyList<CategoryClaim>> Claims,
        IReadOnlyDictionary<string, int> Counts,
        IReadOnlyDictionary<ModId, IReadOnlyList<AffectedItem>> Affected,
        IReadOnlyDictionary<ModId, IReadOnlyList<ModelKey>> Rings,
        IReadOnlyDictionary<ModId, IReadOnlyList<DerivedTag>> AutoTags,
        IReadOnlyDictionary<ModId, IReadOnlyList<DerivedTag>> Tags,
        IReadOnlyDictionary<ModId, UserModEdits> Edits,
        IReadOnlyDictionary<ModId, string> Review,
        IReadOnlyList<AffectedEntity> Entities)
    {
        public static readonly Snapshot Empty = new(
            [],
            new Dictionary<string, string>(),
            new Dictionary<ModId, IReadOnlyList<CategoryClaim>>(),
            new Dictionary<ModId, IReadOnlyList<CategoryClaim>>(),
            new Dictionary<string, int>(),
            new Dictionary<ModId, IReadOnlyList<AffectedItem>>(),
            new Dictionary<ModId, IReadOnlyList<ModelKey>>(),
            new Dictionary<ModId, IReadOnlyList<DerivedTag>>(),
            new Dictionary<ModId, IReadOnlyList<DerivedTag>>(),
            new Dictionary<ModId, UserModEdits>(),
            new Dictionary<ModId, string>(),
            []);
    }
}
