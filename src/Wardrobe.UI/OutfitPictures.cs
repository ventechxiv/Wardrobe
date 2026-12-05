using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Outfits;

namespace Wardrobe.UI;

/// <summary>Outfit pictures for the automation windows. File lookups are cached until the outfit list is reloaded.</summary>
public sealed class OutfitPictures(OutfitService outfits, OutfitImages images, ITextureProvider textures)
{
    private readonly Dictionary<string, string?> paths = [];
    private IReadOnlyList<Outfit>? pathsFor;

    public IDalamudTextureWrap? Get(Outfit o)
    {
        if (o.ImageFile is not { } file)
            return null;
        if (!ReferenceEquals(outfits.Outfits, pathsFor))
        {
            paths.Clear();
            pathsFor = outfits.Outfits;
        }

        if (!paths.TryGetValue(file, out var path))
            paths[file] = path = images.PathOf(file);
        return path is not null && textures.GetFromFile(path).GetWrapOrDefault() is { Width: > 0, Height: > 0 } tex ? tex : null;
    }
}
