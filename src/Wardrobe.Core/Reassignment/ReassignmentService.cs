using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Equipment;
using Wardrobe.Contracts.GameData;
using Wardrobe.Contracts.Library;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Contracts.Profiles;
using Wardrobe.Contracts.Reassignment;
using Wardrobe.Core.GameData;
using Wardrobe.Core.Library;
using Wardrobe.Core.Outfits;

namespace Wardrobe.Core.Reassignment;

public enum ReassignmentState
{
    /// <summary>Registered with the engine as a temporary mod.</summary>
    Applied,
    /// <summary>Saved, but applying failed (message says why).</summary>
    Failed,
    /// <summary>The mod's definition changed since it was applied; not re-applied until the user does it again.</summary>
    ModChanged,
    /// <summary>Saved, not applied yet (engine not connected).</summary>
    Waiting,
}

/// <summary>What Penumbra resolves for the planned paths after applying.</summary>
public sealed record ReassignmentCheck(int Checked, int Matched, IReadOnlyList<string> Problems, string? Unavailable)
{
    public bool AllMatched => Unavailable is null && Checked > 0 && Matched == Checked;
}

public sealed record ReassignmentStatus(SavedReassignment Saved, ReassignmentState State, string Message, ReassignmentCheck? Check, bool Worn);

/// <summary>
/// Item reassignment: preview (step 2) and applying as a temporary mod in one collection (step 3). Reads the mod's definition and
/// files with shared read access; edited models/materials are written to Wardrobe's own folder; nothing is written to Penumbra's
/// folders. Saved reassignments are re-applied when the engine connects (temporary mods vanish when Penumbra restarts) and removed
/// when Wardrobe unloads.
/// </summary>
public sealed class ReassignmentService : IDisposable
{
    /// <summary>Priority of Wardrobe's temporary mods among temporary mods.</summary>
    public const int TemporaryPriority = 99;

    private readonly IModEngine engine;
    private readonly GameTables tables;
    private readonly GameDataHolder gameData;
    private readonly CategoryIndex categories;
    private readonly IReassignmentStore? store;
    private readonly IGlamourerBridge? glamourer;
    private readonly string workFolder;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<long, ReassignmentStatus> statuses = new();
    private readonly Dictionary<long, WornBefore> wearUndo = new();
    private readonly ICurrentCharacterSource? character;
    private EngineHealthState lastHealth = EngineHealthState.NotInitialized;

    public ReassignmentService(IModEngine engine, GameTables tables, GameDataHolder gameData, CategoryIndex categories,
        IReassignmentStore? store = null, IGlamourerBridge? glamourer = null, string? workFolder = null, ICurrentCharacterSource? character = null)
    {
        this.engine = engine;
        this.tables = tables;
        this.gameData = gameData;
        this.categories = categories;
        this.store = store;
        this.glamourer = glamourer;
        this.character = character;
        this.workFolder = workFolder ?? Path.Combine(Path.GetTempPath(), "Wardrobe", "reassignments");
        engine.HealthChanged += OnHealthChanged;
    }

    public event Action? Changed;

    /// <summary>What one slot of one character showed before an item change was put on.</summary>
    private sealed record WornBefore(ulong? Who, SlotLook Look);

    public IReadOnlyList<ReassignmentStatus> Statuses
    {
        get
        {
            lock (statuses)
                return statuses.Values.OrderBy(s => s.Saved.Id).ToList();
        }
    }

    public bool CanApply => engine.TemporaryMods is not null && engine.Capabilities.Supports(EngineCapability.TemporaryMods);

    public string Tag(long id) => $"Wardrobe item change #{id}";

    // ───────────── Preview ─────────────

    /// <summary>Gear items the mod changes that can be a source (one per item and slot), from its analysis and game data.</summary>
    public IReadOnlyList<EquipmentModel> SourceItems(ModId mod)
    {
        if (gameData.Current is not { } index)
            return [];
        var byItem = index.EquipmentItems.ToLookup(e => e.ItemId);
        return categories.AffectedFor(mod)
            .Where(a => a.Kind == GameEntityKind.Item && ModelKey.Parse(a.Via) is not null)
            .SelectMany(a => byItem[a.Id].Where(e => ModelKey.Parse(a.Via) is { } k && k.Slot == e.SlotCode && k.Set == e.SetId))
            .DistinctBy(e => (e.ItemId, e.SlotCode))
            .ToList();
    }

