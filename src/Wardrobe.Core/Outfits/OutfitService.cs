using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Classification;
using Wardrobe.Core.Library;
using Wardrobe.Contracts.Priority;
using Wardrobe.Core.Priority;
using Wardrobe.Core.Profiles;

namespace Wardrobe.Core.Outfits;

public enum ChangeKind
{
    Enable,
    Disable,
    SetOptions,
    SetPriority,
}

/// <summary>One change applying an outfit would make. <see cref="Optional"/> changes can be unticked in the confirmation.</summary>
public sealed record PlannedChange(ModId Mod, string Name, ChangeKind Kind, string Detail, bool Optional, string? Group = null, IReadOnlyList<string>? Options = null,
    int? Priority = null);

public sealed record OutfitPlan(Outfit Outfit, CollectionInfo Collection, IReadOnlyList<PlannedChange> Changes, IReadOnlyList<OutfitMod> Missing,
    IReadOnlyList<string>? Warnings = null)
{
    /// <summary>A saved snapshot look is applied (it takes the place of a linked design).</summary>
    public bool AppliesLook => Outfit.Snapshot is { HasGlamourer: true };

    public bool AppliesDesign => !AppliesLook && Outfit.DesignId is not null;

    /// <summary>The snapshot restores the saved priorities itself, so Smart Priority does not re-rank the outfit's mods afterwards.</summary>
    public bool RestoresPriorities => Outfit.Snapshot is { } s && (s.Parts & LookParts.ModPriorities) != 0;
}

/// <summary>What one apply changed, so it can be undone.</summary>
public sealed record UndoRecord(string OutfitName, CollectionInfo Collection, IReadOnlyList<(ModId Mod, bool WasEnabled, IReadOnlyDictionary<string, IReadOnlyList<string>> Options)> Before, string? GlamourerState, DateTimeOffset AppliedAt,
    IReadOnlyList<long>? PriorityTransactions = null, IReadOnlyList<(ModId Mod, int Priority)>? PrioritiesBefore = null);

/// <summary>What "Save outfit" in the save dialog sends. <see cref="Mods"/> are the mods ticked for the look (empty for Appearance only).</summary>
public sealed record SaveLookRequest(
    long Id,
    string Name,
    string? Category,
    IReadOnlyList<string> Tags,
    CaptureMode Mode,
    LookParts Parts,
    IReadOnlyList<ModId> Mods,
    string? GlamourerState,
    string? Note,
    string? ImageFile,
    long? ProfileId,
    // False when editing without "Capture my current look": mods already in the outfit keep their saved options and priority.
    bool RefreshModSettings = true,
    // How ImageFile was cropped from the original screenshot; null = ImageFile is the screenshot itself.
    PictureEdit? PictureEdit = null);

/// <summary>The look as it is now, read when the save dialog opens or the capture mode changes.</summary>
public sealed record LookCapture(CaptureMode Mode, string? GlamourerState, string? GlamourerProblem, IReadOnlyList<ModRow> Mods, bool FromWornItems);

public sealed record ApplyOutcome(int Applied, IReadOnlyList<string> Problems);

public static class OutfitPlanner
{
    /// <summary>Default scope: outfits switch other clothing and accessory mods off, nothing else.</summary>
    public static readonly IReadOnlyList<string> DefaultScope = ["clothing", "accessories"];

    /// <summary>True when one of the mod's primary categories lies in the scope.</summary>
    public static bool InScope(IEnumerable<string> primaryCategories, IReadOnlyList<string> scope)
        => primaryCategories.Any(k => Taxonomy.SelfAndAncestors(k).Any(scope.Contains));

