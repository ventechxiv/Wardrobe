using System.Text.Json.Nodes;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Equipment;
using Wardrobe.Contracts.GameData;
using Wardrobe.Contracts.Library;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Contracts.Profiles;
using Wardrobe.Core.Outfits;

namespace Wardrobe.Core.Tests;

public sealed class WearPlannerTests
{
    private static AffectedItem Gear(uint id, string name, string via) => new(GameEntityKind.Item, id, name, via);

    [Fact]
    public void One_item_per_slot_and_the_picked_item_is_used_for_its_own_slot()
    {
        var items = WearPlanner.Items([Gear(1, "Dirndl's Bodice", "e0100 top"), Gear(2, "Other Bodice", "e0100 top"), Gear(3, "Dirndl's Skirt", "e0100 dwn"),
            Gear(4, "Other Skirt", "e0100 dwn"), Gear(5, "Iron Sword", "w0201 b0043"), new(GameEntityKind.Mount, 6, "Hybodus", "m0651")], []);
        Assert.Equal(4, items.Count); // no weapon, no mount
        Assert.True(WearPlanner.CanWearAll(items));

        var all = WearPlanner.PickAll(items, items.Single(i => i.ItemId == 2));
        Assert.Equal([(GearSlot.Body, 2u), (GearSlot.Legs, 4u)], all.Select(i => (i.Slot, i.ItemId)));
    }

    [Fact]
    public void Several_sets_in_one_mod_follow_the_picked_set()
    {
        var items = WearPlanner.Items([Gear(1, "A Coat", "e0100 top"), Gear(2, "A Boots", "e0100 sho"), Gear(3, "A Gloves", "e0100 glv"),
            Gear(11, "B Coat", "e0200 top"), Gear(12, "B Boots", "e0200 sho"), Gear(20, "C Hat", "e0300 met")], []);

        var b = WearPlanner.PickAll(items, items.Single(i => i.ItemId == 11));
        // Set B has no gloves: that slot still gets the mod's own item. The hat only exists in set C.
        Assert.Equal([20u, 11u, 3u, 12u], b.Select(i => i.ItemId));
        // Without a pick, the set covering most slots leads.
        Assert.Equal([20u, 1u, 3u, 2u], WearPlanner.PickAll(items, null).Select(i => i.ItemId));
    }

    [Fact]
    public void A_ring_goes_on_each_hand_the_mod_has_files_for()
    {
        AffectedItem[] stored = [Gear(7, "Moon Ring", "a0053 rir")]; // the library keeps one entry per item
        var both = WearPlanner.Items(stored, [new ModelKey('a', 53, "ril"), new ModelKey('a', 53, "rir"), new ModelKey('a', 99, "ril")]);
        Assert.Equal([GearSlot.RightRing, GearSlot.LeftRing], both.Select(i => i.Slot));
        Assert.True(WearPlanner.CanWearAll(both));
        Assert.Equal([7u, 7u], WearPlanner.PickAll(both, both[1]).Select(i => i.ItemId));

        Assert.Equal(GearSlot.LeftRing, Assert.Single(WearPlanner.Items(stored, [new ModelKey('a', 53, "ril")])).Slot);
        Assert.Equal(GearSlot.RightRing, Assert.Single(WearPlanner.Items(stored, [])).Slot);
    }

    [Fact]
    public void One_slot_or_nothing_offers_no_wear_all()
    {
        Assert.False(WearPlanner.CanWearAll(WearPlanner.Items([Gear(1, "A", "e0100 top"), Gear(2, "B", "e0200 top")], [])));
        Assert.False(WearPlanner.CanWearAll([]));
        Assert.Empty(WearPlanner.PickAll([], null));
    }
}

