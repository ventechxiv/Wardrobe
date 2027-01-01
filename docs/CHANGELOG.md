# Changelog

## 1.3.3.0 — 2027-01-01
- Outfits and mods with a star now come first in their lists. The rest keeps the order you chose. Recently Added still shows the newest first.
- Clicking an outfit's star no longer counts as editing the outfit, and no longer gets lost while the outfit is being saved.
- "Favourite family" in Manage Variants always matches the star on the card, and "Ungroup Family" keeps the star.
- "Favourites" in the Studio's batch includes starred cards with variants.

## 1.3.2.0 — 2027-01-01
- New "Always wear this item" in a mod's Wear tab: the item, for example your wedding ring, goes on with every outfit that puts gear on, also ones you save later. Your saved outfits stay as they are. Stop it there, or under Outfits > More > Always worn.
- Mods with very plain textures are no longer refused as "suspicious". Files refused before are checked again and wait in Imports for you.
- "Hide my weapon when it's put away" no longer makes your portraits look out of date, and outfits saved while it is on no longer remember the weapon as hidden. Outfits saved with it on before: save their look once more.
- "Capture my current look" keeps an outfit's saved look when your current one can't be read.
- "Capture my current look" on an outfit made from a Glamourer design now really puts that look on when you wear it.
- "Undo" on the Outfits tab never puts one character's look on another.
- If a mod's item can't be put on, the priority raised for it goes back by itself.
- New outfits save your body scaling again when Customize+ started after Wardrobe.
- A permanent copy from "Change item" keeps the textures and effects that the mod's other pieces share with the item you moved.
- Removing a changed item puts back only that slot, and never on another character.
- Undo puts raised priorities back in more cases: with the priority history off, and after several outfits in a row. Priorities and options you changed yourself stay.
- Job automation also puts an outfit on when only its advanced dyes, glasses, hat, body scaling or heels are missing, or when another mod covers it. Before, it took the outfit for already worn.
- A temporary Customize+ profile that an outfit put on is removed when you log in again, so it can no longer stay on by mistake. Wear the outfit again to get it back; a job rule with "on login" does that for you.
- Change item uses the right file when two ticked options of a mod change the same one, and follows options that show or hide parts of an item.
- Wearing an outfit never turns on a mod that the outfit leaves off, and only one outfit is put on at a time.
- Automatic import no longer brings in the same mod twice, and no longer brings back a mod you deleted. It carries on when Penumbra was closed for a while.
- Wardrobe notices when you choose another mod folder in Penumbra.
- Many small fixes in the save window, pictures, variants, Studio, Imports and "Change item".

## 1.3.1.0 — 2026-12-25
- New "Hide my weapon when it's put away" in Wardrobe's settings menu: your weapon or tool shows only while it is drawn, with every job and outfit. Only you see it this way, and the game's own setting stays as it is.

## 1.3.0.0 — 2026-12-24
- Change a mod's options in the Options tab of its details, without opening Penumbra: dropdowns and checkboxes with the names and order the mod's author chose. Mods with many options get a filter box.
- If a new choice clashes with another mod you have on, Wardrobe asks first: switch and make it win, just switch, or cancel. It also asks before taking files from a protected or Always on mod.
- "Undo option change" takes your last option change back, and the priority if it was raised for it. Anything you changed since is left alone.
- Choosing an option never turns a mod on. If the mod is off, the choice is saved for when you turn it on.
- A few special kinds of option groups are shown but still have to be changed in Penumbra.
- A mod's details are split into three tabs: Wear (picture, Wear this, Wear all, Remove all), Options, and Details (categories, priority, Always on, protection, changes in game, description). The mod's name and its on/off switch stay visible, and the picture shrinks to fit, so you scroll much less.

