using System.Text.Json;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;
using Wardrobe.Core.Classification;

namespace Wardrobe.Core.Library;

/// <summary>
/// One entry of the library navigation: a library view (All, Favourites, …), a primary category, or a filter below one.
/// <see cref="Keys"/> are the stored category keys it covers (its own and every descendant's); classification keys are never
/// renamed or moved, navigation only groups them.
/// </summary>
public sealed class NavNode
{
    internal NavNode(string id, string name, string icon, NavNode? parent)
    {
        Id = id;
        Name = name;
        Icon = icon;
        Parent = parent;
        Depth = parent is null ? 0 : parent.Depth + 1;
    }

    public string Id { get; }
    public string Name { get; }

    /// <summary>Semantic icon name ("clothing", "star", …); the UI maps it to a font icon.</summary>
    public string Icon { get; }

    public NavNode? Parent { get; }
    public int Depth { get; }
    public List<NavNode> Children { get; } = [];
    public HashSet<string> Keys { get; } = new(StringComparer.Ordinal);

    /// <summary>The stored category this entry stands for (null for views and groups such as "Face & Makeup"); new categories go under it.</summary>
    public string? CategoryKey { get; internal set; }

    /// <summary>The primary entry this node belongs to (itself for primaries).</summary>
    public NavNode Root => Parent?.Root ?? this;

    /// <summary>Root first, this node last.</summary>
    public IReadOnlyList<NavNode> Path
    {
        get
        {
            var list = new List<NavNode>();
            for (var n = this; n is not null; n = n.Parent)
                list.Insert(0, n);
            return list;
        }
    }

    public IEnumerable<NavNode> SelfAndDescendants() => Children.SelectMany(c => c.SelfAndDescendants()).Prepend(this);

    public override string ToString() => Id;
}

public enum NavSection
{
    Library,
    Categories,
    Management,
}

/// <summary>
/// The library's navigation: Library views, nine primary categories (built-in category keys grouped, the old "Other" split up),
/// any custom top-level categories, and Unclassified / Needs review. Built from the category definitions, so custom categories
/// appear under their parent.
/// </summary>
public sealed class LibraryNavigation
{
    public const string All = "@all";
    public const string Favourites = "@favourites";
    public const string Recent = "@recent";
    public const string Enabled = "@enabled";
    public const string Review = "@review";
    public const string ReviewUnclassified = "@review/unclassified";
    public const string ReviewFlagged = "@review/flagged";

    private readonly Dictionary<string, NavNode> byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string?> parents;

    public IReadOnlyList<NavNode> LibraryViews { get; }
    public IReadOnlyList<NavNode> Primaries { get; }
    public NavNode Management { get; }

    public NavNode? Find(string? id) => id is not null && byId.TryGetValue(id, out var n) ? n : null;

    public IEnumerable<NavNode> AllNodes => byId.Values;

    public NavSection SectionOf(NavNode node) => node.Root.Id switch
    {
        Review => NavSection.Management,
        _ when node.Root.Id.StartsWith('@') => NavSection.Library,
        _ => NavSection.Categories,
    };

