using System.Text.Json;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Imports;
using Wardrobe.Contracts.Priority;
using Wardrobe.Core.Library;

namespace Wardrobe.Core.Priority;

public sealed record PlanResult(PriorityPlan? Plan, string? Error);

/// <summary>What was checked after applying. Only paths actually resolved by the engine count.</summary>
public sealed record Verification(bool SettingsConfirmed, int PathsChecked, int PathsWon, IReadOnlyList<string> Problems);

public sealed record ActivationResult(bool Applied, PriorityPlan? Plan, string Summary, Verification? Verification, long? TransactionId,
    PriorityRaise? Raise = null);

/// <summary>A priority Wardrobe raised so a mod wins, kept so it can be put back later without switching the mod off.</summary>
public sealed record PriorityRaise(ModId Mod, string ModName, CollectionInfo Collection, int From, int To, bool WasEnabled, bool WasInherited,
    IReadOnlyList<long> Transactions)
{
    /// <summary>Joins a later raise of the same mod on to this one, unless the priority was changed in between.</summary>
    public PriorityRaise Then(PriorityRaise later)
        => later.Mod == Mod && later.Collection.Id == Collection.Id && later.From == To
            ? this with { To = later.To, Transactions = [.. Transactions, .. later.Transactions] }
            : later;
}

public sealed record UndoResult(int Restored, IReadOnlyList<string> Skipped, IReadOnlyList<string> Errors)
{
    public string Summary => Errors.Count > 0 ? $"Restored {Restored}; {Errors.Count} failed: {Errors[0]}"
        : Skipped.Count > 0 ? $"Restored {Restored}; left {Skipped.Count} alone because you changed them since: {Skipped[0]}"
        : Restored == 0 ? "Nothing to restore." : $"Restored {Restored} setting(s).";
}

/// <summary>
/// Smart Priority: enabling a mod makes it win its resource conflicts in the local player's effective collection with the
/// smallest sufficient priority, after checking protections and side effects. Every change is recorded and can be undone;
/// undo never overwrites a setting the user changed afterwards unless forced. Only that one collection is ever changed.
/// </summary>
public sealed class SmartPriorityService
{
    public const string SettingsKey = "priority.settings";

    private readonly IModEngine engine;
    private readonly ModLibraryService library;
    private readonly IPriorityStore store;
    private readonly ISettingsStore settingsStore;
    private readonly TimeSpan settleDelay;
    private readonly SemaphoreSlim gate = new(1, 1);

    public SmartPriorityService(IModEngine engine, ModLibraryService library, IPriorityStore store, ISettingsStore settingsStore, TimeSpan? settleDelay = null)
    {
        this.engine = engine;
        this.library = library;
        this.store = store;
        this.settingsStore = settingsStore;
        this.settleDelay = settleDelay ?? TimeSpan.FromMilliseconds(500);
    }

    public SmartPrioritySettings Settings { get; private set; } = new();

    /// <summary>Raised after any change this service applied (activation, undo, normalisation).</summary>
    public event Action? Changed;

    public async Task LoadSettingsAsync(CancellationToken ct = default)
    {
        var json = await settingsStore.GetAsync(SettingsKey, ct).ConfigureAwait(false);
        if (json is null)
            return;
        try
        {
            Settings = JsonSerializer.Deserialize<SmartPrioritySettings>(json) ?? new();
        }
        catch (JsonException)
        {
            Settings = new();
        }
    }

    public async Task SaveSettingsAsync(SmartPrioritySettings settings, CancellationToken ct = default)
    {
        Settings = settings;
        await settingsStore.SetAsync(SettingsKey, JsonSerializer.Serialize(settings), ct).ConfigureAwait(false);
    }

    // ───────────── planning ─────────────

    public async Task<PlanResult> PlanAsync(ModId mod, bool allowProtectedOverride = false, CancellationToken ct = default, IReadOnlySet<ModId>? ignore = null)
    {
        var (request, error) = await PrepareAsync(mod, allowProtectedOverride, ct, ignore).ConfigureAwait(false);
        return request is null ? new(null, error) : new(SmartPriorityPlanner.Plan(request), null);
    }

