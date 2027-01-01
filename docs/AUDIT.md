# Audit log

Code audits of Wardrobe, newest first. Severity: **High** (data loss, crash, privacy), **Medium** (wrong result users will hit),
**Low** (edge case, cosmetic, leak). Tests named here run the production classes, not copies.

## 2026-12-07 — 1.0.0.0 / 1.0.0.1 (background removal, Wardrobe Studio, outfit variants)

Scope: `Wardrobe.Segmentation`, `Core/Imaging`, `Core/Studio`, `Core/Outfits/OutfitFamilies`, `UI` (screenshot editor masking,
`BackgroundRemover`, `PictureRenderer`, `StudioPainter`, `StudioWindow`, `PortraitBatch`, `ManageVariantsWindow`, `OutfitDeleter`,
Outfits tab variants and toolbar), capture hint (`DalamudCaptureHost.PlayerOnScreen`), packaging. Not run in game.

### Fixed

| # | Severity | Finding | Fix |
|---|---|---|---|
| 1 | Medium | "Add Variant from Current Look" could lose the new variant: Save Outfit closed its window (on a thread-pool continuation) before reporting the save, and the Outfits tab drops the pending variant as soon as that window is closed. If a frame was drawn in between, the outfit was saved but not added to the family. | `SaveOutfitWindow` reports the save before closing. |
| 2 | Medium | Settings writes could land out of order. The settings store writes on the thread pool, so two quick changes (dragging a variant past several rows, two preset changes) could store the older value last; after a restart the families or Studio defaults were an earlier state. | `OutfitFamilies` and `StudioService` write one at a time, in order (families serialise the current state inside the write). Test `Quick_changes_are_stored_in_order_so_the_latest_wins` (fails on the old code). |
| 3 | Low | `OutfitFamilies.CreateAsync` ignored its `favourite` argument, so a family made from a favourite outfit (Add Variant, Make Family) lost its star. | Passed through. Test `A_family_made_from_a_favourite_outfit_stays_a_favourite` (fails on the old code). |
| 4 | Low | A failed family save surfaced as "A task was canceled" (`ContinueWith(OnlyOnRanToCompletion)`), hiding the real error. `AddAsync` also built on a family snapshot taken outside the lock. | Awaited save returns the store's own error; `AddAsync` uses the current family inside the lock. |
| 5 | Low | Cancelling background removal showed an ONNX Runtime error: `RunOptions.Terminate` makes `Run` throw `OnnxRuntimeException`, so the task faulted instead of being cancelled. | Rethrown as `OperationCanceledException` when cancellation was requested. |
| 6 | Low | Each model load (again after every 90 s idle unload) leaked a native `SessionOptions`. | Disposed after the session is made. |
| 7 | Low | Closing the Studio window silently kept a Standardize Portraits run, so its Undo disappeared. | Undo stays until Keep, the next run, or Wardrobe unloading (`PortraitBatch` is disposed by the container and keeps then). |
| 8 | Low | Studio Framing opened from a family card previewed the variant's own category preset, while the card uses the family's category. | Window gets the card's category. |

### Fixed after 1.0.0.2 (open findings 9–14)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 9 | Low | "Delete the Whole Family" deleted every variant, including ones of another character profile that the card doesn't show (the count shown included them). Only possible when a family mixes profiles via Move to Outfit Family. | The card's popup and Manage Variants delete only the variants visible for the current profile and say how many of another profile stay. Manage Variants marks those rows with the profile's name. |
| 10 | Low | Grouped view used only the family's favourite star; variants' own stars were not shown or filtered on until the view was expanded. | A family card is a favourite if the family or any variant is. Behaviour change: un-starring a family card also clears its variants' stars (otherwise the star could not be turned off). Test `A_starred_variant_stars_its_family_card` (fails on the old code). |
| 11 | Low | If the screenshot editor was closed and reopened on the same picture while a removal was still finishing, that mask file was left unused in outfit-images. | Resetting the editor deletes the mask of a removal that finishes after it was dropped. |
| 12 | Low | A Studio background image that was replaced stayed in outfit-images. | Replaced or deleted presets' images are deleted once no preset, the current draft or an outfit uses them. Behaviour change: closing the Studio window discards unsaved preset edits (needed so the draft's image is not kept by a closed window). |
| 13 | Low | A family change made before families finished loading would be overwritten by the load. | `LoadAsync` is shared (retried after a failure) and every change waits for it. Test `A_change_made_while_families_load_keeps_the_stored_families` (fails on the old code). |
| 14 | Low (pre-existing) | Other settings writers (`ui.outfits` preferences, panel layout, screenshot settings…) used the same unordered write pattern as #2. | Fixed in the store for every key: `SqliteImportStore.SetAsync` takes a ticket per call and skips a write that a newer one for the same key has overtaken; writes run one at a time. Test `Rapid_settings_writes_end_with_the_newest_value` (real SQLite store; fails on the old code). |

