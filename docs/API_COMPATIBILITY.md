# API compatibility

Everything here was checked against upstream source or the local install on **2026-12-01**.
Anything not listed is unverified and must not be used until it is checked and added.

## Toolchain

| Component | Version | Source of truth |
|---|---|---|
| .NET SDK | 10.0.404 installed | `dotnet --list-sdks` |
| Dalamud runtime target | `net10.0` (`net10.0-windows7.0` for plugins) | `Hooks/dev/Dalamud.runtimeconfig.json` |
| Dalamud (installed) | 15.0.4.1 → API level 15 | `%AppData%\XIVLauncher\addon\Hooks` |
| Dalamud.NET.Sdk | 15.0.0 (latest on NuGet) | nuget.org |
| ImGui bindings | `Dalamud.Bindings.ImGui` (bundled with Dalamud, not ImGui.NET) | `Hooks/dev` |
| Lumina / Lumina.Excel | bundled with Dalamud | `Hooks/dev`, accessed through `IDataManager` |
| FFXIVClientStructs | bundled with Dalamud | `Hooks/dev` |
| Visual Studio / Rider | not installed — CLI builds only | `vswhere` absent |

Dalamud bundles `SQLite-net` + `e_sqlite3` for its own use; plugins run in an isolated load
context, so Wardrobe ships its own `Microsoft.Data.Sqlite` (10.0.x). **To verify in Milestone 1:**
the native `e_sqlite3.dll` loads cleanly next to Dalamud's copy, and FTS5 is available.

## Penumbra (installed 1.7.2.1)

Package: `Penumbra.Api` **5.19.2** on NuGet (MIT). Upstream `main` is at 5.20.0 (unreleased on NuGet).
API version is reported as `(Breaking, Feature)` by `Penumbra.ApiVersion.V5`; we require `Breaking == 5`.
Feature-level differences are handled per call via `ICallGateSubscriber.HasFunction/HasAction`
and `Penumbra.CheckSupportedFeatures`.

Verified operations (from `Penumbra.Api/Api/*.cs`):

| Wardrobe capability | Penumbra IPC | Notes |
|---|---|---|
| Enumerate mods | `GetModList` → `Dictionary<dir, name>` | |
| Mod changed-items | `GetChangedItems(dir, name)`, `GetChangedItemAdapterList` | Penumbra's own item identification |
| Import package | `InstallMod(path)` (label `Penumbra.InstallMod.V5`) | Accepts .pmp/.pcp/.ttmp/.ttmp2. Success = queued only; the mod arrives via `ModAdded(dir)` with no link to the call. Penumbra never overwrites: duplicates get "Name (2)" |
| Penumbra's own download watcher | `pluginConfigs/Penumbra/config/io.json` → `Watcher.{WatchDirectory, EnableDirectoryWatch, EnableAutomaticModImport}` | Not in IPC. Read-only by `PenumbraIoConfig`; values written only when non-default, both default false (verified in the Penumbra repository, branch `testing`, 2026-12-01). User has no io.json → off |
| Register existing folder | `AddMod(dir)` | dir must already be inside the mod root |
| Delete mod | `DeleteMod(dir, name)` | Wardrobe will never call this without explicit user action |
| Reload mod | `ReloadMod(dir, name)` | |
| Mod folder path (organisation) | `GetModPath` (label `Penumbra.GetModPath.V5`, `(string dir, string name) -> (int ec, string fullPath, bool fullDefault, bool nameDefault)`) / `SetModPath` | Used read-only (capability `ReadModOrganization`) for the library report. `fullPath` is "Folder/Sub/Mod name". Never call `SetModPath` without explicit user action. |
| Available options | `GetAvailableModSettings(dir, name)` → group → (options[], GroupType) | |
| Settings in a collection | `GetCurrentModSettings(WithTemp)`, `GetAllModSettings`, `GetSettingsInAllCollections` | (enabled, priority, options, inherited[, temporary]) |
| Enable / disable | `TrySetMod(collection, dir, enabled)` | |
| Priority | `TrySetModPriority` | |
| Options | `TrySetModSetting`, `TrySetModSettings` | |
| Per-mod inheritance | `TryInheritMod` | |
| Copy settings | `CopyModSettings` | |
| Collections | `GetCollections`, `GetCollectionsByIdentifier` | |
| Collection by type / for object | `GetCollection(type)`, `GetCollectionForObject(idx)` | |
| Assign collection | `SetCollection(type, …)`, `SetCollectionForObject(idx, …)` | |
| Resolve paths | `ResolvePath(collection, path)`, `ResolvePaths`, `ResolvePlayerPath(s)`, `ReverseResolve*` | Basis for shadow-mode comparison |
| Meta manipulations | `GetMetaManipulations`, `GetPlayerMetaManipulations` | |
| Resource trees | `GetGameObjectResourceTrees`, `GetPlayerResourceTrees` | |
| Redraw | `RedrawObject(idx, type)`, `RedrawAll`, `RedrawCollectionMembers` | |
| Temporary mods / settings | `AddTemporaryMod*`, `SetTemporaryModSettings*`, temporary collections | Useful for non-destructive previews |
| Presets | `GetPreset`, `ApplyPreset` | Newer API; capability-checked |
| Events | `ModAdded`, `ModDeleted`, `ModMoved` (folder rename only), `ModSettingChanged`, `ModDirectoryChanged`, `EnabledChange`, `Initialized`, `Disposed` | Used for incremental rescans |
| State | `GetModDirectory`, `GetEnabledState`, `GetConfiguration` | |