    /// <summary>
    /// Everything a plan needs, read once. A caller can plan several variants from it (for example options that are not applied yet).
    /// Changes nothing.
    /// </summary>
    public async Task<(PlanRequest? Request, string? Error)> PrepareAsync(ModId mod, bool allowProtectedOverride = false, CancellationToken ct = default,
        IReadOnlySet<ModId>? ignore = null)
    {
        var collection = await library.CurrentCollectionAsync(ct).ConfigureAwait(false);
        if (collection is null)
            return (null, "No collection is active for your character (are you logged in?).");

        var all = await engine.Settings.GetAllAsync(collection.Id, ignoreInheritance: false, ct).ConfigureAwait(false);
        if (!all.IsSuccess || all.Value is null)
            return (null, $"Could not read the collection's settings: {all.Message ?? all.Status.ToString()}");

        var names = library.Snapshot.Mods.ToDictionary(m => m.Id, m => m.Name);
        var name = names.GetValueOrDefault(mod, mod.Directory);

        var stored = await store.GetStoredContentsAsync(
            all.Value.Where(kv => kv.Value.Enabled).Select(kv => kv.Key).Append(mod).ToHashSet(), ct).ConfigureAwait(false);

        // The selected mod is read fresh so its options and defaults are current.
        var fresh = await engine.Mods.GetContentsAsync(mod, ct).ConfigureAwait(false);
        var contents = fresh.IsSuccess && fresh.Value is not null ? fresh.Value : stored.GetValueOrDefault(mod);
        if (contents is null)
            return (null, $"Could not read what '{name}' changes: {fresh.Message ?? fresh.Status.ToString()}");

        var enabled = all.Value.Where(kv => kv.Value.Enabled && kv.Key != mod)
            .Select(kv => new EnabledMod(kv.Key, names.GetValueOrDefault(kv.Key, kv.Key.Directory), kv.Value, stored.GetValueOrDefault(kv.Key)))
            .ToList();

        var protections = (await store.GetProtectionsAsync(ct).ConfigureAwait(false))
            .GroupBy(p => p.Mod).ToDictionary(g => g.Key, g => (IReadOnlyList<ProtectionKind>)g.Select(p => p.Kind).ToList());

        return (new PlanRequest(mod, name, collection, all.Value.GetValueOrDefault(mod), contents, enabled,
            protections, allowProtectedOverride, await CollectionNotesAsync(collection, ct).ConfigureAwait(false), ignore), null);
    }

    /// <summary>Every conflict between enabled mods in the local player's effective collection (for the dashboard). Changes nothing.</summary>
    /// <summary>
    /// Game paths each mod redirects with its current options (or <paramref name="overrides"/>), from the stored analysis.
    /// Mods never analysed are absent.
    /// </summary>
    /// <summary>The stored analysis (every option's files and metadata) of the given mods; mods not analysed yet are left out.</summary>
    public Task<IReadOnlyDictionary<ModId, ModContents>> StoredContentsAsync(IReadOnlyCollection<ModId> mods, CancellationToken ct = default)
        => store.GetStoredContentsAsync(mods, ct);

    public async Task<IReadOnlyDictionary<ModId, HashSet<string>>> ActivePathsAsync(IReadOnlyCollection<ModId> mods, IReadOnlyDictionary<ModId, ModSettings> settings,
        IReadOnlyDictionary<ModId, IReadOnlyDictionary<string, IReadOnlyList<string>>>? overrides = null, CancellationToken ct = default)
    {
        var stored = await store.GetStoredContentsAsync(mods, ct).ConfigureAwait(false);
        return stored.ToDictionary(kv => kv.Key, kv => ActiveResources.Paths(kv.Value,
            overrides?.GetValueOrDefault(kv.Key) is { } o ? o : ActiveResources.Selection(settings.GetValueOrDefault(kv.Key), kv.Value)));
    }

