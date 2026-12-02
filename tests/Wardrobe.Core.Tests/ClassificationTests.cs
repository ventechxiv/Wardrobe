using System.Text;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;
using Wardrobe.Core.Classification;
using Wardrobe.Core.Formats.Penumbra;
using Wardrobe.Core.Library;
using Wardrobe.Core.Resources;

namespace Wardrobe.Core.Tests;

public class GamePathParserTests
{
    [Theory]
    // Paths taken from the shapes observed in the user's library.
    [InlineData("chara/equipment/e9071/model/c0201e9071_top.mdl", ResourceDomain.Equipment, "0201", 9071, "top", null)]
    [InlineData("chara/equipment/e9071/material/v0006/mt_c0201e9071_dwn_a.mtrl", ResourceDomain.Equipment, "0201", 9071, "dwn", null)]
    [InlineData("chara/equipment/e6075/texture/v01_c0201e6075_dwn_m.tex", ResourceDomain.Equipment, "0201", 6075, "dwn", null)]
    [InlineData("chara/equipment/e0100/texture/v01_shared_norm.tex", ResourceDomain.Equipment, null, 100, null, null)]
    [InlineData("chara/accessory/a0050/model/c0201a0050_ear.mdl", ResourceDomain.Accessory, "0201", 50, "ear", null)]
    [InlineData("chara/accessory/a0050/material/v0001/mt_c0201a0050_rir_a.mtrl", ResourceDomain.Accessory, "0201", 50, "rir", null)]
    [InlineData("chara/human/c0201/obj/hair/h0102/model/c0201h0102_hir.mdl", ResourceDomain.Human, "0201", 102, null, "hair")]
    [InlineData("chara/human/c0801/obj/face/f0001/material/mt_c0801f0001_iri_a.mtrl", ResourceDomain.Human, "0801", 1, null, "eye")]
    [InlineData("chara/human/c0801/obj/face/f0001/model/c0801f0001_fac.mdl", ResourceDomain.Human, "0801", 1, null, "face")]
    [InlineData("chara/human/c1801/obj/zear/z0001/model/c1801z0001_zer.mdl", ResourceDomain.Human, "1801", 1, null, "zear")]
    [InlineData("chara/human/c0801/obj/tail/t0001/model/c0801t0001_til.mdl", ResourceDomain.Human, "0801", 1, null, "tail")]
    [InlineData("chara/monster/m8009/obj/body/b0001/model/m8009b0001.mdl", ResourceDomain.Monster, null, 8009, null, "obj")]
    [InlineData("chara/weapon/w0101/obj/body/b0001/model/w0101b0001.mdl", ResourceDomain.Weapon, null, 101, null, null)]
    public void Decodes_object_paths(string path, ResourceDomain domain, string? race, int? id, string? slot, string? part)
    {
        var r = GamePathParser.Parse(path);
        Assert.Equal(domain, r.Domain);
        Assert.Equal(race, r.RaceCode);
        Assert.Equal(id, r.PrimaryId);
        Assert.Equal(slot, r.Slot);
        Assert.Equal(part, r.Part);
    }

    [Theory]
    [InlineData("chara/weapon/w0201/obj/body/b0043/model/w0201b0043.mdl", "b0043")]
    [InlineData("chara/monster/m0651/obj/body/b0002/material/v0001/mt_m0651b0002_a.mtrl", "b0002")]
    [InlineData("chara/monster/m0651/skeleton/base/b0001/skl_m0651b0001.sklb", null)]
    public void Captures_weapon_body_and_monster_base(string path, string? expected)
        => Assert.Equal(expected, GamePathParser.Parse(path).Section);

    [Fact]
    public void Decodes_animation_paths_with_section_and_name()
    {
        var r = GamePathParser.Parse("chara/human/c0801/animation/a0001/bt_common/emote/dance04_loop.pap");
        Assert.Equal("animation", r.Part);
        Assert.Equal("bt_common/emote", r.Section);
        Assert.Equal("dance04_loop", r.Name);

        var f = GamePathParser.Parse("chara/human/c0801/animation/f0003/nonresident/worry.pap");
        Assert.Equal("facial", f.Part);
    }

    [Theory]
    [InlineData(@"Chara\Equipment\E0001\Model\C0201E0001_TOP.mdl", "chara/equipment/e0001/model/c0201e0001_top.mdl")]
    [InlineData("/vfx/common/eff/x.avfx", "vfx/common/eff/x.avfx")]
    public void Normalizes_case_and_separators(string raw, string expected)
        => Assert.Equal(expected, GamePathParser.Parse(raw).Path);

