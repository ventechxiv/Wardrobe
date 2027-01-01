using System.Text.Json;
using Wardrobe.Contracts.Imports;
using Wardrobe.Contracts.Outfits;

namespace Wardrobe.Core.Outfits;

/// <summary>A gallery card: one outfit, or a family showing one of its variants.</summary>
/// <param name="Shown">The outfit the card's picture, Wear This, Edit and Automate act on.</param>
/// <param name="Variants">The family's variants in order (only <see cref="Shown"/> for a standalone outfit).</param>
public sealed record GalleryEntry(Outfit Shown, OutfitFamily? Family, IReadOnlyList<Outfit> Variants)
{
    public string Name => Family?.Name ?? Shown.Name;

    public bool HasVariants => Family is not null && Variants.Count > 1;

    /// <summary>Starred: the family, or any of its variants (a variant starred before it joined keeps the card starred).</summary>
    public bool Favourite => Family is null ? Shown.Favourite : Family.Favourite || Variants.Any(v => v.Favourite);

    public string? Category => Family is null ? Shown.Category : Family.Category ?? Shown.Category;
}

/// <summary>
/// Outfit families (variants). Stored in Wardrobe's settings as a list of groups of outfit ids, so outfits themselves are unchanged and
/// every existing outfit simply stays standalone. Ids of deleted outfits are dropped; a family with no variants left disappears.
/// Grouping only: nothing here applies, deletes or edits an outfit.
/// </summary>
public sealed class OutfitFamilies(ISettingsStore settings)
{
    public const string SettingsKey = "outfits.families";

    private static readonly JsonSerializerOptions Json = new();
    private readonly Lock gate = new();
    private readonly SemaphoreSlim writes = new(1, 1);
    private readonly Lock loadGate = new();
    private Task? loading;
    private List<OutfitFamily> families = [];

    public bool Loaded { get; private set; }

    public IReadOnlyList<OutfitFamily> All
    {
        get
        {
            lock (gate)
                return families.ToList();
        }
    }

    /// <summary>
    /// Reads the saved families, once; every change waits for this first, so a change made while loading is not overwritten by the load
    /// (and a save never replaces families it has not read yet). A failed read is tried again on the next call.
    /// </summary>
    public Task LoadAsync(CancellationToken ct = default)
    {
        lock (loadGate)
        {
            if (loading is null || loading.IsFaulted || loading.IsCanceled)
                loading = LoadCoreAsync(ct);
            return loading;
        }
    }

    private async Task AfterLoad(Func<Task> change)
    {
        await LoadAsync().ConfigureAwait(false);
        await change().ConfigureAwait(false);
    }

    private async Task<T> AfterLoad<T>(Func<Task<T>> change)
    {
        await LoadAsync().ConfigureAwait(false);
        return await change().ConfigureAwait(false);
    }

    private async Task LoadCoreAsync(CancellationToken ct)
    {
        try
        {
            if (await settings.GetAsync(SettingsKey, ct).ConfigureAwait(false) is { } json)
            {
                var list = JsonSerializer.Deserialize<List<OutfitFamily>>(json, Json) ?? [];
                lock (gate)
                    families = Normalize(list);
            }
        }
        catch (JsonException)
        {
            // Unreadable: every outfit is shown on its own (nothing is lost; the outfits themselves are untouched).
        }

        Loaded = true;
    }

    public OutfitFamily? Find(long familyId)
    {
        lock (gate)
            return families.FirstOrDefault(f => f.Id == familyId);
    }

    public OutfitFamily? FamilyOf(long outfitId)
    {
        lock (gate)
            return families.FirstOrDefault(f => f.Variants.Contains(outfitId));
    }

    /// <summary>Makes a new family from outfits (each leaves any family it was in). The first is the default.
    /// Not starred itself: a starred outfit in it stars its card (<see cref="GalleryEntry.Favourite"/>).</summary>
    public Task<OutfitFamily> CreateAsync(string name, IReadOnlyList<long> outfitIds, string? category = null)
        => outfitIds.Count == 0
            ? throw new ArgumentException("A family needs at least one outfit.", nameof(outfitIds))
            : AfterLoad(() => CreateCore(name, outfitIds, category));

