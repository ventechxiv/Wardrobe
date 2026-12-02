using System.Text.Json;
using Wardrobe.Contracts.Engine;

namespace Wardrobe.Core.Formats.Penumbra;

/// <summary>
/// Read-only view of a Penumbra mod's <c>meta.json</c>. Only FileVersion 4 (option groups inline)
/// is parsed for groups; older versions still yield top-level metadata.
/// Format observed from the user's library, not from Penumbra source.
/// </summary>
public sealed record PenumbraModMeta(
    int FileVersion,
    Guid? Identifier,
    string Name,
    string? Author,
    string? Description,
    string? Version,
    string? Website,
    string? Image,
    IReadOnlyList<string> Tags,
    IReadOnlyList<ModOptionGroup> Groups,
    int DefaultFileCount);

public static class PenumbraModMetaReader
{
    public const string FileName = "meta.json";

    private static readonly JsonDocumentOptions Options = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        MaxDepth = 64,
    };

    /// <summary>Reads <c>meta.json</c> from a mod folder without locking it for Penumbra.</summary>
    public static PenumbraModMeta? TryReadFromDirectory(string modDirectory)
    {
        var path = Path.Combine(modDirectory, FileName);
        if (!File.Exists(path))
            return null;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Parse(stream, Path.GetFileName(modDirectory));
    }

    /// <exception cref="JsonException">The file is not valid JSON.</exception>
    public static PenumbraModMeta Parse(Stream json, string fallbackName)
    {
        using var doc = JsonDocument.Parse(json, Options);
        return Parse(doc.RootElement, fallbackName);
    }

    public static PenumbraModMeta Parse(string json, string fallbackName)
    {
        using var doc = JsonDocument.Parse(json, Options);
        return Parse(doc.RootElement, fallbackName);
    }

    private static PenumbraModMeta Parse(JsonElement root, string fallbackName)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException("meta.json root is not an object.");

        var name = Str(root, "Name");
        return new PenumbraModMeta(
            FileVersion: root.TryGetProperty("FileVersion", out var fv) && fv.ValueKind == JsonValueKind.Number && fv.TryGetInt32(out var v) ? v : 0,
            Identifier: Guid.TryParse(Str(root, "Identifier"), out var id) ? id : null,
            Name: string.IsNullOrWhiteSpace(name) ? fallbackName : name,
            Author: Str(root, "Author"),
            Description: Str(root, "Description"),
            Version: Str(root, "Version"),
            Website: Str(root, "Website"),
            Image: Str(root, "Image"),
            Tags: StrArray(root, "ModTags"),
            Groups: ReadGroups(root),
            DefaultFileCount: root.TryGetProperty("DefaultData", out var dd) && dd.ValueKind == JsonValueKind.Object
                && dd.TryGetProperty("Files", out var files) && files.ValueKind == JsonValueKind.Object
                ? files.EnumerateObject().Count()
                : 0);
    }

    private static IReadOnlyList<ModOptionGroup> ReadGroups(JsonElement root)
    {
        if (!root.TryGetProperty("Groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
            return [];

        var result = new List<ModOptionGroup>();
        foreach (var g in groups.EnumerateArray())
        {
            if (g.ValueKind != JsonValueKind.Object)
                continue;
            var options = new List<string>();
            if (g.TryGetProperty("Options", out var opts) && opts.ValueKind == JsonValueKind.Array)
                foreach (var o in opts.EnumerateArray())
                    if (o.ValueKind == JsonValueKind.Object && Str(o, "Name") is { } optName)
                        options.Add(optName);

            result.Add(new ModOptionGroup(Str(g, "Name") ?? "(unnamed group)", ParseGroupType(Str(g, "Type")), options));
        }

        return result;
    }

    public static OptionGroupType ParseGroupType(string? type) => type switch
    {
        "Single" => OptionGroupType.Single,
        "Multi" => OptionGroupType.Multi,
        "Imc" => OptionGroupType.Imc,
        "Combining" => OptionGroupType.Combining,
        _ => OptionGroupType.Unknown,
    };

    private static string? Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static IReadOnlyList<string> StrArray(JsonElement e, string name)
        => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Array
            ? p.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
            : [];

    public static ModMetadata ToMetadata(this PenumbraModMeta meta, ModId id)
        => new(id, meta.Name, meta.Author, meta.Description, meta.Version, meta.Website, meta.Tags, meta.Identifier);
}