    /// <summary>Items that could receive the look: same slot, another model.</summary>
    public IReadOnlyList<EquipmentModel> TargetsFor(EquipmentModel source)
        => gameData.Current?.EquipmentItems.Where(e => e.SlotCode == source.SlotCode && e.SetId != source.SetId).ToList() ?? [];

    /// <summary>Other items using the same model as <paramref name="item"/> (they change together).</summary>
    public IReadOnlyList<EquipmentModel> SharingModel(EquipmentModel item)
        => gameData.Current?.EquipmentItems.Where(e => e.SlotCode == item.SlotCode && e.SetId == item.SetId && e.ItemId != item.ItemId).ToList() ?? [];

    public async Task<(ReassignmentPlan? Plan, string? Error)> PreviewAsync(ModId mod, EquipmentModel source, EquipmentModel target, CancellationToken ct = default)
    {
        var p = await PrepareAsync(mod, source, target, null, ct).ConfigureAwait(false);
        return (p.Plan, p.Error);
    }

    private sealed record Prepared(ReassignmentPlan? Plan, string? Error, ModContents? Contents = null, string? Folder = null, IReadOnlyCollection<string>? Keys = null);

    private async Task<Prepared> PrepareAsync(ModId mod, EquipmentModel source, EquipmentModel target, IReadOnlyCollection<string>? keys, CancellationToken ct)
    {
        var contents = await engine.Mods.GetContentsAsync(mod, ct).ConfigureAwait(false);
        if (!contents.IsSuccess || contents.Value is null)
            return new Prepared(null, contents.Message ?? "The mod's contents could not be read.");
        var folder = await engine.Mods.GetFolderAsync(mod, ct).ConfigureAwait(false);
        if (!folder.IsSuccess || folder.Value is null)
            return new Prepared(null, folder.Message ?? "The mod's folder is not available.");

        keys ??= await SelectedOptionsAsync(mod, contents.Value, ct).ConfigureAwait(false);
        var root = Path.GetFullPath(folder.Value);
        var plan = await Task.Run(() => ReassignmentPlanner.Plan(new ReassignmentRequest(mod, source, target, keys), contents.Value, tables,
            rel => ReadModFile(root, rel)), ct).ConfigureAwait(false);
        return new Prepared(plan, null, contents.Value, root, keys);
    }

    // ───────────── Permanent copy (derived mod) ─────────────

