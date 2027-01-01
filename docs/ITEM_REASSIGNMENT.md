# Item reassignment ("Change and Wear") — research and design

Research done 2026-12-01. Steps 1 (readers and name editor), 2 (planner and preview) 3 (temporary-mod delivery, "Change and Wear", applied and resolve-checked in game) and 4 (permanent copy as a .pmp) are built. Facts are marked with where they were checked;
anything marked **to verify** must be confirmed in game before code relies on it.

## What "moving a mod to another item" really means

A gear mod replaces files of one **model**: `chara/equipment/e{set}/…` (or `a{set}` for accessories) for one slot.
To show it on another item, the target item's model paths must load the source mod's content, and the game
metadata for the target must match what the source needs. No Penumbra setting does this: it is new file redirects
plus new metadata.

### Files (checked on the user's mods, read-only)
- **Model** `chara/equipment/e{set}/model/c{race}e{set}_{slot}.mdl`, one per race the mod supports.
  Its string block lists material names such as `/mt_c0201e6098_top_a.mtrl` and skin materials such as
  `/mt_c0201b0001_bibo.mtrl` (seen in two real mods). Attributes (`atr_nek`, …) and bone names are in the same block.
- **Material** `chara/equipment/e{set}/material/v{materialId:0000}/mt_c{race}e{set}_{slot}_{x}.mtrl`.
  Its string block holds **full game paths** of textures, e.g. `chara/equipment/e6098/texture/v01_c0201e6098_top_n.tex`
  (seen in two real mods), plus the shader package name.
- The **material folder** used for an item comes from the item's IMC entry (`MaterialId` of its variant), not the item variant itself.

### How Penumbra's own Item Swap does it (read for behaviour only; Penumbra has no license, nothing copied)
Source: `Penumbra/Mods/ItemSwap/EquipmentSwap.cs` (branch `testing`, read 2026-12-01).
- Same slot only for item swaps; cross-slot is a separate, rarer "type swap".
- For the target: copies the source's **EQP** entry (what the item hides; body also pulls leg/head/hand entries, legs pull feet),
  **GMP** (visor, head only), per gender/race **EQDP** (whether that race has its own model) and **EST** (head/body skeleton),
  and an **IMC** entry per variant (material id, decal, VFX, attribute mask), plus the mod's Atr/Shp entries for that model.
- Model file: redirected; material names inside it are **rewritten** to the target set (same-length id replacement), and
  attributes are fixed for cross-slot.
- Material file: placed in the target's material folder; texture paths inside it are rewritten to new, unique paths
  (Penumbra adds a hash suffix), so the swap does not change any other item's textures.
- Penumbra itself already offers this in its UI (Advanced Editing → Item Swap → create a new mod or option).

### What Lumina (bundled with Dalamud) gives us (reflection of the shipped Lumina.dll, 2026-12-01)
- `ImcFile` (read): variants, material id, attribute mask, VFX, decal.
- `MdlFile` and `MtrlFile` (read): headers, `MaterialNameOffsets`, `Strings` block, texture offsets.
- **No writers**, and **no EQP/EQDP/EST/GMP readers**. Those files are simple tables; Wardrobe needs its own readers
  (verified against game data with tests) and a small, structured string-block writer for .mdl/.mtrl.

### Penumbra API surface for delivering a reassignment (Penumbra.Api 5.19.2 XML docs + source)
- `AddTemporaryMod(tag, collectionId, Dictionary<gamePath, fullPathOrGamePath>, manipString, priority)` and
  `RemoveTemporaryMod(tag, collectionId, priority)`: a mod that exists only in memory, for **one collection**,
  pointing at **any file on disk**. `manipString` = Base64 of GZip of `[version byte][data]`; version 0 data is the same JSON
  array of manipulations that `meta.json` uses (read in `MetaApi.ConvertManips`, 2026-12-01). Empty string = no metadata.
- `InstallMod(path)`: imports a `.pmp`. A `.pmp` is a zip with a FileVersion 4 `meta.json` (DefaultData + Groups) and the
  files (checked on a real download).
