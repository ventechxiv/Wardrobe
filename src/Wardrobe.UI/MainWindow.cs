using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Imports;
using Wardrobe.Contracts.Library;
using Wardrobe.Core.Classification;
using Wardrobe.Core.Engine;
using Wardrobe.Core.GameData;
using Wardrobe.Core.Library;

namespace Wardrobe.UI;

/// <summary>
/// The main window: Outfits, Mods, Items and Imports, plus the advanced tabs (Conflicts, Priority, Report, Engine, Diagnostics)
/// when they are turned on under the gear. The engine's status shows above the tabs only when something is wrong with it.
/// </summary>
public sealed class MainWindow : Window
{
    private IReadOnlyList<KeyValuePair<string, string>>? storageRows;
    private string? storageProblem;
    private DateTime nextStorage;

    private static readonly Vector4 Good = new(0.45f, 0.85f, 0.45f, 1f);
    private static readonly Vector4 Warn = new(1f, 0.75f, 0.3f, 1f);
    private static readonly Vector4 Bad = new(1f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);

    private readonly IModEngine engine;
    private readonly ModLibraryService library;
    private readonly EngineModeController modes;
    private readonly LibrarySyncService sync;
    private readonly IStorageDiagnostics storage;
    private readonly CategoryIndex categories;
    private readonly GameDataHolder gameData;
    private readonly CorrectionWindow correctionWindow;
    private readonly ModCorrections corrections;
    private readonly LibraryReportService report;
    private readonly ImportsTab imports;
    private readonly ModGridView grid;
    private readonly ModInspector inspector;
    private readonly ModOptionsUi modOptions;
    private bool overlapsEnabledOnly = true;
    private bool gridView = true;
    private ModId? selectedMod;
    private readonly ItemsTab items;
    private readonly SmartPriorityUi priority;
    private readonly OutfitsTab outfits;
    private readonly ConflictsTab conflicts;
    private readonly LibraryNavigator navigator;
    private readonly PenumbraLinks penumbra;
    private readonly Wardrobe.Core.Outfits.ExternalAppearanceService externalAppearance;
    private readonly ISettingsStore settings;
    private readonly WhatsNewWindow whatsNew;
    private readonly Wardrobe.Core.NativeLook.HideWeapon hideWeapon;
    private bool focusMods;

    private const string AdvancedTabsKey = "ui.advancedTabs";
    private const string SettingsPopup = "##wardrobeSettings";
    private volatile bool showAdvanced;
    private volatile bool advancedChosen; // changed by hand: a slow first read must not put the old value back
    private Task? advancedLoad;

    private string filter = string.Empty;
    private bool onlyEnabled;
    private string? lastActionError;

