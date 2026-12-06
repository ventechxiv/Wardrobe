# Licensing and source provenance audit — 2026-12-05

**Status: report for review.** No source code was changed. The only new files are this report and `THIRD_PARTY_NOTICES.md`. This is a
technical audit, not legal advice; the open questions in §4 should go to the authors concerned, and to a lawyer if needed.

Scope: Wardrobe's source (`src/`, `tests/`, `tools/`, about 26,400 lines of C#), its NuGet dependency tree, the release zip, and the upstream
projects Wardrobe uses or has consulted.

Naming: the product is **Wardrobe**; "Miqo's Mod Wardrobe" is its old name. No native engine project exists yet: `docs/ARCHITECTURE.md`
plans an `Engine.Native` project, which is the "NativeMiqoEngine" of the request. §5 covers it.

## 1. Summary

| # | Finding | Severity |
|---|---|---|
| F1 | **`Luna.dll` (AGPL-3.0) ships in every Wardrobe release** (0.1.0.0 – 0.1.9.0), pulled in by Penumbra.Api 5.19.2. It is not listed in `docs/LICENSE_NOTICES.md`, and no license text or source pointer was shipped with it. | **High: act before the next release** |
| F2 | Penumbra (`xivdev/Penumbra`) has **no license**: none on the default branch (`testing`) or on `master`, `stable`, `develop`, `luna`, `API9` or `api4`. No license, SPDX or copyright header in any of its 647 source files; only `Copyright © 2025` in the csproj. All rights reserved. | Confirms the existing policy |
| F3 | Penumbra.GameData and Penumbra.String also have **no license** (no LICENSE file, no file headers). | Confirms the existing policy |
| F4 | Penumbra.Api and Glamourer.Api are **MIT only in NuGet metadata** (`PackageLicenseExpression`, every published version 1.0.0 – 5.19.2). Their GitHub repositories have no LICENSE file. Penumbra.Api 5.19.x is compiled against AGPL-3.0 Luna and its source generator. | Medium: ask the author |
| F5 | **No copied or adapted third-party code found** in Wardrobe (§3). | Clean |
| F6 | `docs/LICENSE_NOTICES.md` is out of date: Luna is missing, Penumbra.Api/Glamourer.Api are listed as MIT with no caveat, and Customize+, Simple Heels and the transitive Microsoft packages are missing. | Low: superseded by `THIRD_PARTY_NOTICES.md` once approved |
| F7 | Simple Heels has no license. Wardrobe uses only its IPC labels and signatures, no code. | Low |

## 2. Licenses, verified one by one

How each was checked: the GitHub repository's license field, its root files, the history of `LICENSE*` files (GitHub commits API, several
branches for Penumbra), per-file headers in a shallow clone, the NuGet `.nuspec` in the local package cache, and nuget.org for older
versions.

| Project | Repository license | LICENSE file | File headers | Package metadata | Notes |
|---|---|---|---|---|---|
| Penumbra | none | never existed on `testing`, `master`, `stable`, `develop`, `luna`, `API9`, `api4` | none (empty `file_header_template` in `.editorconfig`) | csproj: `Copyright © 2025` | Repository created 2020-09-02, ~3,180 commits. Its README invites contributions but grants no license. |
| Penumbra.Api | none | none | none | **MIT**, all 30 versions | 5.19.0 started referencing Luna; 5.19.1 started bundling `Luna.dll` as a fallback. |
| Penumbra.GameData | none | none | none | `Copyright © 2025` | Not used by Wardrobe. |
| Penumbra.String | none | none | none | — | Not used. |
| Luna | **AGPL-3.0** | yes, since its first commit (2025-08-06) | none | — | Shipped commit `8f51ded70f46` (2026-09-18) exists publicly. |
| Glamourer | Apache-2.0 | yes | — | — | Not used beyond IPC. |
| Glamourer.Api | none | none | — | **MIT** | Does not reference Luna (checked in the DLL). |
| OtterGui | Apache-2.0 | yes | — | — | Not used. |
| Customize+ | Apache-2.0 | yes | — | — | IPC labels only. |
| Simple Heels | none | none | — | — | IPC labels only. |
| Dalamud | AGPL-3.0 | yes | — | — | Host. DalamudPackager is EUPL-1.2 (build tool). |
| FFXIVClientStructs | MIT | yes | — | — | — |
| Lumina | WTFPL | yes | — | — | — |
| SharpCompress, LiteDB, Microsoft.* | MIT | — | — | MIT | — |
| SQLitePCLRaw | Apache-2.0 | — | — | Apache-2.0 | — |
| xUnit v3 | Apache-2.0 (package metadata) | — | — | — | Tests only. |

