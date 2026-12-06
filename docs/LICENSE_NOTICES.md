# Third-party notices

Wardrobe itself is MIT-licensed (see ../LICENSE).

| Component | License | How Wardrobe uses it |
|---|---|---|
| Dalamud / Dalamud.NET.Sdk | AGPL-3.0 | Plugin host and build SDK (not redistributed) |
| Penumbra.Api | MIT (© Ottermandias) | NuGet reference for IPC contracts |
| TexTools / xivModdingFramework | GPL-3.0 | Not used, not copied (would bind Wardrobe's licence); behaviour reference only |
| Penumbra.GameData | none | Not used, not copied |
| Glamourer.Api | MIT (© Ottermandias) | NuGet reference for IPC contracts (outfits, "Wear this"); removed and restored 2026-12-01 |
| Microsoft.Data.Sqlite / SQLitePCLRaw | MIT / Apache-2.0 | Local database |
| Microsoft.Extensions.DependencyInjection | MIT | Service composition |
| SharpCompress 0.50.12 | MIT (© Adam Hathcock) | Reading downloaded .7z and .rar archives (approved by the user 2026-12-01); redistributed with the plugin |
| LiteDB 5.0.21 | MIT (© Mauricio David) | Reading a copy of Penumbra's `mod_data.db` (notes, local tags, favourites, import dates); redistributed with the plugin |
| Microsoft.ML.OnnxRuntime.DirectML 1.24.4 | MIT (© Microsoft) | Runs the background removal model locally, GPU via DirectML with CPU fallback (approved by the user 2026-12-06); redistributed with the plugin |
| Microsoft.AI.DirectML 1.15.4 | Microsoft DirectML redistributable licence (permits redistribution with applications) | GPU back end of ONNX Runtime; DirectML.dll redistributed with the plugin |
| ISNet anime segmentation model (`isnetis.onnx`, skytnt/anime-seg, revision 493cb608) | Apache-2.0 | Background removal model. **Not redistributed:** downloaded from Hugging Face only after the user agrees, checked by SHA-256, stored in Wardrobe's config folder. Screenshots never leave the PC |
| xUnit | Apache-2.0 | Tests only |
| FFXIVClientStructs | MIT | Native engine research (bundled with Dalamud) |
| Lumina | WTFPL | Game data (bundled with Dalamud) |

**Not used:** Penumbra source code (no license; all rights reserved). See `NATIVE_ENGINE_RESEARCH.md`. Some files were read for
behaviour only (item swap, `MetaApi` manipulation-string format, `MetaDictionary` JSON shape); nothing was copied.

Wardrobe never redistributes mod assets. Exported organisation data contains only metadata Wardrobe generated or the user entered.
