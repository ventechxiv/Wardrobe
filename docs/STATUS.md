# Status

Current version: **1.3.3.0** (2027-01-01; `src/Wardrobe.Plugin/Wardrobe.Plugin.csproj` and `repo.json`).
1.1.0.0 added startup isolation, backup pruning, split service registrations, doc fixes,
CI and release workflows (monorepo root `.github/workflows/wardrobe-*.yml`), "Experimental" marks in the UI and a simpler main window
(four tabs, View/More menus, one menu per card).

1.2.0.0 added "Wear all" and "Remove all" in a mod's details, and an Undo wear that keeps later changes. A character as a minion was researched and is not
recommended (`COMPANION_RESEARCH.md`).

1.3.0.0 added changing a mod's options in its details, and the Wear, Options and Details tabs. It was released before its in-game checks below.

1.3.1.0 added "Hide my weapon when it's put away" in the settings menu.

1.3.2.0 added "Always wear this item" and the fixes for audit findings 21 to 25 and 34 to 149. It was released before the in-game checks still open below.

1.3.3.0 puts starred outfits and mods first in their lists and fixes how stars are kept (audit findings 150 to 162). It was released before its in-game checks below.

This page lists only what is still open. History: `PROGRESS.md` (from 2026-12-05) and `PROGRESS_ARCHIVE.md` (older). Tick an item in
the PROGRESS entry it came from once it is confirmed in game, then remove it here. Features marked "Experimental" in the UI
are listed in `src/Wardrobe.UI/ExperimentalFeatures.cs`: remove a feature there once its checks below pass.

## Not verified yet in game

### Starred outfits and mods first (1.3.3.0)
- [ ] Starring an outfit or a mod moves it to the front of its list, un-starring moves it back.

### Hide my weapon when it's put away (rebuilt after 1.3.1.0, audit #22)
Hiding when put away, showing when drawn and the tick box both ways: confirmed by the user 2027-01-01. Still open:
- [ ] A crafting or gathering tool shows while working.
- [ ] Portraits no longer count as out of date because of it.
- [ ] An outfit saved with it on does not store the weapon as hidden.
- [ ] Group pose hides it too.
- [ ] The same with Glamourer off.
- [ ] Stays that way after a job change, a zone change, wearing an outfit and logging in again.

### Audit fixes of 2026-12-31
- [ ] Mods refused before as suspicious are ready in Imports after the update.
- [ ] Undo on the Outfits tab refuses on another character and still works back on the first.

### Repeated audit of 2027-01-01
Save Current Look with Customize+ and Simple Heels ticked, and Undo after two outfits in a row: confirmed by the user 2027-01-01. Still open:
- [ ] Automation with "restore the look from before": back to the look and priorities from before, no false warning.
- [ ] Two item changes on one slot, removed in either order: back to the item worn first.
- [ ] "Wear for everyone" on a mod whose pieces share textures: the other pieces still look right.
- [ ] Automatic import: a download of a mod that is installed waits, also after deleting that mod.
- [ ] Another mod folder in Penumbra, and Penumbra switched off and on: the mod list and pictures follow.
- [ ] Changing the capture mode, upgrading an old outfit and dragging variants.
- [ ] Switch Simple Heels or Customize+ off and on after wearing an outfit, then save a look: it saves what shows now.
- [ ] Import a Glamourer design as an outfit, edit it, capture the current look, save and wear it: the captured look goes on.
- [ ] Automation: two jobs whose outfits differ only in advanced dyes or glasses; the right one goes on.
- [ ] Wear an outfit with body scaling from a temporary Customize+ profile, log out and in again: with a login rule it goes on again, without one Customize+ shows your own profile.
- [ ] "Always wear this item": untick, and after a restart (steps in PROGRESS.md). With an outfit, with automation and undo: checked 2027-01-01.
- [ ] Change item with a mod that has switchable parts (Imc group), in a permanent copy. The temporary change: checked 2027-01-01.
- [ ] Changing job right after logging in ends with the new job's outfit on.
- [ ] Background editor: Undo after Reset; Apply Crop waits for the removal.

### Smart Priority, outfit apply and undo (these change Penumbra settings)
- [ ] Turning on a conflicting mod raises its priority to highest + 1 and it shows on the character.
- [ ] The verification line ("Checked N contested files") matches what you see.
- [ ] Undo puts the old priority back and Penumbra shows it.
- [ ] Changing the priority of an inherited setting leaves the parent collection alone.
- [ ] Normalise keeps every winner.
- [ ] Applying an outfit raises its mods over other enabled mods; Undo puts priorities back.
- [ ] Outfit apply only offers colliding mods to switch off.
- [ ] Wear "Everyday" on 1.0.0.8: Nebula Eyes, Aurora Iris and My custom eyes rework all stay on; a new save lists the Iris
  Framework mods under Required dependencies.
