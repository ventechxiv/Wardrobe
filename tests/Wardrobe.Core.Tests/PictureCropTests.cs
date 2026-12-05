using System.Numerics;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Outfits;
using Xunit;

namespace Wardrobe.Core.Tests;

public sealed class PictureCropTests
{
    private const float Eps = 1e-4f;

    private static void Near(float expected, float actual, float eps = Eps) => Assert.InRange(actual, expected - eps, expected + eps);

    private static float PixelRatio(CropRect r, float w, float h) => r.Width * w / (r.Height * h);

    private static void Inside(CropRect r)
    {
        Assert.InRange(r.X, -Eps, 1);
        Assert.InRange(r.Y, -Eps, 1);
        Assert.InRange(r.Right, 0, 1 + Eps);
        Assert.InRange(r.Bottom, 0, 1 + Eps);
        Assert.True(r.Width > 0 && r.Height > 0);
    }

    [Fact]
    public void Wardrobe_card_shape_comes_from_the_gallery()
    {
        Assert.Equal(GalleryLayout.CardAspect, PictureCrop.Ratio(PictureAspect.WardrobeCard, false, 1920, 1080));
        Assert.Equal(1 / GalleryLayout.CardAspect, PictureCrop.Ratio(PictureAspect.WardrobeCard, true, 1920, 1080));
        Assert.Equal(PictureAspect.WardrobeCard, PictureCrop.Presets[0]); // the default
    }

    [Theory]
    [InlineData(PictureAspect.Freeform, false, null)]
    [InlineData(PictureAspect.Original, false, 1920f / 1080f)]
    [InlineData(PictureAspect.Original, true, 1920f / 1080f)] // cannot be turned
    [InlineData(PictureAspect.Portrait3x4, false, 0.75f)]
    [InlineData(PictureAspect.Portrait2x3, false, 2f / 3f)]
    [InlineData(PictureAspect.Portrait4x5, false, 0.8f)]
    [InlineData(PictureAspect.Portrait4x5, true, 1.25f)]
    [InlineData(PictureAspect.Square, true, 1f)]
    [InlineData(PictureAspect.Landscape16x9, false, 16f / 9f)]
    [InlineData(PictureAspect.Landscape16x9, true, 9f / 16f)]
    public void Presets_have_their_shapes(PictureAspect aspect, bool swapped, float? ratio)
    {
        var r = PictureCrop.Ratio(aspect, swapped, 1920, 1080);
        if (ratio is null)
            Assert.Null(r);
        else
            Near(ratio.Value, r!.Value);
    }

    [Theory]
    [InlineData(1920, 1080)] // landscape
    [InlineData(1080, 1920)] // portrait GPose
    [InlineData(5120, 1440)] // ultrawide
    [InlineData(7680, 4320)] // 8K
    public void Default_crop_is_the_largest_centred_one_with_the_shape(int w, int h)
    {
        var r = PictureCrop.Default(GalleryLayout.CardAspect, w, h);
        Inside(r);
        Near(GalleryLayout.CardAspect, PixelRatio(r, w, h), 1e-3f);
        Assert.True(Math.Abs(r.Width - 1) < Eps || Math.Abs(r.Height - 1) < Eps); // touches two sides
        Near(0.5f, r.Center.X);
        Near(0.5f, r.Center.Y);
        Assert.Equal(CropRect.Full, PictureCrop.Default(null, w, h));
    }

    [Fact]
    public void Corner_drag_keeps_the_shape_and_the_opposite_corner()
    {
        const float w = 1920, h = 1080;
        var start = PictureCrop.Default(0.75f, w, h);
        var dragged = PictureCrop.Drag(start, CropHandle.BottomRight, new Vector2(-0.1f, -0.02f), 0.75f, w, h);
        Near(start.X, dragged.X);
        Near(start.Y, dragged.Y);
        Assert.True(dragged.Width < start.Width);
        Near(0.75f, PixelRatio(dragged, w, h), 1e-3f);

        var top = PictureCrop.Drag(dragged, CropHandle.TopLeft, new Vector2(0.05f, 0.3f), 0.75f, w, h);
        Near(dragged.Right, top.Right);
        Near(dragged.Bottom, top.Bottom);
        Near(0.75f, PixelRatio(top, w, h), 1e-3f);
    }

