using System.Numerics;
using Dalamud.Bindings.ImGui;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Library;
using Wardrobe.Core.Outfits;
using Wardrobe.Contracts.Profiles;
using Wardrobe.Core.Profiles;

namespace Wardrobe.UI;

/// <summary>
/// Outfits: saved sets of mods (with options) plus an optional Glamourer design. Applying always shows the full list of
/// changes first; one undo restores the previous mods and the exact previous Glamourer look.
/// </summary>
public sealed class OutfitsTab(OutfitService outfits, ModLibraryService library, CategoryIndex categories, ModThumbnails thumbnails, IGlamourerBridge glamourer,
    ProfileService profiles, PanelLayout panels)
{
    private const string ProfilePopup = "Character profile###wardrobeProfile";
    private CharacterProfile? profileDraft;
    private Guid? selectedDesign;
    private Task<(BridgeResult Result, IReadOnlyList<GlamourerDesignMod> Mods)>? designMods;
    private string designFilter = string.Empty;
    private bool fromWorn;
    private bool profileDelete;
    private static readonly Vector4 Good = new(0.45f, 0.85f, 0.45f, 1f);
    private static readonly Vector4 Warn = new(1f, 0.75f, 0.3f, 1f);
    private static readonly Vector4 Bad = new(1f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);
    private const string ApplyPopup = "Apply outfit###wardrobeApplyOutfit";
    private const string DeletePopup = "Delete outfit###wardrobeDeleteOutfit";

    private long? selected;
    private Editor? editor;
    private OutfitPlan? pendingPlan;
    private HashSet<ModId> keepEnabled = [];
    private string? message;
    private bool messageIsError;
    private IReadOnlyList<GlamourerDesign> designs = [];
    private bool loaded;
    private long? pendingDelete;

    private sealed class Editor
    {
        public long Id;
        public string Name = string.Empty;
        public HashSet<ModId> Mods = [];
        public GlamourerDesign? Design;
        public string Note = string.Empty;
        public string Search = string.Empty;
        public long? ProfileId;
    }

    public void Draw()
    {
        if (!loaded)
        {
            loaded = true;
            _ = Refresh();
        }

        DrawHeader();
        ImGui.Separator();

        var avail = ImGui.GetContentRegionAvail();
        panels.Left("outfits", 280f, avail.Y, DrawList);
        if (ImGui.BeginChild("##outfitdetail", new Vector2(0, avail.Y), true))
        {
            if (editor is not null)
                DrawEditor(editor);
            else if (selectedDesign is { } dId && designs.FirstOrDefault(d => d.Id == dId) is { } design)
                DrawDesign(design);
            else if (selected is { } id && outfits.Outfits.FirstOrDefault(o => o.Id == id) is { } outfit)
                DrawOutfit(outfit);
            else
                ImGui.TextWrapped("Save your current look as an outfit, or pick one on the left. Applying an outfit switches on its mods "
                                  + "(with their saved options), switches off clothing and accessory mods that change the same files, makes the outfit's mods win the rest, and applies its Glamourer "
                                  + "design if it has one. You always see the changes first, and Undo puts everything back.");
        }

        ImGui.EndChild();
        DrawApplyPopup();
        DrawDeletePopup();
        DrawProfilePopup();
    }

    private async Task Refresh()
    {
        await profiles.ReloadAsync().ConfigureAwait(false);
        await glamourer.RefreshAsync().ConfigureAwait(false);
        designs = await glamourer.GetDesignsAsync().ConfigureAwait(false);
        await outfits.ReloadAsync().ConfigureAwait(false);
    }

    private void DrawProfiles()
    {
        var active = profiles.Active;
        ImGui.SetNextItemWidth(240);
        if (ImGui.BeginCombo("Profile", active?.Name ?? "None (all outfits)"))
        {
            if (ImGui.Selectable("Automatic (by character)", !profiles.IsManual))
                profiles.Choose(null);
            foreach (var p in profiles.Profiles)
                if (ImGui.Selectable($"{p.Name}##p{p.Id}", active?.Id == p.Id && profiles.IsManual))
                    profiles.Choose(p.Id);
            ImGui.EndCombo();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(profiles.Character is { } c
                ? $"Logged in as {c.Name}{(c.World is null ? "" : $" @ {c.World}")}. A profile made on this character is picked automatically."
                : "Not logged in.");
        ImGui.SameLine();
        if (ImGui.Button("New profile…"))
            profiles.DraftFromCurrentAsync().ContinueWith(t => profileDraft = t.Result, TaskContinuationOptions.OnlyOnRanToCompletion);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("A profile for the character you are logged in as, with its current Penumbra collection and a suggested body framework.");
        if (active is not null)
        {
            ImGui.SameLine();
            if (ImGui.Button("Edit profile…"))
                profileDraft = active;
            ImGui.SameLine();
            ImGui.TextColored(Dim, active.BodyFramework is { } b ? $"Body: {FitResult.Label(b)}" : "No body framework set");
        }

        if (profiles.CollectionWarning() is { } w)
            ImGui.TextColored(Warn, w);
    }

    private void DrawProfilePopup()
    {
        if (profileDraft is not null && !ImGui.IsPopupOpen(ProfilePopup))
            ImGui.OpenPopup(ProfilePopup);
        if (!ImGui.BeginPopupModal(ProfilePopup, ImGuiWindowFlags.AlwaysAutoResize))
            return;
        if (profileDraft is not { } d)
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        var name = d.Name;
        ImGui.SetNextItemWidth(300);
        if (ImGui.InputText("Name", ref name, 100))
            profileDraft = d = d with { Name = name };
        ImGui.SetNextItemWidth(300);
        if (ImGui.BeginCombo("Body framework", d.BodyFramework is { } bf ? FitResult.Label(bf) : "None"))
        {
            if (ImGui.Selectable("None", d.BodyFramework is null))
                profileDraft = d = d with { BodyFramework = null };
            foreach (var b in ProfileService.BodyFrameworks)
                if (ImGui.Selectable(FitResult.Label(b), d.BodyFramework == b))
                    profileDraft = d = d with { BodyFramework = b };
            ImGui.EndCombo();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Mods tagged for a different body are flagged in the inspector and when applying outfits.");
        var note = d.Note ?? string.Empty;
        ImGui.SetNextItemWidth(300);
        if (ImGui.InputText("Note", ref note, 300))
            profileDraft = d = d with { Note = note.Length == 0 ? null : note };
        ImGui.TextColored(Dim, $"Character: {d.CharacterName ?? "none"}{(d.World is null ? "" : $" @ {d.World}")}");
        ImGui.TextColored(Dim, $"Expected Penumbra collection: {d.CollectionName ?? "any"}");
        if (ImGui.SmallButton("Use the character and collection I have now"))
            profiles.DraftFromCurrentAsync().ContinueWith(t => profileDraft = d with
            {
                ContentId = t.Result.ContentId, CharacterName = t.Result.CharacterName, World = t.Result.World,
                CollectionId = t.Result.CollectionId, CollectionName = t.Result.CollectionName,
            }, TaskContinuationOptions.OnlyOnRanToCompletion);
        ImGui.TextColored(Dim, "Wardrobe never assigns collections; set that up in Penumbra. The profile only warns when they differ.");

        ImGui.Separator();
        if (ImGui.Button("Save profile") && d.Name.Trim().Length > 0)
        {
            Run(profiles.SaveAsync(d), "Profile saved");
            profileDraft = null;
            profileDelete = false;
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            profileDraft = null;
            profileDelete = false;
            ImGui.CloseCurrentPopup();
        }

        if (d.Id != 0)
        {
            ImGui.SameLine();
            if (!profileDelete && ImGui.Button("Delete…"))
                profileDelete = true;
            if (profileDelete)
            {
                ImGui.TextColored(Warn, "Delete this profile? Its outfits are kept and become shared by every character.");
                if (ImGui.Button("Delete profile"))
                {
                    Run(profiles.DeleteAsync(d.Id).ContinueWith(_ => outfits.ReloadAsync()).Unwrap(), "Profile deleted");
                    profileDraft = null;
                    profileDelete = false;
                    ImGui.CloseCurrentPopup();
                }
            }
        }

        ImGui.EndPopup();
    }

    private void DrawHeader()
    {
        DrawProfiles();
        if (ImGui.Button("Save current look…"))
            StartEditor(null);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Starts a new outfit from the clothing and accessory mods that are switched on now.");
        ImGui.SameLine();
        if (ImGui.Button("Reload"))
            _ = Refresh();

        if (outfits.LastApply is { } undo)
        {
            ImGui.SameLine();
            var busy = outfits.IsBusy; // read once: starting the undo flips it mid-frame
            if (busy)
                ImGui.BeginDisabled();
            if (ImGui.Button($"Undo \"{undo.OutfitName}\""))
                Run(outfits.UndoAsync().ContinueWith(t => Report(t.Result, "Restored the previous look"), TaskContinuationOptions.OnlyOnRanToCompletion), null);
            if (busy)
                ImGui.EndDisabled();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"Applied {undo.AppliedAt.LocalDateTime:t}. Restores {undo.Before.Count} mods{(undo.GlamourerState is null ? "" : " and your previous Glamourer look")}.");
        }

        ImGui.SameLine();
        ImGui.TextColored(glamourer.IsAvailable ? Dim : Warn, $"Glamourer: {glamourer.Status}");
        if (message is { } m)
            ImGui.TextColored(messageIsError ? Bad : Good, m);
        if (!outfits.CanApply)
            ImGui.TextColored(Warn, "Penumbra is not available: outfits can be viewed but not applied.");
    }

    private void DrawList(Vector2 size)
    {
        if (!ImGui.BeginChild("##outfitlist", size, true))
        {
            ImGui.EndChild();
            return;
        }

        var visible = outfits.VisibleOutfits();
        if (visible.Count == 0)
            ImGui.TextColored(Dim, outfits.Outfits.Count == 0 ? "No outfits yet." : "No outfits for this profile yet.");
        foreach (var o in visible)
        {
            if (ImGui.Selectable($"{o.Name}##o{o.Id}", selected == o.Id && selectedDesign is null && editor is null))
            {
                selected = o.Id;
                selectedDesign = null;
                editor = null;
            }

            ImGui.TextColored(Dim, $"    {o.Mods.Count} mods{(o.DesignName is { } d ? $" · {d}" : "")}{(o.ProfileId is null && profiles.Profiles.Count > 0 ? " · shared" : "")}");
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextUnformatted($"Glamourer designs ({designs.Count})");
        if (!glamourer.IsAvailable)
            ImGui.TextColored(Dim, "Shown when Glamourer is loaded.");
        else
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##designfilter", "Filter designs", ref designFilter, 100);
            foreach (var d in designs)
            {
                var label = d.Path ?? d.Name;
                if (designFilter.Length > 0 && !label.Contains(designFilter, StringComparison.OrdinalIgnoreCase))
                    continue;
                var saved = outfits.SavedFor(d.Id) is not null;
                if (ImGui.Selectable($"{label}{(saved ? "  (saved)" : "")}##d{d.Id}", selectedDesign == d.Id && editor is null))
                {
                    selectedDesign = d.Id;
                    designMods = glamourer.GetDesignModsAsync(d.Id);
                    editor = null;
                }
            }
        }

        ImGui.EndChild();
    }

    private void DrawOutfit(Outfit o)
    {
        ImGui.TextUnformatted(o.Name);
        ImGui.TextColored(Dim, $"{o.Mods.Count} mods · Glamourer design: {o.DesignName ?? "none"} · switches off {string.Join(" and ", o.Scope)} mods that collide with it");
        if (o.Note is { Length: > 0 } note)
            ImGui.TextWrapped(note);

        var canApply = outfits.CanApply && !outfits.IsBusy;
        if (!canApply)
            ImGui.BeginDisabled();
        if (ImGui.Button("Apply…"))
            _ = PreparePlan(o);
        if (!canApply)
            ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Edit"))
            StartEditor(o);
        ImGui.SameLine();
        if (ImGui.Button("Delete…"))
            pendingDelete = o.Id;

        ImGui.Separator();
        var rows = library.Snapshot.Mods.ToDictionary(r => r.Id);
        foreach (var m in o.Mods)
        {
            ImGui.PushID(m.Mod.Directory);
            thumbnails.Draw(m.Mod, 40f, string.Empty);
            ImGui.SameLine();
            ImGui.BeginGroup();
            ImGui.TextUnformatted(m.Name);
            if (!rows.TryGetValue(m.Mod, out var row))
                ImGui.TextColored(Bad, "Not installed (will be skipped)");
            else
                ImGui.TextColored(row.Enabled ? Good : Dim, row.Enabled ? "on now" : "off now");
            if (m.Options.Count > 0)
            {
                ImGui.SameLine();
                ImGui.TextColored(Dim, string.Join(" · ", m.Options.Select(kv => $"{kv.Key}: {string.Join(", ", kv.Value)}")));
            }

            ImGui.EndGroup();
            ImGui.PopID();
        }
    }

    private void DrawDesign(GlamourerDesign d)
    {
        ImGui.TextUnformatted(d.Name);
        if (d.Path is { } path && path != d.Name)
            ImGui.TextColored(Dim, path);
        if (designMods is not { IsCompleted: true } task)
        {
            ImGui.TextColored(Dim, "Reading the design…");
            return;
        }

        var (result, mods) = task.IsCompletedSuccessfully ? task.Result : (BridgeResult.Fail(task.Exception?.GetBaseException().Message ?? "Failed."), []);
        if (!result.Ok)
        {
            ImGui.TextColored(Bad, result.Error ?? "Could not read the design.");
            return;
        }

        var outfit = outfits.FromDesign(d, mods);
        var off = mods.Count(m => !m.Enabled);
        ImGui.TextColored(Dim, $"Glamourer design with {outfit.Mods.Count} linked mod(s) it switches on{(off > 0 ? $" ({off} it switches off are not used)" : "")}.");
        if (outfits.SavedFor(d.Id) is { } saved)
            ImGui.TextColored(Dim, $"Saved as outfit \"{saved.Name}\".");

        var canApply = outfits.CanApply && !outfits.IsBusy;
        if (!canApply)
            ImGui.BeginDisabled();
        if (ImGui.Button("Apply…"))
            _ = PreparePlan(outfit);
        if (!canApply)
            ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Same preview and undo as an outfit: switches on the design's mods with its options, switches off clothing mods that collide with it (you choose), applies the design.");
        ImGui.SameLine();
        if (ImGui.Button("Save as outfit"))
            Run(outfits.SaveOutfitAsync(outfit).ContinueWith(t => { selected = t.Result; selectedDesign = null; }, TaskContinuationOptions.OnlyOnRanToCompletion),
                "Saved as an outfit");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Keeps it as a Wardrobe outfit (with the design's options) so you can edit it or give it to a profile.");

        ImGui.Separator();
        var rows = library.Snapshot.Mods.ToDictionary(r => r.Id);
        if (mods.Count == 0)
            ImGui.TextColored(Dim, "This design links no mods; applying it only changes the Glamourer look.");
        foreach (var m in mods)
        {
            ImGui.PushID(m.Mod.Directory);
            thumbnails.Draw(m.Mod, 40f, string.Empty);
            ImGui.SameLine();
            ImGui.BeginGroup();
            ImGui.TextColored(m.Enabled ? new Vector4(1, 1, 1, 1) : Dim, m.Enabled ? m.Name : $"{m.Name} (the design switches it off: not used)");
            if (!rows.TryGetValue(m.Mod, out var row))
                ImGui.TextColored(Bad, "Not installed (will be skipped)");
            else
                ImGui.TextColored(row.Enabled ? Good : Dim, row.Enabled ? "on now" : "off now");
            if (m.Options.Count > 0)
            {
                ImGui.SameLine();
                ImGui.TextColored(Dim, string.Join(" · ", m.Options.Where(kv => kv.Value.Count > 0).Select(kv => $"{kv.Key}: {string.Join(", ", kv.Value)}")));
            }

            ImGui.EndGroup();
            ImGui.PopID();
        }
    }

    private void StartEditor(Outfit? o)
    {
        if (o is null)
        {
            var fresh = new Editor { Mods = outfits.CurrentOutfitMods().Select(r => r.Id).ToHashSet(), Name = $"Outfit {DateTime.Now:g}", ProfileId = profiles.Active?.Id };
            fromWorn = false;
            outfits.CurrentLookAsync().ContinueWith(t =>
            {
                if (editor == fresh)
                {
                    fresh.Mods = t.Result.Mods.Select(r => r.Id).ToHashSet();
                    fromWorn = t.Result.FromWornItems;
                }
            }, TaskContinuationOptions.OnlyOnRanToCompletion);
            editor = fresh;
            selectedDesign = null;
            _ = Refresh();
            return;
        }

        selectedDesign = null;
        editor = o is null
            ? null
            : new Editor
            {
                Id = o.Id,
                Name = o.Name,
                Mods = o.Mods.Select(m => m.Mod).ToHashSet(),
                Design = o.DesignId is { } d ? designs.FirstOrDefault(x => x.Id == d) ?? new GlamourerDesign(d, o.DesignName ?? "(design)", null) : null,
                Note = o.Note ?? string.Empty,
                ProfileId = o.ProfileId,
            };
        _ = Refresh();
    }

    private void DrawEditor(Editor e)
    {
        ImGui.TextUnformatted(e.Id == 0 ? "New outfit" : "Edit outfit");
        ImGui.SetNextItemWidth(320);
        ImGui.InputText("Name", ref e.Name, 100);

        ImGui.SetNextItemWidth(320);
        if (ImGui.BeginCombo("Glamourer design", e.Design?.Name ?? "None"))
        {
            if (ImGui.Selectable("None", e.Design is null))
                e.Design = null;
            foreach (var d in designs)
                if (ImGui.Selectable($"{d.Path ?? d.Name}##{d.Id}", e.Design?.Id == d.Id))
                    e.Design = d;
            ImGui.EndCombo();
        }

        if (!glamourer.IsAvailable)
            ImGui.TextColored(Dim, "Glamourer designs appear here when Glamourer is loaded.");
        ImGui.SetNextItemWidth(320);
        ImGui.InputText("Note", ref e.Note, 300);
        if (profiles.Profiles.Count > 0)
        {
            ImGui.SetNextItemWidth(320);
            var owner = profiles.Profiles.FirstOrDefault(p => p.Id == e.ProfileId);
            if (ImGui.BeginCombo("For", owner?.Name ?? "Every character"))
            {
                if (ImGui.Selectable("Every character", e.ProfileId is null))
                    e.ProfileId = null;
                foreach (var p in profiles.Profiles)
                    if (ImGui.Selectable($"{p.Name}##fp{p.Id}", e.ProfileId == p.Id))
                        e.ProfileId = p.Id;
                ImGui.EndCombo();
            }
        }

        ImGui.TextColored(Dim, "Mods in this outfit (their current options are saved). Ticked: in the outfit.");
        if (e.Id == 0)
            ImGui.TextColored(Dim, fromWorn
                ? "Preselected: mods that change the items you are wearing now (from Glamourer)."
                : "Preselected: every clothing and accessory mod that is on (Glamourer could not tell what you are wearing).");
        ImGui.SetNextItemWidth(320);
        ImGui.InputTextWithHint("##modsearch", "Find another mod to add", ref e.Search, 100);

        var save = e.Name.Trim().Length > 0 && e.Mods.Count + (e.Design is null ? 0 : 1) > 0;
        if (!save)
            ImGui.BeginDisabled();
        if (ImGui.Button("Save outfit"))
        {
            var ed = e;
            Run(outfits.SaveAsync(ed.Id, ed.Name, ed.Mods.ToList(), ed.Design, ed.Note.Trim().Length > 0 ? ed.Note.Trim() : null, default, ed.ProfileId)
                .ContinueWith(t => { selected = t.Result; editor = null; }, TaskContinuationOptions.OnlyOnRanToCompletion), "Outfit saved");
        }

        if (!save)
            ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
            editor = null;

        if (!ImGui.BeginChild("##editormods", new Vector2(0, ImGui.GetContentRegionAvail().Y), true))
        {
            ImGui.EndChild();
            return;
        }

        var rows = library.Snapshot.Mods;
        var shown = rows.Where(r => e.Mods.Contains(r.Id)
                                    || (e.Search.Length > 0 && (r.Name.Contains(e.Search, StringComparison.OrdinalIgnoreCase) || categories.MatchesText(r.Id, e.Search))))
            .OrderByDescending(r => e.Mods.Contains(r.Id)).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Take(200);
        foreach (var r in shown)
        {
            var on = e.Mods.Contains(r.Id);
            if (ImGui.Checkbox($"{r.Name}##e{r.Id.Directory}", ref on))
            {
                if (on) e.Mods.Add(r.Id);
                else e.Mods.Remove(r.Id);
            }

            ImGui.SameLine();
            ImGui.TextColored(Dim, string.Join(", ", categories.MostSpecificPrimary(r.Id).Select(c => categories.NameOf(c.CategoryKey))));
        }

        ImGui.EndChild();
    }

    private async Task PreparePlan(Outfit o)
    {
        try
        {
            pendingPlan = await outfits.PlanAsync(o).ConfigureAwait(false);
            keepEnabled = [];
        }
        catch (Exception ex)
        {
            Say(ex.Message, true);
        }
    }

    private void DrawApplyPopup()
    {
        if (pendingPlan is not null && !ImGui.IsPopupOpen(ApplyPopup))
            ImGui.OpenPopup(ApplyPopup);
        if (!ImGui.BeginPopupModal(ApplyPopup, ImGuiWindowFlags.AlwaysAutoResize))
            return;
        if (pendingPlan is not { } plan)
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        ImGui.TextUnformatted($"Apply \"{plan.Outfit.Name}\" to collection \"{plan.Collection.Name}\"?");
        var fixedChanges = plan.Changes.Where(c => !c.Optional).ToList();
        var optional = plan.Changes.Where(c => c.Optional).ToList();
        if (fixedChanges.Count == 0 && optional.Count == 0 && !plan.AppliesDesign)
            ImGui.TextColored(Good, "Everything is already as this outfit wants it.");

        if (ImGui.BeginChild("##plan", new Vector2(560, Math.Min(380, 60 + (fixedChanges.Count + optional.Count) * 24f)), true))
        {
            foreach (var c in fixedChanges)
                ImGui.TextColored(c.Kind == ChangeKind.Enable ? Good : Dim, $"{c.Name}: {c.Detail}");
            if (optional.Count > 0)
            {
                ImGui.Separator();
                ImGui.TextColored(Warn, "Mods that change the same files as this outfit (untick to keep one on; the outfit's mods are then raised above it):");
                foreach (var c in optional)
                {
                    var off = !keepEnabled.Contains(c.Mod);
                    if (ImGui.Checkbox($"Switch off {c.Name}##k{c.Mod.Directory}", ref off))
                    {
                        if (off) keepEnabled.Remove(c.Mod);
                        else keepEnabled.Add(c.Mod);
                    }
                }
            }
        }

        ImGui.EndChild();
        foreach (var m in plan.Missing)
            ImGui.TextColored(Bad, $"Not installed, skipped: {m.Name}");
        if (plan.AppliesDesign)
            ImGui.TextColored(glamourer.IsAvailable ? Dim : Warn, glamourer.IsAvailable
                ? $"Glamourer: applies \"{plan.Outfit.DesignName}\". Your current look is saved first, so Undo restores it exactly."
                : $"Glamourer is not available: the design \"{plan.Outfit.DesignName}\" will be skipped.");
        foreach (var w in plan.Warnings ?? [])
            ImGui.TextColored(Warn, w);
        ImGui.TextColored(Dim, "Your character is redrawn afterwards. Mods outside clothing and accessories are not touched.");
        ImGui.TextColored(Dim, "Smart Priority then makes the outfit's mods win over other enabled mods where that is straightforward; anything that needs a decision is listed, not changed.");

        if (ImGui.Button("Apply"))
        {
            var keep = keepEnabled.ToHashSet();
            Run(outfits.ApplyAsync(plan, keep).ContinueWith(t => Report(t.Result, "Applied"), TaskContinuationOptions.OnlyOnRanToCompletion), null);
            pendingPlan = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            pendingPlan = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    private void DrawDeletePopup()
    {
        if (pendingDelete is not null && !ImGui.IsPopupOpen(DeletePopup))
            ImGui.OpenPopup(DeletePopup);
        if (!ImGui.BeginPopupModal(DeletePopup, ImGuiWindowFlags.AlwaysAutoResize))
            return;
        var o = outfits.Outfits.FirstOrDefault(x => x.Id == pendingDelete);
        ImGui.TextUnformatted($"Delete the outfit \"{o?.Name}\"?");
        ImGui.TextColored(Dim, "Only the outfit is deleted. Mods and Glamourer designs are not touched.");
        if (ImGui.Button("Delete") && o is not null)
        {
            Run(outfits.DeleteAsync(o.Id), "Outfit deleted");
            selected = null;
            pendingDelete = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            pendingDelete = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    private void Report(ApplyOutcome r, string what)
        => Say(r.Problems.Count == 0 ? $"{what}: {r.Applied} changes." : $"{what} with problems: {string.Join("; ", r.Problems)}", r.Problems.Count > 0);

    private void Run(Task task, string? success)
    {
        message = null;
        task.ContinueWith(t =>
        {
            if (t.IsFaulted)
                Say(t.Exception?.GetBaseException().Message ?? "Failed.", true);
            else if (success is not null)
                Say(success, false);
        }, TaskScheduler.Default);
    }

    private void Say(string text, bool error)
    {
        message = text;
        messageIsError = error;
    }
}
