# A saved outfit's character as a companion — research (2026-12-23)

Question: can a character in a saved outfit follow you around like a minion? Research only: nothing was built, and nothing below was
run in game. API facts were read from the current upstream sources on 2026-12-23. "Not checked" marks what is only assumed.

**Off the table.** Glamourer 1.6.0.0 removed "Turn Human" for non-human NPCs; its changelog names sync problems, crashes and wrong data
sent to the server. `InternalStateEditor.ChangeModelId` now returns false for every non-human actor. Wardrobe will not get around that by
changing a minion's model id, hooking character creation or writing game memory.

## 1. An extra character through a posing plugin (Brio), for GPose pictures

- **Possible:** yes, in GPose only. Every call in Brio's actor IPC returns null, false or `IsNotInGPose` outside it. The extra
  character stands and poses; it does not follow you in normal play.
- **API** (`Brio.API`, MIT; Brio itself is GPL-3.0, so no code may be copied): `IState.ApiVersion`, `IsAvailable`, `IsValidGPoseSession`;
  `IActor.Spawn(SpawnFlags, bool select, bool frozen)` → `IGameObject?` (a copy of your character), `Despawn`, `Exists`, `SaveMCDF`,
  `LoadMCDF`. Users can switch Brio's IPC off.
- **Look:** Glamourer's `ApplyState` / `ApplyDesign` take an object index, so the saved look can go on the new actor. Brio does the same.
- **Mods are the hard part.** Mods come from the actor's Penumbra collection. If both characters share yours, they share its mods, options and
  priorities, so two outfits that need different mods clash. Ways out: `SetCollectionForObject` with a collection the user made (Wardrobe
  cannot create one); `CreateTemporaryCollection` + `AssignTemporaryCollection` + `AddTemporaryMod`, where Wardrobe must work out every
  file itself; or Brio's MCDF, which packs the mod files into a file that is easy to share by accident.
- **Seen by others:** no. The actor exists only on your PC. Others see the picture.
- **Risks:** Brio calls itself beta and its IPC can change; actors must be cleaned up when GPose or Wardrobe closes; assignments must be
  undone; `LoadMCDF` waits for its work inside the call, so it could freeze the game briefly (not checked).
- **Effort:** medium for a copy sharing your current mods; large for two different modded outfits side by side.
- **Without any code:** Brio already lets you spawn an actor and pick its Penumbra collection and Glamourer design.

## 2. A Penumbra mod that replaces a minion's model

- **Possible:** yes, as a hand-made mod. The game keeps running the minion (it follows, idles and despawns as usual), only its files differ.
- **Needs:** a minion is a monster model (`chara/monster/m8xxx/obj/body/b0001/…`) with its own skeleton and animations. The whole
  character (body, face, hair, tail, each gear piece) has to be merged into its model within the format's limits, re-rigged to the
  minion's skeleton or shipped with a replaced skeleton and animations, with materials moved off the skin, hair and eye shaders that
  read a player's colours, and dyes baked into textures. Every outfit is a new build.
- **API:** none that helps. Penumbra loads the finished mod like any other (`AddTemporaryMod`, or a normal import).
- **Could Wardrobe help?** Barely: it could import the finished mod (disabled, as always) and pair it with an outfit. Making the model is
  Blender work; Wardrobe's own .mdl/.mtrl editor only changes names of equal length.
- **Seen by others:** probably. The open sync client that was read collects the files of your minion or mount too
  (`CacheCreationService`, `ObjectKind.MinionOrMount`). Other sync plugins, and people without one, were not checked; without sync
  others see the normal minion. Big files count towards their upload and performance limits.
- **Risks:** a wrong skeleton or animation can crash the game, for synced friends too; merging paid or private mods into one file
  breaks many creators' terms; it breaks with game or mod updates.
- **Effort:** very large to automate and unreliable; large by hand for each outfit.

## Recommendation

**Don't build either now.** No official API gives a dressed character that follows you around, and the ways that would are the
ones Glamourer removed for good reason.
- For pictures, use Brio by hand (option 1, "Without any code").
- If demand is real, the smallest safe step is a "Pose with this outfit" button: optional, GPose only, a copy sharing your current
  collection. It needs approval first, plus an in-game test of Brio's IPC.
- A minion replacement stays a one-off art project in its own mod folder, not a Wardrobe feature.

Sources: `Etheirys/Brio.API` (`IActor`, `IState`, `SpawnFlags`), `Etheirys/Brio` (`ActorAPI`, `ActorSpawnService`, `GlamourerService`),
`Ottermandias/Glamourer` (`GlamourerChangelog`, `InternalStateEditor`, `ItemsApi`), `Ottermandias/Penumbra.Api` (`Temporary`, `Collection`),
`universalconquistador/MareSynchronosClient` (`CacheCreationService`). Read for behaviour only, nothing copied.
