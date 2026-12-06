# Third-party notices

Wardrobe's own source code is licensed under the MIT License (see `LICENSE`, © 2026 ventechxiv).

This file lists every third-party component Wardrobe builds against, ships, talks to, or has consulted, with its license as verified on
2026-12-05 (see `docs/LICENSING_AUDIT.md` for how each was checked). It is not legal advice.

## 1. Shipped inside the release zip (`latest.zip`)

These files are redistributed with every Wardrobe release. Their license terms apply to those files.

| Component | Version | License | Copyright / author | Source | Attribution requirement |
|---|---|---|---|---|---|
| Penumbra.Api (`Penumbra.Api.dll`) | 5.19.2 | MIT (declared in the NuGet package metadata only; the GitHub repository has no LICENSE file) | Ottermandias | https://github.com/Ottermandias/Penumbra.Api (commit `6717d084`) | MIT notice |
| **Luna (`Luna.dll`)**, bundled by Penumbra.Api 5.19.1+ | 1.0.0+`8f51ded7` | **AGPL-3.0** | Ottermandias | https://github.com/Ottermandias/Luna (commit `8f51ded70f46`) | License text, source availability for the shipped binary, see §5 |
| Glamourer.Api (`Glamourer.Api.dll`) | 2.8.2 | MIT (NuGet metadata only; the GitHub repository has no LICENSE file) | Ottermandias | https://github.com/Ottermandias/Glamourer.Api (Glamourer commit `7b7ab859`) | MIT notice |
| SharpCompress | 0.50.12 | MIT | Adam Hathcock | https://github.com/adamhathcock/sharpcompress | MIT notice |
| LiteDB | 5.0.21 | MIT | Mauricio David | https://github.com/litedb-org/LiteDB | MIT notice |
| Microsoft.Data.Sqlite | 10.0.15 | MIT | .NET Foundation and Contributors | https://github.com/dotnet/efcore | MIT notice |
| Microsoft.Extensions.DependencyInjection (+ .Abstractions) | 10.0.15 | MIT | .NET Foundation and Contributors | https://github.com/dotnet/runtime | MIT notice |
| Microsoft.Extensions.Logging (+ .Abstractions), .Options, .Primitives | 9.0.0 | MIT | .NET Foundation and Contributors | https://github.com/dotnet/runtime | MIT notice (transitive, via Penumbra.Api) |
| System.IO.Hashing | 9.0.8 | MIT | .NET Foundation and Contributors | https://github.com/dotnet/runtime | MIT notice (transitive, via Penumbra.Api) |
| SQLitePCLRaw (core, provider, batteries) | 2.1.13 | Apache-2.0 | Eric Sink | https://github.com/ericsink/SQLitePCL.raw | Apache-2.0 notice |
| SQLite native library (`e_sqlite3`) | via SQLitePCLRaw.lib.e_sqlite3 2.1.13 | SQLite is public domain; the package is Apache-2.0 | SQLite authors / Eric Sink | https://sqlite.org | none required for SQLite; Apache-2.0 for the package |

## 2. Used at build time or in tests only (not shipped)

| Component | Version | License | Notes |
|---|---|---|---|
| Dalamud.NET.Sdk / DalamudPackager | 15.0.0 | AGPL-3.0 (Dalamud) / EUPL-1.2 (DalamudPackager) | Build SDK and packaging tool |
| DotNet.ReproducibleBuilds | 1.2.39 | MIT | Build settings |
| xUnit v3, xunit.runner.visualstudio | 4.0.3 / 4.0.1 | Apache-2.0 | Tests |
| Microsoft.NET.Test.Sdk, Microsoft.Testing.Platform | 18.12.0 / 2.5.2 | MIT | Tests |

## 3. Provided by the host at runtime (not shipped, referenced)

