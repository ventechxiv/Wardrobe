# Wardrobe

A Dalamud plugin for FINAL FANTASY XIV that turns your Penumbra mod library into a browsable wardrobe: it sorts your mods into
categories automatically, shows what each one changes in game, sorts out conflicts, manages outfits with Glamourer, and can show
a gear mod on a different item.

Wardrobe works **on top of Penumbra**: it talks to Penumbra through its official IPC and never writes to Penumbra's configuration
or mod folders. New mods it imports arrive disabled; it never turns mods on, deletes or overwrites anything on its own, only when you click
something that says so.

> Status: version 1.0 (the exact current version is in `repo.json`). Built and tested against Dalamud API 15, Penumbra 1.7.2.1 and
> Glamourer 1.7.1.3. Some newer features haven't been checked in game yet; see [`docs/STATUS.md`](docs/STATUS.md).

## Features

- **Mod library** — automatic categories (Clothing, Accessories, Character Appearance, Animations, Weapons & Effects, Minions,
  Mounts, Audio, Utilities) from the files each mod changes, with your own corrections and tags on top. Compact sidebar with
  filter buttons, or a folder tree; favourites, recently added, search by mod, item, category or tag.
- **Custom categories** — make your own categories in the sidebar (at the top level or under a built-in one) and tick them for a
  mod in "Edit categories". They live in Wardrobe's database, never in Penumbra, and survive rescans.
- **Items** — every gear item, mount, minion, fashion accessory and emote your mods change: which mods, which one shows, which items
  share a model, free items per slot, reservations.
- **Smart Priority** — turning a mod on makes it win the files it shares with other enabled mods, using the smallest priority
  change that works; protections, confirmation for side effects, history and undo.
- **Conflicts** — pairs of enabled mods fighting over the same files, who wins, and one-click fixes.
- **Outfits and profiles** — Glamourer designs as outfits (with their linked mods), saved looks, per-character profiles.
- **Outfit variants** — group outfits into a family (say, one dress in three colours) that shares one card in the gallery; pick
  the variant from the card's dropdown, and rename, reorder, add to or ungroup the family in "Manage Variants".
- **Complete looks with Customize+ and Simple Heels** — an outfit can also save your Customize+ body scaling and your Simple Heels
  offsets and put them back when you wear it. Both are optional: Wardrobe works without them.
- **Job automation** — pick an outfit per job for each character, and Wardrobe wears it when you change job (and, if you like,
  when you log in). It waits until it's safe (not loading, not in a cutscene, optionally not in combat), and it skips an outfit
  that needs your attention and tells you why instead.
- **In-game screenshots** — take an outfit's picture in game (with a countdown, the HUD hidden, in GPose too), then crop it in the
  screenshot editor. The original screenshot is always kept.
- **Wardrobe Studio and background removal** — choose how outfit cards show their pictures (presets per outfit, category,
  character or everywhere). "Standardize Portraits" removes the backgrounds of many pictures at once with a local model that is
  downloaded only if you agree; originals are kept and a run can be undone. Studio never changes your mods or looks.
- **Change item** — show a gear mod on another item in the same slot: preview every file and metadata change, apply it to your
  current collection as a temporary Penumbra mod (removable at any time, re-applied when Penumbra restarts), "Change and Wear",
  "Wear for everyone" (visible to others through sync plugins), or save the whole mod plus the change as a new mod (.pmp).
- **Imports** — watches your downloads folder and imports mod packages through Penumbra (disabled), including every package
  inside .zip, .7z and .rar archives.

## Install

1. In game, open Dalamud Settings (`/xlsettings`) → **Experimental**.
2. Under **Custom Plugin Repositories**, add this URL and tick **Enabled**, then **Save**:
   ```
   https://raw.githubusercontent.com/ventechxiv/Wardrobe/main/repo.json
   ```
3. Open the plugin installer (`/xlplugins`), search for **Wardrobe** and install it.
4. `/wardrobe` opens the window. Penumbra is required; Glamourer is optional (outfits and wearing items).

Wardrobe is a third-party plugin, not reviewed by the Dalamud team. It is early development software: keep backups of anything you
care about (it never changes Penumbra's files, but mod settings changes are real).

## Install from source (developers)

1. Install the .NET 10 SDK and run XIVLauncher with Dalamud once.
2. `dotnet build Wardrobe.slnx -c Release`
3. Dalamud Settings → Experimental → Dev Plugin Locations → add `src/Wardrobe.Plugin/bin/Release/Wardrobe.dll`.

## Releasing (maintainer)

Wardrobe is developed in the maintainer's main repository, where its CI and release workflows live; this repository only receives
releases.

1. Raise `<Version>` in `src/Wardrobe.Plugin/Wardrobe.Plugin.csproj` and add a `## <version> — <date>` section to `docs/CHANGELOG.md`
   (it becomes the release notes and the in-game "What's new"). Commit to main.
2. Push the tag `wardrobe-v<version>` in the main repository. The release workflow then checks the tag matches the csproj version and
   the changelog has that section, runs the tests and builds the plugin with Dalamud's dev assemblies. Then it publishes, in this
   order: it checks this folder on the main repository's main is what was tagged, updates `repo.json` there (both versions,
   `LastUpdate`, the three download links to tag `v<version>`), pushes this folder here as tag `v<version>`, creates the GitHub
   release from that tag with `latest.zip`, and only then updates this repository's `main`, which is when players are offered the
   update. Rerunning it skips what is already done. It needs the `WARDROBE_RELEASE_TOKEN` secret (contents read/write on this repository).
3. Refresh the combined plugin repository by hand afterwards.

To rehearse a release without touching players or the main repository's `main`, run the workflow by hand (Actions → Wardrobe
release → Run workflow) with `target_repo` set to a private test repository and `tag` set to a `wardrobe-test-v<version>` tag. It
publishes there exactly as it would here, but `repo.json` is updated on a temporary branch that is never pushed back.

Without the workflow: build with `dotnet build src/Wardrobe.Plugin/Wardrobe.Plugin.csproj -c Release`
(→ `src/Wardrobe.Plugin/bin/Release/Wardrobe/latest.zip`), then run the workflow's publish script from the main repository's root,
`.github/scripts/wardrobe-publish.ps1 -Version <version> -TagSha <tagged commit> -Zip <latest.zip> -NotesFile <notes>
-ReleaseGitUrl https://github.com/ventechxiv/Wardrobe.git` (needs `gh` signed in and push access here). It does the same steps in
the same order.

## Building and testing

- `dotnet build Wardrobe.slnx -c Debug`
- `dotnet test` (unit tests need no game; a few opt-in checks read a real mod library read-only, see `docs/TESTING.md`)
- `tools/GameFileCheck` compares Wardrobe's game-file readers with the installed game (read-only).

Architecture and design notes are in [`docs/`](docs/): start with `ARCHITECTURE.md` and `ROADMAP.md`.

## Sharing mods made with "Change item"

A package saved with **Save as new mod** contains copies of the original mod's files. They belong to the mod's author: share such
packages only where the author allows it.

## Credits and licences

Wardrobe is MIT-licensed (see [`LICENSE`](LICENSE)). It uses Penumbra.Api and Glamourer.Api (MIT) for IPC, LiteDB (MIT),
SharpCompress (MIT) and Microsoft.Data.Sqlite. It contains no code from Penumbra itself. Details: [`docs/LICENSE_NOTICES.md`](docs/LICENSE_NOTICES.md).

FINAL FANTASY XIV © SQUARE ENIX CO., LTD. Wardrobe is not affiliated with or endorsed by Square Enix.
