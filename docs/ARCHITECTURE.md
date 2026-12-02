# Architecture

## Goals that shape the design
1. Library, classification, wardrobe and UI must work identically whether Penumbra or the
   native engine does the resource loading.
2. Everything that is not game-facing must be unit-testable without Dalamud.
3. Penumbra's live configuration is never altered except through its supported IPC, and only
   on explicit user action.
4. Exactly one component may redirect live game resources at any time.

## Layers

```
                    ┌──────────────────────────┐
                    │      Wardrobe.Plugin     │  Dalamud entry point, DI composition root,
                    │ (Dalamud, composition)   │  commands, lifecycle
                    └────────────┬─────────────┘
          ┌──────────────┬───────┴────────┐
          ▼              ▼                ▼
   Wardrobe.UI   Engine.Penumbra   Engine.Native
   (ImGui)       (Penumbra.Api)    (hooks; R&D)
          │              │                │
          └──────────────┴───────┬────────┘
                                 ▼
   Core services (no Dalamud): Library · Archives · Classification · Wardrobe ·
   Sources · Database · Imaging · GameData abstractions
                                 │
                                 ▼
                       Wardrobe.Contracts
          (interfaces, ids, DTOs, results — zero dependencies)
```

`Wardrobe.Integrations.Glamourer` (Glamourer.Api, MIT) implements `IGlamourerBridge` for outfits and "Wear this": local player only, never locks. Removed and brought back by the user on 2026-12-01. Character profiles (`Core/Profiles`) read the logged-in character through `ICurrentCharacterSource` (Dalamud `IPlayerState`) and never change Penumbra.

Smart Priority (`Core/Priority`) sits on top of the engine facets: a pure planner, and a service that applies plans only through `IModSettingsService`, `IResourceResolver` and `IRedrawService`, recording every change in `IPriorityStore` (schema v9). See `SMART_PRIORITY.md`.

### Dependency rules
| Project | May reference |
|---|---|
| `Wardrobe.Contracts` | nothing (BCL only) |
| `Wardrobe.Core` and other core libraries (`Database`, `Library`, `Archives`, `Classification`, `Wardrobe`, `Sources`, `Imaging`) | Contracts, each other through Contracts interfaces, approved NuGet packages |
| `Wardrobe.GameData` | Contracts + Lumina (through an `IGameDataSource` wrapper so classification stays testable) |
| `Wardrobe.Engine.*` / `Wardrobe.Integrations.*` | Contracts, Core, Dalamud, the matching *.Api package |
| `Wardrobe.UI` | Contracts, Core, Dalamud ImGui bindings — never an engine project directly |
| `Wardrobe.Plugin` | everything; it is the composition root |

Projects are created when their milestone starts, not up front, so the solution always builds.
Current projects: Contracts, Core, Database, GameData, Engine.Penumbra, UI, Plugin, tests/Core.Tests, tests/Database.Tests.

## Unified mod engine

`IModEngine` (in Contracts) is the only way the rest of Wardrobe touches mod loading. It is split
into facets so a backend can implement part of it:

| Facet | Responsibility |
|---|---|
| `IModEngine` | identity, `EngineKind`, `GetHealth()`, `Capabilities`, lifecycle, change events |
| `IModCatalog` | enumerate mods, read metadata, read option groups, import package, delete (user-initiated only), reload |
| `IModSettingsService` | per-collection enabled / priority / options / inheritance; bulk read |
| `ICollectionService` | list collections, assignments, inheritance graph, assign collections |
| `IResourceResolver` | forward / reverse path resolution, changed items, meta manipulations |
| `IRedrawService` | supported redraw requests |

### Capability discovery
Every operation maps to an `EngineCapability`. A backend publishes an `EngineCapabilitySet` after
initialisation (and again after its host plugin reloads). Each entry is `Supported`, `Degraded`
(works with a documented limitation, e.g. read from file instead of IPC) or `Unsupported`, with a
human-readable reason. All facet methods return `EngineResult` / `EngineResult<T>`; calling an
unsupported operation returns `EngineStatus.Unsupported` rather than throwing. The UI greys out
actions from the capability set, so users see *why* a button is disabled.

### Threading
Engine facets are async. Penumbra IPC calls that mutate state are marshalled to the framework thread
through `IGameThreadDispatcher`; reads that Penumbra documents as safe may run on the caller. Heavy
work (archives, hashing, classification, database) always runs on worker threads with bounded
concurrency and `CancellationToken`s.

## Engine modes

| Mode | Who redirects resources | Native engine role |
|---|---|---|
| `PenumbraCompatibility` (default) | Penumbra | inactive |
| `NativeShadow` | Penumbra | computes expected resolutions, compares with Penumbra `ResolvePath`, logs discrepancies — never hooks resource loading |
| `NativeStandalone` | Wardrobe native engine | full engine; requires Penumbra **not loaded**, explicit user opt-in and a passed validation run |

`EngineModeController` (Core) owns the mode and refuses any transition that would leave two
redirecting engines. Standalone is additionally gated on a `NativeValidationReport` and a
configuration backup. Penumbra is never uninstalled automatically.

## Data ownership
- **Engine state** (enabled, priority, options, collections): owned by the active engine; Wardrobe caches it but never treats its cache as authoritative.
- **Derived metadata** (resources, affected items, classification, compatibility): owned by Wardrobe's database; recomputable.
- **User organisation** (categories, tags, favourites, notes, profiles, outfits, overrides): owned by Wardrobe's database, stored in separate tables from derived data so rescans and model updates never overwrite them.

## Identity
- `ModId` = the mod's directory name relative to the mod root (Penumbra's primary key). Wardrobe also stores a content-hash and Penumbra's `meta.json` `Identifier` GUID to survive renames.
- `CollectionId` = GUID.
- `CharacterKey` = name + home world id.

## Rejected approaches
- **Editing Penumbra JSON files directly** — racy while Penumbra runs and violates the "preserve Penumbra behaviour" requirement.
- **One giant plugin assembly** — would make classification and library logic untestable without the game.
- **Forking Penumbra for the native engine** — Penumbra's repository has no license; see `NATIVE_ENGINE_RESEARCH.md`.
