using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;
using Wardrobe.Core.Classification;
using Wardrobe.Core.Library;

namespace Wardrobe.Core.Tests;

public sealed class EffectiveClassificationTests
{
    private static CategoryClaim Auto(string key, double conf = 0.95, bool primary = true)
        => new(key, conf, primary, 3, "A:resources", ["file evidence"]);

    private static UserModEdits Edits(params (string Key, bool Include)[] cats)
        => new(cats.Select(c => new UserCategoryEdit(c.Key, c.Include, DateTimeOffset.Now)).ToList(), [], null);

    [Fact]
    public void No_edits_returns_the_automatic_result_unchanged()
    {
        IReadOnlyList<CategoryClaim> auto = [Auto("clothing/bottoms/pants")];
        Assert.Same(auto, EffectiveClassification.Categories(auto, UserModEdits.None));
    }

    [Fact]
    public void User_can_replace_a_wrong_category()
    {
        var result = EffectiveClassification.Categories(
            [Auto("clothing/bottoms"), Auto("clothing/bottoms/pants")],
            Edits(("clothing/bottoms/pants", false), ("clothing/bottoms/skirts", true)));

        Assert.Equal(["clothing/bottoms/skirts", "clothing/bottoms"], result.Select(c => c.CategoryKey));
        Assert.Equal(EffectiveClassification.UserStage, result[0].Stage);
        Assert.True(result[0].IsPrimary);
    }

    [Fact]
    public void Adding_a_secondary_automatic_category_promotes_it_and_keeps_its_evidence()
    {
        var result = EffectiveClassification.Categories(
            [Auto("other/shared-resources", 0.15), Auto("appearance/tattoos", 0.3, primary: false)],
            Edits(("appearance/tattoos", true)));

        var tattoos = Assert.Single(result, c => c.CategoryKey == "appearance/tattoos");
        Assert.True(tattoos.IsPrimary);
        Assert.Equal(["Set by you", "file evidence"], tattoos.Evidence);
    }

    [Fact]
    public void Hiding_every_category_falls_back_to_unclassified_and_adding_one_replaces_unclassified()
    {
        var hidden = EffectiveClassification.Categories([Auto("clothing/gloves")], Edits(("clothing/gloves", false)));
        Assert.Equal([Taxonomy.Unclassified], hidden.Where(c => c.IsPrimary).Select(c => c.CategoryKey));

        var added = EffectiveClassification.Categories([new CategoryClaim(Taxonomy.Unclassified, 0, true, 0, "A:resources", [])], Edits(("other/utilities", true)));
        Assert.Equal(["other/utilities"], added.Select(c => c.CategoryKey));
    }

    [Fact]
    public void Tags_merge_user_additions_and_hidden_automatic_tags()
    {
        var edits = new UserModEdits([], [new UserTagEdit("favourite", true, DateTimeOffset.Now), new UserTagEdit("body:yab", false, DateTimeOffset.Now)], null);
        var result = EffectiveClassification.Tags(
            [new DerivedTag("body:yab", 0.5, "B:metadata", []), new DerivedTag("body:bibo+", 0.85, "B:metadata", [])], edits);
        Assert.Equal(["favourite", "body:bibo+"], result.Select(t => t.Tag));
    }

    [Theory]
    [InlineData(0.95, null)]
    [InlineData(0.5, null)]
    [InlineData(0.24, "Low confidence (0.24)")]
    public void Review_reason_uses_best_primary_confidence(double confidence, string? expected)
        => Assert.Equal(expected, EffectiveClassification.ReviewReason([Auto("appearance/eyes", confidence)], UserModEdits.None));

    [Fact]
    public void Unclassified_needs_review_until_reviewed_or_corrected()
    {
        IReadOnlyList<CategoryClaim> auto = [new CategoryClaim(Taxonomy.Unclassified, 0, true, 0, "A:resources", [])];
        Assert.Equal("No category found", EffectiveClassification.ReviewReason(auto, UserModEdits.None));
        Assert.Null(EffectiveClassification.ReviewReason(auto, new UserModEdits([], [], DateTimeOffset.Now)));
        Assert.Null(EffectiveClassification.ReviewReason(auto, Edits(("other/utilities", true))));
    }
}

