using System.Numerics;
using Dalamud.Bindings.ImGui;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Imports;
using Wardrobe.Core.Library;
using Wardrobe.Core.Options;
using Wardrobe.Core.Outfits;
using Wardrobe.Core.Profiles;

namespace Wardrobe.UI;

/// <summary>
/// The Options tab of the mod details and its question popup. Only draws: what a choice does is decided and applied by
/// <see cref="ModOptionsService"/>.
/// </summary>
public sealed class ModOptionsUi(ModOptionsService service, SmartPriorityUi priority, OutfitService outfits, ProfileService profiles, PenumbraLinks penumbra, IUserNotifier notifier)
{
    private const string Popup = "Change option###wardrobeModOption";

    private static readonly Vector4 Good = new(0.45f, 0.85f, 0.45f, 1f);
    private static readonly Vector4 Warn = new(1f, 0.75f, 0.3f, 1f);
    private static readonly Vector4 Bad = new(1f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);

    private ModId? filterFor;
    private string filter = string.Empty;
    private OptionReport? notified;
    private (ModOptionsView? View, IReadOnlyList<Outfit>? Outfits, long? Profile, string? Line) outfitLine;

    /// <summary>The tab's title with the number of option groups. The part after ### keeps the tab the same for every mod.</summary>
    public string TabLabel(ModId mod) => service.View(mod) is { Groups.Count: > 0 and var n } ? $"Options ({n})###options" : "Options###options";

    /// <summary>The contents of the Options tab.</summary>
    public void Draw(ModRow row)
    {
        ImGui.PushID("modoptions");
        if (service.View(row.Id) is not { } view)
            Wrapped(Dim, service.ViewProblem ?? "Loading…");
        else if (view.Groups.Count == 0)
            Wrapped(Dim, "This mod has no options to choose.");
        else
        {
            if (filterFor != row.Id)
            {
                filterFor = row.Id;
                filter = string.Empty;
            }

            if (view.IsLong)
            {
                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##filter", "Filter options", ref filter, 64);
            }

            DrawGroups(row, view);
            DrawNotes(row, view);
        }

        ImGui.Separator();
        DrawUndo(row);
        if (service.LastReport is { } r && r.Mod == row.Id)
            Wrapped(r.Ok ? Good : Warn, r.Text);
        penumbra.Button(row.Id, row.Name, small: true, id: "inspectorOptions");
        penumbra.DrawLastProblem();
        ImGui.PopID();
    }

    private void DrawGroups(ModRow row, ModOptionsView view)
    {
        var locked = view.Temporary || service.IsBusy || priority.IsBusy;
        var any = false;
        for (var i = 0; i < view.Groups.Count; i++)
        {
            var group = view.Groups[i];
            if (view.IsLong && filter.Length > 0 && !group.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                && !group.Options.Any(o => o.Contains(filter, StringComparison.OrdinalIgnoreCase)))
                continue;

            any = true;
            ImGui.PushID(i);
            Wrapped(null, group.Name);
            if (!group.Editable)
                DrawReadOnly(row, group, i);
            else
            {
                if (locked)
                    ImGui.BeginDisabled();
                if (group.Type == OptionGroupType.Single)
                    DrawSingle(row.Id, group);
                else
                    DrawMulti(row.Id, group);
                if (locked)
                    ImGui.EndDisabled();
            }

            ImGui.PopID();
        }

        if (!any)
            ImGui.TextColored(Dim, "No options match.");
    }

    private void DrawSingle(ModId mod, OptionGroupView group)
    {
        ImGui.SetNextItemWidth(-1);
        if (!ImGui.BeginCombo("##choice", group.Current is { Count: > 0 } c ? c[0] : "(not known)"))
            return;
        for (var i = 0; i < group.Options.Count; i++)
        {
            var option = group.Options[i];
            var selected = group.Current?.Contains(option) == true;
            if (ImGui.Selectable($"{option}##{i}", selected) && !selected)
                Change(mod, group, [option]);
            if (selected)
                ImGui.SetItemDefaultFocus();
        }

        ImGui.EndCombo();
    }

