using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;
using Wardrobe.Core.Classification;
using Wardrobe.Core.Library;
using Wardrobe.Core.Resources;

namespace Wardrobe.Core.Tests;

public sealed class CompatibilityAnalyzerTests
{
    private static GameResource[] R(params string[] paths) => paths.Select(GamePathParser.Parse).ToArray();

    private static DerivedTag Text(string tag) => new(tag, 0.85, "B:metadata", ["Mod name mentions it"]);

    [Theory]
    [InlineData("0101", "Hyur Midlander ♂", BodyGender.Male)]
    [InlineData("0201", "Hyur Midlander ♀", BodyGender.Female)]
    [InlineData("1201", "Lalafell ♀", BodyGender.Female)]
    [InlineData("1401", "Au Ra ♀", BodyGender.Female)]
    [InlineData("1501", "Hrothgar ♂", BodyGender.Male)]
    [InlineData("1801", "Viera ♀", BodyGender.Female)]
    [InlineData("0804", "Miqo'te ♀ NPC", BodyGender.Female)]
    public void Race_codes_map_to_names_and_genders(string code, string name, BodyGender gender)
    {
        var race = CompatibilityAnalyzer.Race(code)!;
        Assert.Equal(name, race.Name);
        Assert.Equal(gender, race.Gender);
    }

    [Fact]
    public void Only_models_and_human_parts_count_not_shared_gear_textures()
    {
        var result = CompatibilityAnalyzer.Analyze(R(
            "chara/equipment/e6169/model/c0201e6169_top.mdl",
            "chara/equipment/e6169/material/v0002/mt_c0101e6169_top_b.mtrl",
            "chara/equipment/e6169/texture/v02_c0101e6169_top_b_norm.tex",
            "chara/human/c1401/obj/tail/t0001/texture/--c1401t0001_etc_d.tex"), []);

        Assert.Equal(["race:midlander-f", "race:aura-f", "gender:female"], result.FileTags.Select(t => t.Tag));
    }

    [Fact]
    public void Matching_framework_gets_consistency_evidence()
    {
        var result = CompatibilityAnalyzer.Analyze(R("chara/equipment/e0797/model/c0201e0797_top.mdl"), [Text("body:bibo+")]);
        var tag = Assert.Single(result.TextTags);
        Assert.Equal(0.85, tag.Confidence);
        Assert.Contains(tag.Evidence, e => e.StartsWith("Consistent with the files: female", StringComparison.Ordinal));
        Assert.DoesNotContain(result.FileTags, t => t.Tag == CompatibilityAnalyzer.MismatchTag);
    }

    [Fact]
    public void Framework_for_the_other_gender_is_flagged_and_downgraded()
    {
        var result = CompatibilityAnalyzer.Analyze(R("chara/equipment/e6169/model/c0201e6169_top.mdl"), [Text("body:tbse"), Text("feature:scales")]);

        var tbse = result.TextTags.Single(t => t.Tag == "body:tbse");
        Assert.Equal(0.3, tbse.Confidence);
        Assert.Equal(0.85, result.TextTags.Single(t => t.Tag == "feature:scales").Confidence);
        var mismatch = Assert.Single(result.FileTags, t => t.Tag == CompatibilityAnalyzer.MismatchTag);
        Assert.Contains("TBSE (male body)", mismatch.Evidence.Single());
    }

    [Fact]
    public void Accessories_never_decide_gender_because_their_models_are_shared()
    {
        var result = CompatibilityAnalyzer.Analyze(R("chara/accessory/a0123/model/c0101a0123_rir.mdl"), [Text("body:bibo+")]);
        Assert.Contains(result.FileTags, t => t.Tag == "race:midlander-m");
        Assert.DoesNotContain(result.FileTags, t => t.Tag.StartsWith(CompatibilityAnalyzer.GenderTagPrefix, StringComparison.Ordinal));
        Assert.Equal(0.85, Assert.Single(result.TextTags).Confidence);
    }

    [Fact]
    public void Both_genders_or_no_body_files_leave_text_tags_alone()
    {
        var both = CompatibilityAnalyzer.Analyze(R("chara/equipment/e0001/model/c0101e0001_top.mdl", "chara/equipment/e0001/model/c0201e0001_top.mdl"), [Text("body:tbse")]);
        Assert.Equal(["race:midlander-m", "race:midlander-f", "gender:male", "gender:female"], both.FileTags.Select(t => t.Tag));
        Assert.Equal(0.85, both.TextTags.Single().Confidence);

        var none = CompatibilityAnalyzer.Analyze(R("chara/action/emote/dance_elezen_start.tmb"), [Text("body:tbse")]);
        Assert.Empty(none.FileTags);
        Assert.Same(none.TextTags[0], none.TextTags.Single());
    }
}

