using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Wardrobe.Core.Reassignment;

/// <summary>Name, author and description of a derived mod.</summary>
public sealed record DerivedModInfo(string Name, string Author, string Description, string Version, string? Website, IReadOnlyList<string> Tags);

/// <summary>
/// Item reassignment step 4: a Penumbra mod package (.pmp) holding the <b>whole</b> source mod — every file, option group and
/// metadata as it is — plus one added option group, on by default, that shows the mod on the target item. Layout: FileVersion 4
/// <c>meta.json</c> with inline <c>DefaultData</c> and <c>Groups</c> (checked on a real downloaded .pmp and the user's library,
/// whose Multi groups are <c>{Type, Id, Name, [Description], [Priority], [DefaultSettings], Options[{Id, Name, [Description], Files…}]}</c>).
/// The package contains the mod author's files; game files are referenced by file swaps, never copied.
/// </summary>
public static class DerivedModPackage
{
    /// <param name="RemovedFromOriginal">Redirects and manipulations of the source item taken out of the copied mod.</param>
    public sealed record Result(string Path, long Bytes, int Files, string GroupName, string OptionName, int RemovedFromOriginal = 0);

    /// <summary>Bytes the package's files will take before compression: the whole mod folder plus edited files.</summary>
    public static long EstimateBytes(ReassignmentPlan plan, string modFolder)
        => ModFiles(modFolder).Sum(f => new FileInfo(f).Length) + plan.Files.Sum(f => (long)(f.Data?.Length ?? 0));

    public static Result Write(ReassignmentPlan plan, string modFolder, DerivedModInfo info, string outputPath)
    {
        if (!plan.CanApply)
            throw new InvalidOperationException(plan.Blockers.FirstOrDefault() ?? "Nothing to write.");
        var root = Path.GetFullPath(modFolder);
        var metaPath = Path.Combine(root, "meta.json");
        if (!File.Exists(metaPath))
            throw new InvalidOperationException("The mod has no meta.json.");
        var meta = JsonNode.Parse(ReadShared(metaPath), documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject
                   ?? throw new InvalidOperationException("The mod's meta.json is not an object.");
        if ((meta["FileVersion"]?.GetValueKind() == JsonValueKind.Number ? meta["FileVersion"]!.GetValue<int>() : 0) < 4)
            throw new InvalidOperationException("The mod uses an older Penumbra format (FileVersion below 4); Wardrobe can only copy FileVersion 4 mods.");

        // Every file of the mod keeps its relative path; Wardrobe's edited files go to a folder the mod doesn't use.
        var files = ModFiles(root).ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), f => f, StringComparer.OrdinalIgnoreCase);
        var editedFolder = "wardrobe";
        for (var i = 2; files.Keys.Any(k => k.StartsWith(editedFolder + "/", StringComparison.OrdinalIgnoreCase)); i++)
            editedFolder = $"wardrobe{i}";

        var redirects = new JsonObject();
        var swaps = new JsonObject();
        var edited = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var n = 0;
        foreach (var f in plan.Files.OrderBy(f => f.GamePath, StringComparer.Ordinal))
        {
            switch (f.Source)
            {
                case PlannedSource.GameFile:
                    swaps[f.GamePath] = f.From;
                    break;
                case PlannedSource.ModFile:
                {
                    // Mod definitions sometimes spell a path with other capitals than the file on disk: use the file's own spelling,
                    // which is also the name of its entry in the package.
                    var wanted = f.From.Replace('\\', '/').TrimStart('/');
                    var inside = files.Keys.FirstOrDefault(k => string.Equals(k, wanted, StringComparison.OrdinalIgnoreCase))
                                 ?? throw new FileNotFoundException($"The mod's file {f.From} is missing.");
                    redirects[f.GamePath] = inside.Replace('/', '\\');
                    break;
                }

                default:
                {
                    var inside = $"{editedFolder}/{n++:0000}_{Path.GetFileName(f.GamePath)}";
                    edited[inside] = f.Data ?? throw new InvalidOperationException($"No data for edited file {f.GamePath}.");
                    redirects[f.GamePath] = inside.Replace('/', '\\');
                    break;
                }
            }
        }

        // A move, not a duplicate: the copy no longer changes the source item (its model, materials, textures and metadata for that
        // set and slot), so it does not compete with another mod on that item. The mod's other items are untouched.
        var removed = RemoveSourceItem(meta, plan);

        var groupName = $"Wardrobe: {plan.Request.TargetItem.Name}";
        var optionName = $"Show on {plan.Request.TargetItem.Name}";
        var groups = meta["Groups"] as JsonArray ?? [];
        if (meta["Groups"] is null)
            meta["Groups"] = groups;
        var manipulations = new JsonArray();
        foreach (var m in plan.Meta)
            manipulations.Add(JsonNode.Parse(m.Json));
        groups.Add(new JsonObject
        {
            ["Type"] = "Multi",
            ["Id"] = Guid.NewGuid().ToString(),
            ["Name"] = groupName,
            ["Description"] = $"Added by Wardrobe: shows this mod's {plan.Request.SourceItem.Name} on {plan.Request.TargetItem.Name} "
                              + $"({plan.Source} → {plan.Target}). This copy no longer changes {plan.Request.SourceItem.Name}; "
                              + "turning this option off shows the item on neither.",
            ["Priority"] = 0,
            ["DefaultSettings"] = 1,
            ["Options"] = new JsonArray
            {
                new JsonObject
                {
                    ["Id"] = Guid.NewGuid().ToString(),
                    ["Name"] = optionName,
                    ["Files"] = redirects,
                    ["FileSwaps"] = swaps,
                    ["Manipulations"] = manipulations,
                },
            },
        });

