using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.GameData;
using Wardrobe.Contracts.Library;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Library;
using Wardrobe.Core.Outfits;

namespace Wardrobe.Core.Tests;

public sealed class GlamourerFormatTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Shape of the user's design files (2026-12-01), shortened.
    private const string Design = """
        { "FileVersion": 2, "Name": "Fisher",
          "Equipment": { "Body": { "ItemId": 24004, "Stain": 5, "Stain2": 0, "Apply": true }, "Legs": { "ItemId": 24005, "Stain": 0, "Stain2": 7 },
                         "Head": { "ItemId": 4294967164, "Stain": 0, "Stain2": 0 }, "MainHand": { "ItemId": 50037 } },
          "Mods": [
            { "Name": "[alee] Nightvision", "Directory": "[alee] Nightvision", "State": "Enabled", "Priority": 1,
              "Settings": [ { "Identifier": "g", "Name": "Install", "Options": [ { "Name": "Top", "State": "Enabled" }, { "Name": "Skirt", "State": "Disabled" } ] } ] },
            { "Name": ".Unknown (bottom)", "Directory": ".Unknown (bottom)", "State": "Disabled", "Priority": 0 },
            { "Name": "[LOONY] Chula", "Directory": "k5or5cvj.5im", "State": "Enabled", "Priority": 0 },
            { "Name": "Old style", "Directory": "old", "Enabled": true, "Settings": { "Len": [ "Long" ] } }
          ] }
        """;

    [Fact]
    public void Reads_design_mods_with_options_and_states()
    {
        var mods = GlamourerFormat.DesignMods(Design);

        Assert.Equal(["[alee] Nightvision", ".Unknown (bottom)", "k5or5cvj.5im", "old"], mods.Select(m => m.Mod.Directory));
        Assert.Equal([true, false, true, true], mods.Select(m => m.Enabled));
        Assert.Equal(["Top"], mods[0].Options["Install"]);
        Assert.Equal(1, mods[0].Priority);
        Assert.Equal("[LOONY] Chula", mods[2].Name); // folder name differs from display name
        Assert.Equal(["Long"], mods[3].Options["Len"]);
        Assert.Empty(GlamourerFormat.DesignMods("""{ "Name": "no mods" }"""));
    }

    [Fact]
    public void Reads_worn_gear_with_dyes_and_skips_weapons()
    {
        var worn = GlamourerFormat.Worn(Design);
        Assert.Equal([GearSlot.Head, GearSlot.Body, GearSlot.Legs], worn.Select(w => w.Slot));
        Assert.Equal(24004UL, worn[1].ItemId);
        Assert.Equal([(byte)5, (byte)0], worn[1].Stains);
        Assert.Equal([(byte)0, (byte)7], worn[2].Stains);
    }

    private static ModAnalysis A(string mod, string category, params AffectedItem[] items)
        => new(new ModId(mod), "fp", new ModContents(new ModId(mod), "x", 4, []), new Dictionary<string, GameResource>(),
            [new CategoryClaim(category, 0.95, true, 1, "A:resources", ["e"])], items, []);

    [Fact]
    public async Task Current_look_uses_worn_items_and_designs_become_outfits()
    {
        var engine = new FakeEngine();
        foreach (var m in new[] { "Wearing", "AlsoOn", "Hair" })
        {
            engine.InstalledMods[new ModId(m)] = m;
            await engine.SetEnabledAsync(engine.LocalCollection!.Id, new ModId(m), true, Ct);
        }

        var store = new RecordingStore();
        await store.SaveAnalysesAsync(
        [
            A("Wearing", "clothing/tops", new AffectedItem(GameEntityKind.Item, 24004, "Fisher's top", "e0100 top")),
            A("AlsoOn", "clothing/tops", new AffectedItem(GameEntityKind.Item, 999, "Other top", "e0200 top")),
            A("Hair", "appearance/hair"),
        ], Ct);
        using var lib = new ModLibraryService(engine);
        await lib.RefreshAsync(Ct);
        using var sync = new LibrarySyncService(engine, lib, new LibraryIndexer(engine, store));
        using var index = new CategoryIndex(store, sync);
        await index.ReloadAsync(Ct);
        var glam = new OutfitTests.FakeGlamourer { Worn = [new WornItem(GearSlot.Body, 24004, [5, 0])] };
        var service = new OutfitService(engine, lib, index, new MemoryOutfitStore(), glam);

        var (mods, fromWorn) = await service.CurrentLookAsync(Ct);
        Assert.True(fromWorn);
        Assert.Equal(["Wearing"], mods.Select(m => m.Name));

        glam.Worn = [new WornItem(GearSlot.Body, 1, [])]; // wearing something no enabled mod changes
        var (all, worn2) = await service.CurrentLookAsync(Ct);
        Assert.False(worn2);
        Assert.Equal(["AlsoOn", "Wearing"], all.Select(m => m.Name).Order());

        var design = new GlamourerDesign(Guid.NewGuid(), "Fisher", "Jobs/Fisher");
        var outfit = service.FromDesign(design, GlamourerFormat.DesignMods(Design));
        Assert.Equal(["[alee] Nightvision", "k5or5cvj.5im", "old"], outfit.Mods.Select(m => m.Mod.Directory)); // switched-off mod dropped
        Assert.Equal(design.Id, outfit.DesignId);
        var id = await service.SaveOutfitAsync(outfit, Ct);
        Assert.Equal(id, service.SavedFor(design.Id)!.Id);
        Assert.Equal(["Top"], service.Outfits.Single().Mods[0].Options["Install"]);
    }
}

public sealed class RealGlamourerDesignsTests
{
    /// <summary>Opt-in: set WARDROBE_GLAMOURER_DESIGNS to Glamourer's designs folder. Read-only.</summary>
    [Fact]
    public void Every_design_file_parses()
    {
        var dir = Environment.GetEnvironmentVariable("WARDROBE_GLAMOURER_DESIGNS");
        Assert.SkipWhen(string.IsNullOrEmpty(dir), "WARDROBE_GLAMOURER_DESIGNS not set.");
        int files = 0, withMods = 0, mods = 0, worn = 0;
        foreach (var f in Directory.EnumerateFiles(dir!, "*.json"))
        {
            var json = File.ReadAllText(f);
            var m = GlamourerFormat.DesignMods(json);
            files++;
            if (m.Count > 0) withMods++;
            mods += m.Count;
            worn += GlamourerFormat.Worn(json).Count;
        }

        TestContext.Current.SendDiagnosticMessage($"{files} designs, {withMods} with mods, {mods} mod links, {worn} gear entries");
        Assert.True(files > 0);
    }
}
