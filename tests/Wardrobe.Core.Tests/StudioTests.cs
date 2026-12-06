using System.Numerics;
using Wardrobe.Contracts.Imports;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Imaging;
using Wardrobe.Core.Outfits;
using Wardrobe.Core.Studio;

namespace Wardrobe.Core.Tests;

/// <summary>Background removal maths (masks, cutout, measuring), the segmentation model's input/output mapping, Studio framing and presets.</summary>
public sealed class StudioTests
{
    // A 100 × 200 mask with a "character": body 40..60 × 40..190, a tail sticking out to the right at rows 120..130 up to x 90,
    // and two ears above the head at rows 20..40.
    private static AlphaMask Character()
    {
        var m = new byte[100 * 200];
        void Fill(int x0, int y0, int x1, int y1)
        {
            for (var y = y0; y < y1; y++)
            for (var x = x0; x < x1; x++)
                m[y * 100 + x] = 255;
        }

        Fill(40, 40, 60, 190);
        Fill(60, 120, 90, 130);
        Fill(40, 20, 45, 40);
        Fill(55, 20, 60, 40);
        m[5 * 100 + 5] = 255; // a stray speck
        return new AlphaMask(100, 200, m);
    }

    [Fact]
    public void Measure_keeps_ears_and_tails_and_ignores_specks()
    {
        var box = MaskOps.Measure(Character())!;
        Assert.Equal(0.40f, box.Left, 3);
        Assert.Equal(0.90f, box.Right, 3); // the tail
        Assert.Equal(0.10f, box.Top, 3);   // the ears
        Assert.Equal(0.95f, box.Bottom, 3);
        Assert.InRange(box.CenterX, 0.48f, 0.53f); // the body, not pulled to the tail
        Assert.False(box.CutBottom || box.CutTop || box.CutLeft || box.CutRight);
    }

    [Fact]
    public void Measure_is_null_without_transparency()
    {
        Assert.Null(MaskOps.Measure(new AlphaMask(10, 10, Enumerable.Repeat((byte)255, 100).ToArray())));
        Assert.Null(MaskOps.Measure(new AlphaMask(10, 10, new byte[100])));
    }

    [Fact]
    public void Measure_flags_a_character_cut_by_the_picture_edge()
    {
        var m = new byte[50 * 50];
        for (var y = 10; y < 50; y++)
        for (var x = 20; x < 30; x++)
            m[y * 50 + x] = 255;
        Assert.True(MaskOps.Measure(new AlphaMask(50, 50, m))!.CutBottom);
    }

    [Fact]
    public void Sensitivity_moves_uncertain_edges_and_feather_softens()
    {
        var mask = new AlphaMask(3, 1, [64, 128, 200]);
        var keepMore = MaskOps.Refine(mask, 0.9f, 0);
        var keepLess = MaskOps.Refine(mask, 0.1f, 0);
        var same = MaskOps.Refine(mask, 0.5f, 0);
        Assert.True(same.Values[0] < mask.Values[0] && same.Values[2] > mask.Values[2]); // the default ramp sharpens
        Assert.True(keepMore.Values[0] > mask.Values[0]);
        Assert.True(keepLess.Values[2] < mask.Values[2]);

        var hard = new AlphaMask(20, 1, Enumerable.Range(0, 20).Select(i => (byte)(i < 10 ? 0 : 255)).ToArray());
        var soft = MaskOps.Refine(hard, 0.5f, 3);
        Assert.InRange(soft.Values[10], 100, 254);
        Assert.InRange(soft.Values[9], 1, 160);
    }

    [Fact]
    public void Cutout_has_real_alpha_and_removes_background_colour_from_edges()
    {
        // Green background, white character; the half-transparent edge pixel is the 50/50 mix a camera would record.
        const int w = 40, h = 1;
        var px = new byte[w * 4];
        var alpha = new byte[w];
        for (var x = 0; x < w; x++)
        {
            alpha[x] = x < 20 ? (byte)0 : x == 20 ? (byte)128 : (byte)255;
            var (b, g, r) = x < 20 ? (0, 200, 0) : x == 20 ? (128, 228, 128) : (255, 255, 255);
            px[x * 4] = (byte)b;
            px[x * 4 + 1] = (byte)g;
            px[x * 4 + 2] = (byte)r;
            px[x * 4 + 3] = 255;
        }

        var image = PixelImage.Tight(w, h, px);
        var mask = new AlphaMask(w, h, alpha);
        var raw = MaskOps.Cutout(image, mask, false);
        var clean = MaskOps.Cutout(image, mask, true);
        Assert.Equal(0, raw.Pixels[3]);
        Assert.Equal(128, raw.Pixels[20 * 4 + 3]);
        Assert.Equal(255, raw.Pixels[30 * 4 + 3]);
        // The edge pixel's green tint is (mostly) gone after clean-up: blue and red rise towards white.
        Assert.True(clean.Pixels[20 * 4] > raw.Pixels[20 * 4] + 60);
        Assert.InRange(clean.Pixels[20 * 4 + 1], 200, 255);
    }

