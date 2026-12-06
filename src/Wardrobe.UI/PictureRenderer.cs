using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Imaging;
using Wardrobe.Core.Outfits;

namespace Wardrobe.UI;

/// <summary>A finished card picture: its file in outfit-images and where the character is in it (pictures with transparency only).</summary>
public sealed record RenderedPicture(string File, CharacterBox? Character);

/// <summary>
/// Makes an outfit's gallery picture from its original screenshot and a <see cref="PictureEdit"/>: the original is decoded by Dalamud,
/// the cropped area is read back at full resolution (GPU crop of the original's pixels), turned and mirrored in memory, shrunk with
/// an area filter so the longest side is at most <see cref="PictureCrop.MaxOutputSide"/>, and saved as a new JPEG (PNG if no JPEG
/// encoder is offered) in Wardrobe's outfit-images folder. With background removal (<see cref="PictureEdit.Mask"/> enabled) the mask
/// is cropped and turned the same way, refined, the brush strokes applied, the character cut out with real transparency (edge colour
/// clean-up, alpha-weighted shrinking so no dark halo) and saved as PNG (Dalamud's WIC encoder writes B8G8R8A8 as 32bpp BGRA, alpha kept);
/// the character's outline is measured for Wardrobe Studio. The original file and the mask file are only read. Runs off the framework thread.
/// </summary>
public sealed class PictureRenderer(OutfitImages images, ITextureProvider textures, ITextureReadbackProvider readback)
{
    // DXGI_FORMAT_B8G8R8A8_UNORM: the byte order WIC and RawImageSpecification.Bgra32 expect.
    private const int Bgra8 = 87;

    /// <summary>Renders the edit. Throws with a readable message on failure.</summary>
    public Task<RenderedPicture> RenderAsync(PictureEdit edit, CancellationToken ct = default)
        => Task.Run(async () =>
        {
            var path = images.PathOf(edit.OriginalFile) ?? throw new FileNotFoundException("The original screenshot is missing.");
            var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            using var original = await textures.CreateFromImageAsync(bytes, "Wardrobe screenshot", ct).ConfigureAwait(false);

            var (dw, dh) = PictureCrop.DisplaySize(original.Width, original.Height, edit.Rotation);
            var crop = PictureCrop.Clamp(CropRect.Of(edit), dw, dh);
            var source = PictureCrop.SourceRect(crop, edit.Rotation, edit.FlipH, edit.FlipV);
            var cropped = await ReadAsync(original, source, ct).ConfigureAwait(false);
            var turned = PixelOps.Transform(cropped, edit.Rotation, edit.FlipH, edit.FlipV);
            var (w, h) = PictureCrop.OutputSize(turned.Width, turned.Height);

            if (edit.Mask is { Enabled: true } m)
            {
                var full = await LoadMaskAsync(m.MaskFile, original.Width, original.Height, ct).ConfigureAwait(false);
                var withStrokes = MaskOps.ApplyStrokes(Refined(full, m, 1f), m.Strokes);
                var region = new PixelRect((int)MathF.Round(source.X * original.Width), (int)MathF.Round(source.Y * original.Height),
                    cropped.Width, cropped.Height);
                var maskTurned = MaskOps.Transform(MaskOps.Crop(withStrokes, region), edit.Rotation, edit.FlipH, edit.FlipV);
                var cut = MaskOps.Cutout(turned, maskTurned, m.Decontaminate);
                var small = PixelOps.ResizeTransparent(cut, w, h);
                var box = MaskOps.Measure(MaskOps.AlphaOf(small));
                return new RenderedPicture(await SaveAsync(small, png: true, ct).ConfigureAwait(false), box);
            }

            var final = PixelOps.Resize(turned, w, h);
            return new RenderedPicture(await SaveAsync(final, png: false, ct).ConfigureAwait(false), null);
        }, ct);

    /// <summary>The model's mask with the user's sensitivity and feathering (feather is in pixels of the picture it is applied to).</summary>
    public static AlphaMask Refined(AlphaMask mask, PictureMask m, float pixelScale) => MaskOps.Refine(mask, m.Sensitivity, m.Feather * pixelScale);

    /// <summary>Decodes a picture file in outfit-images to BGRA pixels (opaque).</summary>
    public async Task<PixelImage> LoadAsync(string file, CancellationToken ct = default)
    {
        var path = images.PathOf(file) ?? throw new FileNotFoundException($"{file} is missing from Wardrobe's outfit-images folder.");
        var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        using var tex = await textures.CreateFromImageAsync(bytes, "Wardrobe picture", ct).ConfigureAwait(false);
        return await ReadAsync(tex, CropRect.Full, ct).ConfigureAwait(false);
    }

    /// <summary>A stored mask, checked to match its screenshot's size.</summary>
    public async Task<AlphaMask> LoadMaskAsync(string file, int width, int height, CancellationToken ct = default)
    {
        var mask = MaskOps.FromGrey(await LoadAsync(file, ct).ConfigureAwait(false));
        if (mask.Width != width || mask.Height != height)
            throw new InvalidDataException("The background removal mask does not match the screenshot; remove the background again.");
        return mask;
    }

    /// <summary>Saves pixels as a new file in outfit-images and returns its name (PNG keeps transparency).</summary>
    public async Task<string> SaveAsync(PixelImage image, bool png, CancellationToken ct = default)
    {
        var (container, extension, properties) = Encoder(png);
        var (name, target) = images.Reserve(extension);
        using var wrap = textures.CreateFromRaw(RawImageSpecification.Bgra32(image.Width, image.Height), image.Pixels, "Wardrobe picture");
        await readback.SaveToFileAsync(wrap, container, target, properties, true, ct).ConfigureAwait(false);
        return name;
    }

    /// <summary>A texture for live previews (the caller disposes it).</summary>
    public IDalamudTextureWrap Texture(PixelImage image)
        => textures.CreateFromRaw(RawImageSpecification.Bgra32(image.Width, image.Height), PixelOps.Pack(image).Pixels, "Wardrobe preview");

    private async Task<PixelImage> ReadAsync(IDalamudTextureWrap tex, CropRect source, CancellationToken ct)
    {
        var args = new TextureModificationArgs { Uv0 = source.Min, Uv1 = source.Max, MakeOpaque = true, DxgiFormat = Bgra8 };
        var (spec, raw) = await readback.GetRawImageAsync(tex, args, true, ct).ConfigureAwait(false);
        return new PixelImage(spec.Width, spec.Height, spec.Pitch, raw);
    }

    private (Guid Container, string Extension, IReadOnlyDictionary<string, object>? Properties) Encoder(bool png)
    {
        var codecs = readback.GetSupportedImageEncoderInfos().ToList();
        var pngCodec = codecs.FirstOrDefault(c => c.Extensions.Any(e => e.Equals(".png", StringComparison.OrdinalIgnoreCase)));
        if (png)
            return pngCodec is not null
                ? (pngCodec.ContainerGuid, ".png", null)
                : throw new InvalidOperationException("Dalamud offers no PNG encoder, so a transparent picture cannot be saved.");
        if (codecs.FirstOrDefault(c => c.Extensions.Any(e => e.Equals(".jpg", StringComparison.OrdinalIgnoreCase))) is { } jpeg)
            return (jpeg.ContainerGuid, ".jpg", new Dictionary<string, object> { ["ImageQuality"] = 0.93f });
        if (pngCodec is not null)
            return (pngCodec.ContainerGuid, ".png", null);
        throw new InvalidOperationException("Dalamud offers no JPEG or PNG encoder, so the cropped picture cannot be saved.");
    }
}