    public async Task<(ConflictReport? Report, string? Error)> AnalyzeCollectionAsync(CancellationToken ct = default)
    {
        var collection = await library.CurrentCollectionAsync(ct).ConfigureAwait(false);
        if (collection is null)
            return (null, "No collection is active for your character (are you logged in?).");

        var all = await engine.Settings.GetAllAsync(collection.Id, ignoreInheritance: false, ct).ConfigureAwait(false);
        if (!all.IsSuccess || all.Value is null)
            return (null, $"Could not read the collection's settings: {all.Message ?? all.Status.ToString()}");

        var names = library.Snapshot.Mods.ToDictionary(m => m.Id, m => m.Name);
        var on = all.Value.Where(kv => kv.Value.Enabled).ToList();
        var stored = await store.GetStoredContentsAsync(on.Select(kv => kv.Key).ToHashSet(), ct).ConfigureAwait(false);
        var protections = (await store.GetProtectionsAsync(ct).ConfigureAwait(false))
            .GroupBy(p => p.Mod).ToDictionary(g => g.Key, g => (IReadOnlyList<ProtectionKind>)g.Select(p => p.Kind).ToList());
        var enabled = on.Select(kv => new EnabledMod(kv.Key, names.GetValueOrDefault(kv.Key, kv.Key.Directory), kv.Value, stored.GetValueOrDefault(kv.Key))).ToList();
        return (await Task.Run(() => ConflictAnalyzer.Analyze(collection, enabled, protections), ct).ConfigureAwait(false), null);
    }

    /// <summary>
    /// Asks the engine which of the two mods actually supplies their shared files now (checks up to 3 files).
    /// Null when the engine cannot tell (path resolution unavailable, or the shared files are swaps).
    /// </summary>
    public async Task<ModId?> ActualWinnerAsync(ConflictPair pair, CancellationToken ct = default)
    {
        if (!engine.Capabilities.Supports(EngineCapability.ResolvePath) || library.Snapshot.Collection is not { } collection)
            return null;
        string Marker(ModId m) => "/" + m.Directory.Replace('\\', '/').ToLowerInvariant() + "/";
        foreach (var path in pair.SharedPaths.Take(3))
        {
            var r = await engine.Resolver.ResolveAsync(collection.Id, path, ct).ConfigureAwait(false);
            if (r.Value is not { } resolved)
                continue;
            var norm = resolved.Replace('\\', '/').ToLowerInvariant();
            if (norm.Contains(Marker(pair.A), StringComparison.Ordinal))
                return pair.A;
            if (norm.Contains(Marker(pair.B), StringComparison.Ordinal))
                return pair.B;
        }

        return null;
    }

    private async Task<IReadOnlyList<string>> CollectionNotesAsync(CollectionInfo collection, CancellationToken ct)
    {
        var assignments = await engine.Collections.GetAssignmentsAsync(ct).ConfigureAwait(false);
        if (!assignments.IsSuccess || assignments.Value is null)
            return [];
        var roles = assignments.Value.Where(a => a.Collection == collection.Id && a.Role != CollectionRole.Current).Select(a => a.Role).ToList();
        return roles.Contains(CollectionRole.Base)
            ? [$"'{collection.Name}' is also your Base collection, so the change applies to every character that has no collection of its own."]
            : [];
    }

    // ───────────── applying ─────────────

    /// <summary>
    /// Applies a plan the user has seen. The plan is recomputed first; if anything changed since the preview, nothing is applied.
    /// </summary>
    public async Task<ActivationResult> ActivateAsync(PriorityPlan approved, CancellationToken ct = default, IReadOnlySet<ModId>? ignore = null)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var overridden = approved.SideEffects.Any(s => s.StartsWith("Protection overridden", StringComparison.Ordinal));
            var (plan, error) = await PlanAsync(approved.Mod, overridden, ct, ignore).ConfigureAwait(false);
            if (plan is null)
                return new(false, null, error ?? "Could not plan.", null, null);
            if (plan.Outcome != approved.Outcome || plan.NewPriority != approved.NewPriority || plan.Collection != approved.Collection
                || plan.Conflicts.Count != approved.Conflicts.Count)
                return new(false, plan, "Something changed since the preview. Review it again.", null, null);
            if (plan.Outcome is PlanOutcome.Blocked or PlanOutcome.CannotWin)
                return new(false, plan, plan.BlockReason ?? "Blocked.", null, null);

            var raise = plan.ChangesPriority && Settings.Enabled && Settings.LastSelectedWins;
            var newPriority = raise ? plan.NewPriority : plan.CurrentPriority;

            if (raise)
            {
                var set = await engine.Settings.SetPriorityAsync(plan.Collection, plan.Mod, newPriority, ct).ConfigureAwait(false);
                if (!set.IsSuccess)
                    return new(false, plan, $"Could not set the priority: {set.Message ?? set.Status.ToString()}", null, null);
            }