    [Fact]
    public void Grey_mask_round_trips()
    {
        var mask = Character();
        Assert.Equal(mask.Values, MaskOps.FromGrey(MaskOps.ToGrey(mask)).Values);
    }

    [Fact]
    public void Model_input_letterboxes_and_output_maps_back()
    {
        // A tall 100 × 200 picture: red on the left half, blue on the right.
        var px = new byte[100 * 200 * 4];
        for (var y = 0; y < 200; y++)
        for (var x = 0; x < 100; x++)
        {
            var i = (y * 100 + x) * 4;
            if (x < 50) px[i + 2] = 255; else px[i] = 255;
            px[i + 3] = 255;
        }

        var (tensor, box) = IsnetModel.Prepare(PixelImage.Tight(100, 200, px));
        Assert.Equal(3 * 1024 * 1024, tensor.Length);
        Assert.Equal((512, 1024, 256, 0), (box.Width, box.Height, box.PadX, box.PadY));
        const int plane = 1024 * 1024;
        Assert.Equal(0f, tensor[500 * 1024 + 100]);                // padding
        Assert.Equal(1f, tensor[500 * 1024 + 300], 2);             // R, left half
        Assert.Equal(1f, tensor[2 * plane + 500 * 1024 + 700], 2); // B, right half

        // An output that marks the right half of the letterboxed picture maps to the right half of the original.
        var output = new float[plane];
        for (var y = 0; y < 1024; y++)
        for (var x = 512; x < 1024; x++)
            output[y * 1024 + x] = 1f;
        var mask = IsnetModel.ToMask(output, box, 100, 200);
        Assert.Equal(0, mask[10, 100]);
        Assert.Equal(255, mask[90, 100]);
    }

    private static StudioPreset Preset(StudioFraming f = StudioFraming.FullBody, StudioScaling s = StudioScaling.Uniform)
        => StudioService.BuiltIn[0] with { Framing = f, Scaling = s, PadTop = 0.1f, PadBottom = 0.1f, PadSide = 0.05f };

    [Fact]
    public void Full_body_stands_on_the_baseline_centred_without_stretching()
    {
        var picture = new Vector2(1000, 2000);
        var box = new CharacterBox(0.40f, 0.20f, 0.60f, 0.90f, 0.5f);
        var card = new Vector2(200, 300);
        var p = StudioLayout.Place(picture, box, card, Preset());

        Assert.True(p.Framed);
        Assert.Equal(300 * 0.9f, p.CharacterMax.Y, 2);       // feet on the baseline
        Assert.Equal(300 * 0.1f, p.CharacterMin.Y, 2);       // fills the height between the paddings
        Assert.Equal(100f, (p.CharacterMin.X + p.CharacterMax.X) / 2, 2);
        var size = p.Max - p.Min;
        Assert.Equal(picture.X / picture.Y, size.X / size.Y, 3); // uniform scale
        Assert.Empty(p.Warnings);
    }

    [Fact]
    public void Wide_characters_are_shrunk_so_tails_and_ears_stay_on_the_card()
    {
        var p = StudioLayout.Place(new Vector2(1000, 1000), new CharacterBox(0.0f, 0.3f, 0.9f, 0.9f, 0.45f), new Vector2(100, 300), Preset());
        Assert.InRange(p.CharacterMax.X - p.CharacterMin.X, 0, 100 * 0.9f + 0.01f);
    }

    [Fact]
    public void Closer_framings_line_up_heads_and_scale_up()
    {
        var picture = new Vector2(1000, 2000);
        var box = new CharacterBox(0.4f, 0.2f, 0.6f, 0.9f, 0.5f);
        var card = new Vector2(200, 300);
        var full = StudioLayout.Place(picture, box, card, Preset());
        var upper = StudioLayout.Place(picture, box, card, Preset(StudioFraming.UpperBody));
        Assert.Equal(30f, upper.CharacterMin.Y, 2);
        Assert.True(upper.Max.X - upper.Min.X > (full.Max.X - full.Min.X) * 1.8f);
    }

