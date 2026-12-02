using Lumina;
using Wardrobe.Core.GameFiles;
// Read-only. Args: <sqpack folder> <Penumbra mod folder>; the sqpack default is the usual install path.
var sqpack = args.Length > 0 ? args[0] : @"C:\Program Files (x86)\SquareEnix\FINAL FANTASY XIV - A Realm Reborn\game\sqpack";
var library = args.Length > 1 ? args[1] : throw new ArgumentException("Usage: GameFileCheck <sqpack folder> <Penumbra mod folder>");
var game = new GameData(sqpack, new LuminaOptions { PanicOnSheetChecksumMismatch = false });
byte[] Get(string p) => game.GetFile(p)?.Data;
bool Exists(string p) => game.FileExists(p);
string[] eqSlots = ["met", "top", "glv", "dwn", "sho"];

// IMC vs Lumina
int imcFiles = 0, imcCmp = 0, imcBad = 0; var sets = new List<int>();
for (var s = 1; s < 10000; s++)
{
    var p = $"chara/equipment/e{s:0000}/e{s:0000}.imc"; var d = Get(p); if (d is null) continue;
    sets.Add(s); imcFiles++;
    var ours = new ImcTable(d); var lum = game.GetFile<Lumina.Data.Files.ImcFile>(p);
    for (var slot = 0; slot < 5; slot++)
    {
        if ((ours.PartMask & (1 << slot)) == 0) continue;
        var rank = System.Numerics.BitOperations.PopCount((uint)(ours.PartMask & ((1 << slot) - 1)));
        var a = ours.Get(0, slot)!.Value; var b = lum.GetDefaultVariant(rank); imcCmp++;
        if (a.MaterialId != b.MaterialId || a.VfxId != b.VfxId || a.DecalId != b.DecalId || a.AttributeMask != b.AttributeMask) imcBad++;
        for (var v = 1; v <= ours.VariantCount; v++)
        {
            var x = ours.Get(v, slot)!.Value; var y = lum.GetVariant(rank, v - 1); imcCmp++;
            if (x.MaterialId != y.MaterialId || x.VfxId != y.VfxId || x.DecalId != y.DecalId || x.AttributeMask != y.AttributeMask) imcBad++;
        }
    }
}
Console.WriteLine($"IMC: {imcFiles} equipment sets, {imcCmp} entries compared with Lumina, {imcBad} differ");

// EQDP model bit vs model file existence
foreach (var race in new[] { "c0201", "c0101", "c1801" })
{
    var t = new EqdpTable(Get($"chara/xls/charadb/equipmentdeformerparameter/{race}.eqdp"));
    int agree = 0, bitNoFile = 0, fileNoBit = 0;
    foreach (var s in sets) foreach (var sl in eqSlots)
    {
        var bit = t.Flags(s, sl).Model; var file = Exists($"chara/equipment/e{s:0000}/model/{race}e{s:0000}_{sl}.mdl");
        if (bit == file) agree++; else if (bit) bitNoFile++; else fileNoBit++;
    }
    Console.WriteLine($"EQDP {race}: model bit agrees with file existence {agree}x, bit-but-no-file {bitNoFile}, file-but-no-bit {fileNoBit}");
}

// EST skeletons exist
foreach (var (file, folder, letter) in new[] { ("extra_met", "met", 'm'), ("extra_top", "top", 't') })
{
    var raw = Get($"chara/xls/charadb/{file}.est"); var est = new EstTable(raw); var n = BitConverter.ToUInt32(raw, 0); int ok = 0, miss = 0;
    for (var i = 0; i < n; i++)
    {
        var set = BitConverter.ToUInt16(raw, 4 + i * 4); var gr = BitConverter.ToUInt16(raw, 6 + i * 4); var sk = est.Get(set, gr);
        if (Exists($"chara/human/c{gr:0000}/skeleton/{folder}/{letter}{sk:0000}/skl_c{gr:0000}{letter}{sk:0000}.sklb")) ok++; else miss++;
    }
    Console.WriteLine($"EST {file}: {n} entries, skeleton file exists for {ok}, missing {miss}");
}

