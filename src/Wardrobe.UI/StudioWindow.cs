using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Imaging;
using Wardrobe.Core.Outfits;
using Wardrobe.Core.Profiles;
using Wardrobe.Core.Studio;

namespace Wardrobe.UI;

/// <summary>
/// Wardrobe Studio: how outfit cards present their pictures. Presets (built-in ones are copied when edited), where they apply
/// (outfit → category → character profile → default), a live preview with a mini gallery, one outfit's own framing, and
/// "Standardize Portraits" (batch background removal). Everything here is presentation: screenshots, mods, looks and automation are never
/// changed — except that Standardize Portraits gives outfits a transparent picture (the original is kept, and the run can be undone).
/// </summary>
public sealed class StudioWindow : Window
{
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);
    private static readonly Vector4 Warn = new(1f, 0.75f, 0.3f, 1f);
    private static readonly Vector4 Bad = new(1f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 Good = new(0.45f, 0.85f, 0.45f, 1f);
    private static readonly Vector4 ImageBg = new(0.09f, 0.09f, 0.11f, 1f);

    private readonly StudioService studio;
    private readonly OutfitService outfits;
    private readonly OutfitFamilies families;
    private readonly ProfileService profiles;
    private readonly OutfitImages images;
    private readonly ITextureProvider textures;
    private readonly BackgroundRemover remover;
    private readonly PortraitBatch batch;
    private readonly FileDialogManager files = new();
    private readonly Dictionary<string, string?> paths = [];

    /// <summary>One outfit's own Studio settings being edited (an unsaved outfit too: the editor passes a callback).</summary>
    private sealed record Target(string ImageFile, PictureEdit Edit, string Name, string? Category, long? ProfileId, Action<StudioChoice?> Apply);

    private Target? target;
    private StudioChoice choice = new();
    private string selectedId = StudioService.DefaultPresetId;
    private StudioPreset? draft;
    private bool dirty;
    private bool showBefore;
    private string renameText = string.Empty;
    private bool renaming;
    private long? sampleId;
    private string? message;
    private bool messageIsError;
    private Task? load;
    private volatile string? pendingSelect;
    private volatile string? pendingRename;
    private volatile string? pendingImage; // a background image just imported, put into the draft on the next frame
    private readonly HashSet<string> backgroundCandidates = []; // background images that may no longer be used (drawing thread only) // a preset saved, duplicated or renamed in the background: selected on the next frame

    // Standardize Portraits
    private int scopeKind; // 0 all, 1 favourites, 2 category, 3 profile
    private string? scopeCategory;
    private long? scopeProfile;
    private HashSet<long> unticked = [];

    public StudioWindow(StudioService studio, OutfitService outfits, OutfitFamilies families, ProfileService profiles, OutfitImages images, ITextureProvider textures,
        BackgroundRemover remover, PortraitBatch batch)
        : base("Wardrobe Studio###WardrobeStudio")
    {
        this.studio = studio;
        this.outfits = outfits;
        this.families = families;
        this.profiles = profiles;
        this.images = images;
        this.textures = textures;
        this.remover = remover;
        this.batch = batch;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(900, 560), MaximumSize = new Vector2(4000, 4000) };
        Size = new Vector2(1180, 820);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>Opens Studio for presets, defaults and Standardize Portraits.</summary>
    public void Open()
    {
        target = null;
        choice = new StudioChoice();
        message = null;
        IsOpen = true;
        BringToFront();
    }

    /// <summary>Opens Studio for one saved outfit (its own framing and preset are saved on Apply).</summary>
    public void OpenFor(Outfit o, string? category = null)
    {
        if (o.ImageFile is not { } image || o.PictureEdit is not { } edit)
        {
            Open();
            Say("This outfit's picture still has its background. Remove the background first (right-click the picture) so Studio can frame it.", true);
            return;
        }

        var id = o.Id;
        OpenFor(image, edit, o.Name, category ?? o.Category, o.ProfileId, c =>
        {
            if (outfits.Outfits.FirstOrDefault(x => x.Id == id) is { ImageFile: { } now, PictureEdit: { } e })
                Run(outfits.SetImageAsync(id, now, e with { Studio = c }), "Studio settings saved for this outfit");
        });
    }

    /// <summary>Opens Studio for a picture being edited in the outfit editor; <paramref name="apply"/> receives the outfit's choice.</summary>
    public void OpenFor(string imageFile, PictureEdit edit, string name, string? category, long? profileId, Action<StudioChoice?> apply)
    {
        target = new Target(imageFile, edit, name, category, profileId, apply);
        choice = edit.Studio ?? new StudioChoice();
        var (preset, _) = studio.Resolve(choice.PresetId, category, profileId);
        Select(preset.Id);
        message = null;
        IsOpen = true;
        BringToFront();
    }

    // Closing the window keeps Standardize Portraits' Undo available (it is kept for good at the next run or when Wardrobe unloads).
    // Unsaved preset changes are discarded on close (and an image only they used is removed).
    public override void OnClose()
    {
        target = null;
        if (studio.Loaded)
            Select(selectedId);
    }

    public override void Draw()
    {
        load ??= Task.Run(() => studio.LoadAsync());
        if (!studio.Loaded)
        {
            ImGui.TextColored(Dim, "Loading Studio presets…");
            return;
        }

        if (Interlocked.Exchange(ref pendingRename, null) is { } renamed && draft?.Id == renamed && studio.Find(renamed) is { } fresh)
            draft = draft with { Name = fresh.Name }; // other unsaved changes stay
        if (Interlocked.Exchange(ref pendingSelect, null) is { } next)
            Select(next);
        TakeImportedImage();
        draft ??= studio.Find(selectedId) ?? studio.Default;
        var scale = ImGuiHelpers.GlobalScale;
        var on = studio.Assignments.Enabled;
        if (ImGui.Checkbox("Use Wardrobe Studio on outfit cards", ref on))
            Run(studio.SetEnabledAsync(on), on ? "Studio is on" : "Studio is off: cards show the pictures as they are");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Turning Studio off shows every picture as it was saved. Nothing about the screenshots changes either way.");
        ExperimentalFeatures.Badge(ExperimentalFeature.Studio);
        if (message is not null)
        {
            ImGui.SameLine();
            ImGui.TextColored(messageIsError ? Bad : Good, message);
        }

        ImGui.Separator();
        var avail = ImGui.GetContentRegionAvail();
        var left = 230 * scale;
        var middle = 330 * scale;
        var bottom = target is null ? 0 : ImGui.GetFrameHeightWithSpacing() * 1.4f;
        var height = avail.Y - bottom;

        if (ImGui.BeginChild("##studiopresets", new Vector2(left, height), true))
            DrawPresets(left);
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("##studiosettings", new Vector2(middle, height), true))
        {
            if (target is not null)
                DrawOutfitChoice();
            DrawPresetEditor();
        }

        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("##studiopreview", new Vector2(0, height), true))
        {
            DrawPreview();
            if (target is null)
            {
                ImGui.Spacing();
                if (ImGui.CollapsingHeader("Standardize Portraits", ImGuiTreeNodeFlags.DefaultOpen))
                {
                    ExperimentalFeatures.Badge(ExperimentalFeature.BackgroundRemoval, sameLine: false);
                    DrawBatch();
                }
            }
        }

        ImGui.EndChild();
        if (target is not null)
            DrawApplyBar();
        files.Draw();
    }

    // ───────────── Presets ─────────────

    private void Select(string id)
    {
        selectedId = id;
        draft = studio.Find(id) ?? studio.Default;
        dirty = false;
        renaming = false;
        CleanBackgrounds(); // an unsaved image of the previous draft is no longer used
    }

    private void DrawPresets(float width)
    {
        ImGui.TextUnformatted("Presets");
        var defaultId = studio.Default.Id;
        foreach (var p in studio.Presets)
        {
            var label = p.Id == defaultId ? $"{p.Name}  (default)" : p.Name;
            if (ImGui.Selectable($"{label}##{p.Id}", p.Id == selectedId))
            {
                if (dirty && p.Id != selectedId)
                    Say($"Unsaved changes to \"{draft?.Name}\" were discarded.", false);
                Select(p.Id);
            }
        }

        ImGui.Spacing();
        var w = width - ImGui.GetStyle().WindowPadding.X * 2;
        var selected = studio.Find(selectedId);
        if (ImGui.Button("Duplicate", new Vector2(w, 0)) && selected is not null)
            Run(SelectAfter(studio.DuplicateAsync(dirty && draft is not null ? draft : selected)), "Preset duplicated");
        var custom = selected is { BuiltIn: false };
        if (!custom)
            ImGui.BeginDisabled();
        if (renaming)
        {
            ImGui.SetNextItemWidth(w);
            if (ImGui.InputText("##rename", ref renameText, 60, ImGuiInputTextFlags.EnterReturnsTrue))
            {
                renaming = false;
                var id = selectedId;
                Run(Rename(id, renameText), "Preset renamed");
            }
        }
        else if (ImGui.Button("Rename", new Vector2(w, 0)) && selected is not null)
        {
            renaming = true;
            renameText = selected.Name;
        }

        if (ImGui.Button("Delete", new Vector2(w, 0)) && selected is not null)
        {
            if (selected.Background.ImageFile is { } deletedImage)
                backgroundCandidates.Add(deletedImage);
            Run(studio.DeleteAsync(selected.Id), $"Deleted \"{selected.Name}\"; anything that used it now uses the next preset down");
            Select(studio.Default.Id == selected.Id ? StudioService.DefaultPresetId : studio.Default.Id);
        }

        if (!custom)
            ImGui.EndDisabled();
        if (!custom && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Built-in presets can't be renamed or deleted. Duplicate one to make your own.");
        if (ImGui.Button("Set as Default", new Vector2(w, 0)) && selected is not null)
            Run(studio.SetDefaultAsync(selected.Id), $"\"{selected.Name}\" is the default for every outfit without its own, category or profile preset");

        ImGui.Separator();
        ImGui.TextUnformatted("Use the selected preset for");
        DrawAssign(w);
    }

    private void DrawAssign(float w)
    {
        if (studio.Find(selectedId) is not { } selected)
            return;
        ImGui.SetNextItemWidth(w);
        if (ImGui.BeginCombo("##assigncategory", "A category…"))
        {
            foreach (var c in outfits.Categories())
                if (ImGui.Selectable(c))
                    Run(studio.AssignCategoryAsync(c, selected.Id), $"{c} outfits use \"{selected.Name}\"");
            ImGui.EndCombo();
        }

        ImGui.SetNextItemWidth(w);
        if (ImGui.BeginCombo("##assignprofile", "A character profile…"))
        {
            foreach (var p in profiles.Profiles)
                if (ImGui.Selectable($"{p.Name}##{p.Id}"))
                    Run(studio.AssignProfileAsync(p.Id, selected.Id), $"{p.Name}'s outfits use \"{selected.Name}\"");
            ImGui.EndCombo();
        }

        var a = studio.Assignments;
        if (a.Categories is { Count: > 0 } || a.Profiles is { Count: > 0 })
        {
            ImGui.Spacing();
            ImGui.TextColored(Dim, "Assigned (click to remove)");
            foreach (var (cat, id) in a.Categories ?? new Dictionary<string, string>())
                if (ImGui.SmallButton($"{cat}: {studio.Find(id)?.Name ?? "?"}##c{cat}"))
                    Run(studio.AssignCategoryAsync(cat, null), $"{cat} outfits use the default again");
            foreach (var (pid, id) in a.Profiles ?? new Dictionary<long, string>())
            {
                var name = profiles.Profiles.FirstOrDefault(p => p.Id == pid)?.Name ?? "(deleted profile)";
                if (ImGui.SmallButton($"{name}: {studio.Find(id)?.Name ?? "?"}##p{pid}"))
                    Run(studio.AssignProfileAsync(pid, null), $"{name}'s outfits use the default again");
            }
        }
    }

    private void DrawPresetEditor()
    {
        if (draft is null)
            return;
        var d = draft;
        ImGui.TextUnformatted(d.BuiltIn ? $"{d.Name} (built-in)" : d.Name);
        ImGui.Spacing();

        ImGui.TextColored(Dim, "Framing");
        d = Pick("Framing##preset", d.Framing, FramingName, v => d with { Framing = v }, d);
        d = Pick("Align##preset", d.Alignment, AlignmentName, v => d with { Alignment = v }, d);
        var center = d.CenterHorizontally;
        if (ImGui.Checkbox("Center horizontally", ref center))
            d = d with { CenterHorizontally = center };
        d = Pick("Scaling##preset", d.Scaling, s => s == StudioScaling.Uniform ? "Same size for everyone" : "Keep height differences", v => d with { Scaling = v }, d);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Keep height differences: taller characters stay taller than shorter ones on the cards shown together.");
        d = Slider("Top padding", d.PadTop, 0, 0.4f, v => d with { PadTop = v }, d);
        d = Slider("Bottom padding", d.PadBottom, 0, 0.4f, v => d with { PadBottom = v }, d);
        d = Slider("Side padding", d.PadSide, 0, 0.4f, v => d with { PadSide = v }, d);
        d = Slider("Zoom", d.Zoom, 0.5f, 2.5f, v => d with { Zoom = v }, d, "%.2fx");
        d = Slider("Move sideways", d.OffsetX, -0.5f, 0.5f, v => d with { OffsetX = v }, d);
        d = Slider("Move up/down", d.OffsetY, -0.5f, 0.5f, v => d with { OffsetY = v }, d);

        ImGui.Spacing();
        ImGui.TextColored(Dim, "Background");
        var bg = d.Background;
        bg = Pick("Type##bg", bg.Kind, BackgroundName, v => bg with { Kind = v }, bg);
        if (bg.Kind is StudioBackgroundKind.Solid or StudioBackgroundKind.Linear or StudioBackgroundKind.Radial)
        {
            bg = Colour(bg.Kind == StudioBackgroundKind.Solid ? "Colour" : bg.Kind == StudioBackgroundKind.Radial ? "Centre" : "Top", bg.ColorA, v => bg with { ColorA = v }, bg);
            if (bg.Kind != StudioBackgroundKind.Solid)
                bg = Colour(bg.Kind == StudioBackgroundKind.Radial ? "Edge" : "Bottom", bg.ColorB, v => bg with { ColorB = v }, bg);
        }

        if (bg.Kind == StudioBackgroundKind.Image)
        {
            if (ImGui.Button(bg.ImageFile is null ? "Choose Image…" : "Replace Image…"))
                PickBackground();
            if (bg.ImageFile is null)
                ImGui.TextColored(Warn, "No image chosen yet.");
        }

        if (bg.Kind != StudioBackgroundKind.Transparent)
        {
            bg = Slider("Opacity##bg", bg.Opacity, 0, 1, v => bg with { Opacity = v }, bg);
            bg = Slider("Brightness", bg.Brightness, 0.2f, bg.Kind == StudioBackgroundKind.Image ? 1f : 1.8f, // a picture can only be made darker
                v => bg with { Brightness = v }, bg);
            bg = Slider("Vignette", bg.Vignette, 0, 1, v => bg with { Vignette = v }, bg);
        }

        if (bg != d.Background)
            d = d with { Background = bg };

        ImGui.Spacing();
        ImGui.TextColored(Dim, "Presentation");
        var sh = d.Shadow;
        var shadowOn = sh.Enabled;
        if (ImGui.Checkbox("Ground shadow", ref shadowOn))
            sh = sh with { Enabled = shadowOn };
        if (sh.Enabled)
        {
            sh = Slider("Shadow opacity", sh.Opacity, 0, 1, v => sh with { Opacity = v }, sh);
            sh = Slider("Shadow softness", sh.Softness, 0, 1, v => sh with { Softness = v }, sh);
        }

        if (sh != d.Shadow)
            d = d with { Shadow = sh };
        var border = d.Border;
        if (ImGui.Checkbox("Card border", ref border))
            d = d with { Border = border };

        if (d != draft)
        {
            draft = d;
            dirty = true;
        }

        ImGui.Spacing();
        var unchanged = !dirty; // read once: Revert changes it
        if (unchanged)
            ImGui.BeginDisabled();
        if (ImGui.Button(draft.BuiltIn ? "Save as New Preset" : "Save Preset"))
        {
            var toSave = draft;
            Run(SelectAfter(studio.SaveAsync(toSave)),
                toSave.BuiltIn ? $"Saved as \"{toSave.Name}\" (a copy; built-in presets stay as they are)" : $"Saved \"{toSave.Name}\"");
        }

        ImGui.SameLine();
        if (ImGui.Button("Revert"))
            Select(selectedId);
        if (unchanged)
            ImGui.EndDisabled();
        if (dirty)
            ImGui.TextColored(Warn, "Unsaved changes (the preview shows them).");
    }

    private async Task SelectAfter(Task<StudioPreset> change) => pendingSelect = (await change.ConfigureAwait(false)).Id;

    private async Task Rename(string id, string name)
    {
        await studio.RenameAsync(id, name).ConfigureAwait(false);
        pendingRename = id;
    }

    private async Task ImportBackground(string path) => pendingImage = await images.ImportAsync(path).ConfigureAwait(false);

    private void PickBackground()
        => files.OpenFileDialog("Choose a background image", "Pictures{.png,.jpg,.jpeg}", (ok, picked) =>
        {
            if (!ok || picked.Count == 0)
                return;
            Run(ImportBackground(picked[0]),
                "Background image added (Wardrobe keeps its own copy)");
        }, 1, null, false);

    /// <summary>Puts an imported background image into the preset being edited (on the drawing thread).</summary>
    private void TakeImportedImage()
    {
        if (Interlocked.Exchange(ref pendingImage, null) is not { } file)
            return;
        backgroundCandidates.Add(file);
        if (draft is null)
        {
            CleanBackgrounds();
            return;
        }

        if (draft.Background.ImageFile is { } previous)
            backgroundCandidates.Add(previous);
        draft = draft with { Background = draft.Background with { ImageFile = file } };
        dirty = true;
    }

    /// <summary>
    /// Removes Wardrobe's copies of background images that were replaced, discarded or belonged to a deleted preset, once no preset, the
    /// preset being edited or an outfit uses them.
    /// </summary>
    private void CleanBackgrounds()
    {
        foreach (var file in backgroundCandidates.ToList())
        {
            if (draft?.Background.ImageFile == file || studio.Presets.Any(p => p.Background.ImageFile == file))
                continue;
            backgroundCandidates.Remove(file);
            if (outfits.PictureInUse(file))
                continue;
            try
            {
                images.Delete(file);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    // ───────────── One outfit ─────────────

    private void DrawOutfitChoice()
    {
        if (target is null)
            return;
        ImGui.TextUnformatted($"This outfit: {target.Name}");
        var (resolved, from) = studio.Resolve(choice.PresetId, target.Category, target.ProfileId);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##outfitpreset", choice.PresetId is null ? $"Inherit ({resolved.Name}, from {from})" : resolved.Name))
        {
            if (ImGui.Selectable("Inherit from category, profile or default", choice.PresetId is null))
            {
                choice = choice with { PresetId = null };
                Select(studio.Resolve(null, target.Category, target.ProfileId).Preset.Id);
            }

            foreach (var p in studio.Presets)
                if (ImGui.Selectable($"{p.Name}##o{p.Id}", choice.PresetId == p.Id))
                {
                    choice = choice with { PresetId = p.Id };
                    Select(p.Id);
                }

            ImGui.EndCombo();
        }

        var framing = choice.Framing;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##outfitframing", framing is { } f ? FramingName(f) : "Preset's framing"))
        {
            if (ImGui.Selectable("Preset's framing", framing is null))
                choice = choice with { Framing = null };
            foreach (var v in Enum.GetValues<StudioFraming>())
                if (ImGui.Selectable(FramingName(v), framing == v))
                    choice = choice with { Framing = v };
            ImGui.EndCombo();
        }

        var zoom = choice.Zoom;
        if (ImGui.SliderFloat("Zoom##outfit", ref zoom, 0.5f, 2.5f, "%.2fx"))
            choice = choice with { Zoom = zoom };
        var x = choice.OffsetX;
        if (ImGui.SliderFloat("Sideways##outfit", ref x, -0.5f, 0.5f, "%.2f"))
            choice = choice with { OffsetX = x };
        var y = choice.OffsetY;
        if (ImGui.SliderFloat("Up/down##outfit", ref y, -0.5f, 0.5f, "%.2f"))
            choice = choice with { OffsetY = y };
        var shadow = choice.Shadow ?? resolved.Shadow.Enabled;
        if (ImGui.Checkbox("Ground shadow##outfit", ref shadow))
            choice = choice with { Shadow = shadow };
        var off = choice.Off;
        if (ImGui.Checkbox("Show this outfit's picture without Studio", ref off))
            choice = choice with { Off = off };
        if (ImGui.Button("Auto Frame"))
            choice = choice with { Framing = null, Zoom = 1, OffsetX = 0, OffsetY = 0 };
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Frames the character from its measured outline again (no zoom or offsets of its own).");
        ImGui.SameLine();
        if (ImGui.Button("Reset##outfit"))
        {
            choice = new StudioChoice();
            Select(studio.Resolve(null, target.Category, target.ProfileId).Preset.Id);
        }

        ImGui.Separator();
    }

    private void DrawApplyBar()
    {
        if (target is null)
            return;
        if (ImGui.Button("Apply"))
        {
            var c = choice == new StudioChoice() ? null : choice;
            target.Apply(c);
            target = null;
            IsOpen = false;
        }

        ImGui.SameLine();
        if (ImGui.Button("Cancel"))
        {
            target = null;
            IsOpen = false;
        }

        ImGui.SameLine();
        ImGui.TextColored(Dim, dirty ? "The preset's own changes are saved with Save Preset; Apply saves this outfit's choice." : "Apply saves this outfit's framing and preset.");
    }

    // ───────────── Preview ─────────────

    private void DrawPreview()
    {
        var scale = ImGuiHelpers.GlobalScale;
        var avail = ImGui.GetContentRegionAvail();
        var samples = Samples();
        (string File, CharacterBox? Box, PictureEdit? Edit, string Name, StudioChoice? Choice, string? Category, long? Profile)? main = null;
        if (target is not null)
            main = (target.ImageFile, target.Edit.Character, target.Edit, target.Name, choice, target.Category, target.ProfileId);
        else if ((samples.FirstOrDefault(o => o.Id == sampleId) ?? samples.FirstOrDefault()) is { } s)
            main = (s.ImageFile!, s.PictureEdit!.Character, s.PictureEdit, s.Name, s.PictureEdit.Studio, s.Category, s.ProfileId);

        if (target is null && samples.Count > 0)
        {
            ImGui.SetNextItemWidth(220 * scale);
            if (ImGui.BeginCombo("Preview outfit", main?.Name ?? string.Empty))
            {
                foreach (var o in samples)
                    if (ImGui.Selectable($"{o.Name}##s{o.Id}", o.Id == sampleId))
                        sampleId = o.Id;
                ImGui.EndCombo();
            }

            ImGui.SameLine();
        }

        ImGui.Checkbox("Before (picture as saved)", ref showBefore);

        if (main is not { } m)
        {
            ImGui.Spacing();
            ImGui.TextWrapped("No outfit has a transparent picture yet. Remove the background of an outfit's screenshot (right-click its picture), "
                              + "or use Standardize Portraits below, and Studio can frame it.");
            return;
        }

        var refHeight = samples.Select(o => o.PictureEdit?.Character?.Height ?? 0).Append(m.Box?.Height ?? 0).Max();
        var boxH = MathF.Min(avail.Y * 0.58f, 520 * scale);
        var big = new Vector2(boxH * GalleryLayout.CardAspect, boxH);
        var start = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(start, start + big, ImGui.GetColorU32(ImageBg), 6 * scale);
        DrawChecker(draw, start, big);
        var tex = Tex(m.File);
        StudioPlacement? placement = null;
        if (tex is not null)
        {
            if (showBefore || m.Choice?.Off == true)
            {
                var (offset, size) = GalleryLayout.Fit(tex.Width, tex.Height, big);
                draw.AddImage(tex.Handle, start + offset, start + offset + size);
            }
            else
                placement = StudioPainter.Draw(draw, tex, m.Box, start, big, PresetFor(m.Choice?.PresetId, m.Category, m.Profile), m.Choice, refHeight,
                    6 * scale, BackgroundTexture(PresetFor(m.Choice?.PresetId, m.Category, m.Profile)));
        }

        ImGui.Dummy(big);
        if (m.Box is null)
            ImGui.TextColored(Warn, "This picture has no measured character (its background was not removed), so it is fitted whole.");
        foreach (var w in placement?.Warnings ?? [])
            ImGui.TextColored(Warn, w);

        // Mini gallery: how cards look side by side.
        var minis = samples.Where(o => target is not null || o.Id != (sampleId ?? samples[0].Id)).Take(5).ToList();
        if (minis.Count == 0)
            return;
        ImGui.Spacing();
        ImGui.TextColored(Dim, "Gallery preview");
        var miniH = MathF.Min(150 * scale, ImGui.GetContentRegionAvail().Y - ImGui.GetTextLineHeightWithSpacing());
        if (miniH < 40 * scale)
            return;
        var mini = new Vector2(miniH * GalleryLayout.CardAspect, miniH);
        foreach (var o in minis)
        {
            var p = ImGui.GetCursorScreenPos();
            draw.AddRectFilled(p, p + mini, ImGui.GetColorU32(ImageBg), 4 * scale);
            if (Tex(o.ImageFile) is { } t)
            {
                var preset = PresetFor(o.PictureEdit?.Studio?.PresetId, o.Category, o.ProfileId);
                if (showBefore || o.PictureEdit?.Studio?.Off == true)
                {
                    var (offset, size) = GalleryLayout.Fit(t.Width, t.Height, mini);
                    draw.AddImage(t.Handle, p + offset, p + offset + size);
                }
                else
                    StudioPainter.Draw(draw, t, o.PictureEdit?.Character, p, mini, preset, o.PictureEdit?.Studio, refHeight, 4 * scale, BackgroundTexture(preset));
            }

            ImGui.Dummy(mini);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(o.Name);
            ImGui.SameLine();
        }

        ImGui.NewLine();
    }

    /// <summary>The preset an outfit would use, with the selected preset's unsaved changes shown.</summary>
    private StudioPreset PresetFor(string? own, string? category, long? profile)
    {
        var (p, _) = studio.Resolve(own, category, profile);
        return draft is not null && p.Id == draft.Id ? draft : p;
    }

    private IReadOnlyList<Outfit> Samples()
        => outfits.VisibleOutfits().Where(o => o.ImageFile is not null && o.PictureEdit?.Character is not null).ToList();

    private IDalamudTextureWrap? BackgroundTexture(StudioPreset p)
        => p.Background is { Kind: StudioBackgroundKind.Image, ImageFile: { } f } ? Tex(f) : null;

    private IDalamudTextureWrap? Tex(string? file)
    {
        if (file is null)
            return null;
        if (!paths.TryGetValue(file, out var path))
            paths[file] = path = images.PathOf(file);
        return path is null ? null : textures.GetFromFile(path).GetWrapOrDefault();
    }

    private static void DrawChecker(ImDrawListPtr draw, Vector2 min, Vector2 size)
    {
        var cell = 12f * ImGuiHelpers.GlobalScale;
        var dark = ImGui.GetColorU32(new Vector4(0.16f, 0.16f, 0.18f, 1f));
        for (var y = 0; y * cell < size.Y; y++)
        for (var x = 0; x * cell < size.X; x++)
            if ((x + y) % 2 == 0)
            {
                var a = min + new Vector2(x * cell, y * cell);
                draw.AddRectFilled(a, Vector2.Min(a + new Vector2(cell), min + size), dark);
            }
    }

    // ───────────── Standardize Portraits ─────────────

    private void DrawBatch()
    {
        ImGui.PushTextWrapPos();
        ImGui.TextColored(Dim, "Removes the background of outfit pictures that still have one, so Studio frames them all alike. Originals, crops and "
                               + "each outfit's own Studio settings are kept; you can undo the run afterwards.");
        ImGui.PopTextWrapPos();

        if (batch.Running)
        {
            ImGui.ProgressBar(batch.Total > 0 ? batch.Done / (float)batch.Total : 0, new Vector2(-1, 0), $"{batch.Done} / {batch.Total}  {batch.Current}");
            if (ImGui.Button("Cancel"))
                batch.Cancel();
            return;
        }

        var changes = batch.Changes;
        var failures = batch.Failures;
        if (changes.Count > 0 || failures.Count > 0)
        {
            ImGui.TextColored(Good, $"{changes.Count} picture(s) standardized{(batch.WasCancelled ? " (cancelled before the end)" : string.Empty)}.");
            foreach (var (name, error) in failures)
                ImGui.TextColored(Bad, $"{name}: {error}");
            if (changes.Count > 0)
            {
                if (ImGui.Button("Undo"))
                    Run(batch.UndoAsync(), "The previous pictures are back");
                ImGui.SameLine();
                if (ImGui.Button("Keep"))
                {
                    batch.Keep();
                    Say("Kept. The replaced pictures were removed (originals are kept).", false);
                }
            }

            ImGui.Separator();
        }

        if (!remover.ModelReady)
        {
            DrawModelDownload();
            return;
        }

        DrawScope();
        var list = Candidates();
        var chosen = list.Where(o => !unticked.Contains(o.Id)).ToList();
        ImGui.TextUnformatted($"{chosen.Count} of {list.Count} outfit(s) will get a transparent picture:");
        if (ImGui.BeginChild("##batchlist", new Vector2(0, MathF.Min(160 * ImGuiHelpers.GlobalScale, (list.Count + 1) * ImGui.GetFrameHeightWithSpacing())), true))
            foreach (var o in list)
            {
                var on = !unticked.Contains(o.Id);
                if (ImGui.Checkbox($"{o.Name}##b{o.Id}", ref on))
                {
                    if (on) unticked.Remove(o.Id);
                    else unticked.Add(o.Id);
                }
            }

        ImGui.EndChild();
        if (chosen.Count == 0)
            ImGui.BeginDisabled();
        if (ImGui.Button($"Standardize {chosen.Count} Portrait(s)"))
            batch.Start(chosen.Select(o => o.Id).ToList());
        if (chosen.Count == 0)
            ImGui.EndDisabled();
        if (remover.Device is { } device)
        {
            ImGui.SameLine();
            ImGui.TextColored(Dim, $"Runs on your PC ({device}).");
        }
    }

    private void DrawScope()
    {
        string[] kinds = ["All outfits", "Favourites", "A category", "A character profile"];
        ImGui.SetNextItemWidth(160 * ImGuiHelpers.GlobalScale);
        if (ImGui.BeginCombo("##batchscope", kinds[scopeKind]))
        {
            for (var i = 0; i < kinds.Length; i++)
                if (ImGui.Selectable(kinds[i], i == scopeKind))
                    scopeKind = i;
            ImGui.EndCombo();
        }

        if (scopeKind == 2)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(160 * ImGuiHelpers.GlobalScale);
            if (ImGui.BeginCombo("##batchcategory", scopeCategory ?? "Choose…"))
            {
                foreach (var c in outfits.Outfits.Select(o => o.Category).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order())
                    if (ImGui.Selectable(c, c == scopeCategory))
                        scopeCategory = c;
                ImGui.EndCombo();
            }
        }
        else if (scopeKind == 3)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(160 * ImGuiHelpers.GlobalScale);
            var name = profiles.Profiles.FirstOrDefault(p => p.Id == scopeProfile)?.Name;
            if (ImGui.BeginCombo("##batchprofile", name ?? "Choose…"))
            {
                foreach (var p in profiles.Profiles)
                    if (ImGui.Selectable($"{p.Name}##bp{p.Id}", p.Id == scopeProfile))
                        scopeProfile = p.Id;
                ImGui.EndCombo();
            }
        }
    }

    private List<Outfit> Candidates()
    {
        IEnumerable<Outfit> all = scopeKind == 3 ? outfits.Outfits : outfits.VisibleOutfits();
        all = scopeKind switch
        {
            // What "favourites only" shows on the Outfits tab: a starred card with all its variants.
            1 => OutfitFamilies.Group(all.ToList(), families.All, new GalleryQuery(FavouritesOnly: true), grouped: true).SelectMany(e => e.Variants),
            2 => scopeCategory is null ? [] : all.Where(o => string.Equals(o.Category, scopeCategory, StringComparison.OrdinalIgnoreCase)),
            3 => scopeProfile is null ? [] : all.Where(o => o.ProfileId == scopeProfile),
            _ => all,
        };
        return all.Where(batch.Needs).OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void DrawModelDownload()
    {
        ImGui.PushTextWrapPos();
        ImGui.TextColored(Dim, $"Background removal needs a one-time download of its model: {IsnetModel.FileName}, {IsnetModel.Bytes / 1024 / 1024} MB, "
                               + $"from {IsnetModel.Source} ({IsnetModel.License}). It runs on your PC; screenshots are never uploaded.");
        ImGui.PopTextWrapPos();
        if (remover.Downloading)
        {
            var (doneBytes, total) = remover.DownloadProgress ?? (0, IsnetModel.Bytes);
            ImGui.ProgressBar(total > 0 ? doneBytes / (float)total : 0, new Vector2(-1, 0), $"{doneBytes / 1024 / 1024} / {total / 1024 / 1024} MB");
            return;
        }

        if (remover.DownloadError is { } e)
            ImGui.TextColored(Bad, e);
        if (ImGui.Button("Download model"))
            _ = remover.DownloadAsync();
    }

    // ───────────── Helpers ─────────────

    private static TOwner Pick<T, TOwner>(string label, T value, Func<T, string> name, Func<T, TOwner> with, TOwner current) where T : struct, Enum
        => EnumPick(label, value, name) is { } picked ? with(picked) : current;

    private static T? EnumPick<T>(string label, T value, Func<T, string> name) where T : struct, Enum
    {
        T? result = null;
        ImGui.SetNextItemWidth(-90 * ImGuiHelpers.GlobalScale);
        if (ImGui.BeginCombo(label, name(value)))
        {
            // "Original screenshot" is not a Studio background: a cut-out picture has no background of its own to show.
            foreach (var v in Enum.GetValues<T>().Where(v => v is not StudioBackgroundKind.Original))
                if (ImGui.Selectable(name(v), v.Equals(value)) && !v.Equals(value))
                    result = v;
            ImGui.EndCombo();
        }

        return result;
    }

    private static TOwner Slider<TOwner>(string label, float value, float min, float max, Func<float, TOwner> with, TOwner current, string format = "%.2f")
    {
        ImGui.SetNextItemWidth(-90 * ImGuiHelpers.GlobalScale);
        return ImGui.SliderFloat(label, ref value, min, max, format) ? with(value) : current;
    }

    private static TOwner Colour<TOwner>(string label, uint abgr, Func<uint, TOwner> with, TOwner current)
    {
        var v = StudioPainter.ToVector(abgr);
        ImGui.SetNextItemWidth(-90 * ImGuiHelpers.GlobalScale);
        return ImGui.ColorEdit4(label, ref v, ImGuiColorEditFlags.NoAlpha) ? with(StudioPainter.FromVector(v with { W = 1 })) : current;
    }

    private static string FramingName(StudioFraming f) => f switch
    {
        StudioFraming.FullBody => "Full body",
        StudioFraming.ThreeQuarter => "Three-quarter",
        StudioFraming.UpperBody => "Upper body",
        StudioFraming.Portrait => "Portrait (head and shoulders)",
        _ => "Custom (whole picture)",
    };

    private static string AlignmentName(StudioAlignment a) => a switch
    {
        StudioAlignment.Feet => "Feet on a common line",
        StudioAlignment.Head => "Heads on a common line",
        StudioAlignment.BodyCenter => "Body centres",
        _ => "Keep the original position",
    };

    private static string BackgroundName(StudioBackgroundKind k) => k switch
    {
        StudioBackgroundKind.Transparent => "Transparent",
        StudioBackgroundKind.Solid => "Solid colour",
        StudioBackgroundKind.Linear => "Gradient (top to bottom)",
        StudioBackgroundKind.Radial => "Radial gradient",
        StudioBackgroundKind.Image => "Image",
        _ => "Original screenshot",
    };

    private void Say(string text, bool error)
    {
        message = text;
        messageIsError = error;
    }

    private void Run(Task task, string? success)
        => task.ContinueWith(t =>
        {
            if (t.IsFaulted)
                Say(t.Exception?.GetBaseException().Message ?? "Something went wrong.", true);
            else if (success is not null)
                Say(success, false);
        }, TaskScheduler.Default);
}