    private Task<OutfitFamily> CreateCore(string name, IReadOnlyList<long> outfitIds, string? category)
    {
        OutfitFamily created;
        lock (gate)
        {
            var ids = outfitIds.Distinct().ToList();
            families = families.Select(f => Without(f, ids)).OfType<OutfitFamily>().ToList();
            var id = families.Count == 0 ? 1 : families.Max(f => f.Id) + 1;
            created = new OutfitFamily(id, string.IsNullOrWhiteSpace(name) ? "Outfit family" : name.Trim(), ids, ids[0], null, category);
            families.Add(created);
        }

        return Saved(created);
    }

    // The saved value, or the store's own error (a ContinueWith would turn a failed save into a bare "task was cancelled").
    private async Task<OutfitFamily> Saved(OutfitFamily family)
    {
        await SaveAsync().ConfigureAwait(false);
        return family;
    }

    /// <summary>
    /// Adds outfits to a family (moving them out of any other family). When <paramref name="outfitId"/>'s own family is gone, the
    /// family is made around <paramref name="anchor"/>: adding a variant to a standalone outfit turns it into a family named after it.
    /// </summary>
    public Task<OutfitFamily> AddAsync(Outfit anchor, IReadOnlyList<long> outfitIds) => AfterLoad(() => AddCore(anchor, outfitIds));

    private Task<OutfitFamily> AddCore(Outfit anchor, IReadOnlyList<long> outfitIds)
    {
        var family = FamilyOf(anchor.Id);
        if (family is null)
            return CreateCore(anchor.Name, [anchor.Id, .. outfitIds.Where(i => i != anchor.Id)], anchor.Category);
        OutfitFamily updated;
        lock (gate)
        {
            var current = families.FirstOrDefault(f => f.Id == family.Id) ?? family;
            var add = outfitIds.Where(i => !current.Variants.Contains(i)).Distinct().ToList();
            families = families.Select(f => f.Id == current.Id ? f : Without(f, add)).OfType<OutfitFamily>().ToList();
            updated = current with { Variants = [.. current.Variants, .. add] };
            Replace(updated);
        }

        return Saved(updated);
    }

    /// <summary>Moves an outfit into another family (or out of all of them with <paramref name="familyId"/> null).</summary>
    public Task MoveAsync(long outfitId, long? familyId) => AfterLoad(() => MoveCore(outfitId, familyId));

    private Task MoveCore(long outfitId, long? familyId)
    {
        lock (gate)
        {
            families = families.Select(f => f.Id == familyId ? f : Without(f, [outfitId])).OfType<OutfitFamily>().ToList();
            if (familyId is { } id && families.FirstOrDefault(f => f.Id == id) is { } target && !target.Variants.Contains(outfitId))
                Replace(target with { Variants = [.. target.Variants, outfitId] });
        }

        return SaveAsync();
    }

    /// <summary>The variant shown in the card's dropdown. Never applies anything.</summary>
    public Task SelectAsync(long familyId, long outfitId) => Update(familyId, f => f.Variants.Contains(outfitId) ? f with { SelectedId = outfitId } : f);

    public Task SetDefaultAsync(long familyId, long outfitId) => Update(familyId, f => f.Variants.Contains(outfitId) ? f with { DefaultId = outfitId } : f);

    public Task RenameAsync(long familyId, string name)
        => string.IsNullOrWhiteSpace(name) ? Task.CompletedTask : Update(familyId, f => f with { Name = name.Trim() });

    public Task SetCategoryAsync(long familyId, string? category)
        => Update(familyId, f => f with { Category = string.IsNullOrWhiteSpace(category) ? null : category.Trim() });

    public Task SetFavouriteAsync(long familyId, bool favourite) => Update(familyId, f => f with { Favourite = favourite });

    /// <summary>Moves the variant at <paramref name="from"/> to <paramref name="to"/>.</summary>
    public Task ReorderAsync(long familyId, int from, int to)
        => Update(familyId, f =>
        {
            if (from < 0 || from >= f.Variants.Count || to < 0 || to >= f.Variants.Count || from == to)
                return f;
            var list = f.Variants.ToList();
            var item = list[from];
            list.RemoveAt(from);
            list.Insert(to, item);
            return f with { Variants = list };
        });

    /// <summary>Removes the grouping only: every variant becomes a standalone outfit again.</summary>
    public Task UngroupAsync(long familyId) => AfterLoad(() => UngroupCore(familyId));

    private Task UngroupCore(long familyId)
    {
        lock (gate)
            families.RemoveAll(f => f.Id == familyId);
        return SaveAsync();
    }

