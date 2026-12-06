using Wardrobe.Core.Automation;
using Wardrobe.Core.Outfits;

namespace Wardrobe.UI;

/// <summary>
/// Deletes saved outfits the one way Wardrobe does it everywhere: the outfit's automation first (so no rule points at a missing outfit),
/// then the outfit, then Wardrobe's copies of pictures nothing uses any more, then its place in an outfit family. No mod, Glamourer
/// design or current appearance is touched.
/// </summary>
public sealed class OutfitDeleter(OutfitService outfits, AutomationService automation, OutfitImages images, OutfitFamilies families)
{
    public async Task DeleteAsync(IReadOnlyList<long> ids)
    {
        foreach (var id in ids)
        {
            var pictures = outfits.Outfits.FirstOrDefault(o => o.Id == id)?.PictureFiles.ToList() ?? [];
            await automation.RemoveForOutfitAsync(id).ConfigureAwait(false);
            await outfits.DeleteAsync(id).ConfigureAwait(false);
            foreach (var picture in pictures.Where(p => !outfits.PictureInUse(p)))
            {
                try
                {
                    images.Delete(picture);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }

        await families.PruneAsync(outfits.Outfits.Select(o => o.Id).ToHashSet()).ConfigureAwait(false);
    }
}