    [Theory]
    [InlineData("vfx/common/eff/a.avfx", ResourceDomain.Vfx)]
    [InlineData("sound/voice/vo_emote/1.scd", ResourceDomain.Sound)]
    [InlineData("ui/icon/060000/060001.tex", ResourceDomain.Ui)]
    [InlineData("bgcommon/hou/indoor/general/0001/bgparts/fun_b0_m0001.mdl", ResourceDomain.Background)]
    [InlineData("card draw vfx/texture/a.atex", ResourceDomain.Custom)]
    [InlineData("chara/common/texture/eye01_base.tex", ResourceDomain.CommonTexture)]
    [InlineData("chara/action/ability/abl001.tmb", ResourceDomain.ActionTimeline)]
    [InlineData("garbage", ResourceDomain.Unknown)]
    public void Decodes_other_domains(string path, ResourceDomain domain)
        => Assert.Equal(domain, GamePathParser.Parse(path).Domain);
}

public class ResourceClassifierTests
{
    private static IReadOnlyList<CategoryClaim> Classify(params string[] paths)
        => ResourceClassifier.Classify(paths.Select(GamePathParser.Parse));

    private static string[] Primary(IReadOnlyList<CategoryClaim> claims)
        => claims.Where(c => c.IsPrimary).Select(c => c.CategoryKey).Order().ToArray();

    [Fact]
    public void Gear_slots_map_to_clothing_and_accessories()
    {
        Assert.Equal(["clothing/tops"], Primary(Classify("chara/equipment/e0001/model/c0201e0001_top.mdl")));
        Assert.Equal(["accessories/hats"], Primary(Classify("chara/equipment/e0001/model/c0201e0001_met.mdl")));
        Assert.Equal(["accessories/rings"], Primary(Classify("chara/accessory/a0001/model/c0201a0001_ril.mdl")));
    }

    [Fact]
    public void Body_legs_and_feet_together_add_full_outfit()
    {
        var claims = Classify(
            "chara/equipment/e0001/model/c0201e0001_top.mdl",
            "chara/equipment/e0001/model/c0201e0001_dwn.mdl",
            "chara/equipment/e0001/model/c0201e0001_sho.mdl");
        Assert.Equal(["clothing/bottoms", "clothing/full-outfits", "clothing/shoes", "clothing/tops"], Primary(claims));
    }

    [Fact]
    public void Minor_shared_textures_stay_secondary()
    {
        var hair = Enumerable.Range(0, 20).Select(i => $"chara/human/c0201/obj/hair/h0102/model/c0201h0102_hir{i}.mdl");
        var claims = Classify([.. hair, "chara/common/texture/id_01.tex"]);
        Assert.Equal(["appearance/hair"], Primary(claims));
        Assert.Contains(claims, c => c.CategoryKey == "other/shared-resources" && !c.IsPrimary);
    }

    [Theory]
    [InlineData("dance04_loop", "emote", "animations/dancing")]
    [InlineData("j_pose01_loop", "emote", "animations/sitting")]
    [InlineData("s_pose02_loop", "emote", "animations/sitting")]
    [InlineData("l_pose01_loop", "emote", "animations/sleeping")]
    [InlineData("pose03_loop", "emote", "animations/poses")]
    [InlineData("loop_emot12_loop", "emote_sp", "animations/emotes")]
    [InlineData("idle_sp_1", "resident", "animations/idles")]
    [InlineData("move_a", "resident", "animations/walking")]
    [InlineData("ws_s01", "ws", "animations/combat")]
    public void Animation_names_map_to_animation_categories(string file, string sub, string expected)
        => Assert.Equal([expected], Primary(Classify($"chara/human/c0801/animation/a0001/bt_common/{sub}/{file}.pap")));

    [Fact]
    public void Without_game_data_creature_models_stay_unresolved()
    {
        // m8xxx were once guessed to be props; game data showed they are minions (see GameDataIndexTests).
        Assert.Equal(["other/creatures"], Primary(Classify("chara/monster/m8009/obj/body/b0001/model/m8009b0001.mdl")));
        Assert.Equal(["other/creatures"], Primary(Classify("chara/monster/m0651/obj/body/b0001/model/m0651b0001.mdl")));
    }

    [Fact]
    public void Racial_scaling_manipulations_classify_without_files()
    {
        var claims = ResourceClassifier.Classify([], new Dictionary<string, int> { ["Rsp"] = 60 });
        Assert.Equal(["appearance/body-scaling"], Primary(claims));
    }

