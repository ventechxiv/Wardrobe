using System.Collections.Concurrent;
using System.Text;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Priority;
using Wardrobe.Core.Library;
using Wardrobe.Core.Priority;

namespace Wardrobe.Core.Options;

/// <summary>A change that was worked out but not applied. <see cref="Signature"/> covers everything the decision was based on.</summary>
public sealed record OptionPreview(ModId Mod, string ModName, CollectionInfo Collection, OptionGroupView Group, IReadOnlyList<string> Choice,
    ModSettings? Before, OptionDecision Decision, bool OverrideProtection, string Signature);

/// <summary>What happened, in words for the user.</summary>
public sealed record OptionReport(ModId Mod, bool Ok, string Text);

/// <summary>
/// Shows and changes one mod's options in the local player's effective collection. A change is planned with Smart Priority first; new
/// conflicts that need a decision wait in <see cref="Pending"/>. Never switches a mod on and never touches a parent collection.
/// </summary>
public sealed class ModOptionsService : IDisposable
{
    private sealed record Definition(IReadOnlyList<ModOptionGroup> Groups, IReadOnlyDictionary<string, IReadOnlyList<string>>? Defaults);

    private readonly IModEngine engine;
    private readonly ModLibraryService library;
    private readonly SmartPriorityService priority;
    private readonly ConcurrentDictionary<ModId, Definition> definitions = new();
    private readonly object viewLock = new();
    private ModId? shown;
    private bool stale;
    private bool loading;
    private int busy;
    private volatile ModOptionsView? view;
    private volatile string? viewProblem;
    private volatile OptionPreview? pending;
    private volatile OptionChange? last;
    private volatile OptionReport? report;

    public ModOptionsService(IModEngine engine, ModLibraryService library, SmartPriorityService priority)
    {
        this.engine = engine;
        this.library = library;
        this.priority = priority;
        engine.Changed += OnEngineChanged;
        engine.HealthChanged += OnHealthChanged;
        library.Updated += OnLibraryUpdated;
        priority.Changed += MarkStale; // "Always on" marks
    }

    public bool IsBusy => Volatile.Read(ref busy) != 0;

    /// <summary>A change waiting for the user's answer.</summary>
    public OptionPreview? Pending => pending;

    /// <summary>The change "Undo option change" would take back, when it belongs to the collection in use now.</summary>
    public OptionChange? LastChange => last is { } c && library.Snapshot.Collection?.Id == c.Collection.Id ? c : null;

    public OptionReport? LastReport => report;

    /// <summary>Why <see cref="View"/> has nothing to show; null while loading.</summary>
    public string? ViewProblem => viewProblem;

    // ───────────── showing ─────────────

    /// <summary>
    /// The mod's options, or null while they load. Cheap enough to call every frame: it only starts a background read when the mod is
    /// newly selected or something changed.
    /// </summary>
    public ModOptionsView? View(ModId mod)
    {
        lock (viewLock)
        {
            if (shown != mod)
            {
                shown = mod;
                stale = true;
                report = null;
                viewProblem = null;
                definitions.TryRemove(mod, out _); // option edits of a mod that is off raise no event
            }

            if (stale && !loading)
            {
                stale = false;
                loading = true;
                _ = Task.Run(() => LoadLoopAsync(mod));
            }
        }

        return view is { } v && v.Mod == mod ? v : null;
    }

    private async Task LoadLoopAsync(ModId mod)
    {
        try
        {
            var state = await ReadAsync(mod, fresh: false, CancellationToken.None).ConfigureAwait(false);
            (view, viewProblem) = (state.View, state.Error);
        }
        catch (Exception e)
        {
            (view, viewProblem) = (null, e.Message); // the next change or selection tries again
        }
        finally
        {
            lock (viewLock)
                loading = false;
        }
    }

    private void MarkStale()
    {
        lock (viewLock)
            stale = true;
    }

    private void OnLibraryUpdated(LibrarySnapshot snapshot)
    {
        if (view is { } v && snapshot.Collection?.Id != v.Collection?.Id)
            MarkStale();
    }

    /// <summary>Back after being away: what was read (or failed to be read) before no longer counts.</summary>
    private void OnHealthChanged(EngineHealth health)
    {
        if (health.State != EngineHealthState.Ready)
            return;
        definitions.Clear();
        MarkStale();
    }

    private void OnEngineChanged(ModChange change)
    {
        // Setting changes keep the definition, except "Edited", which means the mod itself was edited.
        if (change.Kind != ModChangeKind.SettingsChanged || change.Detail == "Edited")
        {
            if (change.Mod is { } mod)
                definitions.TryRemove(mod, out _);
            else
                definitions.Clear();
            if (change.Kind == ModChangeKind.Moved && change.Detail is { } from)
                definitions.TryRemove(new ModId(from), out _);
        }

        if (change.Mod is null || change.Mod == shown)
            MarkStale();
    }

