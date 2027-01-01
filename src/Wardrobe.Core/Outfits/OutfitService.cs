using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Contracts.Profiles;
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
    public bool RestoresPriorities => Outfit.Snapshot is { } s && (s.Parts & LookParts.ModPriorities) != 0 && Outfit.Mods.Any(m => m.Priority is not null);

    /// <summary>Highest priority each outfit mod may get without covering an always-on mod (<see cref="OutfitPlanner.Ceilings"/>).</summary>
    public IReadOnlyDictionary<ModId, int>? Ceilings { get; init; }
}

/// <summary>What one apply changed, so it can be undone.</summary>
public sealed record UndoRecord(string OutfitName, CollectionInfo Collection, IReadOnlyList<(ModId Mod, bool WasEnabled, IReadOnlyDictionary<string, IReadOnlyList<string>> Options)> Before, string? GlamourerState, DateTimeOffset AppliedAt,
    IReadOnlyList<PriorityRaise>? Raises = null, IReadOnlyList<(ModId Mod, int Priority)>? PrioritiesBefore = null,
    // Customize+ and Simple Heels overrides from before (null when the apply did not touch them).
    ExternalBefore? External = null,
    // Whose look this is (null: not known, e.g. nobody was logged in).
    ulong? ContentId = null,
    // Mods from Before that had no settings of their own (they followed a parent collection).
    IReadOnlyList<ModId>? Inherited = null)
{
    /// <summary>Stays the same when part of the record is taken out after a first try.</summary>
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>What is left when everything but the Glamourer look was put back.</summary>
    public UndoRecord LookOnly() => this with { Before = [], Raises = null, PrioritiesBefore = null, External = null, Inherited = null };
}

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
    PictureEdit? PictureEdit = null,
    // Complete appearance capture: the parts captured (null = the old clothing-only capture), what each mod contributes, the
    // Customize+ and Simple Heels parts, and what could not be captured.
    AppearanceCategory? Categories = null,
    IReadOnlyDictionary<ModId, ModAppearance>? Appearance = null,
    BodyScaleSnapshot? BodyScale = null,
    HeelsSnapshot? Heels = null,
    IReadOnlyList<string>? Gaps = null,
    // Mods whose options and priority are taken from the collection now even when RefreshModSettings is false ("Update from current").
    IReadOnlySet<ModId>? Refresh = null);

/// <summary>The look as it is now, read when the save dialog opens or the capture mode changes.</summary>
public sealed record LookCapture(CaptureMode Mode, string? GlamourerState, string? GlamourerProblem, IReadOnlyList<ModRow> Mods, bool FromWornItems,
    AppearanceDetection? Detection = null, ExternalCaptureResult? External = null)
{
    /// <summary>False when the look could not be read although the outfit has one: then the outfit keeps everything it holds.</summary>
    public bool CanReplace(string? savedLook) => GlamourerState is not null || savedLook is null;

    /// <summary>Why there are no mods, when they could not be read (not: there are none). Then saved mods must be kept.</summary>
    public string? ModsProblem { get; init; }
}

public sealed record ApplyOutcome(int Applied, IReadOnlyList<string> Problems)
{
    /// <summary>Nothing was done because another outfit was being put on.</summary>
    public bool Busy { get; init; }

    /// <summary>A step failed and the previous look was put back, so the outfit is not on.</summary>
    public bool RolledBack { get; init; }

    public bool Worn => !Busy && !RolledBack;

