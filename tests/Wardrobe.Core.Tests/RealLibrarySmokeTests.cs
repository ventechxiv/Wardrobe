using Wardrobe.Core.Formats.Penumbra;

namespace Wardrobe.Core.Tests;

/// <summary>
/// Opt-in: set WARDROBE_LIBRARY_PATH to a Penumbra mod directory (or a copy of one).
/// Files are opened read-only; nothing is written.
/// </summary>
public class RealLibrarySmokeTests
{
    [Fact]
    public void Every_meta_json_in_library_parses()
    {
        var root = Environment.GetEnvironmentVariable("WARDROBE_LIBRARY_PATH");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(root) || !Directory.Exists(root), "WARDROBE_LIBRARY_PATH not set.");

        var failures = new List<string>();
        var parsed = 0;
        foreach (var dir in Directory.EnumerateDirectories(root!))
        {
            try
            {
                if (PenumbraModMetaReader.TryReadFromDirectory(dir) is not null)
                    parsed++;
            }
            catch (Exception ex)
            {
                failures.Add($"{Path.GetFileName(dir)}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        TestContext.Current.SendDiagnosticMessage($"Parsed {parsed} meta.json files.");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        Assert.True(parsed > 0);
    }

    /// <summary>
    /// Classifies the whole library and writes a report to WARDROBE_REPORT_PATH (if set) for human review.
    /// Asserts only that nothing throws; quality is judged by reading the report.
    /// </summary>
    [Fact]
    public void Classifies_every_mod_in_library()
    {
        var root = Environment.GetEnvironmentVariable("WARDROBE_LIBRARY_PATH");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(root) || !Directory.Exists(root), "WARDROBE_LIBRARY_PATH not set.");

        var lines = new List<string>();
        var perCategory = new Dictionary<string, int>();
        var unclassified = 0;
        var count = 0;
        foreach (var dir in Directory.EnumerateDirectories(root!).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
        {
            var id = new Contracts.Engine.ModId(Path.GetFileName(dir));
            var contents = Formats.Penumbra.PenumbraContentsReader.TryReadFromDirectory(dir, id);
            if (contents is null)
                continue;
            count++;
            var a = Classification.ModAnalyzer.Analyze(contents);
            var primary = a.Claims.Where(c => c.IsPrimary).ToList();
            foreach (var c in primary)
                perCategory[c.CategoryKey] = perCategory.GetValueOrDefault(c.CategoryKey) + 1;
            if (primary.Any(c => c.CategoryKey == Classification.Taxonomy.Unclassified))
                unclassified++;
            lines.Add($"{id.Directory}\t{string.Join(", ", primary.Select(c => $"{c.CategoryKey}({c.Confidence:0.00},{c.FileCount})"))}"
                      + $"\t| secondary: {string.Join(", ", a.Claims.Where(c => !c.IsPrimary).Select(c => c.CategoryKey))}"
                      + $"\t| {a.Claims[0].Evidence.FirstOrDefault()}");
        }

        var summary = perCategory.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Value,5}  {kv.Key}").ToList();
        if (Environment.GetEnvironmentVariable("WARDROBE_REPORT_PATH") is { Length: > 0 } report)
            File.WriteAllLines(report, [$"mods: {count}, unclassified: {unclassified}", .. summary, "", .. lines]);
        Assert.True(count > 0);
    }
}
