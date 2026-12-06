using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Outfits;

namespace Wardrobe.Core.Imaging;

/// <summary>A single-channel picture (0 = background, 255 = character), one byte per pixel, rows packed.</summary>
public sealed record AlphaMask(int Width, int Height, byte[] Values)
{
    public byte this[int x, int y] => Values[y * Width + x];
}

/// <summary>
/// Mask work for background removal: refining a segmentation mask (sensitivity, feathering), cutting the character out with real
/// transparency (with edge colour clean-up), and measuring where the character is. Plain managed code on <see cref="PixelImage"/>
/// (BGRA, alpha in byte 3); run it off the framework thread.
/// </summary>
public static class MaskOps
{
    /// <summary>
    /// Applies <paramref name="sensitivity"/> (0–1; 0.5 is the default ramp, higher keeps more of uncertain edges, lower keeps less)
    /// and <paramref name="feather"/> (edge softening radius in pixels). Returns a new mask.
    /// </summary>
    public static AlphaMask Refine(AlphaMask mask, float sensitivity, float feather)
    {
        sensitivity = Math.Clamp(sensitivity, 0f, 1f);
        // Moves the 50 % point of the soft edge: sensitivity 1 → anything the model gave 10 % counts as half character.
        var mid = 0.5f + (0.5f - sensitivity) * 0.8f;
        // The model leaves faint smears (0.05–0.2) on busy backgrounds; the ramp from 15 % to 85 % drops them and keeps hair strands soft.
        var lo = Math.Max(0f, mid - 0.35f);
        var hi = Math.Min(1f, mid + 0.35f);
        var lut = new byte[256];
        for (var i = 0; i < 256; i++)
        {
            var v = (i / 255f - lo) / Math.Max(1e-3f, hi - lo);
            lut[i] = (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
        }

        var values = new byte[mask.Values.Length];
        for (var i = 0; i < values.Length; i++)
            values[i] = lut[mask.Values[i]];
        var refined = mask with { Values = values };
        var radius = (int)MathF.Round(Math.Clamp(feather, 0f, 32f));
        return radius > 0 ? Blur(refined, radius) : refined;
    }

    /// <summary>
    /// Applies brush dabs (Restore sets to fully character, Erase to background) with a soft edge, in order. <paramref name="region"/> is the
    /// part of the original this mask covers (fractions of the original), so dabs line up when the mask is a crop or a smaller copy.
    /// </summary>
    public static AlphaMask ApplyStrokes(AlphaMask mask, IReadOnlyList<MaskStroke>? strokes, (float X, float Y, float Width, float Height)? region = null,
        int originalWidth = 0, int originalHeight = 0)
    {
        if (strokes is not { Count: > 0 })
            return mask;
        var (rx, ry, rw, rh) = region ?? (0f, 0f, 1f, 1f);
        var ow = originalWidth > 0 ? originalWidth : mask.Width / rw;
        var oh = originalHeight > 0 ? originalHeight : mask.Height / rh;
        var values = (byte[])mask.Values.Clone();
        foreach (var s in strokes)
        {
            // Centre and radius in this mask's pixels.
            var cx = (s.X - rx) / rw * mask.Width;
            var cy = (s.Y - ry) / rh * mask.Height;
            var radius = s.Radius * Math.Max(ow, oh) * mask.Width / (rw * ow);
            if (radius < 0.5f)
                radius = 0.5f;
            var x0 = Math.Max(0, (int)(cx - radius - 1));
            var x1 = Math.Min(mask.Width - 1, (int)(cx + radius + 1));
            var y0 = Math.Max(0, (int)(cy - radius - 1));
            var y1 = Math.Min(mask.Height - 1, (int)(cy + radius + 1));
            for (var y = y0; y <= y1; y++)
            for (var x = x0; x <= x1; x++)
            {
                var d = MathF.Sqrt((x + 0.5f - cx) * (x + 0.5f - cx) + (y + 0.5f - cy) * (y + 0.5f - cy));
                // Full strength inside 80 % of the radius, fading to nothing at the edge.
                var strength = Math.Clamp((radius - d) / Math.Max(0.5f, radius * 0.2f), 0f, 1f);
                if (strength <= 0)
                    continue;
                var i = y * mask.Width + x;
                var target = s.Restore ? 255f : 0f;
                values[i] = (byte)Math.Clamp((int)MathF.Round(values[i] + (target - values[i]) * strength), 0, 255);
            }
        }

        return mask with { Values = values };
    }

    /// <summary>Part of a mask (pixels), copied.</summary>
    public static AlphaMask Crop(AlphaMask mask, PixelRect r)
    {
        r = r.Clip(mask.Width, mask.Height);
        var values = new byte[r.Width * r.Height];
        for (var y = 0; y < r.Height; y++)
            Buffer.BlockCopy(mask.Values, (r.Y + y) * mask.Width + r.X, values, y * r.Width, r.Width);
        return new AlphaMask(r.Width, r.Height, values);
    }

    /// <summary>The mask turned and mirrored like <see cref="PixelOps.Transform"/>.</summary>
    public static AlphaMask Transform(AlphaMask mask, int rotation, bool flipH, bool flipV)
        => FromGrey(PixelOps.Transform(ToGrey(mask), rotation, flipH, flipV));

    /// <summary>Shrinks a mask with the same area filter as pictures.</summary>
    public static AlphaMask Resize(AlphaMask mask, int width, int height) => FromGrey(PixelOps.Resize(ToGrey(mask), width, height));

    /// <summary>Two passes of a separable box blur (close to a Gaussian), radius in pixels.</summary>
    public static AlphaMask Blur(AlphaMask mask, int radius)
    {
        if (radius <= 0)
            return mask;
        var a = mask.Values.Select(v => (float)v).ToArray();
        for (var pass = 0; pass < 2; pass++)
        {
            a = BoxH(a, mask.Width, mask.Height, radius);
            a = BoxV(a, mask.Width, mask.Height, radius);
        }

        return mask with { Values = a.Select(v => (byte)Math.Clamp((int)MathF.Round(v), 0, 255)).ToArray() };
    }

    /// <summary>
    /// The picture with <paramref name="mask"/> as its alpha. With <paramref name="decontaminate"/>, colours in the soft edge (hair strands,
    /// fur, lace) have the background's colour taken out, so no light or dark halo shows on another background: the local background colour
    /// is estimated from nearby pixels the mask calls background, and the edge colour is solved from C = αF + (1 − α)B.
    /// </summary>
    public static PixelImage Cutout(PixelImage image, AlphaMask mask, bool decontaminate)
    {
        if (image.Width != mask.Width || image.Height != mask.Height)
            throw new ArgumentException("The mask and the picture differ in size.");
        var packed = PixelOps.Pack(image);
        var px = (byte[])packed.Pixels.Clone();
        var n = mask.Width * mask.Height;
        float[]? bg = null;
        if (decontaminate)
            bg = BackgroundEstimate(packed, mask, Math.Max(4, Math.Min(mask.Width, mask.Height) / 120));

        for (var i = 0; i < n; i++)
        {
            var alpha = mask.Values[i];
            var o = i * 4;
            px[o + 3] = alpha;
            if (bg is null || alpha is 0 or 255)
                continue;
            var a = alpha / 255f;
            if (a < 0.04f)
                continue;
            for (var c = 0; c < 3; c++)
            {
                var f = (px[o + c] - (1 - a) * bg[i * 3 + c]) / a;
                px[o + c] = (byte)Math.Clamp((int)MathF.Round(f), 0, 255);
            }
        }

        return PixelImage.Tight(packed.Width, packed.Height, px);
    }

    /// <summary>The alpha channel of a BGRA picture as a mask.</summary>
    public static AlphaMask AlphaOf(PixelImage image)
    {
        var values = new byte[image.Width * image.Height];
        for (var y = 0; y < image.Height; y++)
        for (var x = 0; x < image.Width; x++)
            values[y * image.Width + x] = image.Pixels[y * image.Stride + x * 4 + 3];
        return new AlphaMask(image.Width, image.Height, values);
    }

    /// <summary>A greyscale mask stored as a BGRA picture (grey = mask, opaque), for saving as PNG; and back (reads the green channel).</summary>
    public static PixelImage ToGrey(AlphaMask mask)
    {
        var px = new byte[mask.Values.Length * 4];
        for (var i = 0; i < mask.Values.Length; i++)
        {
            var v = mask.Values[i];
            px[i * 4] = v;
            px[i * 4 + 1] = v;
            px[i * 4 + 2] = v;
            px[i * 4 + 3] = 255;
        }

        return PixelImage.Tight(mask.Width, mask.Height, px);
    }

    public static AlphaMask FromGrey(PixelImage image)
    {
        var values = new byte[image.Width * image.Height];
        for (var y = 0; y < image.Height; y++)
        for (var x = 0; x < image.Width; x++)
            values[y * image.Width + x] = image.Pixels[y * image.Stride + x * 4 + 1];
        return new AlphaMask(image.Width, image.Height, values);
    }

    /// <summary>
    /// Where the character is, from a picture's alpha. Rows and columns count as character when enough of their pixels are mostly opaque
    /// (single stray pixels and specks are ignored). Null when the picture has (almost) no transparency or (almost) no character.
    /// </summary>
    public static CharacterBox? Measure(AlphaMask alpha, byte threshold = 96)
    {
        int w = alpha.Width, h = alpha.Height;
        if (w < 2 || h < 2)
            return null;
        var keep = Significant(alpha, threshold, out var on);
        var total = (long)w * h;
        if (on < total / 500 || on > total * 98 / 100)
            return null;

        int left = w, right = -1, top = h, bottom = -1;
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
            if (keep[y * w + x])
            {
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
            }

        if (right <= left || bottom <= top)
            return null;

        // Body centre: the median of the opaque pixels in the middle band of the character's height, so a tail or a weapon held out
        // to one side moves it less than the outline's middle.
        var bandTop = top + (bottom - top) / 5;
        var bandBottom = bottom - (bottom - top) / 5;
        var band = new long[w];
        long bandTotal = 0;
        for (var y = bandTop; y <= bandBottom; y++)
        for (var x = left; x <= right; x++)
            if (keep[y * w + x])
            {
                band[x]++;
                bandTotal++;
            }

        var center = (left + right) / 2f;
        if (bandTotal > 0)
        {
            long run = 0;
            for (var x = left; x <= right; x++)
            {
                run += band[x];
                if (run * 2 >= bandTotal)
                {
                    center = x + 0.5f;
                    break;
                }
            }
        }

        const int edge = 2;
        return new CharacterBox(left / (float)w, top / (float)h, (right + 1) / (float)w, (bottom + 1) / (float)h, center / w,
            left < edge, top < edge, right >= w - edge, bottom >= h - edge);
    }

    /// <summary>
    /// Opaque pixels that belong to a region at least 1 % the size of the largest one: specks and leftover background bits are dropped,
    /// separate parts of the character (a floating accessory, a weapon held apart, a tail tip) are kept. <paramref name="count"/> = all
    /// opaque pixels.
    /// </summary>
    private static bool[] Significant(AlphaMask alpha, byte threshold, out long count)
    {
        int w = alpha.Width, h = alpha.Height, n = w * h;
        var label = new int[n];
        var sizes = new List<int> { 0 };
        var stack = new Stack<int>();
        count = 0;
        for (var start = 0; start < n; start++)
        {
            if (label[start] != 0 || alpha.Values[start] < threshold)
                continue;
            var id = sizes.Count;
            var size = 0;
            label[start] = id;
            stack.Push(start);
            while (stack.Count > 0)
            {
                var i = stack.Pop();
                size++;
                int x = i % w, y = i / w;
                if (x > 0) Visit(i - 1);
                if (x < w - 1) Visit(i + 1);
                if (y > 0) Visit(i - w);
                if (y < h - 1) Visit(i + w);
            }

            sizes.Add(size);
            count += size;

            void Visit(int j)
            {
                if (label[j] == 0 && alpha.Values[j] >= threshold)
                {
                    label[j] = id;
                    stack.Push(j);
                }
            }
        }

        var largest = sizes.Max();
        var minimum = Math.Max(2, largest / 100);
        var keep = new bool[n];
        for (var i = 0; i < n; i++)
            keep[i] = label[i] != 0 && sizes[label[i]] >= minimum;
        return keep;
    }

    // Per-pixel background colour estimate (3 floats per pixel): a wide blur of the colours weighted by "how much background" (1 − α).
    private static float[] BackgroundEstimate(PixelImage packed, AlphaMask mask, int radius)
    {
        int w = packed.Width, h = packed.Height, n = w * h;
        var weight = new float[n];
        var sums = new float[3][];
        for (var c = 0; c < 3; c++)
            sums[c] = new float[n];
        for (var i = 0; i < n; i++)
        {
            var b = 1f - mask.Values[i] / 255f;
            b = b > 0.9f ? 1f : b * b; // trust clear background most
            weight[i] = b;
            for (var c = 0; c < 3; c++)
                sums[c][i] = packed.Pixels[i * 4 + c] * b;
        }

        weight = BoxV(BoxH(weight, w, h, radius), w, h, radius);
        for (var c = 0; c < 3; c++)
            sums[c] = BoxV(BoxH(sums[c], w, h, radius), w, h, radius);

        var result = new float[n * 3];
        for (var i = 0; i < n; i++)
        for (var c = 0; c < 3; c++)
            result[i * 3 + c] = weight[i] > 1e-4f ? sums[c][i] / weight[i] : packed.Pixels[i * 4 + c];
        return result;
    }

    private static float[] BoxH(float[] src, int w, int h, int r)
    {
        var dst = new float[src.Length];
        for (var y = 0; y < h; y++)
        {
            var row = y * w;
            double acc = 0;
            var count = 0;
            for (var x = 0; x <= Math.Min(r, w - 1); x++)
            {
                acc += src[row + x];
                count++;
            }

            for (var x = 0; x < w; x++)
            {
                dst[row + x] = (float)(acc / count);
                var add = x + r + 1;
                var remove = x - r;
                if (add < w)
                {
                    acc += src[row + add];
                    count++;
                }

                if (remove >= 0)
                {
                    acc -= src[row + remove];
                    count--;
                }
            }
        }

        return dst;
    }

    private static float[] BoxV(float[] src, int w, int h, int r)
    {
        var dst = new float[src.Length];
        for (var x = 0; x < w; x++)
        {
            double acc = 0;
            var count = 0;
            for (var y = 0; y <= Math.Min(r, h - 1); y++)
            {
                acc += src[y * w + x];
                count++;
            }

            for (var y = 0; y < h; y++)
            {
                dst[y * w + x] = (float)(acc / count);
                var add = y + r + 1;
                var remove = y - r;
                if (add < h)
                {
                    acc += src[add * w + x];
                    count++;
                }

                if (remove >= 0)
                {
                    acc -= src[remove * w + x];
                    count--;
                }
            }
        }

        return dst;
    }
}