    private sealed record State(ModOptionsView? View, ModSettings? Settings, Definition? Definition, string? Error);

    private async Task<State> ReadAsync(ModId mod, bool fresh, CancellationToken ct)
    {
        if (await CollectionAsync(ct).ConfigureAwait(false) is not { } collection)
            return new(null, null, null, "No collection is active for your character (are you logged in?).");

        if (fresh || !definitions.TryGetValue(mod, out var definition))
        {
            var groups = await engine.Mods.GetOptionGroupsAsync(mod, ct).ConfigureAwait(false);
            if (!groups.IsSuccess || groups.Value is null)
                return new(null, null, null, $"Could not read the mod's options: {groups.Message ?? groups.Status.ToString()}");
            var contents = await engine.Mods.GetContentsAsync(mod, ct).ConfigureAwait(false);
            definitions[mod] = definition = new Definition(groups.Value, contents.Value?.DefaultSelections);
        }

        var (ok, settings, error) = await SettingsAsync(collection.Id, mod, ct).ConfigureAwait(false);
        if (!ok)
            return new(null, null, definition, error);

        var alwaysOn = (await priority.GetProtectionsAsync(ct).ConfigureAwait(false)).Any(p => p.Mod == mod && p.Kind == ProtectionKind.AlwaysOn);
        return new(ModOptions.Build(mod, collection, definition.Groups, settings, definition.Defaults, alwaysOn), settings, definition, null);
    }

    /// <summary>Only the read of the whole collection says whether another plugin's temporary settings are in effect.</summary>
    private async Task<(bool Ok, ModSettings? Settings, string? Error)> SettingsAsync(CollectionId collection, ModId mod, CancellationToken ct)
    {
        var all = await engine.Settings.GetAllAsync(collection, ignoreInheritance: false, ct).ConfigureAwait(false);
        return all.IsSuccess && all.Value is not null
            ? (true, all.Value.GetValueOrDefault(mod), null)
            : (false, null, $"Could not read the mod's settings: {all.Message ?? all.Status.ToString()}");
    }

    /// <summary>The collection your character uses right now; the library is refreshed first when it still shows another one.</summary>
    private Task<CollectionInfo?> CollectionAsync(CancellationToken ct) => library.CurrentCollectionAsync(ct);

    // ───────────── changing ─────────────

    /// <summary>
    /// The user picked something. Applies at once when there is nothing to ask, otherwise leaves the question in <see cref="Pending"/>.
    /// </summary>
    /// <param name="group">The group as it was shown; if the choice changed meanwhile, nothing is applied.</param>
    public Task ChangeAsync(ModId mod, OptionGroupView group, IReadOnlyList<string> choice, CancellationToken ct = default)
        => Exclusive(mod, async () =>
        {
            pending = null;
            var (preview, error) = await PreviewAsync(mod, group, choice, overrideProtection: false, ct).ConfigureAwait(false);
            if (preview is null)
                return error is null ? null : new(mod, false, error);
            if (preview.Decision.MustAsk)
            {
                pending = preview;
                return null;
            }

            return await ApplyAsync(preview, makeWin: false, ct).ConfigureAwait(false);
        });

    /// <summary>"Just switch" or "Switch and make it win".</summary>
    public Task ConfirmAsync(bool makeWin, CancellationToken ct = default)
    {
        if (pending is not { } preview)
            return Task.CompletedTask;
        return Exclusive(preview.Mod, async () =>
        {
            pending = null;
            return await ApplyAsync(preview, makeWin, ct).ConfigureAwait(false);
        });
    }

    /// <summary>Plans "make it win" again with protections ignored. The user sees the result before anything changes.</summary>
    public Task OverrideProtectionAsync(CancellationToken ct = default)
    {
        if (pending is not { } preview)
            return Task.CompletedTask;
        return Exclusive(preview.Mod, async () =>
        {
            pending = null;
            var (again, error) = await PreviewAsync(preview.Mod, preview.Group, preview.Choice, overrideProtection: true, ct).ConfigureAwait(false);
            if (again is null)
                return error is null ? null : new(preview.Mod, false, error);
            pending = again;
            return null;
        });
    }

    public void Cancel() => pending = null;