Not run in game: the delete popup note, Manage Variants marks, Studio close/background cleanup.

### After the 1.0.0.3 in-game report (2026-12-09)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 15 | Medium | Choosing another variant in a card's dropdown did nothing while a variant of that family was worn: the gallery showed the worn variant before the chosen one. (Missed by the audit: the only test covered the worn case alone.) | The chosen variant comes first, then the worn one, then the default. New families start with no choice (they had the first variant chosen, which would have hidden the worn one). Test `Choosing_a_variant_switches_the_card_even_while_another_is_worn` (fails on the old code). |

## 2026-12-09 — Audit of 1.0.0.4 (variant choice before worn)

Scope: `OutfitFamilies.Group` order and `CreateCore`, every reader of `SelectedId`/`DefaultId` (`ManageVariantsWindow`, card dropdown,
picture menu), wear paths (card Wear This, list Wear This, automation Resume), `Fix`/`Normalize`/`PruneCore`. Fix confirmed in game by
the user (switching variants while one is worn).

### Fixed

| # | Severity | Finding | Fix |
|---|---|---|---|
| 16 | Low | Manage Variants marked "shown on the card" on the chosen variant or, without a choice, the default, but the card shows the worn variant before the default, so the mark could name the wrong variant. | The mark is now "chosen on the card" and only on the dropdown choice (the default keeps its own mark). |

### Open (accepted)

| # | Severity | Finding |
|---|---|---|
| 17 | Low | Families made before 1.0.0.4 stored their first variant as chosen, so they keep showing it instead of the worn variant until the user picks another in the dropdown. Clearing it on load would also clear real choices (the stored value can't tell them apart). The dropdown still marks the worn variant. |

### Checked, no finding

- A chosen variant that is deleted, moved out or ungrouped clears the choice (`Fix`), and the card falls back to the worn variant, then
  the default. Test `A_chosen_variant_that_leaves_the_family_hands_the_card_back_to_the_worn_one`.
- A chosen variant of another character profile isn't visible, so the card skips it the same way.
- Choosing updates the in-memory family before the save, so the card switches on the next frame; choosing before families load is not
  possible (the gallery has no families until `Loaded`).
- Wear This on a card wears the shown (chosen) variant, so card and worn agree; nothing else in the UI assumed a family starts with a
  choice.

Build clean; 527 tests, 522 passed, 5 skipped.

### Checked, no finding

- Model download: pinned Hugging Face revision, size cap while streaming, SHA-256 checked before the file is moved into place, partial file
  deleted on any failure, only on the user's click. User-Agent is generic. No screenshot or user data is sent anywhere.
- Native loading: DirectML.dll and onnxruntime.dll loaded by full path from Wardrobe's folder (not System32's DirectML); a second resolver
  registration after a plugin reload is caught. ONNX Runtime telemetry is disabled. The segmenter is disposed with the service container.
- Originals are never written: the mask and the cut-out are new files; `PictureFiles` includes the mask, so deletes (outfit, variant,
  family, batch Undo/Keep) only remove files no other outfit uses, including pictures shared by Duplicate as Variant.
- `PlayerOnScreen` (WorldToScreen, LocalPlayer) runs on the framework thread inside the capture update, before the frame is taken.
- Studio is render-time only; turning it off or deleting presets never changes outfits. Deleting a custom preset clears assignments to it.
- Families never nest and an outfit is in at most one (normalised on load: duplicates, empty families, invalid default/selection).
- Licences: ONNX Runtime (MIT), DirectML redistributable, ISNet model (Apache-2.0, not redistributed) are listed in `LICENSE_NOTICES.md`.

Build clean; 522 tests, 517 passed, 5 skipped (opt-in real-library tests). After fixing 9–14: 525 tests, 520 passed, 5 skipped.

## 2026-12-10 — Automation did nothing on login (in-game report)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 18 | High | Job automation never applied on login unless Wardrobe's Outfits tab had been opened first: the outfit list was read only when that tab was first drawn, so at login automation found no outfits and reported "its outfit no longer exists" (seen in game on Ninja). Job changes after opening the window worked, which hid it. | Outfits are read at startup (before automation loads), and automation reads the list again before deciding a rule's or the default outfit is gone. Test `Logging_in_before_the_outfit_list_was_read_still_wears_the_jobs_outfit` (fails on the old code). |

Checked, no finding: profiles, automation rules and settings are read at startup; outfit families and Studio are only used by the
Outfits tab. Build clean; 528 tests, 523 passed, 5 skipped. Not yet confirmed in game.

