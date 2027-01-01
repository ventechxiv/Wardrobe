# Progress

## 2027-01-01 — Starred outfits and mods come first (1.3.3.0)

### Done
- Asked for by the user. Outfit cards (also families with a starred variant) and mods with a star come first, whatever the sorting; the rest
  keeps its order. Recently Added stays newest first. Audited: findings 150 to 162 in AUDIT.md.

### Not verified yet (needs the game)
- [ ] Click the star on an outfit and on a mod: each moves to the front of its list; click again: it goes back (also sorted by "Recently edited").
- [ ] Double-click a star: only that one card changes. The mods' table view shows the star before the name.
- [ ] A starred family: "Favourite family" is ticked; un-ticking clears the card's star; ungrouping a starred family keeps the stars.

- Release build 0 warnings; tests 686 → 698: 693 passed, 5 skipped, 0 failed.

## 2027-01-01 — "Always wear this item" (1.3.2.0)

### Done
- Asked for by the user for a ring mod. `AlwaysWorn` (Core) keeps one item per slot in the settings (`outfits.alwaysWorn`) and puts them into a copy of the
  look when an outfit is worn and when it is compared ("Applied", automation's "already worn", "your look changed"). Saved outfits are not changed.
- Outfits that put no gear on (mods only, or Equipment not ticked) leave the slot alone. Every Glamourer design
  gets the item right after the design (also one without gear), unless it has the item already.
- Ticking also marks the mod "Always on". Undo puts the whole look from before back, the item's slot included.

### Verified in game, 2027-01-01 (run by Claude; ring slot read in Glamourer)
- [x] Ticked for a ring, two outfits saved without that ring worn: the ring is on, and the card says Applied
  (seen on the outfit whose mods are all installed; the other one misses two mods, so it can't say it).
- [x] Two jobs with automation: each job's outfit went on by itself, the ring stayed.
- [x] Undo after an outfit: the look from before is back, the ring included.
- [x] Change item with a mod that has switchable parts (Imc group): all parts ticked shows them, none ticked leaves them off;
  Remove puts the item from before back. Not tried: a permanent copy.

### Not verified yet (needs the game)
- [ ] The job's outfit is put on only once per job change (nothing odd seen, but nothing records it either).
- [ ] Untick it (also under Outfits > More > Always worn), wear the outfit again: the outfit's own ring or none.
- [ ] After restarting the game the tick is still there.

- Release build 0 warnings; tests 682 → 686: 681 passed, 5 skipped, 0 failed. Reviewed: findings 143 to 149 in AUDIT.md.

## 2027-01-01 — Repeated audit until clean (1.3.2.0)

### Done
- Audited the release candidate again and again with fresh reviewers, fixing after each pass: findings 34 to 142 in AUDIT.md.
- New behaviour worth knowing: undo records carry the raised priorities themselves (works without history); the library is read in
  full each time Penumbra comes back or uses another mod folder; a download held back for its name stays held back.
- Release build 0 warnings; tests 626 → 682: 677 passed, 5 skipped, 0 failed.

### Verified in game by the user, 2027-01-01
- [x] "Hide my weapon when it's put away": hides, comes back when drawn, and unticking shows it at once.
- [x] Save Current Look finds and ticks Customize+ and Simple Heels.
- [x] Two outfits in a row, then Undo: back in the first one.

### Not verified yet (needs the game)
- [ ] What STATUS.md still lists under "Repeated audit of 2027-01-01".

## 2026-12-31 — Fixes for audit findings 21 to 25 (1.3.2.0)

### Done
- All five, see AUDIT.md. Release build 0 warnings; tests 618 → 626: 621 passed, 5 skipped, 0 failed.
- The new import check was run on the files the user's Wardrobe had refused (read only): of the 14
  still there, 13 are accepted and one is a zip without a mod package in it.

### Not verified yet (needs the game)
- [ ] What STATUS.md lists under "Hide my weapon when it's put away" and "Audit fixes of 2026-12-31".

## 2026-12-25 — Hide my weapon when it's put away (1.3.1.0)

### Done
- `HideWeapon` (Core) with a tick box in the settings menu, remembered for all characters. `WeaponGame` (Plugin) uses the game's own "hide weapons
  when sheathed" on the local player's character. A click counts at once; only saving it happens in the background.

### Confirmed in game by the user (2026-12-25, Glamourer on, test build with the tick box in another place)
- [x] The weapon hides and comes back the way they want.

### Not verified yet (needs the game)
- [ ] What is left in STATUS.md under "Hide my weapon when it's put away".

## 2026-12-24 — Mod details in tabs (1.3.0.0)

### Done
- `ModInspector` draws a fixed header (close, name, author, Enabled, star) and three tabs, each with its own scroll area: Wear, Options,
  Details. The picture takes the height the wear buttons leave free. Changes in game and Description fold away in Details.
  `SmartPriorityUi.DrawInspectorSection` is split into `DrawWearSection` and `DrawPrioritySection`. No change to what any button does.
- Applied from the user's patch on top of the options work: the Options tab holds the option controls, undo and filter from the entry below (it
  replaces their place under the wear buttons, and its fold-away header). UI only, so no new tests: still 614 (609 passed, 5 skipped).

### Not verified yet (needs the game)
- [ ] The tabs fit and behave as listed in STATUS.md under "Mod details".

## 2026-12-24 — Change a mod's options in its details (1.3.0.0)

### Done
- Core `Options/`: `ModOptions` (what is shown, current choice or defaults), `OptionDecider` (compares the plan for the current options with
  the plan for the new ones: apply, or ask), `OptionUndoPlanner` (what undo may still put back), all pure; `ModOptionsService` loads in the
  background, caches per mod, plans, checks again right before applying, applies, reads back and undoes. Undo lives in memory: no database change.
- `SmartPriorityService.PrepareAsync` reads a plan's inputs once, so options that are not applied yet can be planned. "Switch and make it
  win" goes through `ActivateAsync`, so protections, history and checks are the usual ones.
- Imc and Combining checked: Penumbra lists them like checkboxes, but `ActiveResources` can't follow them. Read-only, with Open in Penumbra.
- Penumbra does not refuse a change under another plugin's temporary settings, so Wardrobe looks for them itself and changes nothing then.
- If a mod that is on can't be read for conflicts, Wardrobe asks instead of claiming there are none.
- Tests 575 → 614: 609 passed, 5 skipped, 0 failed. Debug build 0 warnings. The section and the popup have no automated tests.

### Not verified yet (needs the game)
- [ ] Everything listed in STATUS.md under "Mod options".

## 2026-12-23 — Remove all keeps advanced dyes; the priority goes back (1.2.0.0)

Both came out of the in-game check below.

### Done
- Remove all puts advanced dyes back. `WornLook` remembers each slot's `Materials` rows, and after the items are back `WearService` applies
  a look with every other part switched off (`LookFilter.AdvancedDyesOnly`). Undo wear already restored them with the whole look.
- A priority raised for wearing goes back after Remove all or Undo wear (`PriorityRaise`, `SmartPriorityService.LowerAsync`). Several
  raises go back to the first priority. The mod stays on. It is left alone when the user changed it since, and kept while one of the
  mod's items is still worn. Wearing an outfit, switching character or reloading Wardrobe forgets it; the history can still undo it.
- Tests 564 → 575: 570 passed, 5 skipped, 0 failed. Debug build 0 warnings.

### Checked in game (2026-12-23, Glamourer 1.7.1.3, dev build)
- [x] Remove all brings back the advanced dyes of a slot that had them: Wear all dropped the Feet ones (yellow palette icon went white in
  Glamourer's Actors tab), Remove all brought them back with the items and dyes; the other slots looked the same.
- [x] A mod raised from 0 to 2 by Wear all went back to 0 with Remove all, and again with Undo wear, and stayed on. The message says "The
  mod's priority is back to 0." Penumbra's saved collections matched a copy made before the check.

Covered by tests only, not in game: a priority changed by the user since, one item still worn, several raises, inherited settings.

## 2026-12-23 — "Wear all" and "Remove all" (1.2.0.0)

### Done
- Checked first: `origin/main` has 1.0.0.9 ("Always on") and the 2026-12 maintenance work, and the public repo has nothing the monorepo lacks.
- `WearPlanner` (Core, pure): a mod's items per slot, and one per slot for Wear all (the picked item, then the same model set, then the most
  similar name, then the set covering most slots). `WearLedger` (Core, pure): what each mod's items replaced, per slot and in order, and
  what may be restored. `WearService` (Core) runs both through `IGlamourerBridge`. The UI only draws and calls it.
- Rings: the second hand was lost before the UI. The analysis and the `mod_affected_items` key keep an item once. The hands now come from
  the stored files (`ILibraryStore.GetRingModelsAsync`, no schema change). On a copy of the user's library 10 of 22 ring models have both hands.
- Undo wear: one saved look per run of wears of the same mod. Dropped after Remove all, after an outfit replaces the look
  (`OutfitService.LookReplaced`), for another character, and when anything outside the worn slots changed since.
- Remove all: a slot counts as changed when its item or dyes differ from what Wardrobe left there. A mod worn over another one goes back to what
  was there before both once the lower one is removed.
- The details buttons are now also disabled while "Enable without changing priority" is still running.
- Character as a minion: research only, `COMPANION_RESEARCH.md`. Recommendation: don't build it.
- Debug build 0 warnings. Tests 545 → 564: 559 passed, 5 skipped, 0 failed. The buttons themselves have no automated tests.

### Checked in game (2026-12-23, dev build of this branch, Glamourer 1.7.1.3; read from Glamourer's Actors tab and the `SetItem` log lines)
- [x] Wear all puts on one item per slot, as its tooltip lists (body, legs, feet); a two-hand ring mod sets hands, right ring and left ring.
- [x] Remove all gives each slot its old item back, also slots that were "Nothing"; a slot changed since stays and the message names it;
  the mod stays on.
- [x] Dyes: a dyed body slot kept its dye through Wear all and got it back with Remove all.
- [x] Advanced dyes: wearing an item over a slot that has one can drop that slot's advanced dyes. Undo wear brings them back, Remove all
  does not (seen on legs; slots that were "Nothing" kept theirs). Fixed afterwards, see the entry above.
- [x] Undo wear after Wear this then Wear all restores the first look; after a change to another slot it leaves the look alone and says so.
- [x] The buttons wrap: a long "Undo wear (item name)" moves to its own row in the normal details panel.

Notes: Wear all raises the mod's priority through Smart Priority like Wear this does, and neither Remove all nor Undo wear lowered it again (fixed afterwards).
In the test this put a mod above an add-on meant to sit over it. The result message is cut off until the notification is expanded.

### Not verified yet (needs the game)
- [ ] The buttons at UI scale 150%, and that they are greyed out while busy.

## 2026-12-22 — First CI runs on GitHub (tests only, no plugin change)

### Done
- The first run on Linux failed 3 of 495 Core tests. Two `ModMetaWatcherTests` cases used `\` as the path separator: they use `/` now,
  which `GetFullPath` turns into the system's own. `Auto_import_takes_only_new_packages…` wrote its download right after the folder was
  added, and Linux stamps files with a coarser clock: measured there, 33 of 1000 files were up to 0.94 ms older than the system clock
  said, so the download could count as already in the folder. `FileClock` makes the tests wait that out (0 of 200 behind after it).
- In real use a download would have to arrive within about a millisecond of adding the folder, so the watcher is unchanged.

## 2026-12-22 — 1.0.0.9 merged back, simpler main window (1.1.0.0)

### Done
- 1.0.0.9 was committed and released from an old standalone clone. Merged back here together with `main`; the next subtree split follows
  the published 1.0.0.9.
- Simpler layout, approved by the user from a mockup. Tabs: Outfits (first), Mods (was All Mods), Items, Imports; Conflicts, Priority,
  Report, Engine and Diagnostics only with "Show advanced tabs" under the gear (setting `ui.advancedTabs`, default off). The status
  line shows only when the engine is not Ready; the Engine tab always has it.
- Outfits toolbar: Save, search, favourites, Undo, then View and More menus. An active category filter, a profile that hides outfits,
  paused automation / a manual outfit (only with an enabled job rule) and automation problems stay on the toolbar.
- Cards and list rows: Wear This plus one menu (Edit, Wear for a job, Picture, Variants, Delete). The picture's right-click menu is
  unchanged and shares its code. Layout only: no saved data, wearing or priority logic changed.
- Debug build 0 warnings; 545 tests, 540 passed, 5 skipped. The UI itself has no automated tests.
- The user tried the new layout in game: "it works". Released as 1.1.0.0, together with the 2026-12-20 maintenance work.

### Not verified yet (needs the game)
- [x] The plugin loads with the new layout (user, 2026-12-22).
- [ ] The advanced tabs choice survives a reload.
- [ ] Toolbar, View and More at narrow widths and UI scale 100%/150%; the category button and profile text appear when they hide outfits.
- [ ] The card and list menus (every entry, submenus, delete confirmation); right-click on a picture.

## 2026-12-21 — "Always on" mods

### Done
- Requested by the user: wearing outfits kept switching off their fang mod (and put "NO Miqote Ear Flaps" over it). New
  `ProtectionKind.AlwaysOn` (no schema change; checkbox in the inspector). `OutfitPlanner` never disables such a mod (full collection
  snapshots included), leaves its settings alone while it is on, and caps outfit mods sharing files with it (`Ceilings`). Smart
  Priority after wearing respects the cap; `IsApplied` accepts it; undo and automation's restore leave the mod as it is.
- Ran the production planner on a copy of the user's 7 outfits and their collection: without the mark 6 of them switch the fang mod off,
  with it none do. (Every option's files counted as active, so other listed conflicts may be overstated.)
- 7 new tests. Build clean, 538 tests, 533 passed, 5 skipped.

### Not verified yet (needs the game)
- [ ] Tick "Always on" for the fang and eye mods, wear "Everyday" and switch jobs: fang and eyes stay.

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
- Phase 4 (docs): README status line now "version 1.0" pointing at `repo.json` (no version number changed); README features add
  custom categories, outfit variants, Customize+/Simple Heels, job automation, in-game screenshots, Wardrobe Studio and background
  removal (each checked against its class). SMART_PRIORITY.md: profiles are back (Smart Priority doesn't read them), the later-steps
  table matches what is built. API_COMPATIBILITY.md: `GetPlayerResourcePaths` has run in game (Verified evidence in the user's
  outfits). Duplicate "Unloading/reloading Penumbra" item removed (kept the first). Entries before 2026-12-05 moved unchanged to
  `PROGRESS_ARCHIVE.md` (checked: same bytes as the moved lines). New `STATUS.md`; CLAUDE.md "Read first" points at it.
  `DATABASE_SCHEMA.md` describes the backups. Debug build clean, 538 tests, 533 passed, 5 skipped.
- Phase 5, part 1: `.github/workflows/ci.yml` (push + pull request, windows-latest, .NET 10, runs both test projects). Checked in a
  clean clone with `APPDATA` pointing at an empty folder: both test projects build and pass without Dalamud (488 + 50 tests), and the
  plugin build fails there with the SDK's "Dalamud installation not found", as expected. For the plugin build, the installed
  Dalamud.NET.Sdk 15.0.0 reads `DALAMUD_HOME` (`Sdk.props`), goatcorp's SamplePlugin workflow downloads
  `https://goatcorp.github.io/dalamud-distrib/latest.zip` (currently 15.0.4.3, the same as the local install; an `api16/` folder
  exists, so `latest` will move to API 16), and a build with `DALAMUD_HOME` set to a copy of the local 15.0.4.3 produced `latest.zip`
  in the clean clone. Not run on GitHub yet.
