using System.Security.Cryptography;
using Wardrobe.Core.Outfits;

namespace Wardrobe.Core.Imaging;

/// <summary>Finds the character in a screenshot. Implemented with ONNX Runtime in the plugin; local only, nothing is uploaded.</summary>
public interface ISegmenter
{
    /// <summary>True when the model file is present and verified (it is downloaded on first use, only after the user agrees).</summary>
    bool ModelReady { get; }

    /// <summary>What runs the model ("GPU (DirectML)", "CPU"), once it has been loaded; null before.</summary>
    string? Device { get; }

    /// <summary>A mask the size of <paramref name="image"/> (BGRA): 255 = character.</summary>
    Task<AlphaMask> SegmentAsync(PixelImage image, CancellationToken ct = default);
}

/// <summary>
/// The ISNet anime-segmentation model (SkyTNT, Apache-2.0): file, pinned download and checksum, verified on Hugging Face 2026-12-06
/// (repo skytnt/anime-seg, revision 493cb608, isnetis.onnx 176,069,933 bytes). Input and output handling follow the model author's own
/// demo (skytnt/anime-remove-background app.py): RGB scaled to 0–1, letterboxed into a centred 1024 × 1024 square padded with zeros,
/// NCHW, input name "img"; output 1 × 1 × 1024 × 1024, 0–1.
/// </summary>
public static class IsnetModel
{
    public const string FileName = "isnetis.onnx";
    public const string Url = "https://huggingface.co/skytnt/anime-seg/resolve/493cb60893f47441b26ec4fb9a306bce9e342982/isnetis.onnx";
    public const string Sha256 = "f15622d853e8260172812b657053460e20806f04b9e05147d49af7bed31a6e99";
    public const long Bytes = 176_069_933;
    public const string License = "Apache-2.0";
    public const string Source = "huggingface.co/skytnt/anime-seg";
    public const string InputName = "img";
    public const int Size = 1024;

    /// <summary>Where the picture sits inside the model's square.</summary>
    public sealed record Letterbox(int Width, int Height, int PadX, int PadY);

    /// <summary>The model's input tensor (1 × 3 × 1024 × 1024, RGB 0–1) for a BGRA picture, and where the picture sits in it.</summary>
    public static (float[] Tensor, Letterbox Box) Prepare(PixelImage image)
    {
        var (w, h) = image.Height > image.Width
            ? ((int)((long)Size * image.Width / image.Height), Size)
            : (Size, (int)((long)Size * image.Height / image.Width));
        w = Math.Max(1, w);
        h = Math.Max(1, h);
        var box = new Letterbox(w, h, (Size - w) / 2, (Size - h) / 2);
        var tensor = new float[3 * Size * Size];
        var plane = Size * Size;
        for (var y = 0; y < h; y++)
        {
            var sy = (y + 0.5f) * image.Height / h - 0.5f;
            for (var x = 0; x < w; x++)
            {
                var sx = (x + 0.5f) * image.Width / w - 0.5f;
                var (b, g, r) = Sample(image, sx, sy);
                var o = (y + box.PadY) * Size + x + box.PadX;
                tensor[o] = r / 255f;
                tensor[plane + o] = g / 255f;
                tensor[2 * plane + o] = b / 255f;
            }
        }

        return (tensor, box);
    }

    /// <summary>The model's output turned into a mask the size of the original picture (bilinear).</summary>
    public static AlphaMask ToMask(ReadOnlySpan<float> output, Letterbox box, int width, int height)
    {
        if (output.Length < Size * Size)
            throw new ArgumentException("The model's output is smaller than expected.");
        var values = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            var my = (y + 0.5f) * box.Height / height - 0.5f + box.PadY;
            for (var x = 0; x < width; x++)
            {
                var mx = (x + 0.5f) * box.Width / width - 0.5f + box.PadX;
                var v = Bilinear(output, mx, my);
                values[y * width + x] = (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
            }
        }

        return new AlphaMask(width, height, values);
    }

