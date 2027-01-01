using System.Text.Json.Nodes;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Equipment;
using Wardrobe.Contracts.GameData;
using Wardrobe.Contracts.Library;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Contracts.Priority;
using Wardrobe.Contracts.Profiles;
using Wardrobe.Core.Library;
using Wardrobe.Core.Outfits;
using Wardrobe.Core.Priority;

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

    internal sealed class Mirror : IGlamourerBridge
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
                eq[key] = new JsonObject { ["ItemId"] = 100 + (int)slot, ["Stain"] = (int)slot, ["Stain2"] = 1, ["Apply"] = true, ["ApplyStain"] = true };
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

        /// <summary>Advanced dye rows by key, like Glamourer's <c>Materials</c>.</summary>
        public string Dyes => string.Join(",", (root["Materials"] as JsonObject ?? []).OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value!["Gloss"]}"));

        public void Dye(string key, int gloss)
        {
            if (root["Materials"] is not JsonObject)
                root["Materials"] = new JsonObject();
            root["Materials"]![key] = new JsonObject { ["Enabled"] = true, ["Gloss"] = gloss };
        }

        public bool RefusesLooks;

        public void ChangeHair(int value) => root["Customize"]!["Hairstyle"]!["Value"] = value;

        public bool IsAvailable => true;
        public string Status => "fake";
        public event Action? AutomationReapplied { add { } remove { } }
        public Task RefreshAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<GlamourerDesign>> GetDesignsAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<BridgeResult> ApplyDesignToPlayerAsync(Guid design, CancellationToken ct = default) => throw new NotSupportedException();

        /// <summary>Like Glamourer: only parts with their apply flag on change; advanced dye rows are added to the ones there.</summary>
        public Task<BridgeResult> ApplyPlayerStateJsonAsync(string json, CancellationToken ct = default)
        {
            if (RefusesLooks)
                return Task.FromResult(BridgeResult.Fail("InvalidState"));
            var look = JsonNode.Parse(json)!;
            foreach (var key in Keys.Values)
            {
                var (from, to) = (look["Equipment"]![key]!, root["Equipment"]![key]!);
                if (from["Apply"]!.GetValue<bool>())
                    to["ItemId"] = 9999;
                if (from["ApplyStain"]!.GetValue<bool>())
                    to["Stain"] = 99;
            }

            foreach (var (key, row) in look["Materials"]!.AsObject())
                Dye(key, row!["Gloss"]!.GetValue<int>());
            return Task.FromResult(BridgeResult.Success);
        }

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
                if (o["ItemId"]!.GetValue<int>() != (int)itemId && root["Materials"] is JsonObject rows) // the slot loads another item
                    foreach (var key in rows.Select(r => r.Key).Where(k => k.StartsWith(slot == GearSlot.Legs ? "0103" : slot == GearSlot.Body ? "0101" : "none", StringComparison.Ordinal)).ToList())
                        rows.Remove(key);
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

    [Fact]
    public async Task Remove_all_brings_back_advanced_dyes_of_its_own_slots_only()
    {
        foreach (var twice in new[] { false, true })
        {
            var g = new Mirror();
            g.Dye("01030001", 1); // legs
            g.Dye("0103020F", 2); // legs, another material
            g.Dye("01000005", 3); // head: not worn over
            g.Dye("010A0000", 4); // hair: not gear
            g.Dye("02000000", 5); // weapon
            var s = new WearService(g);
            await s.WearAsync(A, twice ? [Item(GearSlot.Legs, 2)] : SetA, Ct);
            if (twice)
                await s.WearAsync(A, SetA, Ct);
            Assert.Equal("01000005=3,010A0000=4,02000000=5", g.Dyes);
            g.Dye("01000005", 30); // changed since, in a slot the mod never had

            Assert.True((await s.RemoveAsync(A, Ct)).Ok);
            Assert.Equal("01000005=30,01030001=1,0103020F=2,010A0000=4,02000000=5", g.Dyes);
            Assert.Equal((100ul + (int)GearSlot.Legs, (int)GearSlot.Legs), g[GearSlot.Legs]); // applying them changed no item or dye
        }
    }

    [Fact]
    public async Task Advanced_dyes_survive_two_mods_and_stay_away_from_a_slot_changed_since()
    {
        var g = new Mirror();
        g.Dye("01030001", 1);
        var s = new WearService(g);
        await s.WearAsync(A, SetA, Ct);
        await s.WearAsync(B, [Item(GearSlot.Legs, 50)], Ct);
        await s.RemoveAsync(A, Ct);
        Assert.Equal("", g.Dyes); // mod B still has the legs
        await s.RemoveAsync(B, Ct);
        Assert.Equal("01030001=1", g.Dyes);

        await s.WearAsync(A, SetA, Ct);
        g.Change(GearSlot.Legs, 900);
        await s.RemoveAsync(A, Ct);
        Assert.Equal("", g.Dyes);
    }

    [Fact]
    public async Task Refused_advanced_dyes_are_reported()
    {
        var g = new Mirror();
        g.Dye("01030001", 1);
        var s = new WearService(g);
        await s.WearAsync(A, SetA, Ct);
        g.RefusesLooks = true;
        var r = await s.RemoveAsync(A, Ct);
        Assert.False(r.Ok);
        Assert.Contains("Your advanced dyes could not be put back: InvalidState.", r.Text);
    }
}

