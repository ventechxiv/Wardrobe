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

    /// <summary>The state with everything switched off except the given advanced dye rows, so applying it changes nothing else.</summary>
    public static string AdvancedDyesOnly(string stateJson, IEnumerable<KeyValuePair<string, string>> rows)
    {
        var root = JsonNode.Parse(Filter(stateJson, LookParts.AdvancedDyes)!)!.AsObject();
        root["Materials"] = new JsonObject(rows.Select(r => KeyValuePair.Create(r.Key, JsonNode.Parse(r.Value))));
        return root.ToJsonString();
    }

    /// <summary>
    /// Glamourer customization values (and advanced customization parameters) per appearance part, for recapturing one part of a saved look.
    /// Names follow Glamourer's CustomizeIndex / CustomizeParameterFlag; a name a state does not have is simply skipped.
    /// </summary>
    private static readonly (AppearanceCategory Part, string[] Customize, string[] Parameters)[] CustomizeParts =
    [
        (AppearanceCategory.Hair, ["Hairstyle", "HairColor", "Highlights", "HighlightsColor"], ["HairDiffuse", "HairHighlight"]),
        (AppearanceCategory.Face, ["Face", "Eyebrows", "Nose", "Jaw", "Mouth", "Lipstick", "LipColor", "FacePaint", "FacePaintReversed", "FacePaintColor",
            "FacialFeature1", "FacialFeature2", "FacialFeature3", "FacialFeature4", "FacialFeature5", "FacialFeature6", "FacialFeature7"],
            ["LipDiffuse", "LipOpacity", "FacePaintUvMultiplier", "FacePaintUvOffset"]),
        (AppearanceCategory.Eyes, ["EyeShape", "EyeColorLeft", "EyeColorRight", "SmallIris"], ["LeftEye", "RightEye", "LeftLimbalIntensity", "RightLimbalIntensity", "FeatureColor"]),
        (AppearanceCategory.Skin, ["SkinColor", "LegacyTattoo", "TattooColor"], ["SkinDiffuse", "SkinSpecular", "DecalColor"]),
        (AppearanceCategory.Body, ["Race", "Gender", "Clan", "BodyType", "Height", "BustSize", "MuscleMass"], ["MuscleTone"]),
        (AppearanceCategory.RacialFeatures, ["TailShape"], []),
    ];

    /// <summary>
    /// The saved state with the customization values of <paramref name="parts"/> (hair, face, eyes, skin, body, racial features) taken from
    /// <paramref name="currentJson"/>; equipment, dyes, advanced dyes and every other value keep their saved form.
    /// </summary>
    public static string MergeCustomize(string savedJson, string currentJson, AppearanceCategory parts)
    {
        if (JsonNode.Parse(savedJson) is not JsonObject saved || JsonNode.Parse(currentJson) is not JsonObject current)
            throw new FormatException("A Glamourer look is not a JSON object.");
        foreach (var (part, customize, parameters) in CustomizeParts)
        {
            if ((parts & part) == 0)
                continue;
            Copy(saved, current, "Customize", customize);
            Copy(saved, current, "Parameters", parameters);
        }

        return saved.ToJsonString();
    }

    private static void Copy(JsonObject saved, JsonObject current, string section, string[] keys)
    {
        if (current[section] is not JsonObject from)
            return;
        if (saved[section] is not JsonObject to)
            saved[section] = to = new JsonObject();
        foreach (var key in keys)
            if (from[key] is { } value)
                to[key] = value.DeepClone();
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