    /// <summary>Works out what a change would do. Null without an error when it is already the choice. Changes nothing.</summary>
    public async Task<(OptionPreview? Preview, string? Error)> PreviewAsync(ModId mod, OptionGroupView group, IReadOnlyList<string> choice,
        bool overrideProtection = false, CancellationToken ct = default)
    {
        var state = await ReadAsync(mod, fresh: true, ct).ConfigureAwait(false);
        if (state.View is not { Collection: { } collection } now)
            return (null, state.Error);
        if (now.Temporary)
            return (null, "Another plugin has put temporary settings on this mod, so a change here would not show. Nothing was changed.");
        if (now.Groups.FirstOrDefault(g => g.Name == group.Name) is not { } current || !current.Options.SequenceEqual(group.Options, StringComparer.Ordinal))
            return (null, "The mod's options changed in the meantime. Look again; nothing was changed.");
        if (!current.Editable)
            return (null, current.ReadOnlyReason);
        if (!ModOptions.Same(current.Current, group.Current))
            return (null, $"{group.Name} was changed to {ModOptions.Describe(current.Current)} in the meantime. Nothing was changed.");
        if (choice.Any(c => !current.Options.Contains(c, StringComparer.Ordinal)) || (current.Type == OptionGroupType.Single && choice.Count != 1))
            return (null, "That is not one of this group's choices.");
        if (ModOptions.Same(current.Current, choice))
            return (null, null);

        var decision = OptionDecider.ModOff;
        if (now.Enabled)
        {
            var (request, _) = await priority.PrepareAsync(mod, overrideProtection, ct).ConfigureAwait(false);
            decision = request is null ? OptionDecider.Unknown : OptionDecider.Decide(request, current.Name, choice, priority.Settings);
        }

        var name = library.Snapshot.Mods.FirstOrDefault(m => m.Id == mod)?.Name ?? mod.Directory;
        return (new OptionPreview(mod, name, collection, current, choice, state.Settings, decision, overrideProtection,
            Sign(collection, current, state.Settings, decision)), null);
    }

    private async Task<OptionReport> ApplyAsync(OptionPreview seen, bool makeWin, CancellationToken ct)
    {
        var mod = seen.Mod;
        var (preview, error) = await PreviewAsync(mod, seen.Group, seen.Choice, seen.OverrideProtection, ct).ConfigureAwait(false);
        if (preview is null || preview.Signature != seen.Signature)
            return new(mod, false, error ?? "Something changed since the preview, so nothing was changed. Try again.");
        if (makeWin && preview.Decision.MakeWin != MakeWin.Available)
            return new(mod, false, preview.Decision.Plan?.BlockReason ?? "This mod can't be made to win. Nothing was changed.");

        var (collection, group, choice) = (preview.Collection, preview.Group.Name, preview.Choice);
        var set = await engine.Settings.SetOptionsAsync(collection.Id, mod, group, choice, ct).ConfigureAwait(false);
        var (_, after, _) = await SettingsAsync(collection.Id, mod, ct).ConfigureAwait(false);
        var actual = after?.SelectedOptions.GetValueOrDefault(group);
        if (!set.IsSuccess)
            return new(mod, false, $"{engine.DisplayName} did not change {group}: {set.Message ?? set.Status.ToString()}. "
                                   + $"It is still {ModOptions.Describe(actual ?? preview.Group.Current)}.");

        // From here on the choice is saved, so undo must know about it even if a later step fails.
        var change = after is null
            ? null
            : new OptionChange(mod, preview.ModName, collection, group, preview.Group.Current, preview.Before is null or { Inherited: true }, after, null);
        last = change;

        var on = preview.Before?.Enabled ?? false;
        if (after is null || after.Temporary || !ModOptions.Same(actual, choice))
        {
            await priority.AfterChangeAsync(ct, redraw: on).ConfigureAwait(false);
            return new(mod, false, after?.Temporary == true
                ? $"The choice was saved, but another plugin's temporary settings are in effect. {group} is {ModOptions.Describe(actual)} for now."
                : $"{engine.DisplayName} reports {group} as {ModOptions.Describe(actual)}, not {ModOptions.Describe(choice)}.");
        }

        var text = $"{group}: {ModOptions.Describe(choice)}.";
        if (!makeWin || preview.Decision.Plan is not { } plan)
        {
            await priority.AfterChangeAsync(ct, redraw: on).ConfigureAwait(false);
            return new(mod, true, on ? text : $"{text} Applies when the mod is on.");
        }

        // The normal Smart Priority route: it plans again, records the change, checks the result and redraws.
        var win = await priority.ActivateAsync(plan, ct).ConfigureAwait(false);
        if (!win.Applied)
        {
            await priority.AfterChangeAsync(ct).ConfigureAwait(false);
            return new(mod, false, $"{text} The priority was not changed, so another mod may still show: {win.Summary}");
        }

        var (_, raised, _) = await SettingsAsync(collection.Id, mod, ct).ConfigureAwait(false);
        last = change! with { After = raised ?? after, Raise = win.Raise };
        var lost = win.Verification is { } v && v.PathsWon < v.PathsChecked ? $" {v.PathsChecked - v.PathsWon} of {v.PathsChecked} checked files still come from another mod." : "";
        return new(mod, lost.Length == 0, $"{text} Priority {plan.CurrentPriority} → {raised?.Priority ?? plan.NewPriority}.{lost}");
    }