### Used by Smart Priority (checked against the Penumbra.Api 5.19.2 XML docs, 2026-12-01)
`GetAllModSettings(collection, ignoreInheritance, ignoreTemporary: false, key: 0)` · `GetCurrentModSettings` · `TrySetModPriority` · `TrySetMod` · `TryInheritMod(inherit: true)` for undo of an inherited setting · `ResolvePath` (returns `CollectionInactive` for a collection not in use, or the input path when nothing redirects it) · `RedrawObject(0)` · `GetCollection(type)` to warn when the collection is also the Base collection.
`TrySetModPriority` on an inherited setting creates a local copy, like `TrySetModSetting(s)` (upstream source, see "Used by mod options"). Wardrobe reads the settings back after applying and reports what it finds.
No IPC exists for editing a mod's file mappings or "changed items"; item reassignment cannot be done through settings calls (see `SMART_PRIORITY.md`).

### Used by mod options (2026-12-24)
Behaviour read in Penumbra's source (`xivdev/Penumbra`, branch `testing`, 2026-12-24; behaviour only, no code copied). No tag for the installed 1.7.2.1
was found, so this is not proven for that build; Wardrobe reads every change back.
- `GetAvailableModSettings(dir, name)`: every group in the mod's own order, with its type. Imc and Combining groups are included.
- `TrySetModSettings(collection, dir, "", group, names)` sets one group; the other groups, the priority and the on/off state stay as they are.
  - Single: the last name counts. An empty list gives `OptionMissing`: a Single group can't be cleared.
  - Multi (also Imc, Combining): exactly the named options are on. **An empty list clears every checkbox** and succeeds.
  - Unknown group or option: `OptionGroupMissing` / `OptionMissing`. Options are found by name, so of two with the same name only the first can be set.
  - The same value as now: `NothingChanged`, and an inherited setting stays inherited.
  - Any other value on inherited settings gives the mod its own copy in this collection; a never configured mod gets its defaults, switched off,
    priority 0. The parent collection is not changed and the mod is never switched on.
  - `TryInheritMod(inherit: true)` removes the mod's own settings, which also puts a never configured mod back to unconfigured.
- Temporary settings of another plugin do **not** make it refuse: it changes the permanent settings underneath and returns `Success`, while the
  temporary ones stay in effect. `GetCurrentModSettings` ignores them; `GetAllModSettings(ignoreTemporary: false)` reports them with a flag, so
  Wardrobe reads through that one and changes nothing while they are there.
