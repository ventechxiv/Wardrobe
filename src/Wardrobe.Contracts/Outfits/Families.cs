namespace Wardrobe.Contracts.Outfits;

/// <summary>
/// An outfit family: one gallery card for several variants of the same outfit (e.g. "Autumn Vibes": Outdoor, Indoor). Every variant is an
/// ordinary saved outfit with its own id, mods, look, picture and automation; the family only groups them. An outfit belongs to at most one
/// family and families never contain families. The family's own name, category, tags and favourite are what the gallery shows and sorts by.
/// </summary>
/// <param name="Variants">Outfit ids in the user's order.</param>
/// <param name="DefaultId">The variant a family shows when nothing else was chosen.</param>
/// <param name="SelectedId">The variant chosen in the card's dropdown (remembered; choosing never applies an outfit).</param>
public sealed record OutfitFamily(
    long Id,
    string Name,
    IReadOnlyList<long> Variants,
    long DefaultId,
    long? SelectedId = null,
    string? Category = null,
    IReadOnlyList<string>? Tags = null,
    bool Favourite = false);
