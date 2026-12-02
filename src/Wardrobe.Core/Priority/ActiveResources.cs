using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;
using Wardrobe.Contracts.Priority;
using Wardrobe.Core.Resources;

namespace Wardrobe.Core.Priority;

/// <summary>Which game paths a mod redirects with a given option selection.</summary>
public static class ActiveResources
{
    /// <summary>
    /// Normalised game paths redirected by the default data plus every selected option.
    /// File redirects and file swaps both count: either way the mod decides what the game loads for that path.
    /// </summary>
    public static HashSet<string> Paths(ModContents contents, IReadOnlyDictionary<string, IReadOnlyList<string>> selected)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var o in contents.Options)
            if (IsActive(o, selected))
                foreach (var r in o.Redirects)
                    set.Add(GamePathParser.Normalize(r.GamePath));
        return set;
    }

    /// <summary>Paths of options that are not selected now, with the option names that add them.</summary>
    public static Dictionary<string, List<string>> InactivePaths(ModContents contents, IReadOnlyDictionary<string, IReadOnlyList<string>> selected)
    {
        var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var o in contents.Options)
        {
            if (IsActive(o, selected))
                continue;
            foreach (var r in o.Redirects)
            {
                var p = GamePathParser.Normalize(r.GamePath);
                if (!map.TryGetValue(p, out var list))
                    map[p] = list = [];
                if (!list.Contains(o.Key))
                    list.Add(o.Key);
            }
        }

        return map;
    }

    /// <summary>Manipulation types (Eqp, Imc, …) of the default data plus selected options.</summary>
    public static HashSet<string> ManipulationTypes(ModContents contents, IReadOnlyDictionary<string, IReadOnlyList<string>> selected)
        => contents.Options.Where(o => IsActive(o, selected))
            .SelectMany(o => o.ManipulationCounts.Where(kv => kv.Value > 0).Select(kv => kv.Key))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static bool IsActive(ModOptionContents option, IReadOnlyDictionary<string, IReadOnlyList<string>> selected)
        => option.IsDefault
           || (selected.TryGetValue(option.Group!, out var chosen) && chosen.Contains(option.Option!, StringComparer.Ordinal));

    /// <summary>The settings a mod runs with: its stored selection, or the definition's defaults when it has none yet.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Selection(ModSettings? settings, ModContents contents)
        => settings is not null && settings.SelectedOptions.Count > 0
            ? settings.SelectedOptions
            : contents.DefaultSelections ?? new Dictionary<string, IReadOnlyList<string>>();

    public static ResourceKind KindOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mdl" => ResourceKind.Model,
        ".tex" or ".atex" => ResourceKind.Texture,
        ".mtrl" => ResourceKind.Material,
        ".pap" or ".tmb" => ResourceKind.Animation,
        ".avfx" => ResourceKind.Vfx,
        ".scd" => ResourceKind.Sound,
        ".sklb" or ".skp" or ".phyb" or ".eid" => ResourceKind.Skeleton,
        _ => ResourceKind.Other,
    };

    /// <summary>
    /// Resources many mods rely on: body and skin files, skeletons, shared character textures and custom paths
    /// invented by mods (typically body-framework textures). Winning these usually changes more than one outfit.
    /// </summary>
    public static bool IsSharedDependency(string path)
    {
        var r = GamePathParser.Parse(path);
        return r.Domain switch
        {
            ResourceDomain.Human => r.Part is "body" or "skeleton",
            ResourceDomain.CommonTexture or ResourceDomain.Custom => true,
            _ => false,
        };
    }

    /// <summary>Equipment/accessory slot code (top, dwn, …) a path belongs to, if any.</summary>
    public static string? SlotOf(string path)
    {
        var r = GamePathParser.Parse(path);
        return r.Domain is ResourceDomain.Equipment or ResourceDomain.Accessory ? r.Slot : null;
    }
}