    [Fact]
    public void Relative_scaling_keeps_a_shorter_character_shorter()
    {
        var picture = new Vector2(1000, 2000);
        var card = new Vector2(200, 300);
        var tall = new CharacterBox(0.4f, 0.1f, 0.6f, 0.9f, 0.5f);
        var short_ = new CharacterBox(0.4f, 0.5f, 0.6f, 0.9f, 0.5f);
        var a = StudioLayout.Place(picture, tall, card, Preset(s: StudioScaling.PreserveRelative), referenceHeight: tall.Height);
        var b = StudioLayout.Place(picture, short_, card, Preset(s: StudioScaling.PreserveRelative), referenceHeight: tall.Height);
        var ha = a.CharacterMax.Y - a.CharacterMin.Y;
        var hb = b.CharacterMax.Y - b.CharacterMin.Y;
        Assert.Equal(0.5f, hb / ha, 2);
        Assert.Equal(a.CharacterMax.Y, b.CharacterMax.Y, 2); // same baseline
    }

    [Fact]
    public void Missing_feet_are_reported_not_invented()
    {
        var p = StudioLayout.Place(new Vector2(100, 100), new CharacterBox(0.4f, 0.1f, 0.6f, 1f, 0.5f, CutBottom: true), new Vector2(100, 150), Preset());
        Assert.Contains(p.Warnings, w => w.Contains("feet", StringComparison.Ordinal));
        var portrait = StudioLayout.Place(new Vector2(100, 100), new CharacterBox(0.4f, 0.1f, 0.6f, 1f, 0.5f, CutBottom: true), new Vector2(100, 150),
            Preset(StudioFraming.Portrait));
        Assert.Empty(portrait.Warnings);
    }

    [Fact]
    public void Pictures_without_transparency_are_fitted_whole()
    {
        var p = StudioLayout.Place(new Vector2(400, 200), null, new Vector2(200, 300), Preset());
        Assert.False(p.Framed);
        Assert.Equal(new Vector2(0, 100), p.Min);
        Assert.Equal(new Vector2(200, 200), p.Max);
    }

    private sealed class MemorySettings : ISettingsStore
    {
        public Dictionary<string, string> Values { get; } = [];
        public Task<string?> GetAsync(string key, CancellationToken ct = default) => Task.FromResult(Values.GetValueOrDefault(key));

        public Task SetAsync(string key, string value, CancellationToken ct = default)
        {
            Values[key] = value;
            return Task.CompletedTask;
        }
    }

    private static Outfit Outfit(string? category = null, long? profile = null, StudioChoice? choice = null)
        => new(1, "Autumn", [], [], null, null, null, DateTimeOffset.Now, DateTimeOffset.Now, profile, category, ImageFile: "a.png",
            PictureEdit: new PictureEdit("o.png", 0, 0, 1, 1, PictureAspect.Freeform, false, 0, false, false, 1, Studio: choice));

    [Fact]
    public async Task Presets_inherit_outfit_then_category_then_profile_then_default()
    {
        var store = new MemorySettings();
        var studio = new StudioService(store);
        await studio.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal(("midnight", "default"), (studio.Resolve(Outfit()).Preset.Id, studio.Resolve(Outfit()).From));

        await studio.SetDefaultAsync("ivory");
        await studio.AssignProfileAsync(7, "rose");
        await studio.AssignCategoryAsync("Casual", "plum");
        Assert.Equal("ivory", studio.Resolve(Outfit()).Preset.Id);
        Assert.Equal("rose", studio.Resolve(Outfit(profile: 7)).Preset.Id);
        Assert.Equal("plum", studio.Resolve(Outfit("Casual", 7)).Preset.Id);
        Assert.Equal("obsidian", studio.Resolve(Outfit("Casual", 7, new StudioChoice("obsidian"))).Preset.Id);

        // Survives a reload.
        var again = new StudioService(store);
        await again.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal("plum", again.Resolve(Outfit("Casual", 7)).Preset.Id);
    }

    [Fact]
    public async Task Built_in_presets_are_copied_when_edited_and_deleted_presets_fall_back()
    {
        var studio = new StudioService(new MemorySettings());
        await studio.LoadAsync(TestContext.Current.CancellationToken);
        var mine = await studio.SaveAsync(StudioService.BuiltIn[0] with { Zoom = 1.2f }, "Midnight");
        Assert.False(mine.BuiltIn);
        Assert.Equal("Midnight 2", mine.Name);
        Assert.Equal(1f, studio.Find("midnight")!.Zoom);

        await studio.AssignCategoryAsync("Casual", mine.Id);
        await studio.DeleteAsync(mine.Id);
        Assert.Equal("default", studio.Resolve(Outfit("Casual")).From);
        await studio.DeleteAsync("midnight"); // built-ins can't be deleted
        Assert.NotNull(studio.Find("midnight"));
    }
}
