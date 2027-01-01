using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Library;
using Wardrobe.Core.Outfits;
using Wardrobe.Core.Profiles;

namespace Wardrobe.UI;

/// <summary>
/// "Save outfit": a picture on the left (imported from a screenshot), name, category, tags and capture mode on the right, then
/// which parts of the look are saved, personal notes, Cancel and Save Outfit. Saving stores the full Glamourer state and the mods'
/// options and priorities; what is put back when the outfit is worn follows the ticked parts. Nothing in the game changes here.
/// </summary>
public sealed partial class SaveOutfitWindow : Window
{
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);
    private static readonly Vector4 Warn = new(1f, 0.75f, 0.3f, 1f);
    private static readonly Vector4 Bad = new(1f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 Good = new(0.45f, 0.85f, 0.45f, 1f);

    private readonly OutfitService outfits;
    private readonly OutfitImages images;
    private readonly ITextureProvider textures;
    private readonly ModLibraryService library;
    private readonly CategoryIndex categories;
    private readonly ProfileService profiles;
    private readonly ScreenshotEditorWindow editor;
    private readonly ScreenshotTaker screenshots;
    private readonly StudioWindow studioWindow;
    private readonly PenumbraLinks penumbra;
    private readonly FileDialogManager files = new();

    private long id;
    private string name = string.Empty;
    private string category = string.Empty;
    private string newCategory = string.Empty;
    private string tags = string.Empty;
    private string notes = string.Empty;
    private CaptureMode mode = CaptureMode.CompleteOutfit;
    private LookParts parts = LookParts.All;
    private long? profileId;
    private HashSet<ModId> mods = [];
    private string modSearch = string.Empty;
    private string? state;
    private string? stateProblem;
    private (CaptureMode Mode, LookParts Parts)? modeBefore; // while a changed capture mode is still being read
    private bool fromWorn;
    private bool capturing;
    private string? image;
    private string? originalImage;
    private PictureEdit? edit;
    private PictureEdit? originalEdit;
    private bool editorOpen;
    private volatile LookChange? lookChanged; // set by the look check after a screenshot

    private sealed record LookChange(string File, LookCapture Current);
    private int session; // one per opened dialog: whatever an earlier one still had running is dropped, never mixed into this outfit
    private int captureRun; // only the newest capture counts
    private Action<long>? savedOnce;
    private readonly List<string> importedThisTime = [];
    private Wardrobe.Core.Imaging.NormalRect? capturedPlayer; // where the player was on screen in the last screenshot (background removal hint)
    private string? error;
    private bool saving;
    private Outfit? editing;
    private bool modsRecaptured;

    /// <summary>Called with the outfit's id after it was saved.</summary>
    public Action<long>? Saved { get; set; }

    /// <summary>Shows what wearing the outfit being edited would change (set by the Outfits tab).</summary>
    public Action<Outfit>? PreviewRequested { get; set; }

    public SaveOutfitWindow(OutfitService outfits, OutfitImages images, ITextureProvider textures, ModLibraryService library, CategoryIndex categories,
        ProfileService profiles, ScreenshotEditorWindow editor, ScreenshotTaker screenshots,
        PenumbraLinks penumbra, StudioWindow studioWindow)
        : base("Save Outfit###WardrobeSaveOutfit")
    {
        this.outfits = outfits;
        this.images = images;
        this.textures = textures;
        this.library = library;
        this.categories = categories;
        this.profiles = profiles;
        this.editor = editor;
        this.screenshots = screenshots;
        this.penumbra = penumbra;
        this.studioWindow = studioWindow;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(700, 520), MaximumSize = new Vector2(3000, 3000) };
        Size = new Vector2(820, 640);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>Opens the dialog for a new outfit from the current look, or to edit <paramref name="existing"/>.</summary>
    /// <param name="saved">Called with the outfit's id if it is saved from this opening of the dialog.</param>
    public void Open(Outfit? existing, Action<long>? saved = null)
    {
        if (editorOpen)
            editor.IsOpen = false;
        session++;
        RunPending(); // results for the earlier dialog only clean up after themselves
        DiscardImports();
        savedOnce = saved;
        capturing = readingBody = readingHeels = checkingExternal = readingLook = false;
        capturedPlayer = null;
        error = null;
        saving = false;
        modSearch = string.Empty;
        editing = existing;
        modsRecaptured = false;
        if (existing is null)
        {
            id = 0;
            name = string.Empty;
            category = string.Empty;
            newCategory = string.Empty;
            tags = string.Empty;
            notes = string.Empty;
            mode = CaptureMode.CompleteOutfit;
            parts = LookParts.All;
            profileId = profiles.Active?.Id;
            image = originalImage = null;
            lookChanged = null;
            edit = originalEdit = null;
            state = null;
            mods = [];
            ResetAppearance(null);
            RecheckExternal(include: true); // before the capture looks for them, so it sees what was missing
            Capture(keepState: false);
            WindowName = "Save Outfit###WardrobeSaveOutfit";
        }
        else
        {
            id = existing.Id;
            name = existing.Name;
            category = existing.Category ?? string.Empty;
            newCategory = string.Empty;
            tags = string.Join(", ", existing.Tags ?? []);
            notes = existing.Note ?? string.Empty;
            mode = existing.Snapshot?.Mode ?? CaptureMode.CompleteOutfit;
            parts = existing.Snapshot?.Parts ?? LookParts.Mods;
            profileId = existing.ProfileId;
            image = originalImage = existing.ImageFile;
            lookChanged = null;
            edit = originalEdit = existing.PictureEdit;
            state = existing.Snapshot?.GlamourerState;
            stateProblem = NoLookYet();
            mods = existing.Mods.Select(m => m.Mod).ToHashSet();
            ResetAppearance(existing);
            RecheckExternal(include: false);
            WindowName = $"Edit Outfit: {existing.Name}###WardrobeSaveOutfit";
        }

        IsOpen = true;
        BringToFront();
    }

    public override void OnClose()
    {
        if (editorOpen)
            editor.IsOpen = false; // its pictures belong to this dialog
        session++;
        RunPending();
        DiscardImports(); // a save that is still running has taken its own pictures along
    }

    /// <summary>
    /// Hands the result of background work to the next frame, if the dialog is still the one that asked for it; otherwise only
    /// <paramref name="dropped"/> runs (to remove files nothing will use).
    /// </summary>
    private void Post(int from, Action apply, Action? dropped = null)
    {
        if (from != session)
            dropped?.Invoke();
        else
            pending.Enqueue(() => (from == session ? apply : dropped)?.Invoke());
    }

    private bool readingLook; // the running capture also replaces the look

    /// <summary>Reads the whole look again (a legacy outfit becomes a complete appearance one: the user asked for the current look).</summary>
    private void Capture(bool keepState)
    {
        capturing = true;
        readingLook = !keepState;
        var kept = keepState ? null : state;
        var (s, run) = (session, ++captureRun);
        var m = mode;
        var cats = capture;
        outfits.CaptureLookAsync(m, cats, false, false).ContinueWith(t => Post(s, () =>
        {
            if (run != captureRun)
                return; // a newer capture is running (the mode changed meanwhile)
            capturing = readingLook = false;
            if (!t.IsCompletedSuccessfully)
            {
                KeepOld(t.Exception?.GetBaseException().Message ?? "Reading your current look failed.");
                return;
            }

            var c = t.Result;
            if (!c.CanReplace(kept))
            {
                KeepOld(c.GlamourerProblem);
                return;
            }

            if (c.ModsProblem is { } unread && mods.Count > 0)
            {
                KeepOld($"your mods could not be read: {unread}");
                return;
            }

            modsRecaptured = true;
            legacy = false;
            if (!keepState)
            {
                state = c.GlamourerState;
                stateProblem = c.GlamourerProblem;
                if (id != 0 && kept is null && state is not null)
                {
                    parts |= LookParts.Glamourer; // the outfit had no look, so these boxes could not be ticked before
                    if (UsesAppearance && (capture & AppearanceCategory.AdvancedDyes) == 0)
                        parts &= ~LookParts.AdvancedDyes; // the mod settings stay as the user ticked them
                }
            }
            else
            {
                stateProblem = NoLookYet(); // an earlier failure is over
            }

            modeBefore = null;
            ApplyCapture(c);
            if (c.ModsProblem is { } noMods)
                stateProblem = $"Your mods could not be read: {noMods}";
            if (kept is not null)
                CaptureExternal();
        }), TaskScheduler.Default);
        if (keepState && id != 0)
        {
            // Another capture mode for a saved outfit: its saved body scaling and heels stay, like its look.
            if (includeBody && bodyScale is null)
                CaptureBody();
            if (includeHeels && heels is null)
                CaptureHeels();
        }
        else if (kept is null)
            CaptureExternal(); // otherwise only once the new look is there, so old and new never mix

        void KeepOld(string? why)
        {
            stateProblem = kept is null ? why : $"Your current look could not be read, so nothing in this outfit changed: {why}";
            if (modeBefore is not { } before)
                return;
            (mode, parts) = before; // the mods are still those of the earlier mode
            modeBefore = null;
            if (id == 0)
                DefaultExternal();
        }
    }

    private string? NoLookYet()
        => state is null ? "This outfit has no saved Glamourer look yet. Use \"Capture my current look\" to add one." : null;

    public override void Draw()
    {
        RunPending();
        _ = screenshots.Options; // read before the first screenshot needs them
        var scale = ImGuiHelpers.GlobalScale;
        var footer = ImGui.GetFrameHeightWithSpacing() * 2 + ImGui.GetStyle().ItemSpacing.Y * 2;
        var bodyHeight = Math.Max(200 * scale, ImGui.GetContentRegionAvail().Y - footer);

        var pictureWidth = 260 * scale;
        if (ImGui.BeginChild("##savepicture", new Vector2(pictureWidth, bodyHeight), false))
            DrawPicture(pictureWidth);
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("##savefields", new Vector2(0, bodyHeight), false))
            DrawFields(scale);
        ImGui.EndChild();

        DrawFooter(scale);
        DrawLookChanged();
        files.Draw();
    }

    private void DrawPicture(float width)
    {
        var box = new Vector2(width - ImGui.GetStyle().ItemSpacing.X, width * 1.25f);
        var start = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(start, start + box, ImGui.GetColorU32(new Vector4(0.12f, 0.12f, 0.14f, 1f)), 6f);
        draw.AddRect(start, start + box, ImGui.GetColorU32(new Vector4(0.3f, 0.3f, 0.34f, 1f)), 6f);

        var tex = images.PathOf(image) is { } path ? textures.GetFromFile(path).GetWrapOrDefault() : null;
        if (tex is not null && tex.Width > 0 && tex.Height > 0)
        {
            // Fit inside the box, keeping the picture's shape.
            var fit = Math.Min(box.X / tex.Width, box.Y / tex.Height);
            var size = new Vector2(tex.Width * fit, tex.Height * fit);
            var offset = (box - size) / 2;
            draw.AddImageRounded(tex.Handle, start + offset, start + offset + size, Vector2.Zero, Vector2.One, 0xFFFFFFFF, 6f);
        }
        else
        {
            var text = image is null ? "No picture yet" : "Loading picture…";
            var ts = ImGui.CalcTextSize(text);
            draw.AddText(start + (box - ts) / 2, ImGui.GetColorU32(Dim), text);
        }

        ImGui.Dummy(box);
        var has = image is not null;
        if (ImGui.Button(has ? "Replace Screenshot" : "Import Screenshot", new Vector2(box.X, 0)))
            files.OpenFileDialog("Choose a picture for this outfit", "Pictures{.png,.jpg,.jpeg}", (ok, picked) =>
            {
                if (ok && picked.Count > 0)
                    Import(picked[0]);
            }, 1, ScreenshotFolder(), false);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Pick a PNG or JPG from your computer. Wardrobe keeps its own copy and opens the crop editor.");

        var busy = screenshots.Capture.IsActive;
        if (busy)
            ImGui.BeginDisabled();
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.24f, 0.45f, 0.32f, 1f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.29f, 0.55f, 0.38f, 1f));
        if (ImGui.Button(busy ? "Taking Screenshot…" : has ? "Retake Screenshot" : "Take Screenshot", new Vector2(box.X, 0)))
            TakeScreenshot();
        ImGui.PopStyleColor(2);
        if (busy)
            ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Takes a picture of the game as it is now (also in GPose), without Wardrobe or other plugin windows. "
                             + "Your unsaved changes here are kept.");

        if (has && ImGui.Button("Edit Screenshot", new Vector2(box.X, 0)))
            EditPicture();
        if (has && ImGui.IsItemHovered())
            ImGui.SetTooltip("Crop, turn or mirror the picture. The original screenshot is kept, so you can change the crop any time.");
        if (has && ImGui.Button(edit?.Mask is { Enabled: true } ? "Background Removal" : "Remove Background", new Vector2(box.X, 0))
            && (edit?.OriginalFile ?? image) is { } original)
            OpenEditor(original, edit, new BackgroundRequest(true, BackgroundRemover.HintFor(edit)));
        if (has && ImGui.IsItemHovered())
            ImGui.SetTooltip(ExperimentalFeatures.WithNote(ExperimentalFeature.BackgroundRemoval,
                "Cuts the character out of the screenshot on this PC, for a transparent picture or a Wardrobe Studio background. "
                + "The original screenshot is kept."));
        if (has && image is { } shown && edit is { Mask.Enabled: true } masked && ImGui.Button("Studio Framing", new Vector2(box.X, 0)))
            studioWindow.OpenFor(shown, masked, name.Trim().Length > 0 ? name.Trim() : "New outfit", category.Length > 0 ? category : null, profileId, c =>
            {
                if (image == shown && edit is { } now)
                    edit = now with { Studio = c };
            });
        if (has && ImGui.Button("Remove Screenshot", new Vector2(box.X, 0)))
            (image, edit) = (null, null);

        ImGui.Spacing();
        if (ImGui.CollapsingHeader("Screenshot settings"))
            screenshots.DrawSettings(box.X);
    }

    /// <summary>
    /// Takes an in-game screenshot for this outfit. The dialog keeps everything typed so far; Wardrobe's windows are hidden while the
    /// picture is taken (if chosen) and come back afterwards. If the look changed since it was captured here, asks which to keep.
    /// </summary>
    private void TakeScreenshot()
    {
        error = null;
        var s = session;
        if (!screenshots.Take((file, player) => Post(s, () => OnCaptured(file, player), () => TryDelete(file)), e => Post(s, () => error = e)))
            error = "A screenshot is already being taken.";
    }

    private void OnCaptured(string file, Wardrobe.Core.Imaging.NormalRect? player)
    {
        capturedPlayer = player;
        importedThisTime.Add(file);
        var saved = state;
        var compared = parts & (LookParts.Equipment | LookParts.Dyes | LookParts.Customization);
        if (saved is null || compared == LookParts.None)
        {
            AfterCapture(file);
            return;
        }

        var s = session;
        outfits.CaptureLookAsync(mode, capture, false, false).ContinueWith(t =>
        {
            var changed = t.IsCompletedSuccessfully && t.Result.GlamourerState is { } now && !OutfitGallery.SameLook(saved, now, compared)
                          && !OutfitGallery.SameLook(outfits.AlwaysWorn?.Into(saved, compared) ?? saved, now, compared);
            Post(s, () =>
            {
                if (changed)
                    lookChanged = new LookChange(file, t.Result);
                else
                    AfterCapture(file);
            });
        }, TaskScheduler.Default);
    }

    /// <summary>The screenshot is ready: crop it (if chosen) or use it as it is.</summary>
    private void AfterCapture(string file)
    {
        if (screenshots.Options.OpenEditor || screenshots.Options.Background != BackgroundMode.Original)
            OpenEditor(file, null, screenshots.BackgroundFor(capturedPlayer));
        else
            (image, edit) = (file, null);
    }

    /// <summary>"Your look changed" after a screenshot: keep the saved look, take the current one, or drop the screenshot.</summary>
    private void DrawLookChanged()
    {
        if (lookChanged is null)
            return;
        const string popup = "Your look changed###wardrobeLookChanged";
        if (!ImGui.IsPopupOpen(popup))
            ImGui.OpenPopup(popup);
        if (!ImGui.BeginPopupModal(popup, ImGuiWindowFlags.AlwaysAutoResize))
            return;
        var (file, current) = (lookChanged.File, lookChanged.Current);
        ImGui.TextUnformatted("Your gear, dyes or appearance changed since this outfit's look was captured,");
        ImGui.TextUnformatted("so the screenshot may not match what Wear This puts back.");
        ImGui.Spacing();
        if (ImGui.Button("Keep original snapshot"))
        {
            lookChanged = null;
            ImGui.CloseCurrentPopup();
            AfterCapture(file);
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Use the screenshot; the outfit keeps the look captured before.");
        ImGui.SameLine();
        if (ImGui.Button("Update snapshot to current appearance"))
        {
            lookChanged = null;
            ImGui.CloseCurrentPopup();
            if (current.ModsProblem is { } unread && mods.Count > 0)
                error = $"Your mods could not be read, so the outfit keeps the look captured before: {unread}";
            else
            {
                state = current.GlamourerState;
                stateProblem = current.GlamourerProblem;
                ApplyCapture(current);
                CaptureExternal();
                modsRecaptured = true;
                legacy = false;
            }

            AfterCapture(file);
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Save the look (and mods) as they are now, matching the screenshot. Nothing is written until you press Save Outfit.");
        ImGui.SameLine();
        if (ImGui.Button("Cancel screenshot"))
        {
            lookChanged = null;
            ImGui.CloseCurrentPopup();
            importedThisTime.Remove(file);
            TryDelete(file);
        }

        ImGui.EndPopup();
    }

    /// <summary>Copies the screenshot in, then opens the crop editor; the dialog's picture only changes when the editor applies.</summary>
    private void Import(string path)
    {
        var s = session;
        images.ImportAsync(path).ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully)
            {
                Post(s, () => error = t.Exception?.GetBaseException().Message ?? "The picture could not be imported.");
                return;
            }

            var imported = t.Result;
            Post(s, () =>
            {
                importedThisTime.Add(imported);
                error = null;
                OpenEditor(imported, null);
            }, () => TryDelete(imported));
        }, TaskScheduler.Default);
    }

    /// <summary>Re-crops the current picture from its original.</summary>
    private void EditPicture()
    {
        if ((edit?.OriginalFile ?? image) is { } source)
            OpenEditor(source, edit);
    }

    private void OpenEditor(string source, PictureEdit? current, BackgroundRequest? background = null)
    {
        var s = session;
        editor.Open(source, current, name.Trim().Length > 0 ? name.Trim() : "New outfit", r =>
        {
            editorOpen = false;
            if (!IsOpen || s != session)
            {
                // The dialog was closed meanwhile: nothing will use the new picture.
                if (r.ImageFile != source)
                    TryDelete(r.ImageFile);
                if (r.Edit?.Mask?.MaskFile is { } unused && unused != current?.Mask?.MaskFile)
                    TryDelete(unused);
                return;
            }

            if (r.ImageFile != source)
                importedThisTime.Add(r.ImageFile); // made now: removed again unless the outfit is saved with it
            if (r.Edit?.Mask?.MaskFile is { } maskFile && maskFile != current?.Mask?.MaskFile)
                importedThisTime.Add(maskFile);
            image = r.ImageFile;
            edit = r.Edit;
        }, () => editorOpen = false, TakeScreenshot, background);
        editorOpen = true; // after Open: that first cancels an edit which was still open
    }

    /// <summary>The game's screenshot folder (Documents\My Games\FINAL FANTASY XIV - A Realm Reborn\screenshots) when it exists.</summary>
    public static string? ScreenshotFolder()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "FINAL FANTASY XIV - A Realm Reborn", "screenshots");
        return Directory.Exists(path) ? path : null;
    }

    private void DrawFields(float scale)
    {
        var labelWidth = 120 * scale;
        var fieldWidth = Math.Max(160 * scale, ImGui.GetContentRegionAvail().X - labelWidth);

        Label("Outfit name", labelWidth);
        ImGui.SetNextItemWidth(fieldWidth);
        ImGui.InputTextWithHint("##name", "e.g. Winter Sweater Set", ref name, 100);

        Label("Category", labelWidth);
        ImGui.SetNextItemWidth(fieldWidth);
        if (ImGui.BeginCombo("##category", category.Length == 0 ? "None" : category))
        {
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##newcategory", "Type a new category", ref category, 60);
            if (ImGui.Selectable("None", category.Length == 0))
                category = string.Empty;
            foreach (var c in outfits.Categories())
                if (ImGui.Selectable(c, string.Equals(c, category, StringComparison.OrdinalIgnoreCase)))
                    category = c;
            ImGui.EndCombo();
        }

        // A custom category: typed here, it becomes the outfit's category and joins the dropdown once the outfit is saved.
        Label(string.Empty, labelWidth);
        var addWidth = ImGui.CalcTextSize("Add category").X + ImGui.GetStyle().FramePadding.X * 2;
        ImGui.SetNextItemWidth(Math.Max(80 * scale, fieldWidth - addWidth - ImGui.GetStyle().ItemSpacing.X));
        var submit = ImGui.InputTextWithHint("##addcategory", "Add new category", ref newCategory, 60, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        var trimmed = newCategory.Trim();
        if (trimmed.Length == 0)
            ImGui.BeginDisabled();
        if ((ImGui.Button("Add category") || submit) && trimmed.Length > 0)
        {
            category = outfits.Categories().FirstOrDefault(c => string.Equals(c, trimmed, StringComparison.OrdinalIgnoreCase)) ?? trimmed;
            newCategory = string.Empty;
        }
        if (trimmed.Length == 0)
            ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Makes a new category and puts this outfit in it.\nIt appears in the dropdown for other outfits once this one is saved.");

        Label("Tags", labelWidth);
        ImGui.SetNextItemWidth(fieldWidth);
        ImGui.InputTextWithHint("##tags", "Separate with commas: cozy, winter, gpose", ref tags, 300);

        Label("Capture mode", labelWidth);
        ImGui.SetNextItemWidth(fieldWidth);
        if (ImGui.BeginCombo("##mode", ModeName(mode)))
        {
            foreach (var m in Enum.GetValues<CaptureMode>())
            {
                if (ImGui.Selectable(ModeName(m), m == mode) && m != mode)
                {
                    modeBefore ??= (mode, parts);
                    mode = m;
                    parts = m == CaptureMode.AppearanceOnly ? LookParts.Glamourer : LookParts.All;
                    if (UsesAppearance)
                        PartsFollowCapture(AppearanceCategory.AdvancedDyes | AppearanceCategory.ModSettings);
                    if (id == 0)
                        DefaultExternal();
                    Capture(keepState: (id != 0 || state is not null) && !readingLook); // a look being read now is still wanted
                }

                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(ModeHelp(m));
            }

            ImGui.EndCombo();
        }

        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + labelWidth);
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + fieldWidth);
        ImGui.TextColored(Dim, ModeHelp(mode));
        ImGui.PopTextWrapPos();

        if (profiles.Profiles.Count > 0)
        {
            Label("For", labelWidth);
            ImGui.SetNextItemWidth(fieldWidth);
            var owner = profiles.Profiles.FirstOrDefault(p => p.Id == profileId);
            if (ImGui.BeginCombo("##for", owner?.Name ?? "Every character"))
            {
                if (ImGui.Selectable("Every character", profileId is null))
                    profileId = null;
                foreach (var p in profiles.Profiles)
                    if (ImGui.Selectable($"{p.Name}##fp{p.Id}", profileId == p.Id))
                        profileId = p.Id;
                ImGui.EndCombo();
            }
        }

        ImGui.Spacing();
        ImGui.Separator();
        DrawParts();
        ImGui.Separator();
        DrawLegacyBanner();
        if (UsesAppearance)
            DrawAppearance(scale);
        else
            DrawMods(scale);
        DrawExternal();
        DrawSavedDetails();

        ImGui.Spacing();
        ImGui.TextUnformatted("Personal notes");
        ImGui.InputTextMultiline("##notes", ref notes, 2000, new Vector2(-1, 70 * scale));
    }

    private void DrawParts()
    {
        ImGui.TextUnformatted("Include in saved look");
        ImGui.SameLine();
        if (capturing)
            ImGui.TextColored(Dim, "reading your current look…");
        else if (ImGui.SmallButton("Capture my current look"))
            Capture(keepState: false);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Reads your Glamourer look and the mods for this capture mode again, replacing what this dialog holds.");

        var hasState = state is not null;
        var (equipment, dyed, customize, advanced) = hasState ? SafeCount(state!) : default;
        var appearanceOnly = mode == CaptureMode.AppearanceOnly;

        if (ImGui.BeginTable("##parts", 2, ImGuiTableFlags.SizingStretchSame))
        {
            Part(LookParts.Equipment, "Equipment & weapons", hasState, hasState ? $"{equipment} slots" : "needs Glamourer");
            Part(LookParts.Customization, "Character customization", hasState, hasState ? $"{customize} values" : "needs Glamourer");
            Part(LookParts.Dyes, "Normal dyes", hasState, hasState ? $"{dyed} dyed" : "needs Glamourer");
            Part(LookParts.AdvancedDyes, "Advanced dyes", hasState, hasState ? $"{advanced} set" : "needs Glamourer");
            Part(LookParts.EnabledMods, "Enabled mods", !appearanceOnly, $"{mods.Count} mods");
            Part(LookParts.ModPriorities, "Mod priorities", !appearanceOnly && mods.Count > 0, null);
            Part(LookParts.ModOptions, "Mod options", !appearanceOnly && mods.Count > 0, null);
            Part(LookParts.ChangedItems, "Changed items", !appearanceOnly && mods.Count > 0, null);
            ImGui.EndTable();
        }

        if (stateProblem is { } p)
            ImGui.TextColored(Warn, p);
    }

    private void Part(LookParts part, string label, bool available, string? detail)
    {
        ImGui.TableNextColumn();
        if (!available)
            ImGui.BeginDisabled();
        var on = available && (parts & part) != 0;
        if (ImGui.Checkbox($"{label}##{part}", ref on))
            parts = on ? parts | part : parts & ~part;
        if (!available)
            ImGui.EndDisabled();
        if (detail is not null)
        {
            ImGui.SameLine();
            ImGui.TextColored(Dim, detail);
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(PartHelp(part));
    }

    private void DrawMods(float scale)
    {
        if (mode == CaptureMode.AppearanceOnly)
        {
            ImGui.TextColored(Dim, "Appearance only: no mods are saved with this look.");
            return;
        }

        var header = $"Mods in this look ({mods.Count})###lookmods";
        if (!ImGui.CollapsingHeader(header))
        {
            if (mode == CaptureMode.CompleteOutfit && id == 0)
                ImGui.TextColored(Dim, fromWorn
                    ? "Picked: the clothing and accessory mods that change what you are wearing now."
                    : "Picked: every clothing and accessory mod that is on (Glamourer could not tell what you are wearing).");
            return;
        }

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##modsearch", "Find another mod to add", ref modSearch, 100);
        if (ImGui.BeginChild("##lookmodlist", new Vector2(0, 160 * scale), true))
        {
            var search = modSearch;
            var shown = library.Snapshot.Mods
                .Where(r => mods.Contains(r.Id)
                            || (search.Length > 0 && (r.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || categories.MatchesText(r.Id, search))))
                .OrderByDescending(r => mods.Contains(r.Id)).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .Take(300);
            foreach (var r in shown)
            {
                var on = mods.Contains(r.Id);
                if (ImGui.Checkbox($"{r.Name}##lm{r.Id.Directory}", ref on))
                {
                    if (on) mods.Add(r.Id);
                    else mods.Remove(r.Id);
                }

                ImGui.SameLine();
                ImGui.TextColored(Dim, string.Join(", ", categories.MostSpecificPrimary(r.Id).Select(c => categories.NameOf(c.CategoryKey))));
            }
        }

        ImGui.EndChild();
    }

    /// <summary>
    /// What the saved outfit holds now (before any change in this window): each mod's saved options and priority, the changed
    /// items, and a preview of what wearing it would change.
    /// </summary>
    private void DrawSavedDetails()
    {
        if (editing is not { } o)
            return;
        if (!ImGui.CollapsingHeader($"Saved details###saveddetails"))
            return;

        ImGui.TextColored(Dim, $"Saved {o.CreatedAt.LocalDateTime:g}, last changed {o.UpdatedAt.LocalDateTime:g}."
                               + (o.Snapshot?.CollectionName is { } c ? $" Collection \"{c}\"." : "")
                               + (o.DesignName is { } d ? $" Glamourer design \"{d}\"." : ""));
        if (o.Snapshot is { GlamourerState: { } look })
        {
            var (equipment, dyed, customize, advanced) = SafeCount(look);
            ImGui.TextColored(Dim, $"Saved look: {equipment} equipment slots, {dyed} dyed, {customize} customization values, {advanced} advanced dyes.");
        }

        if (o.Mods.Count > 0 && ImGui.BeginTable("##savedmods", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp))
        {
            ImGui.TableSetupColumn("Mod", ImGuiTableColumnFlags.WidthStretch, 2f);
            ImGui.TableSetupColumn("Priority", ImGuiTableColumnFlags.WidthFixed, 60 * ImGuiHelpers.GlobalScale);
            ImGui.TableSetupColumn("Options", ImGuiTableColumnFlags.WidthStretch, 3f);
            ImGui.TableHeadersRow();
            var installed = library.Snapshot.Mods.Select(r => r.Id).ToHashSet();
            foreach (var m in o.Mods)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                if (installed.Contains(m.Mod))
                    ImGui.TextUnformatted(m.Name);
                else
                    ImGui.TextColored(Bad, $"{m.Name} (not installed)");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(m.Priority?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-");
                ImGui.TableNextColumn();
                ImGui.TextWrapped(m.Options.Count == 0 ? "-" : string.Join(" · ", m.Options.Select(kv => $"{kv.Key}: {(kv.Value.Count == 0 ? "none" : string.Join(", ", kv.Value))}")));
            }

            ImGui.EndTable();
        }

        if (o.Snapshot is { ChangedItems.Count: > 0 } s)
        {
            ImGui.TextUnformatted($"Changed items ({s.ChangedItems.Count})");
            ImGui.TextColored(Dim, string.Join(" · ", s.ChangedItems));
        }

        if (PreviewRequested is { } preview && ImGui.Button("Preview changes…"))
            preview(o);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Shows what wearing the saved outfit would change now. Nothing changes until you press Wear This there.");
        if (!modsRecaptured)
            ImGui.TextColored(Dim, "Saving keeps these mods' saved options and priorities; use \"Capture my current look\" to take the current ones.");
    }

    private void DrawFooter(float scale)
    {
        ImGui.Separator();
        if (error is { } e)
            ImGui.TextColored(Bad, e);
        else if (saving)
            ImGui.TextColored(Good, "Saving…");
        else
            ImGui.TextColored(Dim, "Saving changes nothing in game. Wearing the outfit later shows every change first.");

        var reading = capturing || recapturing is not null || readingBody || readingHeels || checkingExternal;
        var canSave = !saving && !reading && name.Trim().Length > 0 && (state is not null || mods.Count > 0);
        var buttonWidth = 120 * scale;
        ImGui.SetCursorPosX(Math.Max(ImGui.GetCursorPosX(), ImGui.GetWindowContentRegionMax().X - buttonWidth * 2 - ImGui.GetStyle().ItemSpacing.X));
        if (ImGui.Button("Cancel", new Vector2(buttonWidth, 0)))
            IsOpen = false;
        ImGui.SameLine();
        if (!canSave)
            ImGui.BeginDisabled();
        if (ImGui.Button("Save Outfit", new Vector2(buttonWidth, 0)))
            Save();
        if (!canSave)
            ImGui.EndDisabled();
        if (!canSave && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(reading ? "Your appearance is still being read." : name.Trim().Length == 0 ? "Give the outfit a name." : "There is nothing to save yet: no Glamourer look and no mods.");
    }

    private void Save()
    {
        saving = true;
        error = null;
        // A picture not touched here stays what the outfit has now (the gallery can change it while this dialog is open).
        if (id != 0 && image == originalImage && outfits.Outfits.FirstOrDefault(o => o.Id == id) is { } current
            && (edit == originalEdit || current.ImageFile != originalImage))
            (image, edit, originalImage, originalEdit) = (current.ImageFile, current.PictureEdit, current.ImageFile, current.PictureEdit);
        var appearanceOnly = mode == CaptureMode.AppearanceOnly;
        var saveParts = (appearanceOnly ? parts & LookParts.Glamourer : parts & ~LookParts.External)
                        | (includeBody && bodyScale is not null ? LookParts.BodyScale : LookParts.None)
                        | (includeHeels && heels is not null ? LookParts.Heels : LookParts.None);
        var complete = UsesAppearance;
        var request = new SaveLookRequest(id, name, category, tags.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries), mode,
            saveParts, appearanceOnly ? [] : mods.ToList(), state,
            notes, image, profileId, RefreshModSettings: id == 0 || modsRecaptured, PictureEdit: image is null ? null : edit,
            Categories: complete ? capture : null,
            Appearance: complete ? appearance.Where(kv => mods.Contains(kv.Key)).ToDictionary() : null,
            BodyScale: includeBody ? bodyScale : null,
            Heels: includeHeels ? heels : null,
            Gaps: gaps.Where(g => (includeBody && !g.Contains("Heels", StringComparison.Ordinal)) || (includeHeels && g.Contains("Heels", StringComparison.Ordinal))).ToList(),
            Refresh: refresh);
        var keep = new HashSet<string>(new[] { image, image is null ? null : edit?.OriginalFile,
            image is null ? null : edit?.Mask?.MaskFile }.OfType<string>());
        var replaced = new[] { originalImage, originalEdit?.OriginalFile, originalEdit?.Mask?.MaskFile }.OfType<string>().Where(f => !keep.Contains(f)).ToList();
        var made = importedThisTime.ToList(); // these belong to this save from here on, also when the dialog is closed meanwhile
        importedThisTime.Clear();
        var (s, once) = (session, savedOnce);
        outfits.SaveLookAsync(request).ContinueWith(t =>
        {
            if (!t.IsCompletedSuccessfully)
            {
                Post(s, () =>
                {
                    saving = false;
                    importedThisTime.AddRange(made);
                    error = t.Exception?.GetBaseException().Message ?? "Saving failed.";
                }, () => DeleteUnused(made));
                return;
            }

            // Pictures imported but not kept, and the outfit's old picture if it was replaced, are no longer used.
            // (A re-cropped picture's original stays while it is in use.)
            DeleteUnused(made.Where(f => !keep.Contains(f)));
            DeleteUnused(replaced);
            Saved?.Invoke(t.Result);
            once?.Invoke(t.Result);
            Post(s, () =>
            {
                saving = false;
                IsOpen = false;
            });
        }, TaskScheduler.Default);
    }

    private void DeleteUnused(IEnumerable<string> pictures)
    {
        foreach (var f in pictures.Where(f => !outfits.PictureInUse(f)))
            TryDelete(f);
    }

    private void DiscardImports()
    {
        foreach (var f in importedThisTime)
            TryDelete(f);
        importedThisTime.Clear();
    }

    private void TryDelete(string file)
    {
        try
        {
            images.Delete(file);
        }
        catch (IOException)
        {
            // In use by the texture cache; it is only an unused copy in Wardrobe's own folder.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static (int, int, int, int) SafeCount(string json)
    {
        try
        {
            return LookFilter.Count(json);
        }
        catch (System.Text.Json.JsonException)
        {
            return default;
        }
    }

    private static void Label(string text, float width)
    {
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(text);
        ImGui.SameLine(width);
    }

    public static string ModeName(CaptureMode m) => m switch
    {
        CaptureMode.AppearanceOnly => "Appearance Only",
        CaptureMode.FullCollection => "Full Collection Snapshot",
        _ => "Complete Outfit",
    };

    private static string ModeHelp(CaptureMode m) => m switch
    {
        CaptureMode.AppearanceOnly => "Only your Glamourer look (gear, dyes, customization). No mods are saved or changed when you wear it.",
        CaptureMode.FullCollection => "Your Glamourer look plus every mod that is on now, with options and priorities. Wearing it offers to switch off mods that were off.",
        _ => "Your Glamourer look plus the clothing and accessory mods that make it, with their options and priorities.",
    };

    private static string PartHelp(LookParts p) => p switch
    {
        LookParts.Equipment => "Gear and weapons in every slot, glasses, and hat/visor/weapon visibility.",
        LookParts.Customization => "Race, face, hair, colours, body and other appearance values.",
        LookParts.Dyes => "The normal dyes on each piece of gear.",
        LookParts.AdvancedDyes => "Glamourer's advanced dyes (custom material colours).",
        LookParts.EnabledMods => "Switch the saved mods on when the outfit is worn.",
        LookParts.ModPriorities => "Put the mods' saved priorities back (instead of letting Smart Priority rank them).",
        LookParts.ModOptions => "Put the mods' saved option choices back.",
        LookParts.ChangedItems => "Remember which game items the mods change, shown on the outfit and searchable.",
        _ => string.Empty,
    };
}
