using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Outfits;

namespace Wardrobe.UI;

/// <summary>Outfit families on the Outfits tab: the card's variant dropdown, the variant actions in the picture menu, and the view toggle.</summary>
public sealed partial class OutfitsTab
{
    private const string AddExistingPopup = "Add existing outfits as variants###wardrobeAddVariants";

    private Outfit? addExistingAnchor;
    private string addExistingSearch = string.Empty;
    private HashSet<long> addExistingChosen = [];

    /// <summary>The compact "[Outdoor ▼]" dropdown. Choosing a variant only changes what the card shows and acts on; it never wears it.</summary>
    private void DrawVariantCombo(GalleryEntry entry, float width)
    {
        if (entry.Family is not { } f)
            return;
        ImGui.SetNextItemWidth(width);
        var preview = Fit(entry.Shown.Name, width - ImGui.GetFrameHeight() - ImGui.GetStyle().FramePadding.X * 2);
        if (!ImGui.BeginCombo("##variant", preview))
        {
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"{entry.Shown.Name}\n{f.Name}: {entry.Variants.Count} variants. Choosing one shows it here; Wear This puts it on.");
            return;
        }

        foreach (var v in entry.Variants)
        {
            var label = v.Name;
            var notes = new List<string>();
            if (v.Id == f.DefaultId)
                notes.Add("default");
            if (applied.Contains(v.Id))
                notes.Add("worn");
            if (automation.RulesFor(v.Id).Any(r => r.Enabled))
                notes.Add("automated");
            if (ImGui.Selectable($"{label}{(notes.Count > 0 ? $"  ({string.Join(", ", notes)})" : "")}##v{v.Id}", v.Id == entry.Shown.Id))
                Run(families.SelectAsync(f.Id, v.Id), null);
        }