## 2026-12-15 — Eye mods not kept (in-game report)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 19 | Medium | Outfits never kept shader frameworks (Iris Framework "Aurora Iris Eyes", "Vanilla Plus Eyes"): shader packages were classed as "Other", which no capture preset includes, so no saved outfit had one. Worse, wearing a complete-appearance outfit switched such a framework off when it also shipped sample eyes on the same iris material as the outfit's eye mod (Aurora Iris vs "Blind Eye"), leaving the eye mod without the shader it needs. Found from the user's library: the eye mods were saved, their frameworks were not. | Shader packages are "Required dependencies": a framework the character loads is captured with the look, and an enabled one not listed among the character's files is offered as inferred. Mods that supply shaders are shared foundations, never switched off to make room for an outfit (existing outfits benefit without being saved again). Tests `An_eye_mods_shader_framework_is_captured_with_the_look`, `Wearing_eyes_never_switches_off_the_shader_framework_they_need` (both fail on the old code). |

Not verified: whether Penumbra lists shader packages among the character's files (the inferred path covers both). Build clean;
530 tests, 525 passed, 5 skipped. Not yet confirmed in game.

## 2026-12-15 — Eye mods still switched off (in-game report)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 20 | Medium | Wearing a complete-appearance outfit switched off an enabled mod that shares files with the outfit even when the outfit's mod already outranks it on every shared file ("My custom eyes rework", priority 1, vs the outfit's "Blind Eye", priority 10, on the same iris material). Switching it off changes nothing visible but breaks the user's own setup. Found by running the production planner on the user's outfits and collection (read-only copies). | Mods that lose every shared file to an outfit mod with a strictly higher priority (the saved priority when the outfit restores priorities) stay on and are listed in a warning. Equal or higher priority rivals are still offered to be switched off. Test `An_eye_mod_the_outfit_already_outranks_stays_on_but_a_rival_that_would_show_is_switched_off` (fails on the old code). |

Also found: the game was still running 1.0.0.6, so #19 (Aurora Iris kept) was not installed yet. On current code no saved
outfit's plan switches Nebula Eyes off; what switched it off is not known yet. Build clean; 531 tests, 526 passed, 5 skipped.
Not yet confirmed in game.

## 2026-12-31 — Audit of 1.3.1.0 (everything since 1.0.0.8)

Scope: Wear all / Remove all, mod options, Always on, option and priority undo, "Hide my weapon", backup pruning, imports, automation, saving outfits;
game log, crash reports, stored data. Read, not run in game. Tests: 618, 613 passed, 5 skipped. No package with a known vulnerability.

### Fixed (released in 1.3.2.0)
| # | Severity | Finding | Fix |
|---|---|---|---|
| 21 | Medium | Real mods were refused as "Suspicious compression ratio" (limit 200:1). Plain mask, id and normal textures compress 275:1 to 1025:1. | No limit per file; the 8 GB total stays. Files refused for this and still there are checked once more at startup and wait for the user, never imported automatically. |
| 22 | Medium | "Hide my weapon" set the game's own flag on the character. The game's fingerprint of the worn gear reads it, so portraits looked mismatched on every job (seen live on 2026-12-30), and Glamourer could save outfits with the weapon hidden. | Only the mark on each weapon is set, which is what the game's own rule for showing weapons looks at. The character's flag is never changed, and `HideWeapons` (hooked by Glamourer) is no longer called. |
| 23 | Medium | "Capture my current look" replaced an edited outfit's saved look with nothing when reading the look failed. | The outfit keeps everything it holds and the dialog says why. |
| 24 | Medium | Undo on the Outfits tab could put one character's look on another. | The record knows its character (content id) and is refused on another; it works again once that character is back. Automation's "restore the look from before" is covered too. |
| 25 | Low | If nothing went on after a mod's priority was raised, "Remove all" could not put the priority back. | It goes back at once, unless items of the mod are still worn. |

### Checked, no finding
- Wear ledger, option undo, Always on ceilings, automation requests, import staging and limits on nested files, backup pruning.
- No Wardrobe warnings or errors in the current log. Three crash reports (2026-12-29 and 30): Wardrobe is not in any failing call stack. One is an internal
  .NET error whose cause the report does not show.
- Stored database: integrity and references are fine.

## 2027-01-01 — Repeated audit until clean (release candidate after 1.3.1.0)

Scope: the whole plugin, each pass read by fresh reviewers; every finding checked in the code before it was fixed. Read and unit tested, not run in game.
Numbers 26 to 33 belong to unreleased work in another branch.

