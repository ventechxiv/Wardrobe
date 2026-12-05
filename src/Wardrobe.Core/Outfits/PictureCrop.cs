using System.Numerics;
using Wardrobe.Contracts.Outfits;

namespace Wardrobe.Core.Outfits;

/// <summary>A crop in 0–1 coordinates of the (turned and mirrored) picture.</summary>
public readonly record struct CropRect(float X, float Y, float Width, float Height)
{
    public static readonly CropRect Full = new(0, 0, 1, 1);

    public float Right => X + Width;
    public float Bottom => Y + Height;
    public Vector2 Min => new(X, Y);
    public Vector2 Max => new(Right, Bottom);
    public Vector2 Center => new(X + Width / 2, Y + Height / 2);

    public static CropRect Of(PictureEdit e) => new(e.X, e.Y, e.Width, e.Height);
}

/// <summary>Which part of the crop rectangle is being dragged.</summary>
public enum CropHandle
{
    None,
    Move,
    Left,
    Right,
    Top,
    Bottom,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,
}

/// <summary>
/// Maths for the screenshot editor (no UI types, so it can be tested): crop shapes, keeping the crop inside the picture, dragging
/// its corners and edges, and turning crop coordinates into coordinates of the original image. "Display" coordinates are those of
/// the picture as shown (turned <c>rotation</c> quarter turns clockwise, then mirrored); "source" coordinates are the original file's.
/// </summary>
public static class PictureCrop
{
    /// <summary>Smallest crop side, in pixels of the original.</summary>
    public const float MinPixels = 16f;

    /// <summary>The longest side of the picture made for the gallery (smaller crops keep their own size).</summary>
    public const int MaxOutputSide = 1600;

    public static readonly IReadOnlyList<PictureAspect> Presets =
    [
        PictureAspect.WardrobeCard, PictureAspect.Freeform, PictureAspect.Original, PictureAspect.Portrait3x4, PictureAspect.Portrait2x3,
        PictureAspect.Portrait4x5, PictureAspect.Square, PictureAspect.Landscape16x9,
    ];

    public static string Name(PictureAspect a) => a switch
    {
        PictureAspect.Freeform => "Freeform",
        PictureAspect.Original => "Original",
        PictureAspect.WardrobeCard => "Wardrobe Card",
        PictureAspect.Portrait3x4 => "3:4",
        PictureAspect.Portrait2x3 => "2:3",
        PictureAspect.Portrait4x5 => "4:5",
        PictureAspect.Square => "1:1",
        PictureAspect.Landscape16x9 => "16:9",
        _ => a.ToString(),
    };

    /// <summary>Whether the preset's shape can be turned to the other orientation (not freeform, original or square).</summary>
    public static bool CanSwap(PictureAspect a) => a is not (PictureAspect.Freeform or PictureAspect.Original or PictureAspect.Square);

    /// <summary>
    /// The crop's shape as width ÷ height in pixels, or null for freeform. <paramref name="displayWidth"/>/<paramref name="displayHeight"/>
    /// are the picture's size as shown (after turning), used by <see cref="PictureAspect.Original"/>.
    /// </summary>
    public static float? Ratio(PictureAspect a, bool swapped, float displayWidth, float displayHeight)
    {
        float? r = a switch
        {
            PictureAspect.Freeform => null,
            PictureAspect.Original => displayHeight > 0 ? displayWidth / displayHeight : null,
            PictureAspect.WardrobeCard => GalleryLayout.CardAspect,
            PictureAspect.Portrait3x4 => 3f / 4f,
            PictureAspect.Portrait2x3 => 2f / 3f,
            PictureAspect.Portrait4x5 => 4f / 5f,
            PictureAspect.Square => 1f,
            PictureAspect.Landscape16x9 => 16f / 9f,
            _ => null,
        };
        return r is { } v && swapped && CanSwap(a) ? 1f / v : r;
    }

    /// <summary>The picture's size as shown after <paramref name="rotation"/> quarter turns.</summary>
    public static (int Width, int Height) DisplaySize(int width, int height, int rotation)
        => Turns(rotation) % 2 == 1 ? (height, width) : (width, height);

    public static int Turns(int rotation) => ((rotation % 4) + 4) % 4;

    /// <summary>The largest centred crop with the given shape (whole picture for freeform).</summary>
    public static CropRect Default(float? ratio, float displayWidth, float displayHeight)
    {
        if (ratio is not { } r || r <= 0 || displayWidth <= 0 || displayHeight <= 0)
            return CropRect.Full;
        var picture = displayWidth / displayHeight;
        // Normalised width ÷ height for this pixel ratio.
        var n = r / picture;
        return n >= 1 ? new CropRect(0, (1 - 1 / n) / 2, 1, 1 / n) : new CropRect((1 - n) / 2, 0, n, 1);
    }

