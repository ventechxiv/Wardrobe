using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.GameData;
using Wardrobe.Contracts.Library;
using Wardrobe.Core.Library;

namespace Wardrobe.Core.Tests;

public sealed class AffectedEntitiesTests
{
    private static AffectedItem Coat => new(GameEntityKind.Item, 100, "Cauldronrise Coat", "e0797 top");
    private static AffectedItem Boots => new(GameEntityKind.Item, 101, "Cauldronrise Boots", "e0797 sho");

    [Fact]
    public void Invert_lists_every_mod_per_entity_sorted_by_name()
    {
        var affected = new Dictionary<ModId, IReadOnlyList<AffectedItem>>
        {
            [new ModId("Layerlush")] = [Coat, Boots],
            [new ModId("Other")] = [Coat with { Via = "e0797 top (v2)" }],
            [new ModId("Mount mod")] = [new AffectedItem(GameEntityKind.Mount, 7, "Arion", "m0001")],
        };

        var entities = AffectedEntities.Invert(affected);

        Assert.Equal(["Arion", "Cauldronrise Boots", "Cauldronrise Coat"], entities.Select(e => e.Name));
        var coat = entities.Single(e => e.Name == "Cauldronrise Coat");
        Assert.Equal(new GameEntityKey(GameEntityKind.Item, 100), coat.Key);
        Assert.Equal(["Layerlush", "Other"], coat.Mods.Select(m => m.Directory));
        Assert.Equal(2, coat.Via.Count);
    }

    private static ModRow Row(string id, bool on, int prio) => new(new ModId(id), id, on, prio, false, true);

    [Fact]
    public void Ownership_follows_enabled_state_and_priority()
    {
        Assert.Equal(OwnershipState.Vanilla, AffectedEntities.Ownership([Row("a", false, 5), null]).State);

        var single = AffectedEntities.Ownership([Row("a", true, 0), Row("b", false, 9)]);
        Assert.Equal((OwnershipState.Single, "a"), (single.State, single.Winner!.Name));

        var byPriority = AffectedEntities.Ownership([Row("a", true, 1), Row("b", true, 3), Row("c", true, 2)]);
        Assert.Equal((OwnershipState.WinnerByPriority, "b"), (byPriority.State, byPriority.Winner!.Name));

        var tie = AffectedEntities.Ownership([Row("a", true, 3), Row("b", true, 3), Row("c", true, 1)]);
        Assert.Equal(OwnershipState.Tie, tie.State);
        Assert.Null(tie.Winner);
    }

    [Fact]
    public async Task Category_index_exposes_entities_after_reload()
    {
        var engine = new FakeEngine();
        var store = new RecordingStore();
        await store.SaveAnalysesAsync([new ModAnalysis(new ModId("m"), "fp", new ModContents(new ModId("m"), "x", 4, []),
            new Dictionary<string, GameResource>(), [new CategoryClaim("clothing/tops", 0.95, true, 1, "A:resources", ["e"])], [Coat])],
            TestContext.Current.CancellationToken);
        using var lib = new ModLibraryService(engine);
        using var sync = new LibrarySyncService(engine, lib, new LibraryIndexer(engine, store));
        using var index = new CategoryIndex(store, sync);
        await index.ReloadAsync(TestContext.Current.CancellationToken);

        var e = Assert.Single(index.Entities);
        Assert.Equal("Cauldronrise Coat", e.Name);
        Assert.Equal(new ModId("m"), Assert.Single(e.Mods));
    }
}
