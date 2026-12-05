using System.Text.Json.Nodes;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Library;
using Wardrobe.Core.Outfits;

namespace Wardrobe.Core.Tests;

public sealed class OutfitSnapshotTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("wardrobe-outfit-images-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Same shape Glamourer writes (Apply flags only present when true; Materials keyed by hex index).</summary>
    private const string State = """
        {"FileVersion":1,"Identifier":"09a32785-d48a-45b9-b4ab-5559dd5633f0",
         "Equipment":{"Body":{"ItemId":5,"Stain":3,"Stain2":0,"Apply":true,"ApplyStain":true,"ApplyCrest":true},
                      "Legs":{"ItemId":7,"Stain":0,"Stain2":0,"Apply":true,"ApplyStain":true},
                      "Hat":{"Show":true,"Apply":true}},
         "Bonus":{"Glasses":{"BonusId":2,"Apply":true}},
         "Customize":{"Race":{"Value":1,"Apply":true},"Hairstyle":{"Value":4,"Apply":true},"Wetness":{"Value":false,"Apply":true}},
         "Parameters":{"SkinDiffuse":{"Red":1,"Green":1,"Blue":1,"Apply":true}},
         "Materials":{"0103020F":{"Enabled":true,"DiffuseR":0.2}},
         "Mods":[{"Name":"x","Directory":"x"}]}
        """;

    private static JsonObject Parse(string? json) => Assert.IsType<JsonObject>(JsonNode.Parse(json!));

    [Fact]
    public void Everything_ticked_keeps_the_look_but_drops_design_identity_and_links()
    {
        var j = Parse(LookFilter.Filter(State, LookParts.All));
        Assert.True((bool)j["Equipment"]!["Body"]!["Apply"]!);
        Assert.True((bool)j["Customize"]!["Race"]!["Apply"]!);
        Assert.NotNull(j["Materials"]);
        Assert.Null(j["Identifier"]);
        Assert.Null(j["Mods"]);
    }

    [Fact]
    public void Unticked_parts_are_switched_off()
    {
        var j = Parse(LookFilter.Filter(State, LookParts.Equipment | LookParts.Dyes));
        Assert.True((bool)j["Equipment"]!["Body"]!["Apply"]!);
        Assert.True((bool)j["Equipment"]!["Body"]!["ApplyStain"]!);
        Assert.False((bool)j["Customize"]!["Race"]!["Apply"]!);
        Assert.False((bool)j["Customize"]!["Wetness"]!["Apply"]!);
        Assert.False((bool)j["Parameters"]!["SkinDiffuse"]!["Apply"]!);
        Assert.Null(j["Materials"]);

        j = Parse(LookFilter.Filter(State, LookParts.Customization | LookParts.AdvancedDyes));
        Assert.False((bool)j["Equipment"]!["Body"]!["Apply"]!);
        Assert.False((bool)j["Equipment"]!["Body"]!["ApplyStain"]!);
        Assert.False((bool)j["Equipment"]!["Body"]!["ApplyCrest"]!);
        Assert.False((bool)j["Equipment"]!["Hat"]!["Apply"]!);
        Assert.False((bool)j["Bonus"]!["Glasses"]!["Apply"]!);
        Assert.True((bool)j["Customize"]!["Hairstyle"]!["Apply"]!);
        Assert.NotNull(j["Materials"]);

        // Gear without its dyes: the dye flag goes, the item stays.
        j = Parse(LookFilter.Filter(State, LookParts.Equipment));
        Assert.True((bool)j["Equipment"]!["Legs"]!["Apply"]!);
        Assert.False((bool)j["Equipment"]!["Legs"]!["ApplyStain"]!);
    }

    [Fact]
    public void Nothing_of_the_look_ticked_means_no_glamourer_call()
        => Assert.Null(LookFilter.Filter(State, LookParts.Mods));

    [Fact]
    public void Count_reports_what_the_look_holds()
        => Assert.Equal((2, 1, 3, 1), LookFilter.Count(State));

    [Fact]
    public async Task Pictures_are_copied_in_and_only_safe_names_resolve()
    {
        var images = new OutfitImages(Path.Combine(dir.FullName, "images"));
        var source = Path.Combine(dir.FullName, "shot.PNG");
        await File.WriteAllBytesAsync(source, [1, 2, 3], Ct);

        var name = await images.ImportAsync(source, Ct);
        Assert.EndsWith(".png", name);
        Assert.True(File.Exists(source)); // the original is left where it was
        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(images.PathOf(name)!, Ct));
        Assert.Null(images.PathOf("../shot.PNG"));
        Assert.Null(images.PathOf(null));

        images.Delete(name);
        Assert.Null(images.PathOf(name));

        var text = Path.Combine(dir.FullName, "notes.txt");
        await File.WriteAllTextAsync(text, "x", Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => images.ImportAsync(text, Ct));
    }

    private static readonly CollectionInfo Coll = new(new CollectionId(Guid.NewGuid()), "c");
    private static ModRow Row(string id, bool on) => new(new ModId(id), id, on, 0, false, true);
    private static ModSettings Settings(bool on, int priority, string group = "Length", string option = "Short")
        => new(on, priority, new Dictionary<string, IReadOnlyList<string>> { [group] = [option] }, false, false);

    private static Outfit Snapshot(CaptureMode mode, LookParts parts) => new(0, "Look",
        [new OutfitMod(new ModId("Skirt"), "Skirt", new Dictionary<string, IReadOnlyList<string>> { ["Length"] = ["Long"] }, 50)],
        OutfitPlanner.DefaultScope, null, null, null, DateTimeOffset.Now, DateTimeOffset.Now,
        Snapshot: new OutfitSnapshot(mode, parts, State, [], "c"));

    [Fact]
    public void Plan_follows_the_ticked_mod_parts()
    {
        var rows = new[] { Row("Skirt", false), Row("Hair", true) };
        var settings = new Dictionary<ModId, ModSettings> { [new ModId("Skirt")] = Settings(false, 3), [new ModId("Hair")] = Settings(true, 0) };
        IEnumerable<string> Cat(ModId m) => m.Directory == "Hair" ? ["appearance/hair"] : ["clothing/bottoms/skirts"];

        var all = OutfitPlanner.Plan(Snapshot(CaptureMode.CompleteOutfit, LookParts.All), Coll, rows, settings, Cat);
        Assert.Contains(all.Changes, c => c.Kind == ChangeKind.Enable);
        Assert.Contains(all.Changes, c => c.Kind == ChangeKind.SetOptions);
        Assert.Contains(all.Changes, c => c is { Kind: ChangeKind.SetPriority, Priority: 50 } && c.Detail == "priority 3 → 50");
        Assert.True(all.RestoresPriorities);
        Assert.True(all.AppliesLook);

        var noOptions = OutfitPlanner.Plan(Snapshot(CaptureMode.CompleteOutfit, LookParts.EnabledMods), Coll, rows, settings, Cat);
        Assert.DoesNotContain(noOptions.Changes, c => c.Kind is ChangeKind.SetOptions or ChangeKind.SetPriority);
        Assert.False(noOptions.RestoresPriorities);

        // Mods not ticked: a mod that is off stays off, and nothing else is switched off.
        var lookOnly = OutfitPlanner.Plan(Snapshot(CaptureMode.CompleteOutfit, LookParts.Glamourer | LookParts.ModOptions), Coll, rows, settings, Cat);
        Assert.Empty(lookOnly.Changes);
    }

    [Fact]
    public void Full_collection_snapshot_offers_to_switch_off_every_other_mod_that_is_on()
    {
        var rows = new[] { Row("Skirt", true), Row("Hair", true), Row("Dance", true), Row("Off", false) };
        var plan = OutfitPlanner.Plan(Snapshot(CaptureMode.FullCollection, LookParts.All), Coll, rows, new Dictionary<ModId, ModSettings>(),
            _ => ["appearance/hair"]);
        var off = plan.Changes.Where(c => c.Kind == ChangeKind.Disable).ToList();
        Assert.Equal(["Dance", "Hair"], off.Select(c => c.Name));
        Assert.All(off, c => Assert.True(c.Optional));
    }

    [Fact]
    public void Outfits_from_before_snapshots_plan_as_before()
    {
        var rows = new[] { Row("Skirt", false) };
        var old = Snapshot(CaptureMode.CompleteOutfit, LookParts.All) with { Snapshot = null };
        var plan = OutfitPlanner.Plan(old, Coll, rows, new Dictionary<ModId, ModSettings> { [new ModId("Skirt")] = Settings(false, 3) }, _ => ["clothing"]);
        Assert.Contains(plan.Changes, c => c.Kind == ChangeKind.Enable);
        Assert.Contains(plan.Changes, c => c.Kind == ChangeKind.SetOptions);
        Assert.DoesNotContain(plan.Changes, c => c.Kind == ChangeKind.SetPriority); // priorities were never part of old outfits
        Assert.False(plan.AppliesLook);
    }

    public void Dispose()
    {
        try { dir.Delete(recursive: true); } catch (IOException) { }
    }
}