    /// <summary>The Glamourer look could not be put back; the rest was.</summary>
    public bool LookFailed { get; init; }
}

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
    /// <param name="alwaysOn">Mods marked <see cref="Contracts.Priority.ProtectionKind.AlwaysOn"/>: never switched off, their settings are left as they
    /// are while they are on, and outfit mods sharing files with them stay below them.</param>
    public static OutfitPlan Plan(
        Outfit outfit,
        CollectionInfo collection,
        IReadOnlyList<ModRow> rows,
        IReadOnlyDictionary<ModId, ModSettings> settings,
        Func<ModId, IEnumerable<string>> primaryCategories,
        IReadOnlyDictionary<ModId, HashSet<string>>? activePaths = null,
        IReadOnlySet<ModId>? alwaysOn = null)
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

        // Always-on mods that are on (or that this outfit switches on), with the priority they will have.
        var locked = new Dictionary<ModId, int>();
        foreach (var id in alwaysOn ?? new HashSet<ModId>())
            if (byId.TryGetValue(id, out var r))
            {
                var now = settings.TryGetValue(id, out var ls) ? ls.Priority : r.Priority;
                if (r.Enabled)
                    locked[id] = now;
                else if (enableMods && outfit.Mods.FirstOrDefault(m => m.Mod == id) is { } own)
                    locked[id] = setPriorities ? own.Priority ?? now : now;
            }

        var ceilings = Ceilings(outfit, locked, activePaths);
        var alwaysOnNotes = new List<string>();
        if (activePaths is not null && locked.Keys.Where(id => !activePaths.ContainsKey(id)).Select(id => byId[id].Name).ToList() is { Count: > 0 } unknown)
            alwaysOnNotes.Add($"Always on, but not analysed yet, so another mod could still cover: {Few(unknown)}.");
        var keptUnder = new List<string>();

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

            if (row.Enabled && locked.ContainsKey(m.Mod))
                continue; // always on: it keeps the options and priority it has now

            var current = settings.TryGetValue(m.Mod, out var s) ? s.SelectedOptions : new Dictionary<string, IReadOnlyList<string>>();
            if (setOptions)
                foreach (var (group, wanted) in m.Options)
                {
                    var now = current.TryGetValue(group, out var o) ? o : [];
                    if (!now.ToHashSet(StringComparer.Ordinal).SetEquals(wanted))
                        changes.Add(new PlannedChange(m.Mod, row.Name, ChangeKind.SetOptions,
                            $"{group}: {(wanted.Count == 0 ? "none" : string.Join(", ", wanted))}", false, group, wanted));
                }

            var intended = setPriorities && m.Priority is { } savedPriority ? savedPriority : s?.Priority ?? row.Priority;
            if (ceilings.TryGetValue(m.Mod, out var ceiling) && intended > ceiling)
            {
                keptUnder.Add(row.Name);
                if ((s?.Priority ?? row.Priority) != ceiling)
                    changes.Add(new PlannedChange(m.Mod, row.Name, ChangeKind.SetPriority,
                        $"priority {(s?.Priority ?? row.Priority).ToString(System.Globalization.CultureInfo.InvariantCulture)} → {ceiling.ToString(System.Globalization.CultureInfo.InvariantCulture)} (stays under your always-on mods)",
                        false, Priority: ceiling));
            }
            else if (setPriorities && m.Priority is { } wantedPriority && s?.Priority != wantedPriority)
                changes.Add(new PlannedChange(m.Mod, row.Name, ChangeKind.SetPriority,
                    $"priority {(s is null ? "?" : s.Priority.ToString(System.Globalization.CultureInfo.InvariantCulture))} → {wantedPriority}", false, Priority: wantedPriority));
        }

        if (keptUnder.Count > 0)
            alwaysOnNotes.Add($"Kept under your always-on mods: {Few(keptUnder)}.");
        if (!enableMods)
            return new OutfitPlan(outfit, collection, changes, missing, alwaysOnNotes.Count == 0 ? null : alwaysOnNotes) { Ceilings = ceilings };

        // A full collection snapshot puts the whole collection back: every other mod that is on now was off when it was saved.
        if (outfit.Snapshot is { Mode: CaptureMode.FullCollection })
        {
            foreach (var row in rows.Where(r => r.Enabled && !inOutfit.Contains(r.Id)).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
                if (!locked.ContainsKey(row.Id))
                    changes.Add(new PlannedChange(row.Id, row.Name, ChangeKind.Disable, "switch off (was off when this look was saved)", true));
            return new OutfitPlan(outfit, collection, changes, missing, alwaysOnNotes.Count == 0 ? null : alwaysOnNotes) { Ceilings = ceilings };
        }

        // A complete appearance snapshot replaces the hair, body, face… mods it captured (and idle/pose mods when animations were captured), not only clothing. Which other mods compete is
        // decided by their files: a mod that changes the same files as the outfit in a captured part is offered to be switched off; a mod
        // changing other files (another hairstyle, a framework the outfit's clothing relies on) is left alone.
        var complete = outfit.Snapshot?.Categories & (AppearanceCategory.Physical | AppearanceCategory.Animations);
        var bodyCaptured = complete is { } cc && (cc & (AppearanceCategory.Body | AppearanceCategory.Skin)) != 0;

        // Files the outfit needs. Body/skin and other shared files many mods rely on don't make a mod "conflict" with the outfit, unless
        // the outfit captured its own body.
        var outfitFiles = activePaths is null
            ? null
            : outfit.Mods.Where(m => byId.ContainsKey(m.Mod)).SelectMany(m => activePaths.GetValueOrDefault(m.Mod) ?? [])
                .Where(p => bodyCaptured || !Priority.ActiveResources.IsSharedDependency(p)).ToHashSet(StringComparer.Ordinal);
        // The highest priority an outfit mod will have on each of its files (the saved priority when the outfit restores priorities).
        var outfitPriority = new Dictionary<string, int>(StringComparer.Ordinal);
        if (activePaths is not null)
            foreach (var m in outfit.Mods.Where(m => byId.ContainsKey(m.Mod)))
            {
                var p = locked.TryGetValue(m.Mod, out var lockedAt) ? lockedAt
                    : setPriorities && m.Priority is { } saved ? saved
                    : settings.TryGetValue(m.Mod, out var ms) ? ms.Priority : byId[m.Mod].Priority;
                if (ceilings.TryGetValue(m.Mod, out var top))
                    p = Math.Min(p, top);
                foreach (var path in activePaths.GetValueOrDefault(m.Mod) ?? [])
                    if (!outfitPriority.TryGetValue(path, out var best) || p > best)
                        outfitPriority[path] = p;
            }

        var notChecked = new List<string>();
        var foundations = new List<string>();
        var outranked = new List<string>();
        foreach (var row in rows.Where(r => r.Enabled && !inOutfit.Contains(r.Id) && !locked.ContainsKey(r.Id)).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase))
        {
            var paths = activePaths?.GetValueOrDefault(row.Id);
            if (complete is { } captured && paths is not null)
            {
                if ((AppearanceClassifier.ForPaths(paths) & captured) == 0)
                    continue;
            }
            else if (!InScope(primaryCategories(row.Id), outfit.Scope.Count > 0 ? outfit.Scope : DefaultScope))
            {
                continue;
            }

            if (outfitFiles is null)
            {
                changes.Add(new PlannedChange(row.Id, row.Name, ChangeKind.Disable, "switch off (not part of this outfit)", true));
                continue;
            }

            if (paths is null)
            {
                notChecked.Add(row.Name);
                continue;
            }

            var shared = paths.Where(outfitFiles.Contains).ToList();
            if (shared.Count == 0)
                continue;
            // Shared foundations (body frameworks, skin sets, shader frameworks) are never switched off to make room: other looks rely on
            // them. A shader framework that also ships sample eyes (Aurora Iris) changes the same eye files as an eye mod made for it.
            if (AppearanceClassifier.IsFoundation(paths) || shared.All(Priority.ActiveResources.IsSharedDependency) || paths.Any(AppearanceClassifier.IsShader))
            {
                foundations.Add(row.Name);
                continue;
            }

            // Already outranked on every shared file (an outfit mod has a higher priority there): it changes nothing the outfit shows, so it
            // stays on (an eye mod kept under a look that layers another eye mod on top of it).
            var rowPriority = settings.TryGetValue(row.Id, out var rs) ? rs.Priority : row.Priority;
            if (shared.All(p => outfitPriority.TryGetValue(p, out var op) && op > rowPriority))
            {
                outranked.Add(row.Name);
                continue;
            }

            changes.Add(new PlannedChange(row.Id, row.Name, ChangeKind.Disable,
                $"switch off (changes {shared.Count} of the same file{(shared.Count == 1 ? "" : "s")} as this outfit)", true));
        }

        var warnings = new List<string>();
        if (notChecked.Count > 0)
            warnings.Add($"Not checked for conflicts (not analysed yet), left on: {Few(notChecked)}.");
        if (foundations.Count > 0)
            warnings.Add($"Shared foundations (body frameworks, skins, shaders) change some of the same files and stay on (priorities decide which shows): {Few(foundations)}.");
        if (outranked.Count > 0)
            warnings.Add($"Share files with this outfit but lower priority, so the outfit shows anyway; left on: {Few(outranked)}.");
        warnings.AddRange(alwaysOnNotes);
        return new OutfitPlan(outfit, collection, changes, missing, warnings.Count == 0 ? null : warnings) { Ceilings = ceilings };
    }

    /// <summary>
    /// The highest priority each outfit mod may have so that, on every file it shares with an always-on mod, an always-on mod still shows.
    /// Outfit mods that share nothing with one (or are always on themselves) are absent.
    /// </summary>
    /// <param name="alwaysOn">Always-on mods that are on, with their priority.</param>
    public static IReadOnlyDictionary<ModId, int> Ceilings(Outfit outfit, IReadOnlyDictionary<ModId, int> alwaysOn, IReadOnlyDictionary<ModId, HashSet<string>>? activePaths)
    {
        var result = new Dictionary<ModId, int>();
        if (alwaysOn.Count == 0 || activePaths is null)
            return result;
        var winner = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (id, priority) in alwaysOn)
            foreach (var path in activePaths.GetValueOrDefault(id) ?? [])
                if (!winner.TryGetValue(path, out var best) || priority > best)
                    winner[path] = priority;
        foreach (var m in outfit.Mods.Where(m => !alwaysOn.ContainsKey(m.Mod)))
            foreach (var path in activePaths.GetValueOrDefault(m.Mod) ?? [])
                if (winner.TryGetValue(path, out var top) && top > int.MinValue)
                    result[m.Mod] = result.TryGetValue(m.Mod, out var low) ? Math.Min(low, top - 1) : top - 1;
        return result;
    }

    private static string Few(List<string> names) => $"{string.Join(", ", names.Take(6))}{(names.Count > 6 ? $" and {names.Count - 6} more" : "")}";
}

