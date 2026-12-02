using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;
using Wardrobe.Core.Classification;

namespace Wardrobe.Core.Tests;

public class MetadataClassifierTests
{
    private static CategoryClaim A(string key) => new(key, 0.95, true, 1, ResourceClassifier.Stage, ["files"]);

    private static ModContents Mod(string name, string[]? options = null, string? description = null, string[]? tags = null, string folder = "folder")
        => new(new ModId(folder), "fp", 4,
            [new ModOptionContents(null, null, [], new Dictionary<string, int>()),
             .. (options ?? []).Select(o => new ModOptionContents("Group", o, [], new Dictionary<string, int>()))],
            null, new ModText(name, null, description, tags ?? []));

    private static string[] Keys(ModContents m, params string[] stageA)
        => MetadataClassifier.Classify(m, stageA.Select(A).ToList()).Claims.Select(c => c.CategoryKey).Order().ToArray();

    private static string[] TagsOf(ModContents m, params string[] stageA)
        => MetadataClassifier.Classify(m, stageA.Select(A).ToList()).Tags.Select(t => t.Tag).Order().ToArray();

    [Fact]
    public void Refines_only_when_files_support_the_parent()
    {
        Assert.Equal(["clothing/tops/crop-tops", "clothing/tops/sweaters"], Keys(Mod("Milky Way, Crop Hoodie"), "clothing/tops"));
        // Same name, but the files are a bracelet: text never invents a body-slot category.
        Assert.Empty(Keys(Mod("Charm Standalone Jacket"), "accessories/bracelets"));
    }

    [Fact]
    public void Uses_option_names_and_creator_tags()
    {
        Assert.Equal(["clothing/bottoms/skirts", "clothing/shoes/heels"], Keys(Mod("Layerlush", ["Skirt", "Heels"]), "clothing/bottoms", "clothing/shoes"));
        Assert.Equal(["clothing/shoes/boots"], Keys(Mod("Powder Snow", tags: ["boots"]), "clothing/shoes"));
    }

    [Theory]
    [InlineData("Cropping guide")]
    [InlineData("Petticoat")]
    [InlineData("Brassiere-free")]
    public void Matches_whole_words_only(string name)
        => Assert.Empty(Keys(Mod(name), "clothing/tops", "clothing/bottoms"));

    [Theory]
    [InlineData("No belts")]
    [InlineData("Without cape")]
    [InlineData("Less clipping with horns")]
    [InlineData("Hide skirt")]
    [InlineData("No Scales - Detailed")]
    public void Negated_mentions_do_not_count(string option)
    {
        var m = Mod("Outfit", [option]);
        Assert.Empty(Keys(m, "clothing/tops", "clothing/bottoms", "appearance"));
        Assert.Empty(TagsOf(m));
    }

    [Fact]
    public void A_later_positive_mention_still_counts()
        => Assert.Equal(["accessories/belts"], Keys(Mod("Outfit", ["No belts", "With belts"]), "clothing/tops"));

    [Fact]
    public void Description_drives_tags_but_never_categories()
    {
        var m = Mod("Outfit", description: "Fit to Bibo+ legs. Includes a skirt.");
        Assert.Empty(Keys(m, "clothing/bottoms"));
        var tag = MetadataClassifier.Classify(m, [A("clothing/bottoms")]).Tags.Single();
        Assert.Equal("body:bibo+", tag.Tag);
        Assert.Equal(0.5, tag.Confidence);
        Assert.StartsWith("Description", tag.Evidence.Single());
    }

    [Theory]
    [InlineData("Lux's Sweet True Lies for TBSE + Slim", "body:tbse")]
    [InlineData("[Bibo+] Outfit", "body:bibo+")]
    [InlineData("Outfit (YAB L)", "body:yab")]
    [InlineData("Gen3 body edit", "body:gen3")]
    [InlineData("Kugane Summerset Scales+", "feature:scales")]
    public void Detects_framework_and_feature_tags(string name, string expected)
        => Assert.Contains(expected, TagsOf(Mod(name)));

    [Theory]
    [InlineData("True colours")]
    [InlineData("Fits the body nicely")]
    public void Framework_abbreviations_need_whole_words(string name)
        => Assert.Empty(TagsOf(Mod(name)));

    [Fact]
    public void Running_ignores_home_run_and_sprint_vfx()
        => Assert.Empty(Keys(Mod("Miracle Trickshot", ["Home Run", "Sprint VFX-start"]), "animations/emotes"));

    [Fact]
    public void Analysis_merges_stage_b_and_fingerprints_both_versions()
    {
        var contents = new ModContents(new ModId("m"), "fp", 4,
            [new ModOptionContents(null, null, [new ResourceRedirect("chara/equipment/e0001/model/c0201e0001_dwn.mdl", "x", RedirectKind.File)], new Dictionary<string, int>())],
            null, new ModText("Pleated Skirt for Bibo+", null, null, []));
        var a = ModAnalyzer.Analyze(contents);
        Assert.Contains(a.Claims, c => c.CategoryKey == "clothing/bottoms" && c.Stage == ResourceClassifier.Stage);
        Assert.Contains(a.Claims, c => c.CategoryKey == "clothing/bottoms/skirts" && c.Stage == MetadataClassifier.Stage);
        Assert.Equal(["body:bibo+"], a.Tags!.Where(t => t.Stage == MetadataClassifier.Stage).Select(t => t.Tag));
        Assert.StartsWith($"A{ResourceClassifier.Version}B{MetadataClassifier.Version}C{CompatibilityAnalyzer.Version}:", a.Fingerprint);
    }
}