    [Fact]
    public void Dragging_never_leaves_the_picture_or_collapses_the_crop()
    {
        const float w = 1000, h = 800;
        var start = new CropRect(0.4f, 0.4f, 0.2f, 0.2f);
        foreach (CropHandle handle in Enum.GetValues<CropHandle>())
        foreach (var d in new[] { new Vector2(5, 5), new Vector2(-5, -5), new Vector2(5, -5), new Vector2(-5, 5), new Vector2(0.3f, -0.9f) })
        foreach (var ratio in new float?[] { null, 0.75f, 16f / 9f })
        {
            var r = PictureCrop.Drag(start, handle, d, ratio, w, h);
            Inside(r);
            Assert.True(r.Width * w >= PictureCrop.MinPixels - 0.01f, $"{handle} {d} {ratio}: width {r.Width * w}");
            Assert.True(r.Height * h >= PictureCrop.MinPixels - 0.01f, $"{handle} {d} {ratio}: height {r.Height * h}");
            if (ratio is { } k && handle is not (CropHandle.None or CropHandle.Move))
                Near(k, PixelRatio(r, w, h), 2e-3f);
        }
    }

    [Fact]
    public void Freeform_edges_move_only_their_side_and_move_keeps_the_size()
    {
        var start = new CropRect(0.2f, 0.2f, 0.4f, 0.4f);
        var right = PictureCrop.Drag(start, CropHandle.Right, new Vector2(0.1f, 0.3f), null, 100, 100);
        Assert.Equal(new CropRect(0.2f, 0.2f, 0.5f, 0.4f), Round(right));
        var moved = PictureCrop.Drag(start, CropHandle.Move, new Vector2(0.9f, -0.1f), null, 100, 100);
        Assert.Equal(new CropRect(0.6f, 0.1f, 0.4f, 0.4f), Round(moved));
    }

    [Fact]
    public void Fit_gives_a_new_shape_around_the_same_centre()
    {
        var start = new CropRect(0.3f, 0.3f, 0.2f, 0.4f);
        var r = PictureCrop.Fit(start, 1f, 1000, 1000);
        Near(1, PixelRatio(r, 1000, 1000), 1e-3f);
        Near(start.Center.X, r.Center.X);
        Near(start.Center.Y, r.Center.Y);
        Inside(PictureCrop.Fit(new CropRect(0.95f, 0.95f, 0.05f, 0.05f), 16f / 9f, 1000, 1000));
    }

    [Fact]
    public void Clamp_repairs_invalid_crops()
    {
        Inside(PictureCrop.Clamp(new CropRect(-1, 2, 0, float.NaN), 500, 500));
        var r = PictureCrop.Clamp(new CropRect(0.9f, 0.9f, 0.5f, 0.5f), 1000, 1000);
        Assert.Equal(new CropRect(0.5f, 0.5f, 0.5f, 0.5f), Round(r));
    }

    [Theory]
    [MemberData(nameof(AllTransforms))]
    public void Source_and_display_mapping_are_inverse(int rotation, bool flipH, bool flipV)
    {
        foreach (var p in new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(0.25f, 0.75f), new Vector2(0.6f, 0.1f) })
        {
            var back = PictureCrop.ToDisplay(PictureCrop.ToSource(p, rotation, flipH, flipV), rotation, flipH, flipV);
            Near(p.X, back.X);
            Near(p.Y, back.Y);
        }

