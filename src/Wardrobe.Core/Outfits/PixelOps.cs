namespace Wardrobe.Core.Outfits;

/// <summary>A 4-bytes-per-pixel picture in memory (BGRA or RGBA; the channel order is left as it is), rows <see cref="Stride"/> bytes apart.</summary>
public sealed record PixelImage(int Width, int Height, int Stride, byte[] Pixels)
{
    public static PixelImage Tight(int width, int height, byte[] pixels) => new(width, height, width * 4, pixels);
}

/// <summary>
/// Turning, mirroring and shrinking pictures in memory, for screenshot edits. Plain managed code on 4-byte pixels (no UI types,
/// so it can be tested); run it off the framework thread.
/// </summary>
public static class PixelOps
{
    /// <summary>
    /// The picture turned <paramref name="rotation"/> quarter turns clockwise, then mirrored as seen (the same order as
    /// <see cref="PictureCrop.ToSource"/>). Returns a tightly packed copy.
    /// </summary>
    public static PixelImage Transform(PixelImage image, int rotation, bool flipH, bool flipV)
    {
        Validate(image);
        var turns = PictureCrop.Turns(rotation);
        var (w, h) = PictureCrop.DisplaySize(image.Width, image.Height, turns);
        var output = new byte[w * h * 4];
        var src = image.Pixels;
        for (var y = 0; y < h; y++)
        {
            var v = flipV ? h - 1 - y : y;
            for (var x = 0; x < w; x++)
            {
                var u = flipH ? w - 1 - x : x;
                // Shown (u, v) comes from source (sx, sy); the inverse of the clockwise turns.
                var (sx, sy) = turns switch
                {
                    1 => (v, w - 1 - u),
                    2 => (w - 1 - u, h - 1 - v),
                    3 => (h - 1 - v, u),
                    _ => (u, v),
                };
                Buffer.BlockCopy(src, sy * image.Stride + sx * 4, output, (y * w + x) * 4, 4);
            }
        }

        return PixelImage.Tight(w, h, output);
    }

    /// <summary>
    /// Shrinks the picture to <paramref name="width"/> × <paramref name="height"/> by averaging every source pixel each output pixel
    /// covers (area filter: smooth, no shimmer). Pictures that already have that size are returned as they are (tightly packed).
    /// Never enlarges.
    /// </summary>
    public static PixelImage Resize(PixelImage image, int width, int height)
    {
        Validate(image);
        width = Math.Clamp(width, 1, image.Width);
        height = Math.Clamp(height, 1, image.Height);
        if (width == image.Width && height == image.Height)
            return image.Stride == width * 4 ? image : Pack(image);

        var output = new byte[width * height * 4];
        var sx = (double)image.Width / width;
        var sy = (double)image.Height / height;
        var src = image.Pixels;
        var sums = new double[4];
        for (var y = 0; y < height; y++)
        {
            var y0 = y * sy;
            var y1 = (y + 1) * sy;
            for (var x = 0; x < width; x++)
            {
                var x0 = x * sx;
                var x1 = (x + 1) * sx;
                Array.Clear(sums);
                double total = 0;
                for (var py = (int)y0; py < Math.Min(image.Height, (int)Math.Ceiling(y1)); py++)
                {
                    // How much of this source row lies inside the output pixel.
                    var wy = Math.Min(y1, py + 1) - Math.Max(y0, py);
                    if (wy <= 0)
                        continue;
                    var row = py * image.Stride;
                    for (var px = (int)x0; px < Math.Min(image.Width, (int)Math.Ceiling(x1)); px++)
                    {
                        var wx = Math.Min(x1, px + 1) - Math.Max(x0, px);
                        if (wx <= 0)
                            continue;
                        var weight = wx * wy;
                        var i = row + px * 4;
                        sums[0] += src[i] * weight;
                        sums[1] += src[i + 1] * weight;
                        sums[2] += src[i + 2] * weight;
                        sums[3] += src[i + 3] * weight;
                        total += weight;
                    }
                }

                var o = (y * width + x) * 4;
                for (var c = 0; c < 4; c++)
                    output[o + c] = (byte)Math.Clamp((int)Math.Round(sums[c] / total), 0, 255);
            }
        }

        return PixelImage.Tight(width, height, output);
    }

    /// <summary>
    /// <see cref="Resize"/> for pictures with transparency: colours are weighted by their alpha while averaging, so the see-through
    /// background's colour (often black) does not bleed into the edges as a dark halo.
    /// </summary>
    public static PixelImage ResizeTransparent(PixelImage image, int width, int height)
    {
        var packed = Pack(image);
        if (width >= packed.Width && height >= packed.Height)
            return packed;
        var pre = (byte[])packed.Pixels.Clone();
        for (var i = 0; i < pre.Length; i += 4)
        {
            var a = pre[i + 3];
            pre[i] = (byte)((pre[i] * a + 127) / 255);
            pre[i + 1] = (byte)((pre[i + 1] * a + 127) / 255);
            pre[i + 2] = (byte)((pre[i + 2] * a + 127) / 255);
        }

        var small = Resize(PixelImage.Tight(packed.Width, packed.Height, pre), width, height);
        var px = small.Pixels;
        for (var i = 0; i < px.Length; i += 4)
        {
            var a = px[i + 3];
            if (a == 0)
                continue;
            px[i] = (byte)Math.Min(255, (px[i] * 255 + a / 2) / a);
            px[i + 1] = (byte)Math.Min(255, (px[i + 1] * 255 + a / 2) / a);
            px[i + 2] = (byte)Math.Min(255, (px[i + 2] * 255 + a / 2) / a);
        }

        return small;
    }

    /// <summary>Copies the picture without row padding.</summary>
    public static PixelImage Pack(PixelImage image)
    {
        Validate(image);
        var output = new byte[image.Width * image.Height * 4];
        for (var y = 0; y < image.Height; y++)
            Buffer.BlockCopy(image.Pixels, y * image.Stride, output, y * image.Width * 4, image.Width * 4);
        return PixelImage.Tight(image.Width, image.Height, output);
    }

    private static void Validate(PixelImage image)
    {
        if (image.Width <= 0 || image.Height <= 0)
            throw new ArgumentException("The picture is empty.");
        if (image.Stride < image.Width * 4 || image.Pixels.Length < (long)image.Stride * (image.Height - 1) + image.Width * 4)
            throw new ArgumentException("The picture's pixel data is shorter than its size says.");
    }
}

public static class FrameCheck
{
    /// <summary>
    /// True when a captured frame is (nearly) all one dark colour — a black or not-yet-drawn frame. Samples a 32 × 32 grid of the
    /// colour channels (bytes 0–2 of each pixel), so it is cheap even for 8K frames.
    /// </summary>
    public static bool IsBlank(PixelImage image, int threshold = 8)
    {
        if (image.Width <= 0 || image.Height <= 0)
            return true;
        var max = 0;
        for (var gy = 0; gy < 32; gy++)
        for (var gx = 0; gx < 32; gx++)
        {
            var x = (int)((gx + 0.5) * image.Width / 32);
            var y = (int)((gy + 0.5) * image.Height / 32);
            var i = y * image.Stride + x * 4;
            if (i + 2 >= image.Pixels.Length)
                continue;
            max = Math.Max(max, Math.Max(image.Pixels[i], Math.Max(image.Pixels[i + 1], image.Pixels[i + 2])));
            if (max > threshold)
                return false;
        }

        return true;
    }
}
