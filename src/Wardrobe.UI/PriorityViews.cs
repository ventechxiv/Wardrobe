using System.Numerics;
using Dalamud.Bindings.ImGui;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.GameData;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Profiles;
using Wardrobe.Contracts.Priority;
using Wardrobe.Core.Imports;
using Wardrobe.Core.Library;
using Wardrobe.Core.Options;
using Wardrobe.Core.Outfits;
using Wardrobe.Core.Priority;

namespace Wardrobe.UI;

/// <summary>
/// Smart Priority in the UI: turning a mod on plans first; straightforward plans apply at once, anything with side effects,
/// protections or "cannot win" opens a confirmation. Also the inspector section and the Priority tab (history, undo, settings).
/// </summary>
public sealed class SmartPriorityUi
{
    private const string ConfirmPopup = "Enable mod###wardrobeSmartPriority";
    private const string NormalizePopup = "Normalise priorities###wardrobeNormalize";

    private static readonly Vector4 Good = new(0.45f, 0.85f, 0.45f, 1f);
    private static readonly Vector4 Warn = new(1f, 0.75f, 0.3f, 1f);
    private static readonly Vector4 Bad = new(1f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);

    private readonly SmartPriorityService service;
    private readonly ModLibraryService library;
    private readonly IUserNotifier notifier;
    private readonly WearService wear;
    private readonly ProfileService profiles;
    private readonly CategoryIndex categories;

    private ModId? wearFor;
    private IReadOnlyList<WearItem> wearItems = [];
    private Task? dressing;
    private Task? enabling;
    private ModId? wearPickFor;
    private int wearPick;
    private (ModId? Mod, object? Affected, object? Rings, IReadOnlyList<WearItem> Items) wearList = (null, null, null, []);

    private Task<PlanResult>? enablePlanning;
    private int lastPopupFrame = -1;
    private PriorityPlan? confirm;
    private Task<ActivationResult>? applying;

    private ModId? previewFor;
    private Task<PlanResult>? preview;

    private Task<IReadOnlyList<ModTransaction>>? history;
    private Task<IReadOnlyList<ModProtection>>? protections;
    private Task<(IReadOnlyList<NormalizationStep> Steps, string? Problem)>? normalizePlan;
    private bool normalizeOpen;
    private Task<UndoResult>? running;
    private string? message;

    private readonly PenumbraLinks? penumbra;
    private readonly ModOptionsService? options;
    private readonly AlwaysWorn? alwaysWorn;

    public SmartPriorityUi(SmartPriorityService service, ModLibraryService library, IUserNotifier notifier, WearService wear,
        ProfileService profiles, CategoryIndex categories, PenumbraLinks? penumbra = null, ModOptionsService? options = null, AlwaysWorn? alwaysWorn = null)
    {
        this.alwaysWorn = alwaysWorn;
        this.options = options;
        this.penumbra = penumbra;
        this.service = service;
        this.library = library;
        this.notifier = notifier;
        this.wear = wear;
        this.profiles = profiles;
        this.categories = categories;
        service.Changed += () =>
        {
            history = null;
            protections = null;
            preview = null;
        };
    }

    public bool IsBusy => enablePlanning is { IsCompleted: false } || applying is { IsCompleted: false } || running is { IsCompleted: false }
                          || dressing is { IsCompleted: false } || enabling is { IsCompleted: false } || options?.IsBusy == true;

    /// <summary>The user switched a mod on or off. Turning on goes through Smart Priority when it is enabled.</summary>
    public void Toggle(ModId mod, bool enabled, Action<string?> reportError)
    {
        if (!enabled || !service.Settings.Enabled)
        {
            _ = library.SetEnabledAsync(mod, enabled).ContinueWith(t =>
                reportError(t.IsFaulted ? t.Exception?.GetBaseException().Message : t.Result.IsSuccess ? null : t.Result.Message ?? t.Result.Status.ToString()),
                TaskScheduler.Default);
            return;
        }

        if (IsBusy)
            return;
        wearFor = null;
        enablePlanning = service.PlanAsync(mod);
    }

