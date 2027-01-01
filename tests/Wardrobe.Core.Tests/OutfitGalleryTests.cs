using System.Numerics;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Outfits;

namespace Wardrobe.Core.Tests;

public sealed class OutfitGalleryTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> NoOptions = new Dictionary<string, IReadOnlyList<string>>();

    private const string Look = """{"Equipment":{"Body":{"ItemId":5,"Stain":3,"Stain2":0},"Legs":{"ItemId":7,"Stain":0,"Stain2":0}},"Customize":{"Race":{"Value":1},"Hairstyle":{"Value":4}}}""";

    private static Outfit O(long id, string name, string? image = null, string? category = null, bool favourite = false, int created = 0,
        IReadOnlyList<string>? tags = null, IReadOnlyList<OutfitMod>? mods = null, Guid? design = null, OutfitSnapshot? snapshot = null)
        => new(id, name, mods ?? [], OutfitPlanner.DefaultScope, design, design is null ? null : "Design", null, T0.AddDays(created), T0.AddDays(created),
            Category: category, Tags: tags, ImageFile: image, Snapshot: snapshot, Favourite: favourite);

    /// <summary>Six outfits like the gallery will meet: portrait, landscape, a missing picture file, none, a favourite, a design.</summary>
    private static IReadOnlyList<Outfit> Six() =>
    [
        O(1, "Winter Sweater", "portrait.png", "Casual", tags: ["cozy", "winter"], created: 1),
        O(2, "Beach Day", "landscape.jpg", "Swimwear", created: 5),
        O(3, "Lost Picture", "gone.png", "Casual", created: 2),
        O(4, "No Picture Yet", created: 3),
        O(5, "Ball Gown", "gown.png", "Formal", favourite: true, created: 4,
            mods: [new OutfitMod(new ModId("GownMod"), "Glittering Gown", NoOptions)]),
        O(6, "Glamourer: Raid", design: Guid.NewGuid(), created: 6),
    ];

    [Fact]
    public void Every_outfit_is_shown_without_filters_and_sorted_by_name()
        => Assert.Equal(["Ball Gown", "Beach Day", "Glamourer: Raid", "Lost Picture", "No Picture Yet", "Winter Sweater"],
            OutfitGallery.Apply(Six(), new GalleryQuery()).Select(o => o.Name));

    [Theory]
    [InlineData(OutfitSort.Name)]
    [InlineData(OutfitSort.Newest)]
    [InlineData(OutfitSort.RecentlyChanged)]
    [InlineData(OutfitSort.Category)]
    public void Favourites_come_first_in_every_sort(OutfitSort sort)
    {
        // The favourite is last by name, category and date, so only its star can put it first.
        IReadOnlyList<Outfit> outfits = [O(1, "A", category: "A", created: 3), O(2, "B", category: "B", created: 2), O(3, "Z", category: "Z", favourite: true)];
        Assert.Equal([3L, 1L, 2L], OutfitGallery.Apply(outfits, new GalleryQuery(Sort: sort)).Select(o => o.Id));
        Assert.Equal([1L, 2L, 3L], OutfitGallery.Apply(outfits, new GalleryQuery(Sort: sort, FavouritesFirst: false)).Select(o => o.Id));
    }

    [Fact]
    public void Search_category_favourites_and_sort()
    {
        Assert.Equal(["Winter Sweater"], OutfitGallery.Apply(Six(), new GalleryQuery("cozy")).Select(o => o.Name));      // tag
        Assert.Equal(["Ball Gown"], OutfitGallery.Apply(Six(), new GalleryQuery("glittering")).Select(o => o.Name));     // mod name
        Assert.Equal(["Ball Gown"], OutfitGallery.Apply(Six(), new GalleryQuery("gown formal")).Select(o => o.Name));    // every word
        Assert.Equal(["Lost Picture", "Winter Sweater"], OutfitGallery.Apply(Six(), new GalleryQuery(Category: "casual")).Select(o => o.Name));
        Assert.Equal(["Glamourer: Raid", "No Picture Yet"], OutfitGallery.Apply(Six(), new GalleryQuery(Category: "")).Select(o => o.Name));
        Assert.Equal(["Ball Gown"], OutfitGallery.Apply(Six(), new GalleryQuery(FavouritesOnly: true)).Select(o => o.Name));
        Assert.Equal([5L, 6L, 2L, 4L, 3L, 1L], OutfitGallery.Apply(Six(), new GalleryQuery(Sort: OutfitSort.Newest)).Select(o => o.Id)); // favourite first
        Assert.Equal(["Ball Gown", "Lost Picture", "Winter Sweater", "Beach Day", "Glamourer: Raid", "No Picture Yet"],
            OutfitGallery.Apply(Six(), new GalleryQuery(Sort: OutfitSort.Category)).Select(o => o.Name));
    }

    [Theory]
    [InlineData(1000f, 240f, 10f, 4)]
    [InlineData(760f, 240f, 10f, 3)]
    [InlineData(1500f, 240f, 10f, 6)]
    [InlineData(200f, 240f, 10f, 1)]   // narrower than one card: still one column
    [InlineData(1000f, 400f, 10f, 2)]
    [InlineData(1000f, 160f, 10f, 5)]
    public void Columns_follow_the_width(float available, float card, float gap, int expected)
        => Assert.Equal(expected, GalleryLayout.Columns(available, card, gap));

    [Fact]
    public void Fit_keeps_the_whole_picture_and_its_shape()
    {
        var box = new Vector2(240, 320);
        var (offset, size) = GalleryLayout.Fit(1920, 1080, box); // landscape gpose shot: full width, letterboxed
        Assert.Equal(240f, size.X, 3);
        Assert.Equal(135f, size.Y, 3);
        Assert.Equal(92.5f, offset.Y, 3);

        (offset, size) = GalleryLayout.Fit(900, 1600, box);      // tall portrait: full height, pillarboxed
        Assert.Equal(320f, size.Y, 3);
        Assert.Equal(180f, size.X, 3);
        Assert.Equal(30f, offset.X, 3);

        Assert.Equal((Vector2.Zero, Vector2.Zero), GalleryLayout.Fit(0, 0, box)); // picture not loaded
    }

    [Fact]
    public void Fill_crops_the_centre_without_stretching()
    {
        var box = new Vector2(240, 320);
        var (uv0, uv1) = GalleryLayout.Fill(1920, 1080, box);
        Assert.Equal((0f, 1f), (uv0.Y, uv1.Y));
        var w = uv1.X - uv0.X;
        Assert.Equal(box.X / box.Y, w * 1920 / 1080, 3);         // shown part has the box's shape
        Assert.Equal(0.5f, (uv0.X + uv1.X) / 2, 3);              // centred

        (uv0, uv1) = GalleryLayout.Fill(900, 1600, box);
        Assert.Equal((0f, 1f), (uv0.X, uv1.X));
        Assert.Equal(box.X / box.Y, 900 / (1600 * (uv1.Y - uv0.Y)), 3);
    }

    private static ModSettings S(bool on, int priority = 0, string? option = null)
        => new(on, priority, option is null ? new Dictionary<string, IReadOnlyList<string>>() : new Dictionary<string, IReadOnlyList<string>> { ["Fit"] = [option] }, false, false);

    [Fact]
    public void The_fine_parts_of_a_look_are_compared_before_automation_skips_an_outfit()
    {
        const string look = """
            {"Equipment":{"Hat":{"Show":true,"Apply":true},"VieraEars":{"Show" :true,"Apply":true},"Body":{"ApplyCrest":true},"Head":{"Crest":true,"ApplyCrest":true}},"Bonus":{"Glasses":{"BonusId":2,"Apply":true}},
             "Parameters":{"SkinDiffuse":{"Red":0.5,"Apply":true},"LipDiffuse":{"Red":1,"Apply":false}},"Materials":{"A1":{"DiffuseR":0.25,"Mode":"Legacy"}}}
            """;
        OutfitSnapshot With(LookParts parts) => new(CaptureMode.CompleteOutfit, parts, look, [], "c");
        var all = With(LookParts.All);
        Assert.True(OutfitGallery.FinePartsMatch(all, look));
        Assert.False(OutfitGallery.FinePartsMatch(all, null));
        Assert.True(OutfitGallery.FinePartsMatch(all, look.Replace("\"Mode\":\"Legacy\"", "\"Mode\":\"Dawntrail\",\"Roughness\":0.5"))); // left over from another look
        Assert.True(OutfitGallery.FinePartsMatch(all, look.Replace("\"Materials\":{", "\"Materials\":{\"B1\":{\"DiffuseR\":1},")));
        Assert.True(OutfitGallery.FinePartsMatch(all, look.Replace("\"Red\":1,", "\"Red\":9,").Replace("\"Show\":true,\"Apply\":true", "\"Show\":true,\"Apply\":false")));
        foreach (var (from, to, part) in new[]
                 {
                     ("\"Show\" :true", "\"Show\" :false", LookParts.Equipment), ("\"Crest\":true,", "", LookParts.Equipment),
                     ("\"Body\":{", "\"Body\":{\"Crest\":true,", LookParts.Equipment),
                     ("\"Show\":true", "\"Show\":false", LookParts.Equipment), ("\"BonusId\":2", "\"BonusId\":3", LookParts.Equipment),
                     ("0.5", "0.6", LookParts.Customization), ("0.25", "0.3", LookParts.AdvancedDyes), ("\"A1\"", "\"A2\"", LookParts.AdvancedDyes),
                     (",\"Materials\":{\"A1\":{\"DiffuseR\":0.25,\"Mode\":\"Legacy\"}}", "", LookParts.AdvancedDyes),
                 })
        {
            var now = look.Replace(from, to);
            Assert.NotEqual(look, now);
            Assert.False(OutfitGallery.FinePartsMatch(all, now));
            Assert.True(OutfitGallery.FinePartsMatch(With(LookParts.Glamourer & ~part), now)); // a part that is not ticked does not count
        }
    }

    [Fact]
    public void Applied_only_when_everything_it_restores_is_in_place()
    {
        var mod = new OutfitMod(new ModId("Top"), "Top", new Dictionary<string, IReadOnlyList<string>> { ["Fit"] = ["Loose"] }, 7);
        var snapshot = new OutfitSnapshot(CaptureMode.CompleteOutfit, LookParts.All, Look, [], "c");
        var outfit = O(1, "o", mods: [mod], snapshot: snapshot);
        var right = new Dictionary<ModId, ModSettings> { [mod.Mod] = S(true, 7, "Loose") };

        Assert.True(OutfitGallery.IsApplied(outfit, right, Look));
        Assert.False(OutfitGallery.IsApplied(outfit, right, null));                                                    // look unknown
        Assert.False(OutfitGallery.IsApplied(outfit, new Dictionary<ModId, ModSettings> { [mod.Mod] = S(false, 7, "Loose") }, Look));
        Assert.False(OutfitGallery.IsApplied(outfit, new Dictionary<ModId, ModSettings> { [mod.Mod] = S(true, 7, "Tight") }, Look));
        Assert.False(OutfitGallery.IsApplied(outfit, new Dictionary<ModId, ModSettings> { [mod.Mod] = S(true, 2, "Loose") }, Look));
        Assert.False(OutfitGallery.IsApplied(outfit, right, Look.Replace("\"ItemId\":5", "\"ItemId\":6")));            // other gear
        Assert.False(OutfitGallery.IsApplied(outfit, right, Look.Replace("\"Stain\":3", "\"Stain\":4")));              // other dye
        Assert.False(OutfitGallery.IsApplied(outfit, right, Look.Replace("\"Value\":4", "\"Value\":9")));              // other hair

        // Parts that are not restored are not compared.
        var gearOnly = outfit with { Snapshot = snapshot with { Parts = LookParts.Equipment | LookParts.EnabledMods } };
        Assert.True(OutfitGallery.IsApplied(gearOnly, new Dictionary<ModId, ModSettings> { [mod.Mod] = S(true, 2, "Tight") },
            Look.Replace("\"Stain\":3", "\"Stain\":4").Replace("\"Value\":4", "\"Value\":9")));
    }

    [Fact]
    public void Designs_and_empty_outfits_are_never_reported_as_applied()
    {
        var on = new Dictionary<ModId, ModSettings> { [new ModId("GownMod")] = S(true) };
        Assert.False(OutfitGallery.IsApplied(O(6, "design", design: Guid.NewGuid(), mods: [new OutfitMod(new ModId("GownMod"), "g", NoOptions)]), on, Look));
        Assert.False(OutfitGallery.IsApplied(O(4, "nothing"), on, Look));
        Assert.True(OutfitGallery.IsApplied(O(5, "old outfit", mods: [new OutfitMod(new ModId("GownMod"), "g", NoOptions)]), on, null)); // mods only
    }
}
