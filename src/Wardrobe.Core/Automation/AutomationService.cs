using Wardrobe.Contracts.Automation;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Imports;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Imports;
using Wardrobe.Core.Outfits;
using Wardrobe.Core.Profiles;
using System.Text.Json;

namespace Wardrobe.Core.Automation;

public enum AutomationReason
{
    JobChange,
    Login,
    Resume,
    ZoneReapply,
}

/// <summary>Last thing automation did or why it waits, for the Automation window.</summary>
public sealed record AutomationStatus(DateTimeOffset At, string Text, bool IsError);

/// <summary>A job change waiting to be handled. Only the newest one is kept.</summary>
public sealed record AutomationRequest(uint Job, AutomationReason Reason, long Seq, DateTimeOffset Since);

/// <summary>
/// Job-based outfit automation. On a job change (or login, or "Resume") it finds the enabled rule for the logged-in character's
/// profile and that job, waits until it is safe (logged in, not loading, not in a cutscene, not in combat when the rule says so,
/// Penumbra up, no other outfit being applied), and wears the outfit through <see cref="OutfitService"/> exactly like Wear This:
/// same plan, same Smart Priority, same undo. Outfits that would need the user's attention (missing mods, collection or body
/// warnings, a snapshot that switches mods off) are not applied; the reason is shown instead. Each request is tried once; a newer job
/// change replaces an older one that has not run yet. Nothing reacts to appearance changes, so Wardrobe and Glamourer cannot
/// overwrite each other in a loop. A manual Wear This stays until the next job change.
/// </summary>
public sealed class AutomationService : IDisposable
{
    public const string SettingsKey = "automation.settings";
    /// <summary>How long a request waits for Glamourer to come up after login before giving up on the look.</summary>
    public static readonly TimeSpan GlamourerGrace = TimeSpan.FromSeconds(30);

    private readonly IAutomationStore store;
    private readonly ISettingsStore settingsStore;
    private readonly OutfitService outfits;
    private readonly ProfileService profiles;
    private readonly IGameStateSource game;
    private readonly IJobCatalog jobs;
    private readonly IGlamourerBridge? glamourer;
    private readonly IGlamourerAutomationSource? glamourerAutomation;
    private readonly IUserNotifier? notifier;
    private readonly TimeProvider time;
    private readonly object gate = new();

    private volatile IReadOnlyList<AutomationRule> rules = [];
    private AutomationRequest? pending;
    private uint loginJob; // the job the login request is for, once the character is ready
    private long seq;
    private bool running;
    private uint lastJobSeen;
    private Task current = Task.CompletedTask;

    /// <summary>The background attempt that is running (for tests).</summary>
    internal Task Current
    {
        get
        {
            lock (gate)
                return current;
        }
    }

    public AutomationService(IAutomationStore store, ISettingsStore settingsStore, OutfitService outfits, ProfileService profiles, IGameStateSource game,
        IJobCatalog jobs, IGlamourerBridge? glamourer = null, IGlamourerAutomationSource? glamourerAutomation = null, IUserNotifier? notifier = null,
        TimeProvider? time = null)
    {
        this.store = store;
        this.settingsStore = settingsStore;
        this.outfits = outfits;
        this.profiles = profiles;
        this.game = game;
        this.jobs = jobs;
        this.glamourer = glamourer;
        this.glamourerAutomation = glamourerAutomation;
        this.notifier = notifier;
        this.time = time ?? TimeProvider.System;
        game.JobChanged += OnJobChanged;
        game.LoggedIn += OnLoggedIn;
        game.TerritoryChanged += OnTerritoryChanged;
        game.BlocksChanged += OnBlocksChanged;
        outfits.Undone += OnUndone;
        if (glamourer is not null)
            glamourer.AutomationReapplied += OnGlamourerAutomation;
    }

    public IReadOnlyList<AutomationRule> Rules => rules;
    public AutomationSettings Settings { get; private set; } = new();
    public AutomationStatus? Status { get; private set; }

    /// <summary>The outfit worn by hand since the last automated one (automation leaves it alone until the next job change).</summary>
    public long? ManualOutfitId { get; private set; }