    private void DrawMulti(ModId mod, OptionGroupView group)
    {
        for (var i = 0; i < group.Options.Count; i++)
        {
            var option = group.Options[i];
            var on = group.Current?.Contains(option) == true;
            var box = on;
            // The name is drawn separately so a long one wraps in a narrow panel; clicking it works like the box.
            var clicked = ImGui.Checkbox($"##{i}", ref box);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            Wrapped(null, option);
            clicked |= ImGui.IsItemClicked();
            if (clicked)
                Change(mod, group, ModOptions.Toggle(group, option, !on));
        }
    }

    private void DrawReadOnly(ModRow row, OptionGroupView group, int index)
    {
        Wrapped(Dim, group.Current is null ? "Change this in Penumbra" : $"{ModOptions.Describe(group.Current)} · Change this in Penumbra");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(group.ReadOnlyReason);
        penumbra.Button(row.Id, row.Name, small: true, id: $"option_{index}");
    }

    private void DrawNotes(ModRow row, ModOptionsView view)
    {
        if (view.Temporary)
            Wrapped(Warn, "Another plugin has put temporary settings on this mod, so its options can't be changed here until they are gone.");
        if (!view.Enabled)
            Wrapped(Dim, "Applies when the mod is on.");
        if (view.Inherited)
            Wrapped(Dim, $"These settings come from a parent collection. Changing an option gives the mod its own settings in '{view.Collection?.Name}'; the parent stays as it is.");

        var saved = outfits.Outfits;
        if (!ReferenceEquals(outfitLine.View, view) || !ReferenceEquals(outfitLine.Outfits, saved) || outfitLine.Profile != profiles.Active?.Id)
        {
            var names = ModOptions.OutfitsWithOtherOptions(outfits.VisibleOutfits(), view);
            var list = string.Join(", ", names.Take(3).Select(n => $"\"{n}\"")) + (names.Count > 3 ? $" or {names.Count - 3} more" : "");
            outfitLine = (view, saved, profiles.Active?.Id, names.Count == 0 ? null : $"Wearing {list} will put its saved options back.");
        }

        if (outfitLine.Line is { } line)
            Wrapped(Dim, line);
    }

    private void DrawUndo(ModRow row)
    {
        if (service.LastChange is not { } change)
            return;
        var disabled = service.IsBusy || priority.IsBusy;
        if (disabled)
            ImGui.BeginDisabled();
        if (ImGui.Button("Undo option change"))
            Run(() => service.UndoAsync());
        if (disabled)
            ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip($"{change.ModName}: puts {change.Group} back to {ModOptions.Describe(change.Before)}"
                             + (change.Raise is { } r ? $" and the priority back to {r.From}" : "") + ".\nAnything you changed since is left alone.");
        if (change.Mod != row.Id)
            Wrapped(Dim, $"Last change: {change.ModName}, {change.Group}");
    }

    private void Change(ModId mod, OptionGroupView group, IReadOnlyList<string> choice)
    {
        if (!service.IsBusy && !priority.IsBusy)
            Run(() => service.ChangeAsync(mod, group, choice));
    }

    private static void Run(Func<Task> action) => _ = Task.Run(action);

    /// <summary>Call once per frame from the main window, outside any child.</summary>
    public void DrawPopups()
    {
        // The mod details already show the result; a problem is also worth a notification.
        if (service.LastReport is { } r && !ReferenceEquals(r, notified))
        {
            notified = r;
            if (!r.Ok)
                notifier.Notify("Mod options", r.Text, NoticeKind.Warning);
        }

        if (service.Pending is not null && !ImGui.IsPopupOpen(Popup))
            ImGui.OpenPopup(Popup);
        if (!ImGui.BeginPopupModal(Popup, ImGuiWindowFlags.AlwaysAutoResize))
            return;

        if (service.Pending is not { } preview)
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        ImGui.PushTextWrapPos(ImGui.GetFontSize() * 32);
        ImGui.TextUnformatted($"{preview.ModName}: switch {preview.Group.Name} to {ModOptions.Describe(preview.Choice)}?");
        DrawDecision(preview.Decision);
        ImGui.PopTextWrapPos();
        ImGui.Separator();
        DrawAnswers(preview.Decision);
        ImGui.EndPopup();
    }