The release zip contains `Penumbra.Api.dll`, `Luna.dll`, `Glamourer.Api.dll`, `SharpCompress.dll`, `LiteDB.dll`, the
Microsoft.Extensions and Sqlite DLLs, `System.IO.Hashing.dll`, and the SQLitePCLRaw DLLs with their native `e_sqlite3` libraries.

## 3. Source provenance of Wardrobe

Method: shallow, read-only clones of Penumbra, Penumbra.GameData, Penumbra.String, Penumbra.Api, Luna, Glamourer and OtterGui (1,846
`.cs` files) were compared with every Wardrobe `.cs` file in three ways. Nothing from the clones was built or run.

1. **Exact lines** (whitespace normalised, lines of 40+ characters, `using`/`namespace` lines skipped): 6 of 12,900 Wardrobe lines also
   occur upstream. All six are generic one-line C# idioms: `CommentHandling = JsonCommentHandling.Skip,`,
   `Directory.CreateDirectory(Path.GetDirectoryName(path)!);`, `catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)`
   and `if (!map.TryGetValue(key, out var list))`.
2. **Token runs with names kept** (comments removed, string literals masked, 20-token windows): 12 files share any run. The largest were
   checked by hand and are all lists of string literals that line up only because the strings are masked, for example race names vs.
   texture suffixes, or Windows reserved device names (`CON`, `PRN`, `COM1` …).
3. **Token runs with names masked** (catches renamed copies; 25- and 40-token windows): the top hits were checked by hand and are
   repetitive shapes common to any C#, such as chains of `sp.GetRequiredService<…>()` calls and `Name = 1 << n` flag enums. No
   algorithmic code matched.

Classification:

| Area | Provenance |
|---|---|
| Everything in `src/`, `tests/`, `tools/` | Written for Wardrobe. |
| Penumbra mod formats (`Core/Formats/Penumbra/*`, `Reassignment/PenumbraMeta.cs`, the importers) | Our own code for public data formats. Field names, enum spellings (`"Midlander"`, `"Head"`), bit layouts and file names are needed to read and write those formats. They were learned from the user's mod files and Penumbra's IPC output and, as `docs/LICENSE_NOTICES.md` records, by reading some Penumbra files for behaviour (item swap, `MetaApi` string format, `MetaDictionary` JSON shape). Nothing was copied. |
| Penumbra and Glamourer engine adapters | Calls into the MIT `Penumbra.Api` / `Glamourer.Api` packages. |
| Customize+ and Simple Heels bridges | Raw IPC by label. Customize+ labels were checked against its Apache-2.0 source. |
| Game data | Lumina and Dalamud APIs. |

Limits of this check: it cannot prove independent creation. It does not catch code that was rewritten by hand while keeping its structure,
and it covers only current `HEAD`s, not old upstream versions. Exact-line matching also misses small adapted snippets. Reading Penumbra
"for behaviour" was allowed by the earlier policy, so a strict clean-room claim cannot be made for the format code. It is still our own code.

## 4. Decisions needed (in priority order)

### 4.1 Luna in the release zip (F1)

Wardrobe needs `Penumbra.Api.dll` 5.19.x at runtime, and that DLL needs `Luna.dll`. Dalamud loads each plugin's dependencies on their own,
so Penumbra's own copy of Luna is not used for Wardrobe. Options:

| Option | Effect | Cost |
|---|---|---|
| A. Comply as shipped | Add Luna's license text and the source pointer (§5 of `THIRD_PARTY_NOTICES.md`) to the repository and the release zip. Treat the distributed bundle as including an AGPL-3.0 component; Wardrobe's own source stays MIT, which is AGPL-compatible. | Small, but does not settle whether the bundle as a whole must be offered under AGPL terms. |
| B. Drop Penumbra.Api, call Penumbra's IPC by label | Use raw `GetIpcSubscriber` call gates, as the Customize+ and Simple Heels bridges already do. Penumbra.Api and Luna then leave the zip. IPC labels and signatures are interface facts listed in `docs/API_COMPATIBILITY.md`. | Medium: about 27 distinct IPC subscribers in 4 files of `Wardrobe.Engine.Penumbra`, plus their enums and DTO shapes, typed by hand; we lose the package's compile-time checks. |
| C. Pin Penumbra.Api ≤ 5.18 (no Luna) | Removes Luna if the older API covers the calls we make. | Needs checking; older versions may lack calls we use, and we would fall behind Penumbra's API. |
| D. Ask Ottermandias | Ask whether bundling Luna in an MIT API package is intended, and under what terms consumers may redistribute it. | A message; no guaranteed answer. |

**Recommendation:** do A in the next release as an immediate fix, send D, and plan B as the lasting fix. B also removes the doubt in F4.