    private static float Bilinear(ReadOnlySpan<float> o, float x, float y)
    {
        x = Math.Clamp(x, 0, Size - 1);
        y = Math.Clamp(y, 0, Size - 1);
        int x0 = (int)x, y0 = (int)y;
        int x1 = Math.Min(x0 + 1, Size - 1), y1 = Math.Min(y0 + 1, Size - 1);
        float fx = x - x0, fy = y - y0;
        var top = o[y0 * Size + x0] * (1 - fx) + o[y0 * Size + x1] * fx;
        var bottom = o[y1 * Size + x0] * (1 - fx) + o[y1 * Size + x1] * fx;
        return top * (1 - fy) + bottom * fy;
    }

    private static (float B, float G, float R) Sample(PixelImage img, float x, float y)
    {
        x = Math.Clamp(x, 0, img.Width - 1);
        y = Math.Clamp(y, 0, img.Height - 1);
        int x0 = (int)x, y0 = (int)y;
        int x1 = Math.Min(x0 + 1, img.Width - 1), y1 = Math.Min(y0 + 1, img.Height - 1);
        float fx = x - x0, fy = y - y0;
        float Ch(int px, int py, int c) => img.Pixels[py * img.Stride + px * 4 + c];
        float Lerp(int c) => (Ch(x0, y0, c) * (1 - fx) + Ch(x1, y0, c) * fx) * (1 - fy) + (Ch(x0, y1, c) * (1 - fx) + Ch(x1, y1, c) * fx) * fy;
        return (Lerp(0), Lerp(1), Lerp(2));
    }
}

/// <summary>
/// Downloads the segmentation model into Wardrobe's own folder, only when the user asked for it: to a temporary file, checked against
/// the pinned size and SHA-256, then moved into place. A file that fails the check is deleted. Nothing about the user is sent.
/// </summary>
public sealed class ModelDownloader(string folder, HttpClient? http = null)
{
    public string PathOf => Path.Combine(folder, IsnetModel.FileName);

    /// <summary>Present with the expected size (the full checksum is checked after downloading).</summary>
    public bool IsPresent => new FileInfo(PathOf) is { Exists: true, Length: IsnetModel.Bytes };

    /// <summary>Bytes received so far and the total while downloading.</summary>
    public (long Done, long Total)? Progress { get; private set; }

    public async Task DownloadAsync(CancellationToken ct = default)
    {
        Directory.CreateDirectory(folder);
        var part = PathOf + ".part";
        var client = http ?? new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        try
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Wardrobe-Dalamud-Plugin");
            using var response = await client.GetAsync(IsnetModel.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            Progress = (0, IsnetModel.Bytes);
            using var sha = SHA256.Create();
            await using (var from = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var to = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
            {
                var buffer = new byte[1 << 16];
                long done = 0;
                int read;
                while ((read = await from.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await to.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    sha.TransformBlock(buffer, 0, read, null, 0);
                    done += read;
                    if (done > IsnetModel.Bytes)
                        throw new InvalidDataException("The model download is larger than expected; it was not kept.");
                    Progress = (done, IsnetModel.Bytes);
                }

                sha.TransformFinalBlock([], 0, 0);
                if (done != IsnetModel.Bytes)
                    throw new InvalidDataException($"The model download is incomplete ({done:N0} of {IsnetModel.Bytes:N0} bytes); it was not kept.");
            }

            var hash = Convert.ToHexStringLower(sha.Hash!);
            if (hash != IsnetModel.Sha256)
                throw new InvalidDataException("The downloaded model does not match its published checksum; it was not kept.");
            File.Move(part, PathOf, true);
        }
        catch
        {
            TryDelete(part);
            throw;
        }
        finally
        {
            Progress = null;
            if (http is null)
                client.Dispose();
        }
    }

    public void Delete() => TryDelete(PathOf);

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
