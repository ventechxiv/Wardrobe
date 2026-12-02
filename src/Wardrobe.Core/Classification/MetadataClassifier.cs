using System.Text.RegularExpressions;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;

namespace Wardrobe.Core.Classification;

/// <summary>
/// Stage B: refines categories and derives tags from author-provided text — mod name, folder name, creator tags,
/// option and group names, and (for tags only) the description.
/// It never removes or contradicts stage A: category rules only fire when the game files already
/// support the parent category.
/// </summary>
public static class MetadataClassifier
{
    /// <summary>Bump when <see cref="MetadataDictionary"/> or these rules change.</summary>
    public const int Version = 1;

    public const string Stage = "B:metadata";

    private enum Source { Name, Folder, CreatorTags, Options, Description }

    private static double Weight(Source s) => s switch
    {
        Source.Name or Source.CreatorTags => 0.85,
        Source.Folder => 0.8,
        Source.Options => 0.7,
        _ => 0.5,
    };

    private static readonly IReadOnlyList<(MetadataDictionary.CategoryRule Rule, Regex Pattern)> CategoryRules =
        MetadataDictionary.Categories.Select(r => (r, Compile(r.Terms))).ToList();

    private static readonly IReadOnlyList<(MetadataDictionary.TagRule Rule, Regex Pattern)> TagRules =
        MetadataDictionary.Tags.Select(r => (r, Compile(r.Terms))).ToList();

    public static (IReadOnlyList<CategoryClaim> Claims, IReadOnlyList<DerivedTag> Tags) Classify(ModContents contents, IReadOnlyList<CategoryClaim> stageA)
    {
        var texts = Texts(contents).ToList();
        var supported = stageA
            .Where(c => c.IsPrimary)
            .SelectMany(c => Taxonomy.SelfAndAncestors(c.CategoryKey))
            .ToHashSet();

        var claims = new List<CategoryClaim>();
        foreach (var (rule, pattern) in CategoryRules)
        {
            if (!rule.RequiresAny.Any(supported.Contains) || supported.Contains(rule.Key))
                continue; // files don't support it, or stage A already has it
            var hits = Match(pattern, texts.Where(t => t.Source != Source.Description));
            if (hits.Count == 0)
                continue;
            claims.Add(new CategoryClaim(rule.Key, hits.Max(h => Weight(h.Source)), true, 0, Stage, hits.Select(Describe).Take(3).ToList()));
        }

        var tags = new List<DerivedTag>();
        foreach (var (rule, pattern) in TagRules)
        {
            var hits = Match(pattern, texts.Where(t => rule.AllowDescription || t.Source != Source.Description));
            if (hits.Count > 0)
                tags.Add(new DerivedTag(rule.Tag, hits.Max(h => Weight(h.Source)), Stage, hits.Select(Describe).Take(3).ToList()));
        }

        return (claims, tags);
    }

    private sealed record Text(Source Source, string Value);

    private sealed record Hit(Source Source, string Matched, string Context);

    private static IEnumerable<Text> Texts(ModContents c)
    {
        if (c.Text?.Name is { Length: > 0 } name)
            yield return new Text(Source.Name, name);
        yield return new Text(Source.Folder, c.Mod.Directory);
        foreach (var tag in c.Text?.Tags ?? [])
            yield return new Text(Source.CreatorTags, tag);
        foreach (var group in c.Options.Where(o => o.Group is not null).GroupBy(o => o.Group!))
        {
            yield return new Text(Source.Options, group.Key);
            foreach (var o in group)
                if (o.Option is { Length: > 0 } option)
                    yield return new Text(Source.Options, option);
        }

        if (c.Text?.Description is { Length: > 0 } description)
            yield return new Text(Source.Description, description);
    }

    /// <summary>
    /// Words that, just before a match, mean the thing is absent or merely accommodated:
    /// "No belts", "Without cape", "Less clipping with horns", "Hide skirt", "Compatible with heels".
    /// </summary>
    private static readonly Regex Negation = new(
        @"(?:^|[^\p{L}\p{N}])(?:no|non|without|w/o|remove[sd]?|removal|hide[sd]?|hidden|less|clipping|compatible|compat|fix|fixe[sd]|except)[^\p{L}\p{N}]+(?:[\p{L}\p{N}]+[^\p{L}\p{N}]+){0,2}$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static bool IsNegated(string text, int index)
        => Negation.IsMatch(text.AsSpan(Math.Max(0, index - 40), Math.Min(index, 40)).ToString());

    private static List<Hit> Match(Regex pattern, IEnumerable<Text> texts)
    {
        var hits = new List<Hit>();
        foreach (var t in texts)
        {
            var normalized = t.Value.Replace('_', ' ');
            foreach (Match m in pattern.Matches(normalized))
            {
                if (IsNegated(normalized, m.Index))
                    continue;
                hits.Add(new Hit(t.Source, m.Value, Snippet(normalized, m.Index, m.Length)));
                break;
            }
        }

        return hits;
    }

    private static string Describe(Hit h) => $"{Label(h.Source)} \"{h.Context}\" mentions \"{h.Matched.Trim()}\"";

    private static string Label(Source s) => s switch
    {
        Source.Name => "Mod name",
        Source.Folder => "Folder name",
        Source.CreatorTags => "Creator tag",
        Source.Options => "Option",
        _ => "Description",
    };

    private static string Snippet(string text, int index, int length)
    {
        const int pad = 30;
        var start = Math.Max(0, index - pad);
        var end = Math.Min(text.Length, index + length + pad);
        var s = text[start..end].ReplaceLineEndings(" ");
        return (start > 0 ? "…" : "") + s + (end < text.Length ? "…" : "");
    }

    /// <summary>
    /// Whole-word alternation: "crop top" matches "Crop Top", "crop-top", "crop_tops"; never "cropping" or "petticoat".
    /// </summary>
    internal static Regex Compile(IEnumerable<string> terms)
    {
        var parts = terms
            .OrderByDescending(t => t.Length)
            .Select(t =>
            {
                var words = t.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape);
                var body = string.Join(@"[\s\-]*", words);
                return char.IsLetter(t[^1]) ? body + "(?:s|es)?" : body;
            });
        return new Regex($@"(?<![\p{{L}}\p{{N}}])(?:{string.Join('|', parts)})(?![\p{{L}}\p{{N}}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    }
}
