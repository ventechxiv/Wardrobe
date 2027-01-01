# Automatic imports (Milestone 3)

Verified facts this design relies on (2026-12-01):

- `Penumbra.InstallMod.V5(string path) -> int ec` accepts `.pmp`, `.pcp`, `.ttmp`, `.ttmp2`. **Success only means queued**;
  the new mod is reported later through the `ModAdded(string modDirectory)` event. No result links the call to the mod.
- Penumbra never overwrites on import: a second import of the same mod gets a new folder such as `Name (2)`
  (seen in the user's library: "[Moon] Moon Choker_DT Upgrade - Zoey's Fox (2)").
- Penumbra has its own watcher (`Watcher.EnableDirectoryWatch`, `Watcher.EnableAutomaticModImport`, `Watcher.WatchDirectory`
  in `pluginConfigs/Penumbra/config/penumbra.json`, written only when not default; both default to off; off for this user).
  Wardrobe reads these read-only and refuses to auto-import from a folder Penumbra also auto-imports from.
- The user's Downloads folder holds `.pmp`, `.ttmp2`, `.zip` and `.7z`. Zips are containers with several alternative packages
  (e.g. a facewear and a wrist version; IVCS and vanilla animation versions). A container therefore needs a user choice.

## Pipeline

1. **Watch** configured folders (default: the user's Downloads) with a `FileSystemWatcher`, plus a reconciliation scan at
   startup and periodically, because watchers miss events. Read-only: Wardrobe never moves, renames or deletes downloads.
2. **Wait for completion**: ignore browser partials (`.crdownload`, `.part`, `.tmp`, `.download`, `.opdownload`); a file is
   ready when its size and write time are unchanged for a settle period and it can be opened while denying other writers.
3. **Inspect** (Core, no Dalamud): sniff by content, not extension: zip (`PK\x03\x04`), 7z, rar.
   - Zip with `meta.json` + `default_mod.json` at the root → Penumbra package (`.pmp`); read name/author/version.
   - Zip with `TTMPL.mpl` → TexTools package (`.ttmp2`/`.ttmp`); read name/author/version.
   - Other zip → container: list nested `.pmp/.pcp/.ttmp/.ttmp2` entries.
   - 7z/rar → read with SharpCompress (MIT, approved 2026-12-01): containers of packages, same limits; password-protected
     and incomplete multi-part archives are refused. Tested on a real .7z made with libarchive; no real .rar was available.
   - **Containers are imported whole** (user's choice, 2026-12-01): state Ready, "Import all (N)" imports every package inside
     one after another (each copied out to Wardrobe's staging folder, checked again, then handed to Penumbra; nothing is
     extracted into Downloads); "Only this" still imports a single package. Auto-import treats containers like packages.
   - Limits on every zip: max 20,000 entries, max 8 GB declared uncompressed (no ratio limit: plain textures of real mods reach
     1000:1), entry names with `..`, a root, or a drive are rejected (zip-slip).
4. **Hash** (SHA-256, streamed) to recognise a file already seen or imported.
5. **Decide** (step 2): auto-import a valid package or archive of packages that is not known by hash and whose name does not
   match an installed mod; everything else waits for the user.
6. **Install** (step 2): through `IModEngine.Mods.ImportPackageAsync`, one at a time; link the next `ModAdded` to it; verify
   the mod is disabled in every collection Wardrobe can read and report (never toggle) if not.
7. **History** (schema v7, user data: never pruned by scans) of every package seen and its outcome.

## Step 1 scope (this step)
Watching, completion detection, inspection, hashing, history and an Imports tab that lists what was found.
**Nothing is installed in step 1.**

## Step 2 scope (done)
Installing (manual, per-package choice for containers, opt-in automatic), linking `ModAdded`, verifying disabled, staging cleanup, interrupted-import handling and notifications, as described in steps 5–7 above.
