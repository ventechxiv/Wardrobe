using Wardrobe.Core.Outfits;

namespace Wardrobe.Core.Imaging;

/// <summary>A rectangle as fractions (0–1) of a picture's width and height.</summary>
public readonly record struct NormalRect(float X, float Y, float Width, float Height)
{
    public PixelRect ToPixels(int width, int height)
        => new((int)(X * width), (int)(Y * height), Math.Max(1, (int)(Width * width)), Math.Max(1, (int)(Height * height)));
}

/// <summary>A rectangle in pixels.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public PixelRect Clip(int width, int height)
    {
        var x = Math.Clamp(X, 0, width - 1);
        var y = Math.Clamp(Y, 0, height - 1);
        return new PixelRect(x, y, Math.Clamp(Right, x + 1, width) - x, Math.Clamp(Bottom, y + 1, height) - y);
    }

    public PixelRect Grow(float fx, float fy)
    {
        var dx = (int)(Width * fx);
        var dy = (int)(Height * fy);
        return new PixelRect(X - dx, Y - dy, Width + 2 * dx, Height + 2 * dy);
    }
}

/// <summary>
/// Finds the character in a screenshot with the segmentation model, tuned on real FFXIV screenshots (tested 2026-12-06 on the user's
/// saved outfit pictures):
/// <list type="bullet">
/// <item>Wide scenes (21:9, the character small in the middle) are cut to the region around the character first, because the model
/// works on a 1024 × 1024 copy and a small character disappears in it. In game the player's on-screen position is the hint; without one,
/// the middle of the picture (the game's camera centres on the player).</item>
/// <item>A second, closer pass when the character is still small in the region, so hair strands, ears and tails get the model's full
/// resolution.</item>
/// <item>Only the character nearest the hint (or the middle) is kept, with anything attached or right next to it (tails, held weapons,
/// floating accessories); other people and stray background bits the model picked up are dropped.</item>
/// </list>
/// Never changes the picture; returns a mask the size of the picture.
/// </summary>
public static class CharacterCutout
{
    /// <param name="hint">Where the character roughly is (e.g. from the game's player position), or null.</param>
    public static async Task<AlphaMask> FindAsync(ISegmenter segmenter, PixelImage image, PixelRect? hint = null, IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        int w = image.Width, h = image.Height;
        // First look at the whole picture (or the hinted region): in tests this keeps background out best. Only when it finds nobody
        // (a small character in a wide scene) is the middle square tried.
        var region = hint is { } r ? Portrait(r.Grow(0.35f, 0.15f), w, h) : new PixelRect(0, 0, w, h);
        progress?.Report("Finding the character…");
        var full = new AlphaMask(w, h, new byte[w * h]);
        Paste(full, await segmenter.SegmentAsync(Crop(image, region), ct).ConfigureAwait(false), region);
        var focus = hint is { } f ? (f.X + f.Width / 2, f.Y + f.Height / 2) : (w / 2, h / 2);

        if (MainBox(full, focus) is null && hint is null && w > h * 1.25f)
        {
            region = new PixelRect((w - h) / 2, 0, h, h).Clip(w, h);
            Array.Clear(full.Values);
            Paste(full, await segmenter.SegmentAsync(Crop(image, region), ct).ConfigureAwait(false), region);
        }

        if (MainBox(full, focus) is { } box && (box.Height < region.Height * 0.7f || box.Width < region.Width * 0.25f))
        {
            // Closer look: the character is small in the region.
            var close = Portrait(box.Grow(0.12f, 0.08f), w, h);
            if (close.Width * close.Height < region.Width * region.Height * 0.7f)
            {
                progress?.Report("Refining the edges…");
                var mask2 = await segmenter.SegmentAsync(Crop(image, close), ct).ConfigureAwait(false);
                // The closer pass sharpens edges but can also take in background the wider pass rightly left out (a fence behind the
                // character); it is only trusted near what the first pass found.
                var gate = Near(full, Math.Max(3, box.Height / 40));
                Array.Clear(full.Values);
                Paste(full, mask2, close);
                for (var i = 0; i < full.Values.Length; i++)
                    full.Values[i] = Math.Min(full.Values[i], gate.Values[i]);
            }
        }

        return KeepMain(full, focus);
    }

    /// <summary>
    /// Keeps the character the focus point belongs to (or the biggest one near it) and everything touching or right next to it; clears
    /// other regions. Soft edge pixels next to the kept character stay as they are.
    /// </summary>
    public static AlphaMask KeepMain(AlphaMask mask, (int X, int Y) focus, byte threshold = 64)
    {
        var (labels, boxes, sizes) = Label(mask, threshold);
        if (sizes.Count <= 1)
            return mask;
        var main = PickMain(boxes, sizes, focus);
        var zone = boxes[main].Grow(0.08f, 0.04f);
        var keepIds = new HashSet<int> { main };
        for (var id = 1; id < sizes.Count; id++)
            if (id != main && Overlaps(boxes[id], zone) && sizes[id] < sizes[main])
                keepIds.Add(id);

        var keepZone = keepIds.Select(i => boxes[i]).Aggregate(Union).Grow(0.02f, 0.02f);
        var values = (byte[])mask.Values.Clone();
        for (var y = 0; y < mask.Height; y++)
        for (var x = 0; x < mask.Width; x++)
        {
            var i = y * mask.Width + x;
            var l = labels[i];
            if (l != 0 ? !keepIds.Contains(l) : !Inside(keepZone, x, y))
                values[i] = 0;
        }

        return mask with { Values = values };
    }

