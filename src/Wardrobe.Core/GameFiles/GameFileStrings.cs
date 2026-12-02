using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace Wardrobe.Core.GameFiles;

/// <summary>A null-terminated string inside a file's string block: absolute byte position and text.</summary>
public sealed record FileString(int Position, string Text);

/// <summary>One edit made to a file: where, before and after (same length).</summary>
public sealed record StringEdit(int Position, string Before, string After);

/// <summary>
/// Reads and edits the string block of a model file (.mdl, versions 0x01000005/6). Layout (checked against Lumina's MdlFile on
/// game models, 2026-12-01): 0x44-byte file header (u16 vertex declaration count at 0x0C), declarations of 136 bytes each, then
/// u32 string count, u32 string block size and the block itself: null-terminated attribute, bone, material and shape names.
/// Edits are same-length only, inside the block, so no offset anywhere in the file changes.
/// </summary>
public static partial class MdlStrings
{
    private const int HeaderSize = 0x44;
    private const int DeclarationSize = 136;

    public static (int BlockStart, int BlockSize, IReadOnlyList<FileString> Strings) Read(byte[] mdl)
    {
        if (mdl.Length < HeaderSize + 8)
            throw new InvalidDataException("Not a model file (too small).");
        var version = BinaryPrimitives.ReadUInt32LittleEndian(mdl);
        if (version is not (0x01000005 or 0x01000006))
            throw new InvalidDataException($"Unsupported model file version 0x{version:X8}.");
        var declarations = BinaryPrimitives.ReadUInt16LittleEndian(mdl.AsSpan(0x0C));
        var countAt = HeaderSize + declarations * DeclarationSize;
        if (countAt + 8 > mdl.Length)
            throw new InvalidDataException("Model file is truncated before its string block.");
        var count = (int)BinaryPrimitives.ReadUInt32LittleEndian(mdl.AsSpan(countAt));
        var size = (int)BinaryPrimitives.ReadUInt32LittleEndian(mdl.AsSpan(countAt + 4));
        var start = countAt + 8;
        if (size < 0 || start + size > mdl.Length)
            throw new InvalidDataException("Model file string block runs past the end of the file.");
        var strings = Split(mdl, start, size);
        if (strings.Count < count)
            throw new InvalidDataException($"Model file string block has {strings.Count} strings, header says {count}.");
        return (start, size, strings.Take(count).ToList());
    }

    /// <summary>Material names in the model (e.g. "/mt_c0201e0797_top_a.mtrl").</summary>
    public static IReadOnlyList<FileString> Materials(byte[] mdl)
        => Read(mdl).Strings.Where(s => s.Text.EndsWith(".mtrl", StringComparison.Ordinal)).ToList();

    /// <summary>
    /// Copy of the model with the gear set id in its equipment/accessory material names changed (e.g. e0797 → e0120).
    /// Only the set id is replaced, never the race code: a model often uses another race's materials. Skin and other names untouched.
    /// </summary>
    public static (byte[] Data, IReadOnlyList<StringEdit> Edits) RetargetMaterials(byte[] mdl, char kind, int fromSet, int toSet)
    {
        var copy = (byte[])mdl.Clone();
        var edits = new List<StringEdit>();
        foreach (var s in Materials(mdl))
        {
            var after = GearMaterialName().Replace(s.Text, m => m.Groups["kind"].Value[0] == kind && int.Parse(m.Groups["set"].Value) == fromSet
                ? $"{m.Groups["pre"].Value}{kind}{toSet:0000}{m.Groups["post"].Value}"
                : m.Value);
            if (after != s.Text)
            {
                StringBlock.Write(copy, s, after);
                edits.Add(new StringEdit(s.Position, s.Text, after));
            }
        }

        return (copy, edits);
    }

    internal static List<FileString> Split(byte[] data, int start, int size)
    {
        var list = new List<FileString>();
        var pos = start;
        while (pos < start + size)
        {
            var end = Array.IndexOf(data, (byte)0, pos, start + size - pos);
            if (end < 0)
                end = start + size;
            list.Add(new FileString(pos, Encoding.ASCII.GetString(data, pos, end - pos)));
            pos = end + 1;
        }

        return list;
    }

    // "/mt_c0201e0797_top_a.mtrl": race code then kind + 4-digit set, followed by "_".
    [GeneratedRegex(@"(?<pre>mt_c\d{4})(?<kind>[ea])(?<set>\d{4})(?<post>_)")]
    private static partial Regex GearMaterialName();
}