/// <summary>Wearing with the production Smart Priority service: the priority it raised goes back when the mod's items come off.</summary>
public sealed class WearPriorityTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ModId C = new("C"), B = new("B");
    private static readonly WearItem[] Items = [new(GearSlot.Body, 1, "Coat"), new(GearSlot.Legs, 2, "Skirt")];
    private readonly FakeEngine engine = new();
    private readonly MemoryPriorityStore store = new();
    private readonly ModLibraryService library;
    private readonly SmartPriorityService priority;
    private readonly WearServiceTests.Mirror look = new();
    private readonly WearService wear;
    private readonly CollectionId self;

    public WearPriorityTests()
    {
        engine.Caps = new EngineCapabilitySetBuilder()
            .Supported(EngineCapability.EnumerateMods).Supported(EngineCapability.ReadModSettings).Supported(EngineCapability.SetModEnabled)
            .Supported(EngineCapability.SetModPriority).Supported(EngineCapability.SetModInheritance).Supported(EngineCapability.ReadCollectionAssignments).Build();
        self = engine.LocalCollection!.Id;
        foreach (var id in new[] { C, B })
        {
            engine.InstalledMods[id] = id.Directory;
            engine.Contents[id] = store.Stored[id] = Fixtures.Contents(id.Directory, [Fixtures.Top]);
        }

        engine.SettingsStore[(self, C)] = Fixtures.On(3);
        engine.SettingsStore[(self, B)] = Fixtures.On(15);
        library = new ModLibraryService(engine);
        priority = new SmartPriorityService(engine, library, store, store, TimeSpan.Zero);
        wear = new WearService(look, priority: priority);
    }

    public void Dispose() => library.Dispose();

    private (bool Enabled, int Priority) Now => (engine.SettingsStore[(self, C)].Enabled, engine.SettingsStore[(self, C)].Priority);

    private async Task Wear(params WearItem[] items)
    {
        await library.RefreshAsync(Ct);
        var (plan, error) = await priority.PlanAsync(C, ct: Ct);
        Assert.Null(error);
        var raise = plan!.CurrentlyEnabled && !plan.ChangesPriority ? null : (await priority.ActivateAsync(plan, Ct)).Raise;
        Assert.True((await wear.WearAsync(C, items, Ct, raise)).Ok);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Taking_the_items_off_puts_the_priority_back_once_and_leaves_the_mod_on(bool undo, bool wasOn)
    {
        engine.SettingsStore[(self, C)] = wasOn ? Fixtures.On(3) : Fixtures.Off(3);
        await Wear(Items);
        Assert.Equal((true, 16), Now);

        var r = undo ? await wear.UndoAsync(Ct) : await wear.RemoveAsync(C, Ct);
        Assert.True(r.Ok, r.Text);
        Assert.Contains("The mod's priority is back to 3.", r.Text);
        Assert.Equal((true, 3), Now);
        Assert.Equal(wasOn, store.Transactions[0].UndoneAt is not null);
        Assert.Equal(TransactionKind.Restore, store.Transactions[^1].Kind);
        Assert.Equal(15, engine.SettingsStore[(self, B)].Priority);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task When_nothing_goes_on_the_priority_goes_back_at_once(bool wornBefore)
    {
        if (wornBefore)
        {
            await Wear(Items[0]);
            engine.SettingsStore[(self, B)] = Fixtures.On(40);
        }

        look.Refuses.UnionWith([GearSlot.Body, GearSlot.Legs]);
        await library.RefreshAsync(Ct);
        var (plan, _) = await priority.PlanAsync(C, ct: Ct);
        var r = await wear.WearAsync(C, Items, Ct, (await priority.ActivateAsync(plan!, Ct)).Raise);
        Assert.False(r.Ok);
        Assert.Equal(!wornBefore, r.Text.Contains("The mod's priority is back to 3."));
        Assert.Equal((true, wornBefore ? 41 : 3), Now); // still needed while the first item is on

        look.Refuses.Clear();
        await wear.RemoveAsync(C, Ct);
        Assert.Equal((true, 3), Now);
    }

    [Fact]
    public async Task Two_raises_go_back_to_the_first_priority()
    {
        await Wear(Items[0]);
        engine.SettingsStore[(self, B)] = Fixtures.On(40);
        await Wear(Items);
        Assert.Equal((true, 41), Now);
        await wear.RemoveAsync(C, Ct);
        Assert.Equal((true, 3), Now);
    }

    [Fact]
    public async Task A_priority_the_user_set_since_stays()
    {
        await Wear(Items);
        engine.SettingsStore[(self, C)] = Fixtures.On(77);
        var r = await wear.RemoveAsync(C, Ct);
        Assert.True(r.Ok);
        Assert.Contains("left alone because you changed it since", r.Text);
        Assert.Equal((true, 77), Now);
        await Wear(Items); // already wins at 77: nothing raised, so nothing to put back
        await wear.RemoveAsync(C, Ct);
        Assert.Equal((true, 77), Now);
    }

    [Fact]
    public async Task The_priority_stays_while_one_of_its_items_is_still_worn()
    {
        await Wear(Items);
        look.Change(GearSlot.Body, 1, 55); // same coat, new dye: left alone by Remove all
        await wear.RemoveAsync(C, Ct);
        Assert.Equal((true, 16), Now);

        look.Change(GearSlot.Body, 900);
        await Wear(Items);
        look.Refuses.Add(GearSlot.Legs);
        await wear.RemoveAsync(C, Ct);
        Assert.Equal((true, 16), Now);
        look.Refuses.Clear();
        await wear.RemoveAsync(C, Ct);
        Assert.Equal((true, 3), Now);
    }

    [Fact]
    public async Task Works_without_priority_history_and_restores_inheritance()
    {
        await priority.SaveSettingsAsync(new SmartPrioritySettings(RecordHistory: false), Ct);
        engine.SettingsStore[(self, C)] = engine.ParentSettings[C] = Fixtures.On(3, inherited: true);
        await Wear(Items);
        await wear.RemoveAsync(C, Ct);
        Assert.Equal((true, 3), Now);
        Assert.True(engine.SettingsStore[(self, C)].Inherited);
        Assert.Empty(store.Transactions);
    }

    [Fact]
    public async Task An_outfit_or_another_look_makes_wear_forget_the_priority()
    {
        await Wear(Items);
        wear.Forget();
        Assert.Equal("Nothing to remove", (await wear.RemoveAsync(C, Ct)).Title);
        Assert.Equal((true, 16), Now);
    }
}