    // 255 on and around the mask's character pixels (within about radius), fading out beyond.
    private static AlphaMask Near(AlphaMask mask, int radius)
    {
        var on = mask with { Values = mask.Values.Select(v => v >= 32 ? (byte)255 : (byte)0).ToArray() };
        var spread = MaskOps.Blur(on, radius);
        return spread with { Values = spread.Values.Select(v => (byte)Math.Min(255, v * 4)).ToArray() };
    }

    private static PixelRect? MainBox(AlphaMask mask, (int X, int Y) focus)
    {
        var (_, boxes, sizes) = Label(mask, 64);
        if (sizes.Count <= 1)
            return null;
        var main = PickMain(boxes, sizes, focus);
        return sizes[main] < Math.Max(64, mask.Width * mask.Height / 400) ? null : boxes[main];
    }

    // The region containing the focus point, else the biggest one whose box is nearest the focus (size matters more than distance).
    private static int PickMain(List<PixelRect> boxes, List<int> sizes, (int X, int Y) focus)
    {
        var best = 1;
        var bestScore = double.MinValue;
        var largest = sizes.Max();
        for (var id = 1; id < sizes.Count; id++)
        {
            if (sizes[id] < largest / 50)
                continue;
            var b = boxes[id];
            var dx = Math.Max(0, Math.Max(b.X - focus.X, focus.X - b.Right));
            var dy = Math.Max(0, Math.Max(b.Y - focus.Y, focus.Y - b.Bottom));
            var distance = Math.Sqrt(dx * dx + dy * dy) / Math.Max(1, b.Height);
            var score = Math.Log(sizes[id]) - distance * 3;
            if (score > bestScore)
            {
                bestScore = score;
                best = id;
            }
        }

        return best;
    }

    private static (int[] Labels, List<PixelRect> Boxes, List<int> Sizes) Label(AlphaMask mask, byte threshold)
    {
        int w = mask.Width, h = mask.Height;
        var labels = new int[w * h];
        var boxes = new List<PixelRect> { default };
        var sizes = new List<int> { 0 };
        var stack = new Stack<int>();
        for (var start = 0; start < labels.Length; start++)
        {
            if (labels[start] != 0 || mask.Values[start] < threshold)
                continue;
            var id = sizes.Count;
            int minX = w, minY = h, maxX = 0, maxY = 0, size = 0;
            labels[start] = id;
            stack.Push(start);
            while (stack.Count > 0)
            {
                var i = stack.Pop();
                int x = i % w, y = i / w;
                size++;
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
                if (x > 0) Visit(i - 1);
                if (x < w - 1) Visit(i + 1);
                if (y > 0) Visit(i - w);
                if (y < h - 1) Visit(i + w);
            }

            sizes.Add(size);
            boxes.Add(new PixelRect(minX, minY, maxX - minX + 1, maxY - minY + 1));

            void Visit(int j)
            {
                if (labels[j] == 0 && mask.Values[j] >= threshold)
                {
                    labels[j] = id;
                    stack.Push(j);
                }
            }
        }

        return (labels, boxes, sizes);
    }

    // At least as wide as 0.75 × its height (the model sees a square; a sliver wastes it), clipped to the picture.
    private static PixelRect Portrait(PixelRect r, int w, int h)
    {
        var minWidth = (int)(r.Height * 0.75f);
        if (r.Width < minWidth)
            r = new PixelRect(r.X - (minWidth - r.Width) / 2, r.Y, minWidth, r.Height);
        return r.Clip(w, h);
    }

    private static bool Overlaps(PixelRect a, PixelRect b) => a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;

    private static bool Inside(PixelRect r, int x, int y) => x >= r.X && x < r.Right && y >= r.Y && y < r.Bottom;

    private static PixelRect Union(PixelRect a, PixelRect b)
    {
        var x = Math.Min(a.X, b.X);
        var y = Math.Min(a.Y, b.Y);
        return new PixelRect(x, y, Math.Max(a.Right, b.Right) - x, Math.Max(a.Bottom, b.Bottom) - y);
    }

    public static PixelImage Crop(PixelImage image, PixelRect r)
    {
        var px = new byte[r.Width * r.Height * 4];
        for (var y = 0; y < r.Height; y++)
            Buffer.BlockCopy(image.Pixels, (r.Y + y) * image.Stride + r.X * 4, px, y * r.Width * 4, r.Width * 4);
        return PixelImage.Tight(r.Width, r.Height, px);
    }

    private static void Paste(AlphaMask target, AlphaMask part, PixelRect at)
    {
        for (var y = 0; y < part.Height; y++)
            Buffer.BlockCopy(part.Values, y * part.Width, target.Values, (at.Y + y) * target.Width + at.X, part.Width);
    }
}