/// <summary>Runs the production <see cref="WearService"/> against a stand-in for Glamourer that keeps a real state JSON.</summary>
public sealed class WearServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ModId A = new("ModA");
    private static readonly ModId B = new("ModB");

    private sealed class Mirror : IGlamourerBridge
    {
        private static readonly Dictionary<GearSlot, string> Keys = new()
        {
            [GearSlot.Head] = "Head", [GearSlot.Body] = "Body", [GearSlot.Hands] = "Hands", [GearSlot.Legs] = "Legs", [GearSlot.Feet] = "Feet",
            [GearSlot.Ears] = "Ears", [GearSlot.Neck] = "Neck", [GearSlot.Wrists] = "Wrists", [GearSlot.RightRing] = "RFinger", [GearSlot.LeftRing] = "LFinger",
        };

        private readonly JsonObject root;
        public readonly HashSet<GearSlot> Refuses = [];
        public readonly HashSet<GearSlot> Ignores = [];
        public int Saves;
        public int Sets;

        public Mirror()
        {
            var eq = new JsonObject { ["MainHand"] = new JsonObject { ["ItemId"] = 500, ["Stain"] = 0, ["Stain2"] = 0 } };
            foreach (var (slot, key) in Keys)
                eq[key] = new JsonObject { ["ItemId"] = 100 + (int)slot, ["Stain"] = (int)slot, ["Stain2"] = 1 };
            root = new JsonObject { ["Equipment"] = eq, ["Customize"] = new JsonObject { ["Hairstyle"] = new JsonObject { ["Value"] = 1 } } };
        }

        public string Json => root.ToJsonString();
        public (ulong Item, int Dye) this[GearSlot s] => ((ulong)root["Equipment"]![Keys[s]]!["ItemId"]!.GetValue<int>(), root["Equipment"]![Keys[s]]!["Stain"]!.GetValue<int>());

        public void Change(GearSlot s, int item, int? dye = null)
        {
            var o = root["Equipment"]![Keys[s]]!;
            o["ItemId"] = item;
            if (dye is { } d)
                o["Stain"] = d;
        }

        public void ChangeHair(int value) => root["Customize"]!["Hairstyle"]!["Value"] = value;

        public bool IsAvailable => true;
        public string Status => "fake";
        public event Action? AutomationReapplied { add { } remove { } }
        public Task RefreshAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<GlamourerDesign>> GetDesignsAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<BridgeResult> ApplyDesignToPlayerAsync(Guid design, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<BridgeResult> ApplyPlayerStateJsonAsync(string json, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<(BridgeResult Result, IReadOnlyList<GlamourerDesignMod> Mods)> GetDesignModsAsync(Guid design, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<(BridgeResult Result, IReadOnlyList<WornItem> Items)> GetWornAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<BridgeResult> SetItemAsync(GearSlot slot, ulong itemId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<(BridgeResult Result, string? State)> GetPlayerStateAsync(CancellationToken ct = default)
        {
            Saves++;
            return Task.FromResult((BridgeResult.Success, (string?)Json));
        }

        public Task<(BridgeResult Result, string? Json)> GetPlayerStateJsonAsync(CancellationToken ct = default)
            => Task.FromResult((BridgeResult.Success, (string?)Json));

        public Task<BridgeResult> ApplyPlayerStateAsync(string state, CancellationToken ct = default)
        {
            var saved = JsonNode.Parse(state)!.AsObject();
            foreach (var key in saved.Select(kv => kv.Key).ToList())
                root[key] = saved[key]!.DeepClone();
            return Task.FromResult(BridgeResult.Success);
        }

        public Task<BridgeResult> SetItemAsync(GearSlot slot, ulong itemId, IReadOnlyList<byte> stains, CancellationToken ct = default)
        {
            Sets++;
            if (Refuses.Contains(slot))
                return Task.FromResult(BridgeResult.Fail("ItemInvalid"));
            if (!Ignores.Contains(slot))
            {
                var o = root["Equipment"]![Keys[slot]]!;
                (o["ItemId"], o["Stain"], o["Stain2"]) = ((int)itemId, (int)stains.ElementAtOrDefault(0), (int)stains.ElementAtOrDefault(1));
            }

            return Task.FromResult(BridgeResult.Success);
        }
    }

    private sealed class Who : ICurrentCharacterSource
    {
        public ulong Id = 1;
        public Task<CurrentCharacter?> GetAsync(CancellationToken ct = default) => Task.FromResult<CurrentCharacter?>(new CurrentCharacter(Id, "x", null));
    }

    private static WearItem Item(GearSlot slot, uint id) => new(slot, id, $"Item{id}");
    private static readonly WearItem[] SetA = [Item(GearSlot.Body, 1), Item(GearSlot.Legs, 2), Item(GearSlot.RightRing, 3), Item(GearSlot.LeftRing, 3)];

    [Fact]
    public async Task Wear_all_keeps_dyes_and_remove_all_or_undo_put_everything_back()
    {
        var g = new Mirror();
        var start = g.Json;
        var s = new WearService(g);
        Assert.True((await s.WearAsync(A, SetA, Ct)).Ok);
        Assert.Equal((1ul, (int)GearSlot.Body), g[GearSlot.Body]);
        Assert.Equal((3ul, (int)GearSlot.RightRing), g[GearSlot.RightRing]);
        Assert.Equal((3ul, (int)GearSlot.LeftRing), g[GearSlot.LeftRing]);
        Assert.Equal(1, g.Saves);

        Assert.True((await s.RemoveAsync(A, Ct)).Ok);
        Assert.Equal(start, g.Json);
        Assert.Null(s.UndoLabel); // the saved look is outdated now
        Assert.Empty(s.ItemsOn(A));

        await s.WearAsync(A, SetA, Ct);
        Assert.True((await s.UndoAsync(Ct)).Ok);
        Assert.Equal(start, g.Json);
        Assert.Empty(s.ItemsOn(A));
    }

    [Fact]
    public async Task A_failing_slot_does_not_stop_the_rest_and_one_message_names_both()
    {
        var g = new Mirror();
        g.Refuses.Add(GearSlot.Legs);
        g.Ignores.Add(GearSlot.LeftRing); // reports success but changes nothing
        var start = g.Json;
        var s = new WearService(g);
        var r = await s.WearAsync(A, SetA, Ct);
        Assert.False(r.Ok);
        Assert.Contains("Put on: Item1 (Body), Item3 (Right ring).", r.Text);
        Assert.Contains("Not put on: Item2 (Legs: ItemInvalid), Item3 (Left ring: Glamourer did not change the slot).", r.Text);
        Assert.Equal([GearSlot.Body, GearSlot.RightRing], s.ItemsOn(A).Select(i => i.Slot));
        Assert.True((await s.UndoAsync(Ct)).Ok);
        Assert.Equal(start, g.Json);
    }

    [Fact]
    public async Task Nothing_worn_leaves_nothing_to_undo_or_remove()
    {
        var g = new Mirror();
        g.Refuses.UnionWith([GearSlot.Body, GearSlot.Legs, GearSlot.RightRing, GearSlot.LeftRing]);
        var s = new WearService(g);
        Assert.Equal("Not changed", (await s.WearAsync(A, SetA, Ct)).Title);
        Assert.Null(s.UndoLabel);
        var sets = g.Sets;
        Assert.Equal("Nothing to remove", (await s.RemoveAsync(A, Ct)).Title);
        Assert.Equal(sets, g.Sets);
    }

    [Theory]
    [InlineData(900, null)] // another item
    [InlineData(1, 77)] // same item, new dye
    public async Task A_slot_changed_since_is_left_alone_and_never_restored_later(int item, int? dye)
    {
        var g = new Mirror();
        var s = new WearService(g);
        await s.WearAsync(A, SetA, Ct);
        g.Change(GearSlot.Body, item, dye);
        var mine = g[GearSlot.Body];

        var r = await s.RemoveAsync(A, Ct);
        Assert.False(r.Ok);
        Assert.Contains("Left alone: Item1 (Body: changed since)", r.Text);
        Assert.Equal(mine, g[GearSlot.Body]);
        Assert.Equal(100ul + (int)GearSlot.Legs, g[GearSlot.Legs].Item);

        // Putting the mod's item back by hand does not revive the old memory.
        g.Change(GearSlot.Body, 1, (int)GearSlot.Body);
        Assert.Equal("Nothing to remove", (await s.RemoveAsync(A, Ct)).Title);
        Assert.Equal("Nothing to undo", (await s.UndoAsync(Ct)).Title);
        Assert.Equal(1ul, g[GearSlot.Body].Item);
    }

    [Fact]
    public async Task Wearing_twice_or_one_item_first_still_restores_the_original_look()
    {
        foreach (var first in new[] { SetA, [Item(GearSlot.Body, 9)] })
        foreach (var undo in new[] { true, false })
        {
            var g = new Mirror();
            var start = g.Json;
            var s = new WearService(g);
            await s.WearAsync(A, first, Ct);
            await s.WearAsync(A, SetA, Ct);
            Assert.Equal(1, g.Saves); // the look is saved once, before the first change
            Assert.Equal(4, s.ItemsOn(A).Count);
            Assert.True((undo ? await s.UndoAsync(Ct) : await s.RemoveAsync(A, Ct)).Ok);
            Assert.Equal(start, g.Json);
        }
    }

    [Fact]
    public async Task A_change_between_two_wears_is_what_comes_back()
    {
        foreach (var undo in new[] { true, false })
        {
            var g = new Mirror();
            var s = new WearService(g);
            await s.WearAsync(A, [Item(GearSlot.Body, 9)], Ct);
            g.Change(GearSlot.Body, 900, 5);
            var changed = g.Json;
            await s.WearAsync(A, SetA, Ct);
            Assert.True((undo ? await s.UndoAsync(Ct) : await s.RemoveAsync(A, Ct)).Ok);
            Assert.Equal(changed, g.Json);
        }
    }

    [Fact]
    public async Task Another_mod_worn_over_it_stays_and_later_gives_back_the_original()
    {
        var g = new Mirror();
        var start = g.Json;
        var s = new WearService(g);
        await s.WearAsync(A, SetA, Ct);
        await s.WearAsync(B, [Item(GearSlot.Body, 50)], Ct);

        var r = await s.RemoveAsync(A, Ct);
        Assert.Contains("Left alone: Item1 (Body: Item50 from another mod was put on since)", r.Text);
        Assert.Equal(50ul, g[GearSlot.Body].Item);
        Assert.Null(s.UndoLabel); // it would have brought mod A's items back

        Assert.True((await s.RemoveAsync(B, Ct)).Ok); // not mod A's body, which was removed
        Assert.Equal(start, g.Json);
    }

    [Fact]
    public async Task Wear_A_then_B_then_A_unwinds_in_any_order()
    {
        foreach (var order in new[] { new[] { A, B }, [B, A] })
        {
            var g = new Mirror();
            var start = g.Json;
            var s = new WearService(g);
            await s.WearAsync(A, SetA, Ct);
            await s.WearAsync(B, [Item(GearSlot.Body, 50), Item(GearSlot.Feet, 51)], Ct);
            await s.WearAsync(A, SetA, Ct);
            foreach (var mod in order)
                await s.RemoveAsync(mod, Ct);
            Assert.Equal(start, g.Json);
        }
    }

    [Fact]
    public async Task Undo_after_another_mod_returns_to_the_first_mods_items_which_can_still_be_removed()
    {
        var g = new Mirror();
        var start = g.Json;
        var s = new WearService(g);
        await s.WearAsync(A, SetA, Ct);
        var withA = g.Json;
        await s.WearAsync(B, [Item(GearSlot.Body, 50)], Ct);
        Assert.True((await s.UndoAsync(Ct)).Ok);
        Assert.Equal(withA, g.Json);
        Assert.Empty(s.ItemsOn(B));
        Assert.True((await s.RemoveAsync(A, Ct)).Ok);
        Assert.Equal(start, g.Json);
    }

    [Fact]
    public async Task Undo_refuses_when_other_parts_changed_but_remove_all_still_works()
    {
        var g = new Mirror();
        var s = new WearService(g);
        await s.WearAsync(A, SetA, Ct);
        g.ChangeHair(42);
        g.Change(GearSlot.Head, 900);
        var before = g.Json;
        Assert.False((await s.UndoAsync(Ct)).Ok);
        Assert.Equal(before, g.Json);
        Assert.Null(s.UndoLabel);
        Assert.True((await s.RemoveAsync(A, Ct)).Ok);
        Assert.Equal(900ul, g[GearSlot.Head].Item);
        Assert.Contains("\"Hairstyle\":{\"Value\":42}", g.Json);
        Assert.Equal(100ul + (int)GearSlot.Body, g[GearSlot.Body].Item);
    }

    [Fact]
    public async Task A_slot_that_could_not_be_removed_can_be_tried_again()
    {
        var g = new Mirror();
        var start = g.Json;
        var s = new WearService(g);
        await s.WearAsync(A, SetA, Ct);
        g.Refuses.Add(GearSlot.Legs);
        Assert.Contains("Not taken off: Item2 (Legs: ItemInvalid)", (await s.RemoveAsync(A, Ct)).Text);
        Assert.Equal(GearSlot.Legs, Assert.Single(s.ItemsOn(A)).Slot);
        g.Refuses.Clear();
        Assert.True((await s.RemoveAsync(A, Ct)).Ok);
        Assert.Equal(start, g.Json);
    }

    [Fact]
    public async Task Another_character_never_gets_the_first_ones_look()
    {
        var g = new Mirror();
        var who = new Who();
        var s = new WearService(g, who);
        await s.WearAsync(A, SetA, Ct);
        who.Id = 2;
        var now = g.Json;
        Assert.Equal("Nothing to undo", (await s.UndoAsync(Ct)).Title);
        Assert.Equal("Nothing to remove", (await s.RemoveAsync(A, Ct)).Title);
        Assert.Equal(now, g.Json);
    }
}
