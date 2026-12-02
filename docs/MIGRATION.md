# Migration

## Penumbra library → Wardrobe (M2)
Read-only. Wardrobe indexes mods via IPC + `meta.json`, mirrors collections (with inheritance read
from Penumbra's collection files), and preserves names, creators, enabled states, priorities,
options, tags, notes and folder organisation by *referencing* Penumbra's data, never rewriting it.
Output: a migration report (discovered / indexed / auto-categorised / needs review / duplicates /
missing files / unsupported features / compatibility warnings).

## Penumbra → native engine (M8–M9)
1. Preview: per-mod and per-collection report of what the native engine supports.
2. Backup: copy Penumbra's config folder and Wardrobe's database.
3. Shadow validation run must pass for the user's actual collections.
4. User disables Penumbra themselves; Wardrobe never uninstalls it.
5. Rollback: disable standalone mode → re-enable Penumbra → restore backup if needed. Safe mode starts Wardrobe with the native engine off.

Not yet implemented.