            if (!plan.CurrentlyEnabled)
            {
                var on = await engine.Settings.SetEnabledAsync(plan.Collection, plan.Mod, true, ct).ConfigureAwait(false);
                if (!on.IsSuccess)
                {
                    EngineResult? rollback = raise ? await RestoreAsync(plan.Collection, Change(plan, newPriority) with { NewEnabled = plan.CurrentlyEnabled }, ct).ConfigureAwait(false) : null;
                    return new(false, plan, $"Could not enable the mod: {on.Message ?? on.Status.ToString()}"
                        + (rollback is { } rb && !rb.IsSuccess ? $" Restoring the priority also failed: {rb.Message}" : raise ? " The priority was put back." : ""), null, null);
                }
            }

            var change = Change(plan, newPriority);
            if (change.NewPriority == change.PreviousPriority && change.NewEnabled == change.PreviousEnabled)
                return new(false, plan, $"'{plan.ModName}' is already enabled and already wins.", null, null);

            long? txId = null;
            if (Settings.RecordHistory)
                txId = await store.AddTransactionAsync(new ModTransaction(0, TransactionKind.Activation, plan.Collection, plan.CollectionName,
                    DateTimeOffset.Now, Reason(plan, raise), Automatic: raise, [change],
                    plan.Conflicts.Select(c => c.Name).ToList(),
                    SmartPriorityPlanner.Sample(plan.Conflicts.SelectMany(c => c.SharedPaths).Distinct().ToList()), null), ct).ConfigureAwait(false);

            var verification = await VerifyAsync(plan, newPriority, ct).ConfigureAwait(false);
            if (Settings.RedrawAfterChange && engine.Capabilities.Supports(EngineCapability.Redraw))
                await engine.Redraw.RedrawAsync(RedrawScope.LocalPlayer, null, ct).ConfigureAwait(false);

