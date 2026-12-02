using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Wardrobe.Contracts.Imports;

namespace Wardrobe.Core.Imports;

/// <summary>
/// Read-only inspection of a downloaded file: what it is, its declared name/author/version, nested packages,
/// and whether it passes the safety limits. Never extracts anything to disk.
/// </summary>
public static class PackageInspector
{
    public static readonly IReadOnlySet<string> PackageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".pmp", ".pcp", ".ttmp", ".ttmp2" };

    /// <summary>Extensions worth looking at in a watched folder.</summary>
    public static readonly IReadOnlySet<string> CandidateExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".pmp", ".pcp", ".ttmp", ".ttmp2", ".zip", ".7z", ".rar" };

    /// <summary>Browser/download-manager partial files: never touched.</summary>
    public static readonly IReadOnlySet<string> PartialExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".crdownload", ".part", ".partial", ".tmp", ".download", ".opdownload", ".!ut", ".aria2" };

    public sealed record Limits(int MaxEntries = 20_000, long MaxTotalUncompressed = 8L << 30, double MaxRatio = 200, long RatioCheckMinSize = 1 << 20, int MaxMetadataBytes = 4 << 20);

    public static readonly Limits Default = new();

    public static bool IsCandidate(string path)
        => CandidateExtensions.Contains(Path.GetExtension(path)) && !PartialExtensions.Contains(Path.GetExtension(path));

    public static InspectionResult Inspect(string path, Limits? limits = null)
    {
        limits ??= Default;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return Inspect(stream, limits);
        }
        catch (IOException e)
        {
            return Rejected($"Could not read the file: {e.Message}");
        }
        catch (UnauthorizedAccessException e)
        {
            return Rejected($"Could not read the file: {e.Message}");
        }
    }

    public static InspectionResult Inspect(Stream stream, Limits limits)
    {
        Span<byte> magic = stackalloc byte[6];
        var read = stream.ReadAtLeast(magic, magic.Length, throwOnEndOfStream: false);
        stream.Position = 0;

        if (IsSevenZipOrRar(magic[..read]))
            return InspectOther(stream, limits);
        if (read < 4 || !magic[..4].SequenceEqual(new byte[] { 0x50, 0x4B, 0x03, 0x04 }))
            return new InspectionResult(PackageKind.NotAMod, null, [], "Not a zip-based mod package.");

        try
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            return InspectZip(zip, limits);
        }
        catch (InvalidDataException e)
        {
            return Rejected($"Damaged or incomplete archive: {e.Message}");
        }
    }

    /// <summary>An archive entry's path as Wardrobe shows and finds it: forward slashes, no leading "./".</summary>
    public static string EntryPath(string key)
    {
        var p = key.Replace('\\', '/');
        while (p.StartsWith("./", StringComparison.Ordinal))
            p = p[2..];
        return p;
    }

    /// <summary>7z ("7z\xBC\xAF\x27\x1C") or RAR ("Rar!") signature.</summary>
    public static bool IsSevenZipOrRar(ReadOnlySpan<byte> magic)
        => (magic.Length >= 6 && magic[..6].SequenceEqual(new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C }))
           || (magic.Length >= 4 && magic[..4].SequenceEqual("Rar!"u8));

    /// <summary>
    /// 7z / RAR (read with SharpCompress, MIT): the same limits as zips; they can only be containers of mod packages
    /// (a .pmp is a zip). Password-protected and incomplete multi-part archives are refused.
    /// </summary>
    private static InspectionResult InspectOther(Stream stream, Limits limits)
    {
        try
        {
            using var archive = SharpCompress.Archives.ArchiveFactory.OpenArchive(stream, new SharpCompress.Readers.ReaderOptions { LeaveStreamOpen = true });
            if (!archive.IsComplete)
                return Rejected("This is one part of a multi-part archive; Wardrobe needs the whole archive in one file.");
            var entries = archive.Entries.Where(e => !e.IsDirectory).ToList();
            if (entries.Any(e => e.IsEncrypted))
                return Rejected("The archive is password-protected.");
            if (entries.Count > limits.MaxEntries)
                return Rejected($"Too many files in the archive ({entries.Count} > {limits.MaxEntries}).");
            long total = 0;
            foreach (var e in entries)
            {
                if (!IsSafeEntryName(e.Key ?? string.Empty))
                    return Rejected($"Unsafe path inside the archive: \"{e.Key}\".");
                total += e.Size;
                if (e.Size < 0 || total > limits.MaxTotalUncompressed)
                    return Rejected($"Archive would unpack to more than {limits.MaxTotalUncompressed >> 30} GB.");
            }

            var nested = entries
                .Where(e => e.Size > 0 && PackageExtensions.Contains(Path.GetExtension(e.Key ?? string.Empty)))
                .Select(e => new NestedPackage(EntryPath(e.Key!), e.Size))
                .OrderBy(n => n.EntryPath, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return nested.Count > 0
                ? new InspectionResult(PackageKind.Container, null, nested, null)
                : new InspectionResult(PackageKind.NotAMod, null, [], "Archive contains no mod package (.pmp, .pcp, .ttmp, .ttmp2).");
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or IOException or NotSupportedException or ArgumentException
                                       or SharpCompress.Common.SharpCompressException)
        {
            return Rejected($"Damaged, incomplete or unsupported archive: {e.Message}");
        }
    }

    private static InspectionResult InspectZip(ZipArchive zip, Limits limits)
    {
        var entries = zip.Entries;
        if (entries.Count > limits.MaxEntries)
            return Rejected($"Too many files in the archive ({entries.Count} > {limits.MaxEntries}).");

        long total = 0;
        foreach (var e in entries)
        {
            if (!IsSafeEntryName(e.FullName))
                return Rejected($"Unsafe path inside the archive: \"{e.FullName}\".");
            total += e.Length;
            if (total > limits.MaxTotalUncompressed)
                return Rejected($"Archive would unpack to more than {limits.MaxTotalUncompressed >> 30} GB.");
            if (e.Length >= limits.RatioCheckMinSize && e.CompressedLength > 0 && (double)e.Length / e.CompressedLength > limits.MaxRatio)
                return Rejected($"Suspicious compression ratio for \"{e.FullName}\" ({e.Length / e.CompressedLength}:1).");
        }

        ZipArchiveEntry? Root(string name)
            => entries.FirstOrDefault(e => string.Equals(e.FullName.Replace('\\', '/'), name, StringComparison.OrdinalIgnoreCase));

        // FileVersion 4 packages keep groups and default data inside meta.json (no default_mod.json / group_*.json),
        // e.g. "Fireworks - by Solona.pmp"; so a root meta.json that names the mod is enough.
        if (Root("meta.json") is { } meta && ReadInfo(meta, limits, "Name", "Author", "Version") is { } penumbraInfo
            && (penumbraInfo.Name is not null || Root("default_mod.json") is not null || entries.Any(e => IsRootGroupFile(e.FullName))))
            return new InspectionResult(PackageKind.PenumbraPackage, penumbraInfo, [], null);

        if (Root("TTMPL.mpl") is { } mpl)
            return new InspectionResult(PackageKind.TexToolsPackage, ReadInfo(mpl, limits, "Name", "Author", "Version"), [], null);

        var nested = entries
            .Where(e => e.Length > 0 && PackageExtensions.Contains(Path.GetExtension(e.FullName)))
            .Select(e => new NestedPackage(e.FullName.Replace('\\', '/'), e.Length))
            .OrderBy(n => n.EntryPath, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return nested.Count > 0
            ? new InspectionResult(PackageKind.Container, null, nested, null)
            : new InspectionResult(PackageKind.NotAMod, null, [], "Archive contains no mod package (.pmp, .pcp, .ttmp, .ttmp2).");
    }

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Rejects zip-slip style names (see docs/SECURITY.md): parent references, rooted paths, drive letters,
    /// alternate data streams (any ':'), and reserved Windows device names.
    /// </summary>
    public static bool IsSafeEntryName(string name)
    {
        var n = name.Replace('\\', '/');
        if (n.Length == 0 || n.StartsWith('/') || n.Contains(':'))
            return false;
        return n.Split('/').All(part => part != ".." && !ReservedNames.Contains(Path.GetFileNameWithoutExtension(part).TrimEnd(' ', '.')));
    }

    private static bool IsRootGroupFile(string name)
    {
        var n = name.Replace('\\', '/');
        return !n.Contains('/') && n.StartsWith("group_", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Reads name/author/version from a JSON metadata entry. TTMPL.mpl of old .ttmp packs is one JSON object per line,
    /// so a failed whole-file parse falls back to the first line.
    /// </summary>
    private static PackageInfo? ReadInfo(ZipArchiveEntry entry, Limits limits, string nameKey, string authorKey, string versionKey)
    {
        if (entry.Length > limits.MaxMetadataBytes)
            return null;
        string text;
        using (var s = entry.Open())
        using (var r = new StreamReader(s))
            text = r.ReadToEnd();

        foreach (var candidate in new[] { text, text.Split('\n', 2)[0] })
        {
            try
            {
                using var doc = JsonDocument.Parse(candidate, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    continue;
                string? Get(string key) => doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s.Trim() : null;
                return new PackageInfo(Get(nameKey), Get(authorKey), Get(versionKey));
            }
            catch (JsonException)
            {
            }
        }

        return null;
    }

    public static string Sha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static InspectionResult Rejected(string problem) => new(PackageKind.Rejected, null, [], problem);
}