    private LibraryNavigation(IReadOnlyList<CategoryDefinition> categories)
    {
        parents = categories.ToDictionary(c => c.Key, c => c.ParentKey, StringComparer.Ordinal);
        var byParent = categories.Where(c => c.ParentKey is not null).ToLookup(c => c.ParentKey!, StringComparer.Ordinal);
        var defs = categories.ToDictionary(c => c.Key, StringComparer.Ordinal);
        var placed = new HashSet<string>(StringComparer.Ordinal);

        NavNode Node(string id, string name, string icon, NavNode? parent)
        {
            var n = new NavNode(id, name, icon, parent);
            byId[id] = n;
            parent?.Children.Add(n);
            return n;
        }

        // A stored category and everything below it, in its sort order (or a preferred order of child keys).
        NavNode? FromCategory(string key, NavNode parent, string icon, IReadOnlyList<string>? order = null, string? name = null)
        {
            if (!defs.TryGetValue(key, out var def) || !placed.Add(key))
                return null;
            var n = Node(key, name ?? def.Name, icon, parent);
            n.Keys.Add(key);
            n.CategoryKey = key;
            foreach (var child in Ordered(byParent[key], order))
                FromCategory(child.Key, n, icon);
            return n;
        }

        // A filter grouping several stored categories (e.g. Face & Makeup).
        void Group(NavNode parent, string id, string name, params string[] keys)
        {
            var present = keys.Where(defs.ContainsKey).Where(k => !placed.Contains(k)).ToList();
            if (present.Count == 0)
                return;
            if (present.Count == 1)
            {
                FromCategory(present[0], parent, parent.Icon); // a group of one is just that category, with its own name
                return;
            }

            var g = Node($"grp:{id}", name, parent.Icon, parent);
            foreach (var k in present)
                FromCategory(k, g, parent.Icon);
        }

        // Children of a stored category nobody placed yet (custom categories) become filters of the given primary.
        void Rest(string key, NavNode into)
        {
            foreach (var child in Ordered(byParent[key], null))
                if (!placed.Contains(child.Key))
                    FromCategory(child.Key, into, into.Icon);
        }

        var lib = new List<NavNode>
        {
            Node(All, "All Mods", "all", null),
            Node(Favourites, "Favourites", "star", null),
            Node(Recent, "Recently Added", "recent", null),
            Node(Enabled, "Enabled Mods", "enabled", null),
        };
        LibraryViews = lib;

        var primaries = new List<NavNode>();
        NavNode Primary(string id, string name, string icon, string? rootKey)
        {
            var p = Node($"nav:{id}", name, icon, null);
            if (rootKey is not null && defs.ContainsKey(rootKey))
            {
                p.Keys.Add(rootKey);
                p.CategoryKey = rootKey;
                placed.Add(rootKey);
            }

            primaries.Add(p);
            return p;
        }

        var clothing = Primary("clothing", "Clothing", "clothing", "clothing");
        foreach (var c in Ordered(byParent["clothing"], ["clothing/tops", "clothing/dresses", "clothing/bottoms", "clothing/shoes", "clothing/gloves", "clothing/swimwear", "clothing/lingerie", "clothing/full-outfits"]))
            FromCategory(c.Key, clothing, clothing.Icon);

        var accessories = Primary("accessories", "Accessories", "accessories", "accessories");
        Rest("accessories", accessories);

        var appearance = Primary("appearance", "Character Appearance", "appearance", "appearance");
        Group(appearance, "hair", "Hair", "appearance/hair");
        Group(appearance, "face", "Face & Makeup", "appearance/faces", "appearance/makeup", "appearance/eyes", "appearance/tattoos", "appearance/scars", "appearance/teeth");
        Group(appearance, "body", "Body & Skin", "appearance/skin", "appearance/body-replacements", "appearance/body-scaling", "appearance/nails", "other/body-frameworks");
        Group(appearance, "racial", "Racial Features", "appearance/ears", "appearance/tails", "appearance/horns");
        Rest("appearance", appearance);

        var animations = Primary("animations", "Animations", "animations", "animations");
        Rest("animations", animations);

        var weapons = Primary("weapons", "Weapons & Effects", "weapons", null);
        foreach (var k in new[] { "other/weapons", "other/shields", "other/job-effects", "other/vfx", "other/summons" })
            FromCategory(k, weapons, weapons.Icon);

        var minions = Primary("minions", "Minions", "minions", null);
        FromCategory("other/minions", minions, minions.Icon);
        FromCategory("other/creatures", minions, minions.Icon, name: "Other creatures");

        var mounts = Primary("mounts", "Mounts", "mounts", null);
        FromCategory("other/mounts", mounts, mounts.Icon);

        var audio = Primary("audio", "Audio", "audio", null);
        foreach (var k in new[] { "other/music", "other/sound-effects", "other/voice" })
            FromCategory(k, audio, audio.Icon);

        var utilities = Primary("utilities", "Utilities", "utilities", null);
        Group(utilities, "ui", "Interface", "other/ui");
        Group(utilities, "world", "Housing & World", "other/housing", "other/furniture", "other/environment");
        Group(utilities, "technical", "Technical", "other/utilities", "other/shared-resources", "other/compatibility-patches");

        // Unclassified lives under Management; anything else the user added under "other" goes to Utilities.
        placed.Add(Taxonomy.Unclassified);
        if (defs.ContainsKey("other"))
            placed.Add("other");
        Rest("other", utilities);

        // Custom top-level categories keep their own entry.
        foreach (var top in categories.Where(c => c.ParentKey is null && !placed.Contains(c.Key)).OrderBy(c => c.SortOrder))
        {
            var p = Primary("custom:" + top.Key, top.Name, "custom", top.Key);
            Rest(top.Key, p);
        }

        Primaries = primaries;

        Management = Node(Review, "Unclassified / Needs Review", "review", null);
        Node(ReviewUnclassified, "Unclassified", "review", Management).Keys.Add(Taxonomy.Unclassified);
        Node(ReviewFlagged, "Needs review", "review", Management);

        // Keys of a node include its descendants', so a parent matches whatever its filters match.
        foreach (var p in primaries.Append(Management))
            Accumulate(p);
    }

    public static LibraryNavigation Build(IReadOnlyList<CategoryDefinition> categories)
        => new(categories.Count > 0 ? categories : Taxonomy.BuiltIn);

    /// <summary>A category key and its ancestors (custom categories included).</summary>
    public IEnumerable<string> SelfAndAncestors(string key)
    {
        var seen = 0;
        for (var k = key; k is not null && seen++ < 16; k = parents.GetValueOrDefault(k) ?? Taxonomy.Find(k)?.ParentKey)
            yield return k;
    }

