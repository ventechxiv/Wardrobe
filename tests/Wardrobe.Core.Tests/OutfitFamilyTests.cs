using Wardrobe.Contracts.Imports;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Outfits;
using Wardrobe.Core.Studio;

namespace Wardrobe.Core.Tests;

public sealed class OutfitFamilyTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static Outfit O(long id, string name, string? category = null, bool favourite = false, int created = 0, long? profile = null)
        => new(id, name, [], OutfitPlanner.DefaultScope, null, null, null, T0.AddDays(created), T0.AddDays(created), profile, category, Favourite: favourite);

    internal sealed class MemorySettings : ISettingsStore
    {
        public Dictionary<string, string> Values { get; } = [];
        public Task<string?> GetAsync(string key, CancellationToken ct = default) => Task.FromResult(Values.GetValueOrDefault(key));

        public Task SetAsync(string key, string value, CancellationToken ct = default)
        {
            Values[key] = value;
            return Task.CompletedTask;
        }
    }

    private static readonly IReadOnlyList<Outfit> Wardrobe =
    [
        O(1, "Autumn Vibes - Outdoor", "Casual", created: 1),
        O(2, "Autumn Vibes - Indoor", "Cozy", created: 3),
        O(3, "Ball Gown", "Formal", favourite: true, created: 2),
        O(4, "Beach Day", "Swimwear", created: 4),
    ];

    [Fact]
    public async Task Existing_outfits_stay_standalone_until_grouped()
    {
        var families = new OutfitFamilies(new MemorySettings());
        await families.LoadAsync(TestContext.Current.CancellationToken);
        var cards = OutfitFamilies.Group(Wardrobe, families.All, new GalleryQuery(), grouped: true);
        Assert.Equal(4, cards.Count);
        Assert.All(cards, c => Assert.False(c.HasVariants));
    }

    [Fact]
    public async Task Adding_an_existing_outfit_makes_one_card_with_a_dropdown_and_survives_a_restart()
    {
        var store = new MemorySettings();
        var families = new OutfitFamilies(store);
        await families.LoadAsync(TestContext.Current.CancellationToken);
        var family = await families.AddAsync(Wardrobe[0], [2]);
        Assert.Equal([1L, 2L], family.Variants);
        Assert.Equal(1, family.DefaultId);
        Assert.Equal("Autumn Vibes - Outdoor", family.Name); // named after the outfit it was made from; renameable
        await families.RenameAsync(family.Id, "Autumn Vibes");
        await families.SelectAsync(family.Id, 2);

        var reloaded = new OutfitFamilies(store);
        await reloaded.LoadAsync(TestContext.Current.CancellationToken);
        var cards = OutfitFamilies.Group(Wardrobe, reloaded.All, new GalleryQuery(), grouped: true);
        Assert.Equal(3, cards.Count);
        var card = Assert.Single(cards, c => c.Family is not null);
        Assert.Equal("Autumn Vibes", card.Name);
        Assert.True(card.HasVariants);
        Assert.Equal(2, card.Shown.Id); // the remembered choice, not the default
    }

    [Fact]
    public async Task The_worn_variant_is_shown_and_expanded_view_lists_every_outfit()
    {
        var families = new OutfitFamilies(new MemorySettings());
        await families.CreateAsync("Autumn Vibes", [1, 2]);
        var cards = OutfitFamilies.Group(Wardrobe, families.All, new GalleryQuery(), grouped: true, worn: new HashSet<long> { 2 });
        Assert.Equal(2, cards.Single(c => c.Family is not null).Shown.Id);
        Assert.Equal(4, OutfitFamilies.Group(Wardrobe, families.All, new GalleryQuery(), grouped: false).Count);
    }

    [Fact]
    public async Task Choosing_a_variant_switches_the_card_even_while_another_is_worn()
    {
        var families = new OutfitFamilies(new MemorySettings());
        var f = await families.CreateAsync("Autumn Vibes", [1, 2]);
        var worn = new HashSet<long> { 1 };
        await families.SelectAsync(f.Id, 2);
        var card = OutfitFamilies.Group(Wardrobe, families.All, new GalleryQuery(), grouped: true, worn).Single(c => c.Family is not null);
        Assert.Equal(2, card.Shown.Id);
        await families.SelectAsync(f.Id, 1);
        card = OutfitFamilies.Group(Wardrobe, families.All, new GalleryQuery(), grouped: true, worn).Single(c => c.Family is not null);
        Assert.Equal(1, card.Shown.Id);
    }

    [Fact]
    public async Task A_chosen_variant_that_leaves_the_family_hands_the_card_back_to_the_worn_one()
    {
        var families = new OutfitFamilies(new MemorySettings());
        var f = await families.CreateAsync("Autumn Vibes", [1, 2, 4]);
        await families.SelectAsync(f.Id, 4);
        await families.MoveAsync(4, null);
        Assert.Null(families.Find(f.Id)!.SelectedId);
        var card = OutfitFamilies.Group(Wardrobe, families.All, new GalleryQuery(), grouped: true, new HashSet<long> { 2 })
            .Single(c => c.Family is not null);
        Assert.Equal(2, card.Shown.Id);
    }

    [Fact]
    public async Task Search_and_category_match_any_variant()
    {
        var families = new OutfitFamilies(new MemorySettings());
        await families.CreateAsync("Autumn Vibes", [1, 2]);
        var bySearch = OutfitFamilies.Group(Wardrobe, families.All, new GalleryQuery("indoor"), grouped: true);
        Assert.Equal("Autumn Vibes", Assert.Single(bySearch).Name);
        var byCategory = OutfitFamilies.Group(Wardrobe, families.All, new GalleryQuery(Category: "Cozy"), grouped: true);
        Assert.Equal("Autumn Vibes", Assert.Single(byCategory).Name);
        Assert.DoesNotContain(OutfitFamilies.Group(Wardrobe, families.All, new GalleryQuery(FavouritesOnly: true), grouped: true), c => c.Family is not null);
    }

    [Fact]
    public async Task An_outfit_is_in_one_family_only_and_empty_families_disappear()
    {
        var families = new OutfitFamilies(new MemorySettings());
        var a = await families.CreateAsync("A", [1, 2]);
        var b = await families.CreateAsync("B", [3]);
        await families.MoveAsync(2, b.Id);
        Assert.Equal([1L], families.Find(a.Id)!.Variants);
        Assert.Equal([3L, 2L], families.Find(b.Id)!.Variants);
        await families.MoveAsync(1, null); // last variant of A made standalone
        Assert.Null(families.Find(a.Id));
        Assert.Null(families.FamilyOf(1));
    }

    [Fact]
    public async Task Deleting_the_default_variant_moves_the_default_and_reorder_keeps_ids()
    {
        var families = new OutfitFamilies(new MemorySettings());
        var f = await families.CreateAsync("Autumn Vibes", [1, 2, 4]);
        await families.ReorderAsync(f.Id, 2, 0);
        Assert.Equal([4L, 1L, 2L], families.Find(f.Id)!.Variants);
        Assert.True(await families.PruneAsync([2, 3, 4]));
        var after = families.Find(f.Id)!;
        Assert.Equal([4L, 2L], after.Variants);
        Assert.Equal(4, after.DefaultId);
        Assert.False(await families.PruneAsync([2, 3, 4]));
    }

    [Fact]
    public async Task Unreadable_or_circular_data_is_cleaned_up_on_load()
    {
        var store = new MemorySettings();
        store.Values[OutfitFamilies.SettingsKey] = """[{"Id":1,"Name":"A","Variants":[1,2],"DefaultId":9},{"Id":2,"Name":"B","Variants":[2,3],"DefaultId":2},{"Id":3,"Name":"C","Variants":[],"DefaultId":0}]""";
        var families = new OutfitFamilies(store);
        await families.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, families.All.Count);
        Assert.Equal(1, families.Find(1)!.DefaultId); // pointed at a non-variant
        Assert.Equal([3L], families.Find(2)!.Variants); // outfit 2 stays in the first family only
        Assert.Equal(3, families.Find(2)!.DefaultId);

        var broken = new MemorySettings();
        broken.Values[OutfitFamilies.SettingsKey] = "not json";
        var none = new OutfitFamilies(broken);
        await none.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Empty(none.All);
    }

    [Fact]
    public void Name_suggestions_group_variants_but_never_apply_them()
    {
        var suggestions = OutfitFamilies.Suggest(Wardrobe, []);
        var (name, list) = Assert.Single(suggestions);
        Assert.Equal("Autumn Vibes", name);
        Assert.Equal([2L, 1L], list.Select(o => o.Id)); // alphabetical: Indoor, Outdoor
        Assert.Equal("Moonlit Garden", OutfitFamilies.BaseName("Moonlit Garden (Night)"));
        Assert.Equal("Ball Gown", OutfitFamilies.BaseName("Ball Gown"));
    }

    [Fact]
    public async Task Studio_uses_the_family_category_for_a_variant_without_its_own_preset()
    {
        var studio = new StudioService(new MemorySettings());
        await studio.LoadAsync(TestContext.Current.CancellationToken);
        await studio.AssignCategoryAsync("Casual", "plum");
        Assert.Equal(("plum", "category"), (studio.Resolve(null, "Casual", null).Preset.Id, studio.Resolve(null, "Casual", null).From));
        Assert.Equal("ivory", studio.Resolve("ivory", "Casual", null).Preset.Id);

        var copy = await studio.DuplicateAsync(studio.Find("plum")!);
        var renamed = await studio.RenameAsync(copy.Id, "Plum Night");
        Assert.Equal("Plum Night", renamed!.Name);
        Assert.Null(await studio.RenameAsync("plum", "Not allowed")); // built-in presets keep their names
    }

    /// <summary>A settings store with one slow write, like a thread-pool write that is overtaken by the next one.</summary>
    private sealed class SlowFirstWrite(int slow = 1) : ISettingsStore
    {
        private int writes;
        public Dictionary<string, string> Values { get; } = [];
        public Task<string?> GetAsync(string key, CancellationToken ct = default) => Task.FromResult(Values.GetValueOrDefault(key));

        public async Task SetAsync(string key, string value, CancellationToken ct = default)
        {
            if (Interlocked.Increment(ref writes) == slow)
                await Task.Delay(150, ct);
            lock (Values)
                Values[key] = value;
        }
    }

    [Fact]
    public async Task Quick_changes_are_stored_in_order_so_the_latest_wins()
    {
        var store = new SlowFirstWrite(slow: 2); // the first reorder (write 1 is the family itself)
        var families = new OutfitFamilies(store);
        var f = await families.CreateAsync("Autumn Vibes", [1, 2, 4]);
        var first = families.ReorderAsync(f.Id, 0, 2); // [2, 4, 1], slow write
        var second = families.ReorderAsync(f.Id, 0, 1); // [4, 2, 1]
        await Task.WhenAll(first, second);
        var reloaded = new OutfitFamilies(store);
        await reloaded.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal([4L, 2L, 1L], reloaded.Find(f.Id)!.Variants);

        var studioStore = new SlowFirstWrite();
        var studio = new StudioService(studioStore);
        var a = studio.SetDefaultAsync("plum"); // slow write
        var b = studio.SetDefaultAsync("ivory");
        await Task.WhenAll(a, b);
        var studio2 = new StudioService(studioStore);
        await studio2.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal("ivory", studio2.Default.Id);
    }

    [Fact]
    public async Task A_family_made_from_a_favourite_outfit_stays_a_favourite()
    {
        var families = new OutfitFamilies(new MemorySettings());
        await families.AddAsync(Wardrobe[2], [4]); // Ball Gown is a favourite
        Assert.Single(OutfitFamilies.Group(Wardrobe, families.All, new GalleryQuery(FavouritesOnly: true), grouped: true));
    }

    /// <summary>A settings store whose reads are slow, like the database on startup.</summary>
    private sealed class SlowRead(ISettingsStore inner) : ISettingsStore
    {
        public async Task<string?> GetAsync(string key, CancellationToken ct = default)
        {
            await Task.Delay(150, ct);
            return await inner.GetAsync(key, ct);
        }

        public Task SetAsync(string key, string value, CancellationToken ct = default) => inner.SetAsync(key, value, ct);
    }

    [Fact]
    public async Task A_change_made_while_families_load_keeps_the_stored_families()
    {
        var store = new MemorySettings();
        var first = new OutfitFamilies(store);
        await first.LoadAsync(TestContext.Current.CancellationToken);
        var autumn = await first.AddAsync(Wardrobe[0], [2]);

        var families = new OutfitFamilies(new SlowRead(store));
        var loading = families.LoadAsync(TestContext.Current.CancellationToken);
        var beach = await families.AddAsync(Wardrobe[3], [3]); // before the load has finished
        await loading;
        Assert.Equal(2, families.All.Count);
        Assert.Equal([1L, 2L], families.Find(autumn.Id)!.Variants);
        Assert.NotEqual(autumn.Id, beach.Id);

        var reloaded = new OutfitFamilies(store);
        await reloaded.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, reloaded.All.Count);
    }

    [Fact]
    public async Task A_starred_variant_stars_its_family_card()
    {
        var outfits = Wardrobe.Select(o => o.Id == 2 ? o with { Favourite = true } : o).ToList();
        var families = new OutfitFamilies(new MemorySettings());
        await families.AddAsync(outfits[0], [2]);
        var cards = OutfitFamilies.Group(outfits, families.All, new GalleryQuery(), grouped: true);
        Assert.True(Assert.Single(cards, c => c.HasVariants).Favourite);
        Assert.Contains(OutfitFamilies.Group(outfits, families.All, new GalleryQuery(FavouritesOnly: true), grouped: true), c => c.HasVariants);
    }

    [Theory]
    [InlineData(OutfitSort.Name)]
    [InlineData(OutfitSort.Newest)]
    [InlineData(OutfitSort.RecentlyChanged)]
    [InlineData(OutfitSort.Category)]
    public async Task Starred_cards_come_first_in_every_sort(OutfitSort sort)
    {
        var families = new OutfitFamilies(new MemorySettings());
        await families.AddAsync(Wardrobe[0], [2]);
        foreach (var star in Wardrobe)
        {
            var outfits = Wardrobe.Select(o => o with { Favourite = o.Id == star.Id }).ToList();
            var cards = OutfitFamilies.Group(outfits, families.All, new GalleryQuery(Sort: sort), grouped: true);
            Assert.Contains(cards[0].Variants, v => v.Id == star.Id);
        }
    }
}
