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

### Open (accepted for now)

| # | Severity | Finding |
|---|---|---|
| 9 | Low | "Delete the Whole Family" deletes every variant, including ones of another character profile that the card doesn't show (the count shown includes them). Only possible when a family mixes profiles via Move to Outfit Family. |
| 10 | Low | Grouped view uses the family's favourite star; variants' own stars are not shown or filtered on until the view is expanded. |
| 11 | Low | If the screenshot editor is closed and reopened on the same picture while a removal is still finishing (cancel too late), that mask file is left unused in outfit-images. |
| 12 | Low | A Studio background image that is replaced stays in outfit-images (small; not referenced). |
| 13 | Low | A family change made in the few milliseconds before families finish loading would be overwritten by the load (the gallery shows no family actions' results until then, so practically unreachable). |
| 14 | Low (pre-existing) | Other settings writers (`ui.outfits` preferences, panel layout, screenshot settings…) use the same unordered write pattern as #2; impact is a preference reverting after very quick changes. |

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

Build clean; 522 tests, 517 passed, 5 skipped (opt-in real-library tests).
