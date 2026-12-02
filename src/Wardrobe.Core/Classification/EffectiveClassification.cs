using Wardrobe.Contracts.Library;

namespace Wardrobe.Core.Classification;

/// <summary>
/// Combines automatic analysis with the user's corrections. User decisions always win; automatic data is
/// never modified, so removing a correction restores exactly what the analysis found.
/// </summary>
public static class EffectiveClassification
{
    public const string UserStage = "user";

    /// <summary>Mods whose best automatic primary category is below this confidence go to the review list.</summary>
    public const double ReviewThreshold = 0.5;

    public static string NormalizeTag(string tag) => tag.Trim().ToLowerInvariant();

    public static IReadOnlyList<CategoryClaim> Categories(IReadOnlyList<CategoryClaim> auto, UserModEdits edits)
    {
        if (edits.Categories.Count == 0)
            return auto;

        var hidden = edits.Categories.Where(e => !e.Include).Select(e => e.CategoryKey).ToHashSet(StringComparer.Ordinal);
        var added = edits.Categories.Where(e => e.Include).Select(e => e.CategoryKey).ToList();
        var addedSet = added.ToHashSet(StringComparer.Ordinal);

        var result = new List<CategoryClaim>();
        foreach (var key in added)
        {
            var existing = auto.FirstOrDefault(c => c.CategoryKey == key);
            result.Add(new CategoryClaim(key, 1.0, true, existing?.FileCount ?? 0, UserStage,
                ["Set by you", .. existing?.Evidence ?? []]));
        }

        result.AddRange(auto.Where(c => !hidden.Contains(c.CategoryKey)
                                        && !addedSet.Contains(c.CategoryKey)
                                        && !(added.Count > 0 && c.CategoryKey == Taxonomy.Unclassified)));

        if (!result.Any(c => c.IsPrimary))
            result.Insert(0, new CategoryClaim(Taxonomy.Unclassified, 1.0, true, 0, UserStage, ["You hid every automatic category"]));

        return result;
    }

    public static IReadOnlyList<DerivedTag> Tags(IReadOnlyList<DerivedTag> auto, UserModEdits edits)
    {
        if (edits.Tags.Count == 0)
            return auto;

        var hidden = edits.Tags.Where(e => !e.Include).Select(e => e.Tag).ToHashSet(StringComparer.Ordinal);
        var added = edits.Tags.Where(e => e.Include).Select(e => e.Tag).ToList();
        var addedSet = added.ToHashSet(StringComparer.Ordinal);

        return added.Select(t => new DerivedTag(t, 1.0, UserStage, ["Added by you"]))
            .Concat(auto.Where(t => !hidden.Contains(t.Tag) && !addedSet.Contains(t.Tag)))
            .ToList();
    }

    /// <summary>
    /// Why the mod needs a human look, or null. A mod leaves the list when the user marks it reviewed or
    /// corrects any of its categories.
    /// </summary>
    public static string? ReviewReason(IReadOnlyList<CategoryClaim> auto, UserModEdits edits)
    {
        if (edits.ReviewedAt is not null || edits.Categories.Count > 0)
            return null;

        var primary = auto.Where(c => c.IsPrimary).ToList();
        if (primary.Count == 0 || primary.All(c => c.CategoryKey == Taxonomy.Unclassified))
            return "No category found";

        var best = primary.Max(c => c.Confidence);
        return best < ReviewThreshold ? $"Low confidence ({best:0.00})" : null;
    }
}