    public MainWindow(IModEngine engine, ModLibraryService library, EngineModeController modes, LibrarySyncService sync,
        IStorageDiagnostics storage, CategoryIndex categories, GameDataHolder gameData,
        CorrectionWindow correctionWindow, ModCorrections corrections, LibraryReportService report,
        ImportsTab imports, ModGridView grid, ModInspector inspector, ModOptionsUi modOptions, ItemsTab items, SmartPriorityUi priority, OutfitsTab outfits, ConflictsTab conflicts, EquipmentTab equipment,
        LibraryNavigator navigator, PenumbraLinks penumbra, Wardrobe.Core.Outfits.ExternalAppearanceService externalAppearance,
        ISettingsStore settings, WhatsNewWindow whatsNew, Wardrobe.Core.NativeLook.HideWeapon hideWeapon)
        : base("Wardrobe###WardrobeMain")
    {
        this.engine = engine;
        this.library = library;
        this.modes = modes;
        this.sync = sync;
        this.storage = storage;
        this.categories = categories;
        this.gameData = gameData;
        this.correctionWindow = correctionWindow;
        this.corrections = corrections;
        this.report = report;
        this.imports = imports;
        this.grid = grid;
        this.inspector = inspector;
        this.modOptions = modOptions;
        this.items = items;
        this.priority = priority;
        this.outfits = outfits;
        outfits.ShowRequested = ShowOutfits;
        this.conflicts = conflicts;
        this.navigator = navigator;
        this.penumbra = penumbra;
        this.externalAppearance = externalAppearance;
        this.settings = settings;
        this.whatsNew = whatsNew;
        this.hideWeapon = hideWeapon;
        equipment.ShowMod += ShowInMods;
        items.ShowMod += ShowInMods;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(560, 360), MaximumSize = new Vector2(4000, 4000) };
    }

    private void ShowInMods(ModId mod)
    {
        selectedMod = mod;
        navigator.Select(null);
        filter = string.Empty;
        onlyEnabled = false;
        focusMods = true;
    }

    /// <summary>/outfits: opens the window (or brings it forward) on the Outfits tab.</summary>
    public void ShowOutfits()
    {
        focusOutfits = true;
        IsOpen = true;
        BringToFront();
    }

    private bool focusOutfits;

    public override void OnOpen()
    {
        if (library.Snapshot.LoadedAt == DateTimeOffset.MinValue || library.IsStale)
            _ = library.RefreshAsync();
    }

    public override void Draw()
    {
        LoadAdvanced();
        if (engine.GetHealth().State != EngineHealthState.Ready)
        {
            DrawStatus();
            ImGui.Separator();
        }

        priority.DrawPopups();
        modOptions.DrawPopups();

        if (!ImGui.BeginTabBar("##wardrobeTabs"))
            return;

        var modsFlags = focusMods ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
        focusMods = false;
        var outfitsFlags = focusOutfits ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
        focusOutfits = false;
        Tab("Outfits", outfits.Draw, outfitsFlags);
        Tab("Mods", DrawModList, modsFlags);
        Tab("Items", items.Draw);
        Tab("Imports", imports.Draw);
        if (showAdvanced)
        {
            Tab("Conflicts", conflicts.Draw);
            Tab("Priority", priority.DrawTab);
            Tab("Report", DrawReport);
            Tab("Engine", DrawEngine);
            Tab("Diagnostics", DrawDiagnostics);
        }

        ImGui.PushFont(UiBuilder.IconFont);
        var openSettings = ImGui.TabItemButton(FontAwesomeIcon.Cog.ToIconString() + "###wardrobeGear", ImGuiTabItemFlags.Trailing);
        ImGui.PopFont();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Hide my weapon, advanced tabs and what's new");
        ImGui.EndTabBar();

        // Opened outside the tab bar, so the popup's ID does not depend on it.
        if (openSettings)
            ImGui.OpenPopup(SettingsPopup);
        DrawSettingsPopup();
    }

    private static void Tab(string label, Action draw, ImGuiTabItemFlags flags = ImGuiTabItemFlags.None)
    {
        if (!ImGui.BeginTabItem(label, flags))
            return;
        draw();
        ImGui.EndTabItem();
    }

    private void DrawSettingsPopup()
    {
        if (!ImGui.BeginPopup(SettingsPopup))
            return;
        var hide = hideWeapon.On;
        if (ImGui.Checkbox("Hide my weapon when it's put away", ref hide))
            _ = hideWeapon.SetAsync(hide);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Your weapon or tool shows only while it is drawn, with every job and outfit. Only you see it this way.");
        var on = showAdvanced;
        if (ImGui.Checkbox("Show advanced tabs", ref on))
        {
            advancedChosen = true;
            showAdvanced = on;
            _ = settings.SetAsync(AdvancedTabsKey, on ? "true" : "false"); // in order; saves in the background
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Conflicts, Priority (with its undo history), Report, Engine and Diagnostics.");
        ImGui.Separator();
        if (ImGui.MenuItem("What's new"))
            whatsNew.ShowAll();
        ImGui.EndPopup();
    }

    private void LoadAdvanced()
        => advancedLoad ??= Task.Run(async () =>
        {
            var on = await settings.GetAsync(AdvancedTabsKey).ConfigureAwait(false) == "true";
            if (!advancedChosen)
                showAdvanced = on;
        });

    private void DrawStatus()
    {
        var health = engine.GetHealth();
        var color = health.State switch
        {
            EngineHealthState.Ready => Good,
            EngineHealthState.Degraded => Warn,
            _ => Bad,
        };
        ImGui.TextColored(color, $"{engine.DisplayName}: {health.Summary}");
        ImGui.SameLine();
        ImGui.TextColored(Dim, $"  Mode: {modes.Mode}");
    }

    private void DrawModList()
    {
        var snap = library.Snapshot;

        if (ImGui.Button(library.IsRefreshing ? "Refreshing..." : "Refresh") && !library.IsRefreshing)
            _ = library.RefreshAsync();
        ImGui.SameLine();
        ImGui.SetNextItemWidth(260);
        ImGui.InputTextWithHint("##filter", "Search mods, items, tags", ref filter, 256);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Matches mod names, the in-game items/mounts/minions/emotes a mod changes, its categories (e.g. \"skirt\") and tags (e.g. \"bibo\").");
        ImGui.SameLine();
        ImGui.Checkbox("Enabled only", ref onlyEnabled);
        ImGui.SameLine();
        if (ImGuiComponents.IconButton(10, gridView ? FontAwesomeIcon.List : FontAwesomeIcon.Th))
            gridView = !gridView;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(gridView ? "Show as a list" : "Show as a grid of pictures");
        if (gridView)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(110);
            ImGui.SliderFloat("##tile", ref grid.TileSize, 90f, 240f, "Size %.0f");
        }

        if (library.IsStale && !library.IsRefreshing)
        {
            ImGui.SameLine();
            ImGui.TextColored(Warn, "Changes detected. Refresh to update.");
        }

        ImGui.TextColored(Dim, snap.Collection is null
            ? "Collection: (none)"
            : $"Collection: {snap.Collection.Name}  ·  {snap.Mods.Count} mods  ·  {snap.Mods.Count(m => m.Enabled)} enabled");
        if (snap.Error is not null)
            ImGui.TextColored(Bad, snap.Error);
        if (lastActionError is not null)
            ImGui.TextColored(Bad, lastActionError);
        if (corrections.LastError is { } correctionError)
            ImGui.TextColored(Bad, $"Could not save correction: {correctionError}");

        var canToggle = engine.Capabilities.Supports(EngineCapability.SetModEnabled) && snap.Collection is not null;

        navigator.Update(snap.Mods, IsVisible, $"{filter}{onlyEnabled}");
        navigator.DrawSidebar(ImGui.GetContentRegionAvail().Y);
        ImGui.SameLine();

        var rows = navigator.Order(snap.Mods.Where(r => IsVisible(r) && navigator.Includes(r.Id)).ToList());
        var selectedRow = selectedMod is { } sel ? snap.Mods.FirstOrDefault(m => m.Id == sel) : null;
        var avail = ImGui.GetContentRegionAvail();
        var inspectorWidth = Math.Min(360f * ImGuiHelpers.GlobalScale, avail.X * 0.45f);
        var mainWidth = selectedRow is null ? avail.X : Math.Max(160f * ImGuiHelpers.GlobalScale, avail.X - inspectorWidth - ImGui.GetStyle().ItemSpacing.X);

        ImGui.BeginGroup();
        navigator.DrawFilterBar(mainWidth);
        var listSize = new Vector2(mainWidth, ImGui.GetContentRegionAvail().Y);
        if (gridView)
            grid.Draw(rows, ref selectedMod, canToggle, Toggle, correctionWindow.Open, listSize);
        else
            DrawTable(rows, canToggle, listSize);
        ImGui.EndGroup();

        if (selectedRow is not null)
        {
            ImGui.SameLine();
            if (!inspector.Draw(selectedRow, canToggle, Toggle, new Vector2(inspectorWidth, avail.Y)))
                selectedMod = null;
        }
    }

    /// <summary>Search and "Enabled only"; the navigation entry is applied on top (and counts follow this filter).</summary>
    private bool IsVisible(ModRow row)
    {
        if (onlyEnabled && !row.Enabled)
            return false;
        return filter.Length == 0
               || row.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
               || categories.MatchesText(row.Id, filter);
    }

    private void DrawTable(IReadOnlyList<ModRow> rows, bool canToggle, Vector2 size)
    {
        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerV
                                      | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp;
        if (!ImGui.BeginTable("##mods", 5, flags, size))
            return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("On", ImGuiTableColumnFlags.WidthFixed, 32);
        ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch, 1.4f);
        ImGui.TableSetupColumn("Categories", ImGuiTableColumnFlags.WidthStretch, 1);
        ImGui.TableSetupColumn("Priority", ImGuiTableColumnFlags.WidthFixed, 60);
        ImGui.TableSetupColumn("State", ImGuiTableColumnFlags.WidthFixed, 70);
        ImGui.TableHeadersRow();

        foreach (var row in rows)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var enabled = row.Enabled;
            if (!canToggle)
                ImGui.BeginDisabled();
            if (ImGui.Checkbox($"##en{row.Id.Directory}", ref enabled))
                Toggle(row.Id, enabled);
            if (!canToggle)
                ImGui.EndDisabled();

            ImGui.TableNextColumn();
            if (Favourites.Is(categories, row.Id)) // why it comes first
            {
                ImGui.PushFont(UiBuilder.IconFont);
                ImGui.TextColored(Favourites.Gold, FontAwesomeIcon.Star.ToIconString());
                ImGui.PopFont();
                ImGui.SameLine();
            }

            if (ImGui.Selectable($"{row.Name}##name_{row.Id.Directory}", selectedMod == row.Id))
                selectedMod = row.Id;
            if (ImGui.IsItemHovered() && !ImGui.IsPopupOpen($"##ctx_{row.Id.Directory}"))
                ImGui.SetTooltip($"{row.Id.Directory}\nClick for details. Right-click to open it in {engine.DisplayName} or edit categories and tags.");
            if (ImGui.IsItemClicked(ImGuiMouseButton.Left) && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                correctionWindow.Open(row.Id, row.Name);
            DrawRowMenu(row.Id, row.Name);

            ImGui.TableNextColumn();
            DrawCategoryCell(row.Id);

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.HasSettings ? row.Priority.ToString() : "-");

            ImGui.TableNextColumn();
            if (row.Inherited)
                ImGui.TextColored(Dim, "inherited");
            else if (!row.HasSettings)
                ImGui.TextColored(Dim, "unset");
        }

        ImGui.EndTable();
    }

    private void DrawCategoryCell(ModId mod)
    {
        if (!categories.IsAnalyzed(mod))
        {
            ImGui.TextColored(Dim, "analysing…");
            return;
        }

        var primary = categories.MostSpecificPrimary(mod);
        var text = string.Join(", ", primary.Select(c => categories.NameOf(c.CategoryKey)));
        if (primary.All(c => c.Confidence < 0.5))
            ImGui.TextColored(Warn, text);
        else
            ImGui.TextUnformatted(text);

        if (!ImGui.IsItemHovered())
            return;

        ImGui.BeginTooltip();
        if (categories.ReviewReason(mod) is { } reason)
            ImGui.TextColored(Warn, $"Needs review: {reason}");
        foreach (var c in categories.ClaimsFor(mod))
        {
            var source = c.Stage switch
            {
                EffectiveClassification.UserStage => "set by you",
                _ when c.Stage.StartsWith('B') => "from mod text",
                _ => $"{c.FileCount} files",
            };
            if (c.Stage == EffectiveClassification.UserStage)
            {
                ImGui.TextColored(new Vector4(0.55f, 0.75f, 1f, 1f), $"{categories.NameOf(c.CategoryKey)}  ·  {source}");
                foreach (var e in c.Evidence.Skip(1))
                    ImGui.TextColored(Dim, $"    {e}");
                continue;
            }

            ImGui.TextColored(c.IsPrimary ? Good : Dim,
                $"{categories.NameOf(c.CategoryKey)}  ·  confidence {c.Confidence:0.00}  ·  {source}{(c.IsPrimary ? "" : "  (secondary)")}");
            foreach (var e in c.Evidence)
                ImGui.TextColored(Dim, $"    {e}");
        }

        var tags = categories.TagsFor(mod);
        DrawTagGroup(tags.Where(t => t.Stage == EffectiveClassification.UserStage), "Your tags:", _ => null);
        DrawTagGroup(tags.Where(t => t.Stage == CompatibilityAnalyzer.Stage), "From the files:", t => string.Join("; ", t.Evidence));
        DrawTagGroup(tags.Where(t => t.Stage != EffectiveClassification.UserStage && t.Stage != CompatibilityAnalyzer.Stage),
            "Mentioned by the mod (not verified):", t => $"({t.Confidence:0.00}) {string.Join("; ", t.Evidence)}");

        var affected = categories.AffectedFor(mod);
        if (affected.Count > 0)
        {
            ImGui.Separator();
            ImGui.TextUnformatted($"Changes in game ({affected.Count}):");
            const int shown = 12;
            foreach (var group in affected.GroupBy(i => i.Kind))
            {
                var names = group.Select(i => i.Name).Distinct().ToList();
                var list = string.Join(", ", names.Take(shown)) + (names.Count > shown ? $" … +{names.Count - shown} more" : "");
                ImGui.TextColored(Dim, $"    {KindLabel(group.Key)}: {list}");
            }
        }

        ImGui.EndTooltip();
    }

    private static void DrawTagGroup(IEnumerable<DerivedTag> tags, string title, Func<DerivedTag, string?> detail)
    {
        var list = tags.ToList();
        if (list.Count == 0)
            return;
        ImGui.Separator();
        ImGui.TextUnformatted(title);
        foreach (var t in list)
        {
            var color = t.Tag == CompatibilityAnalyzer.MismatchTag ? Warn : Dim;
            ImGui.TextColored(color, detail(t) is { } d ? $"    {t.Tag} — {d}" : $"    {t.Tag}");
        }
    }

    private void DrawReport()
    {
        if (ImGui.Button(report.IsBuilding ? "Building..." : report.Current is null ? "Build report" : "Rebuild report") && !report.IsBuilding)
            _ = Task.Run(() => report.BuildAsync());
        ImGui.SameLine();
        ImGui.TextColored(Dim, "Read-only: the report never changes mods, Penumbra or files.");
        if (report.Error is { } err)
            ImGui.TextColored(Bad, err);
        if (report.Current is not { } r)
            return;

        if (ImGui.SmallButton("Copy as text"))
            ImGui.SetClipboardText(LibraryReportText.Format(r));
        ImGui.SameLine();
        ImGui.TextColored(Dim, $"Built {r.BuiltAt.LocalDateTime:g}");

        if (!ImGui.BeginChild("##report", new Vector2(0, ImGui.GetContentRegionAvail().Y)))
        {
            ImGui.EndChild();
            return;
        }

        var o = r.Overview;
        if (ImGui.CollapsingHeader("Overview", ImGuiTreeNodeFlags.DefaultOpen))
        {
            ImGui.TextUnformatted($"{o.Mods} mods · {o.Analysed} analysed · {o.NeedsReview} need review · {o.Corrected} corrected by you · {o.WithoutMetadata} without metadata");
            ImGui.TextWrapped(string.Join("  ·  ", o.TopCategories.Select(c => $"{c.Name} {c.Count}")));
        }

        if (ImGui.CollapsingHeader($"Possible duplicates ({r.Duplicates.Count})"))
        {
            ImGui.TextColored(Dim, "Mods with the same name: usually copies or re-imports. Wardrobe never deletes anything; remove extras in Penumbra if you want.");
            if (BeginReportTable("##dups", 3))
            {
                Headers("Mod", "Other mod", "Why");
                foreach (var d in r.Duplicates)
                    Row(d.NameA, d.NameB, d.Reason);
                ImGui.EndTable();
            }
        }

        var alternatives = r.Alternatives ?? [];
        if (ImGui.CollapsingHeader($"Alternatives ({alternatives.Count} groups)###alternatives"))
        {
            ImGui.TextWrapped("Mods that replace exactly the same game files, like colour variants of one effect. Only one per group can show; with several enabled, priority decides.");
            if (BeginReportTable("##alternatives", 3))
            {
                Headers("Mods", "Files", "Enabled");
                foreach (var a in alternatives)
                    Row(string.Join("\n", a.Mods.Select(m => m.Enabled ? $"{m.Name}  (on, priority {m.Priority})" : m.Name)), a.SharedFiles.ToString(), $"{a.Enabled} of {a.Mods.Count}");
                ImGui.EndTable();
            }
        }

        var overlaps = overlapsEnabledOnly ? r.Overlaps.Where(x => x.BothEnabled).ToList() : r.Overlaps;
        if (ImGui.CollapsingHeader($"File overlaps ({r.Overlaps.Count(x => x.BothEnabled)} enabled together, {r.Overlaps.Count} in total)###overlaps"))
        {
            ImGui.TextWrapped("Mods that can replace the same game files. When both are enabled, the higher priority wins. Counts include every option, so the options you picked may not actually collide.");
            ImGui.Checkbox("Only mods enabled together", ref overlapsEnabledOnly);
            if (BeginReportTable("##overlaps", 4))
            {
                Headers("Mod", "Other mod", "Shared files", "Result");
                foreach (var x in overlaps.Take(300))
                {
                    var result = !x.BothEnabled ? "not both enabled"
                        : x.Winner is { } w ? $"{w} wins ({Math.Max(x.A!.Priority, x.B!.Priority)} > {Math.Min(x.A.Priority, x.B.Priority)})"
                        : $"same priority ({x.A!.Priority}): Penumbra decides";
                    Row(x.NameA, x.NameB, $"{x.Overlap.Shared} of {x.Overlap.FilesA} / {x.Overlap.FilesB}", result);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip($"e.g. {x.Overlap.Example}");
                }

                ImGui.EndTable();
                if (overlaps.Count > 300)
                    ImGui.TextColored(Dim, $"… {overlaps.Count - 300} more (largest overlaps first)");
            }
        }

        var c = r.Compatibility;
        if (ImGui.CollapsingHeader($"Body compatibility ({c.Mismatches.Count} to check)###compat"))
        {
            ImGui.TextWrapped($"From the gear and body model files: {c.FemaleOnly} mods for female models only, {c.MaleOnly} male only, {c.Both} both, {c.NoRaceFiles} without gear/body models (animations, VFX, …). {c.WithOwnLalafell} include Lalafell files, {c.WithOwnHrothgar} Hrothgar files.");
            ImGui.TextColored(Dim, "Files show which gender a mod is made for, not which body framework. These mods name a body for the other gender:");
            if (BeginReportTable("##compat", 2))
            {
                Headers("Mod", "Why");
                foreach (var m in c.Mismatches)
                    Row(m.Name, string.Join("; ", m.Evidence));
                ImGui.EndTable();
            }
        }

        if (ImGui.CollapsingHeader(r.FoldersUnavailable is null ? $"Penumbra folders ({r.Folders.Count})###folders" : "Penumbra folders (unavailable)###folders"))
        {
            if (r.FoldersUnavailable is { } why)
                ImGui.TextColored(Warn, why);
            ImGui.TextColored(Dim, "How your Penumbra folders line up with Wardrobe's categories.");
            if (BeginReportTable("##folders", 3))
            {
                Headers("Folder", "Mods", "Wardrobe categories");
                foreach (var f in r.Folders)
                    Row(f.Folder, f.Mods.ToString(), string.Join(", ", f.TopCategories.Select(t => $"{t.Name} {t.Count}")));
                ImGui.EndTable();
            }
        }

        if (ImGui.CollapsingHeader("Penumbra notes, local tags and favourites###local"))
        {
            if (r.PenumbraLocal is not { } l)
            {
                ImGui.TextColored(Warn, r.PenumbraLocalUnavailable ?? "Unavailable.");
            }
            else
            {
                ImGui.TextWrapped($"Read from a copy of Penumbra's mod_data.db. {l.ForInstalledMods} installed mods have an entry ({l.Entries - l.ForInstalledMods} more belong to mods no longer installed): {l.Favorites} favourites, {l.WithNotes} with notes, {l.WithTags} with local tags.");
                if (l.Rows.Count > 0 && BeginReportTable("##local", 4))
                {
                    Headers("Mod", "Favourite", "Local tags", "Note");
                    foreach (var x in l.Rows)
                        Row(x.Name, x.Favorite ? "yes" : "", string.Join(", ", x.Tags), x.Note ?? "");
                    ImGui.EndTable();
                }

                if (l.RecentImports.Count > 0)
                {
                    ImGui.Spacing();
                    ImGui.TextUnformatted("Most recently imported:");
                    foreach (var i in l.RecentImports)
                        ImGui.TextColored(Dim, $"    {i.Imported.LocalDateTime:g}  {i.Name}");
                }
            }
        }

        ImGui.EndChild();
    }

    private static bool BeginReportTable(string id, int columns)
        => ImGui.BeginTable(id, columns, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp);

    private static void Headers(params string[] names)
    {
        foreach (var n in names)
            ImGui.TableSetupColumn(n);
        ImGui.TableHeadersRow();
    }

    private static void Row(params string[] cells)
    {
        ImGui.TableNextRow();
        foreach (var cell in cells)
        {
            ImGui.TableNextColumn();
            ImGui.TextWrapped(cell);
        }
    }

    private void DrawRowMenu(ModId mod, string name)
    {
        if (!ImGui.BeginPopupContextItem($"##ctx_{mod.Directory}"))
            return;

        penumbra.MenuItem(mod, name);
        var analysed = categories.IsAnalyzed(mod);
        if (ImGui.MenuItem("Edit categories & tags…", string.Empty, false, analysed))
            correctionWindow.Open(mod, name);

        var edits = categories.EditsFor(mod);
        if (edits.ReviewedAt is null)
        {
            if (ImGui.MenuItem("Mark as reviewed", string.Empty, false, analysed))
                _ = corrections.SetReviewedAsync(mod, true);
        }
        else if (ImGui.MenuItem("Unmark reviewed"))
        {
            _ = corrections.SetReviewedAsync(mod, false);
        }

        if (ImGui.MenuItem("Reset to automatic", string.Empty, false, !edits.IsEmpty))
            _ = corrections.ResetAsync(mod);

        ImGui.EndPopup();
    }

    private static string KindLabel(Contracts.GameData.GameEntityKind kind) => kind switch
    {
        Contracts.GameData.GameEntityKind.Item => "Items",
        Contracts.GameData.GameEntityKind.Mount => "Mounts",
        Contracts.GameData.GameEntityKind.Minion => "Minions",
        Contracts.GameData.GameEntityKind.FashionAccessory => "Fashion accessories",
        Contracts.GameData.GameEntityKind.Emote => "Emotes",
        _ => kind.ToString(),
    };

    private void Toggle(ModId mod, bool enabled)
    {
        lastActionError = null;
        priority.Toggle(mod, enabled, error => lastActionError = error);
    }

    private void DrawDiagnostics()
    {
        ImGui.TextUnformatted("Library index");
        ImGui.Separator();

        if (ImGui.Button(sync.IsSyncing ? "Scanning..." : "Rescan library") && !sync.IsSyncing)
            _ = Task.Run(() => sync.FullSyncAsync());
        ImGui.SameLine();
        var auto = sync.AutoRefresh;
        if (ImGui.Checkbox("Update automatically when mods change in Penumbra", ref auto))
            sync.AutoRefresh = auto;

        if (sync.LastScan is { } s)
        {
            ImGui.TextUnformatted(
                $"Last {s.Kind.ToString().ToLowerInvariant()} scan {s.FinishedAt.LocalDateTime:g} " +
                $"({(s.FinishedAt - s.StartedAt).TotalSeconds:0.0}s): {s.Discovered} mods, {s.Indexed} indexed, {s.Failed} without metadata, {s.Removed} marked removed, {s.Analyzed} (re)analysed.");
        }
        else
        {
            ImGui.TextColored(Dim, "No scan yet in this session.");
        }

        if (sync.LastError is { } err)
            ImGui.TextColored(Bad, err);

        ImGui.Spacing();
        ImGui.TextUnformatted("Game data");
        ImGui.Separator();
        if (gameData.Current is { } gd)
            ImGui.TextUnformatted(
                $"{gd.Source}, version {gd.Version}, loaded in {gameData.LoadTime.TotalMilliseconds:0} ms: " +
                $"{gd.Counts.Equipment} gear entries, {gd.Counts.Weapons} weapons, {gd.Counts.Creatures} mounts/minions/accessories, {gd.Counts.Emotes} emotes.");
        else
            ImGui.TextColored(gameData.Error is null ? Dim : Bad, gameData.Error ?? "Loading…");

        DrawIntegrations();

        ImGui.Spacing();
        ImGui.TextUnformatted("Storage");
        ImGui.Separator();
        // Looks at the disk for the latest backup, so not every frame.
        if (storageRows is null || DateTime.UtcNow > nextStorage)
        {
            storageRows = storage.GetDiagnostics(out storageProblem);
            nextStorage = DateTime.UtcNow.AddSeconds(5);
        }

        var (rows, storageError) = (storageRows, storageProblem);
        if (storageError is not null)
            ImGui.TextColored(Bad, $"Database unavailable: {storageError}");
        if (rows is null)
        {
            if (storageError is null)
                ImGui.TextColored(Dim, "Initialising...");
            return;
        }

        if (!ImGui.BeginTable("##storage", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp))
            return;
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthFixed, 200);
        ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthStretch, 1);
        foreach (var (key, value) in rows)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(key);
            ImGui.TableNextColumn();
            ImGui.TextWrapped(value);
        }

        ImGui.EndTable();
    }

    /// <summary>Optional appearance plugins: connection, API version, what Wardrobe captures and restores, what it cannot, the last error.</summary>
    private void DrawIntegrations()
    {
        ImGui.Spacing();
        ImGui.TextUnformatted("Appearance integrations");
        ImGui.SameLine();
        if (ImGui.SmallButton("Re-check##integrations"))
            _ = externalAppearance.RefreshAsync();
        ImGui.Separator();
        var infos = new[] { externalAppearance.Body?.Info, externalAppearance.Heels?.Info }.OfType<Wardrobe.Contracts.Outfits.IntegrationInfo>().ToList();
        if (infos.Count == 0)
            ImGui.TextColored(Dim, "No appearance integrations are configured.");
        foreach (var i in infos)
        {
            if (!ImGui.TreeNode($"{i.Name}: {(i.Available ? "connected" : "not available")}###int{i.Name}"))
                continue;
            ImGui.TextColored(i.Available ? Good : Warn, i.Status);
            ImGui.TextUnformatted($"API version: {i.ApiVersion ?? "unknown"}");
            List("Captures", i.Captures);
            List("Restores", i.Restores);
            List("Not supported", i.Unsupported);
            if (i.LastError is { } e)
                ImGui.TextColored(Bad, $"Last error: {e}");
            ImGui.TreePop();
        }

        if (externalAppearance.AppliedFrom is { } from)
            ImGui.TextColored(Dim, $"Active Wardrobe overrides from \"{from}\": "
                                   + string.Join(", ", new[] { externalAppearance.AppliedBody is null ? null : "Customize+ temporary profile",
                                       externalAppearance.AppliedHeels is null ? null : "Simple Heels assignment" }.OfType<string>().DefaultIfEmpty("none")));

        static void List(string label, IReadOnlyList<string> items)
        {
            ImGui.TextUnformatted($"{label}:");
            foreach (var x in items)
                ImGui.BulletText(x);
        }
    }

    private void DrawEngine()
    {
        DrawStatus();
        if (ImGui.Button("Re-check engine"))
            _ = engine.InitializeAsync();

        ImGui.TextWrapped("Capabilities reported by the active engine. Unsupported actions are disabled in the interface.");

        if (!ImGui.BeginTable("##caps", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp))
            return;
        ImGui.TableSetupColumn("Capability", ImGuiTableColumnFlags.WidthFixed, 220);
        ImGui.TableSetupColumn("Status", ImGuiTableColumnFlags.WidthFixed, 90);
        ImGui.TableSetupColumn("Notes", ImGuiTableColumnFlags.WidthStretch, 1);
        ImGui.TableHeadersRow();

        foreach (var (cap, state) in engine.Capabilities.All())
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(cap.ToString());
            ImGui.TableNextColumn();
            ImGui.TextColored(state.Level switch
            {
                CapabilityLevel.Supported => Good,
                CapabilityLevel.Degraded => Warn,
                _ => Bad,
            }, state.Level.ToString());
            ImGui.TableNextColumn();
            ImGui.TextWrapped(state.Reason ?? string.Empty);
        }

        ImGui.EndTable();
    }
}
