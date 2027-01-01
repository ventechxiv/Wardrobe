using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Equipment;
using Wardrobe.Contracts.GameData;
using Wardrobe.Core.Equipment;
using Wardrobe.Core.Reassignment;

namespace Wardrobe.UI;

/// <summary>
/// "Change item…" (item reassignment step 2): pick the mod's item and another item in the same slot and see exactly what moving
/// the look would do. Preview only; nothing is applied or written.
/// </summary>
public sealed class ReassignmentWindow : Window
{
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);
    private static readonly Vector4 Warn = new(1f, 0.75f, 0.3f, 1f);
    private static readonly Vector4 Bad = new(1f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 Good = new(0.45f, 0.85f, 0.45f, 1f);

    private readonly ReassignmentService service;
    private readonly EquipmentService equipment;
    private readonly SmartPriorityUi priority;
    private Task<(ModId? NewMod, string Message)>? everyone;
    private EquipmentModel? everyoneTarget;

    private ModId? mod;
    private string modName = string.Empty;
    private IReadOnlyList<EquipmentModel> sources = [];
    private EquipmentModel? source;
    private EquipmentModel? target;
    private IReadOnlyList<EquipmentModel> targets = [];
    private string search = string.Empty;
    private Task<(ReassignmentPlan? Plan, string? Error)>? preview;
    private Task<(ReassignmentStatus? Status, string? Error)>? applying;
    private Task<string?>? removing;
    private string? result;
    private bool resultIsError;
    private ReassignmentPlan? estimateFor;
    private Task<long?>? estimate;
    private Task<(DerivedModPackage.Result? Result, string Message)>? saving;
    private (IReadOnlyList<ModOnModel> Mods, IReadOnlyList<EquipmentReservation> Reservations)? onTarget;

    public ReassignmentWindow(ReassignmentService service, EquipmentService equipment, SmartPriorityUi priority)
        : base("Change item###WardrobeReassign")
    {
        this.service = service;
        this.equipment = equipment;
        this.priority = priority;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(520, 420), MaximumSize = new Vector2(3000, 3000) };
    }

    private bool leftEveryone; // closed while "Wear for everyone" was still installing: nothing is put on behind your back

    public override void OnClose() => leftEveryone |= everyone is not null;

    public void Open(ModId id, string name)
    {
        mod = id;
        modName = name;
        result = null;
        sources = service.SourceItems(id);
        SelectSource(sources.Count > 0 ? sources[0] : null);
        WindowName = $"Change item: {name}###WardrobeReassign";
        IsOpen = true;
        BringToFront();
    }

    private void SelectSource(EquipmentModel? s)
    {
        source = s;
        result = null;
        target = null;
        preview = null;
        targets = s is null ? [] : service.TargetsFor(s).OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public override void Draw()
    {
        priority.DrawPopups(); // Smart Priority's confirmation, also when the main window is closed
        DrawEveryoneResult();
        DrawActive();
        if (result is not null)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(resultIsError ? Warn : Good, result);
            ImGui.PopTextWrapPos();
        }

        if (mod is not { } id)
        {
            ImGui.TextColored(Dim, "Open a gear mod in the Mods tab and choose \"Change item...\" to show it on another item.");
            return;
        }

        ImGui.TextWrapped($"Show \"{modName}\" on another item in the same slot. Applying adds a temporary mod to your current Penumbra collection only; "
                          + "the mod itself, other collections and Penumbra's files are not changed. Remove it here at any time.");
        if (sources.Count == 0)
        {
            ImGui.TextColored(Dim, "This mod changes no gear item Wardrobe knows from the game data (or game data is still loading).");
            return;
        }

        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##source", source is null ? "Item the mod changes" : Label(source)))
        {
            foreach (var s in sources)
                if (ImGui.Selectable(Label(s) + $"##{s.ItemId}{s.SlotCode}", s == source))
                    SelectSource(s);
            ImGui.EndCombo();
        }

        if (source is null)
            return;

        ImGui.TextUnformatted("Show it on:");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##target", "Search items in the same slot…", ref search, 100);
        var listHeight = ImGui.GetTextLineHeightWithSpacing() * 7;
        if (ImGui.BeginChild("##targets", new Vector2(-1, listHeight), true))
        {
            var shown = 0;
            foreach (var t in targets)
            {
                if (search.Length > 0 && !t.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase))
                    continue;
                if (++shown > 200)
                {
                    ImGui.TextColored(Dim, "… type to narrow the list");
                    break;
                }

                if (ImGui.Selectable($"{Label(t)}##{t.ItemId}", t == target))
                {
                    target = t;
                    preview = service.PreviewAsync(id, source, t);
                    var avail = equipment.Build();
                    var key = new ModelKey(ModelKey.KindForSlot(t.SlotCode), t.SetId, t.SlotCode);
                    onTarget = avail is null ? null : (avail.ModsOn(key).Where(m => m.Mod != id).ToList(),
                        equipment.Reservations.Where(r => r.Model == key).ToList());
                }
            }
        }

        ImGui.EndChild();

        if (target is null)
        {
            ImGui.TextColored(Dim, "Pick an item to see the plan.");
            return;
        }

        if (preview is null || !preview.IsCompleted)
        {
            ImGui.TextColored(Dim, "Planning…");
            return;
        }

        if (preview.IsFaulted || preview.Result.Plan is not { } plan)
        {
            ImGui.TextColored(Bad, preview.IsFaulted ? $"Planning failed: {preview.Exception?.GetBaseException().Message}" : preview.Result.Error ?? "No plan.");
            return;
        }

        DrawPlan(plan);
    }

    private void DrawPlan(ReassignmentPlan plan)
    {
        ImGui.Separator();
        ImGui.TextUnformatted($"{plan.Request.SourceItem.Name} ({plan.Source})  →  {plan.Request.TargetItem.Name} ({plan.Target})");
        if (plan.CanApply)
            ImGui.TextColored(Good, $"Possible: {plan.Files.Count} files, {plan.Meta.Count(m => !m.Unchanged)} metadata changes.");
        foreach (var b in plan.Blockers)
            ImGui.TextColored(Bad, "Blocked: " + b);
        foreach (var w in plan.Warnings)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(Warn, "! " + w);
            ImGui.PopTextWrapPos();
        }

        var shared = service.SharingModel(plan.Request.TargetItem);
        if (shared.Count > 0)
            ImGui.TextWrapped($"Also changes {shared.Count} other item(s) using the same model: {string.Join(", ", shared.Select(s => s.Name).Distinct().Take(8))}{(shared.Count > 8 ? ", …" : "")}");
        if (onTarget is { } t)
        {
            if (t.Mods.Count > 0)
                ImGui.TextColored(Warn, $"Already changed by: {string.Join(", ", t.Mods.Select(m => m.Name + (m.Enabled ? " (on)" : "")))}");
            foreach (var r in t.Reservations)
                ImGui.TextColored(Warn, $"Reserved for {equipment.ScopeLabel(r)}{(r.Note is { Length: > 0 } n ? $": {n}" : "")}");
        }

        if (plan.RacesFromMod.Count + plan.RacesFromGame.Count > 0)
        {
            ImGui.TextWrapped("Models from the mod: " + (plan.RacesFromMod.Count == 0 ? "—" : string.Join(", ", plan.RacesFromMod.Select(PenumbraMeta.DisplayGenderRace))));
            if (plan.RacesFromGame.Count > 0)
                ImGui.TextColored(Dim, "Game's model of the source item: " + string.Join(", ", plan.RacesFromGame.Select(PenumbraMeta.DisplayGenderRace)));
        }

        if (plan.UnusedModFiles > 0)
            ImGui.TextColored(Dim, $"{plan.UnusedModFiles} other file(s) of the mod for this model are not used by this item (other slots, variants or races).");

        if (ImGui.CollapsingHeader($"Files ({plan.Files.Count})###files"))
        {
            if (ImGui.BeginTable("##planfiles", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerV,
                    new Vector2(-1, Math.Min(320, ImGui.GetTextLineHeightWithSpacing() * (plan.Files.Count + 2)))))
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Game path");
                ImGui.TableSetupColumn("From");
                ImGui.TableSetupColumn("What");
                ImGui.TableHeadersRow();
                foreach (var f in plan.Files)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(f.GamePath);
                    ImGui.TableNextColumn();
                    ImGui.TextColored(f.Source is PlannedSource.GameFile or PlannedSource.EditedGameFile ? Dim : Vector4.One,
                        (f.Source is PlannedSource.GameFile or PlannedSource.EditedGameFile ? "game: " : "mod: ") + f.From);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(f.Role + (f.Edits.Count > 0 ? $", {f.Edits.Count} name(s) changed" : ""));
                    if (f.Edits.Count > 0 && ImGui.IsItemHovered())
                        ImGui.SetTooltip(string.Join("\n", f.Edits.Select(e => $"{e.Before}\n  → {e.After}")));
                }

                ImGui.EndTable();
            }
        }

        DrawApply(plan);

        var changed = plan.Meta.Where(m => !m.Unchanged).ToList();
        if (changed.Count > 0 && ImGui.CollapsingHeader($"Metadata ({changed.Count})###meta"))
        {
            foreach (var m in changed)
            {
                ImGui.TextUnformatted($"{m.Type}: {m.Summary}");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(m.Json);
            }
        }
    }

    private void DrawApply(ReassignmentPlan plan)
    {
        if (applying is { IsCompleted: true } done)
        {
            applying = null;
            (result, resultIsError) = done.IsFaulted ? ($"Failed: {done.Exception?.GetBaseException().Message}", true)
                : done.Result.Error is { } e ? (e, true) : (done.Result.Status!.Message, done.Result.Status.Check is { AllMatched: false, Unavailable: null });
        }

        var busy = applying is not null;
        var disabled = busy || !plan.CanApply || !service.CanApply;
        if (disabled)
            ImGui.BeginDisabled();
        if (ImGui.Button("Apply"))
            applying = service.ApplyAsync(plan.Request.Mod, modName, plan.Request.SourceItem, plan.Request.TargetItem, wear: false);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Adds the change to your current collection as a temporary mod, redraws and checks what Penumbra loads.");
        ImGui.SameLine();
        if (ImGui.Button("Change and Wear"))
            applying = service.ApplyAsync(plan.Request.Mod, modName, plan.Request.SourceItem, plan.Request.TargetItem, wear: true);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip($"Apply, then put {plan.Request.TargetItem.Name} on with Glamourer (dyes kept). Removing it restores your previous look.\n"
                             + "Only you see it: sync plugins (Mare, Lightless, …) only send files from Penumbra's mod folder. Use Wear for everyone for that.");
        if (disabled)
            ImGui.EndDisabled();
        ExperimentalFeatures.Badge(ExperimentalFeature.ChangeItemApply);
        ImGui.SameLine();
        var everyoneDisabled = busy || !plan.CanApply || everyone is not null || priority.IsBusy;
        if (everyoneDisabled)
            ImGui.BeginDisabled();
        if (ImGui.Button("Wear for everyone"))
        {
            everyoneTarget = plan.Request.TargetItem;
            result = null;
            everyone = service.PrepareForEveryoneAsync(plan.Request.Mod, modName, plan.Request.SourceItem, plan.Request.TargetItem);
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("So others see it through sync plugins: saves a permanent copy (see Save as new mod for its size), has Penumbra install it, "
                             + "removes a temporary change of the same items, turns the copy on with Smart Priority (you confirm if anything else is affected) "
                             + $"and puts {plan.Request.TargetItem.Name} on with Glamourer. The original mod is not changed.");
        if (everyoneDisabled)
            ImGui.EndDisabled();
        ExperimentalFeatures.Badge(ExperimentalFeature.WearForEveryone);
        if (everyone is not null)
        {
            ImGui.SameLine();
            ImGui.TextColored(Dim, "Saving and installing… (large mods take a while)");
        }
        if (busy)
        {
            ImGui.SameLine();
            ImGui.TextColored(Dim, "Applying…");
        }
        else if (!service.CanApply)
        {
            ImGui.SameLine();
            ImGui.TextColored(Warn, "Penumbra's temporary mods are not available.");
        }

        DrawSaveCopy(plan, disabledForCopy: busy || !plan.CanApply);
    }

    /// <summary>Step 4: the same change as a new mod package (.pmp), optionally imported into Penumbra (arrives disabled).</summary>
    private void DrawSaveCopy(ReassignmentPlan plan, bool disabledForCopy)
    {
        if (!ReferenceEquals(estimateFor, plan))
        {
            estimateFor = plan;
            estimate = plan.CanApply ? service.EstimateCopyBytesAsync(plan.Request.Mod, plan) : null;
        }

        if (saving is { IsCompleted: true } s)
        {
            saving = null;
            (result, resultIsError) = s.IsFaulted ? ($"Failed: {s.Exception?.GetBaseException().Message}", true) : (s.Result.Message, s.Result.Result is null);
        }

        var size = estimate is { IsCompletedSuccessfully: true, Result: { } bytes } ? $" (about {bytes / 1024.0 / 1024.0:0.0} MB of files)" : "";
        var busy = saving is not null;
        var disabled = disabledForCopy || busy;
        if (disabled)
            ImGui.BeginDisabled();
        if (ImGui.Button("Save as new mod"))
            saving = service.SaveAsModAsync(plan.Request.Mod, modName, plan.Request.SourceItem, plan.Request.TargetItem, import: false);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip($"Writes a permanent copy as a .pmp package{size} in Wardrobe's export folder, to keep or share. "
                             + "It contains the original mod's files: share it only if the mod's author allows that.");
        ImGui.SameLine();
        if (ImGui.Button("Save and import into Penumbra"))
            saving = service.SaveAsModAsync(plan.Request.Mod, modName, plan.Request.SourceItem, plan.Request.TargetItem, import: true);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip($"Same, then Penumbra imports it as a new mod{size}. It arrives disabled; the original mod is not changed.");
        if (disabled)
            ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.SmallButton("Open export folder"))
        {
            Directory.CreateDirectory(service.ExportFolder);
            Dalamud.Utility.Util.OpenLink(service.ExportFolder);
        }

        if (busy)
            ImGui.TextColored(Dim, "Saving…");
    }

    /// <summary>Second half of "Wear for everyone": once Penumbra lists the copy, turn it on and wear the item (Smart Priority's Wear).</summary>
    private void DrawEveryoneResult()
    {
        if (everyone is not { IsCompleted: true } done)
            return;
        everyone = null;
        var left = leftEveryone;
        leftEveryone = false;
        if (done.IsFaulted)
        {
            (result, resultIsError) = ($"Failed: {done.Exception?.GetBaseException().Message}", true);
            return;
        }

        var (newMod, message) = done.Result;
        if (newMod is not { } id || everyoneTarget is not { } target || Contracts.Outfits.GearSlots.FromCode(target.SlotCode) is not { } slot)
        {
            (result, resultIsError) = (message, true);
            return;
        }

        if (left || !priority.Wear(id, new Contracts.Outfits.WearItem(slot, target.ItemId, target.Name)))
        {
            (result, resultIsError) = ($"{message} It is installed but still off, because "
                                       + (left ? "this window was closed meanwhile." : "Wardrobe was busy with another change.")
                                       + " Turn it on in the Mods tab when you want it.", true);
            return;
        }

        (result, resultIsError) = ($"{message} Turning it on with Smart Priority and putting {target.Name} on; confirm if Wardrobe asks. "
                                   + "Others see it once your sync plugin uploads the new files.", false);
    }

    private void DrawActive()
    {
        if (removing is { IsCompleted: true } r)
        {
            removing = null;
            if (r.IsFaulted || r.Result is not null)
                (result, resultIsError) = (r.IsFaulted ? r.Exception?.GetBaseException().Message : r.Result, true);
        }

        var all = service.Statuses;
        if (all.Count == 0 || !ImGui.CollapsingHeader($"Item changes in effect ({all.Count})###active", ImGuiTreeNodeFlags.DefaultOpen))
            return;
        foreach (var s in all)
        {
            ImGui.PushID((int)s.Saved.Id);
            var colour = s.State switch
            {
                ReassignmentState.Applied when s.Check is { AllMatched: false, Unavailable: null } => Warn,
                ReassignmentState.Applied => Good,
                ReassignmentState.Waiting => Dim,
                _ => Bad,
            };
            ImGui.TextColored(colour, $"{s.Saved.ModName}: {s.Saved.Source.Name} → {s.Saved.Target.Name}{(s.Worn ? " (worn)" : "")}");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(s.Message + (s.Check is { Problems.Count: > 0 } c ? "\n\nNot resolving to the new files:\n" + string.Join("\n", c.Problems) : ""));
            ImGui.SameLine();
            var removeBusy = removing is not null; // read once: the click below changes it (keeps the disabled stack balanced)
            if (removeBusy)
                ImGui.BeginDisabled();
            if (ImGui.SmallButton("Remove"))
                removing = service.RemoveAsync(s.Saved.Id);
            if (s.State == ReassignmentState.Applied)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Wear"))
                    removing = service.WearAsync(s.Saved.Id);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"Put {s.Saved.Target.Name} on with Glamourer (dyes kept). Remove restores your previous look.");
            }
            if (removeBusy)
                ImGui.EndDisabled();
            if (s.State != ReassignmentState.Applied)
            {
                ImGui.PushTextWrapPos(0);
                ImGui.TextColored(Dim, "   " + s.Message);
                ImGui.PopTextWrapPos();
            }

            ImGui.PopID();
        }

        ImGui.Separator();
    }

    private static string Label(EquipmentModel e) => $"{e.Name}  ·  {(e.SlotCode is "ear" or "nek" or "wrs" or "rir" or "ril" ? 'a' : 'e')}{e.SetId:0000} v{e.Variant}";
}
