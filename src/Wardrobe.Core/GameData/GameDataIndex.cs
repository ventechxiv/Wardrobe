using System.Security.Cryptography;
using System.Text;
using Wardrobe.Contracts.GameData;
using Wardrobe.Contracts.Library;

namespace Wardrobe.Core.GameData;

/// <summary>
/// Lookup tables from decoded game resources to named entities (items, mounts, minions,
/// fashion accessories, emotes). Built once from a <see cref="GameDataSnapshot"/>; immutable and thread-safe.
/// </summary>
public sealed class GameDataIndex
{
    private const byte ModelTypeMonster = 3;
    private const byte ModelTypeDemihuman = 2;

    /// <summary>Upper bound per resource; one equipment model can be shared by dozens of items.</summary>
    public const int MaxItemsPerResource = 40;

    private readonly Dictionary<(string Slot, int Set), List<EquipmentModel>> equipment = new();
    private readonly Dictionary<(int Weapon, int Body), List<WeaponModel>> weapons = new();
    private readonly Dictionary<(byte Type, int Model), List<CreatureModel>> creatures = new();
    private readonly Dictionary<string, List<EmoteTimelines>> emotesByKey = new(StringComparer.OrdinalIgnoreCase);

    public GameDataIndex(GameDataSnapshot snapshot)
    {
        Source = snapshot.Version;
        foreach (var e in snapshot.Equipment)
            Add(equipment, (e.SlotCode, e.SetId), e);
        foreach (var w in snapshot.Weapons)
            Add(weapons, (w.WeaponId, w.BodyId), w);
        foreach (var c in snapshot.Creatures)
            Add(creatures, (c.ModelType, c.ModelId), c);
        foreach (var e in snapshot.Emotes)
            foreach (var key in e.TimelineKeys)
                Add(emotesByKey, key, e);

        EquipmentItems = snapshot.Equipment;
        Counts = (snapshot.Equipment.Count, snapshot.Weapons.Count, snapshot.Creatures.Count, snapshot.Emotes.Count);
        Version = ComputeVersion(snapshot);
        icons = snapshot.Icons ?? new Dictionary<GameEntityKey, uint>();
    }

    private readonly IReadOnlyDictionary<GameEntityKey, uint> icons;

    /// <summary>The game icon id of a named entity, or 0.</summary>
    public uint IconFor(GameEntityKind kind, uint id) => icons.GetValueOrDefault(new GameEntityKey(kind, id));

    /// <summary>Where the data came from (e.g. "client:English").</summary>
    public string Source { get; }

    /// <summary>Content hash: changes when a game patch changes any relationship Wardrobe uses.</summary>
    public string Version { get; }

    public (int Equipment, int Weapons, int Creatures, int Emotes) Counts { get; }

    /// <summary>Every equippable gear item with its model (one entry per slot it occupies).</summary>
    public IReadOnlyList<EquipmentModel> EquipmentItems { get; }

    /// <summary>Named entities this resource belongs to. Empty when the resource has no game counterpart.</summary>
    public IReadOnlyList<AffectedItem> Resolve(GameResource r)
    {
        switch (r.Domain)
        {
            case ResourceDomain.Equipment or ResourceDomain.Accessory when r.Slot is { } slot && r.PrimaryId is { } set:
            {
                var prefix = r.Domain == ResourceDomain.Equipment ? "e" : "a";
                return equipment.TryGetValue((slot, set), out var list)
                    ? Distinct(list.Select(i => new AffectedItem(GameEntityKind.Item, i.ItemId, i.Name, $"{prefix}{set:0000} {slot}")))
                    : [];
            }

            case ResourceDomain.Weapon when r.PrimaryId is { } weapon && ParseBase(r.Section) is { } body:
                return weapons.TryGetValue((weapon, body), out var wl)
                    ? Distinct(wl.Select(w => new AffectedItem(GameEntityKind.Item, w.ItemId, w.Name, $"w{weapon:0000} b{body:0000}")))
                    : [];

            case ResourceDomain.Monster or ResourceDomain.Demihuman when r.PrimaryId is { } model:
            {
                var type = r.Domain == ResourceDomain.Monster ? ModelTypeMonster : ModelTypeDemihuman;
                if (!creatures.TryGetValue((type, model), out var cl))
                    return [];
                // A specific base (b0002) narrows it down; files outside obj/body (skeletons, animations) apply to all bases.
                var baseId = ParseBase(r.Section);
                var prefix = r.Domain == ResourceDomain.Monster ? "m" : "d";
                return Distinct(cl
                    .Where(c => baseId is null || c.BaseId == baseId)
                    .Select(c => new AffectedItem(c.Kind, c.Id, c.Name, $"{prefix}{model:0000}" + (baseId is null ? "" : $" b{baseId:0000}"))));
            }

            case ResourceDomain.Human when r.Part == "animation" && TimelineKey(r) is { } key:
                return emotesByKey.TryGetValue(key, out var el)
                    ? Distinct(el.Select(e => new AffectedItem(GameEntityKind.Emote, e.EmoteId, e.Name, key)))
                    : [];

            case ResourceDomain.ActionTimeline when r.Section == "emote" && r.Name is { } n:
                return emotesByKey.TryGetValue($"emote/{n}", out var tl)
                    ? Distinct(tl.Select(e => new AffectedItem(GameEntityKind.Emote, e.EmoteId, e.Name, $"emote/{n}")))
                    : [];

            default:
                return [];
        }
    }

    /// <summary>"bt_common/emote" + "pose05_loop" → "emote/pose05_loop" (the ActionTimeline key format).</summary>
    private static string? TimelineKey(GameResource r)
    {
        if (r.Section is not { } section || r.Name is not { } name || !section.StartsWith("bt_common/", StringComparison.Ordinal))
            return null;
        return $"{section["bt_common/".Length..]}/{name}";
    }

    private static int? ParseBase(string? section)
        => section is { Length: 5 } s && s[0] == 'b' && int.TryParse(s.AsSpan(1), out var b) ? b : null;

    private static IReadOnlyList<AffectedItem> Distinct(IEnumerable<AffectedItem> items)
        => items.DistinctBy(i => (i.Kind, i.Id)).Take(MaxItemsPerResource).ToList();

    private static void Add<TKey, TValue>(Dictionary<TKey, List<TValue>> map, TKey key, TValue value) where TKey : notnull
    {
        if (!map.TryGetValue(key, out var list))
            map[key] = list = new List<TValue>();
        list.Add(value);
    }

    private static string ComputeVersion(GameDataSnapshot s)
    {
        var sb = new StringBuilder();
        foreach (var e in s.Equipment) sb.Append(e.ItemId).Append(e.SlotCode).Append(e.SetId).Append(e.Name).Append('|');
        foreach (var w in s.Weapons) sb.Append(w.ItemId).Append(w.WeaponId).Append(w.BodyId).Append(w.Name).Append('|');
        foreach (var c in s.Creatures) sb.Append((int)c.Kind).Append(c.Id).Append(c.ModelType).Append(c.ModelId).Append(c.BaseId).Append(c.Name).Append('|');
        foreach (var e in s.Emotes) sb.Append(e.EmoteId).Append(e.Name).AppendJoin(',', e.TimelineKeys).Append('|');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
    }
}
