using System.Text.Json;
using System.Text.RegularExpressions;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Equipment;
using Wardrobe.Contracts.GameData;
using Wardrobe.Contracts.Library;
using Wardrobe.Core.GameFiles;

namespace Wardrobe.Core.Reassignment;

public enum PlannedSource
{
    /// <summary>A file of the mod, used as it is.</summary>
    ModFile,
    /// <summary>A file of the mod with names changed (written by Wardrobe to its own folder when applied).</summary>
    EditedModFile,
    /// <summary>A game file, by game path (the game's own source item file).</summary>
    GameFile,
    /// <summary>A game file with names changed (written by Wardrobe to its own folder when applied).</summary>
    EditedGameFile,
}

/// <summary>One game path the reassignment would redirect. <see cref="From"/> is a mod-relative file or a game path.</summary>
public sealed record PlannedFile(string GamePath, PlannedSource Source, string From, IReadOnlyList<StringEdit> Edits, string Role)
{
    /// <summary>The edited bytes for <see cref="PlannedSource.EditedModFile"/> and <see cref="PlannedSource.EditedGameFile"/>.</summary>
    public byte[]? Data { get; init; }
}

/// <summary>One metadata manipulation for the target, as meta.json writes it.</summary>
/// <param name="Unchanged">The game's target item has this value already; it is written so that no other mod's value for the target gets in.</param>
public sealed record PlannedMeta(string Type, string Json, string Summary, bool Unchanged = false);

/// <summary>Move a mod's look for <see cref="SourceItem"/> onto <see cref="TargetItem"/> (same slot).</summary>
/// <param name="OptionKeys">Selected option keys ("Group/Option"); the default data is always included.</param>
public sealed record ReassignmentRequest(ModId Mod, EquipmentModel SourceItem, EquipmentModel TargetItem, IReadOnlyCollection<string> OptionKeys);

public sealed record ReassignmentPlan(
    ReassignmentRequest Request,
    ModelKey Source,
    ModelKey Target,
    IReadOnlyList<PlannedFile> Files,
    IReadOnlyList<PlannedMeta> Meta,
    // Gender-race codes whose model comes from the mod / from the game's source item (the mod only changes materials or textures).
    IReadOnlyList<int> RacesFromMod,
    IReadOnlyList<int> RacesFromGame,
    // Files of the mod in the source item's folder that this item does not use (other slots, variants or races without a model).
    int UnusedModFiles,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Blockers)
{
    public bool CanApply => Blockers.Count == 0 && Files.Count > 0;

    /// <summary>Normalised game paths of the source item that the plan takes from the mod (models, materials, textures, effects).</summary>
    public IReadOnlyCollection<string> UsedSourcePaths { get; init; } = [];
}

/// <summary>
/// Plans a same-slot item reassignment without changing anything (design: docs/ITEM_REASSIGNMENT.md). Pure apart from reading
/// the mod's files and the game's files through the given readers.
/// <list type="bullet">
/// <item>Races: the target copies the source's per-race model flags (EQDP), so each race uses the same model as on the source item:
/// the mod's (material names retargeted to the target set) or, where the mod has none, the game's source model.</item>
/// <item>Materials: the target variant gets the source variant's variant entry (IMC), so its material id; materials are placed in
/// every material folder the target's variants use, so all items sharing the target model show the same thing.</item>
/// <item>Textures: paths the mod provides in the source folder are retargeted in the material and redirected; other paths the
/// mod provides are carried at the same path; game textures stay as they are.</item>
/// </list>
/// </summary>
public static partial class ReassignmentPlanner
{
    public static ReassignmentPlan Plan(ReassignmentRequest request, ModContents contents, GameTables game, Func<string, byte[]?> readModFile)
        => new Builder(request, contents, game, readModFile).Build();

    [GeneratedRegex(@"^/mt_c\d{4}[ea]\d{4}_")]
    private static partial Regex GearMaterialName();

    private sealed class Builder(ReassignmentRequest request, ModContents contents, GameTables game, Func<string, byte[]?> readModFile)
    {
        private readonly List<string> warnings = [];
        private readonly List<string> blockers = [];
        private readonly Dictionary<string, PlannedFile> files = new(StringComparer.Ordinal);
        private readonly List<PlannedMeta> meta = [];
        private readonly Dictionary<string, ResourceRedirect> provided = new(StringComparer.Ordinal);
        private readonly HashSet<string> used = new(StringComparer.Ordinal);
        private PenumbraMeta.ModManipulations manips = new([]);

