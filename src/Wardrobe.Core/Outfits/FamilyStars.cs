using Wardrobe.Contracts.Outfits;

namespace Wardrobe.Core.Outfits;

/// <summary>A family's star and its variants' own stars together: any of them stars the card (<see cref="GalleryEntry.Favourite"/>).</summary>
public static class FamilyStars
{
    /// <summary>On stars the family; off also clears the given variants' own stars, since any of them keeps the card starred.</summary>
    public static async Task SetAsync(OutfitFamilies families, OutfitService outfits, OutfitFamily family, IReadOnlyList<Outfit> variants, bool on)
    {
        await families.SetFavouriteAsync(family.Id, on).ConfigureAwait(false);
        if (!on)
            foreach (var v in variants.Where(v => v.Favourite))
                await outfits.SetFavouriteAsync(v.Id, false).ConfigureAwait(false);
    }

    /// <summary>
    /// Takes one outfit out of its family. The last one on the current character's card takes the family's star along, as that card ends
    /// with it (another character's variants may stay in the family).
    /// </summary>
    public static async Task MakeStandaloneAsync(OutfitFamilies families, OutfitService outfits, long outfitId)
    {
        if (families.FamilyOf(outfitId) is { Favourite: true } family
            && !outfits.VisibleOutfits().Any(o => o.Id != outfitId && family.Variants.Contains(o.Id)))
            await outfits.SetFavouriteAsync(outfitId, true).ConfigureAwait(false);
        await families.MoveAsync(outfitId, null).ConfigureAwait(false);
    }

    /// <summary>
    /// Removes the grouping. A star only the family had goes to all its variants, so none of them loses its place at the front;
    /// when variants have their own stars, those say which ones are favourites. Another character's starred variant does not count for
    /// the current character's card: there the star goes to the variants on that card.
    /// </summary>
    public static async Task UngroupAsync(OutfitFamilies families, OutfitService outfits, OutfitFamily family)
    {
        var variants = outfits.Outfits.Where(o => family.Variants.Contains(o.Id)).ToList();
        var onCard = outfits.VisibleOutfits().Where(o => family.Variants.Contains(o.Id)).ToList();
        if (family.Favourite && !onCard.Any(v => v.Favourite))
            foreach (var v in variants.Any(v => v.Favourite) ? onCard : variants)
                await outfits.SetFavouriteAsync(v.Id, true).ConfigureAwait(false);
        await families.UngroupAsync(family.Id).ConfigureAwait(false);
    }
}
