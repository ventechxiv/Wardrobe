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
