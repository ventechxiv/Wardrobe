using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.GameData;
using Wardrobe.Contracts.Library;

namespace Wardrobe.Core.Library;

/// <summary>A game entity (item, mount, minion, accessory, emote) and every mod that changes it.</summary>
public sealed record AffectedEntity(GameEntityKey Key, string Name, IReadOnlyList<string> Via, IReadOnlyList<ModId> Mods);

/// <summary>Which of several mods changing the same entity the player actually sees.</summary>
public enum OwnershipState
{
    /// <summary>No mod changing it is enabled: the game's own look.</summary>
    Vanilla,
    /// <summary>Exactly one enabled mod.</summary>
    Single,
    /// <summary>Several enabled; the highest priority wins where they overlap.</summary>
    WinnerByPriority,
    /// <summary>Several enabled with the same top priority: Penumbra decides.</summary>
    Tie,
}

public static class AffectedEntities
{
    /// <summary>Inverts per-mod affected items into per-entity mod lists, sorted by name.</summary>
    public static IReadOnlyList<AffectedEntity> Invert(IReadOnlyDictionary<ModId, IReadOnlyList<AffectedItem>> affected)
    {
        var byKey = new Dictionary<GameEntityKey, (string Name, HashSet<string> Via, List<ModId> Mods)>();
        foreach (var (mod, items) in affected)
            foreach (var item in items)
            {
                var key = new GameEntityKey(item.Kind, item.Id);
                if (!byKey.TryGetValue(key, out var e))
                    byKey[key] = e = (item.Name, new HashSet<string>(StringComparer.Ordinal), []);
                e.Via.Add(item.Via);
                if (!e.Mods.Contains(mod))
                    e.Mods.Add(mod);
            }

        return byKey
            .Select(kv => new AffectedEntity(kv.Key, kv.Value.Name, kv.Value.Via.Order(StringComparer.Ordinal).ToList(),
                kv.Value.Mods.OrderBy(m => m.Directory, StringComparer.OrdinalIgnoreCase).ToList()))
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Key.Kind)
            .ToList();
    }

    /// <summary>
    /// Who shows for this entity among the given mods in the current collection. This is per entity, not per file:
    /// two mods can change different parts of the same item (e.g. one the model, one only a texture) and both show.
    /// </summary>
    public static (OwnershipState State, ModRow? Winner) Ownership(IEnumerable<ModRow?> mods)
    {
        var enabled = mods.OfType<ModRow>().Where(m => m.Enabled).ToList();
        if (enabled.Count == 0)
            return (OwnershipState.Vanilla, null);
        if (enabled.Count == 1)
            return (OwnershipState.Single, enabled[0]);
        var top = enabled.Max(m => m.Priority);
        var leaders = enabled.Where(m => m.Priority == top).ToList();
        return leaders.Count == 1 ? (OwnershipState.WinnerByPriority, leaders[0]) : (OwnershipState.Tie, null);
    }
}