| Component | License | How Wardrobe uses it |
|---|---|---|
| Dalamud | AGPL-3.0 | Plugin host; Wardrobe is loaded by it and calls its public services. No Dalamud code is copied. |
| Lumina | WTFPL | Game data reading (`Wardrobe.GameData`, `tools/GameFileCheck`); referenced from the Dalamud install. |
| FFXIVClientStructs | MIT | Bundled with Dalamud; available for native-engine work. |
| ImGui bindings (via Dalamud) | Not separately verified in this audit (Dear ImGui itself is MIT) | UI drawing through Dalamud's bindings; nothing shipped. |

## 4. Other plugins Wardrobe talks to over IPC (no code used)

Wardrobe calls these plugins only through their published IPC labels and signatures. No code from them is included, copied or translated.
Interface names and signatures are used only so Wardrobe can work with these plugins.

| Plugin | Repository license | What Wardrobe uses |
|---|---|---|
| Penumbra | **None** (no license file on any branch checked; all rights reserved) | IPC via the Penumbra.Api package |
| Glamourer | Apache-2.0 | IPC via the Glamourer.Api package |
| Customize+ | Apache-2.0 | Raw IPC labels (`CustomizePlus.*`), checked against its `CustomizePlusIpc.*.cs` |
| Simple Heels | **None** | Raw IPC labels (`SimpleHeels.*`) |

## 5. Unresolved licensing concerns

1. **Luna (AGPL-3.0) is shipped in every Wardrobe release** (0.1.0.0 – 0.1.9.0). It arrives through Penumbra.Api 5.19.1+, whose build
   targets copy `Luna.dll` next to the plugin. `Penumbra.Api.dll` 5.19.x references Luna types at runtime (`Luna.IBasicWrapper`,
   `LunaLogger`). Until this is resolved:
   - Luna's license is the GNU Affero General Public License v3.0: https://github.com/Ottermandias/Luna/blob/main/LICENSE
   - The corresponding source for the shipped `Luna.dll` is Luna commit `8f51ded70f46ba728ce5a1e81fa44ce1d47d32cc`:
     https://github.com/Ottermandias/Luna/tree/8f51ded70f46ba728ce5a1e81fa44ce1d47d32cc
   - Whether shipping it alongside MIT-licensed Wardrobe makes the release a combined work under the AGPL is an open question. See
     `docs/LICENSING_AUDIT.md` §4 for the options.
2. **Penumbra.Api and Glamourer.Api are MIT only by NuGet metadata.** Their GitHub repositories have no LICENSE file, and Penumbra.Api, an
   MIT package, is compiled against AGPL-3.0 Luna (including its source generator). Using the packages as published is covered by the
   MIT declaration. Copying source from those repositories should wait for the author's confirmation.
3. **Penumbra, Penumbra.GameData, Penumbra.String and Simple Heels have no license.** Nothing from them may be copied, translated or
   closely adapted without written permission from their authors.
4. **Dalamud is AGPL-3.0.** Distributing MIT-licensed plugins for it is established practice in the Dalamud plugin ecosystem. Wardrobe
   follows that practice; no Dalamud code is copied.

## 6. Penumbra source: what was and was not used

- **Copied or adapted code: none found.** A full comparison of Wardrobe's source against Penumbra, Penumbra.GameData, Penumbra.String,
  Penumbra.Api, Luna, Glamourer and OtterGui found no copied or adapted code (`docs/LICENSING_AUDIT.md` §3).
- **Interoperability facts used:** Wardrobe reads and writes the public data formats Penumbra uses:
  - mod packages and `meta.json`, `default_mod.json`, `group_*.json`
  - metadata manipulation JSON (`{"Type": …, "Manipulation": {…}}`)
  - the `mod_data.db` document shape, read from copies
  - IPC labels

  These were learned from the user's files, Penumbra's IPC results and, during earlier work, by reading Penumbra source for behaviour.
  Field names and value encodings needed to read and write these formats are interface facts, not copied expression.