    public long? LastAutomatedOutfitId { get; private set; }

    /// <summary>Glamourer's own automation changed the look after Wardrobe's automated outfit was put on.</summary>
    public bool GlamourerOverrode { get; private set; }

    /// <summary>What to put back for "restore the look from before automation": everything automation changed this session.</summary>
    public UndoRecord? Baseline { get; private set; }

    public bool HasPending
    {
        get
        {
            lock (gate)
                return pending is not null;
        }
    }

    public AutomationRequest? Pending
    {
        get
        {
            lock (gate)
                return pending;
        }
    }

    public event Action? Changed;

    public async Task LoadAsync(CancellationToken ct = default)
    {
        rules = await store.GetAllAsync(ct).ConfigureAwait(false);
        try
        {
            if (await settingsStore.GetAsync(SettingsKey, ct).ConfigureAwait(false) is { } json && JsonSerializer.Deserialize<AutomationSettings>(json) is { } s)
                Settings = s;
        }
        catch (JsonException)
        {
            // Unreadable settings: keep the defaults.
        }

        Changed?.Invoke();
    }

    public async Task SaveSettingsAsync(AutomationSettings settings, CancellationToken ct = default)
    {
        Settings = settings;
        await settingsStore.SetAsync(SettingsKey, JsonSerializer.Serialize(settings), ct).ConfigureAwait(false);
        if (!settings.Enabled || settings.Paused)
            lock (gate)
                pending = null;
        Changed?.Invoke();
    }

    // ───────────── Rules ─────────────

    public IReadOnlyList<AutomationRule> RulesFor(long outfitId) => rules.Where(r => r.OutfitId == outfitId).ToList();

    /// <summary>Enabled rules of the same profile (or the same "every character" scope) that already have one of the candidate's jobs.</summary>
    public IReadOnlyList<(uint Job, AutomationRule Rule)> Conflicts(AutomationRule candidate)
    {
        if (!candidate.Enabled)
            return [];
        var wanted = candidate.JobIds.ToHashSet();
        return rules.Where(r => r.Id != candidate.Id && r.Enabled && r.Trigger == candidate.Trigger && r.ProfileId == candidate.ProfileId)
            .SelectMany(r => r.JobIds.Where(wanted.Contains).Select(j => (j, r)))
            .OrderBy(x => x.j).ToList();
    }

    /// <summary>
    /// Saves a rule. If it shares jobs with another enabled rule of the same profile, nothing is saved unless <paramref name="replace"/>
    /// is set; then those jobs are taken off the other rules (a rule left without jobs is removed).
    /// </summary>
    public async Task<long> SaveRuleAsync(AutomationRule rule, bool replace, CancellationToken ct = default)
    {
        var conflicts = Conflicts(rule);
        if (conflicts.Count > 0 && !replace)
            throw new InvalidOperationException($"{string.Join(", ", conflicts.Select(c => JobName(c.Job)))} already {(conflicts.Count == 1 ? "has" : "have")} an outfit.");
        foreach (var other in conflicts.Select(c => c.Rule).DistinctBy(r => r.Id))
        {
            var left = other.JobIds.Except(rule.JobIds).ToList();
            if (left.Count == 0)
                await store.DeleteAsync(other.Id, ct).ConfigureAwait(false);
            else
                await store.SaveAsync(other with { JobIds = left }, ct).ConfigureAwait(false);
        }

        var id = await store.SaveAsync(rule with { JobIds = rule.JobIds.Distinct().Order().ToList() }, ct).ConfigureAwait(false);
        await LoadRulesAsync(ct).ConfigureAwait(false);
        return id;
    }