    /// <summary>
    /// Works out every change: enable the outfit's mods and set their saved options; switch off other enabled mods in the
    /// outfit's scope that change the same game files as the outfit's mods (optional, listed for confirmation). Mods that don't
    /// collide with the outfit stay on; mods outside the scope are never touched (Smart Priority makes the outfit win those).
    /// Without <paramref name="activePaths"/> (no analysis available) every enabled mod in scope is offered, as before.
    /// </summary>
    /// <param name="activePaths">Game paths each mod redirects with the options it will run with (outfit mods: the outfit's options).</param>
    public static OutfitPlan Plan(
        Outfit outfit,
        CollectionInfo collection,
        IReadOnlyList<ModRow> rows,
        IReadOnlyDictionary<ModId, ModSettings> settings,
        Func<ModId, IEnumerable<string>> primaryCategories,
        IReadOnlyDictionary<ModId, HashSet<string>>? activePaths = null)
    {
        var byId = rows.ToDictionary(r => r.Id);
        var inOutfit = outfit.Mods.Select(m => m.Mod).ToHashSet();
        var changes = new List<PlannedChange>();
        var missing = new List<OutfitMod>();

        // Outfits saved before snapshots (no Snapshot) behave as before: switch mods on and set their options.
        var parts = outfit.Snapshot?.Parts ?? LookParts.EnabledMods | LookParts.ModOptions;
        var enableMods = (parts & LookParts.EnabledMods) != 0;
        var setOptions = (parts & LookParts.ModOptions) != 0;
        var setPriorities = (parts & LookParts.ModPriorities) != 0;

        foreach (var m in outfit.Mods)
        {
            if (!byId.TryGetValue(m.Mod, out var row))
            {
                missing.Add(m);
                continue;
            }

            if (!row.Enabled)
            {
                if (!enableMods)
                    continue; // left off: its options and priority only matter once it is on
                changes.Add(new PlannedChange(m.Mod, row.Name, ChangeKind.Enable, "switch on", false));
            }

            var current = settings.TryGetValue(m.Mod, out var s) ? s.SelectedOptions : new Dictionary<string, IReadOnlyList<string>>();
            if (setOptions)
                foreach (var (group, wanted) in m.Options)
                {
                    var now = current.TryGetValue(group, out var o) ? o : [];
                    if (!now.ToHashSet(StringComparer.Ordinal).SetEquals(wanted))
                        changes.Add(new PlannedChange(m.Mod, row.Name, ChangeKind.SetOptions,
                            $"{group}: {(wanted.Count == 0 ? "none" : string.Join(", ", wanted))}", false, group, wanted));
                }

            if (setPriorities && m.Priority is { } wantedPriority && s?.Priority != wantedPriority)
                changes.Add(new PlannedChange(m.Mod, row.Name, ChangeKind.SetPriority,
                    $"priority {(s is null ? "?" : s.Priority.ToString(System.Globalization.CultureInfo.InvariantCulture))} → {wantedPriority}", false, Priority: wantedPriority));
        }

        if (!enableMods)
            return new OutfitPlan(outfit, collection, changes, missing);

        // A full collection snapshot puts the whole collection back: every other mod that is on now was off when it was saved.
        if (outfit.Snapshot is { Mode: CaptureMode.FullCollection })
        {
            foreach (var row in rows.Where(r => r.Enabled && !inOutfit.Contains(r.Id)).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
                changes.Add(new PlannedChange(row.Id, row.Name, ChangeKind.Disable, "switch off (was off when this look was saved)", true));
            return new OutfitPlan(outfit, collection, changes, missing);
        }

        // Files the outfit needs. Body/skin and other shared files many mods rely on don't make a mod "conflict" with the outfit.
        var outfitFiles = activePaths is null
            ? null
            : outfit.Mods.Where(m => byId.ContainsKey(m.Mod)).SelectMany(m => activePaths.GetValueOrDefault(m.Mod) ?? [])
                .Where(p => !Priority.ActiveResources.IsSharedDependency(p)).ToHashSet(StringComparer.Ordinal);
        var notChecked = new List<string>();
        foreach (var row in rows.Where(r => r.Enabled && !inOutfit.Contains(r.Id)).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (!InScope(primaryCategories(row.Id), outfit.Scope.Count > 0 ? outfit.Scope : DefaultScope))
                continue;
            if (outfitFiles is null)
            {
                changes.Add(new PlannedChange(row.Id, row.Name, ChangeKind.Disable, "switch off (not part of this outfit)", true));
                continue;
            }

            if (activePaths!.GetValueOrDefault(row.Id) is not { } paths)
            {
                notChecked.Add(row.Name);
                continue;
            }

            var shared = paths.Count(outfitFiles.Contains);
            if (shared > 0)
                changes.Add(new PlannedChange(row.Id, row.Name, ChangeKind.Disable,
                    $"switch off (changes {shared} of the same file{(shared == 1 ? "" : "s")} as this outfit)", true));
        }

        var warnings = notChecked.Count == 0 ? null : new List<string>
        {
            $"Not checked for conflicts (not analysed yet), left on: {string.Join(", ", notChecked.Take(6))}{(notChecked.Count > 6 ? $" and {notChecked.Count - 6} more" : "")}.",
        };
        return new OutfitPlan(outfit, collection, changes, missing, warnings);
    }
}

/// <summary>
/// Saves, plans, applies and undoes outfits for the local player's collection. Applying only happens after the user
/// confirmed the plan; the previous mod states and the full previous Glamourer look are kept for one undo.
/// </summary>
public sealed class OutfitService(IModEngine engine, ModLibraryService library, CategoryIndex categories, IOutfitStore store, IGlamourerBridge? glamourer,
    SmartPriorityService? priority = null, ProfileService? profiles = null)
{
    private volatile IReadOnlyList<Outfit> outfits = [];

    public IReadOnlyList<Outfit> Outfits => outfits;
    public UndoRecord? LastApply { get; private set; }
    public bool IsBusy { get; private set; }
    public string? LastError { get; private set; }

    public bool CanApply => engine.Capabilities.Supports(EngineCapability.SetModEnabled)
                            && engine.Capabilities.Supports(EngineCapability.ReadModSettings);

    public async Task ReloadAsync(CancellationToken ct = default) => outfits = await store.GetAllAsync(ct).ConfigureAwait(false);

    /// <summary>Outfits for the active profile plus shared ones; every outfit when no profile is active.</summary>
    public IReadOnlyList<Outfit> VisibleOutfits()
        => profiles?.Active is { } p ? outfits.Where(o => o.ProfileId is null || o.ProfileId == p.Id).ToList() : outfits;

    /// <summary>
    /// An outfit made from a Glamourer design: its design plus the mods the design links (only those it switches on, with the
    /// design's options). Not saved; apply it directly or save it to edit it.
    /// </summary>
    public Outfit FromDesign(GlamourerDesign design, IReadOnlyList<GlamourerDesignMod> mods)
        => new(0, design.Name,
            mods.Where(m => m.Enabled).DistinctBy(m => m.Mod).Select(m => new OutfitMod(m.Mod, m.Name, m.Options)).ToList(),
            OutfitPlanner.DefaultScope, design.Id, design.Name, "From Glamourer", DateTimeOffset.Now, DateTimeOffset.Now, profiles?.Active?.Id);

    /// <summary>The saved outfit already made from this design, if any.</summary>
    public Outfit? SavedFor(Guid design) => outfits.FirstOrDefault(o => o.DesignId == design);

    /// <summary>
    /// The current look: enabled clothing/accessory mods that change an item you are wearing right now (Glamourer's state).
    /// Falls back to every enabled clothing/accessory mod when Glamourer is not available or nothing matches.
    /// </summary>
    public async Task<(IReadOnlyList<ModRow> Mods, bool FromWornItems)> CurrentLookAsync(CancellationToken ct = default)
    {
        var candidates = CurrentOutfitMods();
        if (glamourer is null)
            return (candidates, false);
        var (r, worn) = await glamourer.GetWornAsync(ct).ConfigureAwait(false);
        if (!r.Ok || worn.Count == 0)
            return (candidates, false);
        var ids = worn.Select(w => w.ItemId).ToHashSet();
        var wearing = candidates.Where(m => categories.AffectedFor(m.Id).Any(i => i.Kind == Contracts.GameData.GameEntityKind.Item && ids.Contains(i.Id))).ToList();
        return wearing.Count > 0 ? (wearing, true) : (candidates, false);
    }

    /// <summary>Enabled mods that are clothing or accessories: the default selection when saving the current look.</summary>
    public IReadOnlyList<ModRow> CurrentOutfitMods()
        => library.Snapshot.Mods.Where(r => r.Enabled && OutfitPlanner.InScope(Primary(r.Id), OutfitPlanner.DefaultScope)).ToList();

    /// <summary>Saves the given mods with their current options (and an optional Glamourer design) as an outfit.</summary>
    public async Task<long> SaveAsync(long id, string name, IReadOnlyList<ModId> mods, GlamourerDesign? design, string? note, CancellationToken ct = default, long? profileId = null)
    {
        var snap = library.Snapshot;
        if (snap.Collection is not { } collection)
            throw new InvalidOperationException("No collection is active for your character.");
        var all = await engine.Settings.GetAllAsync(collection.Id, ct: ct).ConfigureAwait(false);
        var settings = all.IsSuccess ? all.Value! : new Dictionary<ModId, ModSettings>();
        var names = snap.Mods.ToDictionary(r => r.Id, r => r.Name);
        var outfitMods = mods.Distinct().Select(m => new OutfitMod(m, names.GetValueOrDefault(m, m.Directory),
            settings.TryGetValue(m, out var s) ? s.SelectedOptions : new Dictionary<string, IReadOnlyList<string>>(), s?.Priority)).ToList();

        var existing = outfits.FirstOrDefault(o => o.Id == id);
        var outfit = new Outfit(id, name.Trim(), outfitMods, existing?.Scope ?? OutfitPlanner.DefaultScope, design?.Id, design?.Name, note,
            existing?.CreatedAt ?? DateTimeOffset.Now, DateTimeOffset.Now, profileId, existing?.Category, existing?.Tags, existing?.ImageFile, existing?.Snapshot, existing?.Favourite ?? false,
            existing?.PictureEdit);
        var newId = await store.SaveAsync(outfit, ct).ConfigureAwait(false);
        await ReloadAsync(ct).ConfigureAwait(false);
        return newId;
    }

    /// <summary>
    /// Reads the look as it is now for the save dialog: Glamourer's full state (when Glamourer is there) and the mods the mode
    /// suggests — the clothing/accessory mods behind what you wear (Complete outfit), none (Appearance only), or every mod that is
    /// on (Full collection snapshot).
    /// </summary>
    public async Task<LookCapture> CaptureAsync(CaptureMode mode, CancellationToken ct = default)
    {
        string? state = null;
        string? problem = null;
        if (glamourer is null)
            problem = "Glamourer is not connected, so only mods can be saved.";
        else
        {
            var (r, json) = await glamourer.GetPlayerStateJsonAsync(ct).ConfigureAwait(false);
            if (r.Ok)
                state = json;
            else
                problem = r.Error ?? "Glamourer could not read your current look.";
        }

        switch (mode)
        {
            case CaptureMode.AppearanceOnly:
                return new LookCapture(mode, state, problem, [], false);
            case CaptureMode.FullCollection:
                return new LookCapture(mode, state, problem, library.Snapshot.Mods.Where(r => r.Enabled).ToList(), false);
            default:
                var (mods, fromWorn) = await CurrentLookAsync(ct).ConfigureAwait(false);
                return new LookCapture(mode, state, problem, mods, fromWorn);
        }
    }

    /// <summary>Names of the game items the given mods change (for "Changed items" in a snapshot).</summary>
    public IReadOnlyList<string> ChangedItemsOf(IEnumerable<ModId> mods)
        => mods.SelectMany(categories.AffectedFor).Where(i => i.Kind == Contracts.GameData.GameEntityKind.Item)
            .Select(i => i.Name).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Saves a look from the save dialog: the mods with their current options and priorities, the full Glamourer state, and the
    /// parts the user ticked. Editing keeps the outfit's scope, linked design and creation date.
    /// </summary>
    public async Task<long> SaveLookAsync(SaveLookRequest request, CancellationToken ct = default)
    {
        var snap = library.Snapshot;
        var settings = new Dictionary<ModId, ModSettings>();
        if (request.Mods.Count > 0)
        {
            if (snap.Collection is not { } collection)
                throw new InvalidOperationException("No collection is active for your character.");
            var all = await engine.Settings.GetAllAsync(collection.Id, ct: ct).ConfigureAwait(false);
            if (all.IsSuccess)
                settings = all.Value!.ToDictionary();
        }

        var names = snap.Mods.ToDictionary(r => r.Id, r => r.Name);
        var existing = outfits.FirstOrDefault(o => o.Id == request.Id);
        var kept = request.RefreshModSettings ? new Dictionary<ModId, OutfitMod>() : (existing?.Mods ?? []).ToDictionary(m => m.Mod);
        var mods = request.Mods.Distinct().Select(m =>
        {
            if (kept.TryGetValue(m, out var saved))
                return saved;
            var s = settings.GetValueOrDefault(m);
            return new OutfitMod(m, names.GetValueOrDefault(m, m.Directory),
                s?.SelectedOptions ?? new Dictionary<string, IReadOnlyList<string>>(), s?.Priority);
        }).ToList();

        var parts = request.Parts;
        if (request.GlamourerState is null)
            parts &= ~LookParts.Glamourer;
        var changed = (parts & LookParts.ChangedItems) != 0 ? ChangedItemsOf(request.Mods) : [];
        var snapshot = new OutfitSnapshot(request.Mode, parts, request.GlamourerState, changed, snap.Collection?.Name);

        var tags = request.Tags.Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var outfit = new Outfit(request.Id, request.Name.Trim(), mods, existing?.Scope ?? OutfitPlanner.DefaultScope,
            snapshot.HasGlamourer ? null : existing?.DesignId, snapshot.HasGlamourer ? null : existing?.DesignName,
            string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
            existing?.CreatedAt ?? DateTimeOffset.Now, DateTimeOffset.Now, request.ProfileId,
            string.IsNullOrWhiteSpace(request.Category) ? null : request.Category.Trim(), tags, request.ImageFile, snapshot, existing?.Favourite ?? false,
            request.ImageFile is null ? null : request.PictureEdit);
        var id = await store.SaveAsync(outfit, ct).ConfigureAwait(false);
        await ReloadAsync(ct).ConfigureAwait(false);
        return id;
    }

    /// <summary>Categories used by saved outfits plus the usual ones, for the save dialog's list.</summary>
    public IReadOnlyList<string> Categories()
        => new[] { "Casual", "Formal", "Battle", "Sleepwear", "Swimwear", "Seasonal", "Roleplay", "Photography" }
            .Concat(outfits.Select(o => o.Category).OfType<string>())
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Stars or un-stars an outfit. Nothing else about it changes.</summary>
    public Task SetFavouriteAsync(long id, bool favourite, CancellationToken ct = default)
        => outfits.FirstOrDefault(o => o.Id == id) is { } o ? SaveOutfitAsync(o with { Favourite = favourite }, ct) : Task.CompletedTask;

    /// <summary>Whether any saved outfit still uses the picture file (as its shown picture or as the original it was cropped from).</summary>
    public bool PictureInUse(string file) => outfits.Any(o => o.PictureFiles.Contains(file));

    /// <summary>
    /// Gives an outfit a (new or re-cropped) picture: <paramref name="imageFile"/> is shown, <paramref name="edit"/> says how it was made from
    /// the original screenshot (null = it is the screenshot itself). Its look, mods, settings and automation are not touched.
    /// </summary>
    public Task SetImageAsync(long id, string? imageFile, PictureEdit? edit = null, CancellationToken ct = default)
        => outfits.FirstOrDefault(o => o.Id == id) is { } o
            ? SaveOutfitAsync(o with { ImageFile = imageFile, PictureEdit = imageFile is null ? null : edit }, ct)
            : Task.CompletedTask;

    /// <summary>
    /// Ids of the given outfits that are verifiably in place now (<see cref="OutfitGallery.IsApplied"/>): one read of the
    /// collection's settings and, when an outfit has a saved look, one read of Glamourer's state.
    /// </summary>
    public async Task<IReadOnlySet<long>> AppliedAsync(IReadOnlyList<Outfit> candidates, CancellationToken ct = default)
    {
        if (candidates.Count == 0 || library.Snapshot.Collection is not { } collection || !engine.Capabilities.Supports(EngineCapability.ReadModSettings))
            return new HashSet<long>();
        var all = await engine.Settings.GetAllAsync(collection.Id, ct: ct).ConfigureAwait(false);
        if (!all.IsSuccess)
            return new HashSet<long>();
        string? state = null;
        if (glamourer is not null && candidates.Any(o => o.Snapshot is { HasGlamourer: true }))
            (_, state) = await glamourer.GetPlayerStateJsonAsync(ct).ConfigureAwait(false);
        return candidates.Where(o => OutfitGallery.IsApplied(o, all.Value!, state)).Select(o => o.Id).ToHashSet();
    }

    /// <summary>
    /// Why "Wear This" (and automation) should stop and show the changes instead of applying at once: mods that are not installed, a
    /// full collection snapshot that would switch mods off, or a look/design that needs Glamourer when it is not there.
    /// Empty = the outfit can be worn with one click. The plan's <see cref="OutfitPlan.Warnings"/> (body fit, another profile, mods not
    /// analysed yet) are only notes: they are shown, but never stop wearing.
    /// </summary>
    public IReadOnlyList<string> AttentionFor(OutfitPlan plan)
    {
        var list = new List<string>();
        if (plan.Missing.Count > 0)
            list.Add($"{plan.Missing.Count} mod(s) of this outfit are not installed.");
        if (plan.Outfit.Snapshot is { Mode: CaptureMode.FullCollection } && plan.Changes.Any(c => c.Kind == ChangeKind.Disable))
            list.Add("This snapshot would switch off mods that are on now.");
        if ((plan.AppliesLook || plan.AppliesDesign) && glamourer is not { IsAvailable: true })
            list.Add("Glamourer is not available, so the look would be skipped.");
        return list;
    }

    /// <summary>Saves an outfit as given (used for outfits made from Glamourer designs, which keep the design's options).</summary>
    public async Task<long> SaveOutfitAsync(Outfit outfit, CancellationToken ct = default)
    {
        var id = await store.SaveAsync(outfit, ct).ConfigureAwait(false);
        await ReloadAsync(ct).ConfigureAwait(false);
        return id;
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await store.DeleteAsync(id, ct).ConfigureAwait(false);
        await ReloadAsync(ct).ConfigureAwait(false);
    }

    public async Task<OutfitPlan> PlanAsync(Outfit outfit, CancellationToken ct = default)
    {
        var snap = library.Snapshot;
        if (snap.Collection is not { } collection)
            throw new InvalidOperationException("No collection is active for your character.");
        var all = await engine.Settings.GetAllAsync(collection.Id, ct: ct).ConfigureAwait(false);
        var settings = all.IsSuccess ? all.Value! : new Dictionary<ModId, ModSettings>();

        // Which files every enabled mod and every outfit mod (with the outfit's options) changes, from the stored analysis.
        IReadOnlyDictionary<ModId, HashSet<string>>? active = null;
        if (priority is not null)
        {
            var mods = snap.Mods.Where(r => r.Enabled).Select(r => r.Id).Concat(outfit.Mods.Select(m => m.Mod)).ToHashSet();
            var overrides = outfit.Mods.ToDictionary(m => m.Mod, m =>
            {
                var merged = new Dictionary<string, IReadOnlyList<string>>(settings.GetValueOrDefault(m.Mod)?.SelectedOptions ?? new Dictionary<string, IReadOnlyList<string>>());
                foreach (var (g, o) in m.Options)
                    merged[g] = o;
                return (IReadOnlyDictionary<string, IReadOnlyList<string>>)merged;
            });
            active = await priority.ActivePathsAsync(mods, settings, overrides, ct).ConfigureAwait(false);
        }

        var plan = OutfitPlanner.Plan(outfit, collection, snap.Mods, settings, Primary, active);
        return plan with { Warnings = [.. Warnings(outfit), .. plan.Warnings ?? []] };
    }

    private List<string> Warnings(Outfit outfit)
    {
        var list = new List<string>();
        if (profiles is null)
            return list;
        if (profiles.CollectionWarning() is { } w)
            list.Add(w);
        if (outfit.ProfileId is { } pid && profiles.Active is { } active && active.Id != pid)
            list.Add($"This outfit belongs to profile '{profiles.Profiles.FirstOrDefault(p => p.Id == pid)?.Name ?? "?"}', not '{active.Name}'.");
        foreach (var m in outfit.Mods)
            if (profiles.FitOf(m.Mod) is { Fit: BodyFit.OtherBody } fit)
                list.Add($"{m.Name}: {fit.Describe()}");
        return list;
    }

    /// <summary>Applies a confirmed plan, skipping the optional changes the user unticked.</summary>
    public async Task<ApplyOutcome> ApplyAsync(OutfitPlan plan, IReadOnlySet<ModId> keepEnabled, CancellationToken ct = default)
    {
        IsBusy = true;
        LastError = null;
        var problems = new List<string>();
        try
        {
            var changes = plan.Changes.Where(c => !(c.Optional && keepEnabled.Contains(c.Mod))).ToList();
            var collection = plan.Collection;

            // Remember everything first, so undo is possible even if a step fails half way.
            var all = await engine.Settings.GetAllAsync(collection.Id, ct: ct).ConfigureAwait(false);
            var before = changes.Select(c => c.Mod).Distinct().Select(m =>
            {
                var s = all.IsSuccess && all.Value!.TryGetValue(m, out var v) ? v : null;
                return (m, s?.Enabled ?? false, s?.SelectedOptions ?? (IReadOnlyDictionary<string, IReadOnlyList<string>>)new Dictionary<string, IReadOnlyList<string>>());
            }).ToList();

            string? glamourerState = null;
            if ((plan.AppliesDesign || plan.AppliesLook) && glamourer is { IsAvailable: true })
            {
                var (r, state) = await glamourer.GetPlayerStateAsync(ct).ConfigureAwait(false);
                if (r.Ok)
                    glamourerState = state;
                else
                    problems.Add($"Glamourer {(plan.AppliesLook ? "look" : "design")} skipped: {r.Error}");
            }

            var prioritiesBefore = changes.Where(c => c.Kind == ChangeKind.SetPriority).Select(c => c.Mod).Distinct()
                .Select(m => (m, all.IsSuccess && all.Value!.TryGetValue(m, out var v) ? v.Priority : 0)).ToList();
            LastApply = new UndoRecord(plan.Outfit.Name, collection, before, glamourerState, DateTimeOffset.Now, PrioritiesBefore: prioritiesBefore);

            var applied = 0;
            // Switch off first, then on, so two outfits never overlap mid-way.
            foreach (var c in changes.OrderBy(c => c.Kind switch { ChangeKind.Disable => 0, ChangeKind.Enable => 1, ChangeKind.SetOptions => 2, _ => 3 }))
            {
                var r = c.Kind switch
                {
                    ChangeKind.Disable => await engine.Settings.SetEnabledAsync(collection.Id, c.Mod, false, ct).ConfigureAwait(false),
                    ChangeKind.Enable => await engine.Settings.SetEnabledAsync(collection.Id, c.Mod, true, ct).ConfigureAwait(false),
                    ChangeKind.SetPriority => await engine.Settings.SetPriorityAsync(collection.Id, c.Mod, c.Priority!.Value, ct).ConfigureAwait(false),
                    _ => await engine.Settings.SetOptionsAsync(collection.Id, c.Mod, c.Group!, c.Options!, ct).ConfigureAwait(false),
                };
                if (r.IsSuccess)
                    applied++;
                else
                    problems.Add($"{c.Name}: {r.Message ?? r.Status.ToString()}");
            }

            var priorityTx = plan.RestoresPriorities ? new List<long>() : await WinConflictsAsync(plan, problems, ct).ConfigureAwait(false);
            if (priorityTx.Count > 0)
                LastApply = LastApply with { PriorityTransactions = priorityTx };

            if (glamourerState is not null && plan.AppliesLook && plan.Outfit.Snapshot is { GlamourerState: { } look } snapshot)
            {
                string? filtered = null;
                try
                {
                    filtered = LookFilter.Filter(look, snapshot.Parts);
                }
                catch (Exception e)
                {
                    problems.Add($"The saved Glamourer look could not be read: {e.Message}");
                }

                if (filtered is not null)
                {
                    var r = await glamourer!.ApplyPlayerStateJsonAsync(filtered, ct).ConfigureAwait(false);
                    if (!r.Ok)
                        problems.Add(r.Error ?? "Applying the saved look failed.");
                }
            }
            else if (glamourerState is not null && plan.Outfit.DesignId is { } design)
            {
                var r = await glamourer!.ApplyDesignToPlayerAsync(design, ct).ConfigureAwait(false);
                if (!r.Ok)
                    problems.Add(r.Error ?? "Glamourer design failed.");
            }

            await RedrawAsync(problems, ct).ConfigureAwait(false);
            _ = library.RefreshAsync(ct);
            return new ApplyOutcome(applied, problems);
        }
        catch (Exception e)
        {
            LastError = e.Message;
            problems.Add(e.Message);
            return new ApplyOutcome(0, problems);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Smart Priority for the outfit: each outfit mod is made to win the files it shares with enabled mods outside the outfit,
    /// where that is straightforward (no protections, no body/skin or cross-slot side effects). Conflicts between the outfit's
    /// own mods are left as they are. Anything that would need a decision is reported, not changed.
    /// </summary>
    private async Task<List<long>> WinConflictsAsync(OutfitPlan plan, List<string> problems, CancellationToken ct)
    {
        var ids = new List<long>();
        if (priority is null || !priority.Settings.Enabled || !priority.Settings.LastSelectedWins
            || !engine.Capabilities.Supports(EngineCapability.SetModPriority))
            return ids;

        var installed = library.Snapshot.Mods.Select(r => r.Id).ToHashSet();
        var outfitMods = plan.Outfit.Mods.Select(m => m.Mod).Where(installed.Contains).ToHashSet();
        foreach (var mod in outfitMods)
        {
            var (p, error) = await priority.PlanAsync(mod, false, ct, outfitMods).ConfigureAwait(false);
            if (p is null)
            {
                problems.Add($"Priority check skipped for {mod.Directory}: {error}");
                continue;
            }

            if (p.Outcome is PlanOutcome.Blocked or PlanOutcome.CannotWin)
                problems.Add($"{p.ModName} was not raised: {p.BlockReason}");
            else if (p.ChangesPriority && p.RequiresConfirmation)
                problems.Add($"{p.ModName} was not raised because it needs your decision ({p.SideEffects[0]}). Use Check conflicts on the mod.");
            else if (p.ChangesPriority)
            {
                var r = await priority.ActivateAsync(p, ct, outfitMods).ConfigureAwait(false);
                if (r.TransactionId is { } id)
                    ids.Add(id);
                if (!r.Applied)
                    problems.Add($"{p.ModName}: {r.Summary}");
            }
        }

        return ids;
    }

    /// <summary>Restores the mod states and Glamourer look from before the last apply.</summary>
    public async Task<ApplyOutcome> UndoAsync(CancellationToken ct = default)
    {
        if (LastApply is not { } undo)
            return new ApplyOutcome(0, ["Nothing to undo."]);
        var outcome = await RestoreAsync(undo, ct).ConfigureAwait(false);
        if (ReferenceEquals(LastApply, undo))
            LastApply = null;
        return outcome;
    }

    /// <summary>
    /// Puts back what a record says was there before (mods, options, priorities, Smart Priority changes, Glamourer look). Used by Undo
    /// and by automation's "restore the look from before automation" fallback.
    /// </summary>
    public async Task<ApplyOutcome> RestoreAsync(UndoRecord undo, CancellationToken ct = default)
    {
        IsBusy = true;
        var problems = new List<string>();
        var restored = 0;
        try
        {
            // Priorities first: their undo checks that the settings are still what Wardrobe set.
            if (priority is not null)
                foreach (var id in (undo.PriorityTransactions ?? []).Reverse())
                {
                    var u = await priority.UndoAsync(id, ct: ct).ConfigureAwait(false);
                    problems.AddRange(u.Skipped.Select(s => $"Priority left alone: {s}"));
                    problems.AddRange(u.Errors);
                }

            foreach (var (mod, wasPriority) in undo.PrioritiesBefore ?? [])
            {
                var r = await engine.Settings.SetPriorityAsync(undo.Collection.Id, mod, wasPriority, ct).ConfigureAwait(false);
                if (!r.IsSuccess && r.Status != EngineStatus.NothingChanged)
                    problems.Add($"{mod.Directory}: {r.Message ?? r.Status.ToString()}");
            }

            foreach (var (mod, wasEnabled, options) in undo.Before.OrderBy(b => b.WasEnabled))
            {
                foreach (var (group, opts) in options)
                {
                    var r = await engine.Settings.SetOptionsAsync(undo.Collection.Id, mod, group, opts, ct).ConfigureAwait(false);
                    if (!r.IsSuccess && r.Status != EngineStatus.NothingChanged)
                        problems.Add($"{mod.Directory}: {r.Message ?? r.Status.ToString()}");
                }

                var e = await engine.Settings.SetEnabledAsync(undo.Collection.Id, mod, wasEnabled, ct).ConfigureAwait(false);
                if (e.IsSuccess)
                    restored++;
                else
                    problems.Add($"{mod.Directory}: {e.Message ?? e.Status.ToString()}");
            }

            if (undo.GlamourerState is { } state && glamourer is not null)
            {
                var r = await glamourer.ApplyPlayerStateAsync(state, ct).ConfigureAwait(false);
                if (!r.Ok)
                    problems.Add(r.Error ?? "Could not restore the Glamourer look.");
            }

            await RedrawAsync(problems, ct).ConfigureAwait(false);
            _ = library.RefreshAsync(ct);
            return new ApplyOutcome(restored, problems);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RedrawAsync(List<string> problems, CancellationToken ct)
    {
        if (!engine.Capabilities.Supports(EngineCapability.Redraw))
            return;
        var r = await engine.Redraw.RedrawAsync(RedrawScope.LocalPlayer, ct: ct).ConfigureAwait(false);
        if (!r.IsSuccess)
            problems.Add($"Redraw: {r.Message ?? r.Status.ToString()}");
    }

    private IEnumerable<string> Primary(ModId mod) => categories.PrimaryFor(mod).Select(c => c.CategoryKey);
}

public static class UndoRecords
{
    /// <summary>
    /// One record that restores what was there before both: for each mod the earlier saved state wins, the earlier Glamourer look wins,
    /// and Smart Priority changes are kept in order. Used to remember the look from before automation started changing it.
    /// </summary>
    public static UndoRecord Merge(UndoRecord earlier, UndoRecord later)
    {
        var before = earlier.Before.ToList();
        before.AddRange(later.Before.Where(b => before.All(e => e.Mod != b.Mod)));
        var priorities = (earlier.PrioritiesBefore ?? []).ToList();
        priorities.AddRange((later.PrioritiesBefore ?? []).Where(p => priorities.All(e => e.Mod != p.Mod)));
        return earlier with
        {
            OutfitName = "the look from before automation",
            Before = before,
            GlamourerState = earlier.GlamourerState ?? later.GlamourerState,
            PriorityTransactions = [.. earlier.PriorityTransactions ?? [], .. later.PriorityTransactions ?? []],
            PrioritiesBefore = priorities,
        };
    }
}
