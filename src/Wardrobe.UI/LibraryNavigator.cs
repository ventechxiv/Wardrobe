using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Imports;
using Wardrobe.Core.Library;

namespace Wardrobe.UI;

/// <summary>
/// The All Mods tab's navigation: a compact sidebar (Library, nine categories, Management) with sub-categories as filter buttons
/// above the gallery, or an optional collapsible tree; breadcrumb, pins, hide-empty, resizable width. Counts are unique mods,
/// cached and rebuilt only when mods, classification, the search or import dates change. Preferences are saved in Wardrobe's
/// settings table. Navigation groups the stored categories; the only change it makes is creating or deleting the user's own categories
/// ("New category" below the list and on a category's right-click menu).
/// </summary>
public sealed class LibraryNavigator
{
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);
    private static readonly Vector4 Warn = new(1f, 0.75f, 0.3f, 1f);

    private readonly CategoryIndex categories;
    private readonly ModLibraryService library;
    private readonly IModEngine engine;
    private readonly ISettingsStore settings;
    private readonly CustomCategories custom;

    private string newName = string.Empty;
    private string? newParent;
    private bool openNew;
    private volatile bool closeNew;
    private string? deleteKey;
    private bool openDelete;
    private Task? categoryTask;

    private NavigationPreferences prefs = new();
    private Task? loadingPrefs;
    private bool prefsLoaded;

    private IReadOnlyList<Contracts.Library.CategoryDefinition>? navFor;
    private LibraryNavigation nav = LibraryNavigation.Build([]);

    private int categoriesVersion;
    private object? countsKey;
    private NavigationCounts? counts;

    private LibrarySnapshot? importsFor;
    private Task<EngineResult<IReadOnlyList<ModLocalData>>>? importsTask;
    private IReadOnlyDictionary<ModId, DateTimeOffset> imported = new Dictionary<ModId, DateTimeOffset>();
    private int importsVersion;

    private bool resizing;

    public LibraryNavigator(CategoryIndex categories, ModLibraryService library, IModEngine engine, ISettingsStore settings, CustomCategories custom)
    {
        this.custom = custom;
        this.categories = categories;
        this.library = library;
        this.engine = engine;
        this.settings = settings;
        categories.Updated += () => Interlocked.Increment(ref categoriesVersion);
    }

    /// <summary>The selected entry (All Mods when nothing else is).</summary>
    public NavNode Selected => nav.Find(prefs.Selected) ?? nav.LibraryViews[0];

    public void Select(string? id)
    {
        if (id == prefs.Selected)
            return;
        Save(prefs with { Selected = id is LibraryNavigation.All ? null : id });
    }

    /// <summary>Call once per frame before drawing. <paramref name="baseFilter"/> is the search / enabled-only filter.</summary>
    public void Update(IReadOnlyList<ModRow> mods, Func<ModRow, bool> baseFilter, string searchKey)
    {
        if (!prefsLoaded && loadingPrefs is null)
            loadingPrefs = LoadPrefsAsync();

        if (!ReferenceEquals(navFor, categories.Categories))
        {
            navFor = categories.Categories;
            nav = LibraryNavigation.Build(navFor);
            countsKey = null;
        }

        RefreshImports();

        var key = (library.Snapshot, categoriesVersion, searchKey, importsVersion, prefs.RecentDays, nav);
        if (Equals(key, countsKey) && counts is not null)
            return;
        countsKey = key;
        counts = new NavigationCounts(nav, mods.Where(baseFilter).Select(Info), DateTimeOffset.Now.AddDays(-prefs.RecentDays));
    }

    private NavModInfo Info(ModRow r) => new(r.Id, r.Enabled, Favourites.Is(categories, r.Id), categories.IsAnalyzed(r.Id),
        categories.ReviewReason(r.Id) is not null, imported.TryGetValue(r.Id, out var d) ? d : null,
        categories.PrimaryFor(r.Id).Select(c => c.CategoryKey).ToList());

    /// <summary>True when the mod is in the selected entry (the base filter is applied by the caller).</summary>
    public bool Includes(ModId mod) => counts?.Contains(mod, Selected.Id) ?? true;

    /// <summary>Newest first for Recently Added; otherwise the list order is kept.</summary>
    public IReadOnlyList<ModRow> Order(List<ModRow> rows)
        => Selected.Id == LibraryNavigation.Recent
            ? rows.OrderByDescending(r => imported.TryGetValue(r.Id, out var d) ? d : DateTimeOffset.MinValue).ToList()
            : rows;

    private int Count(NavNode n) => counts?.Count(n.Id) ?? 0;

    // ───────────── Sidebar ─────────────

    public void DrawSidebar(float height)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var width = prefs.SidebarWidth * scale;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, 2 * scale));
        if (ImGui.BeginChild("##navsidebar", new Vector2(width, height), true))
        {
            DrawSidebarHeader();
            Section("Library");
            foreach (var v in nav.LibraryViews)
                Row(v, 0, null);

            var pinned = prefs.Pinned.Select(nav.Find).OfType<NavNode>().ToList();
            if (pinned.Count > 0)
            {
                Section("Pinned");
                foreach (var p in pinned)
                    Row(p, 0, null, pinnedRow: true);
            }

            Section("Categories");
            foreach (var p in nav.Primaries)
            {
                if (prefs.Layout == NavLayout.Tree)
                    TreeRow(p);
                else
                    Row(p, 0, null);
            }

            DrawNewCategoryButton();

            Section("Management");
            if (prefs.Layout == NavLayout.Tree)
                TreeRow(nav.Management);
            else
                Row(nav.Management, 0, null);
        }

        DrawCategoryPopups();
        ImGui.EndChild();
        ImGui.PopStyleVar();
        DrawSplitter(height);
    }

    private void DrawSidebarHeader()
    {
        var compact = prefs.Layout == NavLayout.Compact;
        if (IconToggle(FontAwesomeIcon.Columns, compact, "Compact: categories here, sub-categories as filter buttons above the mods"))
            Save(prefs with { Layout = NavLayout.Compact });
        ImGui.SameLine();
        if (IconToggle(FontAwesomeIcon.FolderTree, !compact, "Folder tree: every category in this list, collapsible"))
            Save(prefs with { Layout = NavLayout.Tree });
        ImGui.SameLine();
        if (IconToggle(FontAwesomeIcon.EyeSlash, prefs.HideEmpty, prefs.HideEmpty ? "Showing only categories with mods (click to show all)" : "Hide categories without mods"))
            Save(prefs with { HideEmpty = !prefs.HideEmpty });
        if (!compact)
        {
            ImGui.SameLine();
            if (IconToggle(FontAwesomeIcon.Stream, prefs.Accordion, "Accordion: opening one category closes the others"))
                Save(prefs with { Accordion = !prefs.Accordion, Expanded = !prefs.Accordion ? prefs.Expanded.Take(1).ToList() : prefs.Expanded });
        }
    }

    private static bool IconToggle(FontAwesomeIcon icon, bool on, string tooltip)
    {
        if (on)
            ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(1f, 1f, 1f, 1f));
        else
            ImGui.PushStyleColor(ImGuiCol.Text, Dim);
        ImGui.PushFont(UiBuilder.IconFont);
        var clicked = ImGui.SmallButton(icon.ToIconString() + "##" + icon);
        ImGui.PopFont();
        ImGui.PopStyleColor();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(tooltip);
        return clicked;
    }

    private static void Section(string title)
    {
        ImGui.Spacing();
        ImGui.TextColored(Dim, title);
        ImGui.Separator();
    }

    private void TreeRow(NavNode node)
    {
        if (Hidden(node))
            return;
        var open = prefs.Expanded.Contains(node.Id);
        var toggled = Row(node, node.Depth, node.Children.Count > 0 ? open : null);
        if (toggled)
        {
            var expanded = prefs.Expanded.ToList();
            if (open)
                expanded.Remove(node.Id);
            else
            {
                if (prefs.Accordion && node.Depth == 0)
                    expanded.RemoveAll(id => nav.Find(id) is { Depth: 0 });
                expanded.Add(node.Id);
            }

            Save(prefs with { Expanded = expanded });
            open = !open;
        }

        if (open)
            foreach (var c in node.Children)
                TreeRow(c);
    }

    private bool Hidden(NavNode n)
        => prefs.HideEmpty && Count(n) == 0 && !(n.CategoryKey is { } own && CustomCategories.IsUserMade(own)) && !Selected.Path.Contains(n) && n.Root.Id is not (LibraryNavigation.All or LibraryNavigation.Review);

    /// <returns>True when the expand chevron was clicked.</returns>
    private bool Row(NavNode node, int depth, bool? expanded, bool pinnedRow = false)
    {
        if (!pinnedRow && Hidden(node))
            return false;

        var scale = ImGuiHelpers.GlobalScale;
        var width = ImGui.GetContentRegionAvail().X;
        var start = ImGui.GetCursorPos();
        var indent = depth * 12f * scale;
        var chevron = 14f * scale;
        var selected = Selected == node || (prefs.Layout == NavLayout.Compact && depth == 0 && !pinnedRow && Selected.Root == node && Selected != node);
        var count = Count(node);

        var clicked = ImGui.Selectable($"##nav_{(pinnedRow ? "pin_" : "")}{node.Id}", selected, ImGuiSelectableFlags.None, new Vector2(width, 0));
        var onChevron = expanded is not null && ImGui.GetMousePos().X - ImGui.GetItemRectMin().X < indent + chevron;
        DrawRowMenu(node);
        if (ImGui.IsItemHovered() && node.Path.Count > 1)
            ImGui.SetTooltip(string.Join(" > ", node.Path.Select(p => p.Name)));

        var x = start.X + indent;
        if (expanded is { } e)
        {
            ImGui.SetCursorPos(new Vector2(x, start.Y));
            IconText(e ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight, Dim, 0.8f);
        }

        if (prefs.Layout == NavLayout.Tree)
            x += chevron;
        ImGui.SetCursorPos(new Vector2(x, start.Y));
        if (depth == 0 || pinnedRow)
        {
            IconText(pinnedRow ? FontAwesomeIcon.Thumbtack : IconOf(node.Icon), node.Id == LibraryNavigation.Review && count > 0 ? Warn : Dim, 1f);
            ImGui.SameLine(x + 20f * scale);
        }

        var countText = count.ToString(System.Globalization.CultureInfo.CurrentCulture);
        var countWidth = ImGui.CalcTextSize(countText).X;
        var nameRoom = start.X + width - countWidth - 8f * scale - ImGui.GetCursorPosX();
        ImGui.TextUnformatted(Ellipsize(node.Name, nameRoom));
        ImGui.SameLine(start.X + width - countWidth - 4f * scale);
        ImGui.TextColored(Dim, countText);

        if (clicked)
        {
            if (onChevron)
                return true;
            Select(node.Id);
            if (prefs.Layout == NavLayout.Tree && expanded == false)
                return true; // opening a closed folder by clicking its name also expands it
        }

        return false;
    }

    private void DrawRowMenu(NavNode node)
    {
        if (!ImGui.BeginPopupContextItem($"##navctx_{node.Id}"))
            return;
        var pinned = prefs.Pinned.Contains(node.Id);
        if (ImGui.MenuItem(pinned ? "Unpin" : "Pin to the top"))
            Save(prefs with { Pinned = pinned ? prefs.Pinned.Where(p => p != node.Id).ToList() : [.. prefs.Pinned, node.Id] });
        if (node.CategoryKey is { } key)
        {
            ImGui.Separator();
            if (ImGui.MenuItem($"New category inside \"{node.Name}\"…"))
                StartNew(key);
            if (CustomCategories.IsUserMade(key) && ImGui.MenuItem("Delete this category…"))
            {
                deleteKey = key;
                openDelete = true;
            }
        }

        ImGui.EndPopup();
    }

    private void StartNew(string? parentKey)
    {
        newParent = parentKey;
        closeNew = false;
        newName = string.Empty;
        openNew = true;
    }

    private void DrawNewCategoryButton()
    {
        ImGui.Spacing();
        ImGui.PushStyleColor(ImGuiCol.Text, Dim);
        if (ImGui.Selectable("+ New category##navnewcat"))
            StartNew(null);
        ImGui.PopStyleColor();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Make a category of your own. To make one inside another category, right-click that category.\n"
                             + "Put mods in it with Edit categories on the mod.");
    }

    private void DrawCategoryPopups()
    {
        const string NewId = "New category##wardrobenewcat";
        const string DeleteId = "Delete category##wardrobedelcat";
        if (openNew)
        {
            ImGui.OpenPopup(NewId);
            openNew = false;
        }

        if (openDelete)
        {
            ImGui.OpenPopup(DeleteId);
            openDelete = false;
        }

        var busy = categoryTask is { IsCompleted: false };
        var open = true;
        if (ImGui.BeginPopupModal(NewId, ref open, ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextUnformatted(newParent is null ? "A new top-level category" : $"Inside: {categories.NameOf(newParent)}");
            if (ImGui.IsWindowAppearing())
                ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth(260 * ImGuiHelpers.GlobalScale);
            var submit = ImGui.InputTextWithHint("##newcatname", "Category name", ref newName, CustomCategories.MaxNameLength,
                ImGuiInputTextFlags.EnterReturnsTrue);
            var problem = newName.Length == 0 ? null : CustomCategories.Problem(newName, newParent, categories.Categories);
            if (problem is not null)
                ImGui.TextColored(Warn, problem);
            else if (custom.LastError is { } err && !busy)
                ImGui.TextColored(Warn, err);
            ImGui.TextColored(Dim, "Kept in Wardrobe only; Penumbra is not changed.");

            var canCreate = !busy && newName.Trim().Length > 0 && problem is null;
            if (!canCreate)
                ImGui.BeginDisabled();
            if (ImGui.Button("Create") || (submit && canCreate))
            {
                var parent = newParent;
                categoryTask = CreateAsync(newName, parent);
            }

            if (!canCreate)
                ImGui.EndDisabled();
            ImGui.SameLine();
            if (ImGui.Button("Cancel"))
                ImGui.CloseCurrentPopup();
            if (closeNew)
            {
                closeNew = false;
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }

        open = true;
        if (ImGui.BeginPopupModal(DeleteId, ref open, ImGuiWindowFlags.AlwaysAutoResize))
        {
            var key = deleteKey ?? string.Empty;
            var below = categories.Categories.Count(c => c.Key.StartsWith(key + "/", StringComparison.Ordinal));
            ImGui.TextUnformatted($"Delete \"{categories.NameOf(key)}\"{(below > 0 ? $" and the {below} categories inside it" : string.Empty)}?");
            ImGui.TextColored(Dim, "Mods in it stay in your library and keep their other categories.");
            if (busy)
                ImGui.BeginDisabled();
            if (ImGui.Button("Delete"))
            {
                categoryTask = custom.DeleteAsync(key);
                if (Selected.CategoryKey is { } sel && (sel == key || sel.StartsWith(key + "/", StringComparison.Ordinal)))
                    Select(null);
                ImGui.CloseCurrentPopup();
            }

            if (busy)
                ImGui.EndDisabled();
            ImGui.SameLine();
            if (ImGui.Button("Cancel"))
                ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
    }

    /// <summary>Creates the category, opens its parent in the tree, and clears the name and closes the dialog.</summary>
    private async Task CreateAsync(string name, string? parent)
    {
        if (await custom.CreateAsync(name, parent).ConfigureAwait(false) is null)
            return;
        newName = string.Empty;
        closeNew = true;
        if (parent is not null && nav.AllNodes.FirstOrDefault(n => n.CategoryKey == parent) is { } node)
        {
            var expanded = prefs.Expanded.ToList();
            foreach (var p in node.Path.Where(p => !expanded.Contains(p.Id)))
                expanded.Add(p.Id);
            Save(prefs with { Expanded = expanded });
        }
    }

    private void DrawSplitter(float height)
    {
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.SameLine(0, 0);
        ImGui.InvisibleButton("##navsplit", new Vector2(6f * scale, height));
        if (ImGui.IsItemHovered() || ImGui.IsItemActive())
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);
        if (ImGui.IsItemActive())
        {
            resizing = true;
            var w = Math.Clamp(prefs.SidebarWidth + ImGui.GetIO().MouseDelta.X / scale, 140f, 480f);
            prefs = prefs with { SidebarWidth = w }; // saved when the drag ends
        }
        else if (resizing)
        {
            resizing = false;
            Save(prefs);
        }

        if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
            Save(prefs with { SidebarWidth = 210f });
    }

    // ───────────── Breadcrumb and filter buttons ─────────────

    /// <summary>Breadcrumb, then (compact layout) one row of filter buttons per level of the selected path.</summary>
    public void DrawFilterBar(float width)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var path = Selected.Path;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(4 * scale, 3 * scale));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(6 * scale, 1 * scale));

        // Breadcrumb: every part clickable.
        for (var i = 0; i < path.Count; i++)
        {
            if (i > 0)
            {
                ImGui.SameLine();
                IconText(FontAwesomeIcon.ChevronRight, Dim, 0.7f);
                ImGui.SameLine();
            }

            var last = i == path.Count - 1;
            ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
            if (!last)
                ImGui.PushStyleColor(ImGuiCol.Text, Dim);
            if (ImGui.SmallButton($"{path[i].Name}##crumb{i}") && !last)
                Select(path[i].Id);
            if (!last)
                ImGui.PopStyleColor();
            ImGui.PopStyleColor();
        }

        ImGui.SameLine();
        ImGui.TextColored(Dim, $"· {Count(Selected)}");

        if (prefs.Layout == NavLayout.Compact)
        {
            // One row for the primary's filters, then one per selected level that has its own.
            // A single filter would offer no choice (e.g. Mounts), so such rows are left out.
            foreach (var level in path.Where(n => n.Children.Count > 1))
                ChipRow(level, path, width);
        }

        ImGui.PopStyleVar(2);
    }

    private void ChipRow(NavNode parent, IReadOnlyList<NavNode> path, float width)
    {
        var start = ImGui.GetCursorPosX();
        var first = true;
        void Chip(string label, string id, bool on)
        {
            var w = ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2;
            if (!first)
            {
                if (ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + ImGui.GetStyle().ItemSpacing.X + w - start > width)
                    ImGui.NewLine();
                else
                    ImGui.SameLine();
            }

            first = false;
            if (on)
                ImGui.PushStyleColor(ImGuiCol.Button, ImGui.GetColorU32(ImGuiCol.ButtonActive));
            if (ImGui.SmallButton($"{label}##chip_{id}"))
                Select(id);
            if (on)
                ImGui.PopStyleColor();
        }

        var selectedChild = parent.Children.FirstOrDefault(path.Contains);
        Chip($"All {Count(parent)}", parent.Id, selectedChild is null);
        foreach (var c in parent.Children)
        {
            var n = Count(c);
            if (n == 0 && prefs.HideEmpty && c != selectedChild)
                continue;
            Chip($"{c.Name} {n}", c.Id, c == selectedChild);
        }
    }

    // ───────────── Helpers ─────────────

    private static void IconText(FontAwesomeIcon icon, Vector4 colour, float sizeFactor)
    {
        ImGui.PushFont(UiBuilder.IconFont);
        ImGui.SetWindowFontScale(sizeFactor);
        ImGui.TextColored(colour, icon.ToIconString());
        ImGui.SetWindowFontScale(1f);
        ImGui.PopFont();
    }

    private static FontAwesomeIcon IconOf(string icon) => icon switch
    {
        "all" => FontAwesomeIcon.LayerGroup,
        "star" => FontAwesomeIcon.Star,
        "recent" => FontAwesomeIcon.Clock,
        "enabled" => FontAwesomeIcon.ToggleOn,
        "clothing" => FontAwesomeIcon.Tshirt,
        "accessories" => FontAwesomeIcon.Gem,
        "appearance" => FontAwesomeIcon.Smile,
        "animations" => FontAwesomeIcon.Running,
        "weapons" => FontAwesomeIcon.Magic,
        "minions" => FontAwesomeIcon.Paw,
        "mounts" => FontAwesomeIcon.Horse,
        "audio" => FontAwesomeIcon.Music,
        "utilities" => FontAwesomeIcon.Tools,
        "review" => FontAwesomeIcon.QuestionCircle,
        _ => FontAwesomeIcon.Tag,
    };

    private static string Ellipsize(string text, float room)
    {
        if (room <= 0 || ImGui.CalcTextSize(text).X <= room)
            return text;
        for (var n = text.Length - 1; n > 0; n--)
        {
            var t = text[..n].TrimEnd() + "...";
            if (ImGui.CalcTextSize(t).X <= room)
                return t;
        }

        return "...";
    }

    private void RefreshImports()
    {
        var snap = library.Snapshot;
        if (!ReferenceEquals(importsFor, snap) && importsTask is null && engine.Capabilities.Supports(EngineCapability.ReadModLocalData))
        {
            importsFor = snap;
            importsTask = engine.Mods.GetLocalDataAsync();
        }

        if (importsTask is { IsCompleted: true } t)
        {
            importsTask = null;
            if (t.IsCompletedSuccessfully && t.Result.IsSuccess && t.Result.Value is { } local)
            {
                imported = local.Where(l => l.ImportDate is not null).ToDictionary(l => l.Mod, l => l.ImportDate!.Value);
                Interlocked.Increment(ref importsVersion);
            }
        }
    }

    private async Task LoadPrefsAsync()
    {
        try
        {
            var text = await settings.GetAsync(NavigationPreferences.SettingsKey).ConfigureAwait(false);
            // A selection made before the stored preferences arrived wins over the stored one.
            var stored = NavigationPreferences.Parse(text);
            prefs = stored with { Selected = prefs.Selected ?? stored.Selected };
        }
        catch (Exception)
        {
            // Defaults when the database is not available; nothing to report in the sidebar.
        }
        finally
        {
            prefsLoaded = true;
        }
    }

    private void Save(NavigationPreferences next)
    {
        prefs = next;
        if (!prefsLoaded)
            return; // stored preferences are still loading; saving now would overwrite them
        var text = next.Serialize();
        _ = Task.Run(async () =>
        {
            try { await settings.SetAsync(NavigationPreferences.SettingsKey, text).ConfigureAwait(false); }
            catch (Exception)
            {
                // Preferences are a convenience; a failed save only means they are not remembered.
            }
        });
    }
}
