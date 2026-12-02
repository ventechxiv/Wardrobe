using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Equipment;
using Wardrobe.Contracts.GameData;
using Wardrobe.Contracts.Library;
using Wardrobe.Contracts.Profiles;
using Wardrobe.Core.Equipment;

namespace Wardrobe.Core.Tests;

public sealed class EquipmentTests
{
    private static readonly EquipmentModel[] Gear =
    [
        new(1, "Moonlight Dress", "top", 797, 1),
        new(2, "Spring Dress", "top", 797, 2),     // same model as the Moonlight Dress
        new(3, "Casual Jacket", "top", 120, 1),
        new(4, "Plain Shirt", "top", 300, 1),
        new(5, "Lucky Ring", "rir", 50, 1), new(5, "Lucky Ring", "ril", 50, 1),
        new(6, "Overall", "top", 400, 1), new(6, "Overall", "dwn", 400, 1),
        new(7, "", "top", 999, 1),               // unnamed: skipped
    ];

    private static ModOnModel M(string id, bool on, int prio = 0) => new(new ModId(id), id, on, prio);

    private static EquipmentAvailability Build(IReadOnlyList<EquipmentReservation>? reservations = null)
    {
        var affected = new Dictionary<ModId, IReadOnlyList<AffectedItem>>
        {
            [new ModId("DressA")] = [new AffectedItem(GameEntityKind.Item, 1, "Moonlight Dress", "e0797 top"), new AffectedItem(GameEntityKind.Item, 2, "Spring Dress", "e0797 top")],
            [new ModId("DressB")] = [new AffectedItem(GameEntityKind.Item, 1, "Moonlight Dress", "e0797 top")],
            [new ModId("Jacket")] = [new AffectedItem(GameEntityKind.Item, 3, "Casual Jacket", "e0120 top")],
            [new ModId("Ring")] = [new AffectedItem(GameEntityKind.Item, 5, "Lucky Ring", "a0050 rir")],
            [new ModId("Mount")] = [new AffectedItem(GameEntityKind.Mount, 9, "Horse", "m0001")],
        };
        var mods = new Dictionary<ModId, ModOnModel>
        {
            [new ModId("DressA")] = M("DressA", true, 5), [new ModId("DressB")] = M("DressB", true, 1),
            [new ModId("Jacket")] = M("Jacket", false), [new ModId("Ring")] = M("Ring", true), [new ModId("Mount")] = M("Mount", true),
        };
        return EquipmentAvailability.Build(Gear, affected, mods, reservations ?? []);
    }

    [Fact]
    public void Status_follows_mods_on_the_shared_model()
    {
        var a = Build();
        var byName = a.Entries.ToDictionary(e => e.Name);

        Assert.False(byName.ContainsKey(""));
        Assert.Equal(Availability.Conflict, byName["Moonlight Dress"].Status);
        Assert.Equal(Availability.Conflict, byName["Spring Dress"].Status); // shares e0797 top
        Assert.Equal(1, byName["Spring Dress"].SharedWith);
        Assert.Equal(["DressA", "DressB"], byName["Moonlight Dress"].Mods.Select(m => m.Name)); // enabled, by priority
        Assert.Equal(Availability.Associated, byName["Casual Jacket"].Status);
        Assert.Equal(Availability.Available, byName["Plain Shirt"].Status);
        Assert.Equal(Availability.InUse, byName["Lucky Ring"].Status);
        Assert.Equal([new ModelKey('a', 50, "rir"), new ModelKey('a', 50, "ril")], byName["Lucky Ring"].Models);
        Assert.Equal(2, byName["Overall"].Models.Count);
        Assert.Equal(["Overall", "Plain Shirt"], a.FreeIn("top").Select(e => e.Name).Order());
    }

    [Fact]
    public void Reservations_mark_every_item_on_the_model_and_scopes_apply()
    {
        var res = new EquipmentReservation(1, new ModelKey('e', 300, "top"), 4, "Plain Shirt", ReservationScope.Global, null, "keep", DateTimeOffset.Now);
        var a = Build([res]);
        Assert.Equal(Availability.Reserved, a.Entries.Single(e => e.Name == "Plain Shirt").Status);
        Assert.DoesNotContain(a.FreeIn("top"), e => e.Name == "Plain Shirt");

        var profile = new CharacterProfile(7, "Main", 1, null, null, null, null, null, null, DateTimeOffset.Now, DateTimeOffset.Now);
        var coll = new CollectionId(Guid.NewGuid());
        Assert.True(EquipmentAvailability.Applies(res with { Scope = ReservationScope.Profile, ScopeRef = "7" }, profile, coll));
        Assert.False(EquipmentAvailability.Applies(res with { Scope = ReservationScope.Profile, ScopeRef = "8" }, profile, coll));
        Assert.False(EquipmentAvailability.Applies(res with { Scope = ReservationScope.Profile, ScopeRef = "7" }, null, coll));
        Assert.True(EquipmentAvailability.Applies(res with { Scope = ReservationScope.Collection, ScopeRef = coll.Value.ToString("D") }, null, coll));
        Assert.False(EquipmentAvailability.Applies(res with { Scope = ReservationScope.Collection, ScopeRef = Guid.NewGuid().ToString("D") }, null, coll));
    }

    [Fact]
    public void Model_keys_parse_the_affected_item_text()
    {
        Assert.Equal(new ModelKey('e', 797, "top"), ModelKey.Parse("e0797 top"));
        Assert.Equal("a0050 rir", new ModelKey('a', 50, "rir").ToString());
        Assert.Null(ModelKey.Parse("w0201 b0043"));
        Assert.Null(ModelKey.Parse("m0001"));
        Assert.Equal('a', ModelKey.KindForSlot("nek"));
        Assert.Equal('e', ModelKey.KindForSlot("glv"));
    }
}