- [ ] Find what switched Nebula Eyes off (no saved outfit's plan does).
- [ ] An enabled idle mod appears under "Animations & poses" in Save Outfit and is switched on when the outfit is worn.
- [ ] Wearing a look with only some parts ticked changes only those parts; advanced dyes come back when worn.
- [ ] Wear all, Remove all and Undo wear at UI scale 150%, and greyed out while busy.
- [ ] Whether Glamourer applies a design's linked mods by itself on `ApplyDesign` (would show as temporary settings).

### Mod options (1.3.0.0)
- [ ] The Options tab shows the same choices as Penumbra, also for a never configured mod, and follows changes made in Penumbra.
- [ ] A dropdown and a checkbox change the look at once (with redraw on); clearing every checkbox works.
- [ ] A mod that is off stays off; the choice is there when it is turned on.
- [ ] A new conflict asks; "Switch and make it win", "Just switch" and "Cancel" do what they say.
- [ ] "Undo option change" puts the option and priority back; inherited settings go back to inheriting and the parent is unchanged.
- [ ] Temporary settings of another plugin show the warning and lock the options.
- [ ] Long names, many groups and the filter in a narrow panel and at UI scale 150%.

### Mod details
- [ ] The Wear, Options and Details tabs: the Wear tab fits without scrolling, the tab stays the same when another mod is selected,
  and everything fits in a small window and at UI scale 150%.

### Conflicts
- [ ] "Ask Penumbra who shows" answers for a tie; "Make … win" and "Disable…" work and the list updates.

### Change item (item reassignment) — marked Experimental in the UI
- [ ] The look on the character after Change and Wear; behaviour on Penumbra reload and Wardrobe unload.
- [ ] Penumbra's Changed Items for a new copy lists only the target item (plus the mod's other items).
- [ ] Import of a saved package; the new mod's look; "Open export folder" opens Explorer.
- [ ] "Wear for everyone": the copy installs, turns on and is worn; another player sees it through a sync plugin.

### Job automation — marked Experimental in the UI
- [ ] Log in without opening Wardrobe: the job's outfit goes on (1.0.0.6 fix).
- [ ] Switching jobs (and gearsets) wears the outfit; `ClassJobChanged` fires once per change.
- [ ] Combat deferral, zoning and cutscenes hold the change until they end.
- [ ] The warning when Glamourer's own job automation re-applies its design after Wardrobe's outfit.
- [ ] Job icons, chips and the job pill at different UI scales; both automation windows.

### Wardrobe Studio and background removal — marked Experimental in the UI
- [ ] The plugin loads with the ONNX natives; model download, removal and Apply from the editor.
- [ ] Transparent PNGs keep alpha through Dalamud's saver.
- [ ] Studio cards, Studio window, Standardize Portraits and Undo (also after reopening Studio); Cancel during removal ends quietly.
- [ ] Replacing a Studio background image removes the old file; closing Studio discards unsaved preset edits.

### Screenshots and the screenshot editor
- [ ] Take Screenshot in normal play and in GPose: no Wardrobe or plugin windows, no HUD when "Hide game UI" is on; the HUD comes back
  exactly as before (also when the user had hidden it, on Escape and on failure).
- [ ] Countdown overlay, Esc and Cancel; the shutter sound and the look-changed prompt; the player on-screen hint, also in GPose.
- [ ] Fullscreen, borderless and windowed; high-resolution and ultrawide displays; different UI scales.
- [ ] Editor: drag, resize, pan and wheel zoom; Apply Crop for PNG/JPEG, portrait, landscape and ultrawide; re-cropping after a
  restart; Dalamud's JPEG encoder accepts `ImageQuality`.

### Outfit gallery, variants and the Save Outfit dialog
- [ ] Cards, spacing, card dropdown and toolbar wrapping at different window sizes and UI scales; Fit/Fill with real screenshots.
- [ ] Applied badge after Wear This and after Undo; Preview and Wear This open the confirmation over the gallery.
- [ ] Variant dropdown, picture-menu actions, Manage Variants (drag reorder, profile marks), family delete choices (mixed-profile
  family), Add Variant from Current Look, star toggle on a family card.
