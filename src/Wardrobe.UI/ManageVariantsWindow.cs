using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Automation;
using Wardrobe.Core.Outfits;
using Wardrobe.Core.Profiles;

namespace Wardrobe.UI;

/// <summary>
/// "Manage Variants": one outfit family's variants — rename, reorder (drag or arrows), set the default, edit, duplicate, add existing
/// outfits, turn a variant back into a standalone outfit, delete a variant or the whole family (confirmed). Without a family it lists the
/// families and name-based suggestions, which are only grouped when the user says so. Choosing or reordering variants never applies an outfit.
/// </summary>
public sealed class ManageVariantsWindow : Window
{
    private const string DeletePopup = "Delete?###wardrobeVariantDelete";
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);
    private static readonly Vector4 Warn = new(1f, 0.75f, 0.3f, 1f);
    private static readonly Vector4 Bad = new(1f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 Good = new(0.45f, 0.85f, 0.45f, 1f);
    private static readonly Vector4 Bolt = new(1f, 0.85f, 0.35f, 1f);
    private static readonly Vector4 Star = new(1f, 0.82f, 0.3f, 1f);
    private static readonly Vector4 ImageBg = new(0.09f, 0.09f, 0.11f, 1f);

    private readonly OutfitFamilies families;
    private readonly OutfitService outfits;
    private readonly AutomationService automation;
    private readonly OutfitPictures pictures;
    private float rowHeight; // of the variant rows, as last drawn
    private readonly SaveOutfitWindow saveWindow;
    private readonly OutfitDeleter deleter;
    private readonly ProfileService profiles;

    private long? familyId;
    private long? renamingId;
    private string renameText = string.Empty;
    private string familyName = string.Empty;
    private string familyCategory = string.Empty;
    private string addSearch = string.Empty;
    private HashSet<long> toAdd = [];
    private (IReadOnlyList<long> Ids, string What)? pendingDelete;
    private string? message;
    private bool messageIsError;

    public ManageVariantsWindow(OutfitFamilies families, OutfitService outfits, AutomationService automation, OutfitPictures pictures,
        SaveOutfitWindow saveWindow, OutfitDeleter deleter, ProfileService profiles)
        : base("Manage Variants###WardrobeVariants")
    {
        this.families = families;
        this.outfits = outfits;
        this.automation = automation;
        this.pictures = pictures;
        this.saveWindow = saveWindow;
        this.deleter = deleter;
        this.profiles = profiles;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(560, 420), MaximumSize = new Vector2(3000, 3000) };
        Size = new Vector2(720, 680);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>Opens a family (null: the list of families and suggestions).</summary>
    public void Open(long? family)
    {
        familyId = family;
        renamingId = null;
        toAdd = [];
        addSearch = string.Empty;
        message = null;
        if (family is { } id && families.Find(id) is { } f)
        {
            familyName = f.Name;
            familyCategory = f.Category ?? string.Empty;
        }

        IsOpen = true;
        BringToFront();
    }

    /// <summary>The variant's name as the dropdown shows it: the family's name is left out ("Autumn Vibes - Outdoor" → "Outdoor").</summary>
    public static string Label(OutfitFamily family, Outfit o)
    {
        var n = o.Name.Trim();
        if (n.Length > family.Name.Length && n.StartsWith(family.Name, StringComparison.OrdinalIgnoreCase))
        {
            var rest = n[family.Name.Length..].Trim().TrimStart('-', '–', ':', '|', '(', '[').TrimEnd(')', ']').Trim();
            if (rest.Length > 0)
                return rest;
        }

        return n;
    }

    /// <summary>Copies an outfit as a new variant of its family (or makes the family) and opens the copy in the editor.</summary>
    public async Task<long> DuplicateAsVariantAsync(Outfit o)
    {
        var now = DateTimeOffset.UtcNow;
        var copy = o with { Id = 0, Name = $"{o.Name} (variant)", CreatedAt = now, UpdatedAt = now, Favourite = false };
        var id = await outfits.SaveOutfitAsync(copy).ConfigureAwait(false);
        await families.AddAsync(o, [id]).ConfigureAwait(false);
        return id;
    }

    public override void Draw()
    {
        if (message is not null)
            ImGui.TextColored(messageIsError ? Bad : Good, message);
        if (familyId is { } id && families.Find(id) is { } f)
            DrawFamily(f);
        else
            DrawOverview();
        DrawDeletePopup();
    }

    // ───────────── One family ─────────────

    private void DrawFamily(OutfitFamily f)
    {
        var scale = ImGuiHelpers.GlobalScale;
        WindowName = $"Manage Variants: {f.Name}###WardrobeVariants";
        ImGui.SetNextItemWidth(260 * scale);
        if (ImGui.InputText("Family name", ref familyName, 80, ImGuiInputTextFlags.EnterReturnsTrue) || (ImGui.IsItemDeactivatedAfterEdit() && familyName != f.Name))
            Run(families.RenameAsync(f.Id, familyName), "Family renamed");
        ImGui.SetNextItemWidth(260 * scale);
        if (ImGui.BeginCombo("Category", string.IsNullOrEmpty(f.Category) ? "Same as the shown variant" : f.Category))
        {
            if (ImGui.Selectable("Same as the shown variant", f.Category is null))
                Run(families.SetCategoryAsync(f.Id, null), null);
            foreach (var c in outfits.Categories())
                if (ImGui.Selectable(c, c == f.Category))
                    Run(families.SetCategoryAsync(f.Id, c), null);
            ImGui.EndCombo();
        }

        // The same star as on the card: the family's or any variant's own (of the current character).
        var mineNow = outfits.VisibleOutfits().Where(o => f.Variants.Contains(o.Id)).ToList();
        var fav = f.Favourite || mineNow.Any(v => v.Favourite);
        if (ImGui.Checkbox("Favourite family", ref fav))
            Run(FamilyStars.SetAsync(families, outfits, f, mineNow, fav), null);

        ImGui.Separator();
        ImGui.TextColored(Dim, "Drag a row (or use the arrows) to reorder. Choosing a variant here or on the card never puts it on.");
        var variants = f.Variants.Select(v => outfits.Outfits.FirstOrDefault(o => o.Id == v)).OfType<Outfit>().ToList();
        var shown = outfits.VisibleOutfits().Select(o => o.Id).ToHashSet(); // the current character's outfits
        var thumb = new Vector2(42 * scale, 56 * scale);
        for (var i = 0; i < variants.Count; i++)
        {
            var o = variants[i];
            ImGui.PushID($"variant{o.Id}");
            var start = ImGui.GetCursorScreenPos();
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(start, start + thumb, ImGui.GetColorU32(ImageBg), 3 * scale);
            if (pictures.Get(o) is { } tex)
            {
                var (offset, size) = GalleryLayout.Fit(tex.Width, tex.Height, thumb);
                draw.AddImage(tex.Handle, start + offset, start + offset + size);
            }

            // The thumbnail is the drag handle.
            ImGui.InvisibleButton("##drag", thumb);
            if (ImGui.IsItemActive() && !ImGui.IsItemHovered())
            {
                var y = ImGui.GetMousePos().Y; // only a pointer above or below the row moves it, not one beside it
                var to = y < start.Y - ImGui.GetStyle().ItemSpacing.Y ? i - 1 : y > start.Y + Math.Max(rowHeight, thumb.Y) ? i + 1 : i;
                if (to != i && to >= 0 && to < variants.Count)
                {
                    Run(families.ReorderAsync(f.Id, i, to), null);
                    ImGui.ResetMouseDragDelta();
                }
            }

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Drag to reorder");
            ImGui.SameLine();
            ImGui.BeginGroup();
            if (renamingId == o.Id)
            {
                ImGui.SetNextItemWidth(220 * scale);
                if (ImGui.InputText("##rename", ref renameText, 100, ImGuiInputTextFlags.EnterReturnsTrue) && renameText.Trim().Length > 0)
                {
                    renamingId = null;
                    Run(outfits.SaveOutfitAsync(o with { Name = renameText.Trim(), UpdatedAt = DateTimeOffset.UtcNow }), "Variant renamed");
                }
            }
            else
                ImGui.TextUnformatted(o.Name);

            var marks = new List<string>();
            if (o.Id == f.DefaultId)
                marks.Add("default");
            // Only a dropdown choice is certain to be on the card: without one, the card shows the worn variant before the default.
            if (o.Id == f.SelectedId)
                marks.Add("chosen on the card");
            if (!shown.Contains(o.Id) && o.ProfileId is { } pid)
                marks.Add($"{profiles.Profiles.FirstOrDefault(p => p.Id == pid)?.Name ?? "another character"}'s");
            ImGui.TextColored(Dim, string.Join(" · ", marks));
            if (automation.RulesFor(o.Id) is { Count: > 0 } rules)
            {
                ImGui.SameLine();
                ImGui.TextColored(rules.Any(r => r.Enabled) ? Bolt : Dim, "automated");
            }

            ImGui.EndGroup();

            ImGui.SameLine(MathF.Max(ImGui.GetCursorPosX(), ImGui.GetContentRegionMax().X - 330 * scale));
            ImGui.BeginGroup();
            if (ImGui.ArrowButton("##up", ImGuiDir.Up) && i > 0)
                Run(families.ReorderAsync(f.Id, i, i - 1), null);
            ImGui.SameLine();
            if (ImGui.ArrowButton("##down", ImGuiDir.Down) && i < variants.Count - 1)
                Run(families.ReorderAsync(f.Id, i, i + 1), null);
            ImGui.SameLine();
            if (o.Id == f.DefaultId)
                ImGui.BeginDisabled();
            if (ImGui.Button("Default"))
                Run(families.SetDefaultAsync(f.Id, o.Id), $"\"{o.Name}\" is the default variant");
            if (o.Id == f.DefaultId)
                ImGui.EndDisabled();
            ImGui.SameLine();
            if (ImGui.Button("Rename"))
            {
                renamingId = o.Id;
                renameText = o.Name;
            }

            ImGui.SameLine();
            if (ImGui.Button("Edit"))
                saveWindow.Open(o);
            if (ImGui.Button("Duplicate"))
                Run(DuplicateAsVariantAsync(o), "Variant duplicated");
            ImGui.SameLine();
            if (ImGui.Button("Make Standalone"))
                Run(FamilyStars.MakeStandaloneAsync(families, outfits, o.Id), $"\"{o.Name}\" is a standalone outfit again");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Takes it out of the family. The outfit itself is kept as it is.");
            ImGui.SameLine();
            if (ImGui.Button("Delete"))
                pendingDelete = ([o.Id], $"the variant \"{o.Name}\"");
            ImGui.EndGroup();
            ImGui.Separator();
            rowHeight = ImGui.GetCursorScreenPos().Y - start.Y;
            ImGui.PopID();
        }

        DrawAddExisting(f);

        ImGui.Spacing();
        if (ImGui.Button("Ungroup Family"))
        {
            Run(FamilyStars.UngroupAsync(families, outfits, f), "Every variant is a standalone outfit again");
            familyId = null;
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Removes the family only. Every variant stays as an ordinary outfit.");
        ImGui.SameLine();
        ImGui.PushStyleColor(ImGuiCol.Text, Bad);
        if (ImGui.Button("Delete Whole Family…"))
        {
            // Only the current character's variants (as on the card); another profile's variants stay.
            var visible = outfits.VisibleOutfits().Select(o => o.Id).ToHashSet();
            var mine = variants.Where(v => visible.Contains(v.Id)).Select(v => v.Id).ToList();
            var others = variants.Count - mine.Count;
            pendingDelete = (mine, others == 0
                ? $"the family \"{f.Name}\" and all {mine.Count} of its outfits"
                : $"this character's {mine.Count} outfit(s) of \"{f.Name}\" ({others} of another character profile stay)");
        }
        ImGui.PopStyleColor();
    }

    private void DrawAddExisting(OutfitFamily f)
    {
        if (!ImGui.CollapsingHeader("Add Existing Outfits as Variants"))
            return;
        ImGui.TextColored(Dim, "For outfits you saved before families existed. Outfits in another family move here.");
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##addsearch", "Search outfits", ref addSearch, 100);
        var candidates = OutfitGallery.Apply(outfits.VisibleOutfits().Where(o => !f.Variants.Contains(o.Id)), new GalleryQuery(addSearch, FavouritesFirst: false));
        if (ImGui.BeginChild("##addlist", new Vector2(0, 180 * ImGuiHelpers.GlobalScale), true))
            foreach (var o in candidates)
            {
                var on = toAdd.Contains(o.Id);
                var other = families.FamilyOf(o.Id);
                if (ImGui.Checkbox($"{o.Name}{(other is null ? "" : $"  (in {other.Name})")}##a{o.Id}", ref on))
                {
                    if (on) toAdd.Add(o.Id);
                    else toAdd.Remove(o.Id);
                }
            }

        ImGui.EndChild();
        var chosen = toAdd.Where(id => outfits.Outfits.Any(o => o.Id == id)).ToList();
        if (chosen.Count == 0)
            ImGui.BeginDisabled();
        if (ImGui.Button($"Add {chosen.Count} as Variant(s)") && outfits.Outfits.FirstOrDefault(o => o.Id == f.Variants[0]) is { } anchor)
        {
            Run(families.AddAsync(anchor, chosen), $"Added {chosen.Count} variant(s)");
            toAdd = [];
        }

        if (chosen.Count == 0)
            ImGui.EndDisabled();
    }

    // ───────────── Overview ─────────────

    private void DrawOverview()
    {
        WindowName = "Outfit Families###WardrobeVariants";
        var all = families.All;
        ImGui.TextUnformatted("Outfit families");
        ImGui.TextColored(Dim, "A family shows several variants of an outfit on one card. Right-click an outfit's picture to add variants.");
        if (all.Count == 0)
            ImGui.TextColored(Dim, "No families yet.");
        foreach (var f in all)
        {
            ImGui.PushID($"family{f.Id}");
            if (ImGui.Button("Manage"))
                Open(f.Id);
            ImGui.SameLine();
            ImGui.TextUnformatted($"{f.Name}  ({f.Variants.Count} variant{(f.Variants.Count == 1 ? "" : "s")})");
            ImGui.PopID();
        }

        ImGui.Separator();
        ImGui.TextUnformatted("Suggestions");
        ImGui.TextColored(Dim, "Outfits whose names look like variants of each other. Nothing is grouped unless you choose to.");
        var suggestions = OutfitFamilies.Suggest(outfits.VisibleOutfits(), all);
        if (suggestions.Count == 0)
            ImGui.TextColored(Dim, "No suggestions.");
        foreach (var (name, list) in suggestions)
        {
            ImGui.PushID($"suggest{list[0].Id}"); // two suggestions can have the same name
            if (ImGui.Button("Make Family"))
                Run(families.CreateAsync(name, list.Select(o => o.Id).ToList(), list[0].Category), $"Made the family \"{name}\"");
            ImGui.SameLine();
            ImGui.TextUnformatted($"{name}: {string.Join(", ", list.Select(o => o.Name))}");
            ImGui.PopID();
        }
    }

    // ───────────── Delete ─────────────

    private void DrawDeletePopup()
    {
        if (pendingDelete is not null && !ImGui.IsPopupOpen(DeletePopup))
            ImGui.OpenPopup(DeletePopup);
        if (!ImGui.BeginPopupModal(DeletePopup, ImGuiWindowFlags.AlwaysAutoResize))
            return;
        if (pendingDelete is { } d)
        {
            ImGui.TextUnformatted($"Delete {d.What}?");
            ImGui.TextColored(Dim, "Only the outfits (and Wardrobe's copies of their pictures) are deleted, with their automation.");
            ImGui.TextColored(Dim, "No mod is uninstalled, no Glamourer design is deleted, and your current appearance does not change.");
            var automated = d.Ids.Count(id => automation.RulesFor(id).Count > 0);
            if (automated > 0)
                ImGui.TextColored(Warn, $"{automated} of them have automation, which is removed too.");
            if (ImGui.Button("Delete"))
            {
                Run(deleter.DeleteAsync(d.Ids), "Deleted");
                pendingDelete = null;
                ImGui.CloseCurrentPopup();
            }

            ImGui.SameLine();
        }

        if (ImGui.Button("Cancel"))
        {
            pendingDelete = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    private void Run(Task task, string? success)
        => task.ContinueWith(t =>
        {
            if (t.IsFaulted)
            {
                message = t.Exception?.GetBaseException().Message ?? "Something went wrong.";
                messageIsError = true;
            }
            else if (success is not null)
            {
                message = success;
                messageIsError = false;
            }
        }, TaskScheduler.Default);
}