    private static HashSet<string> Accumulate(NavNode n)
    {
        foreach (var c in n.Children)
            n.Keys.UnionWith(Accumulate(c));
        return n.Keys;
    }

    private static IEnumerable<CategoryDefinition> Ordered(IEnumerable<CategoryDefinition> items, IReadOnlyList<string>? order)
        => items.OrderBy(c => order is null ? 0 : order.ToList().IndexOf(c.Key) is var i and >= 0 ? i : order.Count).ThenBy(c => c.SortOrder);
}

/// <summary>What the navigation needs to know about one mod.</summary>
public sealed record NavModInfo(ModId Mod, bool Enabled, bool Favourite, bool Analysed, bool Flagged, DateTimeOffset? Added, IReadOnlyList<string> PrimaryKeys);

/// <summary>
/// Which navigation entries each mod belongs to, and unique-mod counts per entry. Built once per change (mods, classification,
/// search), never per frame. A mod is counted once per entry however many of its categories fall under it.
/// </summary>
public sealed class NavigationCounts
{
    private readonly Dictionary<ModId, HashSet<string>> membership;
    private readonly Dictionary<string, int> counts;

    public NavigationCounts(LibraryNavigation nav, IEnumerable<NavModInfo> mods, DateTimeOffset recentSince)
    {
        membership = new Dictionary<ModId, HashSet<string>>();
        counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var keyed = nav.AllNodes.Where(n => n.Keys.Count > 0).ToList();
        var categoryNodes = nav.Primaries.SelectMany(p => p.SelfAndDescendants()).ToHashSet();
        foreach (var m in mods)
        {
            var set = new HashSet<string>(StringComparer.Ordinal) { LibraryNavigation.All };
            if (m.Favourite) set.Add(LibraryNavigation.Favourites);
            if (m.Enabled) set.Add(LibraryNavigation.Enabled);
            if (m.Added is { } added && added >= recentSince) set.Add(LibraryNavigation.Recent);

            var keys = m.PrimaryKeys.SelectMany(nav.SelfAndAncestors).ToHashSet(StringComparer.Ordinal);
            foreach (var n in keyed)
                if (n.Keys.Overlaps(keys))
                    set.Add(n.Id);

            if (m.Flagged)
                set.Add(LibraryNavigation.ReviewFlagged);
            // Analysed but in no category at all: unclassified, so it is always reachable from a category-like entry.
            if (m.Analysed && !set.Any(id => categoryNodes.Contains(nav.Find(id)!)))
                set.Add(LibraryNavigation.ReviewUnclassified);
            if (set.Contains(LibraryNavigation.ReviewFlagged) || set.Contains(LibraryNavigation.ReviewUnclassified))
                set.Add(LibraryNavigation.Review);

            membership[m.Mod] = set;
            foreach (var id in set)
                counts[id] = counts.GetValueOrDefault(id) + 1;
        }
    }

    public int Count(string id) => counts.GetValueOrDefault(id);

    public bool Contains(ModId mod, string id) => membership.TryGetValue(mod, out var s) && s.Contains(id);

    /// <summary>Favourites first; otherwise the given order is kept.</summary>
    public IReadOnlyList<T> FavouritesFirst<T>(IEnumerable<T> items, Func<T, ModId> mod)
        => items.OrderByDescending(i => Contains(mod(i), LibraryNavigation.Favourites)).ToList();

    public int Total => membership.Count;
}

public enum NavLayout
{
    /// <summary>Primary entries in the sidebar, sub-categories as filter buttons above the gallery (default).</summary>
    Compact,
    /// <summary>Collapsible folder tree in the sidebar.</summary>
    Tree,
}

/// <summary>Navigation preferences, stored as JSON in Wardrobe's settings table.</summary>
public sealed record NavigationPreferences
{
    public const string SettingsKey = "ui.navigation";

    public NavLayout Layout { get; init; } = NavLayout.Compact;
    public bool Accordion { get; init; }
    public bool HideEmpty { get; init; }
    public float SidebarWidth { get; init; } = 210f;
    public int RecentDays { get; init; } = 30;
    public IReadOnlyList<string> Pinned { get; init; } = [];
    public IReadOnlyList<string> Expanded { get; init; } = [];
    public string? Selected { get; init; }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public string Serialize() => JsonSerializer.Serialize(this, Json);

    /// <summary>Defaults for missing or unreadable text.</summary>
    public static NavigationPreferences Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new NavigationPreferences();
        try
        {
            var p = JsonSerializer.Deserialize<NavigationPreferences>(text, Json) ?? new NavigationPreferences();
            return p with
            {
                SidebarWidth = float.IsFinite(p.SidebarWidth) ? Math.Clamp(p.SidebarWidth, 140f, 480f) : 210f,
                RecentDays = Math.Clamp(p.RecentDays, 1, 365),
                Pinned = p.Pinned ?? [],
                Expanded = p.Expanded ?? [],
            };
        }
        catch (JsonException)
        {
            return new NavigationPreferences();
        }
    }
}