            await library.RefreshAsync(ct).ConfigureAwait(false);
            Changed?.Invoke();
            return new(true, plan, Summary(plan, raise, newPriority, verification), verification, txId,
                raise ? new PriorityRaise(plan.Mod, plan.ModName, new CollectionInfo(plan.Collection, plan.CollectionName), plan.CurrentPriority, newPriority,
                    plan.CurrentlyEnabled, plan.CurrentlyInherited, txId is { } id ? [id] : []) : null);
        }
        finally
        {
            gate.Release();
        }
    }

    private static PriorityChange Change(PriorityPlan plan, int newPriority)
        => new(plan.Mod, plan.ModName, plan.CurrentPriority, newPriority, plan.CurrentlyEnabled, true, plan.CurrentlyInherited, plan.HasSettings);

    private static string Reason(PriorityPlan plan, bool raised)
        => raised
            ? $"Enabled '{plan.ModName}' and raised its priority {plan.CurrentPriority} → {plan.NewPriority} to win over {string.Join(", ", plan.Losers.Select(c => $"{c.Name} ({c.Priority})"))}."
            : $"Enabled '{plan.ModName}' (priority unchanged).";

    private static string Summary(PriorityPlan plan, bool raised, int priority, Verification v)
    {
        var what = raised ? $"Enabled '{plan.ModName}' at priority {priority} (was {plan.CurrentPriority})." : $"Enabled '{plan.ModName}'.";
        var check = !v.SettingsConfirmed ? " Penumbra did not confirm the new settings."
            : v.PathsChecked == 0 ? ""
            : v.PathsWon == v.PathsChecked ? $" Checked {v.PathsChecked} contested file(s): all now come from this mod."
            : $" Checked {v.PathsChecked} contested file(s): {v.PathsWon} come from this mod, {v.PathsChecked - v.PathsWon} do not.";
        return what + check;
    }

    /// <summary>Reads the settings back and resolves a sample of contested file redirects through the engine.</summary>
    private async Task<Verification> VerifyAsync(PriorityPlan plan, int priority, CancellationToken ct)
    {
        var problems = new List<string>();
        await Task.Delay(settleDelay, ct).ConfigureAwait(false);

        var s = await engine.Settings.GetAsync(plan.Collection, plan.Mod, ignoreInheritance: false, ct).ConfigureAwait(false);
        var confirmed = s.IsSuccess && s.Value is { Enabled: true } v && v.Priority == priority;
        if (!confirmed)
            problems.Add($"Settings read back as {(s.Value is { } x ? $"enabled={x.Enabled}, priority={x.Priority}" : s.Message ?? "nothing")}.");

        if (!engine.Capabilities.Supports(EngineCapability.ResolvePath))
            return new(confirmed, 0, 0, problems);

        var contents = await engine.Mods.GetContentsAsync(plan.Mod, ct).ConfigureAwait(false);
        if (contents.Value is null)
            return new(confirmed, 0, 0, problems);

        var contested = plan.Conflicts.SelectMany(c => c.SharedPaths).ToHashSet(StringComparer.Ordinal);
        var samples = contents.Value.Options
            .Where(o => ActiveResources.IsActive(o, plan.Options))
            .SelectMany(o => o.Redirects)
            .Where(r => r.Kind == RedirectKind.File && contested.Contains(Resources.GamePathParser.Normalize(r.GamePath)))
            .DistinctBy(r => Resources.GamePathParser.Normalize(r.GamePath))
            .Take(10)
            .ToList();

        var marker = "/" + plan.Mod.Directory.Replace('\\', '/').ToLowerInvariant() + "/";
        var won = 0;
        foreach (var r in samples)
        {
            var res = await engine.Resolver.ResolveAsync(plan.Collection, r.GamePath, ct).ConfigureAwait(false);
            if (res.Value is { } path && path.Replace('\\', '/').ToLowerInvariant().Contains(marker, StringComparison.Ordinal))
                won++;
            else
                problems.Add($"{r.GamePath} resolves to {res.Value ?? res.Message ?? "nothing"}.");
        }

        return new(confirmed, samples.Count, won, problems);
    }

    // ───────────── undo / restore ─────────────

    public Task<IReadOnlyList<ModTransaction>> GetHistoryAsync(int limit = 200, CancellationToken ct = default) => store.GetTransactionsAsync(limit, ct);

    public const string AlreadyUndone = "Already undone.";

    /// <summary>Puts every change of a transaction back. Settings changed since are skipped unless <paramref name="force"/>.</summary>
    public async Task<UndoResult> UndoAsync(long transactionId, bool force = false, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var tx = (await store.GetTransactionsAsync(int.MaxValue, ct).ConfigureAwait(false)).FirstOrDefault(t => t.Id == transactionId);
            if (tx is null)
                return new(0, [], ["That history entry no longer exists."]);
            if (tx.UndoneAt is not null)
                return new(0, [], [AlreadyUndone]);
            return await UndoOneAsync(tx, force, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Undoes every automatic priority change that is still in effect, newest first.</summary>
    public async Task<UndoResult> ResetAutomaticAsync(bool force = false, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var restored = 0;
            var skipped = new List<string>();
            var errors = new List<string>();
            foreach (var tx in (await store.GetTransactionsAsync(int.MaxValue, ct).ConfigureAwait(false))
                         .Where(t => t.Automatic && t.UndoneAt is null).OrderByDescending(t => t.Id))
            {
                var r = await UndoOneAsync(tx, force, ct).ConfigureAwait(false);
                restored += r.Restored;
                skipped.AddRange(r.Skipped);
                errors.AddRange(r.Errors);
            }

            return new(restored, skipped, errors);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Puts a raised priority back and leaves the mod on. Skipped when the priority is no longer the one Wardrobe set. A mod that was on
    /// through inheritance goes back to inheriting. With <paramref name="finish"/> off, the caller redraws and refreshes itself.
    /// </summary>
    public async Task<UndoResult> LowerAsync(PriorityRaise raise, CancellationToken ct = default, bool finish = true)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = await engine.Settings.GetAsync(raise.Collection.Id, raise.Mod, false, ct).ConfigureAwait(false);
            if (!now.IsSuccess)
                return new(0, [], [now.Message ?? now.Status.ToString()]);
            var (enabled, priority) = (now.Value?.Enabled ?? false, now.Value?.Priority ?? 0);
            if (priority == raise.From)
                return new(0, [], []);
            if (priority != raise.To)
                return new(0, [$"{raise.ModName} (now priority {priority})"], []);

            var change = new PriorityChange(raise.Mod, raise.ModName, raise.From, priority, enabled, enabled, raise.WasInherited && raise.WasEnabled && enabled, true);
            var r = await RestoreAsync(raise.Collection.Id, change, ct).ConfigureAwait(false);
            if (!r.IsSuccess)
                return new(0, [], [r.Message ?? r.Status.ToString()]);

            // Undoing a history entry would also switch the mod off again if it was off, so that entry stays open.
            if (raise.WasEnabled)
                foreach (var id in raise.Transactions)
                    await store.MarkUndoneAsync(id, DateTimeOffset.Now, ct).ConfigureAwait(false);
            await Record(TransactionKind.Restore, raise.Collection, $"Put the priority of '{raise.ModName}' back to {raise.From} after taking it off.",
                [new PriorityChange(raise.Mod, raise.ModName, priority, raise.From, enabled, enabled, false, true)], ct).ConfigureAwait(false);
            if (finish)
                await AfterChangeAsync(ct).ConfigureAwait(false);
            return new(1, [], []);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Sets a mod back to the priority it had before Wardrobe first changed it in this collection. Skipped when its current
    /// priority is not the last one Wardrobe set (the user changed it since), unless forced.
    /// </summary>
    public async Task<UndoResult> RestoreOriginalAsync(ModId mod, bool force = false, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var collection = await library.CurrentCollectionAsync(ct).ConfigureAwait(false);
            if (collection is null)
                return new(0, [], ["No collection is active."]);
            var changes = (await store.GetTransactionsAsync(int.MaxValue, ct).ConfigureAwait(false))
                .Where(t => t.Collection == collection.Id && t.Kind != TransactionKind.Undo)
                .OrderBy(t => t.Id)
                .SelectMany(t => t.Changes.Where(c => c.Mod == mod))
                .ToList();
            if (changes.Count == 0)
                return new(0, [], ["Wardrobe has not changed this mod's priority in this collection."]);

            var first = changes[0];
            var last = changes[^1];
            var now = await engine.Settings.GetAsync(collection.Id, mod, false, ct).ConfigureAwait(false);
            if (!now.IsSuccess)
                return new(0, [], [now.Message ?? now.Status.ToString()]);
            if (!force && (now.Value?.Priority ?? 0) != last.NewPriority)
                return new(0, [$"{first.ModName}: priority is {now.Value?.Priority ?? 0}, not the {last.NewPriority} Wardrobe set"], []);

            var restore = first with { PreviousInherited = false, NewPriority = now.Value?.Priority ?? 0, NewEnabled = now.Value?.Enabled ?? false, PreviousEnabled = now.Value?.Enabled ?? false };
            var r = await RestoreAsync(collection.Id, restore, ct).ConfigureAwait(false);
            if (!r.IsSuccess)
                return new(0, [], [$"{first.ModName}: {r.Message}"]);

            await Record(TransactionKind.Restore, collection, $"Restored the original priority {first.PreviousPriority} of '{first.ModName}'.",
                [new PriorityChange(mod, first.ModName, restore.NewPriority, first.PreviousPriority, restore.NewEnabled, restore.NewEnabled, false, true)], ct).ConfigureAwait(false);
            await AfterChangeAsync(ct).ConfigureAwait(false);
            return new(1, [], []);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<UndoResult> UndoOneAsync(ModTransaction tx, bool force, CancellationToken ct)
    {
        var restored = new List<PriorityChange>();
        var skipped = new List<string>();
        var errors = new List<string>();

        foreach (var c in tx.Changes)
        {
            var now = await engine.Settings.GetAsync(tx.Collection, c.Mod, false, ct).ConfigureAwait(false);
            if (!now.IsSuccess)
            {
                errors.Add($"{c.ModName}: {now.Message ?? now.Status.ToString()}");
                continue;
            }

            var (enabled, priority) = (now.Value?.Enabled ?? false, now.Value?.Priority ?? 0);
            if (!force && (enabled != c.NewEnabled || priority != c.NewPriority))
            {
                skipped.Add($"{c.ModName} (now {(enabled ? "on" : "off")}, priority {priority})");
                continue;
            }

            var r = await RestoreAsync(tx.Collection, c, ct).ConfigureAwait(false);
            if (r.IsSuccess)
                restored.Add(new PriorityChange(c.Mod, c.ModName, priority, c.PreviousPriority, enabled, c.PreviousEnabled, false, true));
            else
                errors.Add($"{c.ModName}: {r.Message ?? r.Status.ToString()}");
        }

        if (skipped.Count == 0 && errors.Count == 0)
            await store.MarkUndoneAsync(tx.Id, DateTimeOffset.Now, ct).ConfigureAwait(false);
        if (restored.Count > 0)
        {
            await Record(TransactionKind.Undo, new CollectionInfo(tx.Collection, tx.CollectionName), $"Undid: {tx.Reason}", restored, ct).ConfigureAwait(false);
            await AfterChangeAsync(ct).ConfigureAwait(false);
        }

        return new(restored.Count, skipped, errors);
    }

    /// <summary>Restores one change's previous state: inheritance if it was inherited, otherwise priority and enabled state.</summary>
    private async Task<EngineResult> RestoreAsync(CollectionId collection, PriorityChange c, CancellationToken ct)
    {
        if (c.PreviousInherited && engine.Capabilities.Supports(EngineCapability.SetModInheritance))
            return await InheritAgainAsync(collection, c, ct).ConfigureAwait(false);

        var p = await engine.Settings.SetPriorityAsync(collection, c.Mod, c.PreviousPriority, ct).ConfigureAwait(false);
        if (!p.IsSuccess)
            return p;
        return c.PreviousEnabled == c.NewEnabled ? p : await engine.Settings.SetEnabledAsync(collection, c.Mod, c.PreviousEnabled, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Back to inheriting drops the mod's own settings, so options you chose since are compared with the inherited ones and kept: then the mod
    /// keeps settings of its own, with the earlier priority and state.
    /// </summary>
    private async Task<EngineResult> InheritAgainAsync(CollectionId collection, PriorityChange c, CancellationToken ct)
    {
        var mine = await engine.Settings.GetAsync(collection, c.Mod, false, ct).ConfigureAwait(false);
        var r = await engine.Settings.SetInheritAsync(collection, c.Mod, true, ct).ConfigureAwait(false);
        if (!r.IsSuccess || mine.Value is not { Inherited: false } own)
            return r;
        var parent = await engine.Settings.GetAsync(collection, c.Mod, false, ct).ConfigureAwait(false);
        if (!parent.IsSuccess)
            return r;
        var chosen = own.SelectedOptions.Where(kv => parent.Value?.SelectedOptions.TryGetValue(kv.Key, out var o) != true
                                                     || !o!.ToHashSet(StringComparer.Ordinal).SetEquals(kv.Value)).ToList();
        if (chosen.Count == 0)
            return r;
        foreach (var (group, options) in chosen)
        {
            var set = await engine.Settings.SetOptionsAsync(collection, c.Mod, group, options, ct).ConfigureAwait(false);
            if (!set.IsSuccess && set.Status != EngineStatus.NothingChanged)
                return set;
        }

        var p = await engine.Settings.SetPriorityAsync(collection, c.Mod, c.PreviousPriority, ct).ConfigureAwait(false);
        if (!p.IsSuccess && p.Status != EngineStatus.NothingChanged)
            return p;
        var e = await engine.Settings.SetEnabledAsync(collection, c.Mod, c.PreviousEnabled, ct).ConfigureAwait(false);
        return e.IsSuccess || e.Status != EngineStatus.NothingChanged ? e : r;
    }

    // ───────────── normalisation ─────────────

    public async Task<(IReadOnlyList<NormalizationStep> Steps, string? Problem)> PlanNormalizationAsync(CancellationToken ct = default)
    {
        var collection = await library.CurrentCollectionAsync(ct).ConfigureAwait(false);
        if (collection is null)
            return ([], "No collection is active.");
        var own = await engine.Settings.GetAllAsync(collection.Id, ignoreInheritance: true, ct).ConfigureAwait(false);
        if (!own.IsSuccess || own.Value is null)
            return ([], own.Message ?? own.Status.ToString());
        var names = library.Snapshot.Mods.ToDictionary(m => m.Id, m => m.Name);
        var protections = (await store.GetProtectionsAsync(ct).ConfigureAwait(false))
            .GroupBy(p => p.Mod).ToDictionary(g => g.Key, g => (IReadOnlyList<ProtectionKind>)g.Select(p => p.Kind).ToList());
        var (steps, problem) = PriorityNormalizer.Plan(own.Value.Select(kv => (kv.Key, names.GetValueOrDefault(kv.Key, kv.Key.Directory), kv.Value)).ToList(), protections);
        if (problem is not null || steps.Count == 0)
            return (steps, problem);
        var all = await engine.Settings.GetAllAsync(collection.Id, ignoreInheritance: false, ct).ConfigureAwait(false);
        if (!all.IsSuccess || all.Value is null)
            return ([], all.Message ?? all.Status.ToString());
        var inherited = all.Value.Where(kv => kv.Value is { Inherited: true, Enabled: true }).Select(kv => kv.Value.Priority).Distinct().ToList();
        return steps.Any(s => inherited.Any(p => s.From.CompareTo(p) != s.To.CompareTo(p)))
            ? (steps, "This collection also uses mods from another collection it inherits from. Renumbering would change which of them wins, so nothing can be renumbered here.")
            : (steps, null);
    }

    /// <summary>Applies a normalisation the user confirmed; recorded as one transaction so it can be undone.</summary>
    public async Task<UndoResult> ApplyNormalizationAsync(IReadOnlyList<NormalizationStep> steps, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var collection = await library.CurrentCollectionAsync(ct).ConfigureAwait(false);
            if (collection is null)
                return new(0, [], ["No collection is active."]);
            var own = await engine.Settings.GetAllAsync(collection.Id, ignoreInheritance: true, ct).ConfigureAwait(false);
            if (!own.IsSuccess || own.Value is null)
                return new(0, [], [own.Message ?? own.Status.ToString()]);

            var done = new List<PriorityChange>();
            var skipped = new List<string>();
            var errors = new List<string>();
            foreach (var s in steps)
            {
                if (!own.Value.TryGetValue(s.Mod, out var cur) || cur.Priority != s.From)
                {
                    skipped.Add(s.Name);
                    continue;
                }

                var r = await engine.Settings.SetPriorityAsync(collection.Id, s.Mod, s.To, ct).ConfigureAwait(false);
                if (r.IsSuccess)
                    done.Add(new PriorityChange(s.Mod, s.Name, s.From, s.To, cur.Enabled, cur.Enabled, false, true));
                else
                    errors.Add($"{s.Name}: {r.Message}");
            }

            if (done.Count > 0)
            {
                await Record(TransactionKind.Normalization, collection, $"Normalised {done.Count} priorities (order kept).", done, ct).ConfigureAwait(false);
                await AfterChangeAsync(ct).ConfigureAwait(false);
            }

            return new(done.Count, skipped, errors);
        }
        finally
        {
            gate.Release();
        }
    }

    // ───────────── protections ─────────────

    public Task<IReadOnlyList<ModProtection>> GetProtectionsAsync(CancellationToken ct = default) => store.GetProtectionsAsync(ct);

    public async Task SetProtectionAsync(ModId mod, ProtectionKind kind, bool on, CancellationToken ct = default)
    {
        await store.SetProtectionAsync(mod, kind, on, ct).ConfigureAwait(false);
        Changed?.Invoke();
    }

    private async Task Record(TransactionKind kind, CollectionInfo collection, string reason, IReadOnlyList<PriorityChange> changes, CancellationToken ct)
    {
        if (Settings.RecordHistory || kind is TransactionKind.Normalization)
            await store.AddTransactionAsync(new ModTransaction(0, kind, collection.Id, collection.Name, DateTimeOffset.Now, reason, false, changes, [], [], null), ct)
                .ConfigureAwait(false);
    }

    /// <summary>Redraws your character (when that preference is on), refreshes the library and raises <see cref="Changed"/>.</summary>
    internal async Task AfterChangeAsync(CancellationToken ct, bool redraw = true)
    {
        if (redraw && Settings.RedrawAfterChange && engine.Capabilities.Supports(EngineCapability.Redraw))
            await engine.Redraw.RedrawAsync(RedrawScope.LocalPlayer, null, ct).ConfigureAwait(false);
        await library.RefreshAsync(ct).ConfigureAwait(false);
        Changed?.Invoke();
    }
}
