using LiteDB;
using Wardrobe.Contracts.Engine;

namespace Wardrobe.Core.Formats.Penumbra;

/// <summary>
/// Reads Penumbra's local mod data (notes, local tags, favourite, import date) from <c>mod_data.db</c>,
/// a LiteDB 5 file (verified 2026-12-01 on Penumbra 1.7.2.1: collection "LocalModData", <c>_id</c> = mod folder name,
/// ImportDate as Unix milliseconds). Penumbra keeps the file open, so this never opens it directly:
/// the file (and its LiteDB log, if any) is copied with shared read access to a temporary folder,
/// opened read-only, and the copy is deleted.
/// </summary>
public static class PenumbraLocalDataReader
{
    public const string FileName = "mod_data.db";
    private const string Collection = "LocalModData";

    /// <summary>Reads every entry, including mods no longer installed. Throws on unreadable files.</summary>
    public static IReadOnlyList<ModLocalData> ReadCopy(string modDataPath, string tempRoot)
    {
        var dir = Directory.CreateDirectory(Path.Combine(tempRoot, "penumbra-mod-data-" + Guid.NewGuid().ToString("N")));
        try
        {
            var copy = Path.Combine(dir.FullName, "copy.db");
            CopyShared(modDataPath, copy);
            var log = LogPath(modDataPath);
            if (File.Exists(log))
                CopyShared(log, LogPath(copy));
            return ReadFile(copy);
        }
        finally
        {
            try { dir.Delete(recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Reads a file Wardrobe owns (a copy, or a test fixture). Never call this on Penumbra's live file.</summary>
    public static IReadOnlyList<ModLocalData> ReadFile(string path)
    {
        using var db = new LiteDatabase(new ConnectionString { Filename = path, ReadOnly = true, Connection = ConnectionType.Direct });
        if (!db.CollectionExists(Collection))
            return [];
        return db.GetCollection(Collection).FindAll().Select(Parse).OfType<ModLocalData>().ToList();
    }

    public static ModLocalData? Parse(BsonDocument d)
    {
        if (!d.TryGetValue("_id", out var id) || !id.IsString || string.IsNullOrWhiteSpace(id.AsString))
            return null;

        var note = d.TryGetValue("Note", out var n) && n.IsString && n.AsString.Length > 0 ? n.AsString : null;
        var tags = d.TryGetValue("LocalTags", out var t) && t.IsArray
            ? t.AsArray.Where(v => v.IsString && v.AsString.Trim().Length > 0).Select(v => v.AsString.Trim()).ToList()
            : [];
        var favorite = d.TryGetValue("Favorite", out var f) && f.IsBoolean && f.AsBoolean;
        DateTimeOffset? imported = d.TryGetValue("ImportDate", out var i) && (i.IsInt64 || i.IsInt32) && i.AsInt64 > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(i.AsInt64)
            : null;

        return new ModLocalData(new ModId(id.AsString), note, tags, favorite, imported);
    }

    private static string LogPath(string db)
        => Path.Combine(Path.GetDirectoryName(db) ?? string.Empty, Path.GetFileNameWithoutExtension(db) + "-log" + Path.GetExtension(db));

    private static void CopyShared(string from, string to)
    {
        using var src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var dst = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        src.CopyTo(dst);
    }
}