    /// <summary>Drops ids of outfits that no longer exist (after a delete). Returns true if anything changed.</summary>
    public Task<bool> PruneAsync(IReadOnlyCollection<long> existing) => AfterLoad(() => PruneCore(existing));

    private async Task<bool> PruneCore(IReadOnlyCollection<long> existing)
    {
        bool changed;
        lock (gate)
        {
            var before = families;
            families = Normalize(families.Select(f => f with { Variants = f.Variants.Where(existing.Contains).ToList() }).ToList());
            changed = before.Count != families.Count || before.Zip(families).Any(p => !p.First.Variants.SequenceEqual(p.Second.Variants)
                                                                                        || p.First.DefaultId != p.Second.DefaultId
                                                                                        || p.First.SelectedId != p.Second.SelectedId);
        }

        if (changed)
            await SaveAsync().ConfigureAwait(false);
        return changed;
    }

    // ───────────── Gallery ─────────────

    /// <summary>
    /// Gallery cards. Grouped: one card per family (search matches the family or any variant's name, tags, mods…; the category filter
    /// matches the family's or any variant's category; sorting uses the family's name and category, favourites first), showing the variant chosen in its
    /// dropdown, else the worn one, else the default. Expanded: every outfit on its own card, as before families.
    /// </summary>
    public static IReadOnlyList<GalleryEntry> Group(IReadOnlyList<Outfit> visible, IReadOnlyList<OutfitFamily> families, GalleryQuery q, bool grouped,
        IReadOnlySet<long>? worn = null)
    {
        if (!grouped || families.Count == 0)
            return OutfitGallery.Apply(visible, q).Select(o => new GalleryEntry(o, null, [o])).ToList();

        var byId = visible.ToDictionary(o => o.Id);
        var inFamily = new HashSet<long>();
        var entries = new List<(GalleryEntry Entry, DateTimeOffset Created, DateTimeOffset Updated)>();
        foreach (var f in families)
        {
            var variants = f.Variants.Select(id => byId.GetValueOrDefault(id)).OfType<Outfit>().ToList();
            if (variants.Count == 0)
                continue;
            inFamily.UnionWith(variants.Select(v => v.Id));
            // The dropdown choice wins: showing the worn variant first made choosing another one do nothing while one was worn.
            var shown = variants.FirstOrDefault(v => v.Id == f.SelectedId)
                        ?? variants.FirstOrDefault(v => worn?.Contains(v.Id) == true)
                        ?? variants.FirstOrDefault(v => v.Id == f.DefaultId)
                        ?? variants[0];
            entries.Add((new GalleryEntry(shown, f, variants), variants.Min(v => v.CreatedAt), variants.Max(v => v.UpdatedAt)));
        }

        entries.AddRange(visible.Where(o => !inFamily.Contains(o.Id)).Select(o => (new GalleryEntry(o, null, [o]), o.CreatedAt, o.UpdatedAt)));

        var words = q.Search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var list = entries.Where(e => (!q.FavouritesOnly || e.Entry.Favourite)
                                      && (q.Category is null || CategoryMatches(e.Entry, q.Category))
                                      && words.All(w => Matches(e.Entry, w)))
            .OrderByDescending(e => q.FavouritesFirst && e.Entry.Favourite);
        return (q.Sort switch
            {
                OutfitSort.Newest => list.ThenByDescending(e => e.Created),
                OutfitSort.RecentlyChanged => list.ThenByDescending(e => e.Updated),
                OutfitSort.Category => list.ThenBy(e => e.Entry.Category is null ? 1 : 0).ThenBy(e => e.Entry.Category, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(e => e.Entry.Name, StringComparer.OrdinalIgnoreCase),
                _ => list.ThenBy(e => e.Entry.Name, StringComparer.OrdinalIgnoreCase),
            })
            .ThenBy(e => e.Entry.Shown.Id).Select(e => e.Entry).ToList();
    }

    private static bool CategoryMatches(GalleryEntry e, string category)
    {
        bool Is(string? c) => string.Equals(c ?? string.Empty, category, StringComparison.OrdinalIgnoreCase);
        return e.Family is { } f ? (f.Category is not null && Is(f.Category)) || e.Variants.Any(v => Is(v.Category)) : Is(e.Shown.Category);
    }

    private static bool Matches(GalleryEntry e, string word)
    {
        if (e.Family is { } f && (f.Name.Contains(word, StringComparison.OrdinalIgnoreCase) || f.Category?.Contains(word, StringComparison.OrdinalIgnoreCase) == true
                                  || (f.Tags ?? []).Any(t => t.Contains(word, StringComparison.OrdinalIgnoreCase))))
            return true;
        return e.Variants.Any(v => OutfitGallery.Apply([v], new GalleryQuery(word)).Count > 0);
    }

    /// <summary>
    /// Outfits whose names suggest they belong together ("Autumn Vibes - Outdoor", "Autumn Vibes (Indoor)"): standalone outfits sharing a
    /// base name before " - ", " (", ":" or "[" , or whose names start with the same words and differ only by a last word. Suggestions
    /// only — the user decides.
    /// </summary>
    public static IReadOnlyList<(string Name, IReadOnlyList<Outfit> Outfits)> Suggest(IReadOnlyList<Outfit> outfits, IReadOnlyList<OutfitFamily> families)
    {
        var grouped = families.SelectMany(f => f.Variants).ToHashSet();
        return outfits.Where(o => !grouped.Contains(o.Id))
            .GroupBy(o => (BaseName(o.Name), o.ProfileId))
            .Where(g => g.Key.Item1.Length >= 3 && g.Count() > 1)
            .Select(g => (g.Key.Item1, (IReadOnlyList<Outfit>)g.OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase).ToList()))
            .OrderBy(s => s.Item1, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static string BaseName(string name)
    {
        var n = name.Trim();
        foreach (var sep in new[] { " - ", " – ", " (", ":", " [", " | " })
        {
            var i = n.IndexOf(sep, StringComparison.Ordinal);
            if (i > 0)
                return n[..i].Trim();
        }

        var words = n.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length >= 3 ? string.Join(' ', words[..^1]) : n;
    }

    // ───────────── Internals ─────────────

    private static OutfitFamily? Without(OutfitFamily f, IReadOnlyCollection<long> ids)
    {
        if (!f.Variants.Any(ids.Contains))
            return f;
        var rest = f.Variants.Where(v => !ids.Contains(v)).ToList();
        return rest.Count == 0 ? null : Fix(f with { Variants = rest });
    }

    /// <summary>Default and selection always point at a variant.</summary>
    private static OutfitFamily Fix(OutfitFamily f)
    {
        var d = f.Variants.Contains(f.DefaultId) ? f.DefaultId : f.Variants[0];
        var s = f.SelectedId is { } sel && f.Variants.Contains(sel) ? sel : (long?)null;
        return f with { DefaultId = d, SelectedId = s };
    }

    /// <summary>Removes empty families and outfits listed twice (the first family keeps them); ids stay unique.</summary>
    private static List<OutfitFamily> Normalize(IEnumerable<OutfitFamily> list)
    {
        var seen = new HashSet<long>();
        var ids = new HashSet<long>();
        var result = new List<OutfitFamily>();
        foreach (var f in list)
        {
            var variants = (f.Variants ?? []).Where(seen.Add).ToList();
            if (variants.Count == 0 || !ids.Add(f.Id))
                continue;
            result.Add(Fix(f with { Variants = variants, Name = string.IsNullOrWhiteSpace(f.Name) ? "Outfit family" : f.Name }));
        }

        return result;
    }

    private void Replace(OutfitFamily updated)
    {
        var i = families.FindIndex(f => f.Id == updated.Id);
        if (i >= 0)
            families[i] = Fix(updated);
    }

    private Task Update(long familyId, Func<OutfitFamily, OutfitFamily> change) => AfterLoad(() => UpdateCore(familyId, change));

    private Task UpdateCore(long familyId, Func<OutfitFamily, OutfitFamily> change)
    {
        lock (gate)
        {
            if (families.FirstOrDefault(f => f.Id == familyId) is not { } f)
                return Task.CompletedTask;
            Replace(change(f));
        }

        return SaveAsync();
    }

    // One write at a time, each taking the families as they are when it starts: the settings store runs writes on the thread pool, so
    // two quick changes (dragging a variant past several rows) could otherwise be stored in the wrong order and keep an older list.
    private async Task SaveAsync()
    {
        await writes.WaitAsync().ConfigureAwait(false);
        try
        {
            string json;
            lock (gate)
                json = JsonSerializer.Serialize(families, Json);
            await settings.SetAsync(SettingsKey, json).ConfigureAwait(false);
        }
        finally
        {
            writes.Release();
        }
    }
}
