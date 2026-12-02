using System.Text.Json;

namespace Wardrobe.Core.Formats.Penumbra;

/// <summary>
/// Finds a mod's own pictures inside its folder, best first: the <c>Image</c> named in meta.json (e.g.
/// <c>images\_MetaImage.png</c>, 20 of the user's mods), option images from meta.json groups, then images in the
/// folder root, preferring names like cover/preview (e.g. Heliosphere's <c>cover.jpg</c>, 22 of the user's mods).
/// Read-only; every returned path is an existing file inside the mod folder. Pictures never leave the machine.
/// </summary>
public static class PenumbraModImages
{
    public static readonly IReadOnlySet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp" };

    private static readonly string[] PreferredNames = ["cover", "preview", "thumbnail", "thumb", "main", "image"];

    public const int MaxImages = 12;

    public static IReadOnlyList<string> Find(string modDirectory)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modDirectory));
        var found = new List<string>();

        void Add(string? relative)
        {
            if (string.IsNullOrWhiteSpace(relative) || found.Count >= MaxImages)
                return;
            string full;
            try
            {
                full = Path.GetFullPath(Path.Combine(root, relative.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar)));
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return;
            }

            // Must stay inside the mod folder (meta.json is untrusted input) and be an image that exists.
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || !ImageExtensions.Contains(Path.GetExtension(full))
                || !File.Exists(full)
                || found.Contains(full, StringComparer.OrdinalIgnoreCase))
                return;
            found.Add(full);
        }

        foreach (var image in MetaImages(Path.Combine(root, "meta.json")))
            Add(image);

        try
        {
            var rootImages = Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly)
                .Where(f => ImageExtensions.Contains(Path.GetExtension(f)))
                .OrderBy(f => Array.FindIndex(PreferredNames, n => Path.GetFileNameWithoutExtension(f).Equals(n, StringComparison.OrdinalIgnoreCase)) is var i and >= 0 ? i : PreferredNames.Length)
                .ThenBy(f => f, StringComparer.OrdinalIgnoreCase);
            foreach (var f in rootImages)
                Add(Path.GetFileName(f));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return found;
    }

    /// <summary>Image paths named in meta.json: the mod image first, then option images (FileVersion 4 inline groups).</summary>
    private static IEnumerable<string> MetaImages(string metaPath)
    {
        var list = new List<string>();
        try
        {
            if (!File.Exists(metaPath))
                return list;
            using var stream = new FileStream(metaPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var rootEl = doc.RootElement;
            if (rootEl.ValueKind != JsonValueKind.Object)
                return list;
            if (rootEl.TryGetProperty("Image", out var img) && img.ValueKind == JsonValueKind.String)
                list.Add(img.GetString()!);
            if (rootEl.TryGetProperty("Groups", out var groups) && groups.ValueKind == JsonValueKind.Array)
                foreach (var g in groups.EnumerateArray())
                {
                    if (g.ValueKind == JsonValueKind.Object && g.TryGetProperty("Image", out var gi) && gi.ValueKind == JsonValueKind.String)
                        list.Add(gi.GetString()!);
                    if (g.ValueKind == JsonValueKind.Object && g.TryGetProperty("Options", out var opts) && opts.ValueKind == JsonValueKind.Array)
                        foreach (var o in opts.EnumerateArray())
                            if (o.ValueKind == JsonValueKind.Object && o.TryGetProperty("Image", out var oi) && oi.ValueKind == JsonValueKind.String)
                                list.Add(oi.GetString()!);
                }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
        }

        return list;
    }
}