        // Turning and back keeps the crop covering the same part of the picture.
        var crop = new CropRect(0.1f, 0.2f, 0.3f, 0.5f);
        var turned = PictureCrop.Retransform(crop, (0, false, false), (rotation, flipH, flipV));
        var again = PictureCrop.Retransform(turned, (rotation, flipH, flipV), (0, false, false));
        Assert.Equal(Round(crop), Round(again));
    }

    public static TheoryData<int, bool, bool> AllTransforms()
    {
        var data = new TheoryData<int, bool, bool>();
        for (var r = 0; r < 4; r++)
        foreach (var h in new[] { false, true })
        foreach (var v in new[] { false, true })
            data.Add(r, h, v);
        return data;
    }

    [Fact]
    public void Turned_crops_map_to_the_right_part_of_the_original()
    {
        // Turned right: the shown top-left corner is the original's bottom-left.
        Assert.Equal(new Vector2(0, 1), PictureCrop.ToSource(Vector2.Zero, 1, false, false));
        // The left half of a picture turned right is the original's bottom half.
        Assert.Equal(new CropRect(0, 0.5f, 1, 0.5f), Round(PictureCrop.SourceRect(new CropRect(0, 0, 0.5f, 1), 1, false, false)));
        // Mirrored: the left half is the original's right half.
        Assert.Equal(new CropRect(0.5f, 0, 0.5f, 1), Round(PictureCrop.SourceRect(new CropRect(0, 0, 0.5f, 1), 0, true, false)));
        Assert.Equal((1080, 1920), PictureCrop.DisplaySize(1920, 1080, 3));
        Assert.Equal((1920, 1080), PictureCrop.DisplaySize(1920, 1080, -2));
    }

    [Fact]
    public void Output_keeps_small_crops_and_shrinks_large_ones()
    {
        Assert.Equal((900, 1200), PictureCrop.OutputSize(900, 1200));
        Assert.Equal((1200, 1600), PictureCrop.OutputSize(3000, 4000));
        Assert.Equal((1600, 450), PictureCrop.OutputSize(5120, 1440));
        Assert.Equal((1, 1), PictureCrop.OutputSize(0, -3));
    }

    [Fact]
    public void Hit_test_finds_corners_edges_and_inside()
    {
        var crop = new CropRect(0.2f, 0.2f, 0.6f, 0.6f);
        var grab = new Vector2(0.02f);
        Assert.Equal(CropHandle.TopLeft, PictureCrop.HitTest(crop, new Vector2(0.21f, 0.19f), grab));
        Assert.Equal(CropHandle.BottomRight, PictureCrop.HitTest(crop, new Vector2(0.8f, 0.8f), grab));
        Assert.Equal(CropHandle.Right, PictureCrop.HitTest(crop, new Vector2(0.81f, 0.5f), grab));
        Assert.Equal(CropHandle.Top, PictureCrop.HitTest(crop, new Vector2(0.5f, 0.2f), grab));
        Assert.Equal(CropHandle.Move, PictureCrop.HitTest(crop, new Vector2(0.5f, 0.5f), grab));
        Assert.Equal(CropHandle.None, PictureCrop.HitTest(crop, new Vector2(0.05f, 0.5f), grab));
    }

    [Fact]
    public void Identity_is_whole_unturned_unmirrored()
    {
        Assert.True(PictureCrop.IsIdentity(CropRect.Full, 0, false, false));
        Assert.False(PictureCrop.IsIdentity(CropRect.Full, 2, false, false));
        Assert.False(PictureCrop.IsIdentity(CropRect.Full, 0, true, false));
        Assert.False(PictureCrop.IsIdentity(new CropRect(0, 0, 0.9f, 1), 0, false, false));
    }

    private static CropRect Round(CropRect r)
        => new(MathF.Round(r.X, 3), MathF.Round(r.Y, 3), MathF.Round(r.Width, 3), MathF.Round(r.Height, 3));
}

public sealed class PixelOpsTests
{
    // A 3 × 2 picture whose pixels are numbered 0..5 (row by row) in every channel.
    private static PixelImage Numbered(int w = 3, int h = 2, int stride = 0)
    {
        stride = stride == 0 ? w * 4 : stride;
        var bytes = new byte[stride * h];
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
            for (var c = 0; c < 4; c++)
                bytes[y * stride + x * 4 + c] = (byte)(y * w + x);
        return new PixelImage(w, h, stride, bytes);
    }