    // ───────────── undo ─────────────

    /// <summary>Takes the last option change back, leaving alone whatever the user changed since.</summary>
    public Task UndoAsync(CancellationToken ct = default)
        => last is { } change ? Exclusive(change.Mod, () => UndoAsync(change, ct)) : Task.CompletedTask;

    private async Task<OptionReport?> UndoAsync(OptionChange change, CancellationToken ct)
    {
        var mod = change.Mod;
        if (await CollectionAsync(ct).ConfigureAwait(false) is not { } collection || collection.Id != change.Collection.Id)
            return new(mod, false, $"Your character uses another collection now. The change was made in '{change.Collection.Name}'.");
        var (ok, now, error) = await SettingsAsync(collection.Id, mod, ct).ConfigureAwait(false);
        if (!ok)
            return new(mod, false, error!);
        if (now?.Temporary == true)
            return new(mod, false, "Another plugin has put temporary settings on this mod. Nothing was changed; try again when they are gone.");

        var plan = OptionUndoPlanner.Plan(change, now);
        var inherit = plan.Inherit && engine.Capabilities.Supports(EngineCapability.SetModInheritance);
        var done = new List<string>();
        var problems = new List<string>();

        if (plan.LowerPriority)
        {
            var lowered = await priority.LowerAsync(change.Raise!, ct, finish: false).ConfigureAwait(false);
            if (lowered.Restored > 0)
                done.Add($"the priority is {change.Raise!.From} again");
            problems.AddRange(lowered.Errors.Concat(lowered.Skipped));
        }

        if (inherit)
        {
            var r = await engine.Settings.SetInheritAsync(collection.Id, mod, true, ct).ConfigureAwait(false);
            if (r.IsSuccess)
                done.Add("the mod has no settings of its own in this collection again");
            else
                problems.Add(r.Message ?? r.Status.ToString());
        }
        else if (plan.RestoreGroup || (plan.Inherit && change.Before is not null))
        {
            var r = await engine.Settings.SetOptionsAsync(collection.Id, mod, change.Group, change.Before!, ct).ConfigureAwait(false);
            if (r.IsSuccess)
                done.Add($"{change.Group} is {ModOptions.Describe(change.Before)} again");
            else
                problems.Add(r.Message ?? r.Status.ToString());
        }

        if (done.Count > 0)
            await priority.AfterChangeAsync(ct, redraw: now?.Enabled ?? false).ConfigureAwait(false);
        if (problems.Count == 0)
            last = null;

        var text = done.Count > 0 ? $"{change.ModName}: {string.Join("; ", done)}." : "Nothing was changed back.";
        if (plan.Skipped.Count > 0)
            text += $" Left alone because you changed it since: {string.Join("; ", plan.Skipped)}.";
        if (problems.Count > 0)
            text += $" Failed: {string.Join("; ", problems)}.";
        return new(mod, problems.Count == 0 && plan.Skipped.Count == 0, text);
    }

    // ───────────── helpers ─────────────

    /// <summary>One change at a time: further clicks are ignored while one runs.</summary>
    private async Task Exclusive(ModId mod, Func<Task<OptionReport?>> action)
    {
        if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
            return;
        try
        {
            report = null;
            report = await action().ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            report = new(mod, false, e.Message);
        }
        finally
        {
            MarkStale();
            Volatile.Write(ref busy, 0);
        }
    }

    private static string Sign(CollectionInfo collection, OptionGroupView group, ModSettings? before, OptionDecision decision)
    {
        var s = new StringBuilder();
        s.Append(collection.Id.Value).Append('|').AppendJoin('\u0001', group.Options).Append('|');
        if (before is not null)
        {
            s.Append(before.Enabled).Append(before.Priority).Append(before.Inherited).Append('|');
            foreach (var (name, chosen) in before.SelectedOptions.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                s.Append(name).Append('=').AppendJoin('\u0001', chosen.Order(StringComparer.Ordinal)).Append(';');
        }

        s.Append('|').Append(decision.Kind).Append(decision.MakeWin);
        if (decision.Plan is { } plan)
        {
            s.Append(plan.Outcome).Append(plan.NewPriority);
            foreach (var c in plan.Conflicts)
                s.Append('|').Append(c.Mod.Directory).Append(c.Priority).AppendJoin(',', c.Protections).Append(':').AppendJoin('\u0001', c.SharedPaths);
        }

        return s.ToString();
    }

    public void Dispose()
    {
        engine.Changed -= OnEngineChanged;
        engine.HealthChanged -= OnHealthChanged;
        library.Updated -= OnLibraryUpdated;
        priority.Changed -= MarkStale;
    }
}
