using System.Security.Cryptography;
using System.Text.Json;
using Wardrobe.Contracts.Engine;

namespace Wardrobe.Core.Formats.Penumbra;

/// <summary>
/// Extracts every redirect, swap and manipulation from a FileVersion 4 <c>meta.json</c>
/// (<c>DefaultData</c> plus <c>Groups[].Options[]</c>, each with <c>Files</c>, <c>FileSwaps</c>, <c>Manipulations</c>).
/// Shape verified against the user's library (403 files, all FileVersion 4).
/// Older formats (separate default_mod.json / group_*.json) are reported with a warning and no options.
/// </summary>
public static class PenumbraContentsReader
{
    public const int SupportedFileVersion = 4;

    private static readonly JsonDocumentOptions Options = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        MaxDepth = 64,
    };

    public static ModContents? TryReadFromDirectory(string modDirectory, ModId id)
    {
        var path = Path.Combine(modDirectory, PenumbraModMetaReader.FileName);
        if (!File.Exists(path))
            return null;

        byte[] bytes;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var ms = new MemoryStream())
        {
            stream.CopyTo(ms);
            bytes = ms.ToArray();
        }

        return Parse(bytes, id);
    }

    /// <exception cref="JsonException">Invalid JSON.</exception>
    public static ModContents Parse(byte[] json, ModId id)
    {
        var fingerprint = Convert.ToHexString(SHA256.HashData(json));
        using var doc = JsonDocument.Parse(json, Options);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException("meta.json root is not an object.");

        var version = root.TryGetProperty("FileVersion", out var fv) && fv.ValueKind == JsonValueKind.Number && fv.TryGetInt32(out var v) ? v : 0;
        if (version < SupportedFileVersion)
            return new ModContents(id, fingerprint, version, [],
                $"meta.json FileVersion {version} stores options in separate files, which Wardrobe does not read yet.");

        var options = new List<ModOptionContents>();
        var imcGroups = new List<ImcGroupContents>();
        var defaults = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        if (root.TryGetProperty("DefaultData", out var dd) && dd.ValueKind == JsonValueKind.Object)
            options.Add(ReadContainer(dd, null, null));

        if (root.TryGetProperty("Groups", out var groups) && groups.ValueKind == JsonValueKind.Array)
        {
            foreach (var g in groups.EnumerateArray())
            {
                if (g.ValueKind != JsonValueKind.Object)
                    continue;
                var groupName = Str(g, "Name") ?? "(unnamed group)";
                if (!g.TryGetProperty("Options", out var opts) || opts.ValueKind != JsonValueKind.Array)
                    continue;
                var names = new List<string>();
                foreach (var o in opts.EnumerateArray())
                {
                    if (o.ValueKind != JsonValueKind.Object)
                        continue;
                    var optionName = Str(o, "Name") ?? "(unnamed option)";
                    names.Add(optionName);
                    options.Add(ReadContainer(o, groupName, optionName) with
                    {
                        GroupPriority = Int(g, "Priority"),
                        OptionPriority = Str(g, "Type") == "Multi" ? Int(o, "Priority") : 0, // other kinds have none
                    });
                }

                if (Str(g, "Type") == "Imc" && ReadImcGroup(g, groupName, opts) is { } imc)
                    imcGroups.Add(imc);
                if (DefaultSelection(g, names) is { } selected)
                    defaults[groupName] = selected;
            }
        }

        var text = new ModText(Str(root, "Name"), Str(root, "Author"), Str(root, "Description"),
            root.TryGetProperty("ModTags", out var tags) && tags.ValueKind == JsonValueKind.Array
                ? tags.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()!).ToList()
                : []);
        return new ModContents(id, fingerprint, version, options, null, text, defaults) { ImcGroups = imcGroups };
    }

    /// <summary>
    /// Options a fresh install selects. <c>DefaultSettings</c> is an option index for Single groups and a bit mask
    /// for Multi and Imc groups (Multi checked on the user's library 2026-12-01: every Single value is below the option count,
    /// every Multi value fits the mask); missing means 0. Other group types (Combining) return null: unknown.
    /// </summary>
    private static IReadOnlyList<string>? DefaultSelection(JsonElement g, List<string> names)
    {
        var raw = g.TryGetProperty("DefaultSettings", out var ds) && ds.ValueKind == JsonValueKind.Number && ds.TryGetUInt64(out var u) ? u : 0UL;
        switch (Str(g, "Type"))
        {
            case "Single":
                return names.Count == 0 ? [] : [names[(int)Math.Min(raw, (ulong)names.Count - 1)]];
            case "Multi" or "Imc":
                return names.Where((_, i) => i < 64 && (raw & (1UL << i)) != 0).ToList();
            default:
                return null;
        }
    }

    /// <summary>Shape checked on the user's library 2027-01-01 (60 groups); null when it has no readable item or entry.</summary>
    private static ImcGroupContents? ReadImcGroup(JsonElement g, string name, JsonElement options)
    {
        if (!g.TryGetProperty("Identifier", out var id) || id.ValueKind != JsonValueKind.Object || Str(id, "ObjectType") is not { } type
            || Str(id, "EquipSlot") is not { } slot || !g.TryGetProperty("DefaultEntry", out var entry) || entry.ValueKind != JsonValueKind.Object)
            return null;
        return new ImcGroupContents(name, Int(g, "Priority"), type, Int(id, "PrimaryId"), Int(id, "Variant"), slot, entry.GetRawText(),
            True(g, "AllVariants"), True(g, "OnlyAttributes"),
            [.. options.EnumerateArray().Where(o => o.ValueKind == JsonValueKind.Object)
                .Select(o => new ImcGroupOption(Str(o, "Name") ?? "(unnamed option)", Int(o, "AttributeMask"), True(o, "IsDisableSubMod")))]);

        static bool True(JsonElement e, string key) => e.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.True;
    }

    private static ModOptionContents ReadContainer(JsonElement e, string? group, string? option)
    {
        var redirects = new List<ResourceRedirect>();
        AddMap(e, "Files", RedirectKind.File, redirects);
        AddMap(e, "FileSwaps", RedirectKind.Swap, redirects);

        var manipulations = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var raw = new List<string>();
        if (e.TryGetProperty("Manipulations", out var m) && m.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in m.EnumerateArray())
            {
                var type = item.ValueKind == JsonValueKind.Object ? Str(item, "Type") : null;
                if (type is not null)
                {
                    manipulations[type] = manipulations.GetValueOrDefault(type) + 1;
                    raw.Add(item.GetRawText());
                }
            }
        }

        return new ModOptionContents(group, option, redirects, manipulations, raw);
    }

    private static void AddMap(JsonElement e, string name, RedirectKind kind, List<ResourceRedirect> into)
    {
        if (!e.TryGetProperty(name, out var map) || map.ValueKind != JsonValueKind.Object)
            return;
        foreach (var p in map.EnumerateObject())
            if (p.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.Name))
                into.Add(new ResourceRedirect(p.Name, p.Value.GetString()!, kind));
    }

    private static int Int(JsonElement e, string name)
        => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var v) ? v : 0;

    private static string? Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
}