- Phase 5, part 2 (user: "Keep it all in the monorepo"): the workflows live at the monorepo root, not in this folder (which
  Publish-Release pushes to the release repo). `.github/workflows/wardrobe-ci.yml` (was `ci.yml`) runs on changes under
  `plugins/Wardrobe/`. `.github/workflows/wardrobe-release.yml` runs on a `wardrobe-v<version>` tag (a bare `v*` would fire for every
  plugin in the monorepo): checks tag = csproj `<Version>` and a CHANGELOG section, downloads dalamud-distrib (fails if its major
  differs from the Dalamud.NET.Sdk major), tests, builds, checks the zip manifest, commits `repo.json` to the monorepo main, then
  `git subtree push` to ventechxiv/Wardrobe and `gh release create v<version>` there (needs secret `WARDROBE_RELEASE_TOKEN`; the
  combined plugin repo stays a manual step). The tag/changelog check and the `repo.json` rewrite were run locally in Windows
  PowerShell 5.1 against the real files (correct results; pass for 1.0.0.8, fail for a wrong version or tag). README "Releasing"
  updated. Not run on GitHub yet.
- Phase 6: "Experimental" marking from one list, `ExperimentalFeatures` (Wardrobe.UI): Wardrobe Studio, background removal, job
  automation, "Wear for everyone", Change item apply. Inline badge (hover for what isn't confirmed) in the Studio window, Standardize
  Portraits, the Automation and Automate Outfit windows, and next to Apply / Change and Wear and Wear for everyone; tooltip note on
  the toolbar Studio button, the Automate button and the fixed-width Remove Background buttons (Save Outfit, screenshot editor);
  "(Experimental)" on the card menu's Remove Background item (same ImGui ID). Nothing disabled or hidden; removing a feature from
  the list removes all its marks. No test: the UI project needs Dalamud. Debug build clean, 538 tests, 533 passed, 5 skipped.
- CI on Linux: `wardrobe-ci.yml` now runs on ubuntu-latest, with a concurrency group that cancels an older run on the same ref
  (paths filters were already there). No Linux here (no WSL or Docker) and not pushed, so it hasn't run: reviewed the tests and the code
  they cover instead. Expected to fail on Linux: `DownloadWatcherTests.Partial_downloads_and_files_still_being_written_wait` (Windows file
  locking, see STATUS.md). Checked and fine: path handling normalises backslashes, the rooted `C:` image path test is ignored either way,
  name-based case checks, SQLite's Linux native. `wardrobe-release.yml` stays on Windows.
- Test fixes: `DownloadWatcherTests.Partial_downloads_and_files_still_being_written_wait` now runs only on Windows
  (`Assert.SkipWhen(!OperatingSystem.IsWindows(), ...)`, the opt-in tests' mechanism); the watcher is unchanged. The intermittent
  failure was found by looping `dotnet test`: 1 failure in 30 sequential runs, `DownloadWatcherTests.Same_content_as_an_ignored_file_is_recognised_by_hash`
  (expected AlreadyImported, got Ready). Cause: not timing in the watcher but the test fixture. `Zips.Make` let `ZipArchive` stamp
  each entry with the current time (2-second resolution), so two `Zips.TexTools()` calls either side of a 2-second boundary gave
  different bytes and a different hash (reproduced with a 12-line script: same instant equal, 2.1 s apart different). Test zips now
  use a fixed entry date. No product change. Afterwards: 20 runs as two parallel loops (machine busy), all passed; 538 tests,
  533 passed, 5 skipped on Windows. 30 passing runs couldn't prove a 1-in-30 flake gone; the cause is proven directly instead.
- Release order fixed (user's order, 2026-12-20). Before, the workflow pushed the release repo's main (players see repo.json) and only
  then created the GitHub release, so players could be offered a download that didn't exist yet, and it published monorepo main
  rather than the tagged commit. Publishing is now `.github/scripts/wardrobe-publish.ps1`: (1) plugins/Wardrobe on main must match the
  tag apart from repo.json, (2) repo.json committed and pushed to monorepo main, fast-forward only, (3) `git subtree split` ->
  split sha, (4) split pushed to the release repo as `refs/tags/v<version>` only, (5) release created from that tag (`--verify-tag`)
  with latest.zip and the asset checked, (6) split pushed to release main, fast-forward only; players see it only here. Reruns skip
  finished steps (repo.json left alone once it offers the version, so the split sha is stable); stops if the tag is on another
  commit or main already offers a newer version. `Test-WardrobePublish.ps1` runs it against local bare repos with a `gh` stand-in:
  8 scenarios (first run, rerun, missing asset then rerun, tag on another commit, Wardrobe changed after the tag, other project
  changed, release main edited, downgrade), 27 checks, all pass; two deliberately broken copies (main pushed before the release,
  tag mismatch ignored) were caught. One harness run hung once in a local `git push` between bare repos during setup (not in the
  script); the rerun finished. Not run on GitHub.
- Pre-push checks: `Test-WardrobePublish.ps1` now runs the script in the harness's own edition and passes 30/30 under PowerShell 7.5.4
  (installed as the `PowerShell` dotnet tool; 7.6's package wouldn't install as a tool) and under 5.1, no behaviour differences
  found. New checks: repo.json is written as UTF-8 without BOM (now explicit, not the .NET default), the commit is exactly the
  written file, and the diff against the tagged commit touches only AssemblyVersion, TestingAssemblyVersion, LastUpdate and the three
  links (12 lines) on a copy of the real repo.json. The harness itself lost a bare `--` (PowerShell eats it when calling a function);
  the publish script has none. Release checkout confirmed `fetch-depth: 0`. Added `timeout-minutes` 20 (release) / 15 (CI) and
  `GIT_TERMINAL_PROMPT: "0"` on the publish step. actionlint 1.7.12 (winget): no findings; its shellcheck/pyflakes rules were off
  (not installed), which only affects CI's two `dotnet test` bash lines.
- Test repo mode for the release workflow: `workflow_dispatch` with `target_repo` (default ventechxiv/Wardrobe) and `tag`; tag pushes
  still always publish to ventechxiv/Wardrobe. Inputs reach the scripts through env only. With another target the publish script
  skips steps 1-2 and commits repo.json (links to the test repo) on a local branch at the tagged commit that is never pushed; that
  commit uses the tagged commit's time for its dates and LastUpdate so reruns make the same split. Test tags are
  `wardrobe-test-v<version>` (accepted only for a test target; pushing one doesn't match the `wardrobe-v*` trigger). The checkout
  now uses `refs/tags/<tag>` and the tagged sha comes from the tag, not github.sha. Harness: 3 test-mode scenarios (publish without
  touching monorepo main, rerun = same commit, Wardrobe changed on main after the tag), 42 checks pass under PowerShell 7.5.4 and
  5.1. The workflow's tag-check step, run on its own against the real csproj/CHANGELOG: real tag → production accepted, test tag →
  production refused, test target accepted, version mismatch and a malformed repo refused. actionlint: no findings.

### Not verified yet (needs the game)
- [ ] The Experimental badges and tooltip notes show at the listed spots and don't push buttons out of place (UI scales 100%/150%).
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

Older entries (before 2026-12-05): `PROGRESS_ARCHIVE.md`.