public sealed class LibraryReportBuilderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ModAnalysis A(string id, string category, params DerivedTag[] tags)
        => new(new ModId(id), "fp", new ModContents(new ModId(id), "x", 4, []), new Dictionary<string, GameResource>(),
            [new CategoryClaim(category, 0.95, true, 1, "A:resources", ["e"])], [], tags);

    private static DerivedTag C(string tag, params string[] evidence) => new(tag, 0.95, CompatibilityAnalyzer.Stage, evidence);

    [Fact]
    public async Task Report_finds_duplicates_overlap_winners_compatibility_and_folders()
    {
        var engine = new FakeEngine();
        var store = new RecordingStore();
        await store.SaveAnalysesAsync(
        [
            A("dress", "clothing/dresses", C("gender:female")),
            A("dress-copy", "clothing/dresses", C("gender:female")),
            A("dress (2)", "clothing/dresses"),
            A("top", "clothing/tops", C("gender:female"), C(CompatibilityAnalyzer.MismatchTag, "Mentions TBSE (male body) but only has female model files (c0201)")),
            A("lala", "clothing/tops", C("race:lalafell-f"), C("gender:female"), C("gender:male")),
        ], Ct);
        using var lib = new ModLibraryService(engine);
        using var sync = new LibrarySyncService(engine, lib, new LibraryIndexer(engine, store));
        using var index = new CategoryIndex(store, sync);
        await index.ReloadAsync(Ct);

        ModRow Row(string id, string name, bool on, int prio) => new(new ModId(id), name, on, prio, false, true);
        IReadOnlyList<ModRow> mods =
        [
            Row("dress", "Dress", true, 5), Row("dress-copy", "Dress copy", false, 0), Row("dress (2)", "dress", false, 0),
            Row("top", "Top", true, 5), Row("lala", "Lala top", true, 1),
        ];
        IReadOnlyList<FileOverlap> overlaps =
        [
            new(new ModId("dress"), new ModId("dress-copy"), 10, 10, 10, "chara/equipment/e0001/model/c0201e0001_top.mdl"),
            new(new ModId("lala"), new ModId("top"), 3, 8, 12, "chara/equipment/e0002/model/c0201e0002_top.mdl"),
            new(new ModId("dress"), new ModId("top"), 1, 10, 12, "chara/common/texture/id_16.tex"),
        ];
        var paths = new Dictionary<ModId, string> { [new ModId("dress")] = "Clothing/Dresses/Dress", [new ModId("top")] = "Clothing/Tops/Top" };

        var r = LibraryReportBuilder.Build(mods, index, overlaps, paths, null, 2, DateTimeOffset.Now);

        Assert.Equal(5, r.Overview.Mods);
        Assert.Equal(2, r.Overview.WithoutMetadata);
        // Same game files but different names = alternatives (e.g. colour variants), not duplicates.
        var dup = Assert.Single(r.Duplicates);
        Assert.Equal(("Dress", "dress", "Same name, different game files"), (dup.NameA, dup.NameB, dup.Reason));
        var alt = Assert.Single(r.Alternatives!);
        Assert.Equal(["Dress", "Dress copy"], alt.Mods.Select(m => m.Name));
        Assert.Equal((10, 1), (alt.SharedFiles, alt.Enabled));

        Assert.Equal(2, r.Overlaps.Count);
        var lalaTop = r.Overlaps.Single(o => o.NameA == "Lala top");
        Assert.True(lalaTop.BothEnabled);
        Assert.Equal("Top", lalaTop.Winner);
        var tied = r.Overlaps.Single(o => o.NameA == "Dress");
        Assert.Null(tied.Winner);

        Assert.Equal((3, 0, 1, 1, 1), (r.Compatibility.FemaleOnly, r.Compatibility.MaleOnly, r.Compatibility.Both, r.Compatibility.NoRaceFiles, r.Compatibility.WithOwnLalafell));
        Assert.Equal("Top", Assert.Single(r.Compatibility.Mismatches).Name);

        Assert.Null(r.FoldersUnavailable);
        Assert.Equal(["(top level)", "Clothing/Dresses", "Clothing/Tops"], r.Folders.Select(f => f.Folder));
        Assert.Contains("Lala top", LibraryReportText.Format(r));
    }

    [Fact]
    public void Missing_organization_paths_are_reported_not_hidden()
    {
        var engine = new FakeEngine();
        var store = new RecordingStore();
        using var lib = new ModLibraryService(engine);
        using var sync = new LibrarySyncService(engine, lib, new LibraryIndexer(engine, store));
        using var index = new CategoryIndex(store, sync);
        var r = LibraryReportBuilder.Build([], index, [], null, "Penumbra is not loaded.", 0, DateTimeOffset.Now);
        Assert.Equal("Penumbra is not loaded.", r.FoldersUnavailable);
        Assert.Empty(r.Folders);
    }

    [Theory]
    [InlineData("[HS] Arwen", "hs arwen")]
    [InlineData("Milky Way, Crop Hoodie", "MILKYWAY crop-hoodie")]
    public void Names_compare_ignoring_case_spaces_and_punctuation(string a, string b)
        => Assert.Equal(LibraryReportBuilder.NormalizeName(a), LibraryReportBuilder.NormalizeName(b));
}