- [ ] Save Outfit dialog layout at different UI scales; the file picker opens in the game's screenshots folder.
- [ ] Outfits tab: Glamourer shows Connected; a new profile picks up character, world, collection and body framework and is
  selected automatically next login.

### Library, items and imports
- [ ] Sidebar, filter buttons, breadcrumb and tree at narrow widths and UI scale 100%/150%; preferences remembered after reload.
- [ ] Items tab: Gear view and the other kinds; Gear loads quickly, statuses match, shared-model warning, free-items filter,
  reserving and removing a reservation.
- [ ] Tag tooltip groups; "bibo" / "scales" searches; re-analysis on first scan (rules C1); editing a mod's options in Penumbra
  re-analyses only that mod; library report shows Penumbra local data.
- [ ] Auto-import on + a new download → imported once, disabled; Undo / Show ignored / "Identical to" note in the Imports tab.

### Engine and startup
- [ ] Unloading/reloading Penumbra flips health to Unavailable and back.
- [ ] 1.0.0.9: tick "Always on" for the fang and eye mods, wear "Everyday" and switch jobs: fang and eyes stay.
- [ ] 1.1.0.0: the log shows no new startup warnings (the plugin loads: confirmed 2026-12-22).
- [ ] 1.1.0.0: the advanced tabs choice survives a reload; toolbar, View and More at narrow widths
  and UI scale 100%/150%; every entry in the card and list menus.
- [ ] 1.1.0.0: the Experimental badges and tooltip notes show at their spots without pushing buttons out of place.

## Known limitations
- Works on top of Penumbra only; the native engine (milestones M7–M9) is research, not built.
- Penumbra's IPC has no collection inheritance, mod metadata or local data, and no event for metadata edits or collection
  assignment: Wardrobe reads Penumbra's files read-only for those and polls the assignment every 5 s (`API_COMPATIBILITY.md`).
  Wardrobe can't create, rename or delete collections.
- Smart Priority never treats a tie as winning (Penumbra's tie order isn't part of its API); metadata manipulations are counted by
  type only; essential dependencies are protected only when you mark them (no automatic detection).
- Smart Priority works on your character's effective collection; character profiles don't change which collection it uses.
- Wearing an outfit does not take off advanced dyes that the outfit does not have when the same item stays on (Glamourer drops them only
  when the item changes).
- Remove all and Undo wear only know what Wardrobe put on since it started; wearing an outfit or switching character clears that. Remove all
  restores items, dyes and advanced dyes, and restored slots stay fixed in Glamourer until you revert them there. A raised priority is
  forgotten the same way; undo it in the Priority tab then.
- Mod options: Imc, Combining and unknown groups, and groups with two choices of the same name, are read-only. Undo covers the last change of this session only.
- Change item: same slot only, same-length name edits in models and materials; race/body compatibility of the target isn't
  computed.
- Job automation reacts to job changes and login only, and doesn't wear an outfit that needs your attention (missing mods,
  collection or body warnings, a snapshot that switches mods off); it shows the reason instead.
- Customize+ and Simple Heels: local player only, and only when those plugins are installed.
- Background removal needs a one-time model download, only with your consent.
- Database backups: only the newest 3 schema-upgrade backups are kept.

## Not run yet
- [ ] The monorepo workflow `.github/workflows/wardrobe-release.yml` has not run on GitHub (Actions can't run locally; 1.1.0.0, 1.2.0.0 and 1.3.0.0 were
  published by running its publish script by hand). The workflow needs the `WARDROBE_RELEASE_TOKEN` secret first. Its publish step
  (`.github/scripts/wardrobe-publish.ps1`) passes 42 local checks (including test repo mode) against throwaway repos with a stand-in for `gh`
  (`Test-WardrobePublish.ps1`) under both PowerShell 7.5.4 and Windows PowerShell 5.1; actionlint 1.7.12 finds nothing in either
  workflow. Real `gh`, the token, GitHub's pushes and the runner's own pwsh version are untested. A rehearsal against a private
  test repo (workflow_dispatch, `target_repo`) would cover those without touching players.
- `wardrobe-ci.yml` runs on ubuntu-latest (first runs 2026-12-22). `DownloadWatcherTests.Partial_downloads_and_files_still_being_written_wait`
  is skipped outside Windows (the watcher spots a file still being written by opening it with `FileShare.Read`, which only Windows
  enforces; the plugin only runs on Windows/Wine).