        ImGui.Separator();
        if (ImGui.Selectable("Manage Variants…"))
            variantsWindow.Open(f.Id);
        ImGui.EndCombo();
    }

    /// <summary>
    /// The family card's star: on stars the family; off clears the family and its variants' own stars, since any of them keeps the
    /// card starred.
    /// </summary>
    private async Task ToggleFamilyFavouriteAsync(GalleryEntry entry, OutfitFamily family)
    {
        var on = !entry.Favourite;
        await families.SetFavouriteAsync(family.Id, on).ConfigureAwait(false);
        if (!on)
            foreach (var v in entry.Variants.Where(v => v.Favourite))
                await outfits.SetFavouriteAsync(v.Id, false).ConfigureAwait(false);
    }

    private void RequestDelete(GalleryEntry entry)
    {
        pendingDelete = entry.Shown.Id;
        pendingDeleteFamily = entry.HasVariants ? entry.Family!.Id : null;
    }

    /// <summary>Variant actions in the picture's right-click menu.</summary>
    private void DrawVariantMenu(GalleryEntry entry)
    {
        var o = entry.Shown;
        var family = entry.Family ?? families.FamilyOf(o.Id);
        ImGui.Separator();
        if (ImGui.MenuItem("Add Variant from Current Look…"))
        {
            variantAnchor = o;
            saveWindow.Open(null);
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"Saves what you are wearing now as a new variant of \"{family?.Name ?? o.Name}\".");
        if (ImGui.MenuItem("Duplicate as Variant"))
            Run(variantsWindow.DuplicateAsVariantAsync(o).ContinueWith(t => openEditor = () =>
            {
                if (outfits.Outfits.FirstOrDefault(x => x.Id == t.Result) is { } copy)
                    saveWindow.Open(copy);
            }, TaskContinuationOptions.OnlyOnRanToCompletion), "Duplicated as a new variant");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Copies this outfit (mods, look and picture, not its automation) as a new variant and opens it for editing.");
        if (ImGui.MenuItem("Add Existing Outfit as Variant…"))
        {
            addExistingAnchor = o;
            addExistingSearch = string.Empty;
            addExistingChosen = [];
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Groups outfits you already saved under this card, e.g. an indoor and an outdoor version.");

        if (family is not null)
        {
            if (ImGui.MenuItem("Manage Variants…"))
                variantsWindow.Open(family.Id);
            if (ImGui.MenuItem("Set as Default Variant", false, family.DefaultId != o.Id))
                Run(families.SetDefaultAsync(family.Id, o.Id), $"\"{o.Name}\" is the default variant");
        }

        var others = families.All.Where(x => x.Id != family?.Id).ToList();
        if (ImGui.BeginMenu("Move to Outfit Family", others.Count > 0 || family is not null))
        {
            foreach (var x in others)
                if (ImGui.MenuItem($"{x.Name}##mv{x.Id}"))
                    Run(families.MoveAsync(o.Id, x.Id), $"\"{o.Name}\" is now a variant of \"{x.Name}\"");
            if (family is not null)
            {
                if (others.Count > 0)
                    ImGui.Separator();
                if (ImGui.MenuItem("Make Standalone Outfit"))
                    Run(families.MoveAsync(o.Id, null), $"\"{o.Name}\" is a standalone outfit again");
            }

            ImGui.EndMenu();
        }
    }

    /// <summary>"Add Existing Outfit as Variant": tick outfits to group under the card's outfit.</summary>
    private void DrawAddExistingPopup()
    {
        if (addExistingAnchor is not null && !ImGui.IsPopupOpen(AddExistingPopup))
            ImGui.OpenPopup(AddExistingPopup);
        if (!ImGui.BeginPopupModal(AddExistingPopup, ImGuiWindowFlags.AlwaysAutoResize))
            return;
        var anchor = addExistingAnchor;
        if (anchor is null)
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        var scale = ImGuiHelpers.GlobalScale;
        var family = families.FamilyOf(anchor.Id);
        ImGui.TextUnformatted($"Add variants to \"{family?.Name ?? anchor.Name}\"");
        ImGui.TextColored(Dim, "Each outfit stays as it is (mods, look, picture, automation); the card just groups them.");
        ImGui.TextColored(Dim, "Outfits in another family move here.");
        ImGui.SetNextItemWidth(420 * scale);
        ImGui.InputTextWithHint("##addvariantsearch", "Search outfits", ref addExistingSearch, 100);
        var candidates = OutfitGallery.Apply(outfits.VisibleOutfits().Where(x => x.Id != anchor.Id && family?.Variants.Contains(x.Id) != true),
            new GalleryQuery(addExistingSearch));
        if (ImGui.BeginChild("##addvariantlist", new Vector2(420 * scale, 240 * scale), true))
        {
            if (candidates.Count == 0)
                ImGui.TextColored(Dim, "No other outfits.");
            foreach (var c in candidates)
            {
                var on = addExistingChosen.Contains(c.Id);
                var other = families.FamilyOf(c.Id);
                if (ImGui.Checkbox($"{c.Name}{(other is null ? "" : $"  (in {other.Name})")}##ae{c.Id}", ref on))
                {
                    if (on) addExistingChosen.Add(c.Id);
                    else addExistingChosen.Remove(c.Id);
                }
            }
        }

        ImGui.EndChild();
        var chosen = addExistingChosen.Where(id => outfits.Outfits.Any(x => x.Id == id)).ToList();
        if (chosen.Count == 0)
            ImGui.BeginDisabled();
        if (ImGui.Button($"Add {chosen.Count} as Variant(s)"))
        {
            Run(families.AddAsync(anchor, chosen), $"Added {chosen.Count} variant(s)");
            addExistingAnchor = null;
            ImGui.CloseCurrentPopup();
        }

        if (chosen.Count == 0)
            ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            addExistingAnchor = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    /// <summary>Grouped (one card per family) or Expanded (every variant on its own card), and the families list.</summary>
    private void DrawFamilyToggle()
    {
        if (ImGui.Checkbox("Group variants", ref groupedView))
            SetPrefs(prefs with { Expanded = !groupedView });
        groupedView = !prefs.Expanded;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("On: one card per outfit family with a variant dropdown. Off: every variant on its own card.");
        Flow(ButtonWidth("Families…"));
        if (ImGui.Button("Families…"))
            variantsWindow.Open(null);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Your outfit families, and suggestions for outfits whose names look like variants of each other.");
    }

    private bool groupedView = true;
}
