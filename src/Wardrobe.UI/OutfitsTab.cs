using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Plugin.Services;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Imports;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Contracts.Profiles;
using Wardrobe.Contracts.Automation;
using Wardrobe.Core.Automation;
using Wardrobe.Core.Outfits;
using Wardrobe.Core.Profiles;
using Wardrobe.Core.Studio;

namespace Wardrobe.UI;

/// <summary>
/// Outfits as a visual lookbook: every saved outfit of the current profile is a card with its screenshot, name, and its own
/// Wear This button and a menu for everything else (edit, automate, picture, variants, delete), in a grid that reflows with the window.
/// The toolbar keeps the everyday controls; View and More hold the rest. Details live in the editor (Save Outfit window),
/// Glamourer designs in the Import Glamourer Designs window. Wear This applies at once unless something needs the user's
/// attention (missing mods, profile/body warnings, a snapshot that switches mods off, Glamourer missing); Undo reverts the last one.
/// </summary>
public sealed partial class OutfitsTab(OutfitService outfits, IGlamourerBridge glamourer, ProfileService profiles, SaveOutfitWindow saveWindow,
    ImportDesignsWindow importWindow, OutfitImages images, ITextureProvider textures, ISettingsStore settings, AutomationService automation,
    AutomateOutfitWindow automateWindow, AutomationWindow automationWindow, IJobCatalog jobCatalog,
    ScreenshotEditorWindow screenshotEditor, ScreenshotTaker screenshots, PenumbraLinks penumbra, StudioService studio, StudioWindow studioWindow,
    OutfitFamilies families, ManageVariantsWindow variantsWindow, OutfitDeleter deleter)
{
    private static readonly Vector4 Bolt = new(1f, 0.85f, 0.35f, 1f);

    public const string SettingsKey = "ui.outfits";
    private const string ProfilePopup = "Character profile###wardrobeProfile";
    private const string ApplyPopup = "Wear outfit###wardrobeApplyOutfit";
    private const string DeletePopup = "Delete outfit###wardrobeDeleteOutfit";
    private const string ViewPopup = "##outfitview";
    private const string MorePopup = "##outfitmore";
    private const string OutfitMenuPopup = "outfitmenu";
    private const float MinCard = 160f;
    private const float MaxCard = 400f;
    private const float ImageRatio = 1f / GalleryLayout.CardAspect; // portrait image box: height = width × 4/3

    private static readonly Vector4 Good = new(0.45f, 0.85f, 0.45f, 1f);
    private static readonly Vector4 Warn = new(1f, 0.75f, 0.3f, 1f);
    private static readonly Vector4 Bad = new(1f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);
    private static readonly Vector4 Star = new(1f, 0.82f, 0.3f, 1f);
    private static readonly Vector4 CardBg = new(0.13f, 0.13f, 0.155f, 1f);
    private static readonly Vector4 ImageBg = new(0.09f, 0.09f, 0.11f, 1f);
    private static readonly Vector4 WearButton = new(0.24f, 0.45f, 0.32f, 1f);
    private static readonly Vector4 WearHover = new(0.29f, 0.55f, 0.38f, 1f);

    /// <summary>Remembered between sessions (settings key <see cref="SettingsKey"/>). Card width in unscaled pixels.</summary>
    private sealed record Prefs(float CardWidth = 240f, bool Fill = false, bool ListView = false, OutfitSort Sort = OutfitSort.Name, bool Expanded = false);

    private Prefs prefs = new();
    private Task? prefsLoad;
    private volatile Prefs? loadedPrefs;
    private readonly FileDialogManager files = new();

    private CharacterProfile? profileDraft;
    private bool profileDelete;
    private string search = string.Empty;
    private string? categoryFilter;
    private bool favouritesOnly;
    private OutfitPlan? pendingPlan;
    private IReadOnlyList<string> pendingAttention = [];
    private HashSet<ModId> keepEnabled = [];
    private long? pendingDelete;
    private long? wearing;
    private string? message;
    private bool messageIsError;
    private bool loaded;
    private bool pillHovered;
    private Action? openEditor; // set by an import task, run on the next frame
    private Task? studioLoad;
    private Task? familiesLoad;
    private long? pendingDeleteFamily; // Delete on a family card: asks whether to delete the shown variant or the whole family
    private float studioReference; // tallest character (fraction of its picture) among the cards shown, for Preserve Relative scaling

    private IReadOnlySet<long> applied = new HashSet<long>();
    private Task<IReadOnlySet<long>>? appliedCheck;
    private DateTime nextAppliedCheck = DateTime.MinValue;

    // Picture paths per (outfit, file): File.Exists runs once per picture, not every frame. Textures themselves come from
    // Dalamud's shared texture cache (loaded off the framework thread, released when no longer drawn).
    private readonly Dictionary<(long, string), string?> picturePaths = [];
    private IReadOnlyList<Outfit>? picturePathsFor;

    /// <summary>Brings this tab to the front (set by the main window).</summary>
    public Action? ShowRequested { get; set; }

    public void Draw()
    {
        saveWindow.Saved ??= _ =>
        {
            Say("Outfit saved", false);
            RecheckApplied();
        };
        saveWindow.PreviewRequested ??= o => _ = Wear(o, preview: true);
        importWindow.Wear ??= o => _ = Wear(o, preview: false);
        importWindow.Imported ??= _ => RecheckApplied();
        if (!loaded)
        {
            loaded = true;
            _ = Refresh();
        }

        LoadPrefs();
        _ = screenshots.Options; // read before the first screenshot needs them
        studioLoad ??= Task.Run(() => studio.LoadAsync());
        familiesLoad ??= Task.Run(() => families.LoadAsync());
        ScreenshotEditorWindow.GalleryFill = prefs.Fill;
        Interlocked.Exchange(ref openEditor, null)?.Invoke();
        DrawToolbar();
        ImGui.Separator();
        RefreshApplied();

        var visible = OutfitFamilies.Group(outfits.VisibleOutfits(), families.Loaded ? families.All : [],
            new GalleryQuery(search, categoryFilter, favouritesOnly, prefs.Sort), !prefs.Expanded, applied);
        studioReference = visible.Select(e => e.Shown.PictureEdit?.Character?.Height ?? 0f).DefaultIfEmpty(0f).Max();
        if (ImGui.BeginChild("##outfitgallery", new Vector2(0, ImGui.GetContentRegionAvail().Y), false))
        {
            if (visible.Count == 0)
                DrawEmpty();
            else if (prefs.ListView)
                DrawList(visible);
            else
                DrawGallery(visible);
        }

        ImGui.EndChild();
        files.Draw();
        DrawApplyPopup();
        DrawDeletePopup();
        DrawAddExistingPopup();
        DrawProfilePopup();
    }

    private async Task Refresh()
    {
        await profiles.ReloadAsync().ConfigureAwait(false);
        await glamourer.RefreshAsync().ConfigureAwait(false);
        await outfits.ReloadAsync().ConfigureAwait(false);
        RecheckApplied();
    }

    // ───────────── Preferences ─────────────

    private void LoadPrefs()
    {
        prefsLoad ??= Task.Run(async () =>
        {
            try
            {
                if (await settings.GetAsync(SettingsKey).ConfigureAwait(false) is { } json && JsonSerializer.Deserialize<Prefs>(json) is { } p)
                    loadedPrefs = p;
            }
            catch (JsonException)
            {
                // Unreadable preferences: keep the defaults.
            }
        });
        if (loadedPrefs is { } l)
        {
            loadedPrefs = null;
            prefs = l with { CardWidth = Math.Clamp(l.CardWidth, MinCard, MaxCard) };
        }
    }

    private void SetPrefs(Prefs p)
    {
        prefs = p;
        var json = JsonSerializer.Serialize(p);
        _ = settings.SetAsync(SettingsKey, json); // in order; saves in the background
    }

    // ───────────── Applied badge ─────────────

    private void RecheckApplied() => nextAppliedCheck = DateTime.MinValue;

    /// <summary>Checks which outfits are really in place: at most every 10 seconds, and right after wearing, undoing or saving.</summary>
    private void RefreshApplied()
    {
        if (appliedCheck is { IsCompleted: true } done)
        {
            if (done.IsCompletedSuccessfully)
                applied = done.Result;
            appliedCheck = null;
        }

        if (appliedCheck is not null || DateTime.UtcNow < nextAppliedCheck || outfits.IsBusy)
            return;
        nextAppliedCheck = DateTime.UtcNow.AddSeconds(10);
        var candidates = outfits.VisibleOutfits();
        appliedCheck = Task.Run(() => outfits.AppliedAsync(candidates));
    }

    // ───────────── Toolbar ─────────────

    private void DrawToolbar()
    {
        var scale = ImGuiHelpers.GlobalScale;
        if (ImGui.Button("Save Current Look…"))
            saveWindow.Open(null);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Saves your Glamourer look and the mods behind it as a new outfit card.");
        Flow(200 * scale);
        ImGui.SetNextItemWidth(200 * scale);
        ImGui.InputTextWithHint("##outfitsearch", "Search outfits, tags, mods, items", ref search, 100);
        Flow(IconWidth(FontAwesomeIcon.Star));
        if (IconToggle(FontAwesomeIcon.Star, favouritesOnly, favouritesOnly ? "Showing favourites only" : "Show favourites only", Star))
            favouritesOnly = !favouritesOnly;
        if (outfits.LastApply is { } undo)
        {
            Flow(ButtonWidth($"Undo \"{undo.OutfitName}\""));
            var busy = outfits.IsBusy; // read once: starting the undo flips it mid-frame
            if (busy)
                ImGui.BeginDisabled();
            if (ImGui.Button($"Undo \"{undo.OutfitName}\""))
                Run(() => Undo());
            if (busy)
                ImGui.EndDisabled();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"Worn {undo.AppliedAt.LocalDateTime:t}. Restores {undo.Before.Count} mods{(undo.GlamourerState is null ? "" : " and your previous Glamourer look")}.");
        }

        DrawActiveFilters();
        DrawAutomationStatus();

        // View and More sit at the right edge, on the same line when they fit.
        var menus = ButtonWidth("View") + ImGui.GetStyle().ItemSpacing.X + ButtonWidth("More");
        Flow(menus);
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0, ImGui.GetContentRegionAvail().X - menus));
        if (ImGui.Button("View"))
            ImGui.OpenPopup(ViewPopup);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Category, sorting, gallery or list, card size and variants.");
        ImGui.SameLine();
        if (ImGui.Button("More"))
            ImGui.OpenPopup(MorePopup);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Job automation, importing designs, Studio, outfit families and character profiles.");
        DrawViewMenu();
        DrawMoreMenu();

        if (profiles.CollectionWarning() is { } w)
            ImGui.TextColored(Warn, w);
        if (message is { } m)
            ImGui.TextColored(messageIsError ? Bad : Good, m);
        if (!glamourer.IsAvailable)
            ImGui.TextColored(Warn, $"Glamourer: {glamourer.Status}");
        if (!outfits.CanApply)
            ImGui.TextColored(Warn, "Penumbra is not available: outfits can be viewed but not worn.");
    }

    /// <summary>Filters set inside the menus that hide outfits stay visible on the toolbar, so outfits never seem to go missing.</summary>
    private void DrawActiveFilters()
    {
        if (categoryFilter is { } category)
        {
            var label = $"Category: {(category.Length == 0 ? "none" : category)}  ×";
            Flow(ButtonWidth(label));
            if (ImGui.Button($"{label}###clearcategory"))
                categoryFilter = null;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Only this category is shown. Click to show every category.");
        }

        var hidden = outfits.Outfits.Count - outfits.VisibleOutfits().Count;
        if (profiles.Active is { } active && hidden > 0)
        {
            var label = $"Profile: {active.Name}";
            Flow(ImGui.CalcTextSize(label).X);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Dim, label);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"{hidden} outfit(s) of other profiles are hidden. Change the profile under More > Character profile.");
        }
    }

    private void DrawViewMenu()
    {
        if (!ImGui.BeginPopup(ViewPopup))
            return;
        var width = 170 * ImGuiHelpers.GlobalScale;
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("Category", categoryFilter is null ? "All categories" : categoryFilter.Length == 0 ? "No category" : categoryFilter))
        {
            if (ImGui.Selectable("All categories", categoryFilter is null))
                categoryFilter = null;
            foreach (var c in outfits.VisibleOutfits().Select(o => o.Category).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
                if (ImGui.Selectable(c, string.Equals(c, categoryFilter, StringComparison.OrdinalIgnoreCase)))
                    categoryFilter = c;
            if (ImGui.Selectable("No category", categoryFilter is { Length: 0 }))
                categoryFilter = string.Empty;
            ImGui.EndCombo();
        }

        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("Sort", SortName(prefs.Sort)))
        {
            foreach (var s in Enum.GetValues<OutfitSort>())
                if (ImGui.Selectable(SortName(s), s == prefs.Sort))
                    SetPrefs(prefs with { Sort = s });
            ImGui.EndCombo();
        }

        ImGui.Separator();
        if (ImGui.RadioButton("Gallery", !prefs.ListView))
            SetPrefs(prefs with { ListView = false });
        ImGui.SameLine();
        if (ImGui.RadioButton("List", prefs.ListView))
            SetPrefs(prefs with { ListView = true });
        if (!prefs.ListView)
        {
            var size = prefs.CardWidth;
            ImGui.SetNextItemWidth(width);
            if (ImGui.SliderFloat("Card size", ref size, MinCard, MaxCard, "%.0f"))
                prefs = prefs with { CardWidth = size };
            if (ImGui.IsItemDeactivatedAfterEdit())
                SetPrefs(prefs);
            var fill = prefs.Fill;
            if (ImGui.Checkbox("Crop pictures to fill the card", ref fill))
                SetPrefs(prefs with { Fill = fill });
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("On: pictures fill the card (edges may be cropped). Off: the whole picture is shown.");
        }

        DrawFamilyToggle();
        ImGui.EndPopup();
    }

    private void DrawMoreMenu()
    {
        if (!ImGui.BeginPopup(MorePopup))
            return;
        if (ImGui.MenuItem(ExperimentalFeatures.MenuLabel(ExperimentalFeature.JobAutomation, "Job automation…"), AutomationState()))
            automationWindow.Open();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(ExperimentalFeatures.WithNote(ExperimentalFeature.JobAutomation, "Which outfit each job puts on."));
        if (ImGui.MenuItem("Import Glamourer Designs…"))
            importWindow.Open();
        if (ImGui.MenuItem(ExperimentalFeatures.MenuLabel(ExperimentalFeature.Studio, "Wardrobe Studio…")))
            studioWindow.Open();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(ExperimentalFeatures.WithNote(ExperimentalFeature.Studio,
                "Wardrobe Studio: consistent framing and backgrounds for outfit cards, presets, and Standardize Portraits."));
        if (ImGui.MenuItem("Outfit families…"))
            variantsWindow.Open(null);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Your outfit families, and suggestions for outfits whose names look like variants of each other.");
        if (outfits.AlwaysWorn is { Items: { Count: > 0 } worn } always && ImGui.BeginMenu("Always worn"))
        {
            foreach (var item in worn)
            {
                if (ImGui.MenuItem($"{item.Name} ({WearPlanner.Label(item.Slot)})", "stop"))
                    Run(always.RemoveAsync(item.Slot), $"{item.Name} no longer goes on with every outfit.");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Goes on with every outfit that puts gear on. Click to stop that; it stays on you until you change it.\nAdd items in a mod's Wear tab: \"Always wear this item\".");
            }

            ImGui.EndMenu();
        }

        ImGui.Separator();
        DrawProfileMenu();
        ImGui.EndPopup();
    }

    private string AutomationState() => !automation.Settings.Enabled ? "off" : automation.Settings.Paused ? "paused"
        : automation.Rules.Any(r => r.Enabled) ? "on" : "not set up";

    /// <summary>On the toolbar only when it matters: automation is paused, held back by an outfit worn by hand, or hit a problem.</summary>
    private void DrawAutomationStatus()
    {
        var s = automation.Settings;
        if (s.Enabled && automation.Rules.Any(r => r.Enabled) && (s.Paused || automation.ManualOutfitId is not null))
        {
            var text = s.Paused ? "Automation paused" : "Manual outfit";
            Flow(ImGui.CalcTextSize(text).X + ImGui.GetStyle().ItemSpacing.X + ButtonWidth("Resume"));
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Warn, text);
            if (!s.Paused && ImGui.IsItemHovered())
                ImGui.SetTooltip("You wore an outfit by hand. Automation leaves it until your next job change.");
            ImGui.SameLine();
            if (ImGui.Button("Resume"))
                Run(ResumeAutomationAsync(), "Automation resumed");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Wear the outfit assigned to your current job now and let automation continue.");
        }

        if (automation.Status is { IsError: true } st && DateTimeOffset.Now - st.At < TimeSpan.FromMinutes(2))
        {
            Flow(ImGui.CalcTextSize("Automation problem").X);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Bad, "Automation problem");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(st.Text);
        }
    }

    private async Task ResumeAutomationAsync()
    {
        if (automation.Settings.Paused)
            await automation.SaveSettingsAsync(automation.Settings with { Paused = false }).ConfigureAwait(false);
        automation.Resume();
    }

    private static string SortName(OutfitSort s) => s switch
    {
        OutfitSort.Newest => "Newest first",
        OutfitSort.RecentlyChanged => "Recently edited",
        OutfitSort.Category => "By category",
        _ => "Name",
    };

    /// <summary>
    /// Puts the next toolbar item beside the last one if it fits, otherwise on a new line, so nothing slides out of a narrow window.
    /// Call it right after an item, where ImGui.SameLine() would go.
    /// </summary>
    private static void Flow(float nextWidth)
    {
        // Without SameLine the cursor already sits at the start of the next line: its X plus the free width is the window's right edge.
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        if (ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X + nextWidth <= right)
            ImGui.SameLine();
    }

    private static float ButtonWidth(string label) => ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2;

    private static float IconWidth(FontAwesomeIcon icon)
    {
        ImGui.PushFont(UiBuilder.IconFont);
        var w = ImGui.CalcTextSize(icon.ToIconString()).X;
        ImGui.PopFont();
        return w + ImGui.GetStyle().FramePadding.X * 2;
    }

    private static bool IconToggle(FontAwesomeIcon icon, bool on, string tooltip, Vector4? onColour)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, on ? onColour ?? new Vector4(1f, 1f, 1f, 1f) : Dim);
        ImGui.PushFont(UiBuilder.IconFont);
        var clicked = ImGui.Button(icon.ToIconString() + "##" + icon);
        ImGui.PopFont();
        ImGui.PopStyleColor();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(tooltip);
        return clicked;
    }

    private void DrawEmpty()
    {
        ImGui.Spacing();
        if (outfits.VisibleOutfits().Count == 0)
        {
            ImGui.TextWrapped("No outfits yet. Dress up, take a screenshot, then use \"Save Current Look…\" to add your first card. "
                              + "You can also bring in looks from Glamourer with More > Import Glamourer Designs.");
        }
        else
            ImGui.TextColored(Dim, "No outfit matches the search or filters.");
    }

    // ───────────── Gallery ─────────────

    private void DrawGallery(IReadOnlyList<GalleryEntry> list)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var style = ImGui.GetStyle();
        var gap = 10f * scale;
        var avail = ImGui.GetContentRegionAvail().X;
        var width = MathF.Min(prefs.CardWidth * scale, MathF.Max(MinCard * scale, avail));
        var columns = GalleryLayout.Columns(avail, width, gap);
        var pad = 6f * scale;
        var imageHeight = MathF.Round(width * ImageRatio);
        var cardHeight = imageHeight + pad + ImGui.GetFrameHeight() + pad + ImGui.GetFrameHeight() + pad;
        var busy = outfits.IsBusy || !outfits.CanApply;

        for (var start = 0; start < list.Count; start += columns)
        {
            var rowStart = ImGui.GetCursorScreenPos();
            var rowSize = new Vector2(avail, cardHeight);
            if (ImGui.IsRectVisible(rowSize))
                for (var c = 0; c < columns && start + c < list.Count; c++)
                    DrawCard(list[start + c], rowStart + new Vector2(c * (width + gap), 0), width, imageHeight, cardHeight, pad, busy);

            // One item per row keeps the layout (and the scroll range) right whether or not the row was drawn.
            ImGui.SetCursorScreenPos(rowStart);
            ImGui.Dummy(rowSize);
            ImGui.Dummy(new Vector2(0, gap - style.ItemSpacing.Y * 2));
        }
    }

    private void DrawCard(GalleryEntry entry, Vector2 pos, float width, float imageHeight, float cardHeight, float pad, bool busy)
    {
        var o = entry.Shown;
        var scale = ImGuiHelpers.GlobalScale;
        var draw = ImGui.GetWindowDrawList();
        var isApplied = applied.Contains(o.Id);
        var rounding = 6f * scale;
        draw.AddRectFilled(pos, pos + new Vector2(width, cardHeight), ImGui.GetColorU32(CardBg), rounding);
        if (isApplied)
            draw.AddRect(pos, pos + new Vector2(width, cardHeight), ImGui.GetColorU32(Good with { W = 0.7f }), rounding, ImDrawFlags.None, 1.5f * scale);

        ImGui.PushID($"outfit{o.Id}");

        // Picture (the largest part of the card).
        var imageMin = pos;
        var imageSize = new Vector2(width, imageHeight);
        draw.AddRectFilled(imageMin, imageMin + imageSize, ImGui.GetColorU32(ImageBg), rounding, ImDrawFlags.RoundCornersTop);
        var tex = Picture(o);
        if (tex is not null && studio.Loaded && studio.Applies(o) && o.PictureEdit?.Character is { } character)
        {
            var (preset, _) = studio.Resolve(o.PictureEdit.Studio?.PresetId, entry.Category, o.ProfileId);
            var bgImage = preset.Background is { Kind: StudioBackgroundKind.Image, ImageFile: { } bgFile } && images.PathOf(bgFile) is { } bgPath
                ? textures.GetFromFile(bgPath).GetWrapOrDefault()
                : null;
            StudioPainter.Draw(draw, tex, character, imageMin, imageSize, preset, o.PictureEdit.Studio, studioReference, rounding, bgImage);
        }
        else if (tex is not null)
            DrawPicture(draw, tex, imageMin, imageSize, prefs.Fill, rounding);
        else
        {
            var text = o.ImageFile is null ? "No screenshot" : "Loading…";
            var ts = ImGui.CalcTextSize(text);
            var buttonSize = new Vector2(MathF.Min(width - pad * 4, 150 * scale), ImGui.GetFrameHeight());
            var middle = imageMin + imageSize / 2;
            draw.AddText(new Vector2(middle.X - ts.X / 2, middle.Y - ts.Y - buttonSize.Y / 2 - pad), ImGui.GetColorU32(Dim), text);
            if (o.ImageFile is null || images.PathOf(o.ImageFile) is null)
            {
                ImGui.SetCursorScreenPos(middle - buttonSize / 2);
                if (ImGui.Button("Add Screenshot", buttonSize))
                    PickPicture(o);
            }
        }

        // Favourite star (top left) and Applied badge (top right).
        ImGui.SetCursorScreenPos(imageMin + new Vector2(pad, pad));
        ImGui.PushFont(UiBuilder.IconFont);
        var starSize = ImGui.CalcTextSize(FontAwesomeIcon.Star.ToIconString());
        draw.AddRectFilled(imageMin + new Vector2(pad * 0.5f), imageMin + new Vector2(pad * 1.5f) + starSize, ImGui.GetColorU32(new Vector4(0, 0, 0, 0.45f)), rounding);
        ImGui.TextColored(entry.Favourite ? Star : new Vector4(1, 1, 1, 0.45f), FontAwesomeIcon.Star.ToIconString());
        ImGui.PopFont();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(entry.Favourite ? "Favourite (click to remove)" : "Add to favourites");
        if (ImGui.IsItemClicked() && !Favourites.IsRepeatClick())
            Run(() => entry.Family is { } fam ? FamilyStars.SetAsync(families, outfits, fam, entry.Variants, !entry.Favourite) : outfits.SetFavouriteAsync(o.Id, !o.Favourite));
        pillHovered = false;
        var badgeTop = pad;
        if (automation.RulesFor(o.Id) is { Count: > 0 } rules)
            badgeTop = DrawAutomationPill(draw, rules, imageMin, width, pad, rounding);
        if (isApplied)
        {
            const string label = "Applied";
            var ls = ImGui.CalcTextSize(label);
            var max = imageMin + new Vector2(width - pad, badgeTop + ls.Y + pad * 0.6f);
            var min = max - new Vector2(ls.X + pad * 2, ls.Y + pad * 0.6f);
            draw.AddRectFilled(min, max, ImGui.GetColorU32(new Vector4(0.12f, 0.35f, 0.2f, 0.9f)), rounding);
            draw.AddText(min + new Vector2(pad, pad * 0.3f), ImGui.GetColorU32(new Vector4(0.75f, 1f, 0.8f, 1f)), label);
        }

        // Name, centred under the picture; a family's card adds its compact variant dropdown: "Autumn Vibes [Outdoor ▼]".
        var nameY = imageMin.Y + imageHeight + pad;
        var textY = nameY + ImGui.GetStyle().FramePadding.Y;
        if (entry.HasVariants)
        {
            // The dropdown is the name: it shows the chosen variant's name and opens the list of variants.
            ImGui.SetCursorScreenPos(new Vector2(pos.X + pad, nameY));
            DrawVariantCombo(entry, width - pad * 2);
        }
        else
        {
            var name = Fit(entry.Name, width - pad * 2);
            ImGui.SetCursorScreenPos(new Vector2(pos.X + (width - ImGui.CalcTextSize(name).X) / 2, textY));
            ImGui.TextUnformatted(name);
            if (name != entry.Name && ImGui.IsItemHovered())
                ImGui.SetTooltip(entry.Name);
        }

        // Actions for the variant shown: Wear This, and a menu with the rest.
        var inner = width - pad * 2;
        ImGui.SetCursorScreenPos(new Vector2(pos.X + pad, nameY + ImGui.GetFrameHeight() + pad));
        var wearingThis = wearing == o.Id;
        if (busy)
            ImGui.BeginDisabled();
        ImGui.PushStyleColor(ImGuiCol.Button, WearButton);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, WearHover);
        if (ImGui.Button(wearingThis ? "Wearing…" : "Wear This", new Vector2(inner - IconWidth(FontAwesomeIcon.EllipsisH) - ImGui.GetStyle().ItemSpacing.X, 0)))
            _ = Wear(o, preview: false);
        ImGui.PopStyleColor(2);
        if (busy)
            ImGui.EndDisabled();
        ImGui.SameLine();
        DrawOutfitMenu(entry);

        // Hover on the picture (not on a button or the star): a short summary; details are in Edit.
        if (!pillHovered && !ImGui.IsAnyItemHovered() && ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(imageMin, imageMin + imageSize))
            ImGui.SetTooltip(Summary(o, isApplied));

        // Right-click on the picture: screenshot actions.
        if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(imageMin, imageMin + imageSize) && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            ImGui.OpenPopup("picturemenu");
        DrawPictureMenu(entry);

        ImGui.PopID();
    }

    /// <summary>The menu button beside Wear This: everything else an outfit can do, for the variant shown.</summary>
    private void DrawOutfitMenu(GalleryEntry entry)
    {
        var o = entry.Shown;
        ImGui.PushFont(UiBuilder.IconFont);
        var clicked = ImGui.Button(FontAwesomeIcon.EllipsisH.ToIconString() + "##outfitmenubutton");
        ImGui.PopFont();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Edit, wear for a job, picture, variants and delete");
        if (clicked)
            ImGui.OpenPopup(OutfitMenuPopup);
        if (!ImGui.BeginPopup(OutfitMenuPopup))
            return;
        if (ImGui.MenuItem("Edit…"))
            saveWindow.Open(o);
        var rules = automation.RulesFor(o.Id);
        if (ImGui.MenuItem(ExperimentalFeatures.MenuLabel(ExperimentalFeature.JobAutomation, "Wear for a job…"), rules.Count == 0 ? "" : AutomationText(rules)))
            automateWindow.Open(o);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(ExperimentalFeatures.WithNote(ExperimentalFeature.JobAutomation, "Puts this outfit on when you switch to the jobs you choose."));
        if (ImGui.BeginMenu("Picture"))
        {
            DrawPictureItems(entry);
            ImGui.EndMenu();
        }

        if (ImGui.BeginMenu("Variants"))
        {
            DrawVariantItems(entry);
            ImGui.EndMenu();
        }

        DrawUpgradeItem(o);
        ImGui.Separator();
        if (ImGui.MenuItem("Delete…"))
            RequestDelete(entry);
        ImGui.EndPopup();
    }

    /// <summary>"⚡ BLM" in the picture's top-right corner; dimmed when every rule is off. Returns where the next badge goes.</summary>
    private float DrawAutomationPill(ImDrawListPtr draw, IReadOnlyList<AutomationRule> rules, Vector2 imageMin, float width, float pad, float rounding)
    {
        var on = rules.Any(r => r.Enabled);
        var jobsText = Jobs.Describe(rules.Where(r => r.Enabled || !on).SelectMany(r => r.JobIds), jobCatalog.Jobs, 2);
        ImGui.PushFont(UiBuilder.IconFont);
        var bolt = FontAwesomeIcon.Bolt.ToIconString();
        var bs = ImGui.CalcTextSize(bolt);
        ImGui.PopFont();
        var text = Fit(jobsText, MathF.Max(20, width * 0.6f));
        var ts = ImGui.CalcTextSize(text);
        var h = MathF.Max(bs.Y, ts.Y) + pad * 0.6f;
        var max = imageMin + new Vector2(width - pad, pad + h);
        var min = max - new Vector2(bs.X + ts.X + pad * 2.5f, h);
        draw.AddRectFilled(min, max, ImGui.GetColorU32(on ? new Vector4(0.35f, 0.28f, 0.05f, 0.9f) : new Vector4(0.15f, 0.15f, 0.15f, 0.85f)), rounding);
        var fg = ImGui.GetColorU32(on ? Bolt : Dim);
        ImGui.PushFont(UiBuilder.IconFont);
        draw.AddText(min + new Vector2(pad, (h - bs.Y) / 2), fg, bolt);
        ImGui.PopFont();
        draw.AddText(min + new Vector2(pad * 1.5f + bs.X, (h - ts.Y) / 2), fg, text);
        if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(min, max))
        {
            pillHovered = true;
            ImGui.SetTooltip(AutomationTooltip(rules));
        }
        return pad + h + pad * 0.5f;
    }

    private string AutomationText(IReadOnlyList<AutomationRule> rules) => Jobs.Describe(rules.SelectMany(r => r.JobIds), jobCatalog.Jobs, 3);

    private string AutomationTooltip(IReadOnlyList<AutomationRule> rules)
        => string.Join("\n", rules.Select(r =>
        {
            var who = r.ProfileId is { } id ? profiles.Profiles.FirstOrDefault(p => p.Id == id)?.Name ?? "(deleted profile)" : "Every character";
            var names = r.JobIds.Select(automation.JobName);
            return $"{(r.Enabled ? "Automation" : "Automation (off)")} for {who}:\n  {string.Join(", ", names)}";
        }));

    /// <summary>Draws a picture in the box keeping its shape: Fit shows all of it (letterboxed), Fill covers the box (centre crop).</summary>
    private static void DrawPicture(ImDrawListPtr draw, IDalamudTextureWrap tex, Vector2 min, Vector2 box, bool fill, float rounding)
    {
        if (fill)
        {
            var (uv0, uv1) = GalleryLayout.Fill(tex.Width, tex.Height, box);
            draw.AddImageRounded(tex.Handle, min, min + box, uv0, uv1, 0xFFFFFFFF, rounding, ImDrawFlags.RoundCornersTop);
            return;
        }

        var (offset, size) = GalleryLayout.Fit(tex.Width, tex.Height, box);
        draw.AddImage(tex.Handle, min + offset, min + offset + size);
    }

    private IDalamudTextureWrap? Picture(Outfit o)
    {
        if (o.ImageFile is not { } file)
            return null;
        var all = outfits.Outfits;
        if (!ReferenceEquals(all, picturePathsFor))
        {
            picturePaths.Clear(); // outfits reloaded: a picture may have been replaced or removed
            picturePathsFor = all;
        }

        if (!picturePaths.TryGetValue((o.Id, file), out var path))
            picturePaths[(o.Id, file)] = path = images.PathOf(file);
        if (path is null)
            return null;
        var tex = textures.GetFromFile(path).GetWrapOrDefault();
        return tex is { Width: > 0, Height: > 0 } ? tex : null;
    }

    private static string Fit(string text, float width)
    {
        if (ImGui.CalcTextSize(text).X <= width)
            return text;
        for (var n = text.Length - 1; n > 0; n--)
        {
            var cut = text[..n].TrimEnd() + "…";
            if (ImGui.CalcTextSize(cut).X <= width)
                return cut;
        }

        return "…";
    }

    private static string Summary(Outfit o, bool isApplied)
    {
        var lines = new List<string> { o.Name };
        if (isApplied)
            lines.Add("Applied: everything it restores is in place now.");
        if (o.Category is { } c)
            lines.Add(c);
        if (o.Tags is { Count: > 0 } t)
            lines.Add(string.Join("  ", t.Select(x => $"#{x}")));
        lines.Add(o.Snapshot is { } s ? $"{SaveOutfitWindow.ModeName(s.Mode)} · {o.Mods.Count} mods"
            : o.DesignName is { } d ? $"Glamourer design \"{d}\" · {o.Mods.Count} mods" : $"{o.Mods.Count} mods");
        if (IsLegacy(o))
            lines.Add("Legacy outfit: clothing and accessories only (right-click the picture to upgrade).");
        else if (o.Snapshot is { Categories: { } cats })
            lines.Add($"Captures: {string.Join(", ", Wardrobe.Core.Outfits.AppearanceClassifier.Names(cats & AppearanceCategory.Physical))}");
        if (o.Snapshot is { } x && (x.RestoresBodyScale || x.RestoresHeels))
            lines.Add(string.Join(" · ", new[] { x.RestoresBodyScale ? "Customize+ body scaling" : null, x.RestoresHeels ? "Simple Heels offset" : null }.OfType<string>()));
        if (o.Snapshot?.Gaps is { Count: > 0 } gaps)
            lines.Add($"Not captured: {string.Join("; ", gaps)}");
        return string.Join("\n", lines);
    }

    // ───────────── List view (optional) ─────────────

    private void DrawList(IReadOnlyList<GalleryEntry> list)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var thumb = new Vector2(54 * scale, 72 * scale);
        var busy = outfits.IsBusy || !outfits.CanApply;
        var buttons = MathF.Max(ButtonWidth("Wear This"), ButtonWidth("Wearing…")) + ImGui.GetStyle().ItemSpacing.X + IconWidth(FontAwesomeIcon.EllipsisH);
        foreach (var entry in list)
        {
            var o = entry.Shown;
            ImGui.PushID($"outfitrow{o.Id}");
            var start = ImGui.GetCursorScreenPos();
            var draw = ImGui.GetWindowDrawList();
            draw.AddRectFilled(start, start + thumb, ImGui.GetColorU32(ImageBg), 4f * scale);
            if (Picture(o) is { } tex)
                DrawPicture(draw, tex, start, thumb, false, 0);
            ImGui.Dummy(thumb);
            ImGui.SameLine();
            ImGui.BeginGroup();
            if (entry.Favourite)
            {
                ImGui.PushFont(UiBuilder.IconFont);
                ImGui.TextColored(Star, FontAwesomeIcon.Star.ToIconString());
                ImGui.PopFont();
                ImGui.SameLine();
            }

            if (entry.HasVariants)
                DrawVariantCombo(entry, 220 * scale);
            else
                ImGui.TextUnformatted(entry.Name);

            if (applied.Contains(o.Id))
            {
                ImGui.SameLine();
                ImGui.TextColored(Good, "Applied");
            }

            ImGui.TextColored(Dim, string.Join(" · ", new[] { o.Category, o.Tags is { Count: > 0 } t ? string.Join(" ", t.Select(x => $"#{x}")) : null }.OfType<string>()));
            ImGui.EndGroup();

            ImGui.SameLine(MathF.Max(ImGui.GetCursorPosX(), ImGui.GetContentRegionMax().X - buttons));
            if (busy)
                ImGui.BeginDisabled();
            ImGui.PushStyleColor(ImGuiCol.Button, WearButton);
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, WearHover);
            if (ImGui.Button(wearing == o.Id ? "Wearing…" : "Wear This"))
                _ = Wear(o, preview: false);
            ImGui.PopStyleColor(2);
            if (busy)
                ImGui.EndDisabled();
            ImGui.SameLine();
            DrawOutfitMenu(entry);
            if (automation.RulesFor(o.Id) is { Count: > 0 } rules)
            {
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + thumb.X + ImGui.GetStyle().ItemSpacing.X);
                ImGui.TextColored(rules.Any(r => r.Enabled) ? Bolt : Dim, $"Automation: {AutomationText(rules)}{(rules.Any(r => r.Enabled) ? "" : " (off)")}");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(AutomationTooltip(rules));
            }

            ImGui.Separator();
            ImGui.PopID();
        }
    }

    // ───────────── Pictures ─────────────

    private async Task Undo()
    {
        Report(await outfits.UndoAsync().ConfigureAwait(false), "Restored the previous look");
        RecheckApplied();
    }

    private void PickPicture(Outfit o)
    {
        var id = o.Id;
        files.OpenFileDialog("Choose a screenshot for this outfit", "Pictures{.png,.jpg,.jpeg}", (ok, picked) =>
        {
            if (!ok || picked.Count == 0)
                return;
            // Copy it in, then crop it; the card only changes when the editor applies (cancelling removes the copy again).
            Run(() => Import(picked[0]));
        }, 1, SaveOutfitWindow.ScreenshotFolder(), false);

        async Task Import(string path)
        {
                var imported = await images.ImportAsync(path).ConfigureAwait(false);
                Interlocked.Exchange(ref openEditor, () => screenshotEditor.Open(imported, null, o.Name, r => Run(SetPictureAsync(id, r), "Screenshot added"), () =>
                {
                    if (!outfits.PictureInUse(imported))
                        TryDeletePicture(imported);
                }));
        }
    }

    /// <summary>The picture's right-click menu: the same picture and variant actions as in the outfit's menu.</summary>
    private void DrawPictureMenu(GalleryEntry entry)
    {
        if (!ImGui.BeginPopup("picturemenu"))
            return;
        DrawPictureItems(entry);
        DrawUpgradeItem(entry.Shown);
        ImGui.Separator();
        DrawVariantItems(entry);
        ImGui.EndPopup();
    }

    private void DrawPictureItems(GalleryEntry entry)
    {
        var o = entry.Shown;
        var hasPicture = o.OriginalImage is { } f && images.PathOf(f) is not null;
        if (hasPicture && ImGui.MenuItem("Edit Screenshot…"))
            EditPicture(o);
        var masked = o.PictureEdit?.Mask is { Enabled: true };
        if (hasPicture && ImGui.MenuItem(ExperimentalFeatures.MenuLabel(ExperimentalFeature.BackgroundRemoval, masked ? "Background Removal…" : "Remove Background…")))
            EditPicture(o, new BackgroundRequest(true, BackgroundRemover.HintFor(o.PictureEdit)));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(ExperimentalFeatures.WithNote(ExperimentalFeature.BackgroundRemoval,
                "Cuts the character out of the original screenshot on this PC (the original is kept). You can fine-tune the edges before applying."));
        if (masked && ImGui.MenuItem("Studio Framing…"))
            studioWindow.OpenFor(o, entry.Category); // a variant inherits through its family's category, as on the card
        if (ImGui.MenuItem(hasPicture ? "Replace Screenshot…" : "Add Screenshot…"))
            PickPicture(o);
        if (ImGui.MenuItem(hasPicture ? "Retake Screenshot" : "Take Screenshot", false, !screenshots.Capture.IsActive))
            TakePicture(o);
    }

    private void DrawUpgradeItem(Outfit o)
    {
        if (!IsLegacy(o))
            return;
        ImGui.Separator();
        if (ImGui.MenuItem("Upgrade Appearance Snapshot…"))
            saveWindow.OpenUpgrade(o);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Opens the outfit with your current hair, body, face… mods added for review. Nothing is saved until you press Save Outfit.");
    }

    private void TryDeletePicture(string file)
    {
        try
        {
            images.Delete(file);
        }
        catch (IOException)
        {
            // Only an unused copy in Wardrobe's own folder.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Takes an in-game screenshot for the outfit (then crops it, if chosen). Only its picture changes.</summary>
    private void TakePicture(Outfit o)
    {
        var id = o.Id;
        var title = o.Name;
        if (!screenshots.Take((file, player) =>
            {
                void Cleanup()
                {
                    if (!outfits.PictureInUse(file))
                        TryDeletePicture(file);
                }

                if (screenshots.Options.OpenEditor || screenshots.Options.Background != BackgroundMode.Original)
                    screenshotEditor.Open(file, null, title, r => Run(SetPictureAsync(id, r), "Screenshot updated"), Cleanup,
                        () => { Cleanup(); TakePicture(o); }, screenshots.BackgroundFor(player));
                else
                    Run(SetPictureAsync(id, new PictureResult(file, null)), "Screenshot updated");
            }, e => Say(e, true)))
            Say("A screenshot is already being taken.", true);
    }

    /// <summary>Re-crops the outfit's picture from its original screenshot.</summary>
    private void EditPicture(Outfit o, BackgroundRequest? background = null)
    {
        if (o.OriginalImage is not { } source || images.PathOf(source) is null)
        {
            Say("This outfit's original screenshot is missing; use Replace Screenshot to pick it again.", true);
            return;
        }

        var id = o.Id;
        screenshotEditor.Open(source, o.PictureEdit, o.Name, r => Run(SetPictureAsync(id, r), "Screenshot updated"), background: background);
    }

    /// <summary>
    /// Gives the outfit the edited picture, then removes the outfit's previous picture files that nothing uses any more. Only the
    /// picture changes: look, mods, priorities and automation stay as they are.
    /// </summary>
    private async Task SetPictureAsync(long id, PictureResult result)
    {
        var before = outfits.Outfits.FirstOrDefault(x => x.Id == id);
        if (before is null)
        {
            // The outfit was deleted while the editor was open.
            foreach (var f in new[] { result.ImageFile, result.Edit?.OriginalFile, result.Edit?.Mask?.MaskFile }.OfType<string>().Where(f => !outfits.PictureInUse(f)))
                TryDeletePicture(f);
            return;
        }

        await outfits.SetImageAsync(id, result.ImageFile, result.Edit).ConfigureAwait(false);
        foreach (var f in before.PictureFiles.Where(f => !outfits.PictureInUse(f)))
            TryDeletePicture(f);
    }

    // ───────────── Wearing ─────────────

    /// <summary>
    /// Plans the outfit and wears it straight away when nothing needs attention; otherwise (or for a preview) shows the changes.
    /// </summary>
    private async Task Wear(Outfit o, bool preview)
    {
        if (outfits.IsBusy)
            return;
        wearing = o.Id;
        var since = DateTimeOffset.Now;
        try
        {
            var plan = await outfits.PlanAsync(o).ConfigureAwait(false);
            var attention = outfits.AttentionFor(plan);
            if (preview || attention.Count > 0)
            {
                keepEnabled = [];
                pendingAttention = attention;
                pendingPlan = plan;
                ShowRequested?.Invoke(); // the question is drawn on this tab; the click may have come from another window
                return;
            }

            var outcome = await outfits.ApplyAsync(plan, new HashSet<ModId>()).ConfigureAwait(false);
            if (outcome.Worn)
                automation.NoteManualWear(o.Id, since);
            Report(outcome, $"Wearing \"{o.Name}\"", plan.Warnings);
        }
        catch (Exception ex)
        {
            Say(ex.Message, true);
        }
        finally
        {
            wearing = null;
            RecheckApplied();
        }
    }

    // ───────────── Character profiles ─────────────

    /// <summary>More > Character profile: choose, create or edit a profile.</summary>
    private void DrawProfileMenu()
    {
        var active = profiles.Active;
        if (!ImGui.BeginMenu($"Character profile: {active?.Name ?? "none"}###profilemenu"))
            return;
        if (ImGui.MenuItem("Automatic (by character)", "", !profiles.IsManual))
            profiles.Choose(null);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(profiles.Character is { } c
                ? $"Logged in as {c.Name}{(c.World is null ? "" : $" @ {c.World}")}. A profile made on this character is picked automatically."
                : "Not logged in.");
        foreach (var p in profiles.Profiles)
            if (ImGui.MenuItem($"{p.Name}##p{p.Id}", "", active?.Id == p.Id && profiles.IsManual))
                profiles.Choose(p.Id);
        ImGui.Separator();
        if (ImGui.MenuItem("New profile…"))
            Run(() => NewDraft());
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("A profile for the character you are logged in as, with its current Penumbra collection and a suggested body framework.");
        if (active is not null)
        {
            if (ImGui.MenuItem("Edit profile…"))
                profileDraft = active;
            ImGui.TextColored(Dim, active.BodyFramework is { } b ? $"Body: {FitResult.Label(b)}" : "No body framework set");
        }

        ImGui.EndMenu();
    }

    private void DrawProfilePopup()
    {
        if (profileDraft is not null && !ImGui.IsPopupOpen(ProfilePopup))
            ImGui.OpenPopup(ProfilePopup);
        if (!ImGui.BeginPopupModal(ProfilePopup, ImGuiWindowFlags.AlwaysAutoResize))
            return;
        if (profileDraft is not { } d)
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        var name = d.Name;
        ImGui.SetNextItemWidth(300);
        if (ImGui.InputText("Name", ref name, 100))
            profileDraft = d = d with { Name = name };
        ImGui.SetNextItemWidth(300);
        if (ImGui.BeginCombo("Body framework", d.BodyFramework is { } bf ? FitResult.Label(bf) : "None"))
        {
            if (ImGui.Selectable("None", d.BodyFramework is null))
                profileDraft = d = d with { BodyFramework = null };
            foreach (var b in ProfileService.BodyFrameworks)
                if (ImGui.Selectable(FitResult.Label(b), d.BodyFramework == b))
                    profileDraft = d = d with { BodyFramework = b };
            ImGui.EndCombo();
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Mods tagged for a different body are flagged in the inspector and when applying outfits.");
        var note = d.Note ?? string.Empty;
        ImGui.SetNextItemWidth(300);
        if (ImGui.InputText("Note", ref note, 300))
            profileDraft = d = d with { Note = note.Length == 0 ? null : note };
        ImGui.TextColored(Dim, $"Character: {d.CharacterName ?? "none"}{(d.World is null ? "" : $" @ {d.World}")}");
        ImGui.TextColored(Dim, $"Expected Penumbra collection: {d.CollectionName ?? "any"}");
        if (ImGui.SmallButton("Use the character and collection I have now"))
            Run(() => UseCurrent(d.Id));
        ImGui.TextColored(Dim, "Wardrobe never assigns collections; set that up in Penumbra. The profile only warns when they differ.");

        ImGui.Separator();
        if (ImGui.Button("Save profile") && d.Name.Trim().Length > 0)
        {
            Run(profiles.SaveAsync(d), "Profile saved");
            profileDraft = null;
            profileDelete = false;
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            profileDraft = null;
            profileDelete = false;
            ImGui.CloseCurrentPopup();
        }

        if (d.Id != 0)
        {
            ImGui.SameLine();
            if (!profileDelete && ImGui.Button("Delete…"))
                profileDelete = true;
            if (profileDelete)
            {
                ImGui.TextColored(Warn, "Delete this profile? Its outfits are kept and become shared by every character.");
                if (ImGui.Button("Delete profile"))
                {
                    Run(DeleteProfile(d.Id), "Profile deleted");
                    profileDraft = null;
                    profileDelete = false;
                    ImGui.CloseCurrentPopup();
                }
            }
        }

        ImGui.EndPopup();
    }


    // ───────────── Popups ─────────────

    /// <summary>Saved before complete appearance capture (clothing and accessory mods only). Glamourer-only and full-collection looks are not.</summary>
    private static bool IsLegacy(Outfit o) => o.Snapshot is null ? o.Mods.Count > 0 : o.Snapshot is { Mode: CaptureMode.CompleteOutfit, IsLegacy: true };

    /// <summary>What wearing does to Customize+ and Simple Heels (or that the outfit leaves them alone).</summary>
    private void DrawExternalLines(Outfit o)
    {
        var ext = outfits.External;
        var s = o.Snapshot;
        if (s?.RestoresBodyScale == true)
            ImGui.TextColored(ext?.BodyAvailable == true ? Dim : Warn, ext?.BodyAvailable == true
                ? s.BodyScale!.State == ExternalCapture.Nothing
                    ? "Customize+: no body scaling was active when saved; a temporary empty profile is applied (your profiles are not changed)."
                    : s.BodyScale.ProfileId is not null && s.BodyScale.Templates.Count > 0
                        ? $"Customize+: ticks the saved templates in \"{s.BodyScale.ProfileName ?? "the saved profile"}\" ({string.Join(", ", s.BodyScale.Templates.Where(t => t.Enabled).Select(t => t.Name))}); Undo puts the old ticks back."
                        : "Customize+: applies the saved body scaling as a temporary profile (Customize+ shows your character as locked until you undo)."
                : "Customize+ is not available: the saved body scaling will be skipped.");
        else if (ext?.AppliedBody is not null)
            ImGui.TextColored(Dim, "Customize+: this outfit has no body scaling saved; the one Wardrobe applied earlier stays.");

        if (s?.RestoresHeels == true)
            ImGui.TextColored(ext?.HeelsAvailable == true ? Dim : Warn, ext?.HeelsAvailable == true
                ? s.Heels!.Offset == 0 && !s.Heels.HasTemporaryOffset
                    ? "Simple Heels: no offset (saved as zero)."
                    : $"Simple Heels: offset {s.Heels.Offset.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)} (your own heel configs are not changed)."
                : "Simple Heels is not available: the saved offset will be skipped.");
        else if (ext?.AppliedHeels is not null)
            ImGui.TextColored(Dim, "Simple Heels: this outfit has no heels saved; the offset Wardrobe applied earlier stays.");
    }

    private void DrawApplyPopup()
    {
        if (pendingPlan is not null && !ImGui.IsPopupOpen(ApplyPopup))
            ImGui.OpenPopup(ApplyPopup);
        if (!ImGui.BeginPopupModal(ApplyPopup, ImGuiWindowFlags.AlwaysAutoResize))
            return;
        if (pendingPlan is not { } plan)
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        var scale = ImGuiHelpers.GlobalScale;
        ImGui.TextUnformatted($"Wear \"{plan.Outfit.Name}\" (collection \"{plan.Collection.Name}\")?");
        foreach (var a in pendingAttention)
            ImGui.TextColored(Warn, a);
        var fixedChanges = plan.Changes.Where(c => !c.Optional).ToList();
        var optional = plan.Changes.Where(c => c.Optional).ToList();
        if (fixedChanges.Count == 0 && optional.Count == 0 && !plan.AppliesDesign && !plan.AppliesLook)
            ImGui.TextColored(Good, "Everything is already as this outfit wants it.");

        if (ImGui.BeginChild("##plan", new Vector2(560 * scale, Math.Min(380 * scale, (60 + (fixedChanges.Count + optional.Count) * 24f) * scale)), true))
        {
            foreach (var c in fixedChanges)
                ImGui.TextColored(c.Kind == ChangeKind.Enable ? Good : Dim, $"{c.Name}: {c.Detail}");
            if (optional.Count > 0)
            {
                ImGui.Separator();
                ImGui.TextColored(Warn, plan.Outfit.Snapshot is { Mode: CaptureMode.FullCollection }
                    ? "Mods that are on now but were off in this snapshot (untick to keep one on):"
                    : "Mods that change the same files as this outfit (untick to keep one on; the outfit's mods are then raised above it):");
                foreach (var c in optional)
                {
                    var off = !keepEnabled.Contains(c.Mod);
                    if (ImGui.Checkbox($"Switch off {c.Name}##k{c.Mod.Directory}", ref off))
                    {
                        if (off) keepEnabled.Remove(c.Mod);
                        else keepEnabled.Add(c.Mod);
                    }
                }
            }
        }

        ImGui.EndChild();
        foreach (var m in plan.Missing)
        {
            ImGui.TextColored(Bad, $"Not installed, skipped: {m.Name}");
            ImGui.SameLine();
            penumbra.Button(m.Mod, m.Name, small: true, id: $"miss{m.Mod.Directory}");
        }

        penumbra.DrawLastProblem();
        DrawExternalLines(plan.Outfit);
        if (plan.AppliesLook)
            ImGui.TextColored(glamourer.IsAvailable ? Dim : Warn, glamourer.IsAvailable
                ? "Glamourer: puts back the saved look. Your current look is saved first, so Undo restores it exactly."
                : "Glamourer is not available: the saved look will be skipped.");
        else if (plan.AppliesDesign)
            ImGui.TextColored(glamourer.IsAvailable ? Dim : Warn, glamourer.IsAvailable
                ? $"Glamourer: applies \"{plan.Outfit.DesignName}\". Your current look is saved first, so Undo restores it exactly."
                : $"Glamourer is not available: the design \"{plan.Outfit.DesignName}\" will be skipped.");
        ImGui.TextColored(Dim, plan.RestoresPriorities
            ? "The saved priorities are put back. Your character is redrawn afterwards."
            : "Smart Priority makes the outfit's mods win where that is straightforward. Your character is redrawn afterwards.");

        ImGui.PushStyleColor(ImGuiCol.Button, WearButton);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, WearHover);
        var wear = ImGui.Button("Wear This");
        ImGui.PopStyleColor(2);
        if (wear)
        {
            var keep = keepEnabled.ToHashSet();
            var name = plan.Outfit.Name;
            var id = plan.Outfit.Id;
            Run(() => WearPlan(plan, keep, id, name));
            pendingPlan = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            pendingPlan = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    private void DrawDeletePopup()
    {
        if (pendingDelete is not null && !ImGui.IsPopupOpen(DeletePopup))
            ImGui.OpenPopup(DeletePopup);
        if (!ImGui.BeginPopupModal(DeletePopup, ImGuiWindowFlags.AlwaysAutoResize))
            return;
        var o = outfits.Outfits.FirstOrDefault(x => x.Id == pendingDelete);
        ImGui.TextUnformatted($"Delete the outfit \"{o?.Name}\"?");
        ImGui.TextColored(Dim, "Only the outfit (and Wardrobe's copy of its picture) is deleted.");
        ImGui.TextColored(Dim, "No mod is uninstalled, no Glamourer design is deleted, and your current appearance does not change.");
        if (o is not null && automation.RulesFor(o.Id) is { Count: > 0 } rules)
            ImGui.TextColored(Warn, $"Its automation ({AutomationText(rules)}) is removed too; those jobs will no longer change your outfit.");
        if (automation.Settings.DefaultOutfitId == o?.Id && o is not null)
            ImGui.TextColored(Warn, "It is the default outfit for jobs without an assignment; that setting goes back to \"Keep what I am wearing\".");
        var family = pendingDeleteFamily is { } fid ? families.Find(fid) : null;
        // Only the variants this card shows (the current character's): a family can hold another profile's outfits, which stay.
        var visible = outfits.VisibleOutfits().Select(x => x.Id).ToHashSet();
        var all = family?.Variants.Where(visible.Contains).ToList() ?? [];
        var elsewhere = family?.Variants.Count(v => !visible.Contains(v) && outfits.Outfits.Any(x => x.Id == v)) ?? 0;
        if (family is not null && all.Count > 1)
        {
            ImGui.Spacing();
            ImGui.TextColored(Dim, $"\"{o?.Name}\" is one of {all.Count} variants of \"{family.Name}\".");
            if (elsewhere > 0)
                ImGui.TextColored(Dim, $"{elsewhere} more variant(s) belong to another character profile; they are not deleted.");
            if (ImGui.Button("Delete This Variant") && o is not null)
                Close(DeleteAsync([o.Id]), "Variant deleted");
            ImGui.SameLine();
            ImGui.PushStyleColor(ImGuiCol.Text, Bad);
            if (ImGui.Button($"Delete the Whole Family ({all.Count} outfits)"))
                Close(DeleteAsync(all), "Outfit family deleted");
            ImGui.PopStyleColor();
            if (all.Any(v => v != o?.Id && automation.RulesFor(v).Count > 0))
                ImGui.TextColored(Warn, "Other variants have automation too; deleting the whole family removes it.");
        }
        else if (ImGui.Button("Delete") && o is not null)
            Close(DeleteAsync([o.Id]), "Outfit deleted");

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            pendingDelete = null;
            pendingDeleteFamily = null;
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();

        void Close(Task task, string done)
        {
            Run(task, done);
            pendingDelete = null;
            pendingDeleteFamily = null;
            ImGui.CloseCurrentPopup();
        }
    }

    private async Task DeleteAsync(IReadOnlyList<long> ids)
    {
        await deleter.DeleteAsync(ids).ConfigureAwait(false);
        RecheckApplied();
    }

    private async Task WearPlan(OutfitPlan plan, HashSet<ModId> keep, long id, string name)
    {
        var since = DateTimeOffset.Now;
        var outcome = await outfits.ApplyAsync(plan, keep).ConfigureAwait(false);
        if (outcome.Worn)
            automation.NoteManualWear(id, since);
        Report(outcome, $"Wearing \"{name}\"");
        RecheckApplied();
    }

    private async Task NewDraft() => profileDraft = await profiles.DraftFromCurrentAsync().ConfigureAwait(false);

    /// <summary>Takes the current character and collection into the profile being edited, if it still is.</summary>
    private async Task UseCurrent(long id)
    {
        var now = await profiles.DraftFromCurrentAsync().ConfigureAwait(false);
        if (profileDraft is { } d && d.Id == id)
            profileDraft = d with
            {
                ContentId = now.ContentId, CharacterName = now.CharacterName, World = now.World,
                CollectionId = now.CollectionId, CollectionName = now.CollectionName,
            };
    }

    private async Task DeleteProfile(long id)
    {
        await profiles.DeleteAsync(id).ConfigureAwait(false);
        await studio.AssignProfileAsync(id, null).ConfigureAwait(false); // a later profile may get the same number
        await outfits.ReloadAsync().ConfigureAwait(false);
    }

    private void Report(ApplyOutcome r, string what, IReadOnlyList<string>? notes = null)
    {
        var note = notes is { Count: > 0 } ? $" Note: {string.Join(" ", notes)}" : string.Empty;
        Say(r.Problems.Count == 0 ? $"{what}: {r.Applied} changes.{note}" : $"{what} with problems: {string.Join("; ", r.Problems)}{note}", r.Problems.Count > 0);
    }

    /// <summary>For work that reports its own result, perhaps before it returns: the old message goes first.</summary>
    private void Run(Func<Task> work)
    {
        message = null;
        Watch(work(), null);
    }

    private void Run(Task task, string success)
    {
        message = null;
        Watch(task, success);
    }

    private void Watch(Task task, string? success)
    {
        task.ContinueWith(t =>
        {
            if (t.IsFaulted)
                Say(t.Exception?.GetBaseException().Message ?? "Failed.", true);
            else if (success is not null)
                Say(success, false);
        }, TaskScheduler.Default);
    }

    private void Say(string text, bool error)
    {
        message = text;
        messageIsError = error;
    }
}