    public async Task RemoveRuleAsync(long id, CancellationToken ct = default)
    {
        await store.DeleteAsync(id, ct).ConfigureAwait(false);
        await LoadRulesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Takes one job off a rule (the rule is removed when it has no jobs left).</summary>
    public async Task RemoveJobAsync(long ruleId, uint job, CancellationToken ct = default)
    {
        if (rules.FirstOrDefault(r => r.Id == ruleId) is not { } rule)
            return;
        var left = rule.JobIds.Where(j => j != job).ToList();
        if (left.Count == 0)
            await store.DeleteAsync(ruleId, ct).ConfigureAwait(false);
        else
            await store.SaveAsync(rule with { JobIds = left }, ct).ConfigureAwait(false);
        await LoadRulesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Removes every rule of a deleted outfit (and stops using it as the default outfit).</summary>
    public async Task RemoveForOutfitAsync(long outfitId, CancellationToken ct = default)
    {
        foreach (var r in rules.Where(r => r.OutfitId == outfitId).ToList())
            await store.DeleteAsync(r.Id, ct).ConfigureAwait(false);
        if (Settings.DefaultOutfitId == outfitId)
            await SaveSettingsAsync(Settings with { DefaultOutfitId = null, Fallback = Settings.Fallback == AutomationFallback.DefaultOutfit ? AutomationFallback.KeepCurrent : Settings.Fallback }, ct)
                .ConfigureAwait(false);
        await LoadRulesAsync(ct).ConfigureAwait(false);
    }

    private async Task LoadRulesAsync(CancellationToken ct)
    {
        rules = await store.GetAllAsync(ct).ConfigureAwait(false);
        Changed?.Invoke();
    }

    /// <summary>The rule that fires for a job: the profile's own enabled rule, otherwise a rule shared by every character.</summary>
    public AutomationRule? RuleFor(uint job, long? profileId)
    {
        var candidates = rules.Where(r => r.Enabled && r.Trigger == AutomationTrigger.Job && r.JobIds.Contains(job)).ToList();
        return (profileId is null ? null : candidates.Where(r => r.ProfileId == profileId).OrderByDescending(r => r.Priority).ThenBy(r => r.Id).FirstOrDefault())
               ?? candidates.Where(r => r.ProfileId is null).OrderByDescending(r => r.Priority).ThenBy(r => r.Id).FirstOrDefault();
    }

    public string JobName(uint job) => jobs.Jobs.FirstOrDefault(j => j.Id == job)?.Name is { Length: > 0 } n ? Capitalise(n) : $"job {job}";

    private static string Capitalise(string s) => string.Join(' ', s.Split(' ').Select(w => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w[1..]));

    // ───────────── Glamourer overlap ─────────────

    /// <summary>
    /// Enabled Glamourer automation sets for the logged-in character that also have designs for some of <paramref name="jobIds"/>.
    /// Read from Glamourer's own file; Wardrobe never changes Glamourer's automation.
    /// </summary>
    public IReadOnlyList<string> GlamourerOverlap(IEnumerable<uint> jobIds)
    {
        if (glamourerAutomation is null)
            return [];
        IReadOnlyList<GlamourerAutomationSet> sets;
        try
        {
            sets = glamourerAutomation.Read();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }

        var wanted = jobIds.ToHashSet();
        var me = game.Character;
        var list = new List<string>();
        foreach (var s in sets.Where(s => s.Enabled))
        {
            // Sets for another character are not a concern; sets whose owner cannot be told are reported to be safe.
            if (me is { } c && s.PlayerName is { } pn && (!string.Equals(pn, c.Name, StringComparison.OrdinalIgnoreCase) || (s.WorldId is { } w && w != c.WorldId)))
                continue;
            var covered = s.JobGroups.SelectMany(jobs.JobsInCategory).Where(wanted.Contains).Distinct().ToList();
            if (covered.Count > 0)
                list.Add($"Glamourer automation set \"{s.Name}\" also has designs for {Jobs.Describe(covered, jobs.Jobs)}. It may change your look after Wardrobe "
                         + "(for example on zone changes); you can turn that set off in Glamourer if Wardrobe should decide.");
        }

        return list;
    }

    private void OnGlamourerAutomation()
    {
        if (LastAutomatedOutfitId is null || ManualOutfitId is not null || GlamourerOverrode)
            return;
        GlamourerOverrode = true;
        Say("Glamourer's own automation changed your look after Wardrobe's automated outfit. Wardrobe will not fight it; "
            + "turn the overlapping Glamourer automation set off if Wardrobe should decide.", true);
    }

    // ───────────── Triggers ─────────────

    private volatile bool profileDue;
    private UndoRecord? noted; // the last record that went into the baseline

    private void OnBlocksChanged()
    {
        FollowCharacter();
        Poll();
    }

    /// <summary>After logging in: picks the character's own profile as soon as the game knows the character, also with automation off.</summary>
    private void FollowCharacter()
    {
        if (!profileDue || (game.Blocks & GameBlock.NotLoggedIn) != 0)
            return;
        profileDue = false;
        _ = Task.Run(() => profiles.ReloadAsync());
    }

    /// <summary>The only thing automation changed was undone by hand: there is nothing left to put back later.</summary>
    private void OnUndone(UndoRecord undone)
    {
        if (Baseline?.Id == undone.Id)
            Baseline = null;
    }

    /// <summary>
    /// The user wore an outfit by hand: automation leaves it alone until the next job change. A request that was already waiting when they
    /// started (<paramref name="since"/>) is dropped; a job change after that still counts.
    /// </summary>
    public void NoteManualWear(long outfitId, DateTimeOffset? since = null)
    {
        ManualOutfitId = outfitId;
        lock (gate)
            if (pending is { } p && (since is null || p.Since <= since))
                pending = null;
        if (Baseline is { } b && outfits.LastApply is { } record && record.Id != noted?.Id)
        {
            Baseline = UndoRecords.Merge(b, record);
            noted = record;
        }

        Changed?.Invoke();
    }

    /// <summary>"Resume automation": forget the manual outfit and wear the current job's outfit now.</summary>
    public void Resume()
    {
        ManualOutfitId = null;
        Request(game.CurrentJob, AutomationReason.Resume, force: true);
    }

    private void OnJobChanged(uint job)
    {
        if (job == 0 || job == lastJobSeen)
            return; // the same change reported twice
        lastJobSeen = job;
        ManualOutfitId = null; // a manual outfit lasts until the next job change
        lock (gate)
            if (pending is { Reason: AutomationReason.Login, Job: 0 } && (loginJob == 0 || loginJob == job))
                return; // the game reports the job while logging in: that is the login, handled by the login request
        Request(job, AutomationReason.JobChange);
    }

    private void OnLoggedIn()
    {
        lastJobSeen = 0;
        ManualOutfitId = null;
        LastAutomatedOutfitId = null;
        GlamourerOverrode = false;
        Baseline = null;
        profileDue = true;
        FollowCharacter();
        Request(0, AutomationReason.Login); // the job is read once the character is ready
    }

    private void OnTerritoryChanged()
    {
        // Rules that do not respect manual outfits put the job's outfit back after a zone change.
        if (ManualOutfitId is not null && RuleFor(game.CurrentJob, profiles.Active?.Id) is { RespectManual: false })
            Request(game.CurrentJob, AutomationReason.ZoneReapply);
        else
            Poll();
    }

    private void Request(uint job, AutomationReason reason, bool force = false)
    {
        if (!Settings.Enabled || (Settings.Paused && !force))
        {
            Say(Settings.Enabled ? "Automation is paused." : "Automation is off.", false);
            return;
        }

        lock (gate)
        {
            loginJob = 0;
            pending = new AutomationRequest(job, reason, ++seq, time.GetUtcNow());
        }

        Poll();
    }

    /// <summary>Tries the waiting request. Called on every relevant state change and about once a second while one waits.</summary>
    public void Poll()
    {
        lock (gate)
        {
            if (running || pending is null)
                return;
            running = true;
        }

        var run = Task.Run(RunAsync);
        lock (gate)
            current = run;
    }

    private enum Step
    {
        Done,
        Wait,
    }

    private async Task RunAsync()
    {
        try
        {
            while (true)
            {
                AutomationRequest? p;
                lock (gate)
                    p = pending;
                if (p is null)
                    return;

                Step step;
                try
                {
                    step = await TryAsync(p).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    Say($"Automation could not apply an outfit: {e.Message}", true);
                    step = Step.Done;
                }

                lock (gate)
                {
                    if (step == Step.Wait && ReferenceEquals(pending, p))
                        return; // try again on the next state change or poll
                    if (ReferenceEquals(pending, p))
                        pending = null;
                }
            }
        }
        finally
        {
            lock (gate)
                running = false;
            Changed?.Invoke();
        }
    }

    private bool Superseded(AutomationRequest p)
    {
        lock (gate)
            return !ReferenceEquals(pending, p);
    }

    private async Task<Step> TryAsync(AutomationRequest p)
    {
        const GameBlock unsafeStates = GameBlock.NotLoggedIn | GameBlock.Loading | GameBlock.BetweenAreas | GameBlock.Cutscene;
        var blocks = game.Blocks;
        if ((blocks & unsafeStates) != 0)
            return Wait(p, "Waiting until your character is ready (loading, zoning or a cutscene).");
        var job = p.Job == 0 ? game.CurrentJob : p.Job;
        if (job == 0)
            return Wait(p, "Waiting until your character is ready.");
        if (p.Job == 0)
            lock (gate)
                if (loginJob == 0 && ReferenceEquals(pending, p))
                    loginJob = job; // another job from now on is a change, not the login
        if (p.Job != 0 && p.Job != game.CurrentJob)
            return Step.Done; // the job changed again; that change has its own request
        if (!outfits.CanApply)
            return Wait(p, "Waiting for Penumbra.");
        if (outfits.IsBusy)
            return Wait(p, "Waiting for another outfit to finish.");

        if (p.Reason == AutomationReason.Login || profiles.Character is null)
            await profiles.ReloadAsync().ConfigureAwait(false);
        var rule = RuleFor(job, profiles.Active?.Id);
        if (rule is null)
            return await FallbackAsync(p, job).ConfigureAwait(false);
        if (p.Reason == AutomationReason.Login && !rule.ApplyOnLogin)
        {
            Say($"Logged in on {JobName(job)}: its outfit is not applied on login (rule setting).", false);
            return Step.Done;
        }

        if (rule.DeferInCombat && (blocks & GameBlock.Combat) != 0)
            return Wait(p, $"{JobName(job)}: waiting for combat to end.");
        if (await FindOutfitAsync(rule.OutfitId).ConfigureAwait(false) is not { } outfit)
        {
            Say($"{JobName(job)}: its outfit no longer exists. Edit the rule in the Automation window.", true);
            return Step.Done;
        }

        return await WearAsync(p, outfit, JobName(job)).ConfigureAwait(false);
    }

    /// <summary>
    /// The outfit from Wardrobe's list, reading the list again when it is not there: the list may not have been read yet (it used to be
    /// read only when the Outfits tab was first opened, so automation on login found no outfits at all).
    /// </summary>
    private async Task<Outfit?> FindOutfitAsync(long id)
    {
        if (outfits.Outfits.FirstOrDefault(o => o.Id == id) is { } found)
            return found;
        await outfits.ReloadAsync().ConfigureAwait(false);
        return outfits.Outfits.FirstOrDefault(o => o.Id == id);
    }

    private async Task<Step> FallbackAsync(AutomationRequest p, uint job)
    {
        if (p.Reason is AutomationReason.Login or AutomationReason.ZoneReapply)
            return Step.Done;
        var fallbackOutfit = Settings is { Fallback: AutomationFallback.DefaultOutfit, DefaultOutfitId: { } id } ? await FindOutfitAsync(id).ConfigureAwait(false) : null;
        switch (Settings.Fallback)
        {
            case AutomationFallback.DefaultOutfit when fallbackOutfit is { } outfit:
                if ((game.Blocks & GameBlock.Combat) != 0)
                    return Wait(p, $"{JobName(job)}: waiting for combat to end to wear the default outfit.");
                return await WearAsync(p, outfit, $"{JobName(job)} (default outfit)").ConfigureAwait(false);
            case AutomationFallback.RestoreBefore when Baseline is { } baseline:
                if ((game.Blocks & GameBlock.Combat) != 0)
                    return Wait(p, $"{JobName(job)}: waiting for combat to end to restore your earlier look.");
                var r = await outfits.RestoreAsync(baseline).ConfigureAwait(false);
                Baseline = r.LookFailed ? baseline.LookOnly() : null; // the look can still come back at the next job without an outfit
                LastAutomatedOutfitId = null;
                Say(r.Problems.Count == 0
                    ? $"{JobName(job)} has no outfit: restored the look from before automation."
                    : $"{JobName(job)}: restoring the earlier look had problems: {string.Join("; ", r.Problems)}", r.Problems.Count > 0);
                return Step.Done;
            default:
                Say($"{JobName(job)} has no outfit assigned: your look was left as it is.", false);
                return Step.Done;
        }
    }

    private async Task<Step> WearAsync(AutomationRequest p, Outfit outfit, string what)
    {
        var plan = await outfits.PlanAsync(outfit).ConfigureAwait(false);
        if (await outfits.FullyAppliedAsync(plan).ConfigureAwait(false))
        {
            LastAutomatedOutfitId = outfit.Id;
            Say($"{what}: already wearing \"{outfit.Name}\".", false);
            return Step.Done;
        }

        if ((plan.AppliesLook || plan.AppliesDesign) && glamourer is not { IsAvailable: true })
        {
            if (glamourer is not null)
                await glamourer.RefreshAsync().ConfigureAwait(false);
            if (glamourer is not { IsAvailable: true } && time.GetUtcNow() - p.Since < GlamourerGrace)
                return Wait(p, $"{what}: waiting for Glamourer.");
        }

        var attention = outfits.AttentionFor(plan);
        if (attention.Count > 0)
        {
            Say($"{what}: \"{outfit.Name}\" was not applied automatically because it needs your attention first: {string.Join(" ", attention)} "
                + "Use Wear This on its card to see the changes.", true);
            return Step.Done;
        }

        if (Superseded(p))
            return Step.Done;

        var outcome = await outfits.ApplyAsync(plan, new HashSet<ModId>()).ConfigureAwait(false);
        if (outcome.Busy)
            return Wait(p, $"{what}: nothing could be changed just now; trying again in a moment.");
        if (outcome.RolledBack)
        {
            Say($"{what}: \"{outfit.Name}\" could not be worn: {string.Join("; ", outcome.Problems)}", true);
            return Step.Done;
        }

        if (outfits.LastApply is { } record)
        {
            Baseline = Baseline is null ? record : UndoRecords.Merge(Baseline, record);
            noted = record;
        }

        LastAutomatedOutfitId = outfit.Id;
        ManualOutfitId = null;
        GlamourerOverrode = false;

        var verified = (await outfits.AppliedAsync([outfit]).ConfigureAwait(false)).Contains(outfit.Id);
        if (outcome.Problems.Count > 0)
            Say($"{what}: wore \"{outfit.Name}\" with problems: {string.Join("; ", outcome.Problems)}", true);
        else
            Say(verified ? $"{what}: now wearing \"{outfit.Name}\"." : $"{what}: applied \"{outfit.Name}\" (could not confirm every part yet).", false);
        return Step.Done;
    }

    private Step Wait(AutomationRequest p, string why)
    {
        if (Status?.Text != why)
            Say(why, false, notify: false);
        return Step.Wait;
    }

    private void Say(string text, bool error, bool notify = true)
    {
        Status = new AutomationStatus(time.GetUtcNow(), text, error);
        if (notify && error)
            notifier?.Notify("Wardrobe automation", text, NoticeKind.Warning);
        Changed?.Invoke();
    }

    public void Dispose()
    {
        game.JobChanged -= OnJobChanged;
        game.LoggedIn -= OnLoggedIn;
        game.TerritoryChanged -= OnTerritoryChanged;
        game.BlocksChanged -= OnBlocksChanged;
        outfits.Undone -= OnUndone;
        if (glamourer is not null)
            glamourer.AutomationReapplied -= OnGlamourerAutomation;
    }
}