        private EquipmentModel Src => request.SourceItem;
        private EquipmentModel Tgt => request.TargetItem;
        private string Slot => Src.SlotCode;
        private char Kind => ModelKey.KindForSlot(Slot);

        public ReassignmentPlan Build()
        {
            var source = new ModelKey(Kind, Src.SetId, Slot);
            var target = new ModelKey(ModelKey.KindForSlot(Tgt.SlotCode), Tgt.SetId, Tgt.SlotCode);
            var slotName = PenumbraMeta.SlotName(Slot);

            if (Tgt.SlotCode != Slot)
                blockers.Add("The target item is for a different slot. Only same-slot changes are supported.");
            if (Slot is "rir" or "ril")
                blockers.Add("Rings are not supported yet (they use two slots).");
            if (slotName is null)
                blockers.Add($"Slot '{Slot}' is not a gear slot.");
            if (target == source)
                blockers.Add("The target item already uses the same model as the source item.");
            if (blockers.Count > 0)
                return Result(source, target, [], []);

            CollectSelected();
            var slotIndex = EqdpTable.SlotIndex(Slot);
            var srcImc = game.Imc(Kind, Src.SetId);
            var tgtImc = game.Imc(Kind, Tgt.SetId);
            var srcEntry = manips.Imc(Kind, Src.SetId, Src.Variant, slotName!) ?? srcImc?.Get(Src.Variant, slotIndex);
            var tgtEntry = tgtImc?.Get(Tgt.Variant, slotIndex);
            if (srcEntry is null)
                blockers.Add($"The game has no variant entry for the source item ({source} v{Src.Variant}).");
            if (tgtEntry is null)
                blockers.Add($"The game has no variant entry for the target item ({target} v{Tgt.Variant}).");
            if (blockers.Count > 0)
                return Result(source, target, [], []);

            var materialId = srcEntry!.Value.MaterialId;
            // Every material folder any target variant uses (the target variant itself will use the source's material id).
            var folders = new SortedSet<int> { materialId };
            for (var v = 0; v <= tgtImc!.VariantCount; v++)
                if (v != Tgt.Variant && tgtImc.Get(v, slotIndex) is { } e)
                    folders.Add(e.MaterialId);

            var fromMod = new List<int>();
            var fromGame = new List<int>();
            foreach (var gr in PenumbraMeta.PlayableGenderRaces)
            {
                if (game.Eqdp(Kind, gr) is not { } table)
                    continue;
                var shift = slotIndex * 2;
                var srcBits = (ushort)(((manips.Eqdp(Src.SetId, slotName!, gr) ?? table.Get(Src.SetId)) >> shift) & 3);
                var tgtBits = (ushort)((table.Get(Tgt.SetId) >> shift) & 3);
                meta.Add(new PlannedMeta("Eqdp", PenumbraMeta.Eqdp(Tgt.SetId, slotName!, gr, (ushort)(srcBits << shift)),
                    $"{PenumbraMeta.DisplayGenderRace(gr)}: own model {Yes(tgtBits & 2)} → {Yes(srcBits & 2)}, own material {Yes(tgtBits & 1)} → {Yes(srcBits & 1)}",
                    srcBits == tgtBits));
                if ((srcBits & 2) == 0)
                    continue; // this race borrows another race's model, on the source item and (after the change) on the target

                switch (PlanModel(gr, materialId, folders))
                {
                    case true: fromMod.Add(gr); break;
                    case false: fromGame.Add(gr); break;
                }
            }

            if (fromMod.Count == 0 && !files.Values.Any(f => f.Source is PlannedSource.ModFile or PlannedSource.EditedModFile))
                blockers.Add($"This mod (with the selected options) changes nothing on {source}.");

            PlanVfx(srcEntry.Value.VfxId);
            PlanMeta(slotName!, srcEntry.Value, tgtEntry!.Value);

            var srcFolder = GearPaths.Folder(Kind, Src.SetId) + "/";
            var unused = provided.Count(kv => kv.Key.StartsWith(srcFolder, StringComparison.Ordinal) && !used.Contains(kv.Key));
            return Result(source, target, fromMod, fromGame, unused);
        }

