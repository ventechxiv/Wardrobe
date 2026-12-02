using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;
using Wardrobe.Core.GameData;
using Wardrobe.Core.Resources;

namespace Wardrobe.Core.Classification;

public static class ModAnalyzer
{
    /// <summary>Upper bound on stored affected items per mod (a shared model can map to many items).</summary>
    public const int MaxAffectedItems = 200;

    /// <summary>
    /// Changes when the mod definition, the classification rules, or the game data changes,
    /// so a game patch or a rules update re-analyses everything once.
    /// </summary>
    public static string FingerprintFor(ModContents contents, GameDataIndex? gameData = null)
        => $"A{ResourceClassifier.Version}B{MetadataClassifier.Version}C{CompatibilityAnalyzer.Version}:G{gameData?.Version ?? "none"}:{contents.Fingerprint}";

    public static ModAnalysis Analyze(ModContents contents, GameDataIndex? gameData = null)
    {
        // Every path any option can touch: "all possible resources", not just the selected options.
        var resources = new Dictionary<string, GameResource>(StringComparer.Ordinal);
        foreach (var option in contents.Options)
            foreach (var r in option.Redirects)
            {
                var key = GamePathParser.Normalize(r.GamePath);
                if (key.Length > 0 && !resources.ContainsKey(key))
                    resources[key] = GamePathParser.Parse(key);
            }

        var manipulations = contents.Options
            .SelectMany(o => o.ManipulationCounts)
            .GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(kv => kv.Value), StringComparer.OrdinalIgnoreCase);

        // Resolve each resource once; reused for classification and the affected-items list.
        var resolved = new Dictionary<string, IReadOnlyList<AffectedItem>>(StringComparer.Ordinal);
        if (gameData is not null)
            foreach (var (path, r) in resources)
                if (gameData.Resolve(r) is { Count: > 0 } items)
                    resolved[path] = items;

        var claims = ResourceClassifier.Classify(resources.Values, manipulations,
            r => resolved.TryGetValue(r.Path, out var items) ? items : []);
        if (claims.Count == 0)
            claims = [new CategoryClaim(Taxonomy.Unclassified, 0, true, 0, ResourceClassifier.Stage, [ExplainEmpty(contents)])];

        // Stage B refines using author text; it only adds categories whose parent stage A found.
        var (textClaims, tags) = MetadataClassifier.Classify(contents, claims);
        if (textClaims.Count > 0)
            claims = [.. claims, .. textClaims];

        // Stage C: which race/gender models the files are for, and whether named body frameworks fit them.
        var compat = CompatibilityAnalyzer.Analyze(resources.Values, tags);
        tags = [.. compat.TextTags, .. compat.FileTags];

        var affected = resolved.Values
            .SelectMany(items => items)
            .DistinctBy(i => (i.Kind, i.Id))
            .OrderBy(i => i.Kind).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .Take(MaxAffectedItems)
            .ToList();

        return new ModAnalysis(contents.Mod, FingerprintFor(contents, gameData), contents, resources, claims, affected, tags);
    }

    private static string ExplainEmpty(ModContents c)
    {
        if (c.Warning is not null)
            return c.Warning;
        var manips = c.Options.SelectMany(o => o.ManipulationCounts)
            .GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => $"{g.Key}×{g.Sum(kv => kv.Value)}")
            .ToList();
        return manips.Count > 0
            ? $"Only metadata manipulations ({string.Join(", ", manips)}); no files to classify"
            : "Mod changes no game files";
    }
}