### 4.2 Penumbra.Api / Glamourer.Api repositories without a LICENSE file (F4)
Using the published packages under their declared MIT license is reasonable. Do not copy source from those repositories. Ask the author to
add LICENSE files (can be part of the 4.1 D message).

### 4.3 Update `docs/LICENSE_NOTICES.md` (F6)
Once you approve `THIRD_PARTY_NOTICES.md`, either replace `LICENSE_NOTICES.md` with it or point the old file to the new one. `CLAUDE.md`
and `NATIVE_ENGINE_RESEARCH.md` name the old file.

### 4.4 Components needing explicit permission before any reuse
Penumbra, Penumbra.GameData, Penumbra.String, Simple Heels: any code, signatures, tables or other creative content. The Penumbra.Api and
Glamourer.Api repositories: source beyond the published packages. Luna: any use beyond AGPL-3.0 terms.

## 5. Independent implementation strategy for the native engine

Goal: a native mod-loading engine whose code can be shown to come only from permitted sources.

**Allowed inputs**
- FFXIVClientStructs (MIT): game structures, signatures and virtual-function layouts for resource loading (`ResourceManager`,
  `ResourceHandle`, `CharacterBase`). Use its signatures, never Penumbra.GameData's `Signatures.cs`, which has no license.
- Lumina (WTFPL) and Dalamud services: game files, sheets, `IGameInteropProvider` hooks.
- Public data formats as they appear in real files: `meta.json` and group files, PMP/TTMP packages, `.mtrl`/`.mdl`/`.tex` headers, and
  the game's EQP/EQDP/EST/GMP/IMC/RSP tables read from game data.
- Observed behaviour: Penumbra's IPC results such as `ResolvePlayerPath`, `GetPlayerResourcePaths` and `GetCollectionForObject`, recorded
  as test fixtures. This is what the planned **shadow mode** is for.
- Our own reverse engineering of the game client.

**Not allowed:** reading Penumbra, Penumbra.GameData or Penumbra.String source while designing or writing native-engine code; translating
or paraphrasing it; copying its signatures, constants tables or algorithms. TexTools/xivModdingFramework is GPL-3.0: also off limits as a
code source.

**Process**
1. **Specification first.** Each subsystem in `NATIVE_ENGINE_RESEARCH.md` §Technical feasibility gets a written spec in `docs/native/`:
   mod model, collections and inheritance, resolution order, each meta table, actor identification, cache invalidation. The spec cites
   only allowed inputs: a ClientStructs type, a game file, an IPC observation, a sample mod. It is written from those sources, not from
   Penumbra code.
2. **Behaviour tests before code.** Shadow mode records Penumbra's answers for real setups, and the native engine is built to match them.
   Differences go to the discrepancy log rather than being "fixed" by looking at Penumbra.
3. **Provenance in every change.** Each native-engine file states the spec section and sources it implements. The commit says the same.
4. **Automated check.** Turn the comparison used in §3 into a repeatable tool (it lives in the session scratchpad now) that runs before
   each release, and flag any new overlap with Penumbra, GameData, String or Luna.
5. **AI-assisted work.** Language models may have seen Penumbra's source. Prompts for native-engine work should point to the spec and the
   allowed inputs only, and the provenance check in step 4 should run on that output.
6. **Separate hard parts.** Meta manipulations (EQP/EQDP/EST/GMP/IMC/RSP/ATCH) are the area most tempting to copy. Implement each from
   the game's own table format (Lumina) plus observed IPC results, one table at a time, each with its own tests.
7. **If something cannot be done independently, ask.** Request written permission from Ottermandias for the specific part, and record
   the grant in `THIRD_PARTY_NOTICES.md` before using it.

The existing safety rules still apply: shadow mode first, standalone only when Penumbra is not loaded, explicit opt-in, a passed
validation run, and self-disable on game updates.

## 6. Evidence trail
- Exact matches: 6 lines (§3.1).
- Token comparison scripts: `scratchpad/tools/shingle.js` and `pair.js` (session scratchpad, not committed).
- Clones: Penumbra `testing`, Penumbra.GameData/String/Api `main`, Luna `main`, Glamourer `testing`, OtterGui `main` (depth 1,
  2026-12-05).
- Release zip contents: `src/Wardrobe.Plugin/bin/Release/Wardrobe/latest.zip` (0.1.9.0).
- `Luna.dll` metadata: ProductVersion `1.0.0+8f51ded70f46ba728ce5a1e81fa44ce1d47d32cc`, `Copyright © 2025`.
- Penumbra.Api package: `buildTransitive/Penumbra.Api.targets` copies `fallback/net10.0-windows/Luna.dll` when no other Luna reference
  is resolved.
