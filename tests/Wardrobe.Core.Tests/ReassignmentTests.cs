using System.Buffers.Binary;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.GameData;
using Wardrobe.Core.Reassignment;

namespace Wardrobe.Core.Tests;

public sealed class ReassignmentTests
{
    private const string E797 = "chara/equipment/e0797";
    private const string E120 = "chara/equipment/e0120";

    internal sealed class FakeGame : IGameFileSource
    {
        public readonly Dictionary<string, byte[]> Files = new();
        public byte[]? Read(string gamePath) => Files.GetValueOrDefault(gamePath);
        public bool Exists(string gamePath) => Files.ContainsKey(gamePath);
    }

    // IMC with all five equipment parts; entries[variant] = (material id, attribute mask) for every part.
    private static byte[] Imc(params (byte Mat, ushort Attr)[] variants)
    {
        var data = new byte[4 + variants.Length * 5 * 6];
        BinaryPrimitives.WriteUInt16LittleEndian(data, (ushort)(variants.Length - 1));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), 0b11111);
        for (var v = 0; v < variants.Length; v++)
            for (var p = 0; p < 5; p++)
            {
                var e = data.AsSpan(4 + (v * 5 + p) * 6);
                e[0] = variants[v].Mat;
                BinaryPrimitives.WriteUInt16LittleEndian(e[2..], variants[v].Attr);
            }

        return data;
    }

    // One EQDP block covering sets 0–1023 is plenty here (block size 1024 keeps offsets simple).
    private static byte[] Eqdp(params (int Set, ushort Entry)[] entries)
    {
        const int bs = 1024;
        var data = new byte[8 + bs * 2];
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), bs);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), 0);
        foreach (var (set, entry) in entries)
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8 + set * 2), entry);
        return data;
    }

    private static byte[] Eqp(params (int Set, ulong Entry)[] entries)
    {
        // Blocks 0 (sets 0–159) and 4 (sets 640–799).
        var data = new byte[2 * 160 * 8];
        BinaryPrimitives.WriteUInt64LittleEndian(data, (1UL << 0) | (1UL << 4));
        foreach (var (set, entry) in entries)
        {
            var rank = set / 160 == 0 ? 0 : 1;
            BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan((rank * 160 + set % 160) * 8), entry);
        }

        return data;
    }

    private static byte[] Est(params (int Set, int Gr, ushort Skeleton)[] entries)
    {
        var data = new byte[4 + entries.Length * 6];
        BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)entries.Length);
        for (var i = 0; i < entries.Length; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4 + i * 4), (ushort)entries[i].Set);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6 + i * 4), (ushort)entries[i].Gr);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4 + entries.Length * 4 + i * 2), entries[i].Skeleton);
        }

        return data;
    }

    internal static readonly EquipmentModel Source = new(1, "Source Shirt", "top", 797, 1);
    internal static readonly EquipmentModel Target = new(2, "Target Shirt", "top", 120, 2);

    internal static (FakeGame Game, Dictionary<string, byte[]> ModFiles, ModContents Contents) Setup(IReadOnlyList<string>? manipulations = null)
    {
        var game = new FakeGame();
        const ushort top = 3 << 2; // own model + material at the body position
        game.Files[$"{E797}/e0797.imc"] = Imc((1, 0x3FF), (1, 0x3FF));
        game.Files[$"{E120}/e0120.imc"] = Imc((3, 0x1FF), (3, 0x1FF), (5, 0x1FF));
        game.Files["chara/xls/charadb/equipmentdeformerparameter/c0101.eqdp"] = Eqdp((797, top), (120, top));
        game.Files["chara/xls/charadb/equipmentdeformerparameter/c0201.eqdp"] = Eqdp((797, top), (120, 0));
        game.Files["chara/xls/equipmentparameter/equipmentparameter.eqp"] = Eqp((797, 0xAB12UL | (0x5UL << 40)), (120, 0x0001UL));
        game.Files["chara/xls/charadb/extra_top.est"] = Est((797, 101, 5));

        // The game's own c0201 model and material of the source item (the mod has no c0201 model).
        game.Files[$"{E797}/model/c0201e0797_top.mdl"] = GameFileTests.Mdl("/mt_c0201e0797_top_a.mtrl");
        game.Files[$"{E797}/material/v0001/mt_c0201e0797_top_a.mtrl"] = GameFileTests.Mtrl([$"{E797}/texture/v01_c0201e0797_top_n.tex"]);

        var mod = new Dictionary<string, byte[]>
        {
            ["top.mdl"] = GameFileTests.Mdl("atr_nek", "/mt_c0201b0001_bibo.mtrl", "/mt_c0101e0797_top_a.mtrl"),
            ["top_a.mtrl"] = GameFileTests.Mtrl([$"{E797}/texture/v01_c0101e0797_top_n.tex", $"{E797}/texture/v01_c0101e0797_top_m.tex", "mymod/glow.tex"]),
            ["n.tex"] = [1],
            ["glow.tex"] = [2],
            ["dwn.mdl"] = [3],
        };
        var contents = new ModContents(new ModId("Shirt"), "fp", 4,
        [
            new ModOptionContents(null, null,
            [
                new ResourceRedirect($"{E797}/model/c0101e0797_top.mdl", "top.mdl", RedirectKind.File),
                new ResourceRedirect($"{E797}/material/v0001/mt_c0101e0797_top_a.mtrl", "top_a.mtrl", RedirectKind.File),
                new ResourceRedirect($"{E797}/texture/v01_c0101e0797_top_n.tex", "n.tex", RedirectKind.File),
                new ResourceRedirect("mymod/glow.tex", "glow.tex", RedirectKind.File),
                new ResourceRedirect($"{E797}/model/c0101e0797_dwn.mdl", "dwn.mdl", RedirectKind.File),
            ], new Dictionary<string, int>(), manipulations ?? []),
        ]);
        return (game, mod, contents);
    }

    private static ReassignmentPlan Plan(FakeGame game, Dictionary<string, byte[]> mod, ModContents contents, EquipmentModel? target = null, EquipmentModel? source = null)
        => ReassignmentPlanner.Plan(new ReassignmentRequest(contents.Mod, source ?? Source, target ?? Target, []), contents, new GameTables(game), mod.GetValueOrDefault);

    [Fact]
    public void Same_slot_plan_maps_models_materials_textures_and_metadata()
    {
        var (game, mod, contents) = Setup();
        var plan = Plan(game, mod, contents);

        Assert.True(plan.CanApply, string.Join("; ", plan.Blockers));
        Assert.Equal([101], plan.RacesFromMod);
        Assert.Equal([201], plan.RacesFromGame);
        var files = plan.Files.ToDictionary(f => f.GamePath);

        // The mod's model, with its gear material name retargeted (skin material untouched).
        var model = files[$"{E120}/model/c0101e0120_top.mdl"];
        Assert.Equal((PlannedSource.EditedModFile, "top.mdl"), (model.Source, model.From));
        Assert.Equal(("/mt_c0101e0797_top_a.mtrl", "/mt_c0101e0120_top_a.mtrl"), (model.Edits.Single().Before, model.Edits.Single().After));
        Assert.Contains("/mt_c0101e0120_top_a.mtrl", Wardrobe.Core.GameFiles.MdlStrings.Materials(model.Data!).Select(s => s.Text));

        // The game's c0201 model of the source item, used as it is, with its material swapped in from the source folder.
        Assert.Equal((PlannedSource.GameFile, $"{E797}/model/c0201e0797_top.mdl"), (files[$"{E120}/model/c0201e0120_top.mdl"].Source, files[$"{E120}/model/c0201e0120_top.mdl"].From));
        Assert.Equal(PlannedSource.GameFile, files[$"{E120}/material/v0001/mt_c0201e0797_top_a.mtrl"].Source);

        // Material in the source's material folder (target variant gets material id 1) and in the other target variants' folder (3).
        foreach (var folder in new[] { "v0001", "v0003" })
        {
            var m = files[$"{E120}/material/{folder}/mt_c0101e0120_top_a.mtrl"];
            Assert.Equal((PlannedSource.EditedModFile, "top_a.mtrl"), (m.Source, m.From));
            Assert.Equal($"{E120}/texture/v01_c0101e0120_top_n.tex", m.Edits.Single().After); // only the texture the mod provides
        }

        Assert.DoesNotContain(plan.Files, f => f.GamePath.Contains("/v0005/", StringComparison.Ordinal)); // the target variant's old folder
        Assert.Equal("n.tex", files[$"{E120}/texture/v01_c0101e0120_top_n.tex"].From);
        Assert.Equal("glow.tex", files["mymod/glow.tex"].From);   // carried at its own path
        Assert.DoesNotContain(plan.Files, f => f.GamePath.EndsWith("top_m.tex", StringComparison.Ordinal)); // the game's texture stays referenced as is

        var meta = plan.Meta.Where(m => !m.Unchanged).ToDictionary(m => m.Type + (m.Type == "Eqdp" ? m.Summary[..6] : ""));
        Assert.Contains("\"Race\":\"Midlander\"", meta["EqdpMidlan"].Json);
        Assert.Contains("\"Gender\":\"Female\"", meta["EqdpMidlan"].Json);
        Assert.Contains("\"Entry\":12", meta["EqdpMidlan"].Json);
        Assert.Contains("\"PrimaryId\":120,\"Variant\":2,\"EquipSlot\":\"Body\",\"Entry\":{\"MaterialId\":1", meta["Imc"].Json);
        Assert.Contains($"\"Entry\":{0xAB12}", meta["Eqp"].Json);  // only the body bits
        Assert.Contains("\"Race\":\"Midlander\",\"SetId\":120,\"Slot\":\"Body\",\"Entry\":5", meta["Est"].Json);
        Assert.Equal(1, plan.UnusedModFiles); // the legs model
    }

    [Fact]
    public void Mod_metadata_wins_over_game_values()
    {
        // The mod turns the c0201 own-model flag off for its set: the target then borrows too, and no c0201 model is planned.
        var (game, mod, contents) = Setup(["{\"Type\":\"Eqdp\",\"Manipulation\":{\"Gender\":\"Female\",\"Race\":\"Midlander\",\"SetId\":797,\"Slot\":\"Body\",\"Entry\":0}}",
            "{\"Type\":\"Imc\",\"Manipulation\":{\"ObjectType\":\"Equipment\",\"PrimaryId\":797,\"Variant\":1,\"EquipSlot\":\"Body\",\"Entry\":{\"MaterialId\":3,\"DecalId\":0,\"VfxId\":0,\"MaterialAnimationId\":0,\"AttributeMask\":1,\"SoundId\":0}}}"]);
        var plan = Plan(game, mod, contents);

        Assert.Empty(plan.RacesFromGame);
        // Nothing differs from the game's target, but the values are written all the same, so another mod's values for it stay out.
        Assert.Equal(2, plan.Meta.Count(m => m is { Type: "Eqdp", Unchanged: true }));
        Assert.DoesNotContain(plan.Meta, m => m is { Type: "Eqdp", Unchanged: false });
        Assert.Contains("\"MaterialId\":3", plan.Meta.Single(m => m.Type == "Imc").Json);
        // The mod's material is read from the source's folder for material id 3, which the mod does not have: the game is asked instead.
        Assert.Contains(plan.Warnings, w => w.Contains("v0003/mt_c0101e0797_top_a.mtrl", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0, 0, 0, 0, "a1.tex", 11)] // a tie inside a group: the first option; between groups: the later group
    [InlineData(0, 2, 0, 0, "a2.tex", 12)] // option priority
    [InlineData(0, 2, 1, 0, "a2.tex", 12)]
    [InlineData(0, 0, 0, 1, "b.tex", 13)]  // group B also has the file
    [InlineData(1, 0, 0, 1, "a1.tex", 11)] // group priority goes first
    public void Options_win_a_file_as_in_penumbra(int groupA, int secondOption, int groupB, int bHasFile, string expected, int entry)
    {
        static string File(string name) => $"\"Files\":{{\"{E797}/texture/v01_c0101e0797_top_n.tex\":\"{name}\"}}";
        static string Eqp(int id) => "\"Manipulations\":[{\"Type\":\"Eqp\",\"Manipulation\":{\"SetId\":797,\"Slot\":\"Body\",\"Entry\":" + id + "}}]";
        var json = $$"""
            {"FileVersion":4,"Groups":[
              {"Name":"A","Type":"Multi","Priority":{{groupA}},"Options":[
                {"Name":"1",{{File("a1.tex")}},{{Eqp(11)}}},{"Name":"2","Priority":{{secondOption}},{{File("a2.tex")}},{{Eqp(12)}}}]},
              {"Name":"B","Type":"Multi","Priority":{{groupB}},"Options":[{"Name":"1"{{(bHasFile == 1 ? "," + File("b.tex") + "," + Eqp(13) : "")}}}]}]}
            """;
        var (game, mod, contents) = Setup();
        foreach (var name in new[] { "a1.tex", "a2.tex", "b.tex" })
            mod[name] = [9];
        contents = contents with { Options = [.. contents.Options, .. Wardrobe.Core.Formats.Penumbra.PenumbraContentsReader.Parse(System.Text.Encoding.UTF8.GetBytes(json), contents.Mod).Options] };
        var plan = ReassignmentPlanner.Plan(new ReassignmentRequest(contents.Mod, Source, Target, ["A/1", "A/2", "B/1"]), contents, new GameTables(game), mod.GetValueOrDefault);

        Assert.True(plan.CanApply, string.Join("; ", plan.Blockers));
        Assert.Contains(plan.Files, f => f.From == expected);
        Assert.DoesNotContain(plan.Files, f => f.From != expected && (f.From is "n.tex" or "a1.tex" or "a2.tex" or "b.tex"));
        Assert.Contains($"\"Entry\":{entry}}}", plan.Meta.Single(m => m.Type == "Eqp").Json);
    }

    [Theory]
    [InlineData(1, "false", "false", "", 7, 5)]            // nothing ticked: the group's own entry
    [InlineData(1, "false", "false", "A", 7, 5 ^ 3)]       // ticked parts are flipped
    [InlineData(1, "false", "false", "A,B", 7, 5 ^ 3 ^ 12)]
    [InlineData(1, "false", "true", "B", 1, 5 ^ 12)]       // the material stays the game's
    [InlineData(9, "true", "false", "B", 7, 5 ^ 12)]       // all variants
    [InlineData(9, "false", "false", "B", 1, 0x3FF)]       // another variant: not this item
    [InlineData(1, "false", "false", "B,Off", 1, 0x3FF)]   // switched off
    public void Imc_groups_decide_the_moved_items_parts(int variant, string all, string onlyParts, string ticked, int material, int mask)
    {
        var json = $$"""
            {"FileVersion":4,"Groups":[{"Name":"Parts","Type":"Imc","AllVariants":{{all}},"OnlyAttributes":{{onlyParts}},
              "Identifier":{"ObjectType":"Equipment","PrimaryId":797,"Variant":{{variant}},"EquipSlot":"Body"},
              "DefaultEntry":{"MaterialId":7,"DecalId":0,"VfxId":0,"MaterialAnimationId":0,"AttributeMask":5,"SoundId":0},
              "Options":[{"Name":"A","AttributeMask":3},{"Name":"B","AttributeMask":12},{"Name":"Off","IsDisableSubMod":true}]}]}
            """;
        var read = Wardrobe.Core.Formats.Penumbra.PenumbraContentsReader.Parse(System.Text.Encoding.UTF8.GetBytes(json), new ModId("Shirt"));
        var (game, mod, contents) = Setup();
        contents = contents with { Options = [.. contents.Options, .. read.Options], ImcGroups = read.ImcGroups };
        var keys = ticked.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(o => "Parts/" + o).ToList();
        var plan = ReassignmentPlanner.Plan(new ReassignmentRequest(contents.Mod, Source, Target, keys), contents, new GameTables(game), mod.GetValueOrDefault);

        var imc = plan.Meta.Single(m => m.Type == "Imc").Json;
        Assert.Contains($"\"MaterialId\":{material},", imc);
        Assert.Contains($"\"AttributeMask\":{mask},", imc);
    }

    [Fact]
    public void Different_slot_ring_and_same_model_are_refused()
    {
        var (game, mod, contents) = Setup();
        Assert.Contains(Plan(game, mod, contents, Target with { SlotCode = "dwn" }).Blockers, b => b.Contains("different slot", StringComparison.Ordinal));
        Assert.Contains(Plan(game, mod, contents, Target with { SetId = 797 }).Blockers, b => b.Contains("same model", StringComparison.Ordinal));
        Assert.Contains(Plan(game, mod, contents, new EquipmentModel(3, "Ring", "rir", 5, 1), new EquipmentModel(4, "Ring", "rir", 6, 1)).Blockers,
            b => b.Contains("Rings", StringComparison.Ordinal));
        Assert.False(Plan(game, mod, contents, Target with { SlotCode = "dwn" }).CanApply);
    }

    [Fact]
    public void Missing_game_data_and_unreadable_mod_files_block()
    {
        var (game, mod, contents) = Setup();
        game.Files.Remove($"{E120}/e0120.imc");
        Assert.Contains(Plan(game, mod, contents).Blockers, b => b.Contains("no variant entry for the target", StringComparison.Ordinal));

        (game, mod, contents) = Setup();
        mod.Remove("top.mdl");
        Assert.Contains(Plan(game, mod, contents).Blockers, b => b.Contains("Could not read the mod's Midlander male model", StringComparison.Ordinal));
    }

    [Fact]
    public void Penumbra_meta_names_match_the_library()
    {
        Assert.Equal(("Male", "Midlander"), PenumbraMeta.GenderRace(101));
        Assert.Equal(("Female", "Viera"), PenumbraMeta.GenderRace(1801));
        Assert.Equal(("Female", "Hrothgar"), PenumbraMeta.GenderRace(1601));
        Assert.Equal(("Male", "AuRa"), PenumbraMeta.GenderRace(1301));
        Assert.Equal("RFinger", PenumbraMeta.SlotName("rir"));
        Assert.Equal("{\"Type\":\"Eqp\",\"Manipulation\":{\"SetId\":5,\"Slot\":\"Feet\",\"Entry\":4294967296}}", PenumbraMeta.Eqp(5, "Feet", 4294967296));
    }
}