- `ModSettingChanged` fires for setting changes, and with `Edited` for option edits of enabled mods only; Wardrobe reads the options again when a mod
  is selected and right before a change.
- **Imc** groups switch model attributes instead of files, and **Combining** groups keep their files in `Containers` (one per combination).
  `PenumbraContentsReader` reads neither, so `ActiveResources` is not right for them: shown read-only, like Unknown and groups with duplicate names.

### Used by item reassignment (2026-12-01)
`AddTemporaryMod(string tag, Guid collectionId, Dictionary<string, string> paths, string manipString, int priority)` → CollectionMissing,
InvalidGamePath, InvalidManipulation, InvalidArgument or Success; `RemoveTemporaryMod(string tag, Guid collectionId, int priority)` →
CollectionMissing, NothingDone or Success (Penumbra.Api 5.19.2 XML docs). Capability `TemporaryMods`. Paths map game paths to files or
game paths ("redirections or swaps"). `manipString`: Penumbra's `MetaApi.ConvertManips` (testing branch, read 2026-12-01 for behaviour
only) does Base64 → GZip → first byte = version; versions 0, 1, 2 are accepted; version 0 = UTF-8 JSON read by `MetaDictionary`'s
JSON converter, an array of `{"Type", "Manipulation"}` objects (the converter mod definitions use). Wardrobe writes version 0.
Penumbra itself produces version 1 (binary) for its own exports. Still to see in game: temporary-mod precedence over regular mods
(Wardrobe checks with `ResolvePath` after applying and reports what it finds). Details: `ITEM_REASSIGNMENT.md`.

