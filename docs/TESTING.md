# Testing

- `tests/Wardrobe.Core.Tests` (xUnit, plain `net10.0`, no Dalamud): contracts, capability model, engine mode controller, and — as they arrive — archives, classification, database migrations, resolution logic.
- Engine/UI code that needs Dalamud is kept thin; behaviour behind it is tested through fakes of the Contracts interfaces.
- Library scans are tested on **fixtures and read-only copies**, never on the live Penumbra mod folder directly, until the scanner is proven read-only.
- In-game verification steps are listed per milestone in `PROGRESS.md` and are only marked done after someone actually ran them.

Run: `dotnet test tests/Wardrobe.Core.Tests`

## Coverage targets by milestone
M1 capability/mode logic · M2 meta.json parsing, resource path parsing, multi-category membership, manual override persistence, migrations · M3 malformed archives, zip-slip, bombs, duplicates, failed imports · M4 profile isolation, outfit rollback · M7 collection inheritance, option/priority resolution, shadow comparisons · M8 backend switching, Penumbra unavailability, failure recovery.

Smart Priority (`SmartPriorityTests.cs`): pure planner tests on fixture mods, and service tests against `FakeEngine`
(settings, priority, inheritance and `ResolvePath` simulated: the enabled mod with the strictly highest priority wins).
Live game checks are listed in `PROGRESS.md`.
Conflict dashboard (`ConflictAnalyzerTests`, `ConflictServiceTests` in `SmartPriorityTests.cs`); opt-in timing on a database copy:
`WARDROBE_DB_COPY=<copy of wardrobe.db>` (`RealConflictTimingTests`). Glamourer designs: `WARDROBE_GLAMOURER_DESIGNS=<designs folder>`.
Game files (`GameFileTests.cs`): EQP/GMP, EQDP, EST, IMC readers and the .mdl/.mtrl name editor on hand-built files.
Real-data check (read-only, needs the game installed and XIVLauncher's Dalamud): `dotnet run -c Release --project tools/GameFileCheck -- "<game>\game\sqpack" "<mod folder>"`
compares the readers with Lumina, reads every model/material in the mod folder and plans a reassignment for every gear mod (set `WARDROBE_DETAIL=1` to list refusals). Re-run after game patches.
Profiles and outfits (`ProfileTests.cs`, `OutfitTests.cs`): body-framework fit, automatic/manual active profile, collection warning,
outfits per profile, outfit apply with Smart Priority and undo; store round trips in `UserEditStoreTests.cs`.