    /// <summary>Make a mod win its conflicts (it is turned on if needed), with the usual Smart Priority preview.</summary>
    public void MakeWin(ModId mod)
    {
        if (IsBusy)
            return;
        wearFor = null;
        enablePlanning = service.PlanAsync(mod);
    }

    /// <summary>
    /// "Wear this" and "Wear all": turn the mod on through Smart Priority (same checks and confirmation as a toggle), then put the given
    /// items on your character through Glamourer. Your Glamourer look is saved first for "Undo wear".
    /// </summary>
    /// <returns>False when nothing was started because another change is still running.</returns>
    public bool Wear(ModId mod, params IReadOnlyList<WearItem> items)
    {
        if (IsBusy)
            return false;
        wearFor = mod;
        wearItems = items;
        enablePlanning = service.PlanAsync(mod);
        return true;
    }

    private void Dress(ModId mod, PriorityRaise? raise = null)
    {
        var items = wearItems;
        wearFor = null;
        wearItems = [];
        if (items.Count == 0)
        {
            Notify("Mod is on", "Wardrobe does not know which gear item this mod replaces, so your outfit was not changed. Put the item on in Glamourer.",
                NoticeKind.Info);
            return;
        }

        Run(() => wear.WearAsync(mod, items, raise: raise));
    }

    /// <summary>Runs one wear action in the background and shows its one message.</summary>
    private void Run(Func<Task<WearReport>> action)
        => dressing = Task.Run(async () =>
        {
            try
            {
                var r = await action().ConfigureAwait(false);
                Notify(r.Title, r.Text, r.Ok ? NoticeKind.Success : NoticeKind.Warning);
            }
            catch (Exception e)
            {
                Notify("Not changed", e.Message, NoticeKind.Error);
            }
        });

    /// <summary>Call once per frame from the main window (outside any child) so popups share one ID scope.</summary>
    public void DrawPopups()
    {
        // Several windows call this (main window, Change item); only the first one drawn in a frame handles it.
        var frame = ImGui.GetFrameCount();
        if (frame == lastPopupFrame)
            return;
        lastPopupFrame = frame;

        if (enablePlanning is { IsCompleted: true } p)
        {
            enablePlanning = null;
            if (p.IsFaulted || p.Result.Plan is null)
                Notify("Could not enable", p.Exception?.GetBaseException().Message ?? p.Result.Error ?? "Unknown error.", NoticeKind.Error);
            else if (wearFor == p.Result.Plan.Mod && p.Result.Plan is { CurrentlyEnabled: true, ChangesPriority: false } already
                     && already.Outcome is not (PlanOutcome.Blocked or PlanOutcome.CannotWin))
                Dress(already.Mod); // already on and already winning: only the glamour changes
            else if (NeedsConfirmation(p.Result.Plan))
                confirm = p.Result.Plan;
            else
                Apply(p.Result.Plan);
        }

        if (applying is { IsCompleted: true } a)
        {
            applying = null;
            if (a.IsFaulted)
                Notify("Enable failed", a.Exception?.GetBaseException().Message ?? "Unknown error.", NoticeKind.Error);
            else if (a.Result.Applied && wearFor is { } w && a.Result.Plan?.Mod == w)
            {
                Notify("Mod enabled", a.Result.Summary, NoticeKind.Success);
                Dress(w, a.Result.Raise);
            }
            else
                Notify(a.Result.Applied ? "Mod enabled" : "Not changed", a.Result.Summary,
                    !a.Result.Applied ? NoticeKind.Warning
                    : a.Result.Verification is { } v && (!v.SettingsConfirmed || v.PathsWon < v.PathsChecked) ? NoticeKind.Warning
                    : NoticeKind.Success);
        }

        if (running is { IsCompleted: true } r)
        {
            running = null;
            message = r.IsFaulted ? r.Exception?.GetBaseException().Message : ReferenceEquals(r.Result, Quiet) ? null : r.Result.Summary;
        }

        DrawConfirm();
        DrawNormalize();
    }