## 1.2.0.0 — 2026-12-23
- New "Wear all" button in a mod's details, for mods that change gear in two or more slots: turns the mod on once and puts on one item per slot, keeping each slot's dyes. Hover it to see what goes on. If a slot fails, the rest still goes on and one message says which.
- New "Remove all" button: takes off only what Wardrobe put on for that mod, each slot back to the item, dyes and advanced dyes from before. Slots you changed since stay as they are, and the mod stays on.
- If putting a mod on raised its priority, "Remove all" and "Undo wear" now put the priority back too, unless you changed it yourself since.
- Rings are offered for each hand the mod changes. Before, only one hand could be put on.
- "Undo wear" goes back to before the first item when you wear several from the same mod. It no longer puts an old look over other changes you made since, over an outfit you wore since, or on another character.

## 1.1.0.0 — 2026-12-22
- A simpler window: Wardrobe opens on Outfits, with four tabs (Outfits, Mods, Items and Imports). Conflicts, Priority, Report, Engine and Diagnostics are still there: click the gear beside the tabs and tick "Show advanced tabs".
- The Outfits toolbar keeps saving, search, favourites and undo. Category, sorting, card size and variants moved into "View"; job automation, importing designs, Studio, outfit families and character profiles into "More".
- Outfit cards have one big Wear This button. Edit, picture, variants, delete and "Wear for a job" (was the lightning bolt) are in the menu button beside it. Right-clicking a picture still works.
- The Penumbra status line shows only when something is wrong. A category or profile that hides outfits is named on the toolbar.
- If one part of Wardrobe fails to start (for example watching your downloads folder), the rest still loads: profiles, outfits and job automation no longer depend on it.
- Wardrobe keeps only its 3 newest database backups (made before each update of its database) and deletes older ones, so they no longer pile up in its folder. Nothing else is touched.
- Features that haven't been fully checked in game yet are marked "Experimental": Wardrobe Studio, background removal, job automation, "Wear for everyone" and applying a changed item. Hover the mark to see what isn't confirmed. They all work as before.

## 1.0.0.9 — 2026-12-21
- New "Always on" checkbox in a mod's details. Outfits and automation never switch that mod off, never change its options or priority, and never put one of their mods over it. It counts for every outfit, including ones you save later. A mod of the outfit that changes the same files still goes on, but stays under it.

## 1.0.0.8 — 2026-12-16
- Wearing an outfit no longer switches off a mod that the outfit already covers by priority, such as a second eye mod under your look's eye mod. It changes nothing you can see, so it stays on.