public sealed class ModCorrectionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ModId M = new("m");

    private sealed class MemoryEdits : IUserEditStore
    {
        public readonly Dictionary<string, bool> Categories = [];
        public readonly Dictionary<string, bool> Tags = [];
        public DateTimeOffset? Reviewed;

        public Task<IReadOnlyDictionary<ModId, UserModEdits>> GetUserEditsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyDictionary<ModId, UserModEdits>>(new Dictionary<ModId, UserModEdits>
            {
                [M] = new(Categories.Select(kv => new UserCategoryEdit(kv.Key, kv.Value, DateTimeOffset.Now)).ToList(),
                    Tags.Select(kv => new UserTagEdit(kv.Key, kv.Value, DateTimeOffset.Now)).ToList(), Reviewed),
            });

        public Task SetCategoryEditAsync(ModId mod, string categoryKey, bool? include, CancellationToken ct = default)
        {
            if (include is { } i) Categories[categoryKey] = i; else Categories.Remove(categoryKey);
            return Task.CompletedTask;
        }

        public Task SetTagEditAsync(ModId mod, string tag, bool? include, CancellationToken ct = default)
        {
            if (include is { } i) Tags[tag] = i; else Tags.Remove(tag);
            return Task.CompletedTask;
        }

        public Task SetReviewedAsync(ModId mod, bool reviewed, CancellationToken ct = default)
        {
            Reviewed = reviewed ? DateTimeOffset.Now : null;
            return Task.CompletedTask;
        }

        public Task ClearUserEditsAsync(ModId mod, CancellationToken ct = default)
        {
            Categories.Clear();
            Tags.Clear();
            Reviewed = null;
            return Task.CompletedTask;
        }
    }

    private static async Task<(CategoryIndex Index, ModCorrections Corrections, MemoryEdits Edits, IDisposable Owner)> Create()
    {
        var engine = new FakeEngine();
        var store = new RecordingStore();
        await store.SaveAnalysesAsync([new ModAnalysis(M, "fp", new ModContents(M, "x", 4, []), new Dictionary<string, GameResource>(),
            [new CategoryClaim("other/shared-resources", 0.15, true, 1, "A:resources", ["e"])], [],
            [new DerivedTag("body:yab", 0.5, "B:metadata", ["d"])])], Ct);
        var lib = new ModLibraryService(engine);
        var sync = new LibrarySyncService(engine, lib, new LibraryIndexer(engine, store));
        var edits = new MemoryEdits();
        var index = new CategoryIndex(store, sync, edits);
        await index.ReloadAsync(Ct);
        return (index, new ModCorrections(edits, index), edits, new Owner(index, sync, lib));
    }

    private sealed class Owner(params IDisposable[] items) : IDisposable
    {
        public void Dispose()
        {
            foreach (var i in items) i.Dispose();
        }
    }

    [Fact]
    public async Task Correcting_a_low_confidence_mod_moves_it_and_clears_review()
    {
        var (index, corrections, _, owner) = await Create();
        using var _ = owner;
        Assert.Equal(1, index.ReviewCount);

        await corrections.SetCategoryAsync(M, "appearance/tattoos", true);
        await corrections.SetCategoryAsync(M, "other/shared-resources", false);

        Assert.Null(corrections.LastError);
        Assert.Equal(0, index.ReviewCount);
        Assert.True(index.Matches(M, "appearance"));
        Assert.False(index.Matches(M, "other/shared-resources"));
        Assert.Equal(1, index.Count("appearance/tattoos"));
    }

    [Fact]
    public async Task Choosing_the_automatic_answer_stores_no_edit()
    {
        var (_, corrections, edits, owner) = await Create();
        using var _ = owner;

        await corrections.SetCategoryAsync(M, "other/shared-resources", false);
        await corrections.SetCategoryAsync(M, "other/shared-resources", true);
        await corrections.SetTagAsync(M, "Body:YAB", true);

        Assert.Empty(edits.Categories);
        Assert.Empty(edits.Tags);
    }

    [Fact]
    public async Task User_tags_are_searchable_and_reset_restores_automatic_result()
    {
        var (index, corrections, _, owner) = await Create();
        using var _ = owner;

        await corrections.SetTagAsync(M, " Favourite ", true);
        await corrections.SetTagAsync(M, "body:yab", false);
        Assert.True(index.MatchesText(M, "favour"));
        Assert.False(index.MatchesText(M, "yab"));

        await corrections.ResetAsync(M);
        Assert.False(index.MatchesText(M, "favour"));
        Assert.True(index.MatchesText(M, "yab"));
        Assert.Equal(1, index.ReviewCount);
    }
}
