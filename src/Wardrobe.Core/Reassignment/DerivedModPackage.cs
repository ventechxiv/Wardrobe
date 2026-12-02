using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Wardrobe.Core.Reassignment;

/// <summary>Name, author and description of a derived mod.</summary>
public sealed record DerivedModInfo(string Name, string Author, string Description, string Version, string? Website, IReadOnlyList<string> Tags);

/// <summary>
/// Item reassignment step 4: a plan written as a Penumbra mod package (.pmp) — a zip with a FileVersion 4 <c>meta.json</c>
/// (metadata, <c>DefaultData</c> with Files / FileSwaps / Manipulations, no option groups) and the files. Layout checked on a real
/// downloaded .pmp and the user's library (FileVersion 4, inline DefaultData and Groups), 2026-12-01.
/// The package holds copies of the source mod's files it uses (they belong to the mod's author); game files are referenced by
/// file swaps, never copied.
/// </summary>
public static class DerivedModPackage
{
    /// <summary>Folder inside the package for files Wardrobe changed (models and materials with retargeted names).</summary>
    public const string EditedFolder = "wardrobe";

    public sealed record Result(string Path, long Bytes, int Files);

    /// <summary>Bytes the package's files will take (before compression): used mod files plus edited files.</summary>
    public static long EstimateBytes(ReassignmentPlan plan, string modFolder)
    {
        long total = 0;
        foreach (var f in plan.Files.Where(f => f.Source == PlannedSource.ModFile).Select(f => f.From).Distinct(StringComparer.OrdinalIgnoreCase))
            if (ReassignmentPackage.ModFilePath(modFolder, f) is { } full && File.Exists(full))
                total += new FileInfo(full).Length;
        return total + plan.Files.Sum(f => (long)(f.Data?.Length ?? 0));
    }

    public static Result Write(ReassignmentPlan plan, string modFolder, DerivedModInfo info, string outputPath)
    {
        if (!plan.CanApply)
            throw new InvalidOperationException(plan.Blockers.FirstOrDefault() ?? "Nothing to write.");

        var files = new SortedDictionary<string, string>(StringComparer.Ordinal); // game path → path inside the package
        var swaps = new SortedDictionary<string, string>(StringComparer.Ordinal); // game path → game path
        var entries = new Dictionary<string, Func<Stream>>(StringComparer.OrdinalIgnoreCase); // package path → content
        var n = 0;
        foreach (var f in plan.Files)
        {
            switch (f.Source)
            {
                case PlannedSource.GameFile:
                    swaps[f.GamePath] = f.From;
                    break;
                case PlannedSource.ModFile:
                {
                    var full = ReassignmentPackage.ModFilePath(modFolder, f.From) ?? throw new InvalidOperationException($"'{f.From}' is outside the mod folder.");
                    if (!File.Exists(full))
                        throw new FileNotFoundException($"The mod's file {f.From} is missing.", full);
                    var inside = Normalize(f.From);
                    if (inside.StartsWith(EditedFolder + "/", StringComparison.OrdinalIgnoreCase))
                        inside = "mod/" + inside; // never collide with Wardrobe's own folder
                    entries.TryAdd(inside, () => new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                    files[f.GamePath] = inside;
                    break;
                }

                default:
                {
                    var data = f.Data ?? throw new InvalidOperationException($"No data for edited file {f.GamePath}.");
                    var inside = $"{EditedFolder}/{n++:0000}_{Path.GetFileName(f.GamePath)}";
                    entries[inside] = () => new MemoryStream(data, false);
                    files[f.GamePath] = inside;
                    break;
                }
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        var temp = outputPath + ".partial";
        long bytes = 0;
        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            using (var meta = zip.CreateEntry("meta.json", CompressionLevel.Optimal).Open())
                meta.Write(MetaJson(info, files, swaps, plan.Meta.Select(m => m.Json)));
            foreach (var (inside, open) in entries)
            {
                using var source = open();
                using var target = zip.CreateEntry(inside, CompressionLevel.Optimal).Open();
                source.CopyTo(target);
                bytes += source.Length;
            }
        }

        File.Move(temp, outputPath, overwrite: true);
        return new Result(outputPath, bytes, entries.Count);
    }

    /// <summary>The package's meta.json (FileVersion 4). Paths inside the package are written with backslashes, as Penumbra does.</summary>
    public static byte[] MetaJson(DerivedModInfo info, IReadOnlyDictionary<string, string> files, IReadOnlyDictionary<string, string> swaps, IEnumerable<string> manipulations)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteNumber("FileVersion", 4);
            w.WriteString("Name", info.Name);
            w.WriteString("Author", info.Author);
            w.WriteString("Description", info.Description);
            w.WriteString("Version", info.Version);
            w.WriteString("Website", info.Website ?? string.Empty);
            w.WriteStartArray("ModTags");
            foreach (var t in info.Tags)
                w.WriteStringValue(t);
            w.WriteEndArray();
            w.WriteStartObject("DefaultData");
            w.WriteStartObject("Files");
            foreach (var (game, inside) in files)
                w.WriteString(game, inside.Replace('/', '\\'));
            w.WriteEndObject();
            w.WriteStartObject("FileSwaps");
            foreach (var (game, other) in swaps)
                w.WriteString(game, other);
            w.WriteEndObject();
            w.WriteStartArray("Manipulations");
            foreach (var m in manipulations)
            {
                using var doc = JsonDocument.Parse(m);
                doc.RootElement.WriteTo(w);
            }

            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteStartArray("Groups");
            w.WriteEndArray();
            w.WriteEndObject();
        }

        return ms.ToArray();
    }

    /// <summary>A file name made from a mod name: invalid characters replaced, trimmed, shortened.</summary>
    public static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var s = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
        if (s.Length > 100)
            s = s[..100].TrimEnd(' ', '.');
        return s.Length == 0 ? "Wardrobe item change" : s;
    }

    private static string Normalize(string relative) => relative.Replace('\\', '/').TrimStart('/');
}
