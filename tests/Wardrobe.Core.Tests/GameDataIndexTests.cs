using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.GameData;
using Wardrobe.Contracts.Library;
using Wardrobe.Core.Classification;
using Wardrobe.Core.GameData;
using Wardrobe.Core.Resources;

namespace Wardrobe.Core.Tests;

public class GameDataIndexTests
{
    // Shapes mirror real rows verified against the game files (see docs/API_COMPATIBILITY.md).
    internal static GameDataSnapshot Snapshot() => new("test",
        [
            new EquipmentModel(1, "Gentlebean Parka", "top", 9071, 1),
            new EquipmentModel(2, "Gentlebean Parka (Red)", "top", 9071, 2),
            new EquipmentModel(3, "Some Ring", "rir", 50, 1),
            new EquipmentModel(3, "Some Ring", "ril", 50, 1),
        ],
        [new WeaponModel(10, "Dated Bronze Dagger", 201, 40, 1)],
        [
            new CreatureModel(GameEntityKind.Mount, 100, "Hybodus", 900, 3, 651, 1, 1),
            new CreatureModel(GameEntityKind.Minion, 200, "Chigoe larva", 901, 3, 8009, 1, 1),
            new CreatureModel(GameEntityKind.FashionAccessory, 300, "Parasol", 902, 3, 6001, 1, 1),
            new CreatureModel(GameEntityKind.FashionAccessory, 301, "Paper Parasol", 903, 3, 6001, 2, 1),
        ],
        [new EmoteTimelines(50, "Change Pose", ["emote/pose05_loop", "emote/pose05_start"])]);

    private static readonly GameDataIndex Index = new(Snapshot());

    private static string[] Names(string path) => Index.Resolve(GamePathParser.Parse(path)).Select(i => i.Name).ToArray();

    [Fact]
    public void Equipment_resolves_all_variants_of_the_set_and_slot()
        => Assert.Equal(["Gentlebean Parka", "Gentlebean Parka (Red)"], Names("chara/equipment/e9071/model/c0201e9071_top.mdl"));

    [Fact]
    public void Wrong_slot_or_unknown_set_resolves_nothing()
    {
        Assert.Empty(Names("chara/equipment/e9071/model/c0201e9071_dwn.mdl"));
        Assert.Empty(Names("chara/equipment/e9999/model/c0201e9999_top.mdl"));
    }

    [Fact]
    public void Rings_resolve_from_either_hand()
    {
        Assert.Equal(["Some Ring"], Names("chara/accessory/a0050/model/c0201a0050_ril.mdl"));
        Assert.Equal(["Some Ring"], Names("chara/accessory/a0050/model/c0201a0050_rir.mdl"));
    }

    [Fact]
    public void Weapons_need_matching_body()
    {
        Assert.Equal(["Dated Bronze Dagger"], Names("chara/weapon/w0201/obj/body/b0040/model/w0201b0040.mdl"));
        Assert.Empty(Names("chara/weapon/w0201/obj/body/b0041/model/w0201b0041.mdl"));
    }

    [Fact]
    public void Monster_base_narrows_results_and_skeletons_match_all_bases()
    {
        Assert.Equal(["Paper Parasol"], Names("chara/monster/m6001/obj/body/b0002/model/m6001b0002.mdl"));
        Assert.Equal(["Parasol", "Paper Parasol"], Names("chara/monster/m6001/skeleton/base/b0001/skl_m6001b0001.sklb"));
    }

    [Fact]
    public void Emote_animation_resolves_by_timeline_key()
        => Assert.Equal(["Change Pose"], Names("chara/human/c0801/animation/a0001/bt_common/emote/pose05_loop.pap"));

    [Fact]
    public void Version_is_stable_and_content_sensitive()
    {
        Assert.Equal(Index.Version, new GameDataIndex(Snapshot()).Version);
        var changed = Snapshot() with { Emotes = [new EmoteTimelines(50, "Change Pose", ["emote/pose06_loop"])] };
        Assert.NotEqual(Index.Version, new GameDataIndex(changed).Version);
    }

    [Theory]
    [InlineData("chara/monster/m0651/obj/body/b0001/model/m0651b0001.mdl", "other/mounts")]
    [InlineData("chara/monster/m8009/obj/body/b0001/model/m8009b0001.mdl", "other/minions")]
    [InlineData("chara/monster/m6001/obj/body/b0001/model/m6001b0001.mdl", "accessories/fashion")]
    [InlineData("chara/monster/m0999/obj/body/b0001/model/m0999b0001.mdl", "other/creatures")]
    public void Game_data_classifies_creature_models(string path, string expected)
    {
        var claims = ResourceClassifier.Classify([GamePathParser.Parse(path)], null, Index.Resolve);
        Assert.Equal(expected, claims.Single(c => c.IsPrimary).CategoryKey);
    }

    [Fact]
    public void Analysis_lists_affected_items_and_names_them_in_evidence()
    {
        var contents = new ModContents(new ModId("m"), "fp", 4,
            [new ModOptionContents(null, null, [new ResourceRedirect("chara/monster/m8009/obj/body/b0001/model/m8009b0001.mdl", "ball.mdl", RedirectKind.File)], new Dictionary<string, int>())]);
        var a = ModAnalyzer.Analyze(contents, Index);
        Assert.Equal([(GameEntityKind.Minion, "Chigoe larva")], a.AffectedItems!.Select(i => (i.Kind, i.Name)));
        Assert.Contains("Chigoe larva", a.Claims.Single().Evidence.Single());
        Assert.Contains($":G{Index.Version}:", a.Fingerprint);
        Assert.Contains(":Gnone:", ModAnalyzer.Analyze(contents).Fingerprint);
    }
}
