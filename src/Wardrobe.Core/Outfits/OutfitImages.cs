namespace Wardrobe.Core.Outfits;

/// <summary>
/// Pictures for outfits, kept as copies in Wardrobe's own config folder (never where the user picked them from, never in
/// Penumbra's folders). The outfit stores only the file name.
/// </summary>
public sealed class OutfitImages(string folder)
{
    public const long MaxBytes = 25L * 1024 * 1024;
    public static readonly IReadOnlyList<string> Extensions = [".png", ".jpg", ".jpeg"];

    public string Folder => folder;

    /// <summary>Copies a picture in and returns its new file name.</summary>
    public async Task<string> ImportAsync(string source, CancellationToken ct = default)
    {
        var ext = Path.GetExtension(source).ToLowerInvariant();
        if (!Extensions.Contains(ext))
            throw new InvalidOperationException($"Pick a PNG or JPG picture ({Path.GetFileName(source)} is not one).");
        var info = new FileInfo(source);
        if (!info.Exists)
            throw new FileNotFoundException($"{Path.GetFileName(source)} was not found.");
        if (info.Length > MaxBytes)
            throw new InvalidOperationException($"{info.Name} is larger than {MaxBytes / 1024 / 1024} MB.");

        Directory.CreateDirectory(folder);
        var name = $"{Guid.NewGuid():N}{ext}";
        var target = Path.Combine(folder, name);
        await using (var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920, true))
        await using (var to = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            await from.CopyToAsync(to, ct).ConfigureAwait(false);
        return name;
    }

    /// <summary>A new, unused file name and its full path in the images folder (for pictures Wardrobe makes, such as cropped screenshots).</summary>
    public (string Name, string Path) Reserve(string extension)
    {
        Directory.CreateDirectory(folder);
        var name = $"{Guid.NewGuid():N}{extension}";
        return (name, Path.Combine(folder, name));
    }

    /// <summary>Full path of a stored picture, or null when the name is empty, unsafe or the file is gone.</summary>
    public string? PathOf(string? name)
    {
        if (string.IsNullOrEmpty(name) || name != Path.GetFileName(name))
            return null;
        var path = Path.Combine(folder, name);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Removes a stored picture that no outfit uses any more. Only files inside the images folder are touched.</summary>
    public void Delete(string? name)
    {
        if (PathOf(name) is { } path)
            File.Delete(path);
    }
}