/// <summary>
/// Reads and edits a material file (.mtrl, version 0x01030000). Layout (checked against Lumina's MtrlFile on game materials,
/// 2026-12-01): 16-byte header (u32 version, u16 file size, u16 data set size, u16 string table size, u16 shader package name
/// offset, u8 texture/uv set/color set counts, u8 additional data size), then 4-byte entries for textures (u16 string offset,
/// u16 flags), uv sets and color sets, then the string table. Edits are same-length only, inside texture path strings.
/// </summary>
public static partial class MtrlStrings
{
    private const int HeaderSize = 16;

    public static IReadOnlyList<FileString> Textures(byte[] mtrl)
    {
        if (mtrl.Length < HeaderSize)
            throw new InvalidDataException("Not a material file (too small).");
        var version = BinaryPrimitives.ReadUInt32LittleEndian(mtrl);
        if (version != 0x01030000)
            throw new InvalidDataException($"Unsupported material file version 0x{version:X8}.");
        var tableSize = BinaryPrimitives.ReadUInt16LittleEndian(mtrl.AsSpan(8));
        int textures = mtrl[12], uvSets = mtrl[13], colorSets = mtrl[14];
        var tableStart = HeaderSize + (textures + uvSets + colorSets) * 4;
        if (tableStart + tableSize > mtrl.Length)
            throw new InvalidDataException("Material file string table runs past the end of the file.");

        var list = new List<FileString>();
        for (var i = 0; i < textures; i++)
        {
            var offset = BinaryPrimitives.ReadUInt16LittleEndian(mtrl.AsSpan(HeaderSize + i * 4));
            var pos = tableStart + offset;
            if (offset >= tableSize)
                throw new InvalidDataException($"Material texture {i} points outside the string table.");
            var end = Array.IndexOf(mtrl, (byte)0, pos, tableStart + tableSize - pos);
            if (end < 0)
                throw new InvalidDataException($"Material texture {i} has no terminator.");
            list.Add(new FileString(pos, Encoding.ASCII.GetString(mtrl, pos, end - pos)));
        }

        return list;
    }

    /// <summary>
    /// Copy of the material with the gear set id in texture paths of that set changed, in the folder and the file name
    /// (chara/equipment/e0797/texture/v01_c0201e0797_top_n.tex → …/e0120/…/v01_c0201e0120_top_n.tex). Paths of other sets, skin
    /// and custom paths are left alone. <paramref name="include"/> narrows it further (e.g. only textures a mod provides).
    /// </summary>
    public static (byte[] Data, IReadOnlyList<StringEdit> Edits) RetargetTextures(byte[] mtrl, char kind, int fromSet, int toSet, Func<string, bool>? include = null)
    {
        var copy = (byte[])mtrl.Clone();
        var edits = new List<StringEdit>();
        var folder = kind == 'e' ? "chara/equipment/" : "chara/accessory/";
        var from = $"{kind}{fromSet:0000}";
        var to = $"{kind}{toSet:0000}";
        foreach (var t in Textures(mtrl))
        {
            // DX11 texture paths may carry a "--" prefix on the file name; the set id is still matched in place.
            if (!t.Text.StartsWith(folder + from + "/", StringComparison.Ordinal) || include?.Invoke(t.Text) == false)
                continue;
            var after = folder + to + "/" + SetInName().Replace(t.Text[(folder.Length + from.Length + 1)..],
                m => m.Groups["kind"].Value == kind.ToString() && m.Groups["set"].Value == $"{fromSet:0000}" ? $"{m.Groups["c"].Value}{to}" : m.Value);
            if (after != t.Text)
            {
                StringBlock.Write(copy, t, after);
                edits.Add(new StringEdit(t.Position, t.Text, after));
            }
        }

        return (copy, edits);
    }

    [GeneratedRegex(@"(?<c>c\d{4})(?<kind>[ea])(?<set>\d{4})")]
    private static partial Regex SetInName();
}

internal static class StringBlock
{
    /// <summary>Overwrites one string in place. Refuses anything but an exact same-length ASCII replacement.</summary>
    public static void Write(byte[] data, FileString s, string after)
    {
        if (after.Length != s.Text.Length || after.Any(ch => ch > 127))
            throw new InvalidOperationException($"Only same-length ASCII edits are supported ('{s.Text}' → '{after}').");
        if (data[s.Position + s.Text.Length] != 0)
            throw new InvalidOperationException("String is not where it was read from.");
        Encoding.ASCII.GetBytes(after, 0, after.Length, data, s.Position);
    }
}