    private static bool NeedsConfirmation(PriorityPlan plan)
        => plan.Outcome is PlanOutcome.Blocked or PlanOutcome.CannotWin || plan.RequiresConfirmation;

    private void Apply(PriorityPlan plan) => applying = service.ActivateAsync(plan);

    private void Notify(string title, string text, NoticeKind kind)
    {
        message = text;
        notifier.Notify(title, text, kind);
    }

    private void DrawConfirm()
    {
        if (confirm is not null && !ImGui.IsPopupOpen(ConfirmPopup))
            ImGui.OpenPopup(ConfirmPopup);
        if (!ImGui.BeginPopupModal(ConfirmPopup, ImGuiWindowFlags.AlwaysAutoResize))
            return;

        if (confirm is not { } plan)
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        ImGui.TextUnformatted($"Enable \"{plan.ModName}\" in {plan.CollectionName}?");
        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 36);
        if (profiles.FitOf(plan.Mod) is { Fit: BodyFit.OtherBody } fit)
            ImGui.TextColored(Warn, fit.Describe());
        DrawPlan(plan, compact: false);
        ImGui.PopTextWrapPos();
        ImGui.Separator();

        switch (plan.Outcome)
        {
            case PlanOutcome.Blocked:
                if (ImGui.Button("Override protection and continue"))
                {
                    ImGui.CloseCurrentPopup();
                    confirm = null;
                    enablePlanning = service.PlanAsync(plan.Mod, allowProtectedOverride: true);
                }

                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Plans again with the protection ignored. You will see the result before anything changes.");
                ImGui.SameLine();
                if (ImGui.Button("Enable without changing priority"))
                    EnableOnly(plan.Mod);
                break;
            case PlanOutcome.CannotWin:
                if (ImGui.Button("Enable without changing priority"))
                    EnableOnly(plan.Mod);
                break;
            default:
                if (ImGui.Button(plan.ChangesPriority ? $"Enable and set priority {plan.NewPriority}" : "Enable"))
                {
                    Apply(plan);
                    confirm = null;
                    ImGui.CloseCurrentPopup();
                }

                ImGui.SameLine();
                if (ImGui.Button("Enable without changing priority"))
                    EnableOnly(plan.Mod);
                break;
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            confirm = null;
            wearFor = null;
            wearItems = [];
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    private void EnableOnly(ModId mod)
    {
        confirm = null;
        ImGui.CloseCurrentPopup();
        var dress = wearFor == mod;
        enabling = library.SetEnabledAsync(mod, true).ContinueWith(t =>
        {
            var ok = t.IsCompletedSuccessfully && t.Result.IsSuccess;
            Notify(ok ? "Mod enabled" : "Mod not enabled", ok ? "Enabled without changing priorities. Conflicting mods with a higher priority still win."
                    : (t.IsCompletedSuccessfully ? t.Result.Message : t.Exception?.GetBaseException().Message) ?? "Could not enable the mod.",
                ok ? NoticeKind.Info : NoticeKind.Error);
            if (ok && dress)
                Dress(mod);
        }, TaskScheduler.Default);
    }

    /// <summary>Plan explanation shared by the confirmation and the inspector preview.</summary>
    private void DrawPlan(PriorityPlan plan, bool compact)
    {
        var (text, colour) = plan.Outcome switch
        {
            PlanOutcome.NoConflicts => ("No enabled mod changes the same files.", Good),
            PlanOutcome.AlreadyWins => ($"Already wins at priority {plan.CurrentPriority}.", Good),
            PlanOutcome.RaisePriority => ($"Needs priority {plan.NewPriority} (now {plan.CurrentPriority}) to win.", Warn),
            PlanOutcome.Blocked => ($"Blocked: {plan.BlockReason}", Bad),
            PlanOutcome.CannotWin => (plan.BlockReason ?? "Cannot win.", Bad),
            _ => (plan.Outcome.ToString(), Dim),
        };
        ImGui.TextColored(colour, text);

        if (plan.Conflicts.Count > 0)
        {
            ImGui.TextUnformatted($"Shares files with {plan.Conflicts.Count} enabled mod(s):");
            foreach (var c in plan.Conflicts.Take(compact ? 6 : 15))
            {
                var who = c.OtherWinsNow switch { true => "wins now", false => "loses now", null => "same priority" };
                ImGui.TextColored(c.Protections.Count > 0 ? Bad : Dim,
                    $"  {c.Name} — priority {c.Priority} ({who}), {c.SharedPaths.Count} of its {c.OtherActivePaths} file(s), {Kind(c.Kind)}"
                    + (c.Protections.Count > 0 ? $" [{string.Join(", ", c.Protections)}]" : ""));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(string.Join("\n", c.SharedPaths.Take(20)) + (c.SharedPaths.Count > 20 ? $"\n… +{c.SharedPaths.Count - 20}" : ""));
                if (penumbra is not null)
                {
                    ImGui.SameLine();
                    penumbra.Button(c.Mod, c.Name, small: true, id: $"prio_{c.Mod.Directory}");
                }
            }

            if (plan.Conflicts.Count > (compact ? 6 : 15))
                ImGui.TextColored(Dim, $"  … and {plan.Conflicts.Count - (compact ? 6 : 15)} more");
        }

        foreach (var s in plan.SideEffects)
            ImGui.TextColored(Warn, "• " + s);
        if (!compact)
            foreach (var n in plan.Notes)
                ImGui.TextColored(Dim, "• " + n);
        if (plan.PotentialConflicts.Count > 0)
            ImGui.TextColored(Dim, $"Other options of this mod would also conflict with: {string.Join(", ", plan.PotentialConflicts.Take(5).Select(p => p.Name))}"
                + (plan.PotentialConflicts.Count > 5 ? " …" : ""));
    }

    private static string Kind(ConflictKind k) => k switch
    {
        ConflictKind.MutuallyExclusive => "identical files",
        ConflictKind.Direct => "fully covered",
        _ => "partly",
    };

    // ───────────── inspector ─────────────

    /// <summary>"Wear" tab: put the mod's items on and take them off again.</summary>
    public void DrawWearSection(ModRow row) => DrawWear(row);

    /// <summary>"Details" tab: priority, conflicts, Always on and protection.</summary>
    public void DrawPrioritySection(ModRow row)
    {
        ImGui.TextUnformatted($"Priority {row.Priority}{(row.Inherited ? " (inherited)" : "")}{(row.HasSettings ? "" : " (not configured)")}");
        ImGui.SameLine();
        if (ImGui.SmallButton("Check conflicts"))
        {
            previewFor = row.Id;
            this.preview = service.PlanAsync(row.Id);
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Shows which enabled mods change the same files and what Smart Priority would do. Changes nothing.");

        if (previewFor == row.Id && this.preview is { } preview) // one copy: a change clears the field from another thread
        {
            if (!preview.IsCompleted)
                ImGui.TextColored(Dim, "Checking…");
            else if (preview.IsFaulted || preview.Result.Plan is null)
                ImGui.TextColored(Bad, preview.Exception?.GetBaseException().Message ?? preview.Result.Error ?? "Failed.");
            else
            {
                ImGui.PushTextWrapPos(0);
                DrawPlan(preview.Result.Plan, compact: true);
                ImGui.PopTextWrapPos();
            }
        }

        var protections = this.protections ??= service.GetProtectionsAsync();
        var mine = protections is { IsCompletedSuccessfully: true } t ? t.Result.Where(p => p.Mod == row.Id).Select(p => p.Kind).ToHashSet() : null;
        if (mine is not null)
        {
            var always = mine.Contains(ProtectionKind.AlwaysOn);
            if (ImGui.Checkbox(Label(ProtectionKind.AlwaysOn), ref always))
                running = Wrap(service.SetProtectionAsync(row.Id, ProtectionKind.AlwaysOn, always));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(Help(ProtectionKind.AlwaysOn));
            if (always && !row.Enabled)
                ImGui.TextColored(Warn, "This mod is off now. Turn it on yourself once; outfits then leave it on.");
        }

        if (ImGui.TreeNode("Protection"))
        {
            if (mine is null)
                ImGui.TextColored(Dim, "Loading…");
            else
                foreach (var kind in Enum.GetValues<ProtectionKind>().Where(k => k != ProtectionKind.AlwaysOn))
                {
                    var on = mine.Contains(kind);
                    if (ImGui.Checkbox(Label(kind), ref on))
                        running = Wrap(service.SetProtectionAsync(row.Id, kind, on));
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(Help(kind));
                }

            if (ImGui.SmallButton("Restore original priority"))
                running = service.RestoreOriginalAsync(row.Id);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Puts back the priority this mod had before Wardrobe first changed it here. Skipped if you changed it yourself since.");
            if (message is not null)
                ImGui.TextColored(Dim, message);
            ImGui.TreePop();
        }
        else if (mine?.Where(k => k != ProtectionKind.AlwaysOn).ToList() is { Count: > 0 } marks)
        {
            ImGui.SameLine();
            ImGui.TextColored(Warn, string.Join(", ", marks.Select(Label)));
        }
    }

    /// <summary>Gear items this mod replaces that Glamourer can put on, from the affected-items analysis.</summary>
    private IReadOnlyList<WearItem> WearItems(ModId mod)
    {
        // Both lists are replaced as a whole when the library is analysed again, so comparing references is enough.
        var affected = categories.AffectedFor(mod);
        var rings = categories.RingModelsFor(mod);
        if (wearList.Mod != mod || !ReferenceEquals(wearList.Affected, affected) || !ReferenceEquals(wearList.Rings, rings))
            wearList = (mod, affected, rings, WearPlanner.Items(affected, rings));
        return wearList.Items;
    }

    private void DrawWear(ModRow row)
    {
        if (profiles.Active is { } profile)
        {
            var fit = profiles.FitOf(row.Id);
            if (fit.Fit != BodyFit.Unknown)
                ImGui.TextColored(fit.Fit == BodyFit.Fits ? Good : Warn, $"{profile.Name}: {fit.Describe()}");
        }

        var items = WearItems(row.Id);
        if (wearPickFor != row.Id)
        {
            // Start on the item that is always worn, or its tick would seem to be gone. The items may still be loading.
            wearPick = Math.Max(0, items.ToList().FindIndex(i => alwaysWorn?.Has(row.Id, i) == true));
            if (items.Count > 0)
                wearPickFor = row.Id;
        }

        var busy = IsBusy; // read once: clicking starts work and flips it mid-frame
        var picked = items.Count > 0 ? items[Math.Clamp(wearPick, 0, items.Count - 1)] : null;
        if (WearButton("Wear this", busy, items.Count == 0
                ? "Turns the mod on and makes it win its conflicts (Smart Priority). Wardrobe does not know a gear item for it, so your outfit is not changed."
                : "Turns the mod on (Smart Priority), then puts the chosen item on your character with Glamourer, keeping that slot's dyes. "
                  + "Your previous look is saved for Undo wear."))
            Wear(row.Id, picked is null ? [] : [picked]);

        if (items.Count > 1)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(Math.Max(120, ImGui.GetContentRegionAvail().X));
            var labels = items.Select(i => $"{i.Name} ({WearPlanner.Label(i.Slot)})").ToArray();
            ImGui.Combo("##wearitem", ref wearPick, labels, labels.Length);
        }
        else if (items.Count == 1)
        {
            ImGui.SameLine();
            ImGui.TextColored(Dim, items[0].Name);
        }

        if (picked is not null)
            DrawAlwaysWear(row, picked, busy);

        var first = true;
        if (WearPlanner.CanWearAll(items))
        {
            var all = WearPlanner.PickAll(items, picked);
            if (WearButton("Wear all", busy, "Turns the mod on (Smart Priority), then puts these on with Glamourer, keeping each slot's dyes:\n"
                    + string.Join("\n", all.Select(i => $"  {WearPlanner.Label(i.Slot)}: {i.Name}"))
                    + "\n\nThe item chosen above is used for its slot. Undo wear puts your previous look back."))
                Wear(row.Id, all);
            first = false;
        }

        var on = wear.ItemsOn(row.Id);
        if (items.Count > 0 || on.Count > 0)
        {
            if (!first)
                Flow("Remove all");
            if (WearButton("Remove all", busy || on.Count == 0, on.Count == 0
                    ? "Nothing to remove: Wardrobe has not put any of this mod's items on you since the plugin started or since you last wore an outfit.\n"
                      + "It can only take off what it put on with Wear this or Wear all, because only then does it know what was there before."
                    : "Takes off only what Wardrobe put on for this mod, each slot back to the item, dyes and advanced dyes from before:\n"
                      + string.Join("\n", on.Select(i => $"  {WearPlanner.Label(i.Slot)}: {i.Name}"))
                      + "\n\nSlots you changed since are left alone. The mod stays on, and its priority goes back if wearing it raised it."))
                Run(() => wear.RemoveAsync(row.Id));
            first = false;
        }

        if (wear.UndoLabel is { } undo)
        {
            var label = $"Undo wear ({undo})###undowear";
            if (!first)
                Flow($"Undo wear ({undo})");
            if (WearButton(label, busy, "Puts your whole Glamourer look from before the last mod you wore back, unless you changed other parts of it since. "
                    + "The mod stays on, and its priority goes back if wearing it raised it."))
                Run(() => wear.UndoAsync());
        }
    }

    /// <summary>"Always wear this item": for the item chosen above. Ticking also marks the mod "Always on", or the item would lose the mod's look.</summary>
    private void DrawAlwaysWear(ModRow row, WearItem picked, bool busy)
    {
        if (alwaysWorn is not { Loaded: true } always)
            return;
        var on = always.Has(row.Id, picked);
        if (busy)
            ImGui.BeginDisabled();
        if (ImGui.Checkbox("Always wear this item", ref on))
            running = Wrap(on
                ? Task.WhenAll(always.AddAsync(row.Id, picked), service.SetProtectionAsync(row.Id, ProtectionKind.AlwaysOn, true))
                : always.RemoveAsync(picked.Slot));
        if (busy)
            ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            var other = always.Items.FirstOrDefault(i => i.Slot == picked.Slot && (i.ItemId != picked.ItemId || i.Mod != row.Id.Directory));
            ImGui.SetTooltip($"{picked.Name} ({WearPlanner.Label(picked.Slot)}) goes on with every outfit that puts gear on, also ones you save later\n"
                             + "and ones made from a Glamourer design, in place of what the outfit has there.\nYour saved outfits are not changed.\n"
                             + "It starts with the next outfit you wear. Also ticks Always on, so outfits leave this mod on; unticking here leaves that ticked.\n"
                             + "Dyes: the normal ones it has on you when you tick this. Advanced dyes last only while it stays on you."
                             + (other is null ? "" : $"\n\nReplaces {other.Name} of the mod folder \"{other.Mod}\", which you always wear in this slot now."));
        }

        if (on && !row.Enabled)
            ImGui.TextColored(Warn, "This mod is off now. Press Wear this once; outfits then leave it on.");
    }

