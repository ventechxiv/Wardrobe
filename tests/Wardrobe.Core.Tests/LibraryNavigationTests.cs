using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;
using Wardrobe.Core.Classification;
using Wardrobe.Core.Library;

namespace Wardrobe.Core.Tests;

public sealed class LibraryNavigationTests
{
    private static readonly LibraryNavigation Nav = LibraryNavigation.Build(Taxonomy.BuiltIn);

    private static string[] Names(IEnumerable<NavNode> nodes) => nodes.Select(n => n.Name).ToArray();

    [Fact]
    public void Sidebar_has_the_library_views_nine_categories_and_management_without_other()
    {
        Assert.Equal(["All Mods", "Favourites", "Recently Added", "Enabled Mods"], Names(Nav.LibraryViews));
        Assert.Equal(["Clothing", "Accessories", "Character Appearance", "Animations", "Weapons & Effects", "Minions", "Mounts", "Audio", "Utilities"],
            Names(Nav.Primaries));
        Assert.Equal("Unclassified / Needs Review", Nav.Management.Name);
        Assert.DoesNotContain(Nav.AllNodes, n => n.Name == "Other");
    }

    [Fact]
    public void Every_built_in_category_stays_reachable()
    {
        var covered = Nav.AllNodes.SelectMany(n => n.Keys).ToHashSet();
        var missing = Taxonomy.BuiltIn.Select(c => c.Key).Where(k => k != "other" && !covered.Contains(k)).ToList();
        Assert.Empty(missing);
        // …and each is a node of its own (selectable as a filter), apart from the old "Other" root and Unclassified (under Management).
        Assert.All(Taxonomy.BuiltIn.Where(c => c.Key is not ("other" or Taxonomy.Unclassified) && c.ParentKey is not null), c => Assert.NotNull(Nav.Find(c.Key)));
        Assert.Contains(Taxonomy.Unclassified, Nav.Find(LibraryNavigation.ReviewUnclassified)!.Keys);
    }

    [Fact]
    public void Filters_follow_the_requested_order_and_hierarchy()
    {
        var clothing = Nav.Primaries[0];
        Assert.Equal(["Tops", "Dresses", "Bottoms", "Shoes", "Gloves", "Swimwear", "Lingerie", "Full outfits"], Names(clothing.Children));
        Assert.Equal(["Shirts", "Crop tops", "Sweaters", "Jackets", "Coats"], Names(Nav.Find("clothing/tops")!.Children));
        Assert.Equal(["Heels", "Boots"], Names(Nav.Find("clothing/shoes")!.Children));
        Assert.Equal(["Hair", "Face & Makeup", "Body & Skin", "Racial Features"], Names(Nav.Primaries[2].Children));
        Assert.Equal(["Clothing", "Shoes", "Heels"], Names(Nav.Find("clothing/shoes/heels")!.Path));
        Assert.Contains("other/body-frameworks", Nav.Find("grp:body")!.Keys);
        Assert.Equal(["Minions", "Other creatures"], Names(Nav.Primaries[5].Children));
    }

    private static NavModInfo Mod(string id, params string[] keys) => new(new ModId(id), false, false, true, false, null, keys);

    [Fact]
    public void Counts_are_unique_mods_per_entry()
    {
        var counts = new NavigationCounts(Nav,
        [
            Mod("a", "clothing/tops/shirts", "clothing/tops/jackets", "clothing/shoes/boots"),
            Mod("b", "clothing/tops/shirts"),
            Mod("c", "other/vfx", "other/weapons"),
            Mod("d") with { Enabled = true, Favourite = true, Added = DateTimeOffset.Now },
            Mod("e", "other/unclassified") with { Flagged = true },
            Mod("f") with { Analysed = false },
        ], DateTimeOffset.Now.AddDays(-30));

        Assert.Equal(2, counts.Count("nav:clothing"));
        Assert.Equal(2, counts.Count("clothing/tops"));
        Assert.Equal(2, counts.Count("clothing/tops/shirts"));
        Assert.Equal(1, counts.Count("clothing/shoes"));
        Assert.Equal(1, counts.Count("nav:weapons"));
        Assert.Equal(6, counts.Count(LibraryNavigation.All));
        Assert.Equal((1, 1, 1), (counts.Count(LibraryNavigation.Enabled), counts.Count(LibraryNavigation.Favourites), counts.Count(LibraryNavigation.Recent)));
        // d has no category (unclassified), e is unclassified and flagged: two mods, each counted once; f is not analysed yet.
        Assert.Equal(2, counts.Count(LibraryNavigation.ReviewUnclassified));
        Assert.Equal(1, counts.Count(LibraryNavigation.ReviewFlagged));
        Assert.Equal(2, counts.Count(LibraryNavigation.Review));
        Assert.True(counts.Contains(new ModId("a"), "clothing/tops/jackets"));
        Assert.False(counts.Contains(new ModId("f"), LibraryNavigation.Review));
    }

    [Fact]
    public void Custom_categories_appear_under_their_parent_or_as_their_own_entry()
    {
        var nav = LibraryNavigation.Build([
            .. Taxonomy.BuiltIn,
            new CategoryDefinition("clothing/capes", "Capes", "clothing", 999),
            new CategoryDefinition("other/screenshots", "Screenshot presets", "other", 1000),
            new CategoryDefinition("gpose", "GPose", null, 1001),
            new CategoryDefinition("gpose/props", "Props", "gpose", 1002),
        ]);

        Assert.Contains("Capes", Names(nav.Primaries[0].Children));
        Assert.Contains("Screenshot presets", Names(nav.Primaries.Single(p => p.Name == "Utilities").Children));
        var gpose = nav.Primaries.Last();
        Assert.Equal("GPose", gpose.Name);
        Assert.Equal(["Props"], Names(gpose.Children));
        var counts = new NavigationCounts(nav, [Mod("x", "gpose/props")], DateTimeOffset.MinValue);
        Assert.Equal(1, counts.Count(gpose.Id));
        Assert.Equal(0, counts.Count(LibraryNavigation.ReviewUnclassified));
    }

    [Fact]
    public void Favourites_first_keeps_the_order_otherwise()
    {
        var counts = new NavigationCounts(Nav, [Mod("a"), Mod("b") with { Favourite = true }, Mod("c"), Mod("d") with { Favourite = true }], DateTimeOffset.MinValue);
        Assert.Equal(["b", "d", "a", "c"], counts.FavouritesFirst(["a", "b", "c", "d"], id => new ModId(id)));
    }

    [Fact]
    public void Preferences_round_trip_and_survive_bad_text()
    {
        var p = new NavigationPreferences { Layout = NavLayout.Tree, Accordion = true, Pinned = ["clothing/shoes"], Expanded = ["nav:clothing"], SidebarWidth = 260, Selected = "clothing/tops" };
        var back = NavigationPreferences.Parse(p.Serialize());
        Assert.Equal((NavLayout.Tree, true, 260f, "clothing/tops"), (back.Layout, back.Accordion, back.SidebarWidth, back.Selected));
        Assert.Equal(["clothing/shoes"], back.Pinned);
        Assert.Equal(NavLayout.Compact, NavigationPreferences.Parse("{not json").Layout);
        Assert.Equal(480f, NavigationPreferences.Parse("{\"SidebarWidth\": 9999}").SidebarWidth);
    }
}