    private static int[] Ids(PixelImage p) => Enumerable.Range(0, p.Width * p.Height).Select(i => (int)p.Pixels[i * 4]).ToArray();

    [Theory]
    [InlineData(0, false, false, 3, 2, new[] { 0, 1, 2, 3, 4, 5 })]
    [InlineData(1, false, false, 2, 3, new[] { 3, 0, 4, 1, 5, 2 })] // turned right
    [InlineData(2, false, false, 3, 2, new[] { 5, 4, 3, 2, 1, 0 })]
    [InlineData(3, false, false, 2, 3, new[] { 2, 5, 1, 4, 0, 3 })] // turned left
    [InlineData(0, true, false, 3, 2, new[] { 2, 1, 0, 5, 4, 3 })]
    [InlineData(0, false, true, 3, 2, new[] { 3, 4, 5, 0, 1, 2 })]
    [InlineData(1, true, false, 2, 3, new[] { 0, 3, 1, 4, 2, 5 })] // turned right, then mirrored as seen
    public void Transform_turns_and_mirrors(int rotation, bool flipH, bool flipV, int w, int h, int[] expected)
    {
        var result = PixelOps.Transform(Numbered(), rotation, flipH, flipV);
        Assert.Equal((w, h), (result.Width, result.Height));
        Assert.Equal(expected, Ids(result));
    }

    [Theory]
    [MemberData(nameof(PictureCropTests.AllTransforms), MemberType = typeof(PictureCropTests))]
    public void Transform_agrees_with_the_editor_mapping(int rotation, bool flipH, bool flipV)
    {
        var source = Numbered(4, 3);
        var result = PixelOps.Transform(source, rotation, flipH, flipV);
        for (var y = 0; y < result.Height; y++)
        for (var x = 0; x < result.Width; x++)
        {
            // The centre of each shown pixel maps to the centre of the source pixel it came from.
            var s = PictureCrop.ToSource(new Vector2((x + 0.5f) / result.Width, (y + 0.5f) / result.Height), rotation, flipH, flipV);
            var expected = (int)(s.Y * source.Height) * source.Width + (int)(s.X * source.Width);
            Assert.Equal(expected, result.Pixels[(y * result.Width + x) * 4]);
        }
    }

    [Fact]
    public void Row_padding_is_respected()
    {
        var padded = Numbered(3, 2, stride: 16);
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, Ids(PixelOps.Transform(padded, 0, false, false)));
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, Ids(PixelOps.Pack(padded)));
        Assert.Throws<ArgumentException>(() => PixelOps.Transform(new PixelImage(3, 2, 12, new byte[10]), 0, false, false));
    }

    [Fact]
    public void Resize_averages_the_covered_pixels()
    {
        // 4 × 2: left half 0, right half 200 → 2 × 1: 0 and 200.
        var bytes = new byte[4 * 2 * 4];
        for (var y = 0; y < 2; y++)
        for (var x = 2; x < 4; x++)
            for (var c = 0; c < 4; c++)
                bytes[(y * 4 + x) * 4 + c] = 200;
        var small = PixelOps.Resize(PixelImage.Tight(4, 2, bytes), 2, 1);
        Assert.Equal((2, 1), (small.Width, small.Height));
        Assert.Equal(new byte[] { 0, 0, 0, 0, 200, 200, 200, 200 }, small.Pixels);

        // 3 → 2 wide: the middle pixel is split between both.
        var row = PixelImage.Tight(3, 1, [0, 0, 0, 0, 90, 90, 90, 90, 180, 180, 180, 180]);
        Assert.Equal(new byte[] { 30, 30, 30, 30, 150, 150, 150, 150 }, PixelOps.Resize(row, 2, 1).Pixels);

        // Never enlarges.
        Assert.Equal((3, 1), (PixelOps.Resize(row, 30, 10).Width, PixelOps.Resize(row, 30, 10).Height));
    }
}