    private static bool WearButton(string label, bool disabled, string tooltip)
    {
        if (disabled)
            ImGui.BeginDisabled();
        var clicked = ImGui.Button(label);
        if (disabled)
            ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.BeginTooltip();
            ImGui.PushTextWrapPos(ImGui.GetFontSize() * 30);
            ImGui.TextUnformatted(tooltip);
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }

        return clicked;
    }

    /// <summary>Puts the next button beside the last one if it fits in the panel, otherwise on a new line.</summary>
    private static void Flow(string nextLabel)
    {
        var style = ImGui.GetStyle();
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        if (ImGui.GetItemRectMax().X + style.ItemSpacing.X + ImGui.CalcTextSize(nextLabel).X + style.FramePadding.X * 2 <= right)
            ImGui.SameLine();
    }

    private static readonly UndoResult Quiet = new(0, [], []); // the tick box shows it: nothing to report

    private static async Task<UndoResult> Wrap(Task t)
    {
        await t.ConfigureAwait(false);
        return Quiet;
    }

    internal static string Label(ProtectionKind k) => k switch
    {
        ProtectionKind.Protected => "Protected",
        ProtectionKind.PriorityLocked => "Priority locked",
        ProtectionKind.EssentialDependency => "Essential dependency",
        ProtectionKind.BodyFramework => "Body framework",
        ProtectionKind.SharedResource => "Shared resource",
        ProtectionKind.AlwaysOn => "Always on",
        _ => k.ToString(),
    };

    private static string Help(ProtectionKind k) => k switch
    {
        ProtectionKind.PriorityLocked => "Wardrobe never changes this mod's priority.",
        ProtectionKind.AlwaysOn => "Outfits and automation never switch this mod off, change its options or priority, or put one of their mods over it.\nApplies to every outfit, also ones you save later. You can still change the mod yourself.",
        _ => "Wardrobe will not raise another mod over this one without asking you first.",
    };

    // ───────────── Priority tab ─────────────

    public void DrawTab()
    {
        var s = service.Settings;
        var enabled = s.Enabled;
        var wins = s.LastSelectedWins;
        var record = s.RecordHistory;
        var redraw = s.RedrawAfterChange;
        var changed = ImGui.Checkbox("Smart Priority", ref enabled);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("When off, turning a mod on just turns it on.");
        ImGui.SameLine();
        changed |= ImGui.Checkbox("Last selected mod wins", ref wins);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Raise the priority of a mod you turn on just enough to beat the enabled mods that change the same files.");
        ImGui.SameLine();
        changed |= ImGui.Checkbox("Keep history", ref record);
        ImGui.SameLine();
        changed |= ImGui.Checkbox("Redraw after changes", ref redraw);
        if (changed)
            _ = service.SaveSettingsAsync(s with { Enabled = enabled, LastSelectedWins = wins, RecordHistory = record, RedrawAfterChange = redraw });

        ImGui.TextColored(Dim, $"Collection: {library.Snapshot.Collection?.Name ?? "none"}. Only this collection is ever changed; conflicting mods are never turned off.");

        if (ImGui.Button("Undo all automatic changes") && !IsBusy)
            running = service.ResetAutomaticAsync();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Puts back every priority Smart Priority raised, newest first. Anything you changed yourself since is left alone.");
        ImGui.SameLine();
        if (ImGui.Button("Normalise priorities…") && !IsBusy)
        {
            normalizePlan = service.PlanNormalizationAsync();
            normalizeOpen = true;
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Renumbers priorities to small consecutive values. Which mod wins never changes. You confirm first, and it can be undone.");
        if (IsBusy)
        {
            ImGui.SameLine();
            ImGui.TextColored(Dim, "Working…");
        }

        if (message is not null)
            ImGui.TextColored(Dim, message);

        ImGui.Separator();
        var history = this.history ??= service.GetHistoryAsync();
        if (!history.IsCompleted)
        {
            ImGui.TextColored(Dim, "Loading history…");
            return;
        }

        if (history.IsFaulted)
        {
            ImGui.TextColored(Bad, history.Exception?.GetBaseException().Message ?? "Could not load history.");
            return;
        }

        if (history.Result.Count == 0)
        {
            ImGui.TextColored(Dim, "No priority changes yet. Turn a mod on to see Smart Priority at work.");
            return;
        }

        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.Resizable;
        if (!ImGui.BeginTable("##priorityHistory", 4, flags, new Vector2(0, ImGui.GetContentRegionAvail().Y)))
            return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("When", ImGuiTableColumnFlags.WidthFixed, 120);
        ImGui.TableSetupColumn("What", ImGuiTableColumnFlags.WidthStretch, 3);
        ImGui.TableSetupColumn("Collection", ImGuiTableColumnFlags.WidthFixed, 110);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 70);
        ImGui.TableHeadersRow();

        foreach (var tx in history.Result)
        {
            ImGui.TableNextRow();
            ImGui.PushID((int)tx.Id);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(tx.CreatedAt.LocalDateTime.ToString("g"));
            ImGui.TableNextColumn();
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(tx.UndoneAt is null ? new Vector4(1, 1, 1, 1) : Dim, tx.Reason + (tx.UndoneAt is { } u ? $" (undone {u.LocalDateTime:g})" : ""));
            ImGui.PopTextWrapPos();
            if (ImGui.IsItemHovered() && (tx.Changes.Count > 0 || tx.AffectedResources.Count > 0))
                ImGui.SetTooltip(string.Join("\n", tx.Changes.Take(15).Select(c => $"{c.ModName}: priority {c.PreviousPriority} → {c.NewPriority}, {(c.PreviousEnabled ? "on" : "off")} → {(c.NewEnabled ? "on" : "off")}"))
                    + (tx.AffectedResources.Count > 0 ? "\n\nContested files:\n" + string.Join("\n", tx.AffectedResources.Take(10)) : ""));
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(tx.CollectionName);
            ImGui.TableNextColumn();
            if (tx.UndoneAt is null && tx.Kind != TransactionKind.Undo && ImGui.SmallButton("Undo") && !IsBusy)
                running = service.UndoAsync(tx.Id);
            ImGui.PopID();
        }

        ImGui.EndTable();
    }

    private void DrawNormalize()
    {
        if (normalizeOpen && !ImGui.IsPopupOpen(NormalizePopup))
            ImGui.OpenPopup(NormalizePopup);
        if (!ImGui.BeginPopupModal(NormalizePopup, ImGuiWindowFlags.AlwaysAutoResize))
            return;

        var close = false;
        if (normalizePlan is not { IsCompleted: true } np)
            ImGui.TextColored(Dim, "Planning…");
        else if (np.IsFaulted)
            ImGui.TextColored(Bad, np.Exception?.GetBaseException().Message ?? "Failed.");
        else if (np.Result.Steps.Count == 0)
            ImGui.TextUnformatted(np.Result.Problem ?? "Priorities are already as compact as they can be.");
        else
        {
            var (steps, problem) = np.Result;
            ImGui.TextUnformatted($"{steps.Count} mod(s) in {library.Snapshot.Collection?.Name} get a new priority. Which mod wins stays exactly the same.");
            foreach (var st in steps.Take(12))
                ImGui.TextColored(Dim, $"  {st.Name}: {st.From} → {st.To}");
            if (steps.Count > 12)
                ImGui.TextColored(Dim, $"  … and {steps.Count - 12} more");
            if (problem is not null)
                ImGui.TextColored(Bad, problem);
            else if (ImGui.Button("Apply (can be undone)"))
            {
                running = service.ApplyNormalizationAsync(steps);
                close = true;
            }

            ImGui.SameLine();
        }

        if (ImGui.Button("Close") || close)
        {
            normalizeOpen = false;
            normalizePlan = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }
}