        /// <summary>
        /// The options in the order Penumbra lets them win a file: by group priority (on a tie the later group), inside a group by option
        /// priority (on a tie the earlier option), and the mod's default data last.
        /// </summary>
        private IEnumerable<ModOptionContents> WinnersFirst(IEnumerable<ModOptionContents> options)
        {
            var groups = contents.Options.Where(o => !o.IsDefault).Select(o => o.Group!).Distinct(StringComparer.Ordinal).ToList();
            return options.OrderBy(o => o.IsDefault).ThenByDescending(o => o.GroupPriority)
                .ThenByDescending(o => o.IsDefault ? 0 : groups.IndexOf(o.Group!)).ThenByDescending(o => o.OptionPriority);
        }

        /// <summary>
        /// What the mod's Imc groups set for the source item with the ticked options, as metadata of those groups. Behaviour read in
        /// Penumbra's ImcModGroup (branch testing, 2027-01-01): the default entry, its parts flipped (XOR) by every ticked option.
        /// </summary>
        private IEnumerable<ModOptionContents> ImcGroupEntries(HashSet<string> keys)
        {
            var slotName = PenumbraMeta.SlotName(Slot);
            foreach (var g in contents.ImcGroups.Where(g => g.ObjectType == (Kind == 'a' ? "Accessory" : "Equipment") && g.PrimaryId == Src.SetId
                         && g.EquipSlot == slotName && (g.AllVariants || g.Variant == Src.Variant)))
            {
                var ticked = g.Options.Where(o => keys.Contains($"{g.Group}/{o.Name}")).ToList();
                if (ticked.Any(o => o.Disables))
                    continue;
                using var doc = JsonDocument.Parse(g.DefaultEntry);
                var entry = PenumbraMeta.ModManipulations.ImcEntry(doc.RootElement);
                var mask = ticked.Aggregate(entry.AttributeMask, (m, o) => (ushort)(m ^ o.AttributeMask));
                if (g.OnlyAttributes && game.Imc(Kind, Src.SetId)?.Get(Src.Variant, EqdpTable.SlotIndex(Slot)) is { } own)
                    entry = own;
                yield return new ModOptionContents(g.Group, null, [], new Dictionary<string, int> { ["Imc"] = 1 },
                    [PenumbraMeta.Imc(Kind, Src.SetId, Src.Variant, slotName!, entry with { AttributeMask = mask })], g.Priority);
            }
        }

        private void CollectSelected()
        {
            var keys = new HashSet<string>(request.OptionKeys, StringComparer.Ordinal) { string.Empty };
            var selected = WinnersFirst(contents.Options.Where(o => keys.Contains(o.Key)).Concat(ImcGroupEntries(keys))).ToList();
            foreach (var o in selected)
                foreach (var r in o.Redirects)
                    provided.TryAdd(GamePaths.Normalize(r.GamePath), r);
            manips = new PenumbraMeta.ModManipulations(selected.SelectMany(o => o.Manipulations ?? []));
            if (selected.Any(o => o.Manipulations is null && o.ManipulationCounts.Count > 0))
                warnings.Add("The mod's metadata could not be read; the game's values for the source item are used instead.");
            var srcFolder = GearPaths.Folder(Kind, Src.SetId) + "/";
            if (provided.Any(kv => kv.Key.StartsWith(srcFolder, StringComparison.Ordinal) && kv.Value.Kind == RedirectKind.Swap))
                warnings.Add("The mod uses file swaps for this item; they are not carried over.");
            if (manips.Count("Atr") + manips.Count("Shp") > 0)
                warnings.Add("The mod's attribute and shape changes are not part of the change; they stay with the original mod.");
        }

