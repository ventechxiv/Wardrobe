# Security and safety

## Archives (M3)
- Never execute anything from a mod archive.
- Reject entries with absolute paths, `..` segments, drive letters, alternate data streams or reserved device names; resolve the final path and require it to stay under the extraction root.
- Limits: total uncompressed size, per-entry size, compression ratio, entry count, nesting depth.
- Identify formats by magic bytes, not extension. Extract to a Wardrobe-owned staging folder; never overwrite an existing mod folder.
- Never delete the user's original download.

## Penumbra / game state
- Penumbra config and mod folders: read-only, preferably from copies. All changes go through IPC.
- New imports stay disabled. Priority changes and disabling other mods always need user approval.
- Native engine: never active alongside Penumbra; self-disables when signatures fail or the game version changes until revalidated.

## Privacy
- No telemetry. No uploads of mod images or files. Local AI only, models downloaded only after the user approves.
- Browser extension (M10): localhost-only, authenticated with a per-install token, receives only mod-page metadata; never history, cookies or credentials.
- Source providers respect site terms, logins and rate limits; never bypass paid content.