    /// <summary>Where saved packages go: Wardrobe's own folder, not Downloads (the download watcher would import them again).</summary>
    public string ExportFolder => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(workFolder))!, "exports");

    /// <summary>Size of the files a permanent copy of this plan would hold, before compression.</summary>
    public async Task<long?> EstimateCopyBytesAsync(ModId mod, ReassignmentPlan plan, CancellationToken ct = default)
    {
        var folder = await engine.Mods.GetFolderAsync(mod, ct).ConfigureAwait(false);
        return folder.IsSuccess && folder.Value is { } f ? await Task.Run(() => DerivedModPackage.EstimateBytes(plan, f), ct).ConfigureAwait(false) : null;
    }

    /// <summary>
    /// Writes the change as a new mod package (.pmp) in <see cref="ExportFolder"/>; with <paramref name="import"/>, hands it to the
    /// engine to install. Penumbra installs new mods disabled and Wardrobe never turns them on. The source mod is not changed.
    /// </summary>
    public async Task<(DerivedModPackage.Result? Result, string Message)> SaveAsModAsync(ModId mod, string modName, EquipmentModel source, EquipmentModel target,
        bool import, CancellationToken ct = default)
    {
        var (result, message, _) = await SaveCoreAsync(mod, modName, source, target, import, ct).ConfigureAwait(false);
        return (result, message);
    }

    private async Task<(DerivedModPackage.Result? Result, string Message, bool Imported)> SaveCoreAsync(ModId mod, string modName, EquipmentModel source,
        EquipmentModel target, bool import, CancellationToken ct)
    {
        var prepared = await PrepareAsync(mod, source, target, null, ct).ConfigureAwait(false);
        if (prepared.Plan is not { } plan)
            return (null, prepared.Error ?? "Could not plan.", false);
        if (!plan.CanApply)
            return (null, plan.Blockers.FirstOrDefault() ?? "Nothing to save.", false);

        var meta = await engine.Mods.GetMetadataAsync(mod, ct).ConfigureAwait(false);
        var m = meta.IsSuccess ? meta.Value : null;
        var name = $"{m?.Name ?? modName} (on {target.Name})";
        var info = new DerivedModInfo(
            name,
            m?.Author ?? "Unknown",
            $"\"{m?.Name ?? modName}\" by {m?.Author ?? "unknown"}, with its {source.Name} moved to {target.Name} by Wardrobe "
            + $"({DateTimeOffset.Now:yyyy-MM-dd}): everything else of the mod is unchanged; {source.Name} is left as the game has it. "
            + "The original mod's files belong to its author."
            + $"\n\n{m?.Description}".TrimEnd(),
            m?.Version ?? "1.0.0",
            m?.Website,
            [.. (m?.Tags ?? []), "Wardrobe item change"]);

        var path = Path.Combine(ExportFolder, DerivedModPackage.SafeFileName(name) + ".pmp");
        DerivedModPackage.Result result;
        try
        {
            result = await Task.Run(() => DerivedModPackage.Write(plan, prepared.Folder!, info, path), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return (null, $"Could not write the package: {ex.Message}", false);
        }

        var size = $"{result.Files} files, {result.Bytes / 1024.0 / 1024.0:0.0} MB";
        if (!import)
            return (result, $"Saved \"{name}\" ({size}) to {result.Path}.", false);
        if (!engine.Capabilities.Supports(EngineCapability.ImportPackage))
            return (result, $"Saved ({size}) to {result.Path}, but Penumbra cannot import it from Wardrobe; drag it into Penumbra yourself.", false);
        var imported = await engine.Mods.ImportPackageAsync(result.Path, ct).ConfigureAwait(false);
        return imported.IsSuccess
            ? (result, $"Saved \"{name}\" ({size}) and handed it to Penumbra. It arrives disabled. It is the whole mod with {source.Name} moved to "
                       + $"{target.Name} (the \"{result.GroupName}\" option), so use it instead of the original: turn the original and any temporary change off.", true)
            : (result, $"Saved ({size}) to {result.Path}, but Penumbra did not import it: {imported.Message}", false);
    }

    /// <summary>
    /// "Wear for everyone", first half: sync plugins only send files inside Penumbra's mod folder, so a temporary change is visible
    /// only on this client. This removes a temporary change of the same mod and items (it would win over the copy), saves the
    /// permanent copy, has Penumbra install it, and waits until Penumbra lists the new mod. Turning it on (Smart Priority) and
    /// wearing are left to the caller, as an explicit user action.
    /// </summary>
    public async Task<(ModId? NewMod, string Message)> PrepareForEveryoneAsync(ModId mod, string modName, EquipmentModel source, EquipmentModel target,
        TimeSpan? timeout = null, CancellationToken ct = default)
    {
        if (!engine.Capabilities.Supports(EngineCapability.ImportPackage) || !engine.Capabilities.Supports(EngineCapability.EnumerateMods))
            return (null, "Penumbra cannot import mods from Wardrobe here.");

        List<long> temporary;
        lock (statuses)
            temporary = statuses.Values.Where(s => s.Saved.Mod == mod && s.Saved.Source.ItemId == source.ItemId && s.Saved.Target.ItemId == target.ItemId)
                .Select(s => s.Saved.Id).ToList();
        foreach (var id in temporary)
            if (await RemoveAsync(id, ct).ConfigureAwait(false) is { } removeError)
                return (null, $"Could not remove the temporary change first: {removeError}");

        var before = await engine.Mods.GetModsAsync(ct).ConfigureAwait(false);
        if (!before.IsSuccess || before.Value is null)
            return (null, before.Message ?? "Could not read Penumbra's mod list.");
        var known = before.Value.Select(m => m.Id).ToHashSet();

        var (result, message, imported) = await SaveCoreAsync(mod, modName, source, target, import: true, ct).ConfigureAwait(false);
        if (result is null || !imported)
            return (null, message);

        // Penumbra installs in the background; poll its mod list for the new mod (name match first, else the only new mod).
        var expected = NameOf(result.Path);
        var deadline = DateTimeOffset.Now + (timeout ?? TimeSpan.FromSeconds(120));
        while (DateTimeOffset.Now < deadline)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false);
            var now = await engine.Mods.GetModsAsync(ct).ConfigureAwait(false);
            if (!now.IsSuccess || now.Value is null)
                continue;
            var added = now.Value.Where(m => !known.Contains(m.Id)).ToList();
            var match = added.FirstOrDefault(m => string.Equals(m.Name, expected, StringComparison.OrdinalIgnoreCase)) ?? (added.Count == 1 ? added[0] : null);
            if (match is not null)
                return (match.Id, $"Installed \"{match.Name}\" in Penumbra." + await CopyOptionsAsync(mod, match.Id, result, ct).ConfigureAwait(false)
                                  + await OriginalStillOnAsync(mod, source, ct).ConfigureAwait(false));
        }

        return (null, $"Saved and handed to Penumbra, but it has not shown up in Penumbra's mod list yet. When it does, turn it on and wear {target.Name}.");
    }

    /// <summary>
    /// Gives the copy the original's option choices (the change was planned with them) and turns the added Wardrobe group on.
    /// Settings only; the copy is not turned on here.
    /// </summary>
    private async Task<string> CopyOptionsAsync(ModId original, ModId copy, DerivedModPackage.Result package, CancellationToken ct)
    {
        if (!engine.Capabilities.Supports(EngineCapability.SetModOptions))
            return string.Empty;
        var collection = await engine.Collections.GetLocalPlayerCollectionAsync(ct).ConfigureAwait(false);
        if (!collection.IsSuccess || collection.Value is not { } c)
            return string.Empty;
        var settings = await engine.Settings.GetAsync(c.Id, original, false, ct).ConfigureAwait(false);
        var problems = 0;
        foreach (var (group, options) in settings.Value?.SelectedOptions ?? new Dictionary<string, IReadOnlyList<string>>())
            if (!(await engine.Settings.SetOptionsAsync(c.Id, copy, group, options, ct).ConfigureAwait(false)).IsSuccess)
                problems++;
        if (!(await engine.Settings.SetOptionsAsync(c.Id, copy, package.GroupName, [package.OptionName], ct).ConfigureAwait(false)).IsSuccess)
            problems++;
        return problems == 0 ? " Its options match the original's." : $" {problems} option setting(s) could not be copied; check its options in Penumbra.";
    }

    /// <summary>A note when the original mod is still enabled: it keeps changing the source item (and may compete there).</summary>
    private async Task<string> OriginalStillOnAsync(ModId original, EquipmentModel source, CancellationToken ct)
    {
        var collection = await engine.Collections.GetLocalPlayerCollectionAsync(ct).ConfigureAwait(false);
        if (!collection.IsSuccess || collection.Value is not { } c)
            return string.Empty;
        var s = await engine.Settings.GetAsync(c.Id, original, false, ct).ConfigureAwait(false);
        return s.Value is { Enabled: true }
            ? $" The original mod is still on, so {source.Name} still changes too; turn the original off in Penumbra if you don't want that."
            : string.Empty;
    }

    // The package is named after the derived mod ("<mod> on <item>.pmp"), which is also the mod's name in its meta.json.
    private static string NameOf(string packagePath) => Path.GetFileNameWithoutExtension(packagePath);

    // ───────────── Apply / remove ─────────────

    /// <summary>
    /// Re-plans, saves, registers the temporary mod in the local player's collection, redraws and checks what Penumbra resolves.
    /// With <paramref name="wear"/>, also puts the target item on with Glamourer (dyes kept; the previous look is kept for undo).
    /// Nothing is saved when applying fails.
    /// </summary>
    public async Task<(ReassignmentStatus? Status, string? Error)> ApplyAsync(ModId mod, string modName, EquipmentModel source, EquipmentModel target, bool wear, CancellationToken ct = default)
    {
        if (!CanApply)
            return (null, "The engine does not support temporary mods.");
        if (store is null)
            return (null, "Wardrobe's database is not available.");
        var collection = await engine.Collections.GetLocalPlayerCollectionAsync(ct).ConfigureAwait(false);
        if (!collection.IsSuccess || collection.Value is not { } c)
            return (null, collection.Message ?? "The local player's collection is unknown.");

        var prepared = await PrepareAsync(mod, source, target, null, ct).ConfigureAwait(false);
        if (prepared.Plan is not { } plan)
            return (null, prepared.Error);
        if (!plan.CanApply)
            return (null, plan.Blockers.FirstOrDefault() ?? "Nothing to apply.");

        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var saved = new SavedReassignment(0, mod, modName, prepared.Contents!.Fingerprint, source, target, prepared.Keys!.ToList(), c.Id, DateTimeOffset.Now);
            saved = saved with { Id = await store.AddAsync(saved, ct).ConfigureAwait(false) };
            var status = await RegisterAsync(saved, plan, prepared.Folder!, ct).ConfigureAwait(false);
            if (status.State != ReassignmentState.Applied)
            {
                await store.DeleteAsync(saved.Id, ct).ConfigureAwait(false);
                return (null, status.Message);
            }

            if (wear)
                status = await WearAsync(status, ct).ConfigureAwait(false);
            Set(status);
            return (status, null);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Removes the temporary mod and its files, forgets it, and puts the slot back as it was when the item is still worn on the same character.</summary>
    public async Task<string?> RemoveAsync(long id, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ReassignmentStatus? status;
            lock (statuses)
                statuses.TryGetValue(id, out status);
            if (status is null)
                return "Unknown item change.";
            string? error = null;
            if (engine.TemporaryMods is { } temp)
            {
                var r = await temp.RemoveAsync(Tag(id), status.Saved.Collection, TemporaryPriority, ct).ConfigureAwait(false);
                if (!r.IsSuccess && r.Status != EngineStatus.NotFound)
                    error = r.Message;
            }

            if (error is not null && status.State == ReassignmentState.Applied)
                return $"Penumbra did not remove it: {error}";

            DeleteFolder(id);
            if (store is not null)
                await store.DeleteAsync(id, ct).ConfigureAwait(false);
            lock (statuses)
                statuses.Remove(id);

            WornBefore? undoWear;
            lock (wearUndo)
            {
                wearUndo.Remove(id, out undoWear);
                if (undoWear is { } before && WornWithSameTarget(status) is { } other)
                {
                    // Another change shows the same item, which stays on: that one now remembers what was worn before.
                    HandOver(before, status.Saved.Target.ItemId);
                    wearUndo.TryAdd(other, before);
                    undoWear = null;
                }
            }

            if (undoWear is not null && glamourer is { } g)
            {
                if (!g.IsAvailable)
                    await g.RefreshAsync(ct).ConfigureAwait(false);
                if (await TakeOffAsync(g, undoWear, status.Saved.Target.ItemId, ct).ConfigureAwait(false) is { } why)
                    error = $"Removed, but the item you wore before could not be put back: {why}";
            }

            await engine.Redraw.RedrawAsync(RedrawScope.LocalPlayer, null, ct).ConfigureAwait(false);
            Changed?.Invoke();
            return error;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Loads saved reassignments and registers them again (Penumbra forgets temporary mods when it restarts).</summary>
    public async Task ReapplyAllAsync(CancellationToken ct = default)
    {
        if (store is null)
            return;
        IReadOnlyList<SavedReassignment> saved;
        try { saved = await store.GetAllAsync(ct).ConfigureAwait(false); }
        catch (Exception) { return; } // database not ready: nothing to re-apply now

        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            foreach (var s in saved)
            {
                if (!CanApply)
                {
                    Set(new ReassignmentStatus(s, ReassignmentState.Waiting, "Waiting for Penumbra.", null, false));
                    continue;
                }

                var prepared = await PrepareAsync(s.Mod, s.Source, s.Target, s.OptionKeys, ct).ConfigureAwait(false);
                if (prepared.Plan is not { } plan)
                {
                    Set(new ReassignmentStatus(s, ReassignmentState.Failed, prepared.Error ?? "Could not plan.", null, false));
                    continue;
                }

                if (prepared.Contents!.Fingerprint != s.Fingerprint)
                {
                    Set(new ReassignmentStatus(s, ReassignmentState.ModChanged,
                        "The mod changed since this was applied. Check it with Change item and apply it again, or remove it.", null, false));
                    continue;
                }

                if (!plan.CanApply)
                {
                    Set(new ReassignmentStatus(s, ReassignmentState.Failed, plan.Blockers.FirstOrDefault() ?? "Nothing to apply.", null, false));
                    continue;
                }

                bool worn;
                lock (statuses)
                    worn = statuses.TryGetValue(s.Id, out var was) && was.Worn; // Penumbra coming back does not take the item off
                var next = await RegisterAsync(s, plan, prepared.Folder!, ct).ConfigureAwait(false);
                Set(next with { Worn = worn && next.State == ReassignmentState.Applied });
            }
        }
        finally
        {
            gate.Release();
        }

        Changed?.Invoke();
    }

    private async Task<ReassignmentStatus> RegisterAsync(SavedReassignment saved, ReassignmentPlan plan, string modFolder, CancellationToken ct)
    {
        IReadOnlyDictionary<string, string> paths;
        try
        {
            paths = ReassignmentPackage.Build(plan, modFolder, FolderFor(saved.Id));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return new ReassignmentStatus(saved, ReassignmentState.Failed, $"Could not write the changed files: {ex.Message}", null, false);
        }

        var temp = engine.TemporaryMods!;
        var manips = PenumbraMeta.ManipulationString(plan.Meta.Select(m => m.Json));
        await temp.RemoveAsync(Tag(saved.Id), saved.Collection, TemporaryPriority, ct).ConfigureAwait(false); // replace a previous registration
        var added = await temp.AddAsync(Tag(saved.Id), saved.Collection, paths, manips, TemporaryPriority, ct).ConfigureAwait(false);
        if (!added.IsSuccess)
        {
            DeleteFolder(saved.Id);
            return new ReassignmentStatus(saved, ReassignmentState.Failed, $"Penumbra refused it: {added.Message}", null, false);
        }

        await engine.Redraw.RedrawAsync(RedrawScope.LocalPlayer, null, ct).ConfigureAwait(false);
        var check = await CheckAsync(saved.Collection, plan, paths, ct).ConfigureAwait(false);
        var message = check.Unavailable is { } why ? $"Applied; could not check: {why}"
            : check.AllMatched ? $"Applied: Penumbra resolves all {check.Checked} checked files to the new ones."
            : $"Applied, but Penumbra resolves only {check.Matched} of {check.Checked} checked files to the new ones (another mod may win).";
        return new ReassignmentStatus(saved, ReassignmentState.Applied, message, check, false);
    }

    /// <summary>Asks Penumbra what each planned model and material resolves to in the collection (files are what can be checked).</summary>
    private async Task<ReassignmentCheck> CheckAsync(CollectionId collection, ReassignmentPlan plan, IReadOnlyDictionary<string, string> paths, CancellationToken ct)
    {
        if (!engine.Capabilities.Supports(EngineCapability.ResolvePath))
            return new ReassignmentCheck(0, 0, [], "Penumbra cannot resolve paths.");
        var sample = plan.Files.Where(f => f.GamePath.EndsWith(".mdl", StringComparison.Ordinal) || f.GamePath.EndsWith(".mtrl", StringComparison.Ordinal)).Take(60).ToList();
        int matched = 0;
        var problems = new List<string>();
        foreach (var f in sample)
        {
            var r = await engine.Resolver.ResolveAsync(collection, f.GamePath, ct).ConfigureAwait(false);
            if (!r.IsSuccess)
                return new ReassignmentCheck(0, 0, [], r.Message ?? r.Status.ToString());
            if (Same(r.Value, paths[f.GamePath]))
                matched++;
            else if (problems.Count < 10)
                problems.Add($"{f.GamePath} → {r.Value}");
        }

        return new ReassignmentCheck(sample.Count, matched, problems, null);
    }

    private static bool Same(string? a, string b)
        => a is not null && string.Equals(a.Replace('\\', '/').TrimStart('/'), b.Replace('\\', '/').TrimStart('/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Puts the target item of an applied change on with Glamourer (dyes kept; the previous look is kept for Remove).</summary>
    public async Task<string?> WearAsync(long id, CancellationToken ct = default)
    {
        ReassignmentStatus? status;
        lock (statuses)
            statuses.TryGetValue(id, out status);
        if (status is null)
            return "Unknown item change.";
        var worn = await WearAsync(status, ct).ConfigureAwait(false);
        Set(worn);
        return worn.Worn ? null : worn.Message;
    }

    private async Task<ReassignmentStatus> WearAsync(ReassignmentStatus status, CancellationToken ct)
    {
        if (glamourer is null)
            return status with { Message = status.Message + " Glamourer is not set up, so the item was not put on." };
        // The bridge only knows Glamourer is there after a probe (same as "Wear this").
        if (!glamourer.IsAvailable)
            await glamourer.RefreshAsync(ct).ConfigureAwait(false);
        if (!glamourer.IsAvailable || GearSlots.FromCode(status.Saved.Target.SlotCode) is not { } slot)
            return status with { Message = status.Message + $" The item was not put on: {glamourer.Status}" };
        var g = glamourer;
        var (saveResult, state) = await g.GetPlayerStateJsonAsync(ct).ConfigureAwait(false);
        var set = await g.SetItemAsync(slot, status.Saved.Target.ItemId, ct).ConfigureAwait(false);
        if (!set.Ok)
            return status with { Message = status.Message + $" Glamourer could not put {status.Saved.Target.Name} on: {set.Error}" };
        if (saveResult.Ok && state is not null && Look(state) is { } look && look.Gear.TryGetValue(slot, out var had) && had.ItemId != status.Saved.Target.ItemId)
        {
            var who = await WhoAsync(ct).ConfigureAwait(false);
            lock (wearUndo)
            {
                if (wearUndo.TryGetValue(status.Saved.Id, out var first))
                    HandOver(first, status.Saved.Target.ItemId); // worn again over another change
                wearUndo[status.Saved.Id] = new WornBefore(who, look.At(slot));
            }
        }

        return status with { Worn = true, Message = status.Message + $" Wearing {status.Saved.Target.Name}." };
    }

    private async Task<ulong?> WhoAsync(CancellationToken ct)
        => character is null ? null : (await character.GetAsync(ct).ConfigureAwait(false))?.ContentId;

    /// <summary>Puts the slot back, unless another character is here or the slot shows something else by now. Null when nothing went wrong.</summary>
    private async Task<string?> TakeOffAsync(IGlamourerBridge g, WornBefore before, ulong target, CancellationToken ct)
    {
        if (before.Who != await WhoAsync(ct).ConfigureAwait(false))
            return null;
        var (read, json) = await g.GetPlayerStateJsonAsync(ct).ConfigureAwait(false);
        if (!read.Ok || json is null)
            return read.Error ?? "Glamourer could not read your look.";
        var old = before.Look.Item;
        if (Look(json) is not { } now || !now.Gear.TryGetValue(old.Slot, out var shown) || shown.ItemId != target)
        {
            lock (wearUndo)
                HandOver(before, target);
            return null;
        }

        var r = await g.SetItemAsync(old.Slot, old.ItemId, old.Stains, ct).ConfigureAwait(false);
        if (r.Ok && before.Look.AdvancedDyes.Count > 0)
            r = await g.ApplyPlayerStateJsonAsync(LookFilter.AdvancedDyesOnly(json, before.Look.AdvancedDyes), ct).ConfigureAwait(false);
        return r.Ok ? null : r.Error ?? "Glamourer refused it.";
    }

    private long? WornWithSameTarget(ReassignmentStatus removed)
    {
        lock (statuses)
            return statuses.Values.FirstOrDefault(s => s.Saved.Id != removed.Saved.Id && s is { State: ReassignmentState.Applied, Worn: true }
                                                       && s.Saved.Target.ItemId == removed.Saved.Target.ItemId)?.Saved.Id;
    }

    /// <summary>Another change worn over this one then goes back to what was there before both. Call with <see cref="wearUndo"/> locked.</summary>
    private void HandOver(WornBefore before, ulong target)
    {
        foreach (var (id, over) in wearUndo.Where(kv => kv.Value.Who == before.Who && kv.Value.Look.Item.Slot == before.Look.Item.Slot
                                                        && kv.Value.Look.Item.ItemId == target).ToList())
            wearUndo[id] = over with { Look = before.Look };
    }

    private static WornLook? Look(string json)
    {
        try
        {
            return WornLook.Parse(json);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private void Set(ReassignmentStatus status)
    {
        lock (statuses)
            statuses[status.Saved.Id] = status;
        Changed?.Invoke();
    }

    private string FolderFor(long id) => Path.Combine(workFolder, id.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private void DeleteFolder(long id)
    {
        try
        {
            var dir = FolderFor(id);
            if (Directory.Exists(dir))
                Directory.Delete(dir, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left behind; the next apply of the same id overwrites it.
        }
    }

    private void OnHealthChanged(EngineHealth health)
    {
        var was = lastHealth;
        lastHealth = health.State;
        if (health.State is EngineHealthState.Ready or EngineHealthState.Degraded && was is not (EngineHealthState.Ready or EngineHealthState.Degraded))
            _ = Task.Run(() => ReapplyAllAsync());
    }

    /// <summary>Removes Wardrobe's temporary mods when the plugin unloads (called on the framework thread).</summary>
    public void Dispose()
    {
        engine.HealthChanged -= OnHealthChanged;
        if (engine.TemporaryMods is not { } temp)
            return;
        List<ReassignmentStatus> applied;
        lock (statuses)
            applied = statuses.Values.Where(s => s.State == ReassignmentState.Applied).ToList();
        foreach (var s in applied)
            temp.RemoveNow(Tag(s.Saved.Id), s.Saved.Collection, TemporaryPriority);
    }

    /// <summary>The options in effect for the local player, or the mod's defaults when settings can't be read.</summary>
    private async Task<IReadOnlyCollection<string>> SelectedOptionsAsync(ModId mod, ModContents contents, CancellationToken ct)
    {
        IReadOnlyDictionary<string, IReadOnlyList<string>>? selected = null;
        var collection = await engine.Collections.GetLocalPlayerCollectionAsync(ct).ConfigureAwait(false);
        if (collection.IsSuccess && collection.Value is { } c)
        {
            var settings = await engine.Settings.GetAsync(c.Id, mod, false, ct).ConfigureAwait(false);
            if (settings.IsSuccess && settings.Value is { } s)
                selected = s.SelectedOptions;
        }

        selected ??= contents.DefaultSelections;
        return selected is null ? [] : selected.SelectMany(kv => kv.Value.Select(o => $"{kv.Key}/{o}")).ToList();
    }

    /// <summary>Reads one of the mod's files with shared access; refuses paths that leave the mod folder.</summary>
    internal static byte[]? ReadModFile(string root, string relative)
    {
        if (ReassignmentPackage.ModFilePath(root, relative) is not { } full || !File.Exists(full))
            return null;
        try
        {
            using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return ms.ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>Turns a plan into the temporary mod's redirect map, writing edited files to Wardrobe's own folder.</summary>
public static class ReassignmentPackage
{
    /// <returns>Game path → absolute file path (mod files in place, edited files in <paramref name="outFolder"/>) or game path.</returns>
    public static IReadOnlyDictionary<string, string> Build(ReassignmentPlan plan, string modFolder, string outFolder)
    {
        if (Directory.Exists(outFolder))
            Directory.Delete(outFolder, true);
        Directory.CreateDirectory(outFolder);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var n = 0;
        foreach (var f in plan.Files)
        {
            switch (f.Source)
            {
                case PlannedSource.ModFile:
                    map[f.GamePath] = ModFilePath(modFolder, f.From) ?? throw new InvalidOperationException($"'{f.From}' is outside the mod folder.");
                    break;
                case PlannedSource.GameFile:
                    map[f.GamePath] = f.From;
                    break;
                default:
                    var file = Path.Combine(outFolder, $"{n++:0000}_{Path.GetFileName(f.GamePath)}");
                    File.WriteAllBytes(file, f.Data ?? throw new InvalidOperationException($"No data for edited file {f.GamePath}."));
                    map[f.GamePath] = file;
                    break;
            }
        }

        return map;
    }

    /// <summary>Absolute path of a mod-relative file, or null when it would leave the mod folder.</summary>
    public static string? ModFilePath(string modFolder, string relative)
    {
        var root = Path.GetFullPath(modFolder);
        var full = Path.GetFullPath(Path.Combine(root, relative.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar)));
        var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase) ? full : null;
    }
}
