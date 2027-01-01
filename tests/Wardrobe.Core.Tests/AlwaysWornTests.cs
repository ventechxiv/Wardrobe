using System.Text.Json.Nodes;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Library;
using Wardrobe.Core.Outfits;
using Xunit;

namespace Wardrobe.Core.Tests;

public sealed class AlwaysWornTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ModId Rings = new("Rings");
    private static readonly WearItem Ring = new(GearSlot.RightRing, 8575, "Eternity Ring");

    private const string Look = """
        {"Equipment":{"Body":{"ItemId":5,"Stain":1,"Stain2":0,"Apply":true,"ApplyStain":true},
        "RFinger":{"ItemId":6139,"Stain":3,"Stain2":0,"Crest":true,"Apply":true,"ApplyStain":true,"ApplyCrest":true}},
        "Materials":{"01080000":{"DiffuseR":1},"01010000":{"DiffuseR":1}}}
        """;

    private static async Task<(AlwaysWorn Worn, DownloadWatcherTests.MemoryHistory Store)> Chosen(OutfitTests.FakeGlamourer? glam = null)
    {
        var store = new DownloadWatcherTests.MemoryHistory();
        var worn = new AlwaysWorn(store, glam);
        await worn.LoadAsync(Ct);
        await worn.AddAsync(Rings, Ring, Ct);
        return (worn, store);
    }

    [Fact]
    public async Task Remembers_one_item_per_slot_with_the_dyes_it_has_on()
    {
        var glam = new OutfitTests.FakeGlamourer { Worn = [new WornItem(GearSlot.RightRing, 8575, [7, 9])] };
        var (worn, store) = await Chosen(glam);
        var again = new AlwaysWorn(store);
        Assert.Throws<InvalidOperationException>(() => { _ = again.RemoveAsync(GearSlot.RightRing, Ct); }); // not read yet: nothing may be lost
        await again.LoadAsync(Ct);
        Assert.Equal([new AlwaysWornItem("Rings", GearSlot.RightRing, 8575, "Eternity Ring", 7, 9)], again.Items);
        Assert.True(again.Has(Rings, Ring));

        Assert.False(again.Has(new ModId("Other mod"), Ring)); // same item, but that mod was not chosen

        await again.AddAsync(Rings, new WearItem(GearSlot.RightRing, 1, "Other ring"), Ct);
        Assert.Equal("Other ring", Assert.Single(again.Items).Name);
        await again.RemoveAsync(GearSlot.RightRing, Ct);
        await worn.LoadAsync(Ct);
        Assert.Empty(worn.Items);
    }

    [Fact]
    public async Task Takes_the_slot_over_and_leaves_the_rest()
    {
        var (worn, _) = await Chosen();
        var root = JsonNode.Parse(worn.Into(Look, LookParts.Glamourer))!;
        Assert.Equal(8575, (int)root["Equipment"]!["RFinger"]!["ItemId"]!);
        Assert.True((bool)root["Equipment"]!["RFinger"]!["Apply"]!);
        Assert.Null(root["Equipment"]!["RFinger"]!["Crest"]);
        Assert.Equal(5, (int)root["Equipment"]!["Body"]!["ItemId"]!);
        Assert.Equal(["01010000"], root["Materials"]!.AsObject().Select(r => r.Key)); // the old ring's advanced dyes are gone

        Assert.Equal(Look, worn.Into(Look, LookParts.Customization | LookParts.Dyes)); // puts no gear on
        var own = Look.Replace("6139", "8575");
        Assert.Equal(own, worn.Into(own, LookParts.Glamourer)); // has the ring already: its own dyes stay
        Assert.Equal("not json", worn.Into("not json", LookParts.Glamourer));
    }

    [Fact]
    public void Only_the_designs_advanced_dyes_come_off_the_chosen_item()
    {
        var put = new[] { new AlwaysWornItem("Rings", GearSlot.RightRing, 8575, "Eternity Ring") };
        var wearing = Look.Replace("6139", "8575");
        Assert.Null(AlwaysWorn.OwnDyes(wearing.Replace("01080000", "01070000"), Look.Replace("01080000", "01070000"), put)); // none in this slot
        Assert.Null(AlwaysWorn.OwnDyes(wearing, "not json", put));

        // The design recoloured the user's own row, it was dropped with the design's ring, or that is still to come: it goes back on.
        foreach (var now in new[] { wearing, wearing.Replace("\"01080000\":{\"DiffuseR\":1}", "\"01080000\":{\"DiffuseR\":0.5}"), wearing.Replace("\"01080000\":{\"DiffuseR\":1},", "") })
        {
            Assert.Equal("""{"DiffuseR":1}""", Row(wearing, now).ToJsonString());
        }

        // The chosen item was not on before, so the rows are the design's: they come off.
        foreach (var before in new[] { Look, null })
            Assert.True((bool)Row(before, wearing)["Revert"]! && (bool)Row(before, wearing)["Enabled"]!);

        JsonNode Row(string? before, string now)
        {
            var root = JsonNode.Parse(AlwaysWorn.OwnDyes(before, now, put)!)!;
            Assert.DoesNotContain("\"Apply\":true", root.ToJsonString()); // nothing else changes
            var row = Assert.Single(root["Materials"]!.AsObject()); // the body's rows are not touched
            Assert.Equal("01080000", row.Key);
            return row.Value!;
        }
    }

    [Fact]
    public async Task An_outfit_goes_on_with_it_and_counts_as_worn_only_with_it()
    {
        var engine = new FakeEngine
        {
            Caps = new EngineCapabilitySetBuilder().Supported(EngineCapability.EnumerateMods).Supported(EngineCapability.ReadModSettings)
                .Supported(EngineCapability.SetModEnabled).Supported(EngineCapability.ReadCollectionAssignments).Build(),
        };
        var store = new RecordingStore();
        using var lib = new ModLibraryService(engine);
        await lib.RefreshAsync(Ct);
        using var sync = new LibrarySyncService(engine, lib, new LibraryIndexer(engine, store));
        using var index = new CategoryIndex(store, sync);
        var glam = new OutfitTests.FakeGlamourer();
        var (worn, _) = await Chosen();
        var service = new OutfitService(engine, lib, index, new MemoryOutfitStore(), glam, alwaysWorn: worn);
        var outfit = new Outfit(1, "Ball", [], OutfitPlanner.DefaultScope, null, null, null, DateTimeOffset.Now, DateTimeOffset.Now,
            Snapshot: new OutfitSnapshot(CaptureMode.CompleteOutfit, LookParts.Glamourer, Look, [], null));

        var plan = (await service.PlanAsync(outfit, Ct))!;
        Assert.Empty((await service.ApplyAsync(plan, new HashSet<ModId>(), Ct)).Problems);
        var sent = Assert.Single(glam.Calls, c => c.StartsWith("json ", StringComparison.Ordinal))[5..];
        Assert.Contains("8575", sent);
        Assert.DoesNotContain("6139", sent);

        glam.StateJson = Look; // the outfit as saved, without the ring
        Assert.False(await service.FullyAppliedAsync(plan, Ct));
        glam.StateJson = sent;
        Assert.True(await service.FullyAppliedAsync(plan, Ct));
        Assert.Contains(1, await service.AppliedAsync([outfit], Ct));
        Assert.Same(Look, outfit.Snapshot!.GlamourerState); // the saved outfit is untouched

        glam.Calls.Clear();
        var design = outfit with { DesignId = Guid.NewGuid(), Snapshot = null };
        await service.ApplyAsync((await service.PlanAsync(design, Ct))!, new HashSet<ModId>(), Ct);
        Assert.Equal([$"design {design.DesignId}", "item RightRing 8575"], glam.Calls);

        glam.Calls.Clear();
        glam.StateJson = Look; // the design's advanced dyes wait for whatever the slot loads next: they come off
        await service.ApplyAsync((await service.PlanAsync(design, Ct))!, new HashSet<ModId>(), Ct);
        Assert.Equal(3, glam.Calls.Count);
        Assert.Contains("\"Revert\":true", glam.Calls[2]);

        glam.Calls.Clear();
        glam.Worn = [new WornItem(GearSlot.RightRing, 8575, [4, 0])]; // the design has it, with its own dyes
        await service.ApplyAsync((await service.PlanAsync(design, Ct))!, new HashSet<ModId>(), Ct);
        Assert.Equal([$"design {design.DesignId}"], glam.Calls);
    }
}