        /// <returns>true = the mod's model, false = the game's source model, null = none.</returns>
        private bool? PlanModel(int gr, int materialId, IReadOnlyCollection<int> folders)
        {
            var srcModel = GearPaths.Model(Kind, Src.SetId, gr, Slot);
            var tgtModel = GearPaths.Model(Kind, Tgt.SetId, gr, Slot);
            var race = PenumbraMeta.DisplayGenderRace(gr);
            IReadOnlyList<string> before, after;
            bool fromMod;

            if (Provided(srcModel) is { Kind: RedirectKind.File } r)
            {
                if (readModFile(r.Target) is not { } bytes)
                {
                    blockers.Add($"Could not read the mod's {race} model ({r.Target}).");
                    return null;
                }

                try
                {
                    before = MdlStrings.Materials(bytes).Select(s => s.Text).ToList();
                    var (copy, edits) = MdlStrings.RetargetMaterials(bytes, Kind, Src.SetId, Tgt.SetId);
                    after = MdlStrings.Materials(copy).Select(s => s.Text).ToList();
                    files[tgtModel] = new PlannedFile(tgtModel, edits.Count > 0 ? PlannedSource.EditedModFile : PlannedSource.ModFile, r.Target, edits, $"{race} model")
                    {
                        Data = edits.Count > 0 ? copy : null,
                    };
                }
                catch (InvalidDataException ex)
                {
                    blockers.Add($"The mod's {race} model can't be changed: {ex.Message}");
                    return null;
                }

                used.Add(srcModel);
                fromMod = true;
            }
            else if (game.Files.Read(srcModel) is { } vanilla)
            {
                try { before = after = MdlStrings.Materials(vanilla).Select(s => s.Text).ToList(); }
                catch (InvalidDataException ex)
                {
                    warnings.Add($"The game's {race} model for the source item could not be read: {ex.Message}");
                    return null;
                }

                files[tgtModel] = new PlannedFile(tgtModel, PlannedSource.GameFile, srcModel, [], $"{race} model (game's, unchanged)");
                fromMod = false;
            }
            else
            {
                warnings.Add($"{race}: the game marks an own model for the source item, but neither the mod nor the game has {srcModel}.");
                return null;
            }

            for (var i = 0; i < before.Count; i++)
            {
                if (!GearMaterialName().IsMatch(after[i]))
                    continue; // skin and other non-gear materials resolve elsewhere and are untouched
                foreach (var folder in folders)
                    PlanMaterial(GearPaths.Material(Kind, Tgt.SetId, folder, after[i]), GearPaths.Material(Kind, Src.SetId, materialId, before[i]));
            }

            return fromMod;
        }

        private void PlanMaterial(string targetPath, string sourcePath)
        {
            if (files.ContainsKey(targetPath))
                return;
            var name = sourcePath[(sourcePath.LastIndexOf('/') + 1)..];
            byte[]? bytes;
            PlannedSource plain, edited;
            string from;
            if (Provided(sourcePath) is { Kind: RedirectKind.File } r)
            {
                bytes = readModFile(r.Target);
                if (bytes is null)
                {
                    blockers.Add($"Could not read the mod's material {r.Target}.");
                    return;
                }

                (plain, edited, from) = (PlannedSource.ModFile, PlannedSource.EditedModFile, r.Target);
                used.Add(GamePaths.Normalize(sourcePath));
            }
            else if (game.Files.Read(sourcePath) is { } vanilla)
            {
                (bytes, plain, edited, from) = (vanilla, PlannedSource.GameFile, PlannedSource.EditedGameFile, sourcePath);
            }
            else
            {
                warnings.Add($"Material {sourcePath} is in neither the mod nor the game (the source item has the same problem).");
                return;
            }

            try
            {
                var before = MtrlStrings.Textures(bytes).Select(t => t.Text).ToList();
                var (copy, edits) = MtrlStrings.RetargetTextures(bytes, Kind, Src.SetId, Tgt.SetId, p => Provided(p) is { Kind: RedirectKind.File });
                files[targetPath] = new PlannedFile(targetPath, edits.Count > 0 ? edited : plain, from, edits, $"material {name}")
                {
                    Data = edits.Count > 0 ? copy : null,
                };
                var after = MtrlStrings.Textures(copy).Select(t => t.Text).ToList();
                for (var i = 0; i < before.Count; i++)
                    PlanTexture(before[i], after[i]);
            }
            catch (InvalidDataException ex)
            {
                blockers.Add($"Material {from} can't be changed: {ex.Message}");
            }
        }

        private void PlanTexture(string before, string after)
        {
            if (Provided(before) is not { Kind: RedirectKind.File } r)
                return; // the game's own texture: referenced as it is
            var target = GamePaths.Normalize(after);
            used.Add(ProvidedKey(before)!);
            if (!files.ContainsKey(target))
                files[target] = new PlannedFile(target, PlannedSource.ModFile, r.Target, [],
                    before == after ? "texture (kept at its own path)" : "texture");
        }

