using System.Text.Json;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;

namespace Wardrobe.Core.Outfits;

public enum OutfitSort
{
    Name = 0,
    Newest = 1,
    RecentlyChanged = 2,
    Category = 3,
}

/// <summary>
/// What the gallery toolbar asks for. <see cref="Category"/> null = every category, "" = outfits without one. <see cref="FavouritesFirst"/>
/// off: for plain pick lists that show no star.
/// </summary>
public sealed record GalleryQuery(string Search = "", string? Category = null, bool FavouritesOnly = false, OutfitSort Sort = OutfitSort.Name,
    bool FavouritesFirst = true);

/// <summary>Search, filter and sort (favourites first) for the outfit gallery, and the check behind its "Applied" badge.</summary>
public static class OutfitGallery
{
    public static IReadOnlyList<Outfit> Apply(IEnumerable<Outfit> outfits, GalleryQuery q)
    {
        var words = q.Search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var list = outfits.Where(o => (!q.FavouritesOnly || o.Favourite)
                                      && (q.Category is null || string.Equals(o.Category ?? string.Empty, q.Category, StringComparison.OrdinalIgnoreCase))
                                      && words.All(w => Matches(o, w)))
            .OrderByDescending(o => q.FavouritesFirst && o.Favourite);
        return (q.Sort switch
        {
            OutfitSort.Newest => list.ThenByDescending(o => o.CreatedAt),
            OutfitSort.RecentlyChanged => list.ThenByDescending(o => o.UpdatedAt),
            OutfitSort.Category => list.ThenBy(o => o.Category is null ? 1 : 0).ThenBy(o => o.Category, StringComparer.OrdinalIgnoreCase)
                .ThenBy(o => o.Name, StringComparer.OrdinalIgnoreCase),
            _ => list.ThenBy(o => o.Name, StringComparer.OrdinalIgnoreCase),
        }).ThenBy(o => o.Id).ToList();
    }

    /// <summary>Searches name, category, tags, notes, mod names, the linked design and changed items.</summary>
    private static bool Matches(Outfit o, string word)
    {
        bool Has(string? text) => text?.Contains(word, StringComparison.OrdinalIgnoreCase) == true;
        return Has(o.Name) || Has(o.Category) || Has(o.Note) || Has(o.DesignName)
               || (o.Tags ?? []).Any(Has) || o.Mods.Any(m => Has(m.Name)) || (o.Snapshot?.ChangedItems ?? []).Any(Has);
    }

    /// <summary>
    /// True only when everything the outfit restores can be seen to be in place now: its mods on (with the saved options and
    /// priorities, when those are part of it) and, for a snapshot look, the saved gear, dyes and customization in Glamourer's
    /// current state. A linked Glamourer design cannot be checked, so such outfits are never reported as applied; nor is an outfit
    /// with nothing to check. Advanced dyes are not compared.
    /// </summary>
    /// <param name="settings">Current settings of the collection's mods.</param>
    /// <param name="currentState">Glamourer's current state JSON, or null when it could not be read.</param>
    /// <param name="alwaysOn">Always-on mods keep their own options and priority, so only being on counts for them.</param>
    /// <param name="ceilings">Highest priority an outfit mod may have under the always-on mods (<see cref="OutfitPlanner.Ceilings"/>).</param>
    public static bool IsApplied(Outfit outfit, IReadOnlyDictionary<ModId, ModSettings> settings, string? currentState,
        IReadOnlySet<ModId>? alwaysOn = null, IReadOnlyDictionary<ModId, int>? ceilings = null)
    {
        if (outfit.DesignId is not null && outfit.Snapshot is not { HasGlamourer: true })
            return false;

        var parts = outfit.Snapshot?.Parts ?? LookParts.EnabledMods | LookParts.ModOptions;
        var checkedSomething = false;
        if ((parts & LookParts.EnabledMods) != 0)
            foreach (var m in outfit.Mods)
            {
                if (!settings.TryGetValue(m.Mod, out var s) || !s.Enabled)
                    return false;
                checkedSomething = true;
                if (alwaysOn?.Contains(m.Mod) == true)
                    continue;
                if ((parts & LookParts.ModOptions) != 0)
                    foreach (var (group, wanted) in m.Options)
                        if (!(s.SelectedOptions.TryGetValue(group, out var now) ? now : []).ToHashSet(StringComparer.Ordinal).SetEquals(wanted))
                            return false;
                if ((parts & LookParts.ModPriorities) != 0 && m.Priority is { } p
                    && s.Priority != (ceilings?.TryGetValue(m.Mod, out var top) == true ? Math.Min(p, top) : p))
                    return false;
            }

        if (outfit.Snapshot is { HasGlamourer: true, GlamourerState: { } saved } snapshot
            && (snapshot.Parts & (LookParts.Equipment | LookParts.Dyes | LookParts.Customization)) != 0)
        {
            if (currentState is null || !LookMatches(saved, currentState, snapshot.Parts))
                return false;
            checkedSomething = true;
        }

        return checkedSomething;
    }

    /// <summary>
    /// Whether two Glamourer states show the same look for the given parts (gear, dyes, customization; advanced dyes are not compared).
    /// Pose, emotes, camera and weapon drawn/sheathed are not part of it.
    /// </summary>
    public static bool SameLook(string saved, string current, LookParts parts) => LookMatches(saved, current, parts);