/// <summary>
/// Saves, plans, applies and undoes outfits for the local player's collection. Applying only happens after the user
/// confirmed the plan; the previous mod states and the full previous Glamourer look are kept for one undo.
/// </summary>
public sealed class OutfitService(IModEngine engine, ModLibraryService library, CategoryIndex categories, IOutfitStore store, IGlamourerBridge? glamourer,
    SmartPriorityService? priority = null, ProfileService? profiles = null, AppearanceDetector? detector = null, ExternalAppearanceService? external = null,
    ICurrentCharacterSource? character = null, AlwaysWorn? alwaysWorn = null)
{
    private volatile IReadOnlyList<Outfit> outfits = [];

    public IReadOnlyList<Outfit> Outfits => outfits;

    /// <summary>Items that go on with every outfit.</summary>
    public AlwaysWorn? AlwaysWorn => alwaysWorn;

    public UndoRecord? LastApply { get; private set; }

    /// <summary>A saved look, a design or the look from before an outfit was put on the character: looks remembered elsewhere are outdated.</summary>
    public event Action? LookReplaced;

    /// <summary>The last apply was undone completely.</summary>
    public event Action<UndoRecord>? Undone;

    private readonly SemaphoreSlim applying = new(1, 1); // one outfit at a time, or their mods would mix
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
        if (await library.CurrentCollectionAsync(ct).ConfigureAwait(false) is not { } collection)
            throw new InvalidOperationException("No collection is active for your character.");
        var snap = library.Snapshot;
        var all = await engine.Settings.GetAllAsync(collection.Id, ct: ct).ConfigureAwait(false);
        if (!all.IsSuccess && mods.Count > 0)
            throw new InvalidOperationException($"The mods' options could not be read, so nothing was saved: {all.Message ?? all.Status.ToString()}");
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
        await library.CurrentCollectionAsync(ct).ConfigureAwait(false); // never the mods of the character before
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
                return new LookCapture(mode, state, problem, library.Snapshot.Mods.Where(r => r.Enabled).ToList(), false) { ModsProblem = Unread() };
            default:
                var (mods, fromWorn) = await CurrentLookAsync(ct).ConfigureAwait(false);
                return new LookCapture(mode, state, problem, mods, fromWorn) { ModsProblem = Unread() };
        }

        string? Unread() => library.Snapshot is { Error: null, Collection: not null } ? null
            : library.Snapshot.Error ?? "No collection is active for your character.";
    }

    public ExternalAppearanceService? External => external;

    public AppearanceDetector? Detector => detector;

    /// <summary>
    /// Complete appearance capture for the save dialog: Glamourer's state, every mod behind the current look (by what the character has
    /// loaded; see <see cref="AppearanceDetector"/>) limited to <paramref name="parts"/>, and Customize+ / Simple Heels when asked. Falls back
    /// to the clothing-only capture when no detector is configured. Never changes anything.
    /// </summary>
    public async Task<LookCapture> CaptureLookAsync(CaptureMode mode, AppearanceCategory parts, bool captureBody, bool captureHeels, CancellationToken ct = default)
    {
        var basic = await CaptureAsync(mode == CaptureMode.CompleteOutfit && detector is not null ? CaptureMode.AppearanceOnly : mode, ct).ConfigureAwait(false);
        ExternalCaptureResult? ext = null;
        if (external is not null && (captureBody || captureHeels))
            ext = await external.CaptureAsync(captureBody, captureHeels, ct).ConfigureAwait(false);
        if (mode != CaptureMode.CompleteOutfit || detector is null)
            return basic with { Mode = mode, External = ext };

        await library.CurrentCollectionAsync(ct).ConfigureAwait(false);
        var detection = await detector.DetectAsync(WornClothingAsync, ct).ConfigureAwait(false);
        var rows = library.Snapshot.Mods.ToDictionary(r => r.Id);
        var mods = detection.For(parts).Select(d => rows.GetValueOrDefault(d.Mod)).OfType<ModRow>().ToList();
        return basic with { Mode = mode, Mods = mods, FromWornItems = detection.FromCharacter, Detection = detection, External = ext,
            ModsProblem = detection.Mods.Count == 0 ? detection.Problem : null };
    }

    /// <summary>Clothing mods that change what is worn now (Glamourer), or null when that cannot be told.</summary>
    private async Task<IReadOnlySet<ModId>?> WornClothingAsync(CancellationToken ct)
    {
        var (mods, fromWorn) = await CurrentLookAsync(ct).ConfigureAwait(false);
        return fromWorn ? mods.Select(m => m.Id).ToHashSet() : null;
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
        var existing = outfits.FirstOrDefault(o => o.Id == request.Id);
        var kept = request.RefreshModSettings ? new Dictionary<ModId, OutfitMod>() : (existing?.Mods ?? []).ToDictionary(m => m.Mod);
        var settings = new Dictionary<ModId, ModSettings>();
        if (request.Mods.Count > 0)
        {
            if (await library.CurrentCollectionAsync(ct).ConfigureAwait(false) is not { } collection)
                throw new InvalidOperationException("No collection is active for your character.");
            var all = await engine.Settings.GetAllAsync(collection.Id, ct: ct).ConfigureAwait(false);
            if (all.IsSuccess)
                settings = all.Value!.ToDictionary();
            else if (request.Mods.Any(m => !kept.ContainsKey(m) || request.Refresh?.Contains(m) == true))
                throw new InvalidOperationException($"The mods' options could not be read, so nothing was saved: {all.Message ?? all.Status.ToString()}");
        }

        var snap = library.Snapshot;
        var names = snap.Mods.ToDictionary(r => r.Id, r => r.Name);
        var appearance = request.Appearance ?? new Dictionary<ModId, ModAppearance>();
        var versions = await VersionsAsync(request.Mods.Where(m => appearance.ContainsKey(m)), ct).ConfigureAwait(false);
        var mods = request.Mods.Distinct().Select(m =>
        {
            var look = appearance.TryGetValue(m, out var a) ? a with { Version = a.Version ?? versions.GetValueOrDefault(m) } : null;
            if (kept.TryGetValue(m, out var saved) && request.Refresh?.Contains(m) != true)
                return saved with { Appearance = look ?? saved.Appearance };
            var s = settings.GetValueOrDefault(m);
            return new OutfitMod(m, names.GetValueOrDefault(m, m.Directory),
                s?.SelectedOptions ?? new Dictionary<string, IReadOnlyList<string>>(), s?.Priority, look);
        }).ToList();

        var parts = request.Parts;
        if (request.GlamourerState is null)
            parts &= ~LookParts.Glamourer;
        if (request.BodyScale is null)
            parts &= ~LookParts.BodyScale;
        if (request.Heels is null)
            parts &= ~LookParts.Heels;
        var changed = (parts & LookParts.ChangedItems) != 0 ? ChangedItemsOf(request.Mods) : [];
        var snapshot = new OutfitSnapshot(request.Mode, parts, request.GlamourerState, changed, snap.Collection?.Name,
            request.Categories, request.BodyScale, request.Heels, request.Gaps is { Count: > 0 } g ? g : null);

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

    /// <summary>The mods' own version numbers (meta.json), so a snapshot can tell when a mod was updated since. Missing ones are skipped.</summary>
    private async Task<Dictionary<ModId, string>> VersionsAsync(IEnumerable<ModId> mods, CancellationToken ct)
    {
        var result = new Dictionary<ModId, string>();
        if (!engine.Capabilities.Supports(EngineCapability.ReadModMetadata))
            return result;
        foreach (var m in mods.Distinct())
        {
            var r = await engine.Mods.GetMetadataAsync(m, ct).ConfigureAwait(false);
            if (r.IsSuccess && r.Value?.Version is { Length: > 0 } v)
                result[m] = v;
        }

        return result;
    }

    /// <summary>Categories used by saved outfits plus the usual ones, for the save dialog's list.</summary>
    public IReadOnlyList<string> Categories()
        => new[] { "Casual", "Formal", "Battle", "Sleepwear", "Swimwear", "Seasonal", "Roleplay", "Photography", "NSFW" }
            .Concat(outfits.Select(o => o.Category).OfType<string>())
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Stars or un-stars an outfit. Nothing else about it changes, its "last changed" date included.</summary>
    public async Task SetFavouriteAsync(long id, bool favourite, CancellationToken ct = default)
    {
        await store.SetFavouriteAsync(id, favourite, ct).ConfigureAwait(false);
        await ReloadAsync(ct).ConfigureAwait(false);
    }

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
        if (candidates.Count == 0 || !engine.Capabilities.Supports(EngineCapability.ReadModSettings)
            || await library.CurrentCollectionAsync(ct).ConfigureAwait(false) is not { } collection)
            return new HashSet<long>();
        var all = await engine.Settings.GetAllAsync(collection.Id, ct: ct).ConfigureAwait(false);
        if (!all.IsSuccess)
            return new HashSet<long>();
        string? state = null;
        if (glamourer is not null && candidates.Any(o => o.Snapshot is { HasGlamourer: true }))
            (_, state) = await glamourer.GetPlayerStateJsonAsync(ct).ConfigureAwait(false);
        var settings = all.Value!;
        var alwaysOn = await AlwaysOnAsync(ct).ConfigureAwait(false);
        var on = alwaysOn.Where(m => settings.TryGetValue(m, out var s) && s.Enabled).ToDictionary(m => m, m => settings[m].Priority);
        var applied = new HashSet<long>();
        foreach (var o in candidates)
        {
            // Saved priorities that would cover an always-on mod are lowered when the outfit is worn, so that is what "worn" looks like.
            IReadOnlyDictionary<ModId, int>? ceilings = null;
            if (on.Count > 0 && priority is not null && o.Snapshot is { } snap && (snap.Parts & LookParts.ModPriorities) != 0
                && o.Mods.Any(m => m.Priority is { } p && settings.TryGetValue(m.Mod, out var s) && s.Priority < p))
            {
                var overrides = OptionOverrides(o, settings);
                foreach (var id in on.Keys)
                    overrides.Remove(id); // it keeps its own options, as in PlanAsync
                ceilings = OutfitPlanner.Ceilings(o, on, await priority.ActivePathsAsync(on.Keys.Concat(o.Mods.Select(m => m.Mod)).ToHashSet(), settings,
                    overrides, ct).ConfigureAwait(false));
            }
            if (OutfitGallery.IsApplied(alwaysWorn?.Into(o) ?? o, settings, state, alwaysOn, ceilings))
                applied.Add(o.Id);
        }

        return applied;
    }

    /// <summary>
    /// Stricter than <see cref="AppliedAsync"/>, for deciding that an outfit needs no wearing at all: also advanced dyes, glasses, hat and
    /// visor, advanced customization, body scaling and heels are in place, and no other mod covers it (another job's outfit may have
    /// switched one on): the plan changes nothing and Smart Priority would raise nothing.
    /// </summary>
    public async Task<bool> FullyAppliedAsync(OutfitPlan plan, CancellationToken ct = default)
    {
        var outfit = alwaysWorn?.Into(plan.Outfit) ?? plan.Outfit;
        if (plan.Changes.Count > 0 || plan.Missing.Count > 0)
            return false;
        await foreach (var _ in RaisesAsync(plan, [], ct).ConfigureAwait(false))
            return false;
        if (!(await AppliedAsync([plan.Outfit], ct).ConfigureAwait(false)).Contains(outfit.Id))
            return false;
        if (outfit.Snapshot is not { } snapshot)
            return true;
        if (snapshot.HasGlamourer && glamourer is not null
            && !OutfitGallery.FinePartsMatch(snapshot, (await glamourer.GetPlayerStateJsonAsync(ct).ConfigureAwait(false)).Json))
            return false;
        return external is null || await external.InPlaceAsync(snapshot, ct).ConfigureAwait(false);
    }

    /// <summary>Mods the user marked "Always on".</summary>
    private async Task<IReadOnlySet<ModId>> AlwaysOnAsync(CancellationToken ct)
        => priority is null
            ? new HashSet<ModId>()
            : (await priority.GetProtectionsAsync(ct).ConfigureAwait(false)).Where(p => p.Kind == ProtectionKind.AlwaysOn).Select(p => p.Mod).ToHashSet();

    /// <summary>The options each outfit mod runs with while the outfit is worn: its current ones, with the saved ones on top.</summary>
    private static Dictionary<ModId, IReadOnlyDictionary<string, IReadOnlyList<string>>> OptionOverrides(Outfit outfit, IReadOnlyDictionary<ModId, ModSettings> settings)
        => outfit.Mods.ToDictionary(m => m.Mod, m =>
        {
            var merged = new Dictionary<string, IReadOnlyList<string>>(settings.GetValueOrDefault(m.Mod)?.SelectedOptions ?? new Dictionary<string, IReadOnlyList<string>>());
            foreach (var (g, o) in m.Options)
                merged[g] = o;
            return (IReadOnlyDictionary<string, IReadOnlyList<string>>)merged;
        });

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
        if (library.IsStale)
            await library.RefreshAsync(ct).ConfigureAwait(false); // a mod switched on or off a moment ago counts as it is now
        if (await library.CurrentCollectionAsync(ct).ConfigureAwait(false) is not { } collection)
            throw new InvalidOperationException("No collection is active for your character.");
        var snap = library.Snapshot;
        var all = await engine.Settings.GetAllAsync(collection.Id, ct: ct).ConfigureAwait(false);
        var settings = all.IsSuccess ? all.Value! : new Dictionary<ModId, ModSettings>();

        // Which files every enabled mod and every outfit mod (with the outfit's options) changes, from the stored analysis.
        var alwaysOn = await AlwaysOnAsync(ct).ConfigureAwait(false);
        IReadOnlyDictionary<ModId, HashSet<string>>? active = null;
        if (priority is not null)
        {
            var mods = snap.Mods.Where(r => r.Enabled).Select(r => r.Id).Concat(outfit.Mods.Select(m => m.Mod)).ToHashSet();
            var overrides = OptionOverrides(outfit, settings);
            // An always-on mod that is on keeps its own options, so those decide its files.
            foreach (var id in alwaysOn.Where(id => settings.TryGetValue(id, out var s) && s.Enabled))
                overrides.Remove(id);
            active = await priority.ActivePathsAsync(mods, settings, overrides, ct).ConfigureAwait(false);
        }

        // Customize+ or Simple Heels may have started since they were last looked for.
        if (external is not null && outfit.Snapshot is { } s0
            && ((s0.RestoresBodyScale && !external.BodyAvailable) || (s0.RestoresHeels && !external.HeelsAvailable)))
            await external.RefreshAsync(ct).ConfigureAwait(false);

        var plan = OutfitPlanner.Plan(outfit, collection, snap.Mods, settings, Primary, active, alwaysOn);
        return plan with { Warnings = [.. Warnings(outfit), .. plan.Warnings ?? []] };
    }

    private List<string> Warnings(Outfit outfit)
    {
        var list = new List<string>();
        if (outfit.Snapshot is { } s)
        {
            if (s.RestoresBodyScale && external is not { BodyAvailable: true })
                list.Add($"Body scaling (Customize+) cannot be restored now: {external?.Body?.Info.Status ?? "Customize+ integration is not available"}.");
            if (s.RestoresHeels && external is not { HeelsAvailable: true })
                list.Add($"Heel offsets (Simple Heels) cannot be restored now: {external?.Heels?.Info.Status ?? "Simple Heels integration is not available"}.");
            foreach (var gap in s.Gaps ?? [])
                list.Add($"Not part of this snapshot: {gap}");
        }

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
        if (!await applying.WaitAsync(0, ct).ConfigureAwait(false))
            return new ApplyOutcome(0, ["Another outfit is being put on. Try again in a moment."]) { Busy = true };
        IsBusy = true;
        LastError = null;
        var recorded = false;
        var problems = new List<string>();
        try
        {
            var changes = plan.Changes.Where(c => !(c.Optional && keepEnabled.Contains(c.Mod))).ToList();
            var collection = plan.Collection;
            if (await library.CurrentCollectionAsync(ct).ConfigureAwait(false) is { } live && live.Id != collection.Id)
                return new ApplyOutcome(0, ["Your character uses another Penumbra collection than when this was prepared, so nothing was changed. Press Wear This again."]) { Busy = true };

            // Remember everything first, so undo is possible even if a step fails half way.
            var all = await engine.Settings.GetAllAsync(collection.Id, ct: ct).ConfigureAwait(false);
            if (!all.IsSuccess && changes.Count > 0)
                return new ApplyOutcome(0, [$"Your mods' settings could not be read, so nothing was changed: {all.Message ?? all.Status.ToString()}"]) { Busy = true };
            var before = changes.Select(c => c.Mod).Distinct().Select(m =>
            {
                var s = all.IsSuccess && all.Value!.TryGetValue(m, out var v) ? v : null;
                return (m, s?.Enabled ?? false, s?.SelectedOptions ?? (IReadOnlyDictionary<string, IReadOnlyList<string>>)new Dictionary<string, IReadOnlyList<string>>());
            }).ToList();

            var inherited = all.IsSuccess ? before.Select(b => b.m).Where(m => all.Value!.TryGetValue(m, out var v) && v.Inherited).ToList() : [];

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
            if (external is not null)
                await external.FollowCharacterAsync(ct).ConfigureAwait(false);
            LastApply = new UndoRecord(plan.Outfit.Name, collection, before, glamourerState, DateTimeOffset.Now, PrioritiesBefore: prioritiesBefore,
                External: external?.Remember(plan.Outfit.Snapshot), ContentId: await CharacterAsync(ct).ConfigureAwait(false),
                Inherited: inherited);
            recorded = true;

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

            var raises = new List<PriorityRaise>();
            LastApply = LastApply with { Raises = raises }; // filled as it goes, so a failure half way can be put back
            await WinConflictsAsync(plan, raises, problems, ct).ConfigureAwait(false);

            if (glamourerState is not null && plan.AppliesLook && plan.Outfit.Snapshot is { GlamourerState: { } look } snapshot)
            {
                string? filtered = null;
                try
                {
                    filtered = LookFilter.Filter(look, snapshot.Parts);
                    if (filtered is not null && alwaysWorn is not null)
                        filtered = alwaysWorn.Into(filtered, snapshot.Parts);
                }
                catch (Exception e)
                {
                    problems.Add($"The saved Glamourer look could not be read: {e.Message}");
                }

                if (filtered is not null)
                {
                    var r = await glamourer!.ApplyPlayerStateJsonAsync(filtered, ct).ConfigureAwait(false);
                    LookReplaced?.Invoke();
                    if (!r.Ok)
                        problems.Add(r.Error ?? "Applying the saved look failed.");
                }
            }
            else if (glamourerState is not null && plan.Outfit.DesignId is { } design)
            {
                var always = alwaysWorn?.Items ?? [];
                var earlier = always.Count > 0 ? (await glamourer!.GetPlayerStateJsonAsync(ct).ConfigureAwait(false)).Json : null;
                var r = await glamourer!.ApplyDesignToPlayerAsync(design, ct).ConfigureAwait(false);
                LookReplaced?.Invoke();
                if (!r.Ok)
                    problems.Add(r.Error ?? "Glamourer design failed.");
                else if (always.Count > 0)
                {
                    // A slot the design gave the item already keeps the design's dyes.
                    var (_, worn) = await glamourer.GetWornAsync(ct).ConfigureAwait(false);
                    var put = always.Where(i => !worn.Any(w => w.Slot == i.Slot && w.ItemId == i.ItemId)).ToList();
                    foreach (var item in put)
                        if (await glamourer.SetItemAsync(item.Slot, item.ItemId, [item.Stain, item.Stain2], ct).ConfigureAwait(false) is { Ok: false } no)
                            problems.Add($"{item.Name}: {no.Error ?? "Glamourer refused the item"}");
                    if (put.Count > 0 && (await glamourer.GetPlayerStateJsonAsync(ct).ConfigureAwait(false)).Json is { } shown
                        && AlwaysWorn.OwnDyes(earlier, shown, put) is { } own
                        && await glamourer.ApplyPlayerStateJsonAsync(own, ct).ConfigureAwait(false) is { Ok: false } kept)
                        problems.Add($"The advanced dyes of the items you always wear could not be put right after the design: {kept.Error ?? "Glamourer refused it"}");
                }
            }

            await RedrawAsync(problems, ct).ConfigureAwait(false);

            // Customize+ and Simple Heels last: their overrides are bound to the character, not to the draw object the redraw replaced.
            if (external is not null)
            {
                var switched = await external.ApplyAsync(plan.Outfit, problems, ct).ConfigureAwait(false);
                if (switched.Count > 0 && LastApply is { } undo)
                    LastApply = undo with { External = (undo.External ?? new ExternalBefore(false, null, false, null)) with { Templates = switched } };
            }

            await VerifyAsync(plan, changes, problems, ct).ConfigureAwait(false);
            _ = library.RefreshAsync(ct);
            return new ApplyOutcome(applied, problems);
        }
        catch (Exception e)
        {
            LastError = e.Message;
            problems.Add(e.Message);
            // Half applied: put back what was there before, so body, clothes and offsets never stay mismatched.
            if (recorded && LastApply is { } undo)
            {
                try
                {
                    var back = await RestoreCoreAsync(undo, CancellationToken.None).ConfigureAwait(false);
                    problems.Add(back.Problems.Count == 0
                        ? "Wardrobe put your previous look back."
                        : $"Wardrobe tried to put your previous look back; not restored: {string.Join("; ", back.Problems)}");
                    LastApply = null;
                }
                catch (Exception re)
                {
                    problems.Add($"Putting the previous look back failed too: {re.Message}");
                }
            }

            return new ApplyOutcome(0, problems) { RolledBack = !recorded || LastApply is null };
        }
        finally
        {
            applying.Release();
            IsBusy = false;
        }
    }

    /// <summary>
    /// Reads the collection again and reports every outfit mod whose state, options or priority is not what was asked (another plugin or a
    /// failed call). Read-only.
    /// </summary>
    private async Task VerifyAsync(OutfitPlan plan, IReadOnlyList<PlannedChange> changes, List<string> problems, CancellationToken ct)
    {
        if (changes.Count == 0)
            return;
        var now = await engine.Settings.GetAllAsync(plan.Collection.Id, ct: ct).ConfigureAwait(false);
        if (!now.IsSuccess || now.Value is null)
            return;
        var wrong = new List<string>();
        foreach (var c in changes)
        {
            var s = now.Value.GetValueOrDefault(c.Mod);
            var ok = c.Kind switch
            {
                ChangeKind.Enable => s?.Enabled == true,
                ChangeKind.Disable => s?.Enabled != true,
                ChangeKind.SetPriority => s?.Priority == c.Priority,
                _ => s is not null && s.SelectedOptions.TryGetValue(c.Group!, out var o) && o.ToHashSet(StringComparer.Ordinal).SetEquals(c.Options!),
            };
            if (!ok)
                wrong.Add($"{c.Name} ({c.Detail})");
        }

        if (wrong.Count > 0)
            problems.Add($"Not as planned after applying: {string.Join(", ", wrong.Distinct().Take(8))}{(wrong.Count > 8 ? " …" : "")}.");
    }

    /// <summary>
    /// Smart Priority for the outfit: each outfit mod is made to win the files it shares with enabled mods outside the outfit,
    /// where that is straightforward (no protections, no body/skin or cross-slot side effects). Conflicts between the outfit's
    /// own mods are left as they are; mods whose saved priority was put back are not ranked again. Anything that would need a decision is reported, not changed.
    /// </summary>
    private async Task WinConflictsAsync(OutfitPlan plan, List<PriorityRaise> raises, List<string> problems, CancellationToken ct)
    {
        await foreach (var (p, ignore) in RaisesAsync(plan, problems, ct).ConfigureAwait(false))
        {
            var r = await priority!.ActivateAsync(p, ct, ignore).ConfigureAwait(false);
            if (r.Raise is { } raise)
                raises.Add(raise);
            if (!r.Applied)
                problems.Add($"{p.ModName}: {r.Summary}");
        }
    }

    /// <summary>The raises Smart Priority would make for the outfit, each planned when it is asked for (so after the one before was made).</summary>
    private async IAsyncEnumerable<(PriorityPlan Plan, IReadOnlySet<ModId> Ignore)> RaisesAsync(OutfitPlan plan, List<string> problems,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        if (priority is null || !priority.Settings.Enabled || !priority.Settings.LastSelectedWins
            || !engine.Capabilities.Supports(EngineCapability.SetModPriority))
            yield break;

        var installed = library.Snapshot.Mods.Select(r => r.Id).ToHashSet();
        var outfitMods = plan.Outfit.Mods.Select(m => m.Mod).Where(installed.Contains).ToHashSet();
        var ranked = plan.RestoresPriorities ? plan.Outfit.Mods.Where(m => m.Priority is not null).Select(m => m.Mod).ToHashSet() : [];
        // Always-on mods are never raised here, and the outfit's mods may only rise as far as stays below them.
        var alwaysOn = await AlwaysOnAsync(ct).ConfigureAwait(false);
        var ignore = outfitMods.Union(alwaysOn).ToHashSet();
        foreach (var mod in outfitMods.Where(m => !alwaysOn.Contains(m) && !ranked.Contains(m)))
        {
            var (p, error) = await priority.PlanAsync(mod, false, ct, ignore).ConfigureAwait(false);
            if (p is null)
            {
                problems.Add($"Priority check skipped for {mod.Directory}: {error}");
                continue;
            }

            if (!p.CurrentlyEnabled)
                continue; // the outfit leaves it off, or it could not be switched on: ranking must not turn it on
            if (p.Outcome is PlanOutcome.Blocked or PlanOutcome.CannotWin)
                problems.Add($"{p.ModName} was not raised: {p.BlockReason}");
            else if (p.ChangesPriority && p.RequiresConfirmation)
                problems.Add($"{p.ModName} was not raised because it needs your decision ({p.SideEffects[0]}). Use Check conflicts on the mod.");
            else if (p.ChangesPriority && plan.Ceilings?.TryGetValue(mod, out var ceiling) == true && p.NewPriority > ceiling)
                problems.Add($"{p.ModName} was not raised to {p.NewPriority} because it would cover an always-on mod.");
            else if (p.ChangesPriority)
                yield return (p, ignore);
        }
    }

    /// <summary>Restores the mod states and Glamourer look from before the last apply.</summary>
    public async Task<ApplyOutcome> UndoAsync(CancellationToken ct = default)
    {
        if (LastApply is not { } undo)
            return new ApplyOutcome(0, ["Nothing to undo."]);
        if (await IsForeignAsync(undo, ct).ConfigureAwait(false))
            return new ApplyOutcome(0, [ForeignLook]); // kept: it still works once that character is back
        var (_, outcome) = await RestoreLockedAsync(undo, ct).ConfigureAwait(false);
        if (ReferenceEquals(LastApply, undo) && outcome.LookFailed)
            LastApply = undo.LookOnly(); // only the look is left to put back
        else if (ReferenceEquals(LastApply, undo))
        {
            LastApply = null;
            Undone?.Invoke(undo);
        }

        return outcome;
    }

    /// <summary>
    /// Puts back what a record says was there before (mods, options, priorities, Smart Priority changes, Glamourer look). Used by Undo
    /// and by automation's "restore the look from before automation" fallback; afterwards the last outfit has nothing of its own left to undo.
    /// </summary>
    public async Task<ApplyOutcome> RestoreAsync(UndoRecord undo, CancellationToken ct = default)
    {
        var (done, outcome) = await RestoreLockedAsync(undo, ct).ConfigureAwait(false);
        if (done)
            LastApply = outcome.LookFailed ? undo.LookOnly() : null;
        return outcome;
    }

    private async Task<(bool Done, ApplyOutcome Outcome)> RestoreLockedAsync(UndoRecord undo, CancellationToken ct)
    {
        await applying.WaitAsync(ct).ConfigureAwait(false);
        IsBusy = true;
        try
        {
            if (await IsForeignAsync(undo, ct).ConfigureAwait(false))
                return (false, new ApplyOutcome(0, [ForeignLook]));
            return (true, await RestoreCoreAsync(undo, ct).ConfigureAwait(false));
        }
        finally
        {
            applying.Release();
            IsBusy = false;
        }
    }

    private const string ForeignLook = "That look belongs to another character, so nothing was changed.";

    private async Task<ulong?> CharacterAsync(CancellationToken ct)
        => character is null ? null : (await character.GetAsync(ct).ConfigureAwait(false))?.ContentId;

    private async Task<bool> IsForeignAsync(UndoRecord undo, CancellationToken ct)
        => undo.ContentId is { } whose && await CharacterAsync(ct).ConfigureAwait(false) != whose;

    private async Task<ApplyOutcome> RestoreCoreAsync(UndoRecord undo, CancellationToken ct)
    {
        var problems = new List<string>();
        var restored = 0;
        var lookFailed = false;
        {
            // Always-on mods that are on stay as they are, also when the record is older than the mark.
            var marked = await AlwaysOnAsync(ct).ConfigureAwait(false);
            var stay = new HashSet<ModId>();
            if (marked.Count > 0)
            {
                var now = await engine.Settings.GetAllAsync(undo.Collection.Id, ct: ct).ConfigureAwait(false);
                if (now.IsSuccess)
                    stay = marked.Where(m => now.Value!.TryGetValue(m, out var s) && s.Enabled).ToHashSet();
            }

            // Mods that followed a parent collection go back to following it, which brings all of their settings back at once.
            var follow = engine.Capabilities.Supports(EngineCapability.SetModInheritance)
                ? (undo.Inherited ?? []).Where(m => !stay.Contains(m)).ToHashSet() : [];
            foreach (var mod in follow)
            {
                var r = await engine.Settings.SetInheritAsync(undo.Collection.Id, mod, true, ct).ConfigureAwait(false);
                if (r.IsSuccess || r.Status == EngineStatus.NothingChanged)
                    restored++;
                else
                    problems.Add($"{mod.Directory}: {r.Message ?? r.Status.ToString()}");
            }

            stay.UnionWith(follow);

            foreach (var (mod, wasPriority) in (undo.PrioritiesBefore ?? []).Where(p => !stay.Contains(p.Mod)))
            {
                var r = await engine.Settings.SetPriorityAsync(undo.Collection.Id, mod, wasPriority, ct).ConfigureAwait(false);
                if (!r.IsSuccess && r.Status != EngineStatus.NothingChanged)
                    problems.Add($"{mod.Directory}: {r.Message ?? r.Status.ToString()}");
            }

            foreach (var (mod, wasEnabled, options) in undo.Before.Where(b => !stay.Contains(b.Mod)).OrderBy(b => b.WasEnabled))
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

            // Raised priorities last, newest first: a mod that is on again can then go back to following its parent collection. Only a
            // priority that is still the one Wardrobe set is put back.
            if (priority is not null)
                foreach (var raise in (undo.Raises ?? []).Where(r => !stay.Contains(r.Mod)).Reverse().ToList())
                {
                    var u = await priority.LowerAsync(raise, ct, finish: false).ConfigureAwait(false);
                    problems.AddRange(u.Skipped.Select(s => $"Priority left alone: {s}"));
                    problems.AddRange(u.Errors);
                }

            if (undo.GlamourerState is { } state && glamourer is not null)
            {
                var r = await glamourer.ApplyPlayerStateAsync(state, ct).ConfigureAwait(false);
                LookReplaced?.Invoke();
                lookFailed = !r.Ok;
                if (!r.Ok)
                    problems.Add(r.Error ?? "Could not restore the Glamourer look.");
            }

            await RedrawAsync(problems, ct).ConfigureAwait(false);
            if (undo.External is { } ext && external is not null)
                await external.RestoreAsync(ext, problems, ct).ConfigureAwait(false);
            _ = library.RefreshAsync(ct);
            return new ApplyOutcome(restored, problems) { LookFailed = lookFailed };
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
        // The character uses another collection by now: its mods go back to how that one was. The look itself still goes back to the earliest.
        if (earlier.Collection.Id != later.Collection.Id)
            return later with
            {
                OutfitName = "the look from before automation",
                Id = Guid.NewGuid(),
                GlamourerState = earlier.GlamourerState ?? later.GlamourerState,
                External = MergeExternal(earlier.External, later.External),
            };
        var before = earlier.Before.ToList();
        before.AddRange(later.Before.Where(b => before.All(e => e.Mod != b.Mod)));
        // Priorities an outfit set go back first, then raises from before that are lowered from there, as long as nobody changed them in
        // between. A raise after a priority that is already put back to an earlier value has nothing left to do.
        var priorities = (earlier.PrioritiesBefore ?? []).ToList();
        var raises = (earlier.Raises ?? []).Concat((later.Raises ?? []).Where(r => priorities.All(p => p.Mod != r.Mod))).ToList();
        priorities.AddRange((later.PrioritiesBefore ?? []).Where(p => priorities.All(e => e.Mod != p.Mod)).ToList());
        return earlier with
        {
            OutfitName = "the look from before automation",
            Before = before,
            GlamourerState = earlier.GlamourerState ?? later.GlamourerState,
            Id = Guid.NewGuid(),
            Raises = raises,
            PrioritiesBefore = priorities,
            External = MergeExternal(earlier.External, later.External),
            Inherited = [.. earlier.Inherited ?? [], .. (later.Inherited ?? []).Where(m => earlier.Before.All(e => e.Mod != m))],
        };
    }

    /// <summary>Per plugin the earlier "before" wins; a part only the later apply touched takes the later one.</summary>
    private static ExternalBefore? MergeExternal(ExternalBefore? earlier, ExternalBefore? later)
    {
        if (earlier is null || later is null)
            return earlier ?? later;
        var (bodyTouched, body) = earlier.BodyTouched ? (true, earlier.Body) : (later.BodyTouched, later.Body);
        var (heelsTouched, heels) = earlier.HeelsTouched ? (true, earlier.Heels) : (later.HeelsTouched, later.Heels);
        // Templates: the earlier state of each wins; ones only the later apply switched are added.
        var templates = (earlier.Templates ?? []).Concat((later.Templates ?? [])
            .Where(l => earlier.Templates?.Any(e => e.ProfileId == l.ProfileId && e.TemplateId == l.TemplateId) != true)).ToList();
        return new ExternalBefore(bodyTouched, body, heelsTouched, heels, templates.Count > 0 ? templates : null);
    }
}