        private void PlanVfx(int vfxId)
        {
            var srcVfx = GearPaths.Folder(Kind, Src.SetId) + "/vfx/";
            var tgtVfx = GearPaths.Folder(Kind, Tgt.SetId) + "/vfx/";
            var any = false;
            foreach (var (path, r) in provided.Where(kv => kv.Key.StartsWith(srcVfx, StringComparison.Ordinal) && kv.Value.Kind == RedirectKind.File).ToList())
            {
                var target = tgtVfx + path[srcVfx.Length..];
                files.TryAdd(target, new PlannedFile(target, PlannedSource.ModFile, r.Target, [], "effect"));
                used.Add(path);
                any = true;
            }

            if (any)
                warnings.Add("Effect files are moved, but paths inside them are not changed; check effects in game.");
            if (vfxId > 0)
            {
                var name = $"eff/v{(Kind == 'a' ? 'a' : 'e')}{vfxId:0000}.avfx";
                var target = tgtVfx + name;
                if (!files.ContainsKey(target) && game.Files.Exists(srcVfx + name))
                    files[target] = new PlannedFile(target, PlannedSource.GameFile, srcVfx + name, [], "effect (game's)");
            }
        }

        private void PlanMeta(string slotName, ImcEntry srcEntry, ImcEntry tgtEntry)
        {
            meta.Add(new PlannedMeta("Imc", PenumbraMeta.Imc(Kind, Tgt.SetId, Tgt.Variant, slotName, srcEntry),
                $"Variant {Tgt.Variant}: material {tgtEntry.MaterialId} → {srcEntry.MaterialId}, parts 0x{tgtEntry.AttributeMask:X3} → 0x{srcEntry.AttributeMask:X3}, effect {tgtEntry.VfxId} → {srcEntry.VfxId}",
                srcEntry.Equals(tgtEntry)));

            if (Kind == 'e')
            {
                if (game.Eqp is { } eqp)
                {
                    var mask = EqpTable.SlotMask(Slot);
                    var src = (manips.Eqp(Src.SetId, slotName) ?? eqp.Get(Src.SetId)) & mask;
                    var tgt = eqp.Get(Tgt.SetId) & mask;
                    meta.Add(new PlannedMeta("Eqp", PenumbraMeta.Eqp(Tgt.SetId, slotName, src), $"What the item hides or shows: 0x{tgt:X} → 0x{src:X}", src == tgt));
                }
                else
                {
                    warnings.Add("The game's equipment parameter table could not be read; what the item hides is not copied.");
                }
            }

            if (Slot == "met")
            {
                if (manips.Gmp(Src.SetId) is { } gmp)
                    meta.Add(new PlannedMeta("Gmp", PenumbraMeta.Gmp(Tgt.SetId, gmp), "Visor settings from the mod"));
                else if (game.Gmp is { } table && table.Get(Src.SetId) != table.Get(Tgt.SetId))
                    warnings.Add("The two items have different visor settings; copying the game's visor settings is not supported yet.");
            }

            if (game.Est(Slot) is { } est)
            {
                var estSlot = Slot == "met" ? "Head" : "Body";
                foreach (var gr in PenumbraMeta.PlayableGenderRaces)
                {
                    var src = manips.Est(Src.SetId, estSlot, gr) ?? est.Get(Src.SetId, gr);
                    var tgt = est.Get(Tgt.SetId, gr);
                    meta.Add(new PlannedMeta("Est", PenumbraMeta.Est(Tgt.SetId, estSlot, gr, src),
                        $"{PenumbraMeta.DisplayGenderRace(gr)}: extra skeleton {tgt} → {src}", src == tgt));
                }
            }
        }

        // Mod redirect for a game path. Material texture paths may carry a "--" prefix on the file name that mod file lists don't.
        private ResourceRedirect? Provided(string gamePath) => ProvidedKey(gamePath) is { } k ? provided[k] : null;

        private string? ProvidedKey(string gamePath)
        {
            var key = GamePaths.Normalize(gamePath);
            if (provided.ContainsKey(key))
                return key;
            var alt = key.Replace("/--", "/", StringComparison.Ordinal);
            return alt != key && provided.ContainsKey(alt) ? alt : null;
        }

        private ReassignmentPlan Result(ModelKey source, ModelKey target, List<int> fromMod, List<int> fromGame, int unused = 0)
            => new(request, source, target,
                files.Values.OrderBy(f => f.Role.StartsWith("material", StringComparison.Ordinal) ? 1 : f.Role.Contains("model", StringComparison.Ordinal) ? 0 : 2)
                    .ThenBy(f => f.GamePath, StringComparer.Ordinal).ToList(),
                meta, fromMod, fromGame, unused, warnings.Distinct().ToList(), blockers.Distinct().ToList())
            {
                UsedSourcePaths = used.ToList(),
            };

        private static string Yes(int bit) => bit != 0 ? "yes" : "no";
    }
}
