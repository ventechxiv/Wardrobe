using System.Text.RegularExpressions;
using Wardrobe.Contracts.Library;

namespace Wardrobe.Core.Resources;

/// <summary>
/// Decodes FFXIV game paths into what they affect, from the path text alone.
/// Patterns follow the game's path conventions as observed in the user's library (~40k paths);
/// item names and model-to-item mapping need game data and come later.
/// </summary>
public static partial class GamePathParser
{
    /// <summary>Equipment slots encoded in file names (c####e####_slot).</summary>
    public static readonly IReadOnlyDictionary<string, string> EquipmentSlots = new Dictionary<string, string>
    {
        ["met"] = "Head",
        ["top"] = "Body",
        ["glv"] = "Hands",
        ["dwn"] = "Legs",
        ["sho"] = "Feet",
    };

    /// <summary>Accessory slots encoded in file names (c####a####_slot).</summary>
    public static readonly IReadOnlyDictionary<string, string> AccessorySlots = new Dictionary<string, string>
    {
        ["ear"] = "Ears",
        ["nek"] = "Neck",
        ["wrs"] = "Wrists",
        ["rir"] = "Right ring",
        ["ril"] = "Left ring",
    };

    public static string Normalize(string path) => GamePaths.Normalize(path);

    public static GameResource Parse(string rawPath)
    {
        var path = Normalize(rawPath);
        var ext = Path.GetExtension(path).TrimStart('.');
        var name = Path.GetFileNameWithoutExtension(path);

        Match m;
        if ((m = EquipmentRx().Match(path)).Success)
        {
            var slot = SlotRx().Match(path);
            return new(path, ResourceDomain.Equipment, ext, slot.Success ? slot.Groups["race"].Value : null,
                Int(m.Groups["id"].Value), slot.Success && slot.Groups["kind"].Value == "e" ? slot.Groups["slot"].Value : null, null, null, name);
        }

        if ((m = AccessoryRx().Match(path)).Success)
        {
            var slot = SlotRx().Match(path);
            return new(path, ResourceDomain.Accessory, ext, slot.Success ? slot.Groups["race"].Value : null,
                Int(m.Groups["id"].Value), slot.Success && slot.Groups["kind"].Value == "a" ? slot.Groups["slot"].Value : null, null, null, name);
        }

        if ((m = WeaponRx().Match(path)).Success)
            return new(path, ResourceDomain.Weapon, ext, null, Int(m.Groups["id"].Value), null, null, BodyBase(path), name);

        if ((m = HumanObjRx().Match(path)).Success)
        {
            var part = m.Groups["part"].Value;
            if (part == "face" && name.Contains("_iri_", StringComparison.Ordinal))
                part = "eye";
            return new(path, ResourceDomain.Human, ext, m.Groups["race"].Value, Int(m.Groups["id"].Value), null, part, null, name);
        }

        if ((m = HumanBodyAnimRx().Match(path)).Success)
            return new(path, ResourceDomain.Human, ext, m.Groups["race"].Value, null, null, "animation",
                $"{m.Groups["set"].Value}/{m.Groups["sub"].Value}", name);

        if ((m = HumanFaceAnimRx().Match(path)).Success)
            return new(path, ResourceDomain.Human, ext, m.Groups["race"].Value, null, null, "facial", m.Groups["sub"].Value, name);

        if ((m = HumanSkeletonRx().Match(path)).Success)
            return new(path, ResourceDomain.Human, ext, m.Groups["race"].Value, null, null, "skeleton", m.Groups["sub"].Value, name);

        if ((m = HumanOtherRx().Match(path)).Success)
            return new(path, ResourceDomain.Human, ext, m.Groups["race"].Value, null, null, m.Groups["part"].Value, null, name);

        if ((m = MonsterRx().Match(path)).Success)
            return new(path, ResourceDomain.Monster, ext, null, Int(m.Groups["id"].Value), null, Sub(path, 3), BodyBase(path), name);

        if ((m = DemihumanRx().Match(path)).Success)
            return new(path, ResourceDomain.Demihuman, ext, null, Int(m.Groups["id"].Value), DemiSlotRx().Match(path) is { Success: true } s ? s.Groups["slot"].Value : null, null, null, name);

        if (path.StartsWith("chara/common/", StringComparison.Ordinal))
            return new(path, ResourceDomain.CommonTexture, ext, null, null, null, null, Sub(path, 2), name);

        if (path.StartsWith("chara/action/", StringComparison.Ordinal))
            return new(path, ResourceDomain.ActionTimeline, ext, null, null, null, null, Sub(path, 2), name);

        var top = path.Split('/', 2)[0];
        var domain = top switch
        {
            "vfx" => ResourceDomain.Vfx,
            "sound" => ResourceDomain.Sound,
            "music" => ResourceDomain.Music,
            "ui" => ResourceDomain.Ui,
            "bg" or "bgcommon" => ResourceDomain.Background,
            "shader" => ResourceDomain.Shader,
            _ when path.Contains('/') && ext.Length > 0 => ResourceDomain.Custom,
            _ => ResourceDomain.Unknown,
        };
        return new(path, domain, ext, null, null, null, null, domain == ResourceDomain.Custom ? top : Sub(path, 1), name);
    }

