using Wardrobe.Contracts.Equipment;
using Wardrobe.Contracts.GameData;
using Wardrobe.Contracts.Library;
using Wardrobe.Contracts.Outfits;

namespace Wardrobe.Core.Outfits;

/// <summary>Which gear items of a mod "Wear this" and "Wear all" can put on. Pure: no game, no Glamourer.</summary>
public static class WearPlanner
{
    /// <summary>
    /// Every gear item the mod replaces, one entry per item and slot. The library keeps a ring once, under one hand, so the hands come from
    /// <paramref name="ringModels"/> (the ring models the mod has files for); without that knowledge the ring stays on the hand it was found for.
    /// </summary>
    public static IReadOnlyList<WearItem> Items(IEnumerable<AffectedItem> affected, IReadOnlyCollection<ModelKey> ringModels)
        => affected
            .Where(i => i.Kind == GameEntityKind.Item)
            .SelectMany(i => ModelKey.Parse(i.Via) is { } model
                ? Models(model, ringModels).Select(m => GearSlots.FromCode(m.Slot) is { } slot ? new WearItem(slot, i.Id, i.Name, m) : null)
                : [])
            .OfType<WearItem>()
            .DistinctBy(i => (i.Slot, i.ItemId))
            .OrderBy(i => i.Slot).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.ItemId)
            .ToList();

    private static IReadOnlyList<ModelKey> Models(ModelKey model, IReadOnlyCollection<ModelKey> ringModels)
    {
        if (model.Slot is not ("rir" or "ril"))
            return [model];
        var hands = ringModels.Where(r => r.Kind == model.Kind && r.Set == model.Set).Distinct().ToList();
        return hands.Count > 0 ? hands : [model];
    }

    /// <summary>"Wear all" makes sense when the mod changes gear in two or more slots.</summary>
    public static bool CanWearAll(IReadOnlyList<WearItem> items) => items.DistinctBy(i => i.Slot).Skip(1).Any();

    /// <summary>
    /// One item per slot. <paramref name="picked"/> (the dropdown's item) is used for its own slot; the other slots prefer an item of the
    /// same model set, then the most similar name ("Dirndl's Bodice" → "Dirndl's Skirt"), then the set that covers most of the mod's slots.
    /// </summary>
    public static IReadOnlyList<WearItem> PickAll(IReadOnlyList<WearItem> items, WearItem? picked)
    {
        var coverage = items.Where(i => i.Model is not null).GroupBy(Set).ToDictionary(g => g.Key, g => g.Select(i => i.Slot).Distinct().Count());
        // Without a pick, the item every other slot is matched to is the first one of the set that covers most slots.
        var lead = picked is not null && items.Contains(picked) ? picked : items.MaxBy(i => coverage.GetValueOrDefault(Set(i)));
        if (lead is null)
            return [];
        return items.GroupBy(i => i.Slot).OrderBy(g => g.Key)
            .Select(g => g.Key == lead.Slot
                ? lead
                : g.OrderByDescending(i => i.Model is not null && Set(i) == Set(lead))
                    .ThenByDescending(i => SharedWords(i.Name, lead.Name))
                    .ThenByDescending(i => coverage.GetValueOrDefault(Set(i)))
                    .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.ItemId)
                    .First())
            .ToList();
    }

    private static (char Kind, int Set) Set(WearItem i) => i.Model is { } m ? (m.Kind, m.Set) : default;

    /// <summary>Words two item names share at the start and at the end ("Robe of Light" / "Hat of Light" → 2).</summary>
    private static int SharedWords(string a, string b)
    {
        var x = a.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var y = b.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var max = Math.Min(x.Length, y.Length);
        var start = 0;
        while (start < max && x[start].Equals(y[start], StringComparison.OrdinalIgnoreCase))
            start++;
        var end = 0;
        while (end < max - start && x[^(end + 1)].Equals(y[^(end + 1)], StringComparison.OrdinalIgnoreCase))
            end++;
        return start + end;
    }

    /// <summary>"Right ring" for messages and labels.</summary>
    public static string Label(GearSlot slot) => slot switch
    {
        GearSlot.RightRing => "Right ring",
        GearSlot.LeftRing => "Left ring",
        _ => slot.ToString(),
    };
}
