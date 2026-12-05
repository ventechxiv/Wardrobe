using System.Text.Json.Nodes;
using Wardrobe.Contracts.Outfits;

namespace Wardrobe.Core.Outfits;

/// <summary>
/// Switches parts of a saved Glamourer state off before it is applied, so only the parts the user ticked change.
/// Glamourer's state JSON is its design-file shape (checked against Glamourer's DesignBase serialisation and the user's design files,
/// 2026-12-05): <c>Equipment.&lt;slot&gt;</c> objects carry <c>Apply</c>, <c>ApplyStain</c> and <c>ApplyCrest</c> (Hat, Visor, Weapon and
/// VieraEars there carry <c>Apply</c>); <c>Bonus.&lt;slot&gt;.Apply</c>; <c>Customize.&lt;value&gt;.Apply</c> (Wetness too);
/// <c>Parameters.&lt;value&gt;.Apply</c>; advanced dyes are the <c>Materials</c> object. Glamourer treats a missing or false <c>Apply</c> as
/// "leave as is", and a missing <c>Materials</c> object as "no advanced dyes in this look".
/// </summary>
public static class LookFilter
{
    /// <summary>The state with every part outside <paramref name="parts"/> switched off. Returns null when nothing of the look is left.</summary>
    public static string? Filter(string stateJson, LookParts parts)
    {
        if ((parts & LookParts.Glamourer) == 0)
            return null;
        if (JsonNode.Parse(stateJson) is not JsonObject root)
            throw new FormatException("The saved Glamourer look is not a JSON object.");

        // Applied as a plain look, never as a stored design with its own links or mod settings.
        root.Remove("Identifier");
        root.Remove("Links");
        root.Remove("Mods");

        if ((parts & LookParts.Equipment) == 0)
        {
            ClearAll(root["Equipment"], "Apply", "ApplyCrest");
            ClearAll(root["Bonus"], "Apply");
        }

        if ((parts & LookParts.Dyes) == 0)
            ClearAll(root["Equipment"], "ApplyStain");

        if ((parts & LookParts.Customization) == 0)
        {
            ClearAll(root["Customize"], "Apply");
            ClearAll(root["Parameters"], "Apply");
        }

        if ((parts & LookParts.AdvancedDyes) == 0)
            root.Remove("Materials");

        return root.ToJsonString();
    }

    /// <summary>A short list of what a state holds, for the save dialog ("12 equipment slots, 3 advanced dyes…").</summary>
    public static (int Equipment, int Dyed, int Customize, int AdvancedDyes) Count(string stateJson)
    {
        if (JsonNode.Parse(stateJson) is not JsonObject root)
            return default;
        var equipment = 0;
        var dyed = 0;
        if (root["Equipment"] is JsonObject eq)
            foreach (var (_, v) in eq)
                if (v is JsonObject slot && slot.ContainsKey("ItemId"))
                {
                    equipment++;
                    if (Number(slot["Stain"]) > 0 || Number(slot["Stain2"]) > 0)
                        dyed++;
                }

        var customize = root["Customize"] is JsonObject c ? c.Count(kv => kv.Value is JsonObject o && o.ContainsKey("Value")) : 0;
        var materials = root["Materials"] is JsonObject m ? m.Count : 0;
        return (equipment, dyed, customize, materials);
    }

    private static void ClearAll(JsonNode? section, params string[] flags)
    {
        if (section is not JsonObject obj)
            return;
        foreach (var (_, v) in obj)
            if (v is JsonObject entry)
                foreach (var flag in flags)
                    if (entry.ContainsKey(flag))
                        entry[flag] = false;
    }

    private static long Number(JsonNode? n)
        => n is JsonValue v && v.TryGetValue<long>(out var l) ? l : 0;
}