    /// <summary>Keeps <paramref name="rect"/> inside the picture and at least <see cref="MinPixels"/> wide and high (no zero-sized crops).</summary>
    public static CropRect Clamp(CropRect rect, float displayWidth, float displayHeight)
    {
        var minW = MinSide(displayWidth);
        var minH = MinSide(displayHeight);
        var w = Math.Clamp(Finite(rect.Width, 1), minW, 1);
        var h = Math.Clamp(Finite(rect.Height, 1), minH, 1);
        var x = Math.Clamp(Finite(rect.X, 0), 0, 1 - w);
        var y = Math.Clamp(Finite(rect.Y, 0), 0, 1 - h);
        return new CropRect(x, y, w, h);
    }

    /// <summary>
    /// Gives <paramref name="rect"/> the shape <paramref name="ratio"/>, keeping its centre and roughly its size, inside the picture.
    /// Freeform (null) only clamps.
    /// </summary>
    public static CropRect Fit(CropRect rect, float? ratio, float displayWidth, float displayHeight)
    {
        if (ratio is not { } r || r <= 0 || displayWidth <= 0 || displayHeight <= 0)
            return Clamp(rect, displayWidth, displayHeight);
        var c = rect.Center * new Vector2(displayWidth, displayHeight);
        var area = MathF.Max(rect.Width * displayWidth * rect.Height * displayHeight, 1);
        var w = MathF.Sqrt(area * r);
        var h = w / r;
        // As large as the centre allows inside the picture.
        var maxW = 2 * MathF.Min(c.X, displayWidth - c.X);
        var maxH = 2 * MathF.Min(c.Y, displayHeight - c.Y);
        if (w > maxW)
            (w, h) = (maxW, maxW / r);
        if (h > maxH)
            (w, h) = (maxH * r, maxH);
        (w, h) = AtLeast(w, h, r);
        if (w > displayWidth || h > displayHeight)
            return Default(r, displayWidth, displayHeight);
        var x = Math.Clamp(c.X - w / 2, 0, displayWidth - w);
        var y = Math.Clamp(c.Y - h / 2, 0, displayHeight - h);
        return new CropRect(x / displayWidth, y / displayHeight, w / displayWidth, h / displayHeight);
    }