var eqp = new EqpTable(Get("chara/xls/equipmentparameter/equipmentparameter.eqp"));
Console.WriteLine($"EQP: {sets.Count(s => eqp.Get(s) != 0)} of {sets.Count} sets have a non-zero entry; e0797 body bits {eqp.Get(797) & EqpTable.SlotMask("top"):X}");
var gmp = new EqpTable(Get("chara/xls/equipmentparameter/gimmickparameter.gmp"));
Console.WriteLine($"GMP: {sets.Count(s => gmp.Get(s) != 0)} sets with a gimmick entry");

// MDL / MTRL vs Lumina on game files
int mdls = 0, mdlBad = 0, mtrls = 0, mtrlBad = 0, editsOk = 0, editsBad = 0;
foreach (var s in sets.Take(400))
{
    var mp = $"chara/equipment/e{s:0000}/model/c0101e{s:0000}_top.mdl"; var md = Get(mp); if (md is null) continue;
    mdls++;
    Lumina.Data.Files.MdlFile lm; try { lm = game.GetFile<Lumina.Data.Files.MdlFile>(mp); } catch { mdls--; continue; }
    var lumNames = lm.MaterialNameOffsets.Select(o => System.Text.Encoding.ASCII.GetString(lm.Strings, (int)o, Array.IndexOf(lm.Strings, (byte)0, (int)o) - (int)o)).ToList();
    var ours = MdlStrings.Materials(md).Select(x => x.Text).ToList();
    if (!lumNames.SequenceEqual(ours)) { mdlBad++; if (mdlBad < 3) Console.WriteLine($"  mdl diff {mp}: lumina [{string.Join(",", lumNames)}] ours [{string.Join(",", ours)}]"); }
    var (copy, edits) = MdlStrings.RetargetMaterials(md, 'e', s, 9999);
    var changed = Enumerable.Range(0, md.Length).Count(i => md[i] != copy[i]);
    if (copy.Length == md.Length && changed <= edits.Count * 4 && edits.Count > 0) editsOk++; else if (edits.Count > 0) editsBad++;
    foreach (var name in ours.Where(n => n.Contains($"e{s:0000}")))
    {
        var tp = $"chara/equipment/e{s:0000}/material/v0001{name}"; var td = Get(tp); if (td is null) continue;
        mtrls++;
        var lt = game.GetFile<Lumina.Data.Files.MtrlFile>(tp);
        var lumTex = lt.TextureOffsets.Select(o => System.Text.Encoding.ASCII.GetString(lt.Strings, o.Offset, Array.IndexOf(lt.Strings, (byte)0, o.Offset) - o.Offset)).ToList();
        var ourTex = MtrlStrings.Textures(td).Select(x => x.Text).ToList();
        if (!lumTex.SequenceEqual(ourTex)) { mtrlBad++; if (mtrlBad < 3) Console.WriteLine($"  mtrl diff {tp}: [{string.Join(",", lumTex)}] vs [{string.Join(",", ourTex)}]"); }
        var (tc, te) = MtrlStrings.RetargetTextures(td, 'e', s, 9999);
        if (te.Count > 0 && Enumerable.Range(0, td.Length).Count(i => td[i] != tc[i]) <= te.Count * 8) editsOk++; else if (te.Count > 0) editsBad++;
    }
}
Console.WriteLine($"MDL: {mdls} game models, material names differ from Lumina in {mdlBad}; MTRL: {mtrls} materials, textures differ in {mtrlBad}; retarget edits ok {editsOk}, suspicious {editsBad}");

// User's mod library (read-only)
int lm2 = 0, lmFail = 0, lt2 = 0, ltFail = 0; var fails = new Dictionary<string, int>();
foreach (var f in Directory.EnumerateFiles(library, "*.*", SearchOption.AllDirectories))
{
    var ext = Path.GetExtension(f).ToLowerInvariant(); if (ext is not (".mdl" or ".mtrl")) continue;
    var data = File.ReadAllBytes(f);
    try { if (ext == ".mdl") { lm2++; MdlStrings.Materials(data); } else { lt2++; MtrlStrings.Textures(data); } }
    catch (Exception e) { if (ext == ".mdl") lmFail++; else ltFail++; var k = ext + ": " + e.Message; fails[k] = fails.GetValueOrDefault(k) + 1; }
}
Console.WriteLine($"Library: {lm2} models ({lmFail} not readable), {lt2} materials ({ltFail} not readable)");
foreach (var kv in fails.OrderByDescending(k => k.Value).Take(6)) Console.WriteLine($"  {kv.Value}x {kv.Key}");