### Pass 1 (released in 1.3.2.0)
| # | Severity | Finding | Fix |
|---|---|---|---|
| 34 | High | Saving an outfit deleted the background mask just made for its picture. | The mask is kept with the picture; the one it replaced is removed when nothing uses it. |
| 35 | High | Save Outfit: a slow read of the look, a screenshot or an import started for one outfit could land in the next one opened. | Every opening has its own number. Late results are dropped and their files removed. The automation window is guarded the same way. |
| 36 | Medium | When Penumbra could not be read, capturing or saving dropped the outfit's mods or their options. | `LookCapture.ModsProblem`: the outfit keeps what it has and the reason is shown; a save that needs fresh options fails instead. |
| 37 | Medium | Just after changing character, outfits, options and priorities could still go to the earlier character's collection. | `ModLibraryService.CurrentCollectionAsync` asks for the live collection before every plan and save; an outfit planned for another collection is refused. |
| 38 | Medium | Customize+ and Simple Heels values an outfit applied were treated as belonging to the next character too. | Kept per character (`FollowCharacterAsync`). |
| 39 | Medium | An outfit without saved priorities, but with that part ticked, got no ranking at all. | Saved priorities count only when there are any; mods without one are ranked by Smart Priority. |
| 40 | Medium | Automation and a click could put two outfits on at once, and an older waiting request replaced an outfit worn by hand. | One outfit at a time (the other is refused or waits). Wearing by hand drops requests from before the click. |
| 41 | Medium | "Restore the look from before automation" could go back too far or not far enough after undoing or wearing by hand. | Undoing the record clears it; wearing by hand joins it. |
| 42 | Medium | Undo turned mods that followed a parent collection into ones with settings of their own. | They follow the parent again. |
| 43 | Medium | Undoing a priority on such a mod threw away options chosen since. | Options that differ from the parent's are kept, with the earlier priority and state. |
| 44 | Medium | Renumbering priorities could change which mod wins against inherited mods. | Refused when a step would change that order. |
| 45 | Medium | Removing an item change put the whole old look back, also on another character. | Only that slot goes back, on the same character, if it still shows the item. |
| 46 | Medium | Two clicks on Import installed a mod twice; automatic import could run before the mod list was read and installed known mods again from archives. | One install per file; automatic import waits for the list and skips installed names. "Import all" asks first when a name is installed. |
| 47 | Medium | A new character profile could get the number, and so the automation, of a deleted one. | Numbers still mentioned by rules or reservations are not used again. |
| 48 | Medium | "Wear for everyone" did nothing, silently, when its window was closed or Wardrobe was busy. | The window says the copy is installed but off. |
| 49 | Medium | Failures of undo, wearing after a preview, picture import, Studio presets and deleting a profile were not shown (deleting even said "deleted"). | Every failure reaches the message line. |
| 50 | Medium | Background removal: "Keep" was undone when a running removal finished. | The choice at that moment counts. |
| 51 | Low | Undo whose Glamourer part failed could not be repeated. | Only the look is left to undo. |
| 52 | Low | Folder renamed only in upper or lower case: the old name stayed stored. | The stored name follows. |
| 53 | Low | A file taken off "ignored" was imported automatically; a refused one was not checked again. | It waits for the user; refused files are checked again. |
| 54 | Low | Settings saved quickly after one another could be written in the wrong order. | Written in the order they were made. |
| 55 | Low | Studio presets changed right after start could be overwritten by the first read. | Every change waits for that read. |
| 56 | Low | A half-written export blocked the next one; unloading during a background removal could take the model away under it. | The leftover is removed; unloading cancels first. |
| 57 | Low | With Dalamud windows allowed outside the game, the character was looked for in the wrong place in screenshots. | Positions are taken relative to the game window. |
| 58 | Low | After logging in, the character's profile was sometimes only chosen after a collection change. | Chosen at each login. |
| 59 | Low | Small window faults: buttons sharing an id in Conflicts and the category list, old "who shows" answers and results, dragging variants sideways, lost unsaved Studio edits on rename, double import of a design, a cancelled profile coming back, a picture changed elsewhere overwritten, reservation errors hidden, the backup looked up every frame. | Fixed one by one. |