    /// <summary>
    /// Moves a handle of the crop by <paramref name="delta"/> (0–1 picture coordinates) and returns the new crop: inside the picture,
    /// not smaller than <see cref="MinPixels"/>, with the shape <paramref name="ratio"/> kept when one is set. Corners keep the opposite
    /// corner in place; edges keep the opposite edge (and, with a fixed shape, the centre line).
    /// </summary>
    public static CropRect Drag(CropRect start, CropHandle handle, Vector2 delta, float? ratio, float displayWidth, float displayHeight)
    {
        if (displayWidth <= 0 || displayHeight <= 0)
            return start;
        var size = new Vector2(displayWidth, displayHeight);
        var d = delta * size;
        var x0 = start.X * displayWidth;
        var y0 = start.Y * displayHeight;
        var x1 = start.Right * displayWidth;
        var y1 = start.Bottom * displayHeight;
        var r = ratio is > 0 ? ratio : null;

        switch (handle)
        {
            case CropHandle.Move:
            {
                var w = x1 - x0;
                var h = y1 - y0;
                var x = Math.Clamp(x0 + d.X, 0, displayWidth - w);
                var y = Math.Clamp(y0 + d.Y, 0, displayHeight - h);
                return Normalise(x, y, w, h, size);
            }

            case CropHandle.TopLeft or CropHandle.TopRight or CropHandle.BottomLeft or CropHandle.BottomRight:
            {
                var right = handle is CropHandle.TopRight or CropHandle.BottomRight;
                var down = handle is CropHandle.BottomLeft or CropHandle.BottomRight;
                // The opposite corner stays put.
                var ax = right ? x0 : x1;
                var ay = down ? y0 : y1;
                var mx = (right ? x1 : x0) + d.X;
                var my = (down ? y1 : y0) + d.Y;
                var w = right ? mx - ax : ax - mx;
                var h = down ? my - ay : ay - my;
                var maxW = right ? displayWidth - ax : ax;
                var maxH = down ? displayHeight - ay : ay;
                if (r is { } k)
                {
                    // Follow whichever direction the mouse moved further, then fit the room left.
                    if (w / MathF.Max(h, 0.001f) > k)
                        h = w / k;
                    else
                        w = h * k;
                    (w, h) = AtLeast(w, h, k);
                    if (w > maxW)
                        (w, h) = (maxW, maxW / k);
                    if (h > maxH)
                        (w, h) = (maxH * k, maxH);
                }
                else
                {
                    w = Math.Clamp(w, MathF.Min(MinPixels, maxW), maxW);
                    h = Math.Clamp(h, MathF.Min(MinPixels, maxH), maxH);
                }

                return Normalise(right ? ax : ax - w, down ? ay : ay - h, w, h, size);
            }

            case CropHandle.Left or CropHandle.Right:
            {
                var right = handle == CropHandle.Right;
                var ax = right ? x0 : x1;
                var w = right ? x1 + d.X - ax : ax - (x0 + d.X);
                var maxW = right ? displayWidth - ax : ax;
                if (r is not { } k)
                {
                    w = Math.Clamp(w, MathF.Min(MinPixels, maxW), maxW);
                    return Normalise(right ? ax : ax - w, y0, w, y1 - y0, size);
                }

                // Fixed shape: the height follows, centred on the same line.
                var cy = (y0 + y1) / 2;
                var maxH = 2 * MathF.Min(cy, displayHeight - cy);
                var h = w / k;
                (w, h) = AtLeast(w, h, k);
                if (w > maxW)
                    (w, h) = (maxW, maxW / k);
                if (h > maxH)
                    (w, h) = (maxH * k, maxH);
                return Normalise(right ? ax : ax - w, cy - h / 2, w, h, size);
            }

            case CropHandle.Top or CropHandle.Bottom:
            {
                var down = handle == CropHandle.Bottom;
                var ay = down ? y0 : y1;
                var h = down ? y1 + d.Y - ay : ay - (y0 + d.Y);
                var maxH = down ? displayHeight - ay : ay;
                if (r is not { } k)
                {
                    h = Math.Clamp(h, MathF.Min(MinPixels, maxH), maxH);
                    return Normalise(x0, down ? ay : ay - h, x1 - x0, h, size);
                }

                var cx = (x0 + x1) / 2;
                var maxW = 2 * MathF.Min(cx, displayWidth - cx);
                var w = h * k;
                (w, h) = AtLeast(w, h, k);
                if (h > maxH)
                    (w, h) = (maxH * k, maxH);
                if (w > maxW)
                    (w, h) = (maxW, maxW / k);
                return Normalise(cx - w / 2, down ? ay : ay - h, w, h, size);
            }

            default:
                return start;
        }
    }

    /// <summary>The point of the original image (0–1) shown at <paramref name="display"/> (0–1).</summary>
    public static Vector2 ToSource(Vector2 display, int rotation, bool flipH, bool flipV)
    {
        var u = flipH ? 1 - display.X : display.X;
        var v = flipV ? 1 - display.Y : display.Y;
        return Turns(rotation) switch
        {
            1 => new Vector2(v, 1 - u),
            2 => new Vector2(1 - u, 1 - v),
            3 => new Vector2(1 - v, u),
            _ => new Vector2(u, v),
        };
    }

    /// <summary>Where the point <paramref name="source"/> of the original image (0–1) is shown (0–1).</summary>
    public static Vector2 ToDisplay(Vector2 source, int rotation, bool flipH, bool flipV)
    {
        var p = Turns(rotation) switch
        {
            1 => new Vector2(1 - source.Y, source.X),
            2 => new Vector2(1 - source.X, 1 - source.Y),
            3 => new Vector2(source.Y, 1 - source.X),
            _ => source,
        };
        return new Vector2(flipH ? 1 - p.X : p.X, flipV ? 1 - p.Y : p.Y);
    }

    /// <summary>The part of the original image (0–1) that the crop covers.</summary>
    public static CropRect SourceRect(CropRect crop, int rotation, bool flipH, bool flipV)
        => Bounds(ToSource(crop.Min, rotation, flipH, flipV), ToSource(crop.Max, rotation, flipH, flipV));

    /// <summary>A crop moved along when the picture is turned or mirrored from one setting to another, so it keeps covering the same part.</summary>
    public static CropRect Retransform(CropRect crop, (int Rotation, bool FlipH, bool FlipV) from, (int Rotation, bool FlipH, bool FlipV) to)
    {
        var source = SourceRect(crop, from.Rotation, from.FlipH, from.FlipV);
        return Bounds(ToDisplay(source.Min, to.Rotation, to.FlipH, to.FlipV), ToDisplay(source.Max, to.Rotation, to.FlipH, to.FlipV));
    }

