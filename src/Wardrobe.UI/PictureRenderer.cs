using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Outfits;

namespace Wardrobe.UI;

/// <summary>
/// Makes an outfit's gallery picture from its original screenshot and a <see cref="PictureEdit"/>: the original is decoded by Dalamud,
/// the cropped area is read back at full resolution (GPU crop of the original's pixels), turned and mirrored in memory, shrunk with
/// an area filter so the longest side is at most <see cref="PictureCrop.MaxOutputSide"/>, and saved as a new JPEG (PNG if no JPEG
/// encoder is offered) in Wardrobe's outfit-images folder. The original file is only read. Runs entirely off the framework thread.
/// </summary>
public sealed class PictureRenderer(OutfitImages images, ITextureProvider textures, ITextureReadbackProvider readback)
{
    // DXGI_FORMAT_B8G8R8A8_UNORM: the byte order WIC and RawImageSpecification.Bgra32 expect.
    private const int Bgra8 = 87;

    /// <summary>Renders the edit and returns the new picture's file name. Throws with a readable message on failure.</summary>
    public Task<string> RenderAsync(PictureEdit edit, CancellationToken ct = default)
        => Task.Run(async () =>
        {
            var path = images.PathOf(edit.OriginalFile) ?? throw new FileNotFoundException("The original screenshot is missing.");
            var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
            using var original = await textures.CreateFromImageAsync(bytes, "Wardrobe screenshot", ct).ConfigureAwait(false);

            var crop = PictureCrop.Clamp(CropRect.Of(edit), PictureCrop.DisplaySize(original.Width, original.Height, edit.Rotation).Width,
                PictureCrop.DisplaySize(original.Width, original.Height, edit.Rotation).Height);
            var source = PictureCrop.SourceRect(crop, edit.Rotation, edit.FlipH, edit.FlipV);
            var args = new TextureModificationArgs
            {
                Uv0 = source.Min,
                Uv1 = source.Max,
                MakeOpaque = true,
                DxgiFormat = Bgra8,
            };
            var (spec, raw) = await readback.GetRawImageAsync(original, args, true, ct).ConfigureAwait(false);
            var cropped = new PixelImage(spec.Width, spec.Height, spec.Pitch, raw);
            var turned = PixelOps.Transform(cropped, edit.Rotation, edit.FlipH, edit.FlipV);
            var (w, h) = PictureCrop.OutputSize(turned.Width, turned.Height);
            var final = PixelOps.Resize(turned, w, h);

            var (container, extension, properties) = Encoder();
            var (name, target) = images.Reserve(extension);
            using var wrap = textures.CreateFromRaw(RawImageSpecification.Bgra32(final.Width, final.Height), final.Pixels, "Wardrobe cropped screenshot");
            await readback.SaveToFileAsync(wrap, container, target, properties, true, ct).ConfigureAwait(false);
            return name;
        }, ct);

    private (Guid Container, string Extension, IReadOnlyDictionary<string, object>? Properties) Encoder()
    {
        var codecs = readback.GetSupportedImageEncoderInfos().ToList();
        if (codecs.FirstOrDefault(c => c.Extensions.Any(e => e.Equals(".jpg", StringComparison.OrdinalIgnoreCase))) is { } jpeg)
            return (jpeg.ContainerGuid, ".jpg", new Dictionary<string, object> { ["ImageQuality"] = 0.93f });
        if (codecs.FirstOrDefault(c => c.Extensions.Any(e => e.Equals(".png", StringComparison.OrdinalIgnoreCase))) is { } png)
            return (png.ContainerGuid, ".png", null);
        throw new InvalidOperationException("Dalamud offers no JPEG or PNG encoder, so the cropped picture cannot be saved.");
    }
}
