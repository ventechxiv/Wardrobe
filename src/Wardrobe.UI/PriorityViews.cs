using System.Numerics;
using Dalamud.Bindings.ImGui;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.GameData;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Profiles;
using Wardrobe.Contracts.Priority;
using Wardrobe.Core.Imports;
using Wardrobe.Core.Library;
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
    private readonly IGlamourerBridge glamourer;
    private readonly ProfileService profiles;
    private readonly CategoryIndex categories;

    /// <summary>A gear item that one item of a mod replaces, which "Wear this" can put on through Glamourer.</summary>
    public sealed record WearItem(GearSlot Slot, uint ItemId, string Name);

    private ModId? wearFor;
    private WearItem? wearItem;
    private string? wearUndoState;
    private string? wearUndoLabel;
    private Task? dressing;
    private ModId? wearPickFor;
    private int wearPick;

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

    public SmartPriorityUi(SmartPriorityService service, ModLibraryService library, IUserNotifier notifier, IGlamourerBridge glamourer,
        ProfileService profiles, CategoryIndex categories, PenumbraLinks? penumbra = null)
    {
        this.penumbra = penumbra;
        this.service = service;
        this.library = library;
        this.notifier = notifier;
        this.glamourer = glamourer;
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
                          || dressing is { IsCompleted: false };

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
    /// "Wear this": turn the mod on through Smart Priority (same checks and confirmation as a toggle), then, when an item is
    /// given and Glamourer is available, put that item on your character. Your Glamourer look is saved first for "Undo wear".
    /// </summary>
    public void Wear(ModId mod, WearItem? item)
    {
        if (IsBusy)
            return;
        wearFor = mod;
        wearItem = item;
        enablePlanning = service.PlanAsync(mod);
    }

    private void Dress()
    {
        var item = wearItem;
        wearFor = null;
        wearItem = null;
        if (item is null)
        {
            Notify("Mod is on", "Wardrobe does not know which gear item this mod replaces, so your outfit was not changed. Put the item on in Glamourer.",
                NoticeKind.Info);
            return;
        }

        dressing = Task.Run(async () =>
        {
            if (!glamourer.IsAvailable)
                await glamourer.RefreshAsync().ConfigureAwait(false);
            if (!glamourer.IsAvailable)
            {
                Notify("Glamourer not available", $"The mod is on, but Wardrobe could not put on {item.Name}: {glamourer.Status}", NoticeKind.Warning);
                return;
            }

            var (saved, state) = await glamourer.GetPlayerStateAsync().ConfigureAwait(false);
            if (!saved.Ok)
            {
                Notify("Not changed", $"Glamourer could not save your current look, so {item.Name} was not put on: {saved.Error}", NoticeKind.Warning);
                return;
            }

            var r = await glamourer.SetItemAsync(item.Slot, item.ItemId).ConfigureAwait(false);
            if (r.Ok)
            {
                wearUndoState = state;
                wearUndoLabel = item.Name;
                Notify("Wearing", $"{item.Name} is now on your character (Glamourer). Undo wear restores your previous look.", NoticeKind.Success);
            }
            else
            {
                Notify("Not changed", r.Error ?? "Glamourer refused the item.", NoticeKind.Warning);
            }
        });
    }

    private void UndoWear()
    {
        if (wearUndoState is not { } state || IsBusy)
            return;
        dressing = Task.Run(async () =>
        {
            var r = await glamourer.ApplyPlayerStateAsync(state).ConfigureAwait(false);
            if (r.Ok)
            {
                wearUndoState = null;
                wearUndoLabel = null;
            }

            Notify(r.Ok ? "Look restored" : "Could not restore", r.Ok ? "Your previous Glamourer look is back." : r.Error ?? "Failed.",
                r.Ok ? NoticeKind.Success : NoticeKind.Warning);
        });
    }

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
                Dress(); // already on and already winning: only the glamour changes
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
                Dress();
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
            message = r.IsFaulted ? r.Exception?.GetBaseException().Message : r.Result.Summary;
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
            wearItem = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    private void EnableOnly(ModId mod)
    {
        confirm = null;
        ImGui.CloseCurrentPopup();
        var dress = wearFor == mod;
        _ = library.SetEnabledAsync(mod, true).ContinueWith(t =>
        {
            var ok = t.IsCompletedSuccessfully && t.Result.IsSuccess;
            Notify("Mod enabled", ok ? "Enabled without changing priorities. Conflicting mods with a higher priority still win." : "Could not enable the mod.",
                ok ? NoticeKind.Info : NoticeKind.Error);
            if (ok && dress)
                Dress();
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

    public void DrawInspectorSection(ModRow row)
    {
        ImGui.Separator();
        DrawWear(row);
        ImGui.TextUnformatted($"Priority {row.Priority}{(row.Inherited ? " (inherited)" : "")}{(row.HasSettings ? "" : " (not configured)")}");
        ImGui.SameLine();
        if (ImGui.SmallButton("Check conflicts"))
        {
            previewFor = row.Id;
            preview = service.PlanAsync(row.Id);
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Shows which enabled mods change the same files and what Smart Priority would do. Changes nothing.");

        if (previewFor == row.Id && preview is not null)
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

        protections ??= service.GetProtectionsAsync();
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
        => categories.AffectedFor(mod)
            .Where(i => i.Kind == GameEntityKind.Item)
            .Select(i => GearSlots.FromCode(i.Via.Split(' ').LastOrDefault()) is { } slot ? new WearItem(slot, i.Id, i.Name) : null)
            .OfType<WearItem>()
            .DistinctBy(i => i.ItemId)
            .OrderBy(i => i.Slot).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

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
            wearPickFor = row.Id;
            wearPick = 0;
        }

        var busy = IsBusy; // read once: clicking starts work and flips it mid-frame
        if (busy)
            ImGui.BeginDisabled();
        if (ImGui.Button("Wear this"))
            Wear(row.Id, items.Count > 0 ? items[Math.Clamp(wearPick, 0, items.Count - 1)] : null);
        if (busy)
            ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(items.Count == 0
                ? "Turns the mod on and makes it win its conflicts (Smart Priority). Wardrobe does not know a gear item for it, so your outfit is not changed."
                : "Turns the mod on (Smart Priority), then puts the chosen item on your character with Glamourer, keeping that slot's dyes. "
                  + "Your previous look is saved for Undo wear.");

        if (items.Count > 1)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(Math.Max(120, ImGui.GetContentRegionAvail().X));
            var labels = items.Select(i => $"{i.Name} ({i.Slot})").ToArray();
            ImGui.Combo("##wearitem", ref wearPick, labels, labels.Length);
        }
        else if (items.Count == 1)
        {
            ImGui.SameLine();
            ImGui.TextColored(Dim, items[0].Name);
        }

        if (wearUndoState is not null)
        {
            if (ImGui.SmallButton($"Undo wear ({wearUndoLabel})"))
                UndoWear();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Puts your Glamourer look from before \"Wear this\" back. The mod stays on; undo its priority in the Priority tab (turn on advanced tabs with the gear).");
        }
    }

    private static async Task<UndoResult> Wrap(Task t)
    {
        await t.ConfigureAwait(false);
        return new UndoResult(0, [], []) ;
    }

    private static string Label(ProtectionKind k) => k switch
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
        history ??= service.GetHistoryAsync();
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
