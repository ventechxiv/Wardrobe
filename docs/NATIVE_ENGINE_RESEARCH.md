# Native engine research

Status: **research only**. Nothing in this document is implemented or enabled.

## Licensing feasibility (checked 2026-12-01)

| Project | License | Can Wardrobe reuse code? |
|---|---|---|
| Penumbra (`xivdev/Penumbra`) | **No license file** → all rights reserved by default | **No.** Reading for understanding is not a license to copy. The native engine must be an independent implementation. |
| Penumbra.Api | MIT | Yes — reference the package (IPC contracts only) |
| Glamourer, OtterGui | Apache-2.0 | Yes with attribution + NOTICE; we only use Glamourer.Api today |
| Glamourer.Api | MIT | Yes |
| FFXIVClientStructs | MIT | Yes — resource manager, resource handle, character base structs |
| Lumina | WTFPL | Yes |
| Dalamud | AGPL-3.0 | Plugins load into it; we don't copy Dalamud code |

Policy: design the native engine from game structures documented in FFXIVClientStructs,
observable behaviour (Penumbra's IPC results in shadow mode) and the public mod file formats.
Do not paste or translate Penumbra source. If we want to reuse something specific, ask its
author for permission and record it in `LICENSE_NOTICES.md`.

## Technical feasibility

What the game exposes (via FFXIVClientStructs, MIT):
- `ResourceManager.GetResourceSync` / `GetResourceAsync` with signatures → the hook points for path redirection.
- `ResourceHandle`, `ResourceCategory`, `ResourceGraph.FindResourceHandle` → cache lookups and invalidation.
- Dalamud `IGameInteropProvider` creates hooks from signatures/addresses; `ISigScanner` resolves them.

What a native engine needs beyond hooking:
1. **Mod model** — parse `meta.json` (FileVersion 4: groups inline; older versions: `default_mod.json` + `group_*.json`), PMP/TTMP packages.
2. **Collection model** — settings per collection, inheritance (first-match in inheritance order), assignments (base, interface, individual, race/gender, ownership).
3. **Resolution** — for a game path and actor: active collection → enabled mods sorted by priority → option files/swaps → winning file.
4. **Meta manipulations** (EQP, EQDP, EST, GMP, IMC, RSP, atch, …) — these patch game tables in memory and are the hardest part; each needs its own validated implementation.
5. **Actor identification** — which collection applies to which drawn character during `CreatingCharacterBase`-equivalent moments, including cutscene/gpose copies.
6. **Cache invalidation and redraw** after setting changes.
7. **Patch resilience** — signatures break on game updates; engine must self-disable until revalidated.

Steps 1–3 are pure logic and can be built and tested in Core with no hooks. That is exactly what
shadow mode needs, so Milestone 7 delivers real value without touching live resource loading.

## Coexistence rule
Penumbra hooks the same functions. Running both would produce undefined results. Standalone mode
is only allowed when Penumbra is not loaded (`IDalamudPluginInterface.InstalledPlugins` check
plus absence of `Penumbra.ApiVersion.V5`), and the native engine re-checks on every enable.

## Open questions
- Dalamud plugin repository policy for plugins that replace resource loading (affects distribution, not development).
- Penumbra's `mod_data.db` schema (local notes/tags) — needed for migration, read from copies only.
- Whether shadow mode can observe per-actor resolution well enough via `ResolveGameObjectPath` / resource trees to validate actor identification.

## Discrepancy log
Empty — shadow mode not yet built.