    [Fact]
    public void Every_claim_carries_evidence_and_a_valid_category()
    {
        var claims = Classify(
            "chara/human/c0801/obj/face/f0001/material/mt_c0801f0001_iri_a.mtrl",
            "vfx/common/eff/a.avfx",
            "sound/voice/vo_emote/1.scd");
        Assert.All(claims, c =>
        {
            Assert.NotEmpty(c.Evidence);
            Assert.NotNull(Taxonomy.Find(c.CategoryKey));
            Assert.Equal(ResourceClassifier.Stage, c.Stage);
        });
    }

    [Fact]
    public void Taxonomy_keys_are_unique_and_parents_exist()
    {
        Assert.Equal(Taxonomy.BuiltIn.Count, Taxonomy.BuiltIn.Select(c => c.Key).Distinct().Count());
        Assert.All(Taxonomy.BuiltIn.Where(c => c.ParentKey is not null), c => Assert.NotNull(Taxonomy.Find(c.ParentKey!)));
    }
}

public class ContentsAndAnalysisTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Meta = """
    {
      "FileVersion": 4, "Name": "Outfit",
      "DefaultData": { "Files": { "chara/equipment/e0001/model/c0201e0001_top.mdl": "top.mdl" },
                       "FileSwaps": { "chara/equipment/e0001/model/c0201e0001_sho.mdl": "chara/equipment/e0002/model/c0201e0002_sho.mdl" },
                       "Manipulations": [ { "Type": "Eqdp" }, { "Type": "Eqdp" } ] },
      "Groups": [ { "Name": "Legs", "Type": "Single", "Options": [
          { "Name": "Skirt", "Files": { "chara/equipment/e0001/model/c0201e0001_dwn.mdl": "skirt.mdl" } },
          { "Name": "None", "Files": {} } ] } ]
    }
    """;

    private static ModContents Read(string json) => PenumbraContentsReader.Parse(Encoding.UTF8.GetBytes(json), new ModId("m"));

    [Fact]
    public void Reads_default_and_every_option_including_swaps_and_manipulations()
    {
        var c = Read(Meta);
        Assert.Equal(3, c.Options.Count);
        var def = c.Options[0];
        Assert.True(def.IsDefault);
        Assert.Equal(string.Empty, def.Key);
        Assert.Equal([RedirectKind.File, RedirectKind.Swap], def.Redirects.Select(r => r.Kind));
        Assert.Equal(2, def.ManipulationCounts["Eqdp"]);
        Assert.Equal("Legs/Skirt", c.Options[1].Key);
    }

    [Fact]
    public void Analysis_covers_all_options_not_just_selected_ones()
    {
        var a = ModAnalyzer.Analyze(Read(Meta));
        Assert.Equal(3, a.Resources.Count);
        Assert.Contains(a.Claims, c => c.CategoryKey == "clothing/full-outfits" && c.IsPrimary);
    }

    [Fact]
    public void Fingerprint_changes_with_content()
    {
        var a = Read(Meta).Fingerprint;
        var b = Read(Meta.Replace("Skirt", "Pants")).Fingerprint;
        Assert.NotEqual(a, b);
        Assert.Equal(a, Read(Meta).Fingerprint);
        Assert.StartsWith($"A{ResourceClassifier.Version}B{MetadataClassifier.Version}C{CompatibilityAnalyzer.Version}:", ModAnalyzer.FingerprintFor(Read(Meta)));
    }

    [Fact]
    public void Old_format_is_reported_not_guessed()
    {
        var c = Read("""{ "FileVersion": 3, "Name": "Old" }""");
        Assert.Empty(c.Options);
        Assert.NotNull(c.Warning);
        var a = ModAnalyzer.Analyze(c);
        Assert.Equal(Taxonomy.Unclassified, a.Claims.Single().CategoryKey);
        Assert.Contains("FileVersion 3", a.Claims.Single().Evidence.Single());
    }

    [Fact]
    public async Task Indexer_skips_mods_whose_fingerprint_is_unchanged()
    {
        var e = new FakeEngine
        {
            Caps = new EngineCapabilitySetBuilder()
                .Supported(EngineCapability.EnumerateMods)
                .Supported(EngineCapability.ReadModContents)
                .Build(),
        };
        var id = new ModId("m");
        e.InstalledMods[id] = "Outfit";
        e.Contents[id] = Read(Meta);
        var store = new RecordingStore();
        var indexer = new LibraryIndexer(e, store);

        Assert.Equal(1, (await indexer.FullScanAsync(Ct)).Analyzed);
        Assert.Equal(0, (await indexer.FullScanAsync(Ct)).Analyzed);

        e.Contents[id] = Read(Meta.Replace("Skirt", "Pants"));
        Assert.Equal(1, (await indexer.FullScanAsync(Ct)).Analyzed);
        Assert.Equal(2, store.SavedAnalyses.Count);
    }
}