## 1.0.0.7 — 2026-12-15
- Eye, skin and hair mods that need a shader framework (such as Iris Framework's Aurora Iris) now keep it: saving an outfit includes the framework under "Required dependencies", and wearing an outfit never switches a shader framework off.

## 1.0.0.6 — 2026-12-10
- Job automation now puts your job's outfit on when you log in, even if you haven't opened Wardrobe yet. Before, it said the outfit "no longer exists" until the Outfits tab had been opened once.

## 1.0.0.5 — 2026-12-09
- Manage Variants marks the variant you chose in the card's dropdown as "chosen on the card", instead of sometimes naming a variant the card wasn't showing.

## 1.0.0.4 — 2026-12-09
- Choosing a variant in a card's dropdown now switches the card, even while you're wearing another variant of that family. A new family shows the variant you're wearing until you choose one.

## 1.0.0.3 — 2026-12-07
- "Delete the Whole Family" deletes only your current character's variants; variants that belong to another character profile stay, and the confirmation says how many. Manage Variants marks those variants with their profile's name.
- A starred variant stars its family's card, and Favourites shows it. Un-starring a family card clears the stars of its variants too.
- Quick changes to any setting (outfit view, panel layout, screenshot settings…) always keep the last change after a restart.
- Replaced Studio background images, and masks from a background removal that finished after the editor was closed, no longer stay behind in Wardrobe's picture folder.
- Closing the Studio window discards preset edits you didn't save.
- A family change made while Wardrobe is still starting up is no longer lost.

## 1.0.0.2 — 2026-12-07
- "Add Variant from Current Look" could occasionally save the outfit without adding it to the family; it now always joins.
- A family made from a favourite outfit keeps its star.
- Reordering variants quickly, or changing Studio presets quickly, could come back in an older order after a restart; the last change is now the one kept.
- Cancelling background removal just stops, instead of showing an error.
- Closing the Studio window no longer takes away Standardize Portraits' Undo; it stays until you press Keep, run it again, or restart.
- Studio Framing opened from a family card previews the same preset the card uses.

## 1.0.0.1 — 2026-12-06
- On a card with variants, the variant dropdown is now the name: it shows the chosen variant's name across the card, without a separate shortened name beside it (also in list view).
- The Outfits toolbar wraps onto another line when the window is narrow, so the view buttons, Group variants, Families, card size and Fit/Fill no longer disappear off the edge.

## 1.0.0.0 — 2026-12-06
- **Remove the background of outfit screenshots.** When you take a screenshot for an outfit, choose "No background" or "Studio background" under Screenshot settings, or right-click any outfit's picture → Remove Background (also a button in Edit Outfit). The character is cut out on your PC (a one-time 168 MB model download that you agree to first; screenshots are never uploaded), using your graphics card when it can. The editor shows the cut-out on a checkerboard with a before view, sensitivity and edge softness sliders, hair-and-tail edge clean-up, Restore and Erase brushes, undo/redo and reset. The original screenshot is always kept, so you can change or undo it later.
- **Wardrobe Studio.** A Studio button on the Outfits tab gives cards with a cut-out picture the same framing and background: full body, three-quarter, upper body or portrait; feet or heads lined up; optional ground shadow and border. Eight presets (Midnight, Moonlight, Plum, Rose, Ivory, Obsidian, Eorzean Studio, Transparent) plus your own: solid colour, gradient, radial gradient or an image, with opacity, brightness and vignette. Set a default, or a preset per category or character profile. Right-click a picture → Studio Framing to adjust one outfit (zoom, position, its own preset, or no Studio). Studio only changes how cards are drawn, never the screenshots, and can be turned off.
- **Standardize Portraits** (in the Studio window) removes the background of many outfit pictures in one go (all, favourites, a category or a character profile; untick any you want to skip), with progress, Cancel, and Undo afterwards. Outfits' own Studio settings are left alone.
- **Outfit variants.** Group versions of an outfit under one card with a small dropdown, e.g. "Autumn Vibes [Outdoor ▼]". Right-click a picture for Add Variant from Current Look, Duplicate as Variant, **Add Existing Outfit as Variant** (for outfits you already saved), Manage Variants, Set as Default Variant and Move to Outfit Family. Choosing a variant only changes what the card shows and what Wear This, Edit and Automate use; it never puts anything on, and the choice is remembered. Each variant keeps its own mods, look, screenshot and automation. Delete on a family card asks whether to delete the shown variant or the whole family. "Group variants" switches between one card per family and every variant on its own card; "Families…" lists your families and suggests outfits whose names look like variants (nothing is grouped unless you choose to). Existing outfits stay as they are.

## 0.1.13.0 — 2026-12-06
- **Idle mods can be paired with an outfit.** In Save Outfit, tick "Animations & poses" and the idle, pose and emote mods you have on are listed with the look (before, they were never found because animation files don't show among your character's loaded files). Mods filed under Animations that you add by hand go in the same group. Wearing an outfit saved with animations offers to switch off other enabled animation mods that change the same files.

## 0.1.12.0 — 2026-12-06
- **Make your own library categories.** "+ New category" under the category list makes a top-level one; right-click a category for "New category inside …". Put mods in it with Edit categories on the mod. Your categories are kept in Wardrobe (Penumbra is not changed), survive rescans, stay visible while empty, and can be deleted from their right-click menu (their mods stay in the library).
- **Automation job picker shows every class and job.** Crafters, gatherers, limited jobs and the base classes without a job stone (Gladiator, Arcanist, Rogue…) were in the list but below the fold. Group names now sit beside their jobs and the window opens taller, so all groups fit without scrolling.

## 0.1.11.0 — 2026-12-05
- **What's new window.** After Wardrobe updates, a window shows what changed since the version you used last (once per update). Open it any time with `/wardrobe changelog`, which lists every version.
- Save Outfit has an "Add new category" box under the Category dropdown: type a name and press Add category (or Enter) to put the outfit in a category of your own. It joins the dropdown for other outfits once the outfit is saved.

## 0.1.10.0 — 2026-12-05
- The tags list in "Edit categories & tags" now scrolls in its own box when a mod has many tags, so the categories below stay on screen.

## 0.1.9.0 — 2026-12-05
- **Customize+ stays editable.** Wearing an outfit now ticks the templates that were ticked when you saved it, in your own Customize+ profile (and unticks the ones that were unticked), instead of setting a temporary profile. Customize+ no longer shows your character as locked by another plugin, so you can keep editing the profile and its templates; your edits show the next time you wear the outfit. Undo puts the previous ticks back. Only if the saved profile or one of its ticked templates was deleted does Wardrobe fall back to the saved copy as a temporary profile, and it says so. Templates added to the profile after saving are left as they are. If the profile is not the one applied to your character (turned off, or another profile has priority), Wardrobe warns you instead of switching profiles.

## 0.1.8.0 — 2026-12-05
- **Open in Penumbra** everywhere a mod is shown: the selected mod panel, right-click on mod tiles and list rows, conflicts, Smart Priority results, changed items, missing mods when wearing an outfit, and the outfit editor. Penumbra opens with the mod selected (found by folder, then by name; if it cannot be found, Penumbra's mod list opens and Wardrobe says so). Penumbra shows the settings of the collection selected in its own window; its API cannot choose that. Greyed out with the reason when Penumbra is not available.
- **Complete appearance capture.** Save Outfit now finds every mod behind your current look, not only clothing: hair, body and frameworks, face, skin, eyes, ears/tails/horns, nails and teeth, racial scaling and required dependencies. Mods are found from the files your character has loaded (marked "on character"); mods that may apply without showing there (file swaps, racial scaling) are marked "inferred"; you can add any mod by hand. If Penumbra cannot list your character's files, the mods are inferred from what is enabled and the dialog says so.
- New "Appearance capture" section with presets (Complete Appearance — the default, Appearance Only, Clothing Only, Select All, Custom) and a checkbox per part. Animations, poses and audio are off by default.
- "Captured appearance" in the save and edit windows lists the mods by part, with Open in Penumbra, include/exclude, saved options and priority on hover, "Update from current" per mod, and Recapture per part (the rest of the outfit stays as saved; hair, face, eyes, skin and body also take their Glamourer customization values).
- **Customize+ body scaling** (Customize+ API 6): the active profile's bone data is saved as Wardrobe's own copy and applied as a temporary profile when you wear the outfit. Your Customize+ profiles and templates are never edited. The edit window says when the saved profile was renamed, edited or deleted since.
- **Simple Heels** (API 2): the heel offset for what you wear is saved and assigned to your character when you wear the outfit; your own heel configs are never edited. A saved zero means "no offset"; an outfit that did not save heels leaves Simple Heels as it is. Offsets never add up from one outfit to the next.
- Wear This restores everything as one step: mods, options, priorities, the Glamourer look, then body scaling and heels after the redraw. With a complete appearance snapshot, mods that change the same hair, face, body… files as the outfit are offered to be switched off; other hair or body mods are left alone, and shared body frameworks are never switched off (you get a note instead). Undo and job automation put body scaling and heels back too. If wearing stops with an error part-way, Wardrobe puts back what it already changed and lists what could not be restored.
- Outfits saved before this are marked as legacy (clothing and accessories only) and are never given your current hair or body by themselves. "Upgrade Appearance Snapshot" (right-click the card picture, or in the edit window) adds them for you to review before saving.
- Diagnostics has an "Appearance integrations" section: Customize+ and Simple Heels status, API version, what is captured and restored, what is not supported, and the last error.
- Changing the collection assigned to your character in Penumbra is now noticed within a few seconds (Penumbra has no event for it).
- New outfit category "NSFW".
- New command `/outfits` opens Wardrobe on the Outfits tab.
- Not yet tested in game: everything above.

## 0.1.7.0 — 2026-12-05
- **Take Screenshot.** The Save Outfit and Edit windows now have Import Screenshot and Take Screenshot (Replace / Retake once there is a picture), plus Edit and Remove. Take Screenshot captures the game as it is now, including in GPose, at full resolution. Wardrobe's and other plugins' windows never appear in the picture, and the game HUD can be hidden for it and is put back exactly as it was. Then the crop editor opens; it also has a Retake Screenshot button. Your unsaved outfit details are kept throughout.
- Screenshot settings (remembered): capture delay (Instant, 3, 5 or 10 seconds, with a small countdown; Esc cancels), hide Wardrobe, hide game UI, open crop editor, play sound.
- If your gear, dyes or appearance changed since the outfit's look was captured, Wardrobe asks whether to keep the saved look, update it to match the screenshot, or drop the screenshot.
- Right-click a card's picture to take a new screenshot for that outfit. Only the picture changes.
- Wardrobe's windows now stay open in GPose, so you can take screenshots there.
- Note: ReShade effects are probably not included in the picture (the frame is taken before plugin overlays are drawn, and ReShade usually applies its effects later). The game's own effects, GPose filters and depth of field are included.

## 0.1.6.0 — 2026-12-05
- **Fix:** notes such as "made for another body type", "belongs to another profile" or "not analysed yet" no longer stop Wear This or job automation. The outfit is worn straight away and the note is shown in the message. Only missing mods, a snapshot that would switch mods off, or Glamourer not running still ask first.
- **Screenshot editor.** Importing a screenshot (Save Outfit, Edit, or a card) now opens "Edit Outfit Screenshot": drag the crop box around your character, resize it by its corners and edges, zoom with the mouse wheel, move the picture, turn it left or right and mirror it, with a rule-of-thirds grid and the area outside the crop darkened. A live preview shows exactly how the outfit card will look. Apply Crop, Use Original (skip cropping) or Cancel (keeps the previous picture).
- Crop shapes: Wardrobe Card (the default, the exact shape of the card picture), Freeform, Original, 3:4, 2:3, 4:5, 1:1 and 16:9, with portrait/landscape where it makes sense.
- Cropping is non-destructive: the original screenshot is kept at full resolution and every crop is made again from it, so you can re-crop any time (Edit Screenshot in the Save Outfit and Edit windows, or right-click a card's picture) without importing again or losing quality. Crops are remembered across restarts.
- Editing a screenshot changes only the picture, never the outfit's look, dyes, mods, priorities or automation.

## 0.1.5.0 — 2026-12-05
- **Job-based outfit automation.** The lightning bolt on an outfit card opens "Outfit Automation": pick the jobs (grouped like the game: tanks, healers, melee, physical and magical ranged, limited jobs, crafters, gatherers, base classes, with their icons and Select all) and the outfit is worn when you switch to one of them. Options: apply on login, wait until combat ends, and respect outfits you wear by hand until your next job change. Rules belong to a character profile or to every character, and can be turned off without deleting them.
- Cards show which jobs wear the outfit ("BLM", "PLD, DRK", "All crafters"); hover for the full list.
- A job belongs to one outfit per profile. Giving it to another outfit asks first ("Black Mage is currently assigned to … Replace with …?").
- The bolt in the Outfits toolbar opens the Automation Rules window: every job assignment with its outfit and profile, filters by profile and role, Edit and Remove, a global on/off and pause, Resume, and what happens on jobs without an outfit (keep what you're wearing, wear a default outfit, or restore your look from before automation).
- Automation uses the same steps as Wear This (and Undo still works). It waits while you're loading, zoning, in a cutscene or (if chosen) in combat, and never changes your real gear or gearsets. Outfits that would need a look first (missing mods and similar) are not applied; you're told why.
- If Glamourer's own automation covers the same jobs, Wardrobe says so. It never changes Glamourer's automation and never fights it.
- Deleting an outfit warns that its automation goes with it.

## 0.1.4.0 — 2026-12-05
- The Outfits tab is now a picture gallery: every outfit is a card with its screenshot, name, and its own Wear This, Edit and Delete buttons. Cards rearrange as you resize the window; card size, Fit/Fill pictures, sorting and a list view are in the toolbar, along with search, category and favourite filters.
- Wear This puts the outfit on with one click. It only stops to ask when something needs you (missing mods, a snapshot that would switch mods off, Glamourer not running…). Undo still reverts it.
- An "Applied" badge shows on the outfit you're wearing, once Wardrobe has checked its mods and look are really in place.
- Glamourer designs moved to "Import Glamourer Designs…".
- Edit shows each mod's saved priority and options, the changed items and "Preview changes…". Renaming an outfit or changing its picture no longer replaces its saved mod settings.

## 0.1.3.0 — 2026-12-05
- New **Save Outfit** window (Outfits → "Save current look…" / "Edit"): picture from a screenshot, name, category, tags, capture mode (Complete Outfit, Appearance Only, Full Collection Snapshot), which parts of the look to keep (gear, customization, dyes, advanced dyes, mods, priorities, options, changed items) and personal notes.
- Outfits now save your complete Glamourer look and each mod's priority. Wearing one puts back exactly the parts you ticked, with the usual preview and Undo.
- The outfit page shows its picture, category, tags, what it restores and the items its mods change.

## 0.1.2.0 — 2026-12-01
- Saved copies ("Save as new mod", "Wear for everyone") now *move* the item: the copy no longer changes the original item (its model, materials, textures and metadata are taken out of every option), so it doesn't conflict with another mod on that item. The rest of the mod is unchanged. Wear for everyone warns when the original mod is still on.

## 0.1.1.0 — 2026-12-01
- Outfits only switch off mods that change the same files as the outfit's mods (shared body/skin files don't count); everything else stays on, and the outfit's mods are raised above what remains.
- Downloads: archives (.zip, and now .7z and .rar) holding mod packages are imported whole: every package inside, each disabled. "Only this" still imports one.
- "Save as new mod" / "Wear for everyone" save the whole mod (all its options) plus a "Wardrobe: <item>" option, instead of only the changed item.
- The lists on Outfits, Items, Gear and Conflicts are resizable (drag the bar) and can be hidden (double-click the bar); widths are remembered.
- "Wear for everyone" in Change item: installs a permanent copy, turns it on with Smart Priority and puts the item on, so other players see it through sync plugins (a temporary change is only visible to you; the tooltip now says so).
- "Change item" can save the change as a new mod (.pmp) to keep or share, and optionally import it into Penumbra (disabled). The package credits the original author; share it only where the author allows.
- Fix: the inspector's buttons wrap to the next line instead of being cut off.
- "Change item" can now apply: the mod shows on the chosen item in your current collection through a temporary mod (the mod and Penumbra's files are untouched), Wardrobe checks what Penumbra loads, re-applies it after Penumbra restarts, and removes it on request. "Change and Wear" also puts the item on with Glamourer and restores your previous look when removed.
- Library navigation redesign: a short sidebar (Library: All, Favourites, Recently Added, Enabled; nine categories with icons and right-aligned counts; Unclassified / Needs Review) with sub-categories as filter buttons above the mods (Clothing → Tops → Shirts …), a clickable breadcrumb, an optional collapsible folder tree (accordion option), pins, "hide empty", and a resizable sidebar. The old "Other" category is split into Weapons & Effects, Minions, Mounts, Audio and Utilities. Counts are unique mods and follow the search. Choices are remembered. Stored categories and your corrections are unchanged.
- Items and Equipment are one tab: "Gear (all items)" is the equipment browser (now also says which mod shows), the other kinds list what your mods change (weapons, mounts, minions, fashion accessories, emotes).
- "Change item…" in the inspector: preview showing a gear mod on another item in the same slot — every file, the metadata, which races get the mod's model, other items on that model, mods and reservations already on it. Preview only; nothing is changed.
- Equipment tab: every gear item with the mods that change its model, items that share the model, status (available, has mods, in use, conflict, reserved), "free items in this slot", and reservations.
- Conflicts tab: every pair of enabled mods that change the same files, who wins, undecided ties, mods that change nothing, protected mods losing files, with a suggestion and one-click "Make … win" / "Disable…" / "Ask Penumbra who shows".
- Outfits tab lists your Glamourer designs: see the mods each design links, apply a design as an outfit (preview, undo, Smart Priority), or save it as an outfit.
- "Save current look" preselects only the mods that change the items you are wearing (from Glamourer).
- Fix: clicking "Wear this" broke the window's layout state (ImGui disabled-stack mismatch) and did nothing; it now always reports what happened and keeps your dyes.
- Outfits are back (mods with options + an optional Glamourer design, preview, undo), now with Smart Priority so the outfit's mods win.
- Character profiles: one per character, with its body framework and expected Penumbra collection; outfits can belong to a profile; mods made for another body are flagged.
- "Wear this" in the inspector: turns the mod on with Smart Priority and puts the item it replaces on your character with Glamourer (undo wear).
- Smart Priority: turning a mod on makes it win the files it shares with other enabled mods, using the smallest priority that works. Protected and priority-locked mods, a confirmation for side effects, history, undo and an optional order-preserving priority clean-up (Priority tab).
- Initial solution and architecture (Milestone 0).
- Unified engine abstraction with capability discovery and engine-mode safety controller.
- Penumbra engine over verified IPC (Penumbra.Api 5.19.2).
- Main window: engine status, capability report, mod list with enable/disable.
- Fix: `meta.json` with a non-numeric `FileVersion` no longer throws.
- Fix: Redraw was reported unsupported (IPC probe ignored action-type gates).
- SQLite library index with migrations, backups and full-text search.
- Automatic, debounced library updates when mods change in Penumbra.
- Diagnostics tab: scan status, rescan, database health.
- Fix: renaming a mod (or editing its author/description/tags) in Penumbra now updates Wardrobe. Penumbra sends no event for this, so Wardrobe watches `meta.json` files read-only.
- Resource analysis: every game file a mod (and each of its options) changes is decoded and stored.
- Automatic categories from those resources (hierarchical, multi-category, with confidence and evidence).
- Category sidebar with counts, Categories column with evidence tooltips.
- Diagnostics shows the latest backup on disk, not only one made this session.
- Game data: mods now list the in-game items, mounts, minions, fashion accessories and emotes they change.
- Search finds mods by the game item they change.
- Categories: Mounts, Minions and Fashion accessories from game data; the "Props" guess is gone (those were minion replacements).
- Fix: weapon and monster base IDs were not parsed (regex escape lost).
- Metadata classification: mod names, tags and option names refine clothing styles (skirts, boots, crop tops, …) where the game files support it.
- Derived tags for body frameworks (Bibo+, YAB, Rue, TBSE, Gen3, …) and Au Ra scales, searchable, with evidence.
- Categories column shows the most specific category.
- Manual corrections: right-click (or double-click) a mod to fix its categories and tags. Corrections survive rescans and rule changes; "Reset to automatic" undoes them.
- "Needs review" list in the sidebar: mods with no category or low confidence, until corrected or marked reviewed.
- Body compatibility from files: race and gender tags from gear/body models; body frameworks named in the text are checked against them (e.g. "mentions TBSE but only female models").
- Report tab (read-only): duplicates, file overlaps with priority winners, body compatibility, Penumbra folders vs categories, copy as text.
- Report includes Penumbra's notes, local tags, favourites and recent imports, read from a copy of mod_data.db (LiteDB).
- Report: "Alternatives" groups mods that replace exactly the same files (e.g. colour variants); "Duplicates" now means the same name.
- Imports tab: watches your Downloads (and any folder you add) for mod packages, waits until downloads finish, identifies .pmp/.ttmp2/zip containers by content with zip-slip/bomb limits, hashes them and keeps a history. Shows whether Penumbra's own download watcher is on. Nothing is installed yet.
- Imports: Import button (and a per-package choice inside zips), optional automatic import of new downloads, always disabled; a second copy needs confirmation; in-game notifications.
- All Mods grid view: each mod shows its own picture when it has one, otherwise the game icon of what it changes. Inspector pane with pictures, description, options and changed items. Favourites.
- Items tab: browse every in-game item, mount, minion, accessory and emote your mods change, and see which mod shows.