### Pass 2 (three fresh reviews of pass 1)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 60 | Medium | Two automatic downloads of the same mod (different files) were both installed: the name check read a list from before the first import. | The list is read again before the check when it is out of date. |
| 61 | Medium | "Import all" skipped a package when another package of the same archive had just installed a mod with that name (from #34–#59). | Names are compared with the mods that were there before the archive. |
| 62 | Medium | Ranking an outfit's mods switched on mods the outfit deliberately leaves off. | Mods that are off are not ranked. |
| 63 | Medium | Undoing outfits left raised priorities behind when another outfit had switched the mod off (with a false "you changed it" warning), or when history was off. | The undo record keeps the raises themselves and lowers them after the on/off states; merged records keep one way back per mod. |
| 64 | Low | A failed archive offered only a plain Retry, without the package choice or the warning that it may already be imported. | Failed files offer the same buttons as other archives and always ask first. |
| 65 | Low | Penumbra's own auto-import setting was read only at startup, and an unreadable setting was ignored. | Read again for each file; automatic import waits while it cannot be read. |
| 66 | Low | Files from a folder that is no longer watched could still be imported automatically. | Blocked with a reason. |
| 67 | Low | Choosing another mod folder in Penumbra was not noticed until a restart. | Wardrobe follows `ModDirectoryChanged` and reads every mod again. |
| 68 | Low | Automation forgot the look from before when it could not be put back. | The look part is kept for the next try. |
| 69 | Low | An undo that needed a second try left automation's old starting point in place. | Undo records carry an id that survives the first try. |
| 70 | Low | After automation restored the earlier look, Undo still offered the last outfit and went the wrong way. | A full restore clears it. |
| 71 | Low | Removing two item changes on the same slot in the order they were made ended on an item the user never chose. | The first hands its "before" to the one worn over it. |
| 72 | Low | Wearing an outfit went on when the mods' settings could not be read, so Undo would have switched everything off. | Nothing is changed and the reason is shown. |
| 73 | Low | Messages in "Change item" were not shown while no target was picked. | Shown at the top of the window. |
| 74 | Low | Dragging a variant in the gap between two rows swapped them every frame (from the drag change in this audit). | The zones no longer overlap. |
| 75 | Low | Saving an outfit after only its crop was edited could bring back a picture replaced in the gallery meanwhile. | The current picture is kept. |
| 76 | Low | Retake Screenshot, and deleting an outfit while its picture was being edited, left unused background files behind. | Both clean up. |
| 77 | Low | Previewing or wearing from another window asked its question on a hidden tab. | The Outfits tab is brought to the front. |

### Pass 3 (three fresh reviews of passes 1 and 2)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 78 | Medium | A download held back because a mod of that name is installed was imported by itself once that mod was deleted (or another mod folder chosen). | Holding it back is a stored decision; Import still works by hand. |
| 79 | Low | After Penumbra's import settings could not be read once, waiting downloads stayed waiting. | Read again every check; a change wakes the queue. |
| 80 | Low | A new profile could take over a deleted profile's Studio preset. | Deleting a profile removes its preset choice. |
| 81 | Low | Mod pictures looked up while Penumbra was reloading stayed missing. | Looked up again when Penumbra comes back. |
| 82 | Low | An outfit that was refused, or rolled back after a failure, counted as worn for automation and as a manual outfit. | Refusals make automation try again; only a worn outfit counts. |
| 83 | Low | The merged automation record forgot that a raised mod followed a parent collection. | Kept with the mod. |
| 84 | Low | Undo lowered a mod marked "Always on" since. | Left alone like its other settings. |
| 85 | Low | Wearing an item change a second time over another lost the item worn before both. | Handed over first. |
| 86 | Low | Automation's starting point mixed two collections when the character got another one. | The mods of the current collection go back; the look goes back to the earliest. |
| 87 | Low | A full collection snapshot right after changing character could list the other character's mods. | The current collection is read first. |
| 88 | Low | Remove Background did nothing on a picture saved with its cut-out switched off. | Switched on. |
| 89 | Low | A failed "Upgrade Appearance Snapshot" left the outfit marked as upgraded. | Put back, so it can be tried again. |
| 90 | Low | Changing the capture mode of a saved outfit replaced its saved body scaling and heels. | Kept, like its look. |
| 91 | Low | Studio brightness above 1.0 did nothing for picture backgrounds. | The slider ends at 1.0 there. |

### Pass 4 (three fresh reviews of passes 1 to 3)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 92 | Medium | A permanent copy of an item change lost textures that the mod's other pieces share with the moved item (a top and legs using one texture). | Materials and textures the remaining models and materials use stay in the copy. |
| 93 | Low | A download that arrived while Penumbra was away stayed waiting, and mods changed meanwhile were not noticed. | The library is read in full each time Penumbra comes back. |
| 94 | Low | A failed full scan counted as done. | Only a successful one does. |
| 95 | Low | An error on the Imports tab stayed after its cause was gone. | Cleared at the next successful look. |
| 96 | Low | The merged automation record could drop a priority or options the user chose between two outfits (from #83). | Set priorities go back first; raises are then lowered only from the value Wardrobe set. |
| 97 | Low | The message after Undo or Wear This could be wiped at once (from this audit). | The old message is cleared before the work starts. |
| 98 | Low | Save Outfit could be pressed while the appearance, body scaling or heels were still being read. | Disabled until the reading is done. |

### Pass 5 (three fresh reviews; imports, library, database and engine came back clean)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 99 | Low | A permanent copy of an item change lost effect files that the mod's other pieces use. | Effects of the set stay in the copy. |
| 100 | Low | Removing an older item change took the item off although a newer change shows the same one. | It stays on, and the newer change remembers what was worn before. |
| 101 | Low | The first screenshot after each start ignored the remembered settings. | Read as soon as the Outfits tab or the save dialog opens. |
| 102 | Low | After recapturing one part, unticking and ticking another replaced its saved mods with the worn ones. | Only parts read from the character since use those. |

### Pass 6 (two fresh reviews of the parts that were not clean in pass 5)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 103 | Low | Item changes no longer counted as worn after Penumbra reloaded, so removing an older one took the item off again (#100). | They stay worn when they are put back. |
| 104 | Low | After recapturing one part of a saved outfit, other mods worn now were listed under "Saved before appearance capture", and ticking one saved it without its parts. | Listed by what they change, and saved with it. |
| 105 | Low | When a new capture mode could not be read, the dialog kept the new mode with the old mods, and the warning stayed. | The earlier mode comes back; the warning goes at the next success. |

### Pass 7 (two fresh reviews)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 106 | Low | An outfit planned within a second of switching a mod in Penumbra could use the old on/off state. | The list is read again first when it is out of date. |
| 107 | Medium | When Customize+ started after Wardrobe, a new outfit was saved without body scaling and nothing said so. | The save dialog looks for Customize+ and Simple Heels again, and includes one that appeared. |

### Pass 8 (one fresh review of the windows, the plugin and the last fixes)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 108 | Medium | #107 did not work with Simple Heels running: reading the heels found Customize+ first, so nothing looked new. | The dialog looks for both before it reads anything. |
| 109 | Low | Wearing an outfit said its body scaling could not be restored although it was, when Customize+ had started after Wardrobe. | Looked for again before the warning. |
| 110 | Low | Revert (Studio), Undo and Redo (background brush) and Recapture left the window's "greyed out" state unbalanced for a moment. | The condition is read once. All other buttons were checked for this too. |

### Pass 9 (one fresh review of all windows and the plugin)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 111 | Low | Undo after Reset in the background editor brought back the brush work but not sensitivity and feather. | Both come back. |
| 112 | Low | Ticking Customize+ or Simple Heels on an outfit saved without them saved nothing. | Ticking reads it from the character. |
| 113 | Low | Apply Crop during background removal saved the picture with its background. | Waits for the removal, or for choosing to keep the background. |
| 114 | Low | Switching a mod on or off right after changing character could change the other character's collection. | Refused with the reason, and the list shows the new collection. |

### Pass 10 (one fresh review of all windows, the plugin, and the library and outfit services)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 115 | Low | Two of the three places that switch a mod on or off left out why it was refused (#114). | Both say why. |
| 116 | Low | Undo reported "Simple Heels override not removed" when Simple Heels was not running and nothing had been applied. | Only removed when Wardrobe applied one. |

### Pass 11 (one more fresh review of the same parts)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 117 | Low | After Simple Heels was updated or switched off and on, Wardrobe still counted its earlier offset as applied: a new outfit saved that one, and Undo put it back. | Forgotten when Simple Heels starts again. |

### Pass 12 (one more fresh review of the same parts)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 118 | Low | The same as #117 for a temporary Customize+ profile. Undo also said the heel offset was "not removed" when Simple Heels had been switched off. | Dalamud reports when either plugin stops; what Wardrobe had set in it counts as gone from then on (replaces the fix of #117). |

### Pass 13: clean
No findings in the windows, the plugin, and the library, outfit and Customize+/Simple Heels services. The other parts came back clean earlier
and had no changes since: imports, library sync, database and Penumbra engine in pass 5; automation, priorities and item changes in pass 7.
All by reading code; what needs the game is in STATUS.md.

### Pass 14 (three fresh reviews of everything, asked for again)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 119 | Low | Changing job while the login outfit was still going on left the first job's outfit on. | Once the login job is known, another job counts as a change. |
| 120 | Low | Changing the capture mode while "Capture my current look" was still reading kept the old look with the new mods. | The new reading replaces the look too. |
| 121 | Low | Closing the automation window during its "Replace" question showed the question again for the next outfit. | Forgotten when the window opens. |

Imports, library sync, database and engine: no findings.

### Pass 15 (two fresh reviews of the parts changed in pass 14)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 122 | Medium | "Capture my current look" on an outfit without a saved look (such as an imported design) saved the look, but wearing the outfit did not put it on. | The look's boxes are ticked when its first look is captured. |

Outfits, automation, priorities, wearing and item changes: no findings.

### Pass 16 (one fresh review of every window and the plugin)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 123 | Low | After the first look of an outfit, or changing the capture mode away and back, "Advanced dyes" and mod settings could be ticked in one list and not in the other. | Both lists follow the captured parts. |

### Pass 17 (one more fresh review of every window and the plugin)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 124 | Low | Ticking any captured part ticked "Advanced dyes", "Mod options" and "Mod priorities" again after they had been unticked. | Only the box that changed has an effect. |

### Pass 18: clean
No findings in the windows and the plugin. The other parts had no changes since they came back clean: imports, library sync, database and
engine in pass 14; outfits, automation, priorities, wearing and item changes in pass 15.

### Pass 19 (three fresh reviews of everything, asked for again after the in-game check)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 125 | Medium | Automation took an outfit for "already worn" when only its advanced dyes, glasses, hat or visor, advanced customization, body scaling or heels were missing, and did not put it on. | Those are compared too before it is skipped. |
| 126 | Low | The Options tab kept saying the options could not be read after Penumbra came back. | Read again when Penumbra is back. |
| 127 | Low | Reading body scaling or heels again threw away the outfit's saved ones when the reading failed. | The saved ones stay, and the window says why. |

### Pass 20 (two fresh reviews of the parts changed in pass 19)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 128 | Low | The message of #127 stayed after a later successful reading, and the one for heels replaced the one for body scaling. | Each has its own line, which goes when it is read again. |
| 129 | Medium | Automation took an outfit for "already worn" while a mod that another job's outfit had switched on was covering it. | It is skipped only when wearing it would change nothing. |

### Pass 21 (two fresh reviews; windows and plugin: nothing found)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 130 | Medium | Change item (and permanent copies) took the wrong file when two ticked options of one mod change the same file: always the last one in the list. | The options win as in Penumbra: group priority, then option priority, then the first option of a group or the later group; metadata too. |
| 131 | Low | Rest of #129: automation still took an outfit for "already worn" while a mod it does not switch off was covering it. | Also worn again when Smart Priority would raise one of its mods. |

### Pass 22 (one fresh review of everything but the windows and the plugin)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 132 | Low | Rest of #130: in a permanent copy, an option group of the mod with a priority above 0 could win over the moved item. | The added group gets the highest priority of the mod's groups. |
| 133 | Low | An outfit with an "Always on" mod whose options were changed since never counted as worn, so automation put it on again each time. | The mod's own options decide, as when the outfit is worn. |

### Pass 23 (one fresh review of outfits, automation, priorities, options and change item)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 134 | Medium | Change item ignored a mod's Imc option groups (parts switched on and off), so the moved item could show or hide the wrong parts. | The ticked parts are worked out as Penumbra does and go along. |
| 135 | Low | Another mod on the target item could still change the moved item's metadata where the two items have the same value in the game. | All the target's values are written, not only those that differ. |
| 136 | Low | Rest of #125: automation also skipped an outfit that differs only in Viera ears or crests. | Compared too. Whether the weapon is shown is left out on purpose: "Hide my weapon" and the game switch that themselves. |

### Pass 24 (one fresh review of change item, options, outfits and automation)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 137 | Low | Rest of #136: a crest saved as off did not count (Glamourer leaves it out of the look then), so automation skipped the outfit while a crest showed. | A missing crest is read as off, and a missing apply mark as "not applied", as Glamourer does. |

### Pass 25 (one fresh review of outfits, automation and priorities)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 138 | Low | After half a minute logged out, Customize+ drops a temporary body profile by itself; Wardrobe thought it was still on, so automation skipped the outfit and a capture saved it. | Wardrobe forgets it too after such a break. |
| 139 | Low | An outfit with advanced dyes could count as not worn because of values the outfit before it had left in the same row, so automation put it on again each time. | Only the values the outfit has are compared. |

### Pass 26 (one fresh review of the last fixes, outfits, automation and the plugin)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 140 | Medium | #138 guessed by the time logged out whether Customize+ still had the temporary body profile. It can keep it much longer (character list), so Wardrobe could forget one that was still on and never remove it; a quick change to another character and back was missed. | No guessing: Wardrobe removes the profile it set at every login, so nothing is left on. |

### Pass 27 (one fresh review of #140 and of the files earlier passes left out)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 141 | Low | Switching Wardrobe off or updating it at the character list left its temporary Customize+ profile on. | Removed by its id, which needs no character. |
| 142 | Low | Outfit families: with two suggestions of the same name, the second "Make Family" did nothing. | Each button has its own id. |

### Pass 28 (one fresh review of all fixes since pass 19): nothing found

Every part was clean in its last review since it changed. Tests: 682, 677 passed, 5 skipped, 0 failed. By reading and tests only; what needs the game is in STATUS.md.

### "Always wear this item" (reviewed until clean)

| # | Severity | Finding | Fix |
|---|---|---|---|
| 143 | Low | With two mods for the same item, the box was ticked in both, though only one was marked "Always on". | The box belongs to the mod it was ticked in; the tooltip names the other one. |
| 144 | Low | A Glamourer design that has the item with its own dyes lost those dyes. | Left alone. Designs without gear get the item too; the tooltip says so. |
| 145 | Low | With the left ring ticked, the tick looked gone after leaving the mod or a restart, because the list opened on the right ring. | The list opens on the item that is always worn. |
| 146 | Low | A Glamourer design's advanced dyes for a slot could end up on the always worn item there. | Taken off again with Glamourer's "Revert" mark; see 147 for the item's own. |
| 147 | Low | A Glamourer design could take the always worn item's own advanced dyes off for good. | They go back on after the design. |
| 148 | Low | #147 left them out when Glamourer still listed them, though it can drop them a moment later. | Always sent again. |
| 149 | Low | The tooltip did not say that only normal dyes are remembered. | It does now. |

Four more rounds by fresh reviewers after the first; the last one found nothing. By reading and tests only.

### Accepted
- The gallery's "worn" badge compares weapons too, so it goes away on another job. Ignoring weapons would need proof of how Glamourer treats them across jobs.
- Renaming a mod's folder in Penumbra loses its corrections (known limitation).
- When a character gets another collection while automation is at work, "restore the look from before" puts back only the mods of the collection in use; the other one keeps what the outfit changed there (#86).
- Two item changes onto the same item, with another item put on by hand in Glamourer in between: removing both can bring back the item from before the first one (#100).
- Switching Wardrobe off at the character list leaves the heel offset it assigned: Simple Heels can only be asked to drop it while the character is there (#141).

## 2027-01-01 — Starred outfits and mods first (1.3.3.0)

Scope: the change itself and everything it touches, audited until a pass came back clean. Not run in game.

### Fixed

| # | Severity | Finding | Fix |
|---|---|---|---|
| 150 | Medium | A star click saved the whole outfit and so counted as an edit: sorted by "Recently edited", an un-starred outfit stayed in front, and Edit showed the click as "last changed". | The store sets only the star. Test `A_star_changes_nothing_else_about_an_outfit`. |
| 151 | Low | Double-clicking a star could also star the card that moved into its place. | The second press of a double-click is ignored. |
| 152 | Low | The pick lists for adding variants put starred outfits first without showing a star. | They stay in name order. |
| 153 | Low | The table view of the mods showed no star, so starred mods seemed out of order. | A star before the name. |
| 154 | Low | Un-ticking "Favourite family" in Manage Variants could leave the card starred, and the box could be empty on a starred card. Older bug. | The box shows and sets the same star as the card (`FamilyStars`). Test `A_family_star_goes_off_with_its_variants_stars_and_survives_ungrouping`. |
| 155 | Low | A star clicked while the same outfit was being saved could be lost. Older bug. | Saving an existing outfit leaves the stored star alone. Checked in the test of #150. |
| 156 | Low | "Ungroup Family" lost a star that only the family had. Older bug. | Its variants get the star. Same test as #154. |
| 157 | Low | "Make Standalone" on the last variant lost a star that only the family had (#156 left this out). | The outfit gets the star, in both menus. Same test as #154. |
| 158 | Low | A new family copied its outfit's star. Un-starring the outfit with variants not grouped left the copy, so the card stayed starred, and ungrouping starred every variant. | The copy is gone: the outfit's own star stars the card. Same test. Families made before keep their copied star until it is clicked on the card. |
| 159 | Low | The first fix of #158 went too far: starring and un-starring one variant also removed a star put on the family itself. | An outfit's star changes only that outfit. |
| 160 | Low | "Favourites" in the Studio's batch left out families whose card is starred. Older bug. | It takes what "favourites only" shows on the Outfits tab, with all variants. |
| 161 | Low | #156 missed a family shared by two characters: the other character's starred variant kept this character's card from handing its star over. | The star goes to the variants on this character's card. Test `Ungrouping_keeps_the_star_of_this_characters_card_when_another_characters_variant_is_starred`. |
| 162 | Low | The same gap for "Make Standalone" (#157): with another character's variant in the family, this character's last one lost the star. | "Last" now means the last one on this character's card. Same test as #161. |