    /// <summary>
    /// Original-image coordinates (0–1) for the four corners of the crop as drawn (top left, top right, bottom right, bottom left),
    /// for drawing the turned and mirrored picture with plain texture coordinates.
    /// </summary>
    public static (Vector2 TopLeft, Vector2 TopRight, Vector2 BottomRight, Vector2 BottomLeft) CornerUvs(CropRect crop, int rotation, bool flipH, bool flipV)
        => (ToSource(new Vector2(crop.X, crop.Y), rotation, flipH, flipV), ToSource(new Vector2(crop.Right, crop.Y), rotation, flipH, flipV),
            ToSource(new Vector2(crop.Right, crop.Bottom), rotation, flipH, flipV), ToSource(new Vector2(crop.X, crop.Bottom), rotation, flipH, flipV));

    /// <summary>Pixel size of the cropped area of an original of <paramref name="width"/> × <paramref name="height"/> (as shown, so turned).</summary>
    public static (int Width, int Height) CropPixels(CropRect crop, int width, int height, int rotation)
    {
        var (dw, dh) = DisplaySize(width, height, rotation);
        return (Math.Max(1, (int)MathF.Round(crop.Width * dw)), Math.Max(1, (int)MathF.Round(crop.Height * dh)));
    }

    /// <summary>Size of the gallery picture: the crop's own size, scaled down so its longest side is at most <paramref name="maxSide"/>.</summary>
    public static (int Width, int Height) OutputSize(int width, int height, int maxSide = MaxOutputSide)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        var longest = Math.Max(width, height);
        if (longest <= maxSide)
            return (width, height);
        var s = (double)maxSide / longest;
        return (Math.Max(1, (int)Math.Round(width * s)), Math.Max(1, (int)Math.Round(height * s)));
    }

    /// <summary>Whether the edit changes nothing (whole picture, not turned or mirrored).</summary>
    public static bool IsIdentity(CropRect crop, int rotation, bool flipH, bool flipV)
        => Turns(rotation) == 0 && !flipH && !flipV && crop.X <= 0.0005f && crop.Y <= 0.0005f && crop.Width >= 0.999f && crop.Height >= 0.999f;

    /// <summary>Handle under <paramref name="point"/> (0–1 picture coordinates); <paramref name="grab"/> is the grab distance in the same units.</summary>
    public static CropHandle HitTest(CropRect crop, Vector2 point, Vector2 grab)
    {
        bool Near(float a, float b, float g) => MathF.Abs(a - b) <= g;
        var inX = point.X >= crop.X - grab.X && point.X <= crop.Right + grab.X;
        var inY = point.Y >= crop.Y - grab.Y && point.Y <= crop.Bottom + grab.Y;
        var left = Near(point.X, crop.X, grab.X);
        var right = Near(point.X, crop.Right, grab.X);
        var top = Near(point.Y, crop.Y, grab.Y);
        var bottom = Near(point.Y, crop.Bottom, grab.Y);
        if (top && left) return CropHandle.TopLeft;
        if (top && right) return CropHandle.TopRight;
        if (bottom && left) return CropHandle.BottomLeft;
        if (bottom && right) return CropHandle.BottomRight;
        if (left && inY) return CropHandle.Left;
        if (right && inY) return CropHandle.Right;
        if (top && inX) return CropHandle.Top;
        if (bottom && inX) return CropHandle.Bottom;
        return point.X > crop.X && point.X < crop.Right && point.Y > crop.Y && point.Y < crop.Bottom ? CropHandle.Move : CropHandle.None;
    }

    private static CropRect Bounds(Vector2 a, Vector2 b)
    {
        var min = Vector2.Clamp(Vector2.Min(a, b), Vector2.Zero, Vector2.One);
        var max = Vector2.Clamp(Vector2.Max(a, b), Vector2.Zero, Vector2.One);
        return new CropRect(min.X, min.Y, max.X - min.X, max.Y - min.Y);
    }

    private static CropRect Normalise(float x, float y, float w, float h, Vector2 size)
    {
        // Guard against rounding pushing the crop a hair outside the picture.
        x = Math.Clamp(x, 0, MathF.Max(0, size.X - w));
        y = Math.Clamp(y, 0, MathF.Max(0, size.Y - h));
        return new CropRect(x / size.X, y / size.Y, MathF.Min(w, size.X) / size.X, MathF.Min(h, size.Y) / size.Y);
    }

    private static (float W, float H) AtLeast(float w, float h, float ratio)
    {
        if (w < MinPixels)
            (w, h) = (MinPixels, MinPixels / ratio);
        if (h < MinPixels)
            (w, h) = (MinPixels * ratio, MinPixels);
        return (w, h);
    }

    private static float MinSide(float pixels) => pixels <= MinPixels ? 1 : MinPixels / pixels;

    private static float Finite(float v, float fallback) => float.IsFinite(v) ? v : fallback;
}
