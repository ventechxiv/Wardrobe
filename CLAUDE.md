# Wardrobe — working notes for Claude

Wardrobe is a Dalamud plugin for FFXIV: an intelligent mod library, visual wardrobe and
outfit manager that starts on top of Penumbra and is designed to eventually load mods
with its own native engine. Product name is **Wardrobe** (not "Miqo's Mod Wardrobe").

**Work only in this folder** (`FFXIV-Projects/plugins/Wardrobe`). A standalone clone of the public release
repo is not a working copy: never commit or release from it (1.0.0.9 was, and had to be merged back here on 2026-12-22).

## Read first
- `docs/STATUS.md` — current version, open in-game checks by feature, known limitations. Start here.
- `docs/ARCHITECTURE.md` — layers, dependency rules, engine abstraction
- `docs/ROADMAP.md` — milestones and what is built
- `docs/PROGRESS.md` (from 2026-12-05) / `docs/PROGRESS_ARCHIVE.md` (older) — the full history. Open them only when the history is
  needed; still add a PROGRESS.md entry after each step, and keep STATUS.md's open items in step with it.
- `docs/API_COMPATIBILITY.md` — the *verified* Penumbra/Glamourer/Dalamud surface. Never use an API that is not listed there without verifying it against the upstream source first, then add it.
- `docs/SMART_PRIORITY.md` — Smart Priority (built) and the plan for conflict resolution and item reassignment
- `docs/ITEM_REASSIGNMENT.md` — moving a mod to another item: readers, editor, planner, preview and temporary-mod apply built (apply not yet tested in game)

## Build
- .NET SDK 10 (`dotnet --list-sdks`), Dalamud API 15 via `Dalamud.NET.Sdk/15.0.0`.
- Dalamud assemblies come from `%AppData%\XIVLauncher\addon\Hooks\dev` (XIVLauncher must have run once).
- `dotnet build Wardrobe.slnx -c Debug` · `dotnet test` (Microsoft.Testing.Platform via global.json)
- Opt-in real-library parser check: set `WARDROBE_LIBRARY_PATH` to a mod folder (read-only)
- Dev-load the plugin by adding `src/Wardrobe.Plugin/bin/Debug/Wardrobe.dll` under Dalamud Settings → Experimental → Dev Plugin Locations.

## Hard rules
- Contracts and Core never reference Dalamud, ImGui, Penumbra or Glamourer. Only `Engine.*`, `Integrations.*`, `UI` and `Plugin` may.
- Never write to Penumbra's config folder or mod folder directly. Reads are allowed only from copies or with shared read access, and only where IPC lacks the data (see API_COMPATIBILITY.md "Gaps").
- New mods are imported **disabled**. Never auto-enable, auto-delete, auto-overwrite.
  Only exception (approved by the user 2026-12-01): "Wear for everyone" turns on the copy it just installed, through Smart Priority (with its
  usual confirmation), because the user clicked that button for exactly that.
- Penumbra and the native engine must never both redirect live resources (`EngineModeController` enforces this).
- Penumbra's main repository has **no license** → do not copy its code. Penumbra.Api / Glamourer.Api are MIT and may be referenced. See `docs/LICENSE_NOTICES.md`.
- No heavy work on the framework thread. Mutating engine calls are marshalled to it via `IGameThreadDispatcher`.
- Smart Priority only changes the local player's effective collection; turning a mod on never disables or re-prioritises other mods (only the confirmed, undoable normalisation renumbers them); it re-plans before applying, and undo never overwrites a setting the user changed since.
- Never fabricate API calls or test results. Update `docs/PROGRESS.md` after each milestone step.

## User's environment (verified 2026-12-01)
- Penumbra 1.7.2.1, Glamourer 1.7.1.3, Dalamud 15.0.4.1, ~407 mods in the Penumbra mod folder.
- Penumbra mods use `meta.json` FileVersion 4 (option groups inline).
