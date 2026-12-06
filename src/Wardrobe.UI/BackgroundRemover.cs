using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Imaging;
using Wardrobe.Core.Outfits;

namespace Wardrobe.UI;

/// <summary>
/// Background removal for outfit pictures: finds the character in an original screenshot with the local model and stores the mask next
/// to it in outfit-images (the original is never changed). The model is downloaded only when the user agrees (<see cref="DownloadAsync"/>).
/// One removal at a time; everything runs off the framework thread.
/// </summary>
public sealed class BackgroundRemover(PictureRenderer renderer, ISegmenter segmenter, ModelDownloader model)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private Task? download;

    public bool ModelReady => segmenter.ModelReady;

    public string? Device => segmenter.Device;

    public (long Done, long Total)? DownloadProgress => model.Progress;

    public bool Downloading => download is { IsCompleted: false };

    public string? DownloadError { get; private set; }

    /// <summary>Downloads the model (asked for by the user). Safe to call again while it runs.</summary>
    public Task DownloadAsync(CancellationToken ct = default)
    {
        if (download is { IsCompleted: false } running)
            return running;
        DownloadError = null;
        download = Task.Run(async () =>
        {
            try
            {
                await model.DownloadAsync(ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                DownloadError = e.Message;
                throw;
            }
        }, ct);
        return download;
    }

    /// <summary>
    /// Finds the character in <paramref name="originalFile"/> and saves the mask. <paramref name="hint"/> is where the character roughly is
    /// (fractions of the picture): the player's screen position for new screenshots, the saved crop for existing ones.
    /// </summary>
    public async Task<PictureMask> CreateMaskAsync(string originalFile, NormalRect? hint, bool decontaminate = true, IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        if (!segmenter.ModelReady)
            throw new InvalidOperationException("The background removal model has not been downloaded yet.");
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            progress?.Report("Reading the screenshot…");
            var image = await renderer.LoadAsync(originalFile, ct).ConfigureAwait(false);
            var mask = await CharacterCutout.FindAsync(segmenter, image, hint?.ToPixels(image.Width, image.Height), progress, ct).ConfigureAwait(false);
            if (MaskOps.Measure(mask) is null)
                throw new InvalidOperationException("No character was found in this picture. Crop closer to the character and try again.");
            progress?.Report("Saving the mask…");
            var file = await renderer.SaveAsync(MaskOps.ToGrey(mask), png: true, ct).ConfigureAwait(false);
            return new PictureMask(file, Decontaminate: decontaminate);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The crop of an existing edit as a hint (fractions of the original).</summary>
    public static NormalRect? HintFor(PictureEdit? edit)
    {
        if (edit is null)
            return null;
        var s = PictureCrop.SourceRect(CropRect.Of(edit), edit.Rotation, edit.FlipH, edit.FlipV);
        return s.Width >= 0.98f && s.Height >= 0.98f ? null : new NormalRect(s.X, s.Y, s.Width, s.Height);
    }
}
