# Progress

## 2026-12-20 — Maintenance cleanup (branch `maintenance/cleanup-2026-12`)

### Done
- Phase 1: the startup steps after the database (download watcher, import queue, Smart Priority settings, profiles, outfits,
  automation) each have their own try/catch and log message (`StartupSteps` in Core), same order, still off the framework thread.
  One failing step no longer stops the others. 2 new tests (`StartupStepsTests`). Debug build clean, 533 tests, 528 passed, 5 skipped.
- Phase 2: after a schema-upgrade backup, `WardrobeDatabase.PruneBackups` keeps the newest 3 of this database's backups (by the time
  in the name `wardrobe.db.<label>.<yyyyMMdd-HHmmss>.bak`) and deletes older ones; the one just made is never deleted, other files are
  never touched, a file that can't be deleted is left. Count is the constructor parameter `backupsToKeep` (default 3). The first
  upgrade after this ships will remove older backups from existing installs. 5 new tests (`BackupPruningTests`). Debug build clean,
  538 tests, 533 passed, 5 skipped.
- Phase 3: the ~90 registrations in `Plugin`'s constructor moved unchanged into `ServiceRegistration` (Wardrobe.Plugin):
  `AddWardrobeEngine`, `…Library`, `…Imports`, `…Priority`, `…Equipment`, `…Reassignment`, `…Outfits`, `…Automation`, `…Imaging`,
  `…Ui`. Checked by diffing the whitespace-normalised registration statements before and after: 91 = 91, identical, no duplicate
  service types (so grouping can't change which registration wins). Same singletons, factories and paths; `ValidateOnBuild` and
  `ValidateScopes` kept. No test can build the provider without Dalamud (it needs Dalamud's services), so `ValidateOnBuild` only runs
  in game. Debug build clean, 538 tests, 533 passed, 5 skipped.

### Not verified yet (needs the game)
- [ ] Plugin loads (the service provider's `ValidateOnBuild` passes with the split registrations) and the log shows no new startup
  warnings (startup order unchanged).

## 2026-12-15 — Outranked eye mods stay on

### Done
- Reported in game: Nebula Eyes, Aurora Iris and "My custom eyes rework" still switched off. The game was still on 1.0.0.6 (Aurora fix
  not installed). Ran the production planner on the user's outfits and collection: on current code only "My custom eyes rework" was
  still switched off (same iris material as Blind Eye, priority 1 vs 10). No outfit's plan switches Nebula off. Mods that lose every
  shared file to the outfit now stay on. Audit #20. New test fails on the old code. Build clean, 531 tests, 526 passed, 5 skipped.

### Not verified yet (needs the game)
- [ ] On the new build, wear "Everyday": Nebula, Aurora Iris and My custom eyes rework all stay on.
- [ ] Find what switched Nebula off (not the outfit planner on any saved outfit).

## 2026-12-15 — Eye mods' shader frameworks

### Done
- Reported in game: eye mods not kept. Library check: the eye mods were saved, but their Iris Framework shader mods never were, and
  wearing switched Aurora Iris off (same iris material as Blind Eye). Shaders are now required dependencies and never switched off.
  Audit #19. 2 new tests fail on the old code. Build clean, 530 tests, 525 passed, 5 skipped.

### Not verified yet (needs the game)
- [ ] Wear "Everyday": Aurora Iris stays on and the eyes look right; a new save lists the Iris Framework mods under Required dependencies.

## 2026-12-10 — Automation on login

### Done
- Reported in game: on login the outfit stayed as it was; the Automation window said the Ninja outfit "no longer exists". Cause: the
  outfit list was read only when the Outfits tab was first opened. Now read at startup, and automation re-reads it before giving up.
  Audit #18. New test fails on the old code. Build clean, 528 tests, 523 passed, 5 skipped.

### Not verified yet (needs the game)
- [ ] Log in without opening Wardrobe: the job's outfit goes on.

## 2026-12-09 — Audit of 1.0.0.4

### Done
- Variant switch while worn confirmed in game by the user. Audited the change (`docs/AUDIT.md`): fixed #16 (Manage Variants mark),
  accepted #17 (older families keep their stored choice). 1 new test. Build clean, 527 tests, 522 passed, 5 skipped.

## 2026-12-09 — Variant dropdown didn't switch while a variant was worn

### Done
- Reported in game: choosing another variant did nothing. Cause: the card showed the worn variant before the chosen one. Order is now
  chosen → worn → default; new families start with no choice. Audit #15. New test fails on the old code. Build clean, 526 tests,
  521 passed, 5 skipped.

### Not verified yet (needs the game)
- [x] Switching variants on a card while wearing one of them (confirmed 2026-12-09).

## 2026-12-07 — Open audit findings 9–14 fixed

### Done
- Delete Whole Family limited to the current profile's variants (card popup and Manage Variants); variant stars count for the family card;
  orphan masks and replaced Studio backgrounds cleaned up; family changes wait for the load; settings writes ordered per key in
  `SqliteImportStore`. Details in `docs/AUDIT.md`. 3 new tests, each fails on the old code. Build clean, 525 tests, 520 passed, 5 skipped.

### Not verified yet (needs the game)
- [ ] Delete Whole Family note with a mixed-profile family; Manage Variants profile marks; star toggle on a family card.
- [ ] Replacing a Studio background image removes the old file; closing Studio discards unsaved preset edits.

## 2026-12-07 — Audit of 1.0.0.x

### Done
- Audited background removal, Studio, variants and the 1.0.0.1 UI changes; log in `docs/AUDIT.md`. Fixed 8 findings (2 Medium: lost
  "Add Variant from Current Look" race, out-of-order settings writes; 6 Low). 2 new tests that fail on the old code. Build clean,
  522 tests, 517 passed, 5 skipped. 6 Low findings left open with reasons.

### Not verified yet (needs the game)
- [ ] Cancel during background removal ends quietly; Standardize Portraits Undo after reopening the Studio window.

## 2026-12-06 — Variant dropdown as card name; toolbar wrapping

### Done
- Family cards: the variant combo spans the card and replaces the name label (preview = chosen variant's name, family name in the tooltip).
- Outfits toolbar: `Flow()` puts each item on the same line only if it fits, else on the next line. Build clean, 515 passed / 5 skipped.

### Not verified yet (needs the game)
- [ ] Card dropdown and toolbar wrapping at small window widths.

## 2026-12-06 — Background removal, Wardrobe Studio, outfit variants

### Done
- **Background removal** (approved: ONNX Runtime DirectML 1.24.4 with CPU fallback; ISNet anime model downloaded on first use with consent,
  pinned revision + SHA-256). New project `Wardrobe.Segmentation` (`OnnxSegmenter`: lazy session, unloaded after 90 s idle, natives loaded by
  full path, telemetry off). Core `Imaging`: `MaskOps` (refine, feather, strokes, cutout with colour decontamination, measure),
  `CharacterCutout` (whole-picture pass, centre pass for wide scenes, closer pass; keeps the main character's regions), `ModelDownloader`.
  The mask is stored next to the original (`PictureEdit.Mask`); the shown picture becomes a PNG with alpha. Player's on-screen position
  (WorldToScreen) is the hint for new screenshots, the saved crop for existing ones.
- Capture panel "Background mode" (Original / No background / Studio), Auto-center, Refine edges, Ground shadow. Editor section with
  consent + download progress, progress/cancel, before view, sensitivity, feather, decontamination, restore/erase brushes, undo/redo/reset.
  Right-click "Remove Background…" on cards and a button in Edit Outfit.
- **Wardrobe Studio**: `StudioLayout` (framing, alignment, uniform / preserve-relative scaling, warnings), `StudioService` (8 built-in
  presets, custom presets, outfit → category → profile → default), `StudioPainter` (render-time compositing: solid/linear/radial/image
  backgrounds, vignette, soft shadow, border). Gallery cards with a measured character use it. `StudioWindow`: preset list and editor,
  assignment to categories/profiles, live preview + mini gallery + before view, per-outfit framing (Apply/Cancel), Standardize Portraits
  (`PortraitBatch`: scope, untick list, progress, cancel, per-picture errors, Undo/Keep).
- **Outfit variants**: `OutfitFamilies` (settings key `outfits.families`; outfits unchanged, so existing ones stay standalone; one family per
  outfit, no nesting; ids of deleted outfits pruned; default/selection always valid), `Group` (one card per family, search/category over all
  variants, worn variant shown), name `Suggest`ions. Card dropdown, picture-menu actions, family-aware delete, Group variants toggle,
  `ManageVariantsWindow` (rename, drag/arrow reorder, default, edit, duplicate, add existing, make standalone, delete, ungroup).
  `OutfitDeleter` shares the delete path (automation first, unused pictures, family prune).
- Tests: `StudioTests` (mask ops, layout, presets) and `OutfitFamilyTests` (9). Build clean (Debug and Release); 520 tests, 515 passed,
  5 skipped. Release zip 36.9 MB (ONNX Runtime + DirectML natives).

### Verified outside the game
- The model runs through ONNX Runtime + DirectML on this PC's GPU (test harness on real screenshots): ~7 s first start, 0.08–1 s per picture.

### Not verified yet (needs the game)
- [ ] The plugin loads with the new natives; model download, removal and Apply from the editor in game.
- [ ] Transparent PNGs keep alpha through Dalamud's saver (read from Dalamud's source, not seen at runtime).
- [ ] Player on-screen hint (WorldToScreen) points at the character, also in GPose.
- [ ] Studio cards, Studio window, Standardize Portraits and Undo.
- [ ] Variant dropdown, picture-menu actions, Manage Variants (drag reorder), family delete choices, Add Variant from Current Look.

### Known limitations
- Busy scenes without a hint (an imported screenshot with no crop) can keep parts of the background; crop closer and remove again.
- Studio draws only pictures whose background was removed (others look as before). Framing presets use adult body proportions.
- No multi-select in the gallery: Standardize Portraits uses scope + an untick list instead of "selected outfits".
- A variant's Studio preset falls back to the family's category (there is no separate family-level preset).
- Native character-only rendering and chroma key were not built (they need render hooks; separate approval).

## 2026-12-06 — Idle mods in outfits

### Done
- `AppearanceDetector.FromCharacter`: enabled mods that own no loaded file but whose active paths include animation files are added as
  Inferred with `AppearanceCategory.Animations` (Penumbra's character resource list has no .pap/.tmb files, so idle mods were never found).
  They are only picked when "Animations & poses" is ticked (off in every preset except Select All).
- Save Outfit, add by hand: a mod whose primary library category is under `animations` is grouped as Animations when its name gives no hint.
- `OutfitPlanner.Plan`: a snapshot that captured Animations treats them like the physical parts, so other enabled mods changing the same
  animation files are offered to be switched off. 1 new test (2 cases). Detector change has no unit test (needs Smart Priority's stored
  contents); build clean, 491 passed / 5 skipped.

### Not verified yet (needs the game)
- [ ] An enabled idle mod appears under "Animations & poses" in Save Outfit and is switched on when the outfit is worn.

## 2026-12-06 — Custom library categories; automation job picker layout

### Done
- Custom categories: `ILibraryStore.AddUserCategoryAsync` / `DeleteUserCategoryAsync` (rows with `is_builtin = 0`; delete removes user-made
  descendants and their `user_category_edits`, never built-in rows). `Core/Library/CustomCategories` validates names (unique among
  siblings, max 60) and makes path keys with a `u-` prefix (`clothing/tops/u-hoodies`); `Taxonomy.SelfAndAncestors` falls back to the key
  path for keys not in the built-in list, so counts and filters include them. `NavNode.CategoryKey` marks entries backed by one category.
  Sidebar: "+ New category" below Categories, right-click "New category inside …" and "Delete this category…" (user-made only); empty
  user-made categories are not hidden by "hide empty". 4 new tests.
- Automation job picker: checked the ClassJob sheet with Lumina (base classes, DoH, DoL and limited jobs are all classified and listed);
  they were below the fold of the job box. Group labels moved to a left column, chips 70 px, default window 720×820.
  Build clean; tests pass. Neither checked in game.

## 2026-12-05 — In-game changelog ("What's new")

### Done
- `docs/CHANGELOG.md` is embedded in Wardrobe.Core (`Wardrobe.CHANGELOG.md`); `Core/About/ReleaseNotes` parses the released sections
  (Unreleased is skipped) and picks those newer than the last version seen. `UI/WhatsNewWindow` opens once after an update (key
  `whatsnew.last_seen_version` in the settings store, checked after the database is ready); with nothing stored it shows only the current
  version. `/wardrobe changelog` shows all versions. Repaired double-encoded dashes, ellipses and arrows in older CHANGELOG sections.
  6 new tests. Build clean; tests pass. Not checked in game.

## 2026-12-05 — "Add new category" in Save Outfit

### Done
- `SaveOutfitWindow.DrawFields`: a text box and "Add category" button under the Category combo set the outfit's category (matching an
  existing name case-insensitively). Custom categories come from saved outfits (`OutfitService.Categories()`), so nothing new is stored.
  Build clean; tests pass. Not checked in game.

## 2026-12-05 — Scrolling tags list in the correction window

### Done
- `CorrectionWindow.DrawTags` draws the tag rows inside a bordered child (`##taglist`) sized to the rows, capped at the larger of 8 rows
  or a third of the remaining height; the new-tag box stays below it. Build clean; tests pass. Not checked in game.

## 2026-12-05 — Customize+ restore by template switching (no lock)

### Done
- The temporary profile made Customize+ lock the character ("affected by temporary profile set by external plugin"). Restore now uses
  `Profile.EnableTemplateByUniqueId` / `Profile.DisableTemplateByUniqueId` (Customize+ API 6.4, `(Guid profile, Guid template) → int ec`,
  read in upstream `CustomizePlusIpc.Profile.cs`; method names present in the installed 2.2.1.3 DLL) to tick the saved templates in the
  saved profile. Templates added later are left alone (and named); the temporary profile is only the fallback when the profile or a
  ticked template is gone. Wardrobe's own earlier temporary profile is removed first. Warns when the saved profile is not the one active
  on the character (`GetActiveProfileIdOnCharacter`); profiles are never switched on/off.
- Undo: `ExternalBefore.Templates` holds each switched template's previous state; `UndoRecords.Merge` keeps the earliest per template.
  Undo no longer calls `DeleteTemporaryProfileOnCharacter` unless Wardrobe set one (it could remove another plugin's).
- Tests: 4 new (switch + undo, fallback for deleted profile/template, temporary profile removal + inactive-profile warning, merge).
  484 total, 479 passed, 5 skipped.

### Not verified yet (needs the game)
- That Customize+ redraws the character immediately after a template switch, and that the lock message is gone.
- Switching templates is saved by Customize+ to its own profile file (like a click in its window); this is intended, since the user asked
  for the ticked template to change with the outfit.

## 2026-12-05 — Open in Penumbra, complete appearance capture, Customize+ and Simple Heels

### Done
- Navigation: `IEngineUi.OpenModAsync` (optional engine facet, capability `OpenModInUi`; the native engine can leave it out) implemented by
  PenumbraEngine with `OpenMainWindow(TabType.Mods, directory, name)`: by folder, then by name, else Penumbra's mod list and NotFound.
  `ModNavigationService` (Core) and `PenumbraLinks` (UI) give one button/menu item used in the mod panel, tile and list context menus,
  conflicts, Smart Priority results, Items and Equipment tabs, the outfit editor and missing mods in the Wear popup.
- Detection: `AppearanceDetector` reads the local player's loaded files (`GetPlayerResourcePaths`, object 0 only; capability
  `ReadLoadedResources`), attributes each file inside Penumbra's mod folder to its mod (Verified), adds enabled mods whose active files
  the character loads as game files (likely swaps) or that change racial scaling (Rsp) as Inferred. Without the list: active files of
  enabled mods (Inferred), gear-only mods only when Glamourer says they are worn. `AppearanceClassifier` maps game paths, metadata types
  and nail/teeth names to `AppearanceCategory`; body/skeleton/common-texture/custom-path-only mods are shared foundations.
- Snapshot: `OutfitSnapshot` gained Categories (null = legacy), BodyScale, Heels and Gaps; `OutfitMod` gained Appearance (parts,
  evidence, winning file count, sample paths, version from meta.json). Schema v17 adds `outfit_mods.appearance_json`; the snapshot JSON
  gained the new fields (older rows read as legacy).
- Planner: a complete snapshot offers to switch off enabled mods that change the same files as the outfit in a captured part (by file
  classification, not by name); other hair/body mods stay; foundations are never switched off and are named in a warning. Legacy
  outfits keep the old clothing-scope behaviour.
- Customize+ (`CustomizePlusBridge`, API 6.x, labels below): capture = active profile on object 0 → `Profile.GetByUniqueId` JSON
  (templates merged) plus names; restore = `SetTemporaryProfileOnCharacter`, removed with `DeleteTemporaryProfileOnCharacter`. Simple
  Heels (`SimpleHeelsBridge`, API 2.x): capture = `GetLocalPlayer`; restore = `RegisterPlayer(0, json)`, removed with
  `UnregisterPlayer(0)`. `ExternalAppearanceService` (Core) applies after the last redraw (no fixed delays), replaces Wardrobe's previous
  override instead of stacking, keeps "captured nothing" (applied as empty data) apart from "not captured" (left alone), remembers what
  was applied for Undo, and removes its overrides on unload.
- Apply: Undo records the external state; `UndoRecords.Merge` keeps the earliest per plugin (automation's "look from before");
  `RestoreCoreAsync` is shared by Undo and the rollback when an apply throws part-way; settings are read back after applying and
  mismatches reported.
- UI: Save/Edit Outfit has "Appearance capture" (presets, per-part checkboxes, detection status), "Captured appearance" (grouped by part,
  evidence badge, shared-framework note, include/exclude, add by hand, Open in Penumbra, Update from current, Recapture per part merging
  Glamourer customization through `LookFilter.MergeCustomize`), "Body scaling & heels" (include, summary, Recapture, Open, saved-profile
  status, gaps), a legacy banner with Upgrade Appearance Snapshot. Outfit cards: legacy marker and capture summary in the tooltip,
  "Upgrade Appearance Snapshot…" in the picture menu; the Wear popup lists Customize+/Simple Heels effects. Diagnostics: Appearance
  integrations. `/outfits` command; "NSFW" category.
- Sync: `LibrarySyncService.WatchCollection` checks the local player's collection every 5 s (Penumbra has no assignment event) and
  refreshes when it changed. Enabled state, priority, options, install/remove and renames were already followed through Penumbra's events.
- Tests: Core 437 (434 run, 3 opt-in skipped) and Database 43 (41 run, 2 skipped), all passing. New: classifier, detector (verified,
  foundations, per-preset filtering, fallback), planner (competing hair off, other hair and frameworks kept, legacy untouched),
  Customize+/Heels apply-replace-undo without stacking, captured zero vs not captured, unavailable plugins, unload cleanup, merged undo,
  JSON helpers, customization merge, navigation fallback, collection watch, store round-trip and legacy rows.

### Not verified yet (needs the game)
- Everything in this entry. In particular: what `GetPlayerResourcePaths` returns for a fully modded character (and in GPose, where the
  player is not object 0 and detection falls back to inference); whether an empty Customize+ temporary profile (`{"Bones":{}}`) shows the
  unscaled body or lets the user's own profile through; whether Simple Heels applies an assigned `{}` as no offset; timing of both after
  Penumbra's redraw.

### Limits
- Penumbra's API cannot pick the collection its window shows; Open in Penumbra says which collection Wardrobe uses.
- Customize+ returns a profile's templates merged; their separate order and priorities are not available. Temporary profiles do not
  survive a Customize+ reload.
- Simple Heels does not report whether the character config is switched off, nor offsets built into footwear models.
- Customize+ and Simple Heels change events only refresh availability; Wardrobe does not re-apply on its own.

## 2026-12-05 — In-game screenshots for outfits

### Done
- Capture method (investigated against the installed Dalamud 15 docs): `ITextureProvider.CreateFromImGuiViewportAsync` on the main viewport
  with `TakeBeforeImGuiRender`. It copies the game's own frame before any Dalamud or plugin window is drawn, so Wardrobe and other plugin
  overlays are never in the picture. No desktop capture, no hooks, no memory offsets of our own. The game's native screenshot task is
  only exposed as internal fields in ClientStructs, so it is not used, and the game's screenshot folder is never read or written.
- `ScreenshotCapture` (Core, tested): one capture at a time; countdown (0/3/5/10 s); waits out loading screens (20 s limit); hides the HUD
  only if asked and only if it was visible; waits 4 frames for a clean frame; captures (20 s timeout); restores the HUD only if Wardrobe hid
  it and it is still hidden, on success, failure, black frame, timeout, Escape, Cancel and plugin unload. Escape counts only when newly
  pressed. Ticked from `IFramework.Update`; capturing and saving run off the framework thread.
- `DalamudCaptureHost` (Plugin): HUD via `IGameGui.GameUiHidden` and `RaptureAtkModule.SetUiVisibility`, Escape via `IKeyState`, shutter
  via `UIGlobals.PlayChatSoundEffect`, frame saved as PNG (lossless, render resolution) into outfit-images; black frames refused.
- UI: Save Outfit / Edit has Import (Replace) Screenshot, Take (Retake) Screenshot, Edit Screenshot, Remove Screenshot and a collapsible
  "Screenshot settings" (delay, hide Wardrobe, hide game UI, open crop editor, play sound, remember; stored in `ui.screenshot`).
  Wardrobe's windows are not drawn while a capture hides them (their state and unsaved input are kept). A countdown overlay with Cancel is
  shown. The crop editor has Retake Screenshot. Card right-click menu: Take / Retake Screenshot (only the picture changes).
  `DisableGposeUiHide` so Wardrobe can be used in GPose.
- Look check: after a capture in the Save/Edit window, the current Glamourer state is compared with the dialog's look (gear, dyes,
  customization; not pose, camera, emotes or weapon state). If they differ: Keep original snapshot / Update snapshot to current appearance
  / Cancel screenshot. Nothing is saved until Save Outfit.
- Tests: 460 total (455 run, 5 opt-in skipped), all passing. New: instant capture with HUD hide and restore, a HUD the user hid stays
  hidden, HUD left alone when not asked, countdown and Escape, held Escape ignored, failure and timeout restore, loading screens, one at a
  time and dispose, delay normalising, black-frame detection, look comparison.

### Limits
- The game's "screenshot size" multiplier does not apply; the picture is the render resolution.
- ReShade (and similar) apply their effects when the frame is presented, after this copy, so they are most likely missing (not tested).
  The game's own effects, GPose filters, lighting and depth of field are part of the frame.

### Not verified in game yet
- [ ] Take Screenshot in normal play and in GPose: the picture has no Wardrobe or plugin windows, and no HUD when "Hide game UI" is on.
- [ ] The HUD comes back exactly as before (also when it was hidden by the user, on Escape, and on failure).
- [ ] Countdown overlay, Esc and Cancel; delayed captures let you move the camera or emote.
- [ ] The shutter sound (<se.6>) and the look-changed prompt.
- [ ] Fullscreen, borderless and windowed modes; high-resolution and ultrawide displays; different UI scales.

## 2026-12-05 — Screenshot editor (non-destructive crop)

### Done
- Fix: `OutfitService.AttentionFor` no longer counts the plan's notes (body fit, other profile, collection, not analysed) as reasons to stop. Wear This
  wears at once and shows them as a note; automation applies such outfits too. Blocking: missing mods, a snapshot switching mods off, Glamourer
  unavailable. Test added (ProfileTests).
- Import flow: Import Screenshot (Save Outfit / Edit window) and Add or Replace Screenshot on a card copy the file into outfit-images,
  then open the editor. The dialog's or card's picture changes only on Apply Crop or Use Original; Cancel keeps the previous picture and
  removes the unused copy.
- `ScreenshotEditorWindow`: large canvas with the picture, crop box with 4 corner and 4 edge handles, drag inside to move, drag outside or
  right/middle-drag to pan, wheel zoom around the mouse (100–1000 %), rule-of-thirds grid, darkened outside; side panel with a live
  Wardrobe Card preview (same box shape and the gallery's Fill/Fit rule), aspect presets, portrait/landscape, zoom slider and buttons,
  Center image, Rotate left/right, Flip horizontal/vertical, crop size; footer with Reset crop, Reset all edits, Use Original, Cancel,
  Apply Crop.
- Presets: Wardrobe Card (default; `GalleryLayout.CardAspect`, the gallery now uses the same constant), Freeform, Original, 3:4, 2:3, 4:5,
  1:1, 16:9. Fixed shapes are kept while dragging corners and edges.
- Maths in Core (`PictureCrop`): shapes, default centred crop, clamping (inside the picture, at least 16 px of the original), corner/edge/move
  dragging, display ↔ original mapping for every rotation and flip, moving the crop along when the picture is turned, output size.
- Non-destructive storage (schema v16 `picture_edit_json`, `PictureEdit` on `Outfit`): original file, normalised crop, preset, orientation,
  rotation, flips, revision; `ImageFile` is the generated picture. Every Apply renders again from the original (`PictureRenderer`):
  Dalamud decodes it, the crop is read back at full resolution, turned/mirrored and shrunk (area filter, longest side ≤ 1600 px) in
  managed code (`PixelOps`), then saved as a new JPEG through Dalamud's WIC encoder, off the framework thread. A new file name per
  apply refreshes the gallery at once. No new dependency.
- Re-cropping: Edit Screenshot in the Save Outfit / Edit window and in the card's right-click menu. `SetImageAsync` changes only the picture
  (look, dyes, mods, priorities and automation untouched). Old picture files are deleted only when no outfit uses them (`PictureInUse`);
  deleting an outfit removes both its files.
- Tests: 449 total (444 run, 5 opt-in skipped), all passing. New: presets and the card shape, default crops for portrait, landscape,
  ultrawide and 8K, shape-keeping corner drags, clamping for every handle and direction, freeform edges and move, Fit, invalid crops,
  display/original mapping for all 16 rotation × flip combinations, pixel transforms against the same mapping, row padding, area-filter
  resizing, output sizes, hit testing, the store round trip and "cropping changes only the picture".

### Not verified in game yet
- [ ] The editor opens after importing, and dragging, resizing, panning and wheel zoom feel right at different UI scales and window sizes.
- [ ] Apply Crop produces the expected picture (PNG and JPEG sources, portrait GPose, landscape, ultrawide, high resolution, after turning
      and mirroring) and the card shows it immediately.
- [ ] Re-cropping an existing outfit starts from the saved crop and keeps working after a plugin restart.
- [ ] Dalamud's JPEG encoder accepts the `ImageQuality` property.

## 2026-12-05 — Job-based outfit automation

### Done
- Rules (`AutomationRule`, schema v15 `outfit_automation`): outfit id (stable across renames), profile (or every character), trigger
  (only `Job` for now; the enum leaves room for zones, gearsets and others), job ids, enabled, apply on login, defer in combat, respect manual
  outfits, priority (stored, not used yet). Global settings (`automation.settings`): on/off, paused, fallback (keep current — default —,
  default outfit, restore the look from before automation) and the default outfit.
- Jobs come from the game's ClassJob sheet (`DalamudJobCatalog`), grouped by `JobGroups.Classify` into tanks, healers, melee, physical
  and magical ranged, limited, crafters, gatherers and base classes, with the game's job icons.
- Detection (`DalamudGameState`): `ClassJobChanged`, `Login`, `TerritoryChanged` events; logged in / loading / zoning / cutscene / gpose /
  combat read from Dalamud each frame and cached; events only on change. No per-frame applying: a request is made on a job change, login,
  Resume or (for rules that don't respect manual outfits) a zone change, and retried on state changes and about once a second while waiting.
- `AutomationService` (Core): one waiting request, newest wins; the same job reported twice is ignored; a request whose job is no longer
  current is dropped. It waits while not logged in, loading, zoning, in a cutscene, in combat (if the rule says so), while Penumbra is
  unavailable or another outfit is being applied, and up to 30 s for Glamourer after login. Wearing goes through `OutfitService` exactly like
  Wear This (plan, Smart Priority, Glamourer look, Undo). Outfits that need attention (missing mods, warnings, a snapshot that switches mods
  off) are not applied; the reason is shown and notified. Real gear and gearsets are never touched.
- Conflicts: a job has one enabled rule per profile. Saving asks "<Job> is currently assigned to <outfit>. Replace with <outfit>?"
  (Replace Assignment / Cancel); replacing takes only those jobs from the other rule (removing it when empty). Profile rules win over
  rules for every character; rules for another profile never fire.
- Manual Wear This (card, list or confirmation) wins until the next job change; Resume Automation and a global Pause are in the toolbar
  and the Automation Rules window.
- Glamourer overlap: enabled sets in Glamourer's automation.json (read only) for this character that cover the chosen jobs are listed in
  both windows. Glamourer re-applying its automation after Wardrobe's outfit (`StateFinalized`) is reported once and never fought.
- UI: bolt button on every card (Wear This, then bolt / Edit / Delete), job pill in the picture's top-right corner (dimmed when the rule is
  off, full list on hover), the Outfit Automation window (picture, enable, profile, job chips with icons per group, Select all / Clear all,
  the three behaviour options, assigned jobs, Glamourer warnings, Save / Remove / Cancel) and the Automation Rules window (global on/off,
  pause, Resume, fallback, status, profile and role filters, table of job icon, job, outfit picture and name, profile, on, Edit, Remove).
  Deleting an outfit warns and removes its rules first.
- Tests: 382 total (377 run, 5 opt-in skipped), all passing. New: job switch, several jobs per rule, unassigned job, duplicate job event,
  rapid switching while loading (newest wins), combat deferral, login with/without apply-on-login, missing mods (not applied, error shown),
  manual outfit and zone changes, Resume and pause, conflicts and replace, profile isolation, disabled rules, both fallbacks, deleting an
  outfit, settings reload, Glamourer overlap and no fighting, job grouping and descriptions, the automation.json reader, the store round trip.

### Not verified in game yet
- [ ] Switching jobs (and gearsets) wears the outfit; `ClassJobChanged` fires once per change.
- [ ] Login: the outfit for the login job is worn once the character has loaded and Glamourer is up.
- [ ] Combat deferral, zoning and cutscenes hold the change until they end.
- [ ] Job icons, chips and the job pill at different UI scales; both automation windows.
- [ ] The warning when the user's Glamourer job automation re-applies its design after Wardrobe's outfit.

## 2026-12-05 — Outfit gallery replaces the outfit list

### Done
- The Outfits tab is a visual lookbook: every outfit of the current profile is a card (screenshot on top, name centred under it,
  **Wear This**, Edit, Delete; star for favourites; a green "Applied" badge and outline only when verified). Cards reflow with the
  window (`GalleryLayout.Columns`), 160–400 px wide (default 240, follows UI scale), portrait 3:4 picture boxes, Fit (default, never
  crops) or Fill (centre crop); no picture → placeholder with "Add Screenshot". Rows outside the view are not drawn.
- Toolbar: profile, Save Current Look…, Import Glamourer Designs…, Undo, search (name, tags, category, notes, mods, design, changed items),
  category filter, favourites, sort (name, newest, recently edited, category), card size, Fit/Fill, gallery/list view (gallery default).
  View, size, Fit/Fill and sort are remembered (settings key `ui.outfits`).
- Wear This applies at once (same pipeline: mods, options, priorities, Smart Priority, Glamourer look/design, one-step Undo). It stops and
  shows the changes only when something needs attention: mods not installed, profile/body warnings, a full collection snapshot that would
  switch mods off, or Glamourer missing (`OutfitService.AttentionFor`).
- "Applied" (`OutfitGallery.IsApplied`): the outfit's mods on with the saved options/priorities (when those are restored) and the saved
  gear, dyes and customization equal Glamourer's current state. Checked with one settings read and one Glamourer read, every 10 s and right
  after wearing, undoing or saving. Design-linked outfits are never marked (the design itself cannot be checked); advanced dyes are not compared.
- Glamourer designs moved to the **Import Glamourer Designs** window (search, linked mods, Wear This, Import as outfit). Imported designs stay
  design-linked outfits, distinct from complete snapshots.
- The editor (Edit) shows the saved details (each mod's saved priority and options, the saved look's contents, changed items) and
  "Preview changes…". Editing no longer re-reads mod options/priorities unless "Capture my current look" was used; favourites and the
  saved look are kept.
- Pictures: Dalamud's shared texture cache (async load, released when unused); a replaced picture gets a new file name, so nothing stale is shown.
- Schema v14 (`outfits.favourite`).
- Tests: 352 total (347 run, 5 opt-in skipped), all passing — includes a six-outfit fixture (portrait, landscape, missing file, no picture,
  favourite, design) for search/filter/sort, column counts, Fit/Fill maths, the Applied check, one-click attention and edit-keeps-settings.

### Not verified in game yet (the gallery cannot be drawn outside the game)
- [ ] Cards, spacing and buttons at different window sizes and UI scales; Fit/Fill with real screenshots.
- [ ] Applied badge after Wear This and after Undo.
- [ ] Preview changes from the editor and Wear This from the import window open the confirmation over the gallery.

## 2026-12-05 — Outfit gallery, phase 1: Save Outfit dialog and complete appearance snapshots

### Done
- "Save current look…" and "Edit" open a **Save Outfit** window laid out like the user's mock-up: picture with "Import screenshot" on the left;
  outfit name, category, tags, capture mode (Complete Outfit / Appearance Only / Full Collection Snapshot) and "For" profile on the right;
  "Include in saved look" in two columns (Equipment & weapons, Character customization, Normal dyes, Advanced dyes, Enabled mods,
  Mod priorities, Mod options, Changed items) with what each holds; the mods list; personal notes; Cancel / Save Outfit.
- Saving stores Glamourer's full state JSON for the local player (`GetState`), each mod's options **and priority**, the ticked parts,
  the changed items (names of game items the mods change), category, tags and the picture. Pictures are copied into
  `<config>/outfit-images` (PNG/JPG, up to 25 MB); the file the user picked is never touched. Unused copies are removed on cancel,
  replace and delete.
- Wearing a snapshot outfit (Apply…) puts back only the ticked parts: `LookFilter` switches off Glamourer's per-part `Apply`/`ApplyStain`
  flags and drops `Materials` for unticked parts, then `ApplyState(JObject)`; saved priorities are set (and Smart Priority does not re-rank
  those mods); options are set; Full Collection Snapshot offers to switch off every other mod that is on. The usual preview and one-step
  Undo cover all of it, including priorities and the exact previous Glamourer look.
- The outfit page shows the picture, category, tags, capture mode, what it restores, saved priorities and the changed items.
- Schema v13 (`outfits.category/tags_json/image_file/snapshot_json`, `outfit_mods.priority`). Outfits saved earlier load and behave as before.
- Research: Glamourer's ApplyState reads the JSON's apply flags (`DesignConverter.FromJsonElement` → `DesignBase.LoadDesignBase`);
  advanced dyes are the `Materials` object (34 of the user's 167 designs have them). Recorded in API_COMPATIBILITY.md.
- Tests: 337 total (332 run, 5 opt-in skipped), all passing (filter, pictures, planner modes, store round trip, save → wear → undo).

### Not verified in game yet
- [ ] The dialog's layout at different UI scales; the file picker opening in the game's screenshots folder.
- [ ] Wearing a look with only some parts ticked (e.g. gear without customization) changes only those parts.
- [ ] Advanced dyes come back when worn; leaving them unticked keeps the current ones.

### Next (spec phases still open)
- Gallery cards view with category/tag filters and search; duplicate; Glamourer design import panel; automation hooks.

## 2026-12-01 — Saved copies move the item instead of duplicating it

### Done
- `DerivedModPackage.RemoveSourceItem` (see ITEM_REASSIGNMENT.md); `ReassignmentPlan.UsedSourcePaths`; copy named "(on <item>)";
  Wear for everyone notes when the original mod is still on.
- Tests: 327 total (322 run, 5 opt-in skipped), all passing; 5 real mods: no source-item files or metadata left in the copies.

### Not verified in game yet
- [ ] Penumbra's Changed Items for a new copy lists only the target item (plus the mod's other items).


## 2026-12-01 — Outfit conflicts, whole-archive imports, 7z/rar, whole-mod copies, resizable panels

### Done
- Outfits: `OutfitPlanner.Plan` takes the active paths of every enabled mod and outfit mod (`SmartPriorityService.ActivePathsAsync`,
  outfit mods with the outfit's options) and offers to switch off only in-scope mods sharing a non-shared-dependency file with the
  outfit; mods never analysed are left on with a warning; without analysis data the old behaviour remains. Outfit UI wording updated.
- Imports: containers are Ready and imported whole (`ImportQueue.InstallAllAsync`); 7z/rar via SharpCompress 0.50.12 (MIT, approved)
  with the zip limits; archive entry paths normalised ("./" stripped). Imports tab: "Import all (N)", "Only this", retry.
- Permanent copy = whole mod + "Wardrobe: <item>" group (see ITEM_REASSIGNMENT.md); copy gets the original's options.
- `PanelLayout`: resizable / collapsible left panels (Outfits, Items, Gear, Conflicts), widths in settings key `ui.panels`.
- Tests: 327 total (322 run, 5 opt-in skipped), all passing; real-data: 5 whole-mod copies consistent. Release zip includes SharpCompress.dll.

### Not verified in game yet
- [ ] Outfit apply only offers colliding mods; panels resize/hide and remember; archive and 7z/rar downloads import; whole-mod copy in Penumbra.


## 2026-12-01 — "Wear for everyone" (changes visible through sync plugins)

### Done
- Finding (user report + LightlessClient source): sync plugins only upload files inside Penumbra's mod folder, so temporary changes
  (edited files in Wardrobe's folder) look vanilla to others. Documented in ITEM_REASSIGNMENT.md.
- `ReassignmentService.PrepareForEveryoneAsync` + window button "Wear for everyone" (Smart Priority Wear on the installed copy).
  `SmartPriorityUi.DrawPopups` runs once per frame from either window, so its confirmation also shows with only Change item open.
- Tests: 324 total (319 run, 5 opt-in skipped), all passing.

### Not verified in game yet
- [ ] The copy installs, turns on and is worn; another player sees it through LightlessSync / MareSempiterne.


## 2026-12-01 — Item reassignment step 4: permanent copy; inspector button fix

### Done
- `DerivedModPackage` (.pmp writer), `ReassignmentService.SaveAsModAsync` / `EstimateCopyBytesAsync`, window buttons
  "Save as new mod", "Save and import into Penumbra", "Open export folder".
- Inspector: "Edit categories & tags", "Change item..." and "Open website" wrap when the panel is too narrow (was cut off, user screenshot).
- Tests: 323 total (318 run, 5 opt-in skipped), all passing. Real data: 15 packages from the user's mods read back consistently.

### Not verified in game yet
- [ ] Import of a saved package; the new mod's look; "Open export folder" opens Explorer.


## 2026-12-01 — Item reassignment step 3: apply as a temporary mod, "Change and Wear"

### Done
- Contracts: capability `TemporaryMods`, `ITemporaryModService` (engine facet), `SavedReassignment` / `IReassignmentStore`.
- Penumbra engine: `AddTemporaryMod` / `RemoveTemporaryMod` IPC (verified in the 5.19.2 XML docs); synchronous remove for shutdown.
- Database v12 `item_reassignments` + `SqliteReassignmentStore`.
- Core: `ReassignmentService` apply / remove / re-apply-all / dispose, `ReassignmentPackage`, `PenumbraMeta.ManipulationString`
  (format confirmed against Penumbra's decoder, read for behaviour only).
- UI: Apply, Change and Wear, "Item changes in effect" with Remove, in the Change item window.
- Tests: 321 total (316 run, 5 opt-in skipped), all passing; apply/re-apply/mod-changed/remove/refusal against the fake engine,
  manipulation string decoded the way Penumbra does, DB round trip.

### In game (user screenshot, 2026-12-01)
- [x] Apply accepted by Penumbra (no InvalidManipulation); resolve check: all 60 checked files resolve to the new ones
  (Oasis Tunic look on Aetherial Cotton Halfrobe).
- Fix: "Change and Wear" skipped wearing ("Glamourer is not available") because the bridge was not probed yet; it now refreshes
  first, like "Wear this". Added a "Wear" button per applied change. Regression test added (322 tests, 317 run, all passing).
- [ ] The look on the character after wearing; Penumbra reload / Wardrobe unload behaviour.


## 2026-12-01 — Library navigation redesign; Items and Equipment merged

### Done
- Core `LibraryNavigation` (pure): Library views, nine primary categories, Management. Built from the stored category definitions:
  built-in keys are grouped, never renamed (Clothing/Accessories/Animations follow their own sub-categories; Character Appearance
  groups them as Hair, Face & Makeup, Body & Skin (+ body frameworks), Racial Features; "Other" is split into Weapons & Effects
  (weapons, shields, job effects, VFX, summons), Minions (+ other creatures), Mounts, Audio, Utilities (Interface, Housing & World,
  Technical)). Custom sub-categories appear under their parent, custom top-level categories as their own entry.
- `NavigationCounts`: unique mods per entry (a mod in Shirts and Jackets counts once in Tops and Clothing); analysed mods in no
  category land under Unclassified; flagged ones under Needs review. Rebuilt only when mods, classification, search/enabled-only,
  import dates or the window change, not per frame.
- `NavigationPreferences` (JSON in the settings table, key `ui.navigation`): layout, accordion, hide empty, sidebar width,
  recent days (30), pins, expanded folders, selection.
- UI `LibraryNavigator`: compact sidebar (icons, right-aligned counts, section labels, ellipsised names, pins via right-click,
  layout/hide-empty/accordion toggles, drag-to-resize, double-click the edge to reset), breadcrumb, wrapping filter-button rows (one
  per level; single-choice rows hidden), tree mode with chevrons, collapsed by default. Sizes scale with Dalamud's global scale.
  Recently Added uses Penumbra's import dates (read-only local data), newest first.
- Items tab: kind selector; "Gear (all items)" draws the former Equipment tab (plus "Shows: …" / who wins); Weapons & tools kind
  added. Equipment tab removed from the tab bar.
- Checked on a copy of the user's database: 403 analysed mods, 783 primary category claims, every one reachable from its
  navigation entry; no mod outside both a category and Unclassified/Needs Review.
- Tests: 316 total (311 run, 5 opt-in skipped), all passing.

### Not verified in game yet
- [ ] Sidebar, filter buttons, breadcrumb and tree look and behave right; wrapping at narrow widths; UI scale 100%/150%
- [ ] Preferences are remembered after reloading the plugin
- [ ] Items tab: Gear view and the other kinds


## 2026-12-01 — Item reassignment step 2: planner and "Change item…" preview

### Done
- `Wardrobe.Core.Reassignment`: planner, game tables, Penumbra metadata shapes, service. Contracts: `IGameFileSource`,
  `ModOptionContents.Manipulations` (raw JSON per manipulation from meta.json), `IModCatalog.GetFolderAsync` (read-only; default
  "unsupported", implemented by the Penumbra engine). GameData: `DalamudGameFileSource`.
- UI: "Change item..." button in the inspector (gear mods only) opens a preview window. Nothing is applied or written.
- Real-data check: 142 of the user's gear mods planned, 124 possible, all game sources exist, all edited files re-read (details in
  ITEM_REASSIGNMENT.md).
- Tests: 310 total (305 run, 5 opt-in skipped), all passing.

### Not verified in game yet
- The preview window itself (layout, target search) and the plan's correctness, which can only be shown by applying (step 3).


## 2026-12-01 — Item reassignment step 1: game-file readers and name editor

### Done
- `Wardrobe.Core.GameFiles`: `EqpTable` (EQP + GMP), `EqdpTable`, `EstTable`, `ImcTable`; `MdlStrings` / `MtrlStrings` read model
  material names and material texture paths and retarget them to another gear set with same-length, in-place edits only.
- Layouts taken from the real game files with a read-only probe, two of them different from what was assumed
  (EQP/GMP block mask is entry 0; EQDP data follows the header directly). A model can use another race's materials, so only the
  set id is ever replaced.
- `tools/GameFileCheck` (outside the solution): IMC identical to Lumina on 50,335 entries; EQDP model bits match model files on
  8074–8100 of 8100 slots per race; EST skeletons exist for 99%/91%; model/material strings identical to Lumina; all 3349 models
  and 2123 materials in the user's library readable.
- Tests: 305 total (300 run, 5 opt-in skipped), all passing. Nothing user-visible changed.


## 2026-12-01 — Item reassignment research (Smart Priority step 3, research only)

- Findings and design in `ITEM_REASSIGNMENT.md`: what a transfer must change (model per race, materials into the target's IMC
  material folder, unique texture paths, EQP/GMP/EQDP/EST/IMC/Atr/Shp for the target), how Penumbra's own Item Swap does it
  (behaviour only), what Lumina can read (IMC, MDL, MTRL; no writers, no EQP/EQDP), the delivery options (temporary mod per
  collection via `AddTemporaryMod` without copying files; derived `.pmp` via `InstallMod`), metadata string format, licences.
- Checked on the user's data, read-only: material and texture references inside real .mdl/.mtrl files, `.pmp` layout,
  9 metadata types and their JSON shapes across the library (no mod uses FileSwaps).
- No code yet. Four facts to confirm in game are listed in the note.
- Conflicts tab and Equipment tab confirmed working by the user ("That works", before this step for Conflicts).


## 2026-12-01 — Equipment availability (Smart Priority step 2b)

### Done
- `ModelKey` (e/a + set + slot, same text as affected items' "via"), `EquipmentReservation` (+ `IReservationStore`, schema v11 `SqliteReservationStore`).
- `EquipmentAvailability` (Core, pure): every named gear item from game data grouped by item (items can occupy two slots), the model(s) it uses, other items sharing them, mods changing those models (enabled first, by priority), reservations in effect, status; `FreeIn(slot)`. `EquipmentService` builds it from game data + `CategoryIndex.AllAffected` + the library + reservations (Global, active profile, current collection, outfit).
- Equipment tab: slot / status / search (name, item id, model) filters, virtualised list with icons, detail with shared-model warning, "show free items in this slot", mods with toggles (Smart Priority) and "Show in All Mods", reservations (add with scope and note, remove).
- Tests: 297 total (292 run, 5 opt-in skipped), all passing.

### Not verified yet (needs the game)
- [ ] Equipment tab loads quickly; statuses match what you know of your mods
- [ ] Shared-model warning lists the right items; free-items filter works
- [ ] Reserving and removing a reservation; reserved items drop out of "free"


## 2026-12-01 — Conflict dashboard (Smart Priority step 2a)

### Done
- `ConflictAnalyzer` (Core, pure): enabled mods' active files (default data + selected options) → every pair sharing files with the winner by priority (ties left undecided), identical-file pairs, body/skin/shared file counts, protections; per mod: files won / lost / undecided and state (wins, partly hidden, changes nothing, undecided); a suggestion per pair. Same rules as Smart Priority.
- `SmartPriorityService.AnalyzeCollectionAsync` (local player's effective collection, stored analysis, protections) and `ActualWinnerAsync` (asks Penumbra via `ResolvePath` which mod really supplies up to 3 shared files).
- Conflicts tab: summary counts, filters (all, undecided, mods that change nothing, protected losing files, body/skin), search, virtualised pair list, detail with both mods (thumbnail, priority, files won/lost), suggestion, shared files, "Make … win" (Smart Priority with its preview/undo), "Disable…" (confirmation, this collection only), "Ask Penumbra who shows". Rebuilds itself after any change (at most every 2 s).
- Timing on a copy of the user's database, worst case (all 403 mods on): load 184 ms, analysis 49 ms, 150 pairs.
- Tests: 293 total (288 run, 5 opt-in skipped), all passing.

### Not verified yet (needs the game)
- [x] The Conflicts tab works (user, 2026-12-01: "That works")
- [ ] "Ask Penumbra who shows" answers for a tie
- [ ] "Make … win" and "Disable…" work and the list updates


## 2026-12-01 — In-game feedback: Glamourer designs as outfits, "Wear this" fixed

User (screenshot): no outfits from Glamourer; "Wear this" does not put the item on.

### Found
- `dalamud.log`: ImGui "BeginDisabled/EndDisabled Mismatch" from "Wear this": the busy flag was read before and after the button, and the click flipped it. Same pattern fixed for the outfit Undo button and two Imports controls (flags now read once per frame).
- "Wear this" silently did nothing when Glamourer had not been checked yet (that only happened on opening the Outfits tab) or when the mod had no known gear item.
- Glamourer designs were only offered as an optional link inside an outfit; the user expects them to be outfits. 19 of the user's 56 designs link 58 mods.

### Done
- Bridge: `GetDesignJObject` (design mod links) and `GetState` (worn items with dyes), parsed by `GlamourerFormat` in Core; `SetItem` keeps the slot's dyes, refreshes Glamourer on demand and logs its result.
- Outfits tab: "Glamourer designs" list (filter, "(saved)" marker). A design shows its linked mods and can be applied like an outfit (preview, Smart Priority, undo) or saved as an outfit with the design's options. Mods a design switches off are shown but not used.
- "Save current look" preselects only enabled clothing/accessory mods that change an item you wear now (falls back to all of them when Glamourer cannot tell).
- "Wear this" always ends with a message (worn, Glamourer unavailable, no known item, Glamourer refused).
- Tests: 288 total (284 run, 4 opt-in skipped), all passing; opt-in check parsed all 56 real design files.

### Not verified yet (needs the game)
- [x] Designs list matches Glamourer; applying a design with linked mods switches them on and applies the look; Undo restores both (user, 2026-12-01: "That all works well")
- [ ] Whether Glamourer also applies a design's linked mods by itself on `ApplyDesign` (would show as temporary settings in Penumbra)
- [x] "Wear this" puts the item on with your dyes; "Undo wear" restores (user, 2026-12-01)
- [x] "Save current look" preselects only what you wear (user, 2026-12-01)


## 2026-12-01 — Outfits, Glamourer and character profiles back; "Wear this"

User: "Bring them back" (outfit presets, character profiles, Glamourer).

### Done
- Restored the removed outfit code and the `Wardrobe.Integrations.Glamourer` project exactly as built earlier (recovered from this session's history), schema v8 in use again, Outfits tab back.
- Character profiles: `CharacterProfile` (content id, name, world, expected collection, body framework, note), `SqliteProfileStore` (schema v10, also `outfits.profile_id`), `ProfileService` (automatic by logged-in character via Dalamud `IPlayerState`, or chosen for the session; body-framework fit; warning when Penumbra uses another collection; suggestion from enabled mods' body tags). Wardrobe never assigns collections.
- Outfits: belong to a profile or are shared; list shows the active profile's and shared outfits; apply warns about other-body mods, collection mismatch and other-profile outfits; applying runs Smart Priority for the outfit's mods (outfit-internal conflicts ignored, decisions reported not taken) and undo reverts those priorities first.
- "Wear this" (inspector): Smart Priority enable with the usual confirmation, then Glamourer `SetItem` for the chosen item the mod replaces (from affected items); previous Glamourer look saved for "Undo wear". Body-fit line in the inspector and the enable confirmation.
- Tests: 284 total (281 run, 3 opt-in skipped), all passing.

### Not verified yet (needs the game)
- [ ] Outfits tab: Glamourer shows Connected; save, apply, undo work (never tested in game before removal)
- [ ] New profile picks up your character, world, collection and a sensible body framework; it is selected automatically next login
- [ ] "Wear this" puts the item on; check whether your dyes are kept (empty stain list) and Undo wear restores the look
- [ ] Applying an outfit raises its mods over other enabled mods; Undo puts priorities back


## 2026-12-01 — Smart Priority (new requirement, step 1)

### Done
- Contracts `Wardrobe.Contracts.Priority`: protections, conflicts (MutuallyExclusive / Direct / Partial, shared-dependency and cross-slot paths, potential conflicts from unselected options), plans, transactions, `IPriorityStore`, settings.
- `ModContents.DefaultSelections` from `meta.json` `DefaultSettings` (Single = option index, Multi = bit mask; checked against all 409 groups in the user's library).
- Core: `ActiveResources`, `SmartPriorityPlanner` (highest conflicting + 1; ties never count as winning; blocks on locks/protections; side effects need confirmation), `PriorityNormalizer` (order-preserving), `SmartPriorityService` (re-plan before apply, rollback if enabling fails, read-back + ResolvePath verification, redraw, history, undo that skips settings changed since, restore original, reset automatic, normalisation).
- Database schema v9: `mod_protections`, `mod_transactions`, `priority_history`; `SqlitePriorityStore` (also rebuilds mod contents from the analysis tables).
- UI: every enable toggle (grid, list, inspector, Items tab) goes through Smart Priority; confirmation popup; inspector "Check conflicts", protection marks, restore original; new **Priority** tab (settings, history with Undo, undo all automatic changes, normalise with preview).
- Penumbra engine: no new IPC (uses the verified `TrySetModPriority`, `TrySetMod`, `TryInheritMod`, `GetAllModSettings`, `ResolvePath`, `RedrawObject`). `DetectConflicts` capability now Degraded = computed by Wardrobe.
- Tests: 271 total (268 run, 3 opt-in skipped), all passing. 30 new: planner (minimum priority, already winning, ties, range limit, negatives, no inflation, protections, locks, multi-resource/shared body files, cross-slot, conflict kinds, option-dependent, defaults), normaliser, service with a fake engine (collection isolation, rollback on failed enable, stale preview, undo + later user change, inherited undo, restore/reset, normalisation undo), store round trips.

### Not verified yet (needs the game)
- [ ] Turning on a conflicting mod raises its priority to highest + 1 and it shows on the character
- [ ] Verification line ("Checked N contested files") matches what you see
- [ ] Undo puts the old priority back; Penumbra shows it
- [ ] Changing a priority of an inherited setting leaves the parent collection alone
- [ ] Normalise keeps every winner

### Decisions
- Glamourer, outfit presets and character profiles: the user brought them back ("Bring them back", 2026-12-01).

## 2026-12-01 — Milestone 0 complete, Milestone 1 started

### Done
- Environment inspected: .NET SDK 10.0.404; Dalamud 15.0.4.1 (API 15, net10.0); Penumbra 1.7.2.1; Glamourer 1.7.1.3; no Visual Studio/Rider (CLI builds); 407 mod folders in the Penumbra mod folder, all `meta.json` FileVersion 4.
- APIs verified from source: Penumbra.Api 5.19.2 (commit 6717d08), Glamourer.Api 2.8.2 → `API_COMPATIBILITY.md`.
- Licenses reviewed → `LICENSE_NOTICES.md`. **Penumbra has no license; the native engine must be a clean implementation.**
- Native engine feasibility → `NATIVE_ENGINE_RESEARCH.md`.
- Architecture, roadmap, schema draft, testing, security, migration docs.
- Solution `Wardrobe.slnx`: Contracts, Core, Engine.Penumbra, UI, Plugin, Core.Tests. Builds with 0 warnings (warnings are errors in src).
- `IModEngine` + facets, capability model, `EngineResult`, `EngineModeController` (single-redirector guarantee), `EngineGuard`.
- `PenumbraEngine`: version gate (Breaking = 5), per-label capability probing, mod list, options, settings read/write, collections, local-player collection, resolve, changed items, redraw, change events; metadata + inheritance read-only from files.
- `ModLibraryService` + `MainWindow` (`/wardrobe`): engine status, capability table, searchable mod list with enable/disable for the local player's collection.
- Tests: 31 unit tests pass. Opt-in smoke test parsed every `meta.json` in the real library (read-only) with no failures.

### Not verified yet (needs the game)
- [x] Plugin loads as a dev plugin and `/wardrobe` opens (user, 2026-12-01)
- [x] Engine connects to Penumbra API 5.19; capability table matches expectations except Redraw
- [x] Fixed: Redraw reported Unsupported because the probe checked `HasFunction` only; Penumbra registers redraw as an action. Probe now checks `HasFunction || HasAction` — re-verify in game
- [x] Mod list matches Penumbra; enabled states match for the local player (user, 2026-12-01)
- [x] Toggling a mod in Wardrobe changes it in Penumbra, and vice versa marks Wardrobe stale (user, 2026-12-01)
- [ ] Unloading/reloading Penumbra flips health to Unavailable and back

## 2026-12-01 — Milestone 4, step 3: outfits removed; rest of M4 dropped

- Outfits (mods + options + optional Glamourer design, apply with confirmation, undo) and a Glamourer integration project were built and unit-tested, then **removed at the user's request** ("We can get rid of this outfits tab. Don't chase the rest of milestone 4 either.") before any in-game test.
- Removed: Outfits tab, `OutfitService`/`OutfitPlanner`, `SqliteOutfitStore`, outfit contracts, `Wardrobe.Integrations.Glamourer` (Glamourer.Api package no longer referenced), their tests.
- Kept: schema v8 tables `outfits`/`outfit_mods` (already applied to the user's database; released migrations never change). Marked unused; nothing reads or writes them.
- M4 ends with step 1 (grid, pictures, inspector, favourites) and step 2 (Affected Items browser). Character profiles and Glamourer integration are not planned.
- Tests: 241 total (238 run, 3 opt-in skipped), all passing.

## 2026-12-01 — Milestone 4, step 2: Affected Items browser

### Done
- `AffectedEntities` (Core): inverts per-mod affected items into per-entity mod lists (`CategoryIndex.Entities`, rebuilt with every reload); `Ownership` says who shows in the current collection: Vanilla / Single / WinnerByPriority / Tie (Penumbra decides). Per entity, not per file; the UI says so.
- Items tab: virtualised list with game icons, kind filter (gear, mounts, minions, fashion accessories, emotes), search, "Changed by several enabled mods" filter; detail pane with icon, slot/model, who shows, and the mods (thumbnail, enable toggle, priority, "wins by priority", "Show in All Mods" which clears filters, selects the mod and switches tabs).
- On the user's DB copy: 1,161 entities (995 items, 82 emotes, 40 minions, 38 mounts, 6 fashion accessories); 144 changed by 2+ mods; most contested: Wind-up cursor (14 mods), Plush cushion (12), Cherry bomb (9).
- Tests: 241 total (238 run, 3 opt-in skipped), all passing.

### Not verified yet (needs the game)
- [x] Items tab with icons, filters, "Changed by several enabled mods", winner by priority; "Show in All Mods" works (user screenshot, 2026-12-01)

## 2026-12-01 — Milestone 4, step 1: grid, pictures, inspector, favourites

### Done
- Survey of the user's library: 42 of 409 mods ship their own picture (21 png, 18 jpg, 3 webp): 20 via meta.json `Image` (`images\_MetaImage.png`), 22 Heliosphere-style `cover.*` in the folder root; no option images. A picture-only grid would be ~90 % blank.
- Thumbnail rule (user request: "add the mod's own picture if it has it"): the mod's own picture first; otherwise the game icon of the first affected item/mount/minion/accessory/emote (283 mods have affected items); otherwise a tile with the category name.
- `PenumbraModImages` (Core): meta.json `Image`, group/option `Image`, then root images (cover/preview/thumbnail/main first). Paths from meta.json must resolve inside the mod folder and exist; max 12. New `IModCatalog.GetImagesAsync`. Full library scan: 0.3 s; done lazily per visible tile.
- Game icons: `GameDataSnapshot.Icons` (Item/Mount/Companion/Ornament.Icon, Emote.Icon; verified by reflection); `GameDataIndex.IconFor`. Not part of the game-data version (no re-analysis).
- UI: All Mods has a grid/list toggle (grid default) and a tile-size slider. Grid is virtualised (only visible rows drawn/loaded). Click selects, double-click opens the category editor. Tiles: picture, name, enabled checkbox, favourite star. Inspector pane (both views): picture viewer (several pictures selectable), author/version, enabled, favourite, edit categories, "Open website" (http/https only, on click), categories, tags, "Changes in game" with icons, options, description.
- Textures via Dalamud `ITextureProvider.GetFromFile` / `GetFromGameIcon` (shared cache, released when unused). Pictures never leave the machine.
- Favourites = the user tag `favourite` (survives rescans, searchable); sidebar "Favourites (N)".
- Tests: 238 total (235 run, 3 opt-in skipped), all passing.

### Not verified yet (needs the game)
- [x] Grid, pictures, icons, inspector and favourites look right in game (user: "Looks right", 2026-12-01)

## 2026-12-01 — Milestone 3, step 2: installing imports

### Done
- `ImportQueue` (Core): one install at a time. Before installing: the download must still have the checked size/write time, and a direct package must still have the checked SHA-256. Containers: the chosen entry must be one of the inspected entries and pass the entry-name check; it is copied (size-capped to its declared length) into `%TEMP%/Wardrobe/staging/import-*` and re-inspected.
- Install via `IModEngine.Mods.ImportPackageAsync`; then waits (3 min) for `ModAdded`, links by normalised name (or folder-name prefix); if no name matches but exactly one mod was added, links it with a note; otherwise Failed with a clear message.
- After linking: reads the mod's settings in every collection. Never changes them; reports "disabled in every collection" or "enabled in: X" (e.g. through inheritance).
- Staging copies are deleted after linking; after a timeout they are kept (Penumbra may still be reading) and removed at the next start. Imports interrupted by closing the game become Failed ("check Penumbra first"), never retried automatically.
- Auto-import (setting `imports.auto`, default **off**): only `Ready` single packages that are not baseline, not in a folder Penumbra's own watcher auto-imports from, with no installed mod of the same name, and not already imported/in progress by hash. Containers always wait.
- Imports tab: auto-import switch with rules tooltip, current import, Import / per-package Import / Retry buttons, confirmation popup before a likely second copy ("Penumbra never overwrites: … (2)"), reasons a file is not auto-imported.
- Toasts via Dalamud `INotificationManager.AddNotification(Notification)` (API 15, verified by reflection).
- Tests: 233 total (230 run, 3 opt-in skipped), all passing, stable over 3 runs. Fake engine simulates Penumbra's queue-then-ModAdded behaviour.

### Not verified yet (needs the game)
- [x] "[Anno] Day off" imported; row says "Installed as [Anno] Day off, disabled in …" (user screenshot, 2026-12-01)
- [x] "Wedding Rings" asked for confirmation (installed name) (user screenshot, 2026-12-01)
- [x] Fixed after the in-game run: the Imports tab crashed while an import was running. `ImportQueue.Pending` used `ChannelReader.Count`, which unbounded single-reader channels do not support (NotSupportedException). Now an Interlocked counter; regression test reads Pending/Current mid-import
- [x] Container: the visor's wrist version and "SHRINExNAOS_ A helion sculpt" (from a zip) imported, disabled in every collection; only the chosen package is in the mod folder; staging empty (history + mod folder checked, 2026-12-01)
- [x] New downloads imported manually ("[Carpe Nukem] Snowfall", "Fireworks (1)"); a third identical Fireworks download was flagged "Same file as …, imported" (2026-12-01)
- [ ] Auto-import on + a new download → imported once, disabled

## 2026-12-01 — Milestone 3, step 1: download watching and inspection (nothing installed)

### Done
- Design in `docs/IMPORTS.md`. Verified: `InstallMod.V5` only queues (result via `ModAdded`); Penumbra never overwrites (adds "(2)"); Penumbra's own watcher lives in `config/io.json` → `Watcher` (defaults off; the user has no io.json → off).
- `PackageInspector` (Core): content sniffing (zip / 7z / rar magic), Penumbra package (root `meta.json`; FileVersion 4 packages have no default_mod.json), TexTools pack (`TTMPL.mpl`, old JSON-lines too), containers with nested packages, name/author/version. Safety: ≤ 20,000 entries, ≤ 8 GB declared, ratio ≤ 200:1 for entries ≥ 1 MB, rejects `..`, rooted, drive, ADS (`:`) and reserved device names. Nothing is extracted.
- `DownloadWatcher`: FileSystemWatcher + reconciliation every 5 min; ignores partials (.crdownload/.part/…); a file is processed once size and write time are stable for 3 s and no other process has it open for writing; SHA-256; "already imported/ignored" by hash. Files older than the moment a folder was added are "baseline" and will never be auto-imported. Read-only towards the folder.
- Schema v7: `settings`, `import_history`. Default folder: Windows' known Downloads folder.
- Imports tab: watched folders (add / stop watching / rescan), Penumbra watcher state, table of files with contents, status, notes ("An installed mod has this name", baseline), Ignore/Unignore.
- Offline check on the user's Downloads (read-only): 22 candidates → 8 Penumbra packages and 8 TexTools packs with name/author/version, 3 containers (2, 2 and 5 packages), 3 × 7z unsupported. First run misread "Fireworks - by Solona.pmp" (v4, meta.json only) as not a mod → fixed. SHA-256 of the 293 MB file: ~1 s.
- Tests: 224 total (221 run, 3 opt-in skipped), all passing.

### Not verified yet (needs the game)
- [x] Schema v7 upgrade; Imports tab lists the Downloads folder and its files marked "already in the folder" (user screenshot, 2026-12-01)
- [x] A new download ("Fireworks - by Solona (1).pmp") appeared, not baseline, with name/author/version (user, 2026-12-01)
- [x] Penumbra watcher line says "off"; Ignore works (user, 2026-12-01)
- [x] Fixed after the in-game run: Unignore was only reachable via an unlabeled "Show ignored" toggle → checkbox now shows the count, and an "Undo" appears right after ignoring. Added "Identical to …" when the same content was downloaded twice (both Fireworks files share one SHA-256 on the user's DB copy)
- [ ] Undo / Show ignored (N) / "Identical to" note in game

## 2026-12-01 — Milestone 2, step 5: library report and body compatibility (stage C)

### Done
- `CompatibilityAnalyzer` (stage `C:files`, v1): race tags (`race:midlander-f`, `race:lalafell-m`, …) from paths whose race code decides which race loads them (gear/accessory `.mdl`, anything under `chara/human/cXXXX/obj/{body,face,hair,tail,zear}`). Gear materials/textures are ignored: they carry a race code in the name but are shared. `gender:female` / `gender:male` from gear and body files only — accessory models are shared by both genders (most rings exist only as c0101).
- Body framework check: stage B framework tags (Bibo+, Gen2/3, YAB, Rue, Lavabod, Pythia = female; TBSE = male; HRBody not checked) get "Consistent with the files" evidence, or confidence capped at 0.3 plus a `check:body-mismatch` tag when the files are only for the other gender. Files show gender, never which framework — the UI says so.
- Fingerprint now `A{a}B{b}C{c}:G…` → every mod is re-analysed once.
- Report tab (read-only, "Copy as text"): overview; possible duplicates (identical game-file sets, or same name ignoring case/punctuation); file overlaps between mods (all options, mod-invented custom paths excluded) with "enabled together" filter and the priority winner; body compatibility summary + mismatches; Penumbra folders vs Wardrobe categories via `GetModPath` IPC (new capability `ReadModOrganization`).
- Found on investigation: Penumbra's `mod_data.db` is **LiteDB**, not SQLite. With the user's approval, added LiteDB 5.0.21 (MIT, same version Penumbra ships) to Core. `PenumbraLocalDataReader` copies the file (shared read) to %TEMP%/Wardrobe, opens the copy read-only, deletes it. New capability `ReadModLocalData` (Degraded). Report section: favourites, notes, local tags (installed mods only) and the 15 most recent imports.
- Real file check (read-only copy): 754 entries (407 installed mods + 347 for removed mods), 0 favourites/notes/local tags, all with import dates; original unchanged, no temp files left.
- Offline check on the user's 407 mods: female-only 133, male-only 6, both 56, no gear/body models 212; 84 framework mentions consistent; 4 mismatches, all TBSE mentioned on mods with only female models (e.g. "[HS] Arwen" lists TBSE among downloadable sizes; Heliosphere installed a female size). First run wrongly flagged "Wedding Rings" (c0101 ring model) → accessories excluded from the gender decision.
- Overlap query on a copy of the user's DB: 1,011 pairs in 0.3 s; three copies of "[DMC] Sin-Vergil theme Job remake" with identical files.
- Tests: 193 total (190 run, 3 opt-in skipped), all passing.

### Not verified yet (needs the game)
- [ ] Re-analysis of all mods on first scan (rules version C1)
- [ ] Tooltip groups tags: "From the files" (race/gender, mismatch in orange), "Mentioned by the mod", "Your tags"
- [x] Report tab builds in game: 407 mods analysed, 953 overlaps (76 enabled together), 45 Penumbra folders, 5 body mismatches; Engine tab shows ReadModOrganization Supported and ReadModLocalData Degraded (user screenshots, 2026-12-01)
- [x] Fixed after the in-game run: "Possible duplicates (58)" counted mods with identical game paths as duplicates; on a DB copy most were alternatives (7 "Elpis Glow" colours, 4 teleport VFX, skybox packs, scale recolours). Duplicates now require the same name; identical-path mods are grouped under "Alternatives" (about 10 groups expected)
- [x] Duplicates/Alternatives sections after the fix (user: "Looks right", 2026-12-01)
- [ ] Report: Penumbra local data section shows 407 installed entries and recent imports (Engine tab lists ReadModLocalData as Degraded)

## 2026-12-01 — Milestone 2, step 4: manual corrections and review list

### Done
- Schema v6 (user-owned, scans never write): `user_category_edits`, `user_tag_edits`, `mod_reviews`. `SqliteUserEditStore` implements `IUserEditStore`.
- `EffectiveClassification` (Core) merges automatic claims with edits: user additions are primary with stage `user`; hidden automatic categories/tags disappear; hiding everything falls back to Unclassified; automatic data is never modified.
- `ModCorrections` stores edits relative to the automatic result (choosing what the analysis already says clears the edit), so improved analysis still reaches mods the user never changed.
- Review list: a mod needs review when it has no category or its best primary confidence is below 0.5, until the user corrects a category or marks it reviewed. On the user's library (DB copy, read-only) that is 10 mods, e.g. "Zoey's tattoo" (Shared resources, 0.15), skeleton packs, "Vanilla Plus Eyes" (0.24).
- UI: right-click a mod name → Edit categories & tags… / Mark as reviewed / Reset to automatic; double-click opens the editor. Editor window: category tree with checkboxes (automatic / added by you / removed by you), tag list with hide/add, reviewed checkbox, reset. Sidebar "Needs review (N)". Tooltips show "set by you" and user tags. Search matches user tags.
- Edits survive full rescans, reanalysis, and a mod disappearing and coming back (rows are never deleted).
- Known limitation: edits are keyed to the mod's folder; renaming the folder in Penumbra makes it a new mod for Wardrobe (edits stay with the old, removed row).
- Tests: 172 total (169 run, 3 opt-in skipped), all passing.

### Not verified yet (needs the game)
- [x] Schema v6 upgrade, review list, editor, corrections persisting (user: "Works in game", 2026-12-01)

## 2026-12-01 — Milestone 2, step 3: metadata classification (stage B)

### Done
- `MetadataClassifier` (stage `B:metadata`, v1) + `MetadataDictionary` (one editable file): reads mod name, folder name, creator tags, option/group names and description.
- Category rules only fire when stage A (game files) already found the parent category — text never invents a category the files don't support, never overrides stage A. Description text never creates categories (only tags).
- Whole-word matching (spaces/hyphens/underscores interchangeable, plural allowed); negation guard ("No belts", "Without cape", "Less clipping with horns", "Hide skirt").
- Derived tags with evidence: body frameworks (`body:bibo+`, `yab`, `rue`, `tbse`, `gen3`, `gen2`, `lavabod`, `pythia`, `hrbody`) and `feature:scales`. Shown as "mentioned by the mod, not verified" — not compatibility claims.
- Schema v5 `mod_tags`. Search matches tags and category names ("skirt", "bibo"). Categories column shows the most specific category ("Crop tops" instead of "Tops, Crop tops"); tooltip shows text evidence and tags.
- Fingerprint now `A{a}B{b}:G{game}:{meta}` so dictionary edits re-analyse everything once.
- Offline check on the user's 407 mods: 65 of 105 clothing mods refined (skirts 16, boots 13, belts 12, dresses 12, lingerie 12, sweaters 11, pants 11, …); tags: bibo+ 65, yab 27, rue 19, scales 14, tbse 13, gen3 11, lavabod 7, pythia 4, gen2 3.
- False matches found in the first offline run and fixed: "No belts" / "No Scales" / "Less clipping with horns" (negation), "Home Run" / "Sprint VFX" → running (terms removed), Au Ra scales → Tattoos (now a tag).
- Known limitation: description framework mentions include credits ("Thanks to Bizu for Bibo+"); these stay at confidence 0.5.
- Tests: 156 total (153 run, 3 opt-in skipped), all passing.

### Not verified yet (needs the game)
- [x] Schema v5 upgrade + re-analysis of all mods on first scan (refined categories present in game; user, 2026-12-01)
- [x] Categories column and sidebar show refined styles (Skirts 16, Crop tops 2, Heels 6, Boots 13 — match offline counts; user screenshot, 2026-12-01)
- [x] Searching "skirt" filters to skirt mods (user screenshot, 2026-12-01)
- [x] Tooltip shows "from mod text" evidence next to file evidence (Layerlush: Skirts/Heels from options; user screenshot, 2026-12-01)
- [ ] Tags section in tooltip; "bibo" / "scales" searches (not shown explicitly)

### Next in Milestone 2
1. Manual corrections (user categories/tags that survive rescans) + review queue for low-confidence and unclassified mods.
2. Read-only migration report (incl. Penumbra's own local tags/notes from mod_data.db).
3. Compatibility evidence from paths (race codes per resource) vs. declared (stage B tags).

## 2026-12-01 — Milestone 2, step 2: game data and affected items

### Done
- `Wardrobe.GameData` (only project besides Plugin that touches Lumina): `LuminaSnapshotBuilder` turns Item/EquipSlotCategory/ModelChara/Mount/Companion/Ornament/Emote/ActionTimeline into a plain `GameDataSnapshot`; `DalamudGameDataSource` uses the client's `IDataManager.Excel`.
- Core `GameDataIndex`: resource → named entities (gear by set+slot, all variants; weapons by w+b; creatures by model type+id, narrowed by base; emotes by timeline key). Content hash `Version` re-triggers analysis after a game patch.
- Classification rules v2: mounts, minions and fashion accessories from game data (new category Fashion accessories); evidence names the item. **Removed the m8xxx "props" guess: game data shows they are minions** (Beach Ball replaces the Chigoe larva minion).
- Schema v4 `mod_affected_items` (reverse index by kind+id and name). Search box matches affected item names; category tooltip lists "Changes in game". Diagnostics shows game data source, version, counts and load time.
- Game data loads in parallel with Penumbra; a follow-up scan adds names (only re-analyses mods analysed without game data).
- Bug found by offline verification: weapon body / monster base regex lost its `\d` escape (weapons resolved 0%); fixed + regression test.
- Offline verification against the user's game files and 407 mods: see API_COMPATIBILITY.md "Game data". "Minions, mounts & monsters" bucket went from 19 + 62 "props" to **0** — all named.
- Tests: 134 total (131 run, 3 opt-in skipped), all passing.

### Not verified yet (needs the game)
- [x] Game data loads in the client in 77 ms (offline cold load was ~14 s); version A0F89A603B2FE926 matches the offline run, so in-game and offline checks used identical data (user, 2026-12-01)
- [x] Tooltips show "Changes in game" names (user, 2026-12-01)
- [x] Searching an item name ("Parasol", "Angel wings") finds mods (user, 2026-12-01)
- [x] Sidebar shows Mounts, Minions, Fashion accessories; schema v4 upgrade backed up (`wardrobe.db.pre-v4.20261201-122411.bak`) (user, 2026-12-01)

### Next in Milestone 2
1. Stage B metadata classification (names, tags, option names) to refine Tops/Bottoms and detect body frameworks.
2. Manual category corrections that survive rescans + review queue.
3. Read-only migration report (incl. Penumbra's own tags/notes).

## 2026-12-01 — Milestone 2, step 1: resource analysis and categories

### Done
- `IModCatalog.GetContentsAsync` + `ReadModContents` capability: every file redirect, file swap and manipulation per option (default data + all `Groups[].Options[]`). Penumbra backend reads `meta.json` FileVersion 4 read-only; older formats are reported with a warning, not guessed.
- `GamePathParser`: decodes equipment/accessory slot + set id + race, hair/face/eyes/body/tail/ears, body and facial animations (set, folder, file name), skeletons, monsters/demihumans, weapons, shared textures, action timelines, VFX, sound/voice, music, UI, housing/environment, shaders, custom paths.
- `Taxonomy`: built-in hierarchy (spec §8) plus `Bottoms` (parent of skirts/pants/shorts), `Body scaling & height`, `Props`, `Minions, mounts & monsters`.
- `ResourceClassifier` (stage A, rules v1): weighted by file type; primary = ≥10% of weighted resources; Full outfit when body + legs + hands/feet; every claim carries confidence and sample-path evidence. Rsp manipulations → body scaling.
- Analysis is skipped when `A{rules version}:{SHA-256 of meta.json}` is unchanged; meta.json edits (via the watcher) re-analyse that mod.
- Schema v3: `categories`, `mod_options`, `mod_files`, `game_resources`, `mod_classifications`; `mods.analysis_fingerprint/warning`.
- UI: category sidebar with counts (hierarchical), Categories column, hover tooltip with confidence + evidence; low-confidence shown in amber.
- Real library (read-only): 407 mods, 0 unclassified, 40,152 redirects, 13,252 resources; analyse 0.6 s, first save 1.4 s, DB 16 MB.
- Tests: 117 total (114 run, 3 opt-in skipped), all passing.

### Findings from the user's library
- `chara/monster/m8xxx` models are props (beach ball, drinks, blankets, bouquets) — rule added, marked "observed pattern, unverified" until checked against game data.
- Remaining "Minions, mounts & monsters" (19) are mostly mounts and wing/umbrella models; telling them apart needs game data (next step).
- Path rules cannot distinguish garment styles (shirt vs coat, skirt vs pants): those stay at Tops/Bottoms until metadata (stage B) or image (stage C) refine them.

### Not verified yet (needs the game)
- [x] Upgrade to schema v3 in game creates a backup and keeps the index (`wardrobe.db.pre-v3.20261201-120856.bak`, user 2026-12-01)
- [x] Second scan analyses 0 (unchanged mods skipped)
- [x] Sidebar counts, filters and evidence tooltips look right (user, 2026-12-01)
- [ ] Editing a mod's options in Penumbra re-analyses only that mod

### Next in Milestone 2
1. Game data (Lumina via Dalamud `IDataManager`): map equipment/accessory set + slot, hair/face ids, monster ids and emote animation names to real item / emote / mount / minion names → `affected_items`.
2. Stage B: metadata dictionaries (mod name, tags, option names) to refine Tops/Bottoms into shirts/skirts/etc. and body frameworks (Bibo+, TBSE, YAB…).
3. Manual corrections (user category overrides) that survive rescans; review queue for low-confidence results.
4. Read-only migration report and Penumbra local data (`mod_data.db`: tags/notes).

## 2026-12-01 (later) — Database and library index

### Done
- `Wardrobe.Database` (Microsoft.Data.Sqlite 10.0.15): WAL, versioned migrations in transactions, `VACUUM INTO` backup before upgrading an existing DB, FTS5 probe; optional FTS migration skipped (not failed) if FTS5 is missing.
- Schema v2: `mods` (soft-removed via `removed_at`, never deleted), `scan_history`, `user_overrides` (user-owned; scans never write), `mods_fts` (external-content FTS5 kept in sync by triggers).
- `ILibraryStore` / `SqliteLibraryStore`: full scan (upsert + mark missing removed), incremental updates, list, safe full-text search (user text is always quoted, never FTS syntax).
- `LibraryIndexer`: engine list + metadata with bounded concurrency; mods with unreadable metadata are still indexed. An unavailable engine never writes (so Penumbra being unloaded can't mark the library removed).
- `LibrarySyncService`: full scan when the engine first becomes ready; Penumbra events coalesced (750 ms debounce) into one refresh + incremental index update. Toggle on the Diagnostics tab.
- UI: new **Diagnostics** tab — last scan stats, Rescan button, auto-update toggle, database path / SQLite version / FTS5 / schema version / backups.
- Tests: 56 total (55 run, 1 opt-in skipped), all passing.

### Not verified yet (needs the game)
- [x] Native SQLite loads inside the game process (SQLite 3.53.3) (user, 2026-12-01)
- [x] FTS5 available in game; schema v2, no skipped migrations
- [x] Initial full scan on login: 407 discovered, 407 indexed, 0 without metadata, 0.1 s
- [x] Adding/deleting a mod in Penumbra updates the list without pressing Refresh
- [x] Renaming a mod in Penumbra updates the list (user, 2026-12-01) — failed first time: Penumbra.Api has no event for name/metadata edits (only `ModMoved` for folder renames). Fixed by a read-only `ModMetaWatcher` on `<mod root>/*/meta.json`; fix verified in game
- [x] Redraw capability shows Supported
- [ ] Unloading/reloading Penumbra flips health to Unavailable and back

### Next
1. ~~In-game verification~~ → **Milestone 1 complete (2026-12-01).** Only open item: Penumbra unload/reload health flip (not yet tried).
2. Packaging: trim the non-Windows native SQLite runtimes from the plugin output (currently ships every platform).
3. Virtualised list rendering (ImGui list clipper) ahead of 10k-mod libraries.
4. Start Milestone 2: read-only resource analysis of mod files (game paths per option), first category rules.

### Known limitations
- Mod list is filtered on every frame without virtualisation (fine for ~400 mods).
- A toggle during a refresh can be overwritten by the refresh result; refresh is cheap and re-reads the truth.
- The All Mods search box still filters in memory; FTS search is wired in the store but not yet in the UI.
- Mods are keyed by folder name; a rename in Penumbra is recorded as remove + add (Penumbra's GUID is stored for rename detection later).