    private static void DrawDecision(OptionDecision decision)
    {
        if (decision.Kind == OptionDecisionKind.AskUnknown)
        {
            ImGui.TextColored(Warn, "Wardrobe can't read which files these options change, so it can't check for conflicts with your other mods.");
            return;
        }

        var lost = decision.Lost.ToList();
        if (lost.Count > 0)
        {
            ImGui.TextColored(Warn, "These mods change the same files, so the new choice may not show:");
            foreach (var c in lost)
                Conflict(c, c.OtherWins == true ? "wins now" : "same priority");
        }

        var taken = decision.TakenOver.ToList();
        if (taken.Count > 0)
        {
            ImGui.TextColored(Warn, "This choice takes files from:");
            foreach (var c in taken)
            {
                Conflict(c, "loses now");
                foreach (var effect in c.SideEffects)
                    ImGui.TextColored(Dim, $"      {effect}");
            }
        }

        if (decision.Plan is not { } plan || decision.MakeWin == MakeWin.NotNeeded)
            return;
        switch (decision.MakeWin)
        {
            case MakeWin.Available:
                ImGui.TextUnformatted($"Making it win raises its priority from {plan.CurrentPriority} to {plan.NewPriority}. It then goes over: "
                                      + $"{string.Join(", ", plan.Losers.Select(l => l.Name))}.");
                foreach (var effect in plan.SideEffects)
                    ImGui.TextColored(Warn, "• " + effect);
                break;
            case MakeWin.NeedsOverride:
                ImGui.TextColored(Bad, $"Making it win is blocked: {plan.BlockReason}");
                break;
            case MakeWin.Impossible:
                ImGui.TextColored(Bad, plan.BlockReason ?? "It can't be made to win.");
                break;
            case MakeWin.TurnedOff:
                ImGui.TextColored(Dim, "Smart Priority is off, so Wardrobe won't change priorities.");
                break;
        }

        foreach (var note in plan.Notes.Where(n => n.StartsWith("Not checked", StringComparison.Ordinal)))
            ImGui.TextColored(Dim, note);
    }

    private static void Conflict(NewConflict c, string who)
        => ImGui.TextUnformatted($"  {c.Name}, priority {c.Priority} ({who}), {c.Paths.Count} file(s)"
                                 + (c.Protections.Count > 0 ? $" [{string.Join(", ", c.Protections.Select(SmartPriorityUi.Label))}]" : ""));

    private void DrawAnswers(OptionDecision decision)
    {
        var busy = service.IsBusy || priority.IsBusy;
        if (busy)
            ImGui.BeginDisabled();
        if (decision.MakeWin == MakeWin.Available)
        {
            if (ImGui.Button("Switch and make it win"))
                Run(() => service.ConfirmAsync(makeWin: true));
            ImGui.SameLine();
        }
        else if (decision.MakeWin == MakeWin.NeedsOverride)
        {
            if (ImGui.Button("Override protection..."))
                Run(() => service.OverrideProtectionAsync());
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Works it out again with the protection ignored. You will see the result before anything changes.");
            ImGui.SameLine();
        }

        if (ImGui.Button("Just switch"))
            Run(() => service.ConfirmAsync(makeWin: false));
        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
            service.Cancel();
        if (busy)
            ImGui.EndDisabled();
    }

    private static void Wrapped(Vector4? colour, string text)
    {
        ImGui.PushTextWrapPos(0);
        if (colour is { } c)
            ImGui.TextColored(c, text);
        else
            ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
    }
}