    /// <summary>"b0001" from .../obj/body/b0001/... (weapon body or monster base), else null.</summary>
    private static string? BodyBase(string path) => BodyBaseRx().Match(path) is { Success: true } b ? "b" + b.Groups["b"].Value : null;

    [GeneratedRegex(@"/obj/body/b(?<b>\d{4})/")]
    private static partial Regex BodyBaseRx();

    private static int? Int(string s) => int.TryParse(s, out var i) ? i : null;

    private static string? Sub(string path, int index)
    {
        var parts = path.Split('/');
        return parts.Length > index + 1 ? parts[index] : null;
    }

    [GeneratedRegex(@"^chara/equipment/e(?<id>\d{4})/")]
    private static partial Regex EquipmentRx();

    [GeneratedRegex(@"^chara/accessory/a(?<id>\d{4})/")]
    private static partial Regex AccessoryRx();

    [GeneratedRegex(@"c(?<race>\d{4})(?<kind>[ea])\d{4}_(?<slot>met|top|glv|dwn|sho|ear|nek|wrs|rir|ril)(?![a-z])")]
    private static partial Regex SlotRx();

    [GeneratedRegex(@"^chara/weapon/w(?<id>\d{4})/")]
    private static partial Regex WeaponRx();

    [GeneratedRegex(@"^chara/human/c(?<race>\d{4})/obj/(?<part>hair|face|body|tail|zear)/[hfbtz](?<id>\d{4})/")]
    private static partial Regex HumanObjRx();

    [GeneratedRegex(@"^chara/human/c(?<race>\d{4})/animation/a\d{4}/(?<set>[^/]+)/(?<sub>[^/]+)/")]
    private static partial Regex HumanBodyAnimRx();

    [GeneratedRegex(@"^chara/human/c(?<race>\d{4})/animation/f\d{4}/(?<sub>[^/]+)/")]
    private static partial Regex HumanFaceAnimRx();

    [GeneratedRegex(@"^chara/human/c(?<race>\d{4})/skeleton/(?<sub>[^/]+)/")]
    private static partial Regex HumanSkeletonRx();

    [GeneratedRegex(@"^chara/human/c(?<race>\d{4})/(?<part>[^/]+)/")]
    private static partial Regex HumanOtherRx();

    [GeneratedRegex(@"^chara/monster/m(?<id>\d{4})/")]
    private static partial Regex MonsterRx();

    [GeneratedRegex(@"^chara/demihuman/d(?<id>\d{4})/")]
    private static partial Regex DemihumanRx();

    [GeneratedRegex(@"d\d{4}e\d{4}_(?<slot>met|top|glv|dwn|sho)(?![a-z])")]
    private static partial Regex DemiSlotRx();
}
