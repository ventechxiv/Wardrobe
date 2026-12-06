using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;
using Wardrobe.Core.Classification;
using Wardrobe.Core.Library;

namespace Wardrobe.UI;

/// <summary>
/// Edits one mod's categories and tags. Every change is a stored user correction that survives rescans;
/// "Reset to automatic" removes them all. Nothing here touches Penumbra or the mod's files.
/// </summary>
public sealed class CorrectionWindow : Window
{
    private static readonly Vector4 Good = new(0.45f, 0.85f, 0.45f, 1f);
    private static readonly Vector4 Warn = new(1f, 0.75f, 0.3f, 1f);
    private static readonly Vector4 Bad = new(1f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);
    private static readonly Vector4 User = new(0.55f, 0.75f, 1f, 1f);

    private readonly CategoryIndex index;
    private readonly ModCorrections corrections;

    private ModId? mod;
    private string modName = string.Empty;
    private string newTag = string.Empty;
    private string categoryFilter = string.Empty;
    private Task pending = Task.CompletedTask;

    public CorrectionWindow(CategoryIndex index, ModCorrections corrections)
        : base("Edit categories###WardrobeCorrections")
    {
        this.index = index;
        this.corrections = corrections;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(380, 420), MaximumSize = new Vector2(2000, 3000) };
    }

    public void Open(ModId target, string name)
    {
        mod = target;
        modName = name;
        newTag = string.Empty;
        categoryFilter = string.Empty;
        WindowName = $"Edit: {name}###WardrobeCorrections";
        IsOpen = true;
        BringToFront();
    }

    public override void Draw()
    {
        if (mod is not { } id)
        {
            ImGui.TextColored(Dim, "Right-click a mod in the list and choose \"Edit categories & tags\".");
            return;
        }

        var busy = !pending.IsCompleted;
        var edits = index.EditsFor(id);

        ImGui.TextUnformatted(modName);
        if (index.ReviewReason(id) is { } reason)
            ImGui.TextColored(Warn, $"Needs review: {reason}");
        else if (edits.ReviewedAt is { } at)
            ImGui.TextColored(Dim, $"Reviewed {at.LocalDateTime:g}");
        if (corrections.LastError is { } err)
            ImGui.TextColored(Bad, err);

        if (busy)
            ImGui.BeginDisabled();

        var reviewed = edits.ReviewedAt is not null;
        if (ImGui.Checkbox("Reviewed (categories are right)", ref reviewed))
            Do(corrections.SetReviewedAsync(id, reviewed));
        ImGui.SameLine();
        if (edits.IsEmpty)
            ImGui.BeginDisabled();
        if (ImGui.Button("Reset to automatic"))
            Do(corrections.ResetAsync(id));
        if (edits.IsEmpty)
            ImGui.EndDisabled();

        ImGui.Separator();
        DrawTags(id);
        ImGui.Separator();
        DrawCategories(id);

        if (busy)
            ImGui.EndDisabled();
    }

    private void DrawTags(ModId id)
    {
        ImGui.TextUnformatted("Tags");
        var auto = index.AutoTagsFor(id);
        var edits = index.EditsFor(id).Tags;
        var all = auto.Select(t => t.Tag).Concat(edits.Select(e => e.Tag)).Distinct().Order(StringComparer.Ordinal).ToList();
        if (all.Count == 0)
            ImGui.TextColored(Dim, "    none");

        // Long tag lists scroll inside their own box so the categories below stay on screen:
        // at most 8 rows or a third of the remaining height, whichever is larger.
        var row = ImGui.GetFrameHeightWithSpacing();
        var maxHeight = MathF.Max(row * 8, ImGui.GetContentRegionAvail().Y / 3);
        var listHeight = MathF.Min(all.Count * row + ImGui.GetStyle().WindowPadding.Y * 2, maxHeight);
        var scrolling = all.Count > 0 && ImGui.BeginChild("##taglist", new Vector2(0, listHeight), true);
        if (all.Count > 0 && !scrolling)
        {
            ImGui.EndChild();
            all.Clear();
        }

        foreach (var tag in all)
        {
            var isAuto = auto.Any(t => t.Tag == tag);
            var edit = edits.FirstOrDefault(e => e.Tag == tag);
            var on = edit?.Include ?? isAuto;
            if (ImGui.Checkbox($"{tag}##tag_{tag}", ref on))
                Do(corrections.SetTagAsync(id, tag, on));
            ImGui.SameLine();
            if (edit is null)
                ImGui.TextColored(Dim, "(mentioned by the mod)");
            else if (edit.Include)
                ImGui.TextColored(User, "(added by you)");
            else
                ImGui.TextColored(User, "(hidden by you)");
        }

        if (scrolling)
            ImGui.EndChild();

        ImGui.SetNextItemWidth(200);
        var submit = ImGui.InputTextWithHint("##newtag", "new tag, e.g. favourite", ref newTag, 64, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        if ((ImGui.Button("Add tag") || submit) && newTag.Trim().Length > 0)
        {
            Do(corrections.SetTagAsync(id, newTag, true));
            newTag = string.Empty;
        }
    }

    private void DrawCategories(ModId id)
    {
        ImGui.TextUnformatted("Categories");
        ImGui.TextColored(Dim, "Ticked = shown under that category. Your changes are kept when the library is rescanned.");
        ImGui.SetNextItemWidth(200);
        ImGui.InputTextWithHint("##catfilter", "find a category", ref categoryFilter, 64);

        var autoPrimary = index.AutoClaimsFor(id).Where(c => c.IsPrimary).Select(c => c.CategoryKey).ToHashSet();
        var effective = index.PrimaryFor(id).Select(c => c.CategoryKey).ToHashSet();
        var edits = index.EditsFor(id).Categories.ToDictionary(e => e.CategoryKey, e => e.Include);

        if (!ImGui.BeginChild("##cattree", new Vector2(0, ImGui.GetContentRegionAvail().Y), true))
        {
            ImGui.EndChild();
            return;
        }

        var defs = index.Categories;
        var children = defs.Where(d => d.ParentKey is not null).ToLookup(d => d.ParentKey!);
        var filtering = categoryFilter.Trim().Length > 0;

        bool Visible(CategoryDefinition d)
            => !filtering
               || d.Name.Contains(categoryFilter.Trim(), StringComparison.OrdinalIgnoreCase)
               || children[d.Key].Any(Visible);

        void Node(CategoryDefinition def, int depth)
        {
            if (!Visible(def))
                return;
            ImGui.Indent(depth * 14f);
            var on = effective.Contains(def.Key);
            if (ImGui.Checkbox($"{def.Name}##c_{def.Key}", ref on))
                Do(corrections.SetCategoryAsync(id, def.Key, on));
            if (edits.TryGetValue(def.Key, out var include))
            {
                ImGui.SameLine();
                ImGui.TextColored(User, include ? "(added by you)" : "(removed by you)");
            }
            else if (autoPrimary.Contains(def.Key))
            {
                ImGui.SameLine();
                ImGui.TextColored(Good, "(automatic)");
            }

            ImGui.Unindent(depth * 14f);
            foreach (var child in children[def.Key])
                Node(child, depth + 1);
        }

        ImGui.PushID(id.Directory);
        foreach (var top in defs.Where(d => d.ParentKey is null))
        {
            if (!Visible(top))
                continue;
            var hasAny = effective.Any(k => Taxonomy.SelfAndAncestors(k).Contains(top.Key));
            ImGui.SetNextItemOpen(hasAny || filtering, ImGuiCond.Appearing);
            if (filtering)
                ImGui.SetNextItemOpen(true);
            if (ImGui.TreeNode($"{top.Name}##g_{top.Key}"))
            {
                Node(top, 0);
                ImGui.TreePop();
            }
        }

        ImGui.PopID();
        ImGui.EndChild();
    }

    private void Do(Task task) => pending = task;
}