// Reassignment planner on the user's mods (read-only): each mod's first gear model → set 1 (or 2) of the same slot, variant 1.
{
    var gameFiles = new LuminaFiles(game);
    var tables = new Wardrobe.Core.Reassignment.GameTables(gameFiles);
    var rx = new System.Text.RegularExpressions.Regex(@"^chara/(equipment|accessory)/([ea])(\d{4})/model/c\d{4}[ea]\d{4}_(met|top|glv|dwn|sho|ear|nek|wrs)\.mdl$");
    int planned = 0, ok = 0, files = 0, metaCount = 0, missingGame = 0, badEdit = 0;
    int packaged = 0, packageBad = 0; long packageBytes = 0;
    var blockers = new Dictionary<string, int>(); var warnings = new Dictionary<string, int>();
    string Shape(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"\d+|'[^']*'|\([^)]*\)|chara/\S+", "#");
    foreach (var dir in Directory.EnumerateDirectories(library))
    {
        var c = Wardrobe.Core.Formats.Penumbra.PenumbraContentsReader.TryReadFromDirectory(dir, new Wardrobe.Contracts.Engine.ModId(Path.GetFileName(dir)));
        if (c is null) continue;
        var hit = c.Options.SelectMany(o => o.Redirects).Select(r => rx.Match(r.GamePath.ToLowerInvariant())).FirstOrDefault(m => m.Success);
        if (hit is null) continue;
        var kind = hit.Groups[2].Value[0]; var set = int.Parse(hit.Groups[3].Value); var slot = hit.Groups[4].Value;
        if (tables.Imc(kind, set) is null) continue;
        var src = new Wardrobe.Contracts.GameData.EquipmentModel(0, "src", slot, set, 1);
        var tgt = new Wardrobe.Contracts.GameData.EquipmentModel(0, "tgt", slot, set == 1 ? 2 : 1, 1);
        var keys = (c.DefaultSelections ?? new Dictionary<string, IReadOnlyList<string>>()).SelectMany(kv => kv.Value.Select(o => $"{kv.Key}/{o}")).ToList();
        var plan = Wardrobe.Core.Reassignment.ReassignmentPlanner.Plan(new(c.Mod, src, tgt, keys), c, tables, rel =>
        {
            var full = Path.Combine(dir, rel.Replace("\\", "/"));
            return File.Exists(full) ? File.ReadAllBytes(full) : null;
        });
        planned++; if (plan.CanApply) ok++;
        if (plan.CanApply && packaged < 5)
        {
            var outDir = Path.Combine(Path.GetTempPath(), "wardrobe-pmp-check");
            var pmp = Wardrobe.Core.Reassignment.DerivedModPackage.Write(plan, dir, new("check", "a", "d", "1", null, []), Path.Combine(outDir, $"{packaged}.pmp"));
            using (var zip = System.IO.Compression.ZipFile.OpenRead(pmp.Path))
            {
                using var ms = new MemoryStream(); zip.GetEntry("meta.json").Open().CopyTo(ms);
                var all = Wardrobe.Core.Formats.Penumbra.PenumbraContentsReader.Parse(ms.ToArray(), c.Mod).Options; var back = all[^1];
                var srcFolder = Wardrobe.Core.Reassignment.GearPaths.Folder(kind, set) + "/";
                var leftover = all.Take(all.Count - 1).SelectMany(o => o.Redirects).Count(r => { var g = r.GamePath.ToLowerInvariant().Replace("\\", "/"); return g.StartsWith(srcFolder) && (g.EndsWith($"_{slot}.mdl") || g.Contains($"{kind}{set:0000}_{slot}_")); });
                var leftoverMeta = all.Take(all.Count - 1).SelectMany(o => o.Manipulations ?? []).Count(m => m.Contains($"\"SetId\":{set},") && m.Contains($"\"{Wardrobe.Core.Reassignment.PenumbraMeta.SlotName(slot)}\""));
                Console.WriteLine($"MOVE {Path.GetFileName(dir)} [{kind}{set:0000} {slot}]: removed {pmp.RemovedFromOriginal}, source-item files left {leftover}, source metadata left {leftoverMeta}, moved option files {back.Redirects.Count}");
                if (all.Count != c.Options.Count + 1 || leftover > 0) packageBad++;
                var missing = back.Redirects.Count(r => r.Kind == Wardrobe.Contracts.Engine.RedirectKind.File && zip.GetEntry(r.Target.Replace("\\", "/")) is null);
                if (back.Redirects.Count != plan.Files.Count || missing > 0 || back.Manipulations.Count != plan.Meta.Count) packageBad++;
                if (Environment.GetEnvironmentVariable("WARDROBE_DETAIL") == "1") Console.WriteLine($"PKG {Path.GetFileName(dir)}: opts {all.Count} vs {c.Options.Count}+1, redirects {back.Redirects.Count}/{plan.Files.Count}, missing {missing}, meta {back.Manipulations.Count}/{plan.Meta.Count}, perOption {string.Join(",", all.Take(c.Options.Count).Zip(c.Options).Where(p => p.First.Redirects.Count != p.Second.Redirects.Count).Select(p => p.Second.Key + ":" + p.First.Redirects.Count + "/" + p.Second.Redirects.Count).Take(3))}");
                packageBytes += pmp.Bytes;
            }
            packaged++;
            if (packaged == 5) Directory.Delete(outDir, true);
        }
        files += plan.Files.Count; metaCount += plan.Meta.Count;
        foreach (var b in plan.Blockers) blockers[Shape(b)] = blockers.GetValueOrDefault(Shape(b)) + 1;
        if (Environment.GetEnvironmentVariable("WARDROBE_DETAIL") == "1")
            foreach (var x in plan.Blockers.Concat(plan.Warnings.Where(w => w.Contains("neither"))))
            {
                var mods = c.Options.SelectMany(o => o.Redirects).Where(r => r.GamePath.ToLowerInvariant().Contains($"{kind}{set:0000}/model/")).Select(r => r.GamePath).Distinct().Take(4);
                Console.WriteLine($"DETAIL {Path.GetFileName(dir)} [{src.SlotCode} {set}] {x} | models: {string.Join(", ", mods)} | opts {string.Join(",", keys)} | eqdp manips {c.Options.Sum(o => o.ManipulationCounts.GetValueOrDefault("Eqdp"))}");
            }
        foreach (var w in plan.Warnings) warnings[Shape(w)] = warnings.GetValueOrDefault(Shape(w)) + 1;
        foreach (var f in plan.Files)
        {
            if (f.Source is Wardrobe.Core.Reassignment.PlannedSource.GameFile or Wardrobe.Core.Reassignment.PlannedSource.EditedGameFile && !Exists(f.From)) missingGame++;
            if (f.Data is { } d)
            {
                try { if (f.GamePath.EndsWith(".mdl")) MdlStrings.Materials(d); else MtrlStrings.Textures(d); if (d.Length == 0) badEdit++; }
                catch { badEdit++; }
            }
        }
    }

    Console.WriteLine($"Reassignment: {planned} mods planned, {ok} possible, {files} files, {metaCount} metadata; game sources missing {missingGame}, edited files unreadable {badEdit}");
    Console.WriteLine($"Permanent copies: {packaged} written and read back, {packageBad} inconsistent, {packageBytes / 1048576.0:0.0} MB of files");
    foreach (var kv in blockers.OrderByDescending(k => k.Value).Take(8)) Console.WriteLine($"  blocked {kv.Value}x {kv.Key}");
    foreach (var kv in warnings.OrderByDescending(k => k.Value).Take(8)) Console.WriteLine($"  warning {kv.Value}x {kv.Key}");
}

sealed class LuminaFiles(GameData game) : Wardrobe.Contracts.GameData.IGameFileSource
{
    public byte[] Read(string gamePath) { try { return game.GetFile(gamePath)?.Data; } catch { return null; } }
    public bool Exists(string gamePath) => game.FileExists(gamePath);
}