    /// <summary>
    /// The rest of a saved look, which <see cref="IsApplied"/> leaves out: advanced dyes, glasses, hat, visor, Viera ears and crests, advanced customization.
    /// True when what the outfit would apply of it is in place now.
    /// </summary>
    public static bool FinePartsMatch(OutfitSnapshot snapshot, string? currentState)
    {
        if (snapshot is not { HasGlamourer: true, GlamourerState: { } saved })
            return true;
        if (currentState is null)
            return false;
        try
        {
            using var s = JsonDocument.Parse(saved);
            using var c = JsonDocument.Parse(currentState);
            var parts = snapshot.Parts;
            if ((parts & LookParts.Equipment) != 0
                && !(SectionMatches(s.RootElement, c.RootElement, "Bonus", ["BonusId"]) && Same("Equipment", "Hat") && Same("Equipment", "Visor")
                     && Same("Equipment", "VieraEars") && CrestsMatch()))
                return false;
            if ((parts & LookParts.Customization) != 0 && Section(s.RootElement, "Parameters") is { } wanted
                && !wanted.EnumerateObject().All(p => Same("Parameters", p.Name)))
                return false;
            if ((parts & LookParts.AdvancedDyes) == 0)
                return true;
            var (want, have) = (Rows(s.RootElement), Rows(c.RootElement));
            // Rows the outfit does not have do not count: wearing it would not take them off (Glamourer drops them when the item changes).
            // Glamourer puts a row's values over those of the row that is there, so values of another look can stay in it; its "Mode" follows them.
            return want.All(r => have.TryGetValue(r.Key, out var now) && SameFields(r.Value, now, "Mode"));

            // "Weapon" (shown or hidden) is left out: Wardrobe's own "Hide my weapon" and the game switch it all the time.
            // Glamourer writes "Crest" and the apply marks only when they are true.
            bool CrestsMatch() => Section(s.RootElement, "Equipment") is not { } gear || gear.EnumerateObject().All(slot =>
                !True(slot.Value, "ApplyCrest")
                || (Section(c.RootElement, "Equipment") is { } now && now.TryGetProperty(slot.Name, out var there)
                    && True(slot.Value, "Crest") == True(there, "Crest")));

            static bool SameFields(JsonElement from, JsonElement to, string except)
                => from.ValueKind == JsonValueKind.Object && to.ValueKind == JsonValueKind.Object && from.EnumerateObject().Where(f => f.Name != except)
                    .All(f => to.TryGetProperty(f.Name, out var value) && JsonElement.DeepEquals(f.Value, value));

            // One entry is as saved, apart from its "Apply" mark; an entry the look does not apply always counts as the same.
            bool Same(string section, string name)
            {
                if (Section(s.RootElement, section) is not { } from || !from.TryGetProperty(name, out var entry) || !True(entry, "Apply"))
                    return true;
                return Section(c.RootElement, section) is { } to && to.TryGetProperty(name, out var now) && SameFields(entry, now, "Apply");
            }
        }
        catch (JsonException)
        {
            return false;
        }

        static bool True(JsonElement e, string name)
            => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;

        static JsonElement? Section(JsonElement root, string name)
            => root.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Object ? e : null;

        static Dictionary<string, JsonElement> Rows(JsonElement root)
            => Section(root, "Materials")?.EnumerateObject().ToDictionary(p => p.Name, p => p.Value) ?? [];
    }

    private static bool LookMatches(string saved, string current, LookParts parts)
    {
        try
        {
            using var s = JsonDocument.Parse(saved);
            using var c = JsonDocument.Parse(current);
            if ((parts & (LookParts.Equipment | LookParts.Dyes)) != 0 && !SectionMatches(s.RootElement, c.RootElement, "Equipment",
                    [.. (parts & LookParts.Equipment) != 0 ? new[] { "ItemId" } : [], .. (parts & LookParts.Dyes) != 0 ? new[] { "Stain", "Stain2" } : []]))
                return false;
            return (parts & LookParts.Customization) == 0 || SectionMatches(s.RootElement, c.RootElement, "Customize", ["Value"]);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Every entry of <paramref name="section"/> in the saved look has the same <paramref name="fields"/> now.</summary>
    private static bool SectionMatches(JsonElement saved, JsonElement current, string section, string[] fields)
    {
        if (!saved.TryGetProperty(section, out var s) || s.ValueKind != JsonValueKind.Object)
            return true;
        if (!current.TryGetProperty(section, out var c) || c.ValueKind != JsonValueKind.Object)
            return false;
        foreach (var entry in s.EnumerateObject())
        {
            if (entry.Value.ValueKind != JsonValueKind.Object)
                continue;
            foreach (var field in fields)
            {
                if (!entry.Value.TryGetProperty(field, out var want))
                    continue;
                if (!c.TryGetProperty(entry.Name, out var now) || now.ValueKind != JsonValueKind.Object
                    || !now.TryGetProperty(field, out var have) || have.GetRawText() != want.GetRawText())
                    return false;
            }
        }

        return true;
    }
}