        meta["Name"] = info.Name;
        meta["Author"] = info.Author;
        meta["Description"] = info.Description;
        meta["Version"] = info.Version;
        if (info.Website is not null)
            meta["Website"] = info.Website;
        var tags = new JsonArray();
        foreach (var t in info.Tags)
            tags.Add(t);
        meta["ModTags"] = tags;
        if (meta.ContainsKey("Identifier"))
            meta["Identifier"] = Guid.NewGuid().ToString(); // a new mod, not the original
        meta.Remove("LastWrite");

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        var temp = outputPath + ".partial";
        long bytes = 0;
        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            using (var s = zip.CreateEntry("meta.json", CompressionLevel.Optimal).Open())
                s.Write(Encoding.UTF8.GetBytes(meta.ToJsonString(new JsonSerializerOptions { WriteIndented = true })));
            foreach (var (inside, full) in files)
            {
                if (inside.Equals("meta.json", StringComparison.OrdinalIgnoreCase))
                    continue;
                using var source = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var target = zip.CreateEntry(inside, CompressionLevel.Optimal).Open();
                source.CopyTo(target);
                bytes += source.Length;
            }

            foreach (var (inside, data) in edited)
            {
                using var target = zip.CreateEntry(inside, CompressionLevel.Optimal).Open();
                target.Write(data);
                bytes += data.Length;
            }
        }

        File.Move(temp, outputPath, overwrite: true);
        return new Result(outputPath, bytes, files.Count - 1 + edited.Count, groupName, optionName, removed);
    }

    /// <summary>
    /// Removes the source item from every part of the mod (default data, every option of Single/Multi groups, every container
    /// of Combining groups): file redirects and swaps of its model, materials and textures (by the game's naming,
    /// <c>…_{slot}.mdl</c>, <c>mt_c####{e|a}{set}_{slot}_*.mtrl</c>, textures named <c>…{e|a}{set}_{slot}_…</c>, plus every file in that folder the plan
    /// used; paths outside the item's folder are kept), and its metadata (Eqp/Eqdp/Imc for that set and slot, Est for head/body, Gmp for head). Returns how many entries went.
    /// </summary>
    private static int RemoveSourceItem(JsonObject meta, ReassignmentPlan plan)
    {
        var src = plan.Source;
        var folder = GearPaths.Folder(src.Kind, src.Set) + "/";
        var setTag = $"{src.Kind}{src.Set:0000}_{src.Slot}";
        var used = plan.UsedSourcePaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var slotName = PenumbraMeta.SlotName(src.Slot);
        var estSlot = src.Slot switch { "met" => "Head", "top" => "Body", _ => null };
        var objectType = src.Kind == 'a' ? "Accessory" : "Equipment";

        bool IsSourcePath(string gamePath)
        {
            // Only the item's own folder: custom paths elsewhere (often shared, e.g. a body texture) stay in the mod.
            var p = Wardrobe.Contracts.Library.GamePaths.Normalize(gamePath);
            if (!p.StartsWith(folder, StringComparison.Ordinal))
                return false;
            if (used.Contains(p))
                return true;
            var name = p[(p.LastIndexOf('/') + 1)..];
            return (p.Contains("/model/", StringComparison.Ordinal) && name.EndsWith($"_{src.Slot}.mdl", StringComparison.Ordinal))
                   || ((p.Contains("/material/", StringComparison.Ordinal) || p.Contains("/texture/", StringComparison.Ordinal))
                       && name.Contains(setTag + "_", StringComparison.Ordinal));
        }

        bool IsSourceManipulation(JsonNode? m)
        {
            if (m?["Manipulation"] is not JsonObject x)
                return false;
            int? Int(string k) => x[k] is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;
            string? Str(string k) => x[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            return (string?)m["Type"] switch
            {
                "Eqp" or "Eqdp" => Int("SetId") == src.Set && Str("Slot") == slotName,
                "Imc" => Str("ObjectType") == objectType && Int("PrimaryId") == src.Set && Str("EquipSlot") == slotName,
                "Est" => estSlot is not null && Int("SetId") == src.Set && Str("Slot") == estSlot,
                "Gmp" => src.Slot == "met" && Int("SetId") == src.Set,
                _ => false,
            };
        }

        var removed = 0;
        void Clean(JsonNode? container)
        {
            if (container is not JsonObject c)
                return;
            foreach (var map in new[] { "Files", "FileSwaps" })
                if (c[map] is JsonObject o)
                    foreach (var key in o.Select(kv => kv.Key).Where(IsSourcePath).ToList())
                    {
                        o.Remove(key);
                        removed++;
                    }

            if (c["Manipulations"] is JsonArray a)
                for (var i = a.Count - 1; i >= 0; i--)
                    if (IsSourceManipulation(a[i]))
                    {
                        a.RemoveAt(i);
                        removed++;
                    }
        }

        Clean(meta["DefaultData"]);
        if (meta["Groups"] is JsonArray groups)
            foreach (var g in groups)
            {
                if (g?["Options"] is JsonArray options)
                    foreach (var o in options)
                        Clean(o);
                if (g?["Containers"] is JsonArray containers)
                    foreach (var o in containers)
                        Clean(o);
            }

        return removed;
    }

    /// <summary>The mod's files to copy (backups Penumbra leaves, *.bak, are skipped).</summary>
    private static IEnumerable<string> ModFiles(string root)
        => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".bak", StringComparison.OrdinalIgnoreCase));

    private static byte[] ReadShared(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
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
}
