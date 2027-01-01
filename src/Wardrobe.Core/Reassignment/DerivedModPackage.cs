using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wardrobe.Core.GameFiles;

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
        var removed = RemoveSourceItem(meta, plan, root);

        var groupName = $"Wardrobe: {plan.Request.TargetItem.Name}";
        var optionName = $"Show on {plan.Request.TargetItem.Name}";
        var groups = meta["Groups"] as JsonArray ?? [];
        if (meta["Groups"] is null)
            meta["Groups"] = groups;
        var manipulations = new JsonArray();
        foreach (var m in plan.Meta)
            manipulations.Add(JsonNode.Parse(m.Json));
        // Last, and at least as high as the others: the moved item wins every file it brings (Penumbra lets the later group win a tie).
        var groupPriority = groups.Select(g => g?["Priority"] is JsonValue v && v.TryGetValue<int>(out var p) ? p : 0).Append(0).Max();
        groups.Add(new JsonObject
        {
            ["Type"] = "Multi",
            ["Id"] = Guid.NewGuid().ToString(),
            ["Name"] = groupName,
            ["Description"] = $"Added by Wardrobe: shows this mod's {plan.Request.SourceItem.Name} on {plan.Request.TargetItem.Name} "
                              + $"({plan.Source} → {plan.Target}). This copy no longer changes {plan.Request.SourceItem.Name}; "
                              + "turning this option off shows the item on neither.",
            ["Priority"] = groupPriority,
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
        File.Delete(temp); // left by a save that was cut short; a zip is never written over an existing file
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
    /// used; paths outside the item's folder, effects, and materials and textures the mod's other pieces use, are kept), and its metadata (Eqp/Eqdp/Imc for that set and slot, Est for head/body, Gmp for head). Returns how many entries went.
    /// </summary>
    private static int RemoveSourceItem(JsonObject meta, ReassignmentPlan plan, string root)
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
            if (p.StartsWith(folder + "vfx/", StringComparison.Ordinal))
                return false; // effects belong to the whole set: the item's own variant entry, which picks one, is removed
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

        var shared = SharedWithOtherPieces(Containers(meta), IsSourcePath, root);
        var removed = 0;
        void Clean(JsonNode? container)
        {
            if (container is not JsonObject c)
                return;
            foreach (var map in new[] { "Files", "FileSwaps" })
                if (c[map] is JsonObject o)
                    foreach (var key in o.Select(kv => kv.Key).Where(k => IsSourcePath(k) && !shared.Contains(Wardrobe.Contracts.Library.GamePaths.Normalize(k))).ToList())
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

        foreach (var c in Containers(meta))
            Clean(c);
        return removed;
    }

    /// <summary>Everything in the mod that holds redirects: default data, every option and every container of Combining groups.</summary>
    private static IEnumerable<JsonNode?> Containers(JsonObject meta)
    {
        yield return meta["DefaultData"];
        foreach (var g in meta["Groups"] as JsonArray ?? [])
            foreach (var list in new[] { "Options", "Containers" })
                foreach (var o in g?[list] as JsonArray ?? [])
                    yield return o;
    }

    /// <summary>
    /// Materials and textures of the source item that the mod's remaining models and materials also use (a top and legs sharing a texture):
    /// without them those pieces would lose it. Files that cannot be read count as using nothing.
    /// </summary>
    private static HashSet<string> SharedWithOtherPieces(IEnumerable<JsonNode?> containers, Func<string, bool> isSource, string root)
    {
        var files = containers.Select(c => c?["Files"]).OfType<JsonObject>()
            .SelectMany(o => o.Select(kv => (Path: Wardrobe.Contracts.Library.GamePaths.Normalize(kv.Key), File: kv.Value is JsonValue v && v.TryGetValue<string>(out var f) ? f : null)))
            .Where(x => x.File is not null).Distinct().ToList();
        var shared = new HashSet<string>(StringComparer.Ordinal);

        var materials = files.Where(x => x.Path.EndsWith(".mdl", StringComparison.Ordinal) && !isSource(x.Path))
            .SelectMany(x => Strings(x.File!, MdlStrings.Materials)).Select(m => m[(m.LastIndexOf('/') + 1)..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var x in files.Where(x => x.Path.EndsWith(".mtrl", StringComparison.Ordinal)))
        {
            if (isSource(x.Path))
            {
                if (!materials.Contains(x.Path[(x.Path.LastIndexOf('/') + 1)..]))
                    continue;
                shared.Add(x.Path);
            }

            foreach (var t in Strings(x.File!, MtrlStrings.Textures))
            {
                var path = Wardrobe.Contracts.Library.GamePaths.Normalize(t);
                shared.Add(path);
                shared.Add(path.Replace("/--", "/", StringComparison.Ordinal)); // mod file lists leave the DX11 prefix out
            }
        }

        return shared;

        IEnumerable<string> Strings(string file, Func<byte[], IReadOnlyList<FileString>> read)
        {
            try
            {
                return ReassignmentService.ReadModFile(root, file) is { } bytes ? read(bytes).Select(s => s.Text).ToList() : [];
            }
            catch (Exception e) when (e is InvalidDataException or ArgumentException)
            {
                return [];
            }
        }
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
