using System.Text.Json;
using Wardrobe.Contracts.Engine;

namespace Wardrobe.Core.Formats.Penumbra;

/// <summary>
/// Reads collection inheritance from Penumbra's <c>collections/&lt;guid&gt;.json</c>, which IPC does not expose.
/// Strictly read-only, opened with sharing so Penumbra is never blocked.
/// Observed shape: <c>{ "Version", "Id", "Name", "Settings": {...}, "Inheritance": [guid, ...] }</c>.
/// </summary>
public static class PenumbraCollectionFile
{
    public static CollectionInheritance? TryReadInheritance(string collectionsDirectory, CollectionId collection)
    {
        var path = Path.Combine(collectionsDirectory, collection.Value.ToString("D") + ".json");
        if (!File.Exists(path))
            return null;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return ParseInheritance(stream, collection);
    }

    public static CollectionInheritance ParseInheritance(Stream json, CollectionId collection)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var parents = new List<CollectionId>();
        if (doc.RootElement.ValueKind == JsonValueKind.Object
            && doc.RootElement.TryGetProperty("Inheritance", out var inh)
            && inh.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in inh.EnumerateArray())
                if (p.ValueKind == JsonValueKind.String && Guid.TryParse(p.GetString(), out var g))
                    parents.Add(new CollectionId(g));
        }

        return new CollectionInheritance(collection, parents);
    }
}