### Used by Open in Penumbra and appearance capture (Penumbra.Api 5.19.2, 2026-12-05)
`OpenMainWindow(TabType tab, string modDirectory, string modName)` → `PenumbraApiEc` (ModMissing when neither matches); Wardrobe passes
`TabType.Mods` with the folder first, then the name, then empty strings to just show the mod list. The API has no collection argument:
Penumbra's settings panel keeps the collection selected in Penumbra. `GetPlayerResourcePaths()` →
`Dictionary<ushort, Dictionary<string, HashSet<string>>>` (object index → actual path → game paths) for loaded player characters;
Wardrobe uses object 0 only (the list includes other players). Paths inside the mod root are attributed to the first folder below it.
Both compile against the referenced package. `GetPlayerResourcePaths` has run in game since: outfits the user saved carry "Verified"
evidence, which only comes from it (seen in the user's database, 2026-12-15). `OpenMainWindow` has not been confirmed in game.
Capabilities `OpenModInUi`, `ReadLoadedResources`.
No IPC event exists for collection **assignment** changes; Wardrobe polls `GetCollectionForObject(0)` (through
`GetLocalPlayerCollectionAsync`) every 5 s.

### Gaps (not exposed by IPC)

| Missing | Plan |
|---|---|
| Collection **inheritance** graph (parents of a collection) | Read `pluginConfigs/Penumbra/collections/<guid>.json` → `Inheritance: Guid[]` read-only |
| Create / rename / delete permanent collections | Unsupported in PenumbraEngine; UI tells the user to do it in Penumbra |
| Mod metadata: author, description, version, website, tags | Read `<ModDirectory>/<mod>/meta.json` read-only (FileVersion 4) |
| Local mod data: notes, local tags, favourites, import date | Penumbra keeps these in `pluginConfigs/Penumbra/mod_data.db` — **a LiteDB file, not SQLite** (header "This is a LiteDB file", checked 2026-12-01). Read by `PenumbraLocalDataReader` (LiteDB 5.0.21, same as Penumbra ships; approved by the user 2026-12-01) from a shared-read **copy** in %TEMP%/Wardrobe, deleted after reading. Collection `LocalModData`: `_id` = mod folder, `Note`, `LocalTags[]`, `Favorite`, `ImportDate` (Unix ms), `Folder`, `LastConfigEdit`. Capability `ReadModLocalData` (Degraded) |
| Conflict list | Computed by Wardrobe from mod files + priorities; validated against `ResolvePath` |
| Event for display-name / metadata edits | `ModMetaWatcher`: read-only FileSystemWatcher on `<mod root>/*/meta.json` (verified missing in game 2026-12-01) |
| Default state of newly installed mods | Expected disabled (no settings entry) — **must be confirmed in Milestone 3** before we rely on it; Wardrobe explicitly checks after `ModAdded` |

## Glamourer (installed 1.7.1.3)

Package: `Glamourer.Api` **2.8.2** (MIT). Version via `Glamourer.ApiVersion.V2` → `(Major, Minor)`.

| Capability | IPC |
|---|---|
| Designs | `GetDesignList(Extended)`, `ApplyDesign(Name)`, `AddDesign`, `UpdateDesign`, `GetDesignBase64/JObject` |
| Items | `SetItem(idx, slot, itemId, stains, key, flags)`, `SetBonusItem` |
| State | `GetState(Base64)`, `ApplyState`, `ReapplyState`, `RevertState`, `RevertToAutomation`, lock/unlock |
| Events | `StateChanged(WithType)`, `StateFinalized`, `GPoseChanged` |

Used by `Wardrobe.Integrations.Glamourer.GlamourerBridge` (removed and restored at the user's request on 2026-12-01; local player = object index 0, key 0), verified against the
2.8.2 source on 2026-12-01: `ApiVersion.V2` → (Major, Minor); `GetDesignListExtended` → `Dictionary<Guid, (DisplayName, FullPath, DisplayColor, ShownInQdb)>`;
`GetStateBase64(int objectIndex, uint key)` → `(ec, string?)`; `ApplyDesign(Guid, int, uint, ApplyFlag)`; `ApplyState(object base64OrJObject, int, uint, ApplyFlag)`.
Flags used: `Once | Equipment | Customization` (Glamourer's StateDefault adds `Lock`; Wardrobe never locks). Availability is probed per label (HasFunction || HasAction).
Glamourer.Api 2.8.2 does not reference Luna, so it does not clash with Penumbra.Api's Luna fallback.
Designs as outfits use `GetDesignJObject(Guid)` → Newtonsoft `JObject` (same shape as Glamourer's design files: `Mods[]` with `Name`, `Directory`, `State`, `Priority`, `Settings[].Options[].State`); "current look" and dye keeping use `GetState(int objectIndex, uint key)` → `(ec, JObject?)` with `Equipment.<Slot>.ItemId/Stain/Stain2`. Both checked against the 2.8.2 package XML docs; JSON parsed by `GlamourerFormat` (Core), checked on all 56 of the user's design files.
"Wear this" also uses `SetItem` (label `Glamourer.SetItem.V3`, `(int objectIndex, ApiEquipSlot slot, ulong itemId, IReadOnlyList<byte> stains, uint key, ApplyFlag flags)`, checked against the 2.8.2 package XML docs) with object 0, key 0, `ApplyFlag.Once` and the slot's **current dyes** read from `GetState` (Stain, Stain2), so dyes are kept. Wardrobe's `GearSlot` values equal `ApiEquipSlot` (Head 3, Body 4, Hands 5, Legs 7, Feet 8, Ears 9, Neck 10, Wrists 11, RFinger 12, LFinger 14).
Outfit snapshots (2026-12-05) keep `GetState(0, 0)` → `JObject` as JSON and later call `ApplyState(JObject, 0, 0, Once | Equipment | Customization)` (the 2.8.2 XML docs: "either a Glamourer-supplied JObject or a Base64 string"). Behaviour checked in Glamourer's source (read only, not copied): `StateApi.Convert` → `DesignConverter.FromJsonElement` → `DesignBase.LoadDesignBase`, which reads the per-part apply flags; Glamourer writes `Apply`/`ApplyStain`/`ApplyCrest` only when true and treats missing as false; advanced dyes are the `Materials` object (hex keys, `MaterialValueDesign`; key bytes are draw object, slot, material, row, with `01` = worn on the character and slots 0–9 = head, body, hands, legs, feet, ears, neck, wrists, right ring, left ring: `MaterialValueIndex`, read 2026-12-23), applied without resetting other materials when `Once` and key 0. `LookFilter` (Core) clears the flags of unticked parts, removes `Materials` when advanced dyes are unticked, and removes `Identifier`/`Links`/`Mods` so the look is always applied as a plain look.
Dalamud `FileDialogManager.OpenFileDialog(title, filters, Action<bool, List<string>>, int selectionCountMax, string? startPath, bool isModal)` and `Draw()` (Dalamud.xml, API 15) pick outfit pictures; `ITextureProvider.GetFromFile` shows them.

Dalamud `IPlayerState` (`IsLoaded`, `ContentId`, `CharacterName`, `HomeWorld.ValueNullable?.Name`; Dalamud.xml, API 15) identifies the logged-in character for profiles, read on the framework thread.

Job automation (2026-12-05):
- `StateFinalized` (label `Glamourer.StateFinalized`, `StateFinalized.Subscriber(pi, Action<nint, StateFinalizationType>)`, 2.8.2 package): Wardrobe only listens for `ReapplyAutomation` / `RevertAutomation` on the local player's address (`IObjectTable.LocalPlayer.Address`) to say that Glamourer's automation changed the look after Wardrobe's. It never reacts by re-applying.
- Glamourer's automation sets are **not** available over IPC. Wardrobe reads `pluginConfigs/Glamourer/automation.json` read-only (shared read, cached by write time) to warn about overlapping job sets; it never writes or changes Glamourer's automation. Shape checked on the user's file: `{Version, Data:[{Name, Enabled, Priority, Identifier{Type, PlayerName, HomeWorld}, Designs[{Design, Type, Conditions{JobGroup}}]}]}`; `JobGroup` is a ClassJobCategory row (a design without it counts as row 1, all classes). Rows are mapped to jobs through `ClassJobCategory`'s per-job bool columns (named after the job abbreviations in Lumina).

"Always wear this item" (2027-01-01), read in Glamourer 1.7.1.3 (`StateEditor.ApplyDesign`, behaviour only): a `Materials` row with `Enabled` and `Revert` true
takes the row that is there off, and does nothing where there is none. Rows a design brings are kept for whatever the slot loads next.

"Wear all" / "Remove all" (2026-12-23) use the same calls. Read in Glamourer's `ItemsApi` / `ItemManager` (upstream main, behaviour only):
`SetItem` always sets the dyes to the given list (missing ones become 0), so Wardrobe reads the look first and passes both dyes; the
item ids `GetState` reports for an empty slot ("Nothing", Smallclothes) and for model-only items are accepted back; both ring slots take ring items; it returns
Success without checking that the change went through, so Wardrobe reads the look again. A restored slot is a manual Glamourer change, like
every `SetItem`: it no longer follows the gear you really wear until Glamourer reverts it.

Which option wins a file inside one Penumbra mod (2027-01-01, read in Penumbra's `Mod.GetData` / `MultiModGroup.AddData`, branch testing, behaviour only):
the group with the higher `Priority`, on a tie the later group; inside a Multi group the option with the higher `Priority`, on a tie the earlier
option; `DefaultData` last. Metadata goes the same way. Missing `Priority` in `meta.json` = 0.
Imc groups (`ImcModGroup.AddData`): `DefaultEntry` with its `AttributeMask` XORed with that of every ticked option; `OnlyAttributes` takes the rest
from the game's entry; `AllVariants` sets every variant; a ticked disable option switches the group off. `DefaultSettings` is a bit mask.

No preview-without-changing-live-state API exists. "Preview" in Wardrobe therefore means
apply-then-revert, and the UI must say so.

## Customize+ (installed 2.2.1.3, API 6.4) — optional

No package: raw call gates (`GetIpcSubscriber`), labels and signatures read from Customize+'s `CustomizePlusIpc.*.cs` and checked against
the installed DLL's strings (2026-12-05). Wardrobe requires breaking version 6.

| Label | Signature | Use |
|---|---|---|
| `CustomizePlus.General.GetApiVersion` | `() → (int breaking, int feature)` | version check |
| `CustomizePlus.General.IsValid` | `() → bool` | error state |
| `CustomizePlus.Profile.GetActiveProfileIdOnCharacter` | `(ushort objectIndex) → (int ec, Guid?)` | capture |
| `CustomizePlus.Profile.GetByUniqueId` | `(Guid) → (int ec, string? json)` | capture (templates merged), change detection |
| `CustomizePlus.Profile.GetList` | `() → IList<(Guid, name, path, characters, priority, enabled)>` | profile name |
| `CustomizePlus.Profile.GetTemplates` | `(Guid) → (int ec, List<(Guid, name, bones, enabled)>?)` | template names and ticks, capture and restore |
| `CustomizePlus.Profile.EnableTemplateByUniqueId` | `(Guid profile, Guid template) → int ec` | restore (tick a saved template), undo |
| `CustomizePlus.Profile.DisableTemplateByUniqueId` | `(Guid profile, Guid template) → int ec` | restore (untick), undo |
| `CustomizePlus.Profile.SetTemporaryProfileOnCharacter` | `(ushort, string json) → (int ec, Guid?)` | fallback restore (profile or ticked template deleted) |
| `CustomizePlus.Profile.DeleteTemporaryProfileOnCharacter` | `(ushort) → int ec` | undo, unload |
| `CustomizePlus.Profile.DeleteTemporaryProfileByUniqueId` | `(Guid) → int ec` (2.2.1.3, checked 2027-01-01) | undo, unload, login: the profile Wardrobe set |
| `CustomizePlus.Profile.OnUpdate` | event `(ushort, Guid)` | change notice |

Error codes used: 0 Success, 3 ProfileNotFound, 4 InvalidArgument (template not in that profile) (a temporary profile set by another plugin also reads as not found by id). Profiles and
templates are never created or deleted, and template contents are never edited; only the saved templates are ticked or unticked (Customize+ saves that itself); Customize+'s files are never read or written. `/customize` opens its window.

`GetActiveProfileIdOnCharacter` and `GetByUniqueId` leave temporary profiles out (upstream source, 2027-01-01), so neither tells whether Wardrobe's is still set.

## Another plugin stopping (Dalamud 15, installed assembly and upstream source, 2027-01-01)
`IDalamudPluginInterface.ActivePluginsChanged` with `Kind == PluginListInvalidationKind.Unloaded` and `AffectedInternalNames`: sent for each plugin that stops,
also during an update or reload, before it runs again. Used for `CustomizePlus` and `SimpleHeels`, which keep what Wardrobe sets in memory only.

## Simple Heels (installed 0.11.1.14, API 2.5) — optional

Raw call gates, labels from Simple Heels' `ApiProvider.cs`, checked against the installed DLL (2026-12-05). Wardrobe requires major 2.
`SimpleHeels.ApiVersion` → `(int, int)`; `SimpleHeels.GetLocalPlayer` → `string` (JSON character data: `DefaultOffset` omitted when 0,
`TempOffset`, `EmoteConfigs`); `SimpleHeels.RegisterPlayer(int objectIndex, string json)` (action; assigned data replaces the previous
assignment); `SimpleHeels.UnregisterPlayer(int)`; events `SimpleHeels.LocalChanged(string)` and `SimpleHeels.Ready()` (sent once per start; assigned data is kept in memory only, upstream source 2027-01-01). The user's
configuration is never edited. Not reported: whether the character config is disabled, model-embedded offsets, sitting/sleeping
offsets. `/heels` opens its window.

## Dalamud services we rely on
`IDalamudPluginInterface` (IPC, config dir), `IFramework.RunOnFrameworkThread`, `IDataManager`
(`GetFile(string)` → `FileResource.Data` and `FileExists(string)` for the game's own files, both in Dalamud.xml of 15.0.4.1, used by item reassignment)
(Lumina sheets), `ITextureProvider`, `IObjectTable`, `IClientState`, `IPluginLog`,
`ICommandManager`, `INotificationManager`, `IGameInteropProvider` + `ISigScanner` (native engine research only).

Job automation (Dalamud.xml, API 15, checked 2026-12-05): `IClientState.ClassJobChanged` (`Action<uint>`), `Login`, `TerritoryChanged` (`Action<uint>`), `IsLoggedIn`, `IsGPosing`; `ICondition[ConditionFlag]` with `InCombat`, `BetweenAreas`, `BetweenAreas51`, `OccupiedInCutSceneEvent`, `WatchingCutscene`, `WatchingCutscene78`, `LoggingOut`; `IPlayerState.IsLoaded`, `ClassJob` (RowRef), `CharacterName`, `HomeWorld`; `IObjectTable.LocalPlayer`; `IFramework.Update` (state is read there and cached; automation runs off the framework thread). Job icons: `ITextureProvider.GetFromGameIcon(new GameIconLookup(62100 + ClassJob id))` (icons checked to exist in the game files). ClassJob sheet members used: `Abbreviation`, `Name`, `Role` (1 tank, 2 melee, 3 ranged, 4 healer), `ClassJobCategory` (30 DoW, 31 DoM, 32 DoL, 33 DoH), `JobIndex` (0 = base class), `IsLimitedJob`, `UIPriority`.

Screenshot editor (Dalamud.xml, API 15, checked 2026-12-05): `ITextureProvider.GetFromFile` (editor display), `CreateFromImageAsync(ReadOnlyMemory<byte>, …)` (decode the original), `CreateFromRaw(RawImageSpecification.Bgra32(w, h), bytes)`; `ITextureReadbackProvider.GetRawImageAsync(wrap, TextureModificationArgs { Uv0, Uv1, MakeOpaque, DxgiFormat = 87 (B8G8R8A8_UNORM) })` (full-resolution crop of the original's pixels; returns the spec with `Pitch`), `GetSupportedImageEncoderInfos()` (`IBitmapCodecInfo.Extensions`, `ContainerGuid`) and `SaveToFileAsync(wrap, containerGuid, path, { "ImageQuality": 0.93f })` (WIC JPEG; PNG if JPEG is not offered). Turning, mirroring and shrinking are Wardrobe's own managed code (`PixelOps`); no image library was added. ImGui: `ImDrawList.AddImageQuad` (turned/mirrored drawing), `InvisibleButton` with left/right/middle buttons, `SetMouseCursor`.

In-game screenshots (Dalamud.xml / FFXIVClientStructs.xml in the dev hooks folder, checked 2026-12-05): `ITextureProvider.CreateFromImGuiViewportAsync(ImGuiViewportTextureArgs { ViewportId = ImGui.GetMainViewport().ID, TakeBeforeImGuiRender = true })` — the game's rendered frame before Dalamud/plugin ImGui is drawn, at render resolution (no desktop capture, no hooks of our own); saved with `ITextureReadbackProvider.SaveToFileAsync` (PNG); a black frame is refused (`GetRawImageAsync` + `FrameCheck`). HUD: state from `IGameGui.GameUiHidden`; hidden/shown with ClientStructs `UIModule.Instance()->GetRaptureAtkModule()->SetUiVisibility(bool)` (the game's own UI toggle), only on the framework thread and restored only if Wardrobe hid it. Escape: `IKeyState[VirtualKey.ESCAPE]`. Sound: ClientStructs `UIGlobals.PlayChatSoundEffect(6)`. `IUiBuilder.DisableGposeUiHide = true` keeps Wardrobe usable in GPose. Not used: the game's native screenshot task (`FFXIVClientStructs...Photo.ScreenShot`, only internal fields, no supported request API) and the game's screenshot folder. Limits: the game's "screenshot size" setting does not apply (capture is at render resolution); ReShade applies its effects when the frame is presented, after this copy, so they are most likely not in the picture (not tested).

## FFXIVClientStructs: hiding the weapon (installed assembly and the game's code, 2026-12-31; not seen in game yet)
`Character.DrawData` (`DrawDataContainer`): `WeaponData` (3) and `UnkWeaponData` (1) of `DrawObjectData`, each with `IsHidden` (bit 1 of `State`, 0x60) and
`Weapon` (`DrawObject.IsVisible`). `Character.IsWeaponDrawn`, `Mode` (`CharacterModes`), `TransformationId`; `IClientState.IsGPosing`, object 201 = the copy in group pose.
Read in the game's code: `HideWeapons(bool)` writes `IsWeaponHidden` and `IsHidden` on every weapon, then asks one function whether each weapon shows.
That function reads `State`, not `IsWeaponHidden`, and ignores `IsHidden` for a weapon in hand and for tools at work. Wardrobe sets `IsHidden` only.
Not used any more (1.3.1.0 did): `HideWeapons`, because portraits and Glamourer read `IsWeaponHidden` and Glamourer hooks the call.

## Game data (Lumina, bundled with Dalamud) — verified 2026-12-01

Read through `IDataManager.Excel` (`Lumina.Excel.ExcelModule.GetSheet<T>()`), sheet types from `Lumina.Excel.Sheets`.
Members checked by reflecting the shipped `Lumina.Excel.dll`; encodings checked by reading the user's game files
offline with the same `LuminaSnapshotBuilder` and matching the user's 407 mods.

| Sheet | Members used | Verified encoding |
|---|---|---|
| `Item` | `Name`, `ModelMain`, `ModelSub`, `EquipSlotCategory` | gear: `set = ModelMain & 0xFFFF`, `variant = (ModelMain >> 16) & 0xFFFF`; weapon: `w = & 0xFFFF`, `b = >> 16`, `variant = >> 32` (e.g. Weathered Shortsword → w0201 b0043 v1) |
| `EquipSlotCategory` | `MainHand, OffHand, Head, Body, Gloves, Legs, Feet, Ears, Neck, Wrists, FingerL, FingerR` (sbyte, 1 = occupies) | slot → file code met/top/glv/dwn/sho/ear/nek/wrs/rir+ril |
| `ModelChara` | `Type`, `Model`, `Base`, `Variant` | Type 3 → `chara/monster/m{Model}/obj/body/b{Base}`, Type 2 → `chara/demihuman/d{Model}` |
| `Mount` | `Singular`, `ModelChara` (RowRef) | e.g. hybodus → m0651 |
| `Companion` | `Singular`, `Model` (RowRef ModelChara) | **m8xxx are minions** (m8009 chigoe larva, m8045 wind-up airship) |
| `Ornament` | `Singular`, `Model` (ushort = ModelChara row id) | Parasol → ModelChara 2939 → m6001 b0001 |
| `Emote` / `ActionTimeline` | `Emote.Name`, `Emote.ActionTimeline[]` → `ActionTimeline.Key` | key `emote/pose05_loop` ↔ `chara/human/c*/animation/a*/bt_common/emote/pose05_loop.pap` |
| `CharaMakeCustomize` | — | has no name field; hairstyles are only named via unlock items → not used |

Coverage on the user's library: gear 85%, accessories 94%, weapons 75%, monster models 95%, body animations 59%
(the rest are Change-Pose variants and job actions, which have no emote row), demihuman 41%. 283/407 mods get named items.
Mount/minion names are stored lowercase in the sheets; Wardrobe capitalises the first letter.
