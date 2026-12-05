using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Outfits;

namespace Wardrobe.UI;

/// <summary>The outcome of the screenshot editor: the picture to show and how it was made (null = the original as imported).</summary>
public sealed record PictureResult(string ImageFile, PictureEdit? Edit);

/// <summary>
/// "Edit Outfit Screenshot": crop, turn and mirror an outfit's screenshot, with a live preview of its outfit card. The crop is drawn
/// over the picture (drag inside to move it, corners and edges to resize, empty space or the right/middle mouse button to pan, the
/// wheel to zoom). Nothing is saved until Apply Crop: the original screenshot is never changed and the shown picture is made from
/// it again on every apply, so re-cropping never loses quality. Cancel keeps whatever the outfit had before.
/// </summary>
public sealed class ScreenshotEditorWindow : Window
{
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);
    private static readonly Vector4 Bad = new(1f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 Good = new(0.45f, 0.85f, 0.45f, 1f);
    private static readonly Vector4 CanvasBg = new(0.07f, 0.07f, 0.085f, 1f);
    private static readonly Vector4 ImageBg = new(0.09f, 0.09f, 0.11f, 1f);
    private static readonly Vector4 Accent = new(0.32f, 0.5f, 0.85f, 1f);
    private const float MaxZoom = 10f;

    private readonly OutfitImages images;
    private readonly ITextureProvider textures;
    private readonly PictureRenderer renderer;

    private string original = string.Empty;
    private PictureEdit? saved;
    private Action<PictureResult>? applied;
    private Action? cancelled;
    private Action? retake;
    private bool done;

    private CropRect crop = CropRect.Full;
    private PictureAspect aspect = PictureAspect.WardrobeCard;
    private bool swapped;
    private int rotation;
    private bool flipH;
    private bool flipV;
    private bool needsDefaultCrop;

    private float zoom = 1f;
    private Vector2 pan;
    private CropHandle dragging = CropHandle.None;
    private CropRect dragStart;
    private Vector2 dragMouse;
    private bool panning;

    private Task<string>? rendering;
    private PictureResult? rendered; // finished by the render task, handed over on the next frame
    private string? error;

    /// <summary>Whether the gallery fills cards (crops the picture to the card) or fits pictures whole; set by the Outfits tab.</summary>
    public static bool GalleryFill { get; set; }

    public ScreenshotEditorWindow(OutfitImages images, ITextureProvider textures, PictureRenderer renderer)
        : base("Edit Outfit Screenshot###WardrobeScreenshotEditor", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        this.images = images;
        this.textures = textures;
        this.renderer = renderer;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(720, 520), MaximumSize = new Vector2(4000, 3000) };
        Size = new Vector2(980, 680);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>
    /// Opens the editor for <paramref name="originalFile"/> (a file in Wardrobe's outfit-images folder). <paramref name="current"/> is the
    /// edit it has now (null = none yet: a centred Wardrobe Card crop is suggested). <paramref name="onApplied"/> runs after Apply Crop or
    /// Use Original; <paramref name="onCancelled"/> when the window is closed without either.
    /// </summary>
    public void Open(string originalFile, PictureEdit? current, string title, Action<PictureResult> onApplied, Action? onCancelled = null,
        Action? onRetake = null)
    {
        if (IsOpen && !done)
            cancelled?.Invoke(); // a different picture replaces an unfinished edit
        original = originalFile;
        saved = current is not null && current.OriginalFile == originalFile ? current : null;
        applied = onApplied;
        cancelled = onCancelled;
        retake = onRetake;
        done = false;
        rendering = null;
        rendered = null;
        error = null;
        LoadSaved();
        ResetView();
        WindowName = $"Edit Outfit Screenshot: {title}###WardrobeScreenshotEditor";
        IsOpen = true;
        BringToFront();
    }

    public override void OnClose()
    {
        // Closed in the frame a crop finished: that picture is not used.
        if (Interlocked.Exchange(ref rendered, null) is { } late)
            TryDelete(late.ImageFile);
        if (!done)
            cancelled?.Invoke();
        done = true;
        applied = null;
        cancelled = null;
        retake = null;
    }

    private void LoadSaved()
    {
        if (saved is { } e)
        {
            crop = CropRect.Of(e);
            aspect = e.Aspect;
            swapped = e.Swapped;
            rotation = PictureCrop.Turns(e.Rotation);
            flipH = e.FlipH;
            flipV = e.FlipV;
            needsDefaultCrop = false;
        }
        else
            ResetAll();
    }

    private void ResetAll()
    {
        aspect = PictureAspect.WardrobeCard;
        swapped = false;
        rotation = 0;
        flipH = flipV = false;
        crop = CropRect.Full;
        needsDefaultCrop = true; // needs the picture's size; done once it has loaded
    }

    private void ResetView()
    {
        zoom = 1f;
        pan = Vector2.Zero;
        dragging = CropHandle.None;
        panning = false;
    }

    public override void Draw()
    {
        if (Interlocked.Exchange(ref rendered, null) is { } result)
        {
            Finish(result);
            return;
        }

        var scale = ImGuiHelpers.GlobalScale;
        var path = images.PathOf(original);
        var tex = path is null ? null : textures.GetFromFile(path).GetWrapOrDefault();
        if (tex is { Width: <= 0 } or { Height: <= 0 })
            tex = null;
        var (dw, dh) = tex is null ? (1, 1) : PictureCrop.DisplaySize(tex.Width, tex.Height, rotation);
        if (tex is not null && needsDefaultCrop)
        {
            crop = PictureCrop.Default(Ratio(dw, dh), dw, dh);
            needsDefaultCrop = false;
        }

        var footer = ImGui.GetFrameHeightWithSpacing() + ImGui.GetTextLineHeightWithSpacing() + ImGui.GetStyle().ItemSpacing.Y * 2;
        var bodyHeight = Math.Max(240 * scale, ImGui.GetContentRegionAvail().Y - footer);
        var sideWidth = 250 * scale;
        var canvasWidth = Math.Max(240 * scale, ImGui.GetContentRegionAvail().X - sideWidth - ImGui.GetStyle().ItemSpacing.X);

        if (ImGui.BeginChild("##editorcanvas", new Vector2(canvasWidth, bodyHeight), false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            if (path is null)
                ImGui.TextColored(Bad, "The screenshot file is missing from Wardrobe's outfit-images folder.");
            else if (tex is null)
                ImGui.TextColored(Dim, "Loading screenshot…");
            else
                DrawCanvas(tex, dw, dh, scale);
        }

        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("##editorside", new Vector2(0, bodyHeight), false))
            DrawSide(tex, dw, dh, scale);
        ImGui.EndChild();

        DrawFooter(tex, dw, dh, scale);
    }

    private float? Ratio(float dw, float dh) => PictureCrop.Ratio(aspect, swapped, dw, dh);

    // ───────────── Canvas ─────────────

    private void DrawCanvas(IDalamudTextureWrap tex, int dw, int dh, float scale)
    {
        var draw = ImGui.GetWindowDrawList();
        var io = ImGui.GetIO();
        var canvasMin = ImGui.GetCursorScreenPos();
        var canvasSize = ImGui.GetContentRegionAvail();
        var canvasMax = canvasMin + canvasSize;
        draw.AddRectFilled(canvasMin, canvasMax, ImGui.GetColorU32(CanvasBg), 6f * scale);

        ImGui.InvisibleButton("##canvas", canvasSize, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
        var hovered = ImGui.IsItemHovered();
        var mouse = ImGui.GetMousePos();

        // Picture placement: fitted with a small margin, then zoomed and panned.
        var fit = MathF.Min(canvasSize.X / dw, canvasSize.Y / dh) * 0.94f;
        var center = canvasMin + canvasSize / 2;
        if (hovered && io.MouseWheel != 0)
        {
            var next = Math.Clamp(zoom * (1 + 0.15f * io.MouseWheel), 1f, MaxZoom);
            // Keep the point under the mouse in place.
            var under = mouse - (center + pan);
            pan = mouse - center - under * (next / zoom);
            zoom = next;
        }

        var size = new Vector2(dw, dh) * fit * zoom;
        pan = ClampPan(pan, size, canvasSize);
        var imgMin = center + pan - size / 2;
        var norm = (mouse - imgMin) / size;
        var grab = new Vector2(9 * scale) / size;

        // Mouse: drag a handle or the crop; pan with empty space, right or middle button.
        var handle = dragging != CropHandle.None ? dragging : hovered && !panning ? PictureCrop.HitTest(crop, norm, grab) : CropHandle.None;
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            if (handle != CropHandle.None)
            {
                dragging = handle;
                dragStart = crop;
                dragMouse = mouse;
            }
            else
                panning = true;
        }

        if (hovered && (ImGui.IsMouseClicked(ImGuiMouseButton.Right) || ImGui.IsMouseClicked(ImGuiMouseButton.Middle)))
            panning = true;
        if (dragging != CropHandle.None)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                crop = PictureCrop.Drag(dragStart, dragging, (mouse - dragMouse) / size, Ratio(dw, dh), dw, dh);
            else
                dragging = CropHandle.None;
        }

        if (panning)
        {
            if (ImGui.IsMouseDown(ImGuiMouseButton.Left) || ImGui.IsMouseDown(ImGuiMouseButton.Right) || ImGui.IsMouseDown(ImGuiMouseButton.Middle))
                pan += io.MouseDelta;
            else
                panning = false;
        }

        if (handle != CropHandle.None || panning)
            ImGui.SetMouseCursor(panning ? ImGuiMouseCursor.Hand : CursorFor(handle));

        // Drawing.
        draw.PushClipRect(canvasMin, canvasMax, true);
        var (tl, tr, br, bl) = PictureCrop.CornerUvs(CropRect.Full, rotation, flipH, flipV);
        draw.AddImageQuad(tex.Handle, imgMin, imgMin + new Vector2(size.X, 0), imgMin + size, imgMin + new Vector2(0, size.Y), tl, tr, br, bl);

        var cMin = imgMin + crop.Min * size;
        var cMax = imgMin + crop.Max * size;
        var shade = ImGui.GetColorU32(new Vector4(0, 0, 0, 0.6f));
        draw.AddRectFilled(canvasMin, new Vector2(canvasMax.X, cMin.Y), shade);
        draw.AddRectFilled(new Vector2(canvasMin.X, cMax.Y), canvasMax, shade);
        draw.AddRectFilled(new Vector2(canvasMin.X, cMin.Y), new Vector2(cMin.X, cMax.Y), shade);
        draw.AddRectFilled(new Vector2(cMax.X, cMin.Y), new Vector2(canvasMax.X, cMax.Y), shade);

        // Rule-of-thirds grid, border and handles.
        var thirds = ImGui.GetColorU32(new Vector4(1, 1, 1, 0.35f));
        for (var i = 1; i <= 2; i++)
        {
            var x = cMin.X + (cMax.X - cMin.X) * i / 3f;
            var y = cMin.Y + (cMax.Y - cMin.Y) * i / 3f;
            draw.AddLine(new Vector2(x, cMin.Y), new Vector2(x, cMax.Y), thirds, 1f);
            draw.AddLine(new Vector2(cMin.X, y), new Vector2(cMax.X, y), thirds, 1f);
        }

        var white = ImGui.GetColorU32(new Vector4(1, 1, 1, 1));
        draw.AddRect(cMin, cMax, white, 0, ImDrawFlags.None, 1.5f * scale);
        var corner = 5f * scale;
        var edge = 4f * scale;
        var mid = (cMin + cMax) / 2;
        foreach (var (p, h) in new[]
                 {
                     (cMin, CropHandle.TopLeft), (new Vector2(cMax.X, cMin.Y), CropHandle.TopRight), (cMax, CropHandle.BottomRight),
                     (new Vector2(cMin.X, cMax.Y), CropHandle.BottomLeft),
                 })
            draw.AddRectFilled(p - new Vector2(corner), p + new Vector2(corner), handle == h ? ImGui.GetColorU32(Accent) : white);
        foreach (var (p, h) in new[]
                 {
                     (new Vector2(mid.X, cMin.Y), CropHandle.Top), (new Vector2(mid.X, cMax.Y), CropHandle.Bottom),
                     (new Vector2(cMin.X, mid.Y), CropHandle.Left), (new Vector2(cMax.X, mid.Y), CropHandle.Right),
                 })
            draw.AddRectFilled(p - new Vector2(edge), p + new Vector2(edge), handle == h ? ImGui.GetColorU32(Accent) : white);
        draw.PopClipRect();
    }

    /// <summary>Keeps at least part of the picture on screen while panning.</summary>
    private static Vector2 ClampPan(Vector2 pan, Vector2 size, Vector2 canvas)
    {
        var limit = Vector2.Max((size - canvas) / 2, Vector2.Zero) + canvas * 0.35f;
        return Vector2.Clamp(pan, -limit, limit);
    }

    private static ImGuiMouseCursor CursorFor(CropHandle h) => h switch
    {
        CropHandle.Move => ImGuiMouseCursor.ResizeAll,
        CropHandle.Left or CropHandle.Right => ImGuiMouseCursor.ResizeEw,
        CropHandle.Top or CropHandle.Bottom => ImGuiMouseCursor.ResizeNs,
        CropHandle.TopLeft or CropHandle.BottomRight => ImGuiMouseCursor.ResizeNwse,
        CropHandle.TopRight or CropHandle.BottomLeft => ImGuiMouseCursor.ResizeNesw,
        _ => ImGuiMouseCursor.Arrow,
    };

    // ───────────── Side panel ─────────────

    private void DrawSide(IDalamudTextureWrap? tex, int dw, int dh, float scale)
    {
        var width = ImGui.GetContentRegionAvail().X;
        ImGui.TextUnformatted("Card preview");
        ImGui.SameLine();
        ImGui.TextColored(Dim, GalleryFill ? "(Fill)" : "(Fit)");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(GalleryFill
                ? "The gallery fills each card, so a picture with another shape is trimmed at the edges. Crop to Wardrobe Card to choose exactly what shows."
                : "The gallery fits whole pictures into the cards, so a picture with another shape gets empty bars. Crop to Wardrobe Card to fill the card.");
        DrawCardPreview(tex, dw, dh, width, scale);

        ImGui.Spacing();
        ImGui.TextUnformatted("Aspect ratio");
        var buttonWidth = (width - ImGui.GetStyle().ItemSpacing.X) / 2;
        for (var i = 0; i < PictureCrop.Presets.Count; i++)
        {
            var p = PictureCrop.Presets[i];
            if (i % 2 == 1)
                ImGui.SameLine();
            var selected = aspect == p;
            if (selected)
                ImGui.PushStyleColor(ImGuiCol.Button, Accent);
            if (ImGui.Button(Label(p), new Vector2(buttonWidth, 0)) && tex is not null)
            {
                aspect = p;
                crop = PictureCrop.Fit(crop, Ratio(dw, dh), dw, dh);
            }

            if (selected)
                ImGui.PopStyleColor();
            if (p == PictureAspect.WardrobeCard && ImGui.IsItemHovered())
                ImGui.SetTooltip("The exact shape of the picture on an outfit card, so it fills the card with nothing trimmed.");
        }

        var canSwap = PictureCrop.CanSwap(aspect);
        if (!canSwap)
            ImGui.BeginDisabled();
        if (ImGui.Button(Landscape(dw, dh) ? "Orientation: Landscape" : "Orientation: Portrait", new Vector2(width, 0)) && tex is not null)
        {
            swapped = !swapped;
            crop = PictureCrop.Fit(crop, Ratio(dw, dh), dw, dh);
        }

        if (!canSwap)
            ImGui.EndDisabled();

        ImGui.Spacing();
        ImGui.TextUnformatted("Zoom");
        ImGui.SameLine(width - ImGui.CalcTextSize("1000%").X);
        ImGui.TextColored(Dim, $"{zoom * 100:0}%");
        var small = ImGui.GetFrameHeight();
        if (ImGui.Button("-##zoomout", new Vector2(small, 0)))
            zoom = Math.Max(1f, zoom / 1.25f);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(width - small * 2 - ImGui.GetStyle().ItemSpacing.X * 2);
        var percent = zoom * 100;
        if (ImGui.SliderFloat("##zoom", ref percent, 100, MaxZoom * 100, "", ImGuiSliderFlags.Logarithmic))
            zoom = Math.Clamp(percent / 100, 1f, MaxZoom);
        ImGui.SameLine();
        if (ImGui.Button("+##zoomin", new Vector2(small, 0)))
            zoom = Math.Min(MaxZoom, zoom * 1.25f);
        if (ImGui.Button("Center image", new Vector2(width, 0)))
            pan = Vector2.Zero;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Puts the picture back in the middle of the editor (the crop stays where it is).");

        ImGui.Spacing();
        ImGui.TextUnformatted("Turn and mirror");
        if (ImGui.Button("Rotate left", new Vector2(buttonWidth, 0)) && tex is not null)
            Transform(rotation + 3, flipH, flipV, tex);
        ImGui.SameLine();
        if (ImGui.Button("Rotate right", new Vector2(buttonWidth, 0)) && tex is not null)
            Transform(rotation + 1, flipH, flipV, tex);
        if (Toggle("Flip horizontal", flipH, buttonWidth) && tex is not null)
            Transform(rotation, !flipH, flipV, tex);
        ImGui.SameLine();
        if (Toggle("Flip vertical", flipV, buttonWidth) && tex is not null)
            Transform(rotation, flipH, !flipV, tex);

        ImGui.Spacing();
        if (tex is not null)
        {
            var (cw, ch) = PictureCrop.CropPixels(crop, tex.Width, tex.Height, rotation);
            ImGui.TextColored(Dim, $"Crop {cw} × {ch} of {dw} × {dh}");
            var (ow, oh) = PictureCrop.OutputSize(cw, ch);
            if ((ow, oh) != (cw, ch))
                ImGui.TextColored(Dim, $"Card picture {ow} × {oh}");
        }

        ImGui.TextColored(Dim, "Drag the box or its corners and edges.\nWheel: zoom. Drag outside the box or\nright-click drag: move the picture.");
    }

    private static bool Toggle(string label, bool on, float width)
    {
        if (on)
            ImGui.PushStyleColor(ImGuiCol.Button, Accent);
        var clicked = ImGui.Button(label, new Vector2(width, 0));
        if (on)
            ImGui.PopStyleColor();
        return clicked;
    }

    private bool Landscape(int dw, int dh) => Ratio(dw, dh) is { } r ? r > 1 : swapped;

    private static string Label(PictureAspect a) => a switch
    {
        PictureAspect.Portrait3x4 => "3:4 Portrait",
        PictureAspect.Portrait2x3 => "2:3 Portrait",
        PictureAspect.Portrait4x5 => "4:5 Portrait",
        PictureAspect.Square => "1:1 Square",
        PictureAspect.Landscape16x9 => "16:9 Landscape",
        _ => PictureCrop.Name(a),
    };

    /// <summary>Turns or mirrors the picture; the crop follows the part of the picture it covered, then takes the chosen shape again.</summary>
    private void Transform(int newRotation, bool newFlipH, bool newFlipV, IDalamudTextureWrap tex)
    {
        newRotation = PictureCrop.Turns(newRotation);
        var moved = PictureCrop.Retransform(crop, (rotation, flipH, flipV), (newRotation, newFlipH, newFlipV));
        (rotation, flipH, flipV) = (newRotation, newFlipH, newFlipV);
        var (dw, dh) = PictureCrop.DisplaySize(tex.Width, tex.Height, rotation);
        crop = PictureCrop.Fit(moved, Ratio(dw, dh), dw, dh);
    }

    /// <summary>The crop drawn exactly as the outfit card draws its picture (same box shape and the gallery's Fill/Fit rule).</summary>
    private void DrawCardPreview(IDalamudTextureWrap? tex, int dw, int dh, float width, float scale)
    {
        var height = MathF.Min(width / GalleryLayout.CardAspect, 280 * scale);
        var box = new Vector2(height * GalleryLayout.CardAspect, height);
        var start = ImGui.GetCursorScreenPos() + new Vector2((width - box.X) / 2, 0);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(start, start + box, ImGui.GetColorU32(ImageBg), 6f * scale);
        if (tex is not null)
        {
            var cw = crop.Width * dw;
            var ch = crop.Height * dh;
            if (GalleryFill)
            {
                var (uv0, uv1) = GalleryLayout.Fill(cw, ch, box);
                var shown = new CropRect(crop.X + uv0.X * crop.Width, crop.Y + uv0.Y * crop.Height, (uv1.X - uv0.X) * crop.Width, (uv1.Y - uv0.Y) * crop.Height);
                Quad(draw, tex, shown, start, box);
            }
            else
            {
                var (offset, size) = GalleryLayout.Fit(cw, ch, box);
                Quad(draw, tex, crop, start + offset, size);
            }
        }

        draw.AddRect(start, start + box, ImGui.GetColorU32(new Vector4(0.3f, 0.3f, 0.34f, 1f)), 6f * scale);
        ImGui.Dummy(new Vector2(width, box.Y));
    }

    private void Quad(ImDrawListPtr draw, IDalamudTextureWrap tex, CropRect part, Vector2 min, Vector2 size)
    {
        var (tl, tr, br, bl) = PictureCrop.CornerUvs(part, rotation, flipH, flipV);
        draw.AddImageQuad(tex.Handle, min, min + new Vector2(size.X, 0), min + size, min + new Vector2(0, size.Y), tl, tr, br, bl);
    }

    // ───────────── Footer ─────────────

    private void DrawFooter(IDalamudTextureWrap? tex, int dw, int dh, float scale)
    {
        ImGui.Separator();
        var busy = rendering is { IsCompleted: false };
        if (error is { } e)
            ImGui.TextColored(Bad, e);
        else if (busy)
            ImGui.TextColored(Good, "Making the card picture from the original…");
        else
            ImGui.TextColored(Dim, "Your original screenshot is kept untouched; you can re-crop it any time.");

        if (busy || tex is null)
            ImGui.BeginDisabled();
        if (ImGui.Button("Reset crop"))
            crop = PictureCrop.Default(Ratio(dw, dh), dw, dh);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("The largest centred crop with the chosen shape (the whole picture for Freeform).");
        ImGui.SameLine();
        if (ImGui.Button("Reset all edits"))
        {
            ResetAll();
            ResetView();
        }

        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("No turning or mirroring, Wardrobe Card shape, centred crop.");
        if (retake is { } again)
        {
            ImGui.SameLine();
            if (ImGui.Button("Retake Screenshot"))
            {
                // Leave this picture (as Cancel would), then take a new one; the outfit dialog keeps its unsaved changes.
                IsOpen = false;
                again();
            }

            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Take a new in-game screenshot instead of this one.");
        }

        var buttonWidth = 120 * scale;
        var right = ImGui.GetWindowContentRegionMax().X - buttonWidth * 3 - ImGui.GetStyle().ItemSpacing.X * 2;
        ImGui.SameLine(Math.Max(ImGui.GetCursorPosX(), right));
        if (ImGui.Button("Use Original", new Vector2(buttonWidth, 0)))
            Finish(new PictureResult(original, null));
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Skip cropping: the card shows the whole screenshot as it was imported.");
        if (busy || tex is null)
            ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Vector2(buttonWidth, 0)))
            IsOpen = false;
        ImGui.SameLine();
        if (busy || tex is null)
            ImGui.BeginDisabled();
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(0.24f, 0.45f, 0.32f, 1f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(0.29f, 0.55f, 0.38f, 1f));
        if (ImGui.Button("Apply Crop", new Vector2(buttonWidth, 0)) && tex is not null)
            Apply(tex);
        ImGui.PopStyleColor(2);
        if (busy || tex is null)
            ImGui.EndDisabled();
    }

    private void Apply(IDalamudTextureWrap tex)
    {
        var (dw, dh) = PictureCrop.DisplaySize(tex.Width, tex.Height, rotation);
        var c = PictureCrop.Clamp(crop, dw, dh);
        if (PictureCrop.IsIdentity(c, rotation, flipH, flipV))
        {
            Finish(new PictureResult(original, null));
            return;
        }

        var edit = new PictureEdit(original, c.X, c.Y, c.Width, c.Height, aspect, swapped, rotation, flipH, flipV, (saved?.Revision ?? 0) + 1);
        error = null;
        var forFile = original;
        var task = renderer.RenderAsync(edit);
        rendering = task;
        task.ContinueWith(t =>
        {
            if (done || !ReferenceEquals(rendering, t) || forFile != original)
            {
                // The editor was closed or moved on to another picture: this result is not used.
                if (t.IsCompletedSuccessfully)
                    TryDelete(t.Result);
                return;
            }

            if (t.IsCompletedSuccessfully)
                Interlocked.Exchange(ref rendered, new PictureResult(t.Result, edit));
            else
                error = t.Exception?.GetBaseException().Message ?? "The cropped picture could not be made.";
        }, TaskScheduler.Default);
    }

    private void Finish(PictureResult result)
    {
        var callback = applied;
        done = true;
        IsOpen = false;
        callback?.Invoke(result);
    }

    private void TryDelete(string file)
    {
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