- No IPC edits a mod's file mappings or "changed items" (`API_COMPATIBILITY.md`).
- Metadata shapes in `meta.json`, from the user's library: `Eqp {SetId, Slot, Entry}`, `Eqdp {Gender, Race, SetId, Slot, Entry}`,
  `Imc {ObjectType, PrimaryId, Variant, EquipSlot, Entry{MaterialId, DecalId, VfxId, MaterialAnimationId, AttributeMask, SoundId}}`,
  `Est {Gender, Race, SetId, Slot, Entry}`, `Gmp {SetId, Entry{…}}`, `Atr`, `Shp`, `Rsp`, `GlobalEqp`. Counts in the library:
  Eqdp 1144, Imc 731, Atr 703, Est 561, Shp 330, Eqp 170, Rsp 60, GlobalEqp 9, Gmp 8. **No mod in the library uses FileSwaps.**

### Licences of other implementations
- Penumbra and Penumbra.GameData: **no licence** → behaviour reference only.
- TexTools (xivModdingFramework): **GPL-3.0** → not copied either (would force Wardrobe's licence).

## Step 1 built (2026-12-01): game-file readers and the model/material name editor

`Wardrobe.Core.GameFiles` (no game or Dalamud dependency; works on bytes):
- `EqpTable` (EQP and GMP), `EqdpTable`, `EstTable`, `ImcTable`, `MdlStrings`, `MtrlStrings`.
- Layouts as found in the real game files (several differ from what was assumed before checking):
  - EQP/GMP: no separate header; **entry 0 is the block mask**; 160 sets per block; 8-byte entries.
    Slot bits: body 0–15, legs 16–23, hands 24–31, feet 32–39, head 40–63 (all 170 Eqp entries in the user's mods fit these).
  - EQDP: u16 id, u16 block size (64), u16 block count, u16 block offsets, **data right after the header** (not at byte 512;
    the file is padded at the end). 2 bits per slot: bit 0 material, bit 1 model.
  - EST: u32 count, count × (u16 **set**, u16 gender-race), then count × u16 skeleton.
  - IMC: u16 variant count, u16 part mask, then default + variants, 6-byte entries; parts stored only for mask bits.
  - MDL: string block after the 0x44 header and 136-byte vertex declarations (versions 5 and 6).
  - MTRL: 16-byte header, 4-byte texture/uv/colour-set entries, then the string table (version 0x01030000).
- **A model can use another race's materials**: the Viera (c0201) model of e0797 names `mt_c0101e0797_top_a.mtrl`.
  The editor therefore replaces only the gear set id, never the race code.
- Editing is **same-length only**, inside parsed strings: material names in the .mdl string block (`e0797` → `e0120`) and texture
  paths of that set in the .mtrl (folder and file name). No offset in either file changes. Penumbra instead appends a hash to
  texture names; Wardrobe uses the target set's own texture names, which is safe because the reassignment replaces the target
  model as a whole (every variant of it uses the new model). Skin, custom and other sets' paths are never changed.

Verified with `tools/GameFileCheck` (read-only, installed game via Dalamud's Lumina + the user's library):
- IMC: 1620 equipment sets, 50,335 entries identical to Lumina's `ImcFile`.
- EQDP model bit vs. the race's model file existing: c0201 8094/8100, c0101 8074/8100, c1801 8100/8100.
- EST: skeleton file exists for 7123 of 7171 head and 537 of 590 body entries.
- EQP non-zero for 1617 of 1620 sets; GMP entries for 256 sets.
- Model material names and material texture paths identical to Lumina's `MdlFile`/`MtrlFile` on every sampled game file;
  every edit changed only the expected bytes.
- All 3349 models and 2123 materials in the user's mod library read without error.

## Step 2 built (2026-12-01): same-slot planner and preview

`Wardrobe.Core.Reassignment`: `ReassignmentPlanner` (pure), `GameTables` (game tables read on demand via `IGameFileSource`, which the
plugin implements with Dalamud's `IDataManager.GetFile`/`FileExists`, i.e. the unmodded game files), `PenumbraMeta` (meta.json
manipulation names and shapes, read from and written like the user's library), `ReassignmentService` (reads the mod's definition and
files with shared read access through the engine's new read-only `GetFolderAsync`, uses the local player's option selection).
UI: inspector → "Change item…" window: source item, searchable target list (same slot), plan.

What the planner does (decisions made while building, beyond the design below):
- **Races follow the source**: for each of the 18 playable gender-races the target gets the source's EQDP bits (mod manipulation if the
  selected options have one, else the game's). A race with an own model uses the mod's model (material names retargeted) or, when the mod
  has none for it, the game's source model by game path (unchanged). Races that borrow another race's model keep borrowing.
- **Materials**: the target variant gets the source variant's IMC entry (so its material id). Materials named in each planned model
  are placed in every material folder the target's variants use, so all items on the target model look the same (they share the model).
  The source counterpart is the mod's file if it provides it, else the game's; only texture paths the mod provides are retargeted.
- **Textures** the mod provides in the source folder go to the retargeted path; other mod textures a material uses are carried at their
  own path; game textures stay referenced as they are (no copy).
- **Metadata**: EQP (slot bits), EST (head/body), IMC (target variant), EQDP (per race) — only where source and target differ. GMP is
  copied only from the mod's own manipulation; when only the game's values differ the plan warns (the GMP entry layout is not verified).
  Atr/Shp manipulations and file swaps are not carried (warning). Effect files are moved (warning: internal paths unchanged).
- Rings are refused (two slots); different slots and the same model are refused.

Checked on real data (`tools/GameFileCheck`, read-only, each mod's first gear model → set 1 of that slot, variant 1, default options):
142 mods planned, 124 possible, 15,034 planned files, 1,645 metadata entries; every game file a plan points at exists and every
edited file re-reads. The 18 refusals: models only in options that are off by default (Multi groups with nothing selected), set 0
(smallclothes), NPC-only race models, and one mod whose files are missing on disk. The 12 "material in neither" warnings come from
the check forcing variant 1; the window uses the item's real variant.

## Step 3 built (2026-12-01): temporary-mod delivery and "Change and Wear"

- Engine facet `ITemporaryModService` (capability `TemporaryMods`): Penumbra's `AddTemporaryMod` / `RemoveTemporaryMod` for one collection.
- `ReassignmentService.ApplyAsync` re-plans with the current files, saves the row (schema v12), builds the redirect map with
  `ReassignmentPackage` (mod files by absolute path in place; edited models/materials written to `<plugin config>/reassignments/<id>/`;
  game files by game path), encodes the metadata (`PenumbraMeta.ManipulationString`, version 0), registers tag
  "Wardrobe item change #<id>" at temporary priority 99 in the local player's collection, redraws, then asks Penumbra with `ResolvePath`
  what up to 60 planned models/materials resolve to and reports "all N resolve to the new files" or how many do not (with examples).
  If Penumbra refuses, nothing is saved and Wardrobe's files are deleted.
- "Change and Wear": the same, then Glamourer's current look is saved and the target item is set with `SetItem` (dyes kept).
  Remove restores that look (this session only; after a restart Remove only removes the change).
- Re-apply: on every engine connect (Penumbra start/restart) saved rows are planned again with the saved option selection. A row
  whose mod definition fingerprint changed is **not** applied and is shown as "mod changed" until the user re-applies or removes it.
- Unloading Wardrobe removes its temporary mods (framework thread, synchronous IPC); loading re-applies them.
- UI: "Change item" window: Apply, Change and Wear, and "Item changes in effect" with state, check result (tooltip lists paths
  that do not resolve) and Remove.

To see in game (step 3 is not verified there yet):
- [x] Penumbra accepts the manipulation string (no InvalidManipulation) — 2026-12-01, 5 manipulations. [ ] The target item looks like the mod.
- [x] The resolve check reports all files resolving to the new ones — 60 of 60, 2026-12-01.
- [ ] Absolute paths into the mod folder and game-path swaps load.
- [ ] After a Penumbra reload the change comes back; after unloading Wardrobe it is gone.

## Sync plugins (found in game 2026-12-01)

A temporary change shows on your own client but **not to others through Mare-based sync plugins** (user report, LightlessSync and
MareSempiterne installed). LightlessClient source (master, read 2026-12-01 for behaviour only): it captures the player through
Penumbra's `GetGameObjectResourcePaths` and `GetPlayerMetaManipulations`, and `FileCacheManager.CreateFileEntry` only accepts
files under Penumbra's mod directory (or the client's own cache folder); other files are not indexed, so they cannot be uploaded.
Wardrobe's edited models/materials live in Wardrobe's config folder (it never writes to Penumbra's mod folder), so receivers get the
vanilla model of the target and the item looks vanilla. How these clients treat game-path swaps was not read.
Consequence: the temporary change is **client-side only**; the permanent copy (step 4), installed by Penumbra into its mod folder,
is the way to make a change visible through sync.

"Wear for everyone" (2026-12-01, user approved turning the installed copy on): removes a temporary change of the same mod and items
(temporary mods win over regular ones), saves and installs the copy (`PrepareForEveryoneAsync` waits up to 2 minutes for Penumbra to
list it, matched by name, else the single new mod), then the UI calls Smart Priority's Wear: the copy is turned on with the usual
plan and confirmation and the item is put on with Glamourer. The original mod is not changed. Not verified in game yet: that the sync
plugin then shows it to others.

## Step 4 built (2026-12-01): permanent copy (derived mod package)

**Changed later the same day (user request): the copy is the whole mod.** `DerivedModPackage.Write` now copies every file of the
source mod (except Penumbra's `*.bak` backups) under its own relative path, keeps its `meta.json` (all option groups, default data,
metadata) and adds one Multi group "Wardrobe: <target item>" with a single option "Show on <target item>", on by default, holding the
reassignment's files, file swaps and manipulations; the `Identifier` gets a new GUID. Name "<mod> (+ <target item>)". Paths are
written with the file's own capitalisation (one real mod's meta.json spelled 3 paths differently). FileVersion below 4 is refused.
"Wear for everyone" then copies the original's option choices to the copy and turns the Wardrobe group on.
**Then made a move (user report, 2026-12-01: the copy still listed the old item in Penumbra's Changed Items and conflicted with another
mod on it):** before the Wardrobe group is added, the source item is removed from the default data, every Single/Multi option and every
Combining container: redirects and swaps in the source item's folder for its model (`…_{slot}.mdl`), materials and textures (names
containing `{e|a}{set}_{slot}_`) and every source-folder file the plan used (except effects, and materials and textures the mod's other pieces also use), plus Eqp/Eqdp/Imc for that set and slot, Est (head/body) and
Gmp (head). Paths outside the item's folder (often shared, e.g. body textures) are kept. Imc option groups are not edited: the moved item
keeps the parts that were ticked when it was made (2027-01-01: worked out from the group, see `ImcGroupEntries`). Name
"<mod> (on <target item>)". Checked on 5 real mods: 5–40 entries removed each, nothing of the source item left, moved option complete.
Checked: unit test (original groups and files intact, group on by default, backups skipped) and 5 real mods written and read back,
0 inconsistent (≈500 MB of files). The description below is the first, item-only version.


- `DerivedModPackage.Write`: a .pmp (zip) with a FileVersion 4 `meta.json` (Name "<mod> on <target item>", the original author,
  a description naming the source mod and that its files belong to its author, original version/website/tags + "Wardrobe item change",
  `DefaultData` with Files / FileSwaps / Manipulations, no groups) — the layout of a real downloaded .pmp and of the user's library.
  Mod files are copied under their original relative paths; edited models/materials under `wardrobe/`; game files are FileSwaps
  (never copied). Written to `<plugin config>/exports/` (not Downloads, which the download watcher imports from), via a `.partial`
  file that is renamed when complete.
- "Save as new mod" writes it; "Save and import into Penumbra" also calls `InstallMod`. Penumbra installs it disabled; Wardrobe never
  turns it on. Size (files before compression) is shown in the buttons' tooltip before saving.
- Checked: unit test reads the package back with `PenumbraContentsReader` (verified on the user's 403 mods); real data: 15 packages
  from the user's mods written and read back, every redirect present, 0 inconsistent (≈1.2 GB of files in total: copies include
  the mod's textures, hence the size warning).
- [ ] To see in game: Penumbra imports the package and the new mod, turned on (with the original off), looks like the change.

## Design

### Two ways to deliver, user's choice per reassignment
1. **Collection-local (default): temporary mod.** Wardrobe builds the redirect map (target game paths → the source mod's
   *own files on disk*, plus Wardrobe-written edited .mdl/.mtrl in Wardrobe's config folder) and the metadata, and registers
   it with `AddTemporaryMod` for the chosen collection. No copies of textures, nothing written to Penumbra's folders, the
   original mod is untouched, other collections are untouched. Cost: temporary mods vanish when Penumbra restarts, so
   Wardrobe re-applies saved reassignments when the engine connects (and removes them on request or when the source mod changes).
2. **Permanent copy: derived mod package.** The same plan written as a `.pmp` (FileVersion 4 `meta.json` + files, new name,
   new folder) in Wardrobe's staging folder and imported with `InstallMod`; it arrives disabled, like every import.
   Visible in Penumbra and shareable, but duplicates files (size shown first).

### Planning (pure, testable) — `ItemReassignmentService`
Input: source mod + selected options, source item (slot, set, variant), target item, game data (items, IMC, EQP/EQDP/EST/GMP).
1. Validate: same slot (cross-slot = experimental, off by default); both models exist; which races the source mod has models for
   (from its file list) vs. the target's EQDP; body-framework/skin materials (`b0001` names) are left pointing at the body.
2. Map every active source path for that model to the target: models per race, materials into the target's material folder
   (target IMC material id), textures to unique target paths; avfx/decal from the source IMC entry.
3. Edits: .mdl material names (same-length set id replacement inside the parsed string block only), .mtrl texture paths
   (inside the parsed string block; new length handled by rebuilding the block and its offsets). Never byte-replace whole files.
4. Metadata for the target: EQP, GMP, EQDP per race, EST, IMC per variant, Atr/Shp of that model — from the source mod's own
   manipulations when it has them, else the game's defaults for the source set.
5. Preview: target item, paths added, files edited, metadata, conflicts the target model already has (Items tab, Gear /
   Smart Priority data), items sharing the target model (they change too), reservations, profiles affected, reversibility.
6. Validate the result in game: after applying, resolve the target's model/material paths through Penumbra and report what
   actually resolves. Never claim it worked without that.

### "Change and Wear"
Plan → apply (temporary mod or derived mod) → Smart Priority for the derived/temporary mod → Glamourer `SetItem` the target
item (keeps dyes) → redraw → verify → record one transaction that undoes all of it (remove temp mod / leave the derived mod
disabled, restore Glamourer state, undo priority).

### Storage (later migration)
`item_associations` (source mod + fingerprint, source item/model, target item/model, scope: collection/profile/outfit,
delivery: temporary/derived, derived mod folder, created), `reassignment_history`. The source mod's analysis fingerprint is
kept so a changed source mod is detected and the association is re-validated before it is re-applied; it is never silently dropped.

## To verify in game before building on it
- [ ] The game builds an equipment material path as `chara/equipment/e{item set}/material/v{IMC material id}/` + the name stored
      in the .mdl (Penumbra's swap code relies on it; confirm with Penumbra's resource tree on a swapped item).
- [ ] (step 3 checks this when applying) `AddTemporaryMod` accepts absolute paths into another mod's folder and they load (the API doc says "redirections";
      Penumbra's temporary mods are what Mare/Glamourer-style plugins use).
- [ ] Temporary mods survive a redraw and zone change, and are gone after a Penumbra reload (so re-apply is needed).
- [ ] (step 3 checks this when applying) A manipulation string built as GZip(Base64([0] + meta.json-style JSON)) is accepted (`InvalidManipulation` otherwise).

## Build order (proposal)
1. Readers for EQP/EQDP/EST/GMP from game data + IMC via Lumina; string-block reader/writer for .mdl/.mtrl with
   round-trip tests on real files (byte-identical when nothing changes).
2. Planner for same-slot gear (no accessories with two ring slots at first), preview UI in the inspector ("Change item…").
3. Temporary-mod delivery + re-apply on connect + verification; then "Change and Wear".
4. Derived `.pmp` delivery.
5. Accessories (rings both sides), then cross-slot as an experiment.
