using System.Text.Json;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;

namespace Wardrobe.Core.Outfits;

/// <summary>
/// Reads Glamourer's design and state JSON (as returned by its IPC <c>GetDesignJObject</c> / <c>GetState</c>, the same shape as its
/// design files). Shape checked on the user's 167 designs (2026-12-01): <c>Mods[]</c> with <c>Name</c>, <c>Directory</c>,
/// <c>State</c> ("Enabled"/"Disabled"), <c>Priority</c>, <c>Settings[]</c> of groups with <c>Options[]</c> each having a
/// <c>State</c>; <c>Equipment.&lt;Slot&gt;</c> with <c>ItemId</c>, <c>Stain</c>, <c>Stain2</c>. Older shapes
/// (<c>Enabled</c> bool, <c>Settings</c> as group → options) are read too. Unknown parts are ignored, never guessed.
/// </summary>
public static class GlamourerFormat
{
    private static readonly (string Key, GearSlot Slot)[] Slots =
    [
        ("Head", GearSlot.Head), ("Body", GearSlot.Body), ("Hands", GearSlot.Hands), ("Legs", GearSlot.Legs), ("Feet", GearSlot.Feet),
        ("Ears", GearSlot.Ears), ("Neck", GearSlot.Neck), ("Wrists", GearSlot.Wrists), ("RFinger", GearSlot.RightRing), ("LFinger", GearSlot.LeftRing),
    ];

    /// <summary>The slot's name in the JSON.</summary>
    public static string Key(GearSlot slot) => Slots.First(s => s.Slot == slot).Key;

    public static IReadOnlyList<GlamourerDesignMod> DesignMods(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("Mods", out var mods) || mods.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<GlamourerDesignMod>();
        foreach (var m in mods.EnumerateArray())
        {
            if (m.ValueKind != JsonValueKind.Object || Str(m, "Directory") is not { Length: > 0 } dir)
                continue;
            var enabled = Str(m, "State") is { } state
                ? state.Equals("Enabled", StringComparison.OrdinalIgnoreCase)
                : m.TryGetProperty("Enabled", out var e) && e.ValueKind == JsonValueKind.True;
            var priority = m.TryGetProperty("Priority", out var p) && p.TryGetInt32(out var pv) ? pv : 0;
            list.Add(new GlamourerDesignMod(new ModId(dir), Str(m, "Name") ?? dir, enabled, priority, Options(m)));
        }

        return list;
    }

    private static Dictionary<string, IReadOnlyList<string>> Options(JsonElement mod)
    {
        var map = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        if (!mod.TryGetProperty("Settings", out var s))
            return map;

        if (s.ValueKind == JsonValueKind.Array)
        {
            foreach (var g in s.EnumerateArray())
            {
                if (g.ValueKind != JsonValueKind.Object || Str(g, "Name") is not { } group || !g.TryGetProperty("Options", out var opts) || opts.ValueKind != JsonValueKind.Array)
                    continue;
                map[group] = opts.EnumerateArray()
                    .Where(o => o.ValueKind == JsonValueKind.Object && string.Equals(Str(o, "State"), "Enabled", StringComparison.OrdinalIgnoreCase))
                    .Select(o => Str(o, "Name")).OfType<string>().ToList();
            }
        }
        else if (s.ValueKind == JsonValueKind.Object)
        {
            foreach (var g in s.EnumerateObject())
                if (g.Value.ValueKind == JsonValueKind.Array)
                    map[g.Name] = g.Value.EnumerateArray().Where(o => o.ValueKind == JsonValueKind.String).Select(o => o.GetString()!).ToList();
        }

        return map;
    }

    public static IReadOnlyList<WornItem> Worn(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("Equipment", out var eq) || eq.ValueKind != JsonValueKind.Object)
            return [];
        var list = new List<WornItem>();
        foreach (var (key, slot) in Slots)
        {
            if (!eq.TryGetProperty(key, out var e) || e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("ItemId", out var id) || !id.TryGetUInt64(out var item))
                continue;
            var stains = new List<byte>();
            foreach (var name in new[] { "Stain", "Stain2" })
                if (e.TryGetProperty(name, out var st) && st.TryGetByte(out var b))
                    stains.Add(b);
            list.Add(new WornItem(slot, item, stains));
        }

        return list;
    }

    private static string? Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
}
