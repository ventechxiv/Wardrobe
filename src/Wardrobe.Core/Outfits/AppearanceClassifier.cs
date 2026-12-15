using Wardrobe.Contracts.Library;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Resources;

namespace Wardrobe.Core.Outfits;

/// <summary>
/// Which part of the character a game file belongs to, from the path alone (the game's own folder conventions), so a mod is sorted by
/// what its files actually change rather than by its name or Wardrobe category. One mod usually has files in several parts.
/// </summary>
public static class AppearanceClassifier
{
    /// <summary>The groups shown in the save dialog and the editor, in order.</summary>
    public static readonly IReadOnlyList<(AppearanceCategory Category, string Name)> Groups =
    [
        (AppearanceCategory.Clothing, "Clothing"),
        (AppearanceCategory.Accessories, "Accessories"),
        (AppearanceCategory.Weapons, "Weapons"),
        (AppearanceCategory.Hair, "Hair"),
        (AppearanceCategory.Body, "Body & frameworks"),
        (AppearanceCategory.BodyScaling, "Body scaling & proportions"),
        (AppearanceCategory.Face, "Face & makeup"),
        (AppearanceCategory.Skin, "Skin & tattoos"),
        (AppearanceCategory.Eyes, "Eyes & eyelashes"),
        (AppearanceCategory.RacialFeatures, "Ears, tails & horns"),
        (AppearanceCategory.NailsTeeth, "Nails & teeth"),
        (AppearanceCategory.Dependencies, "Required dependencies"),
        (AppearanceCategory.Animations, "Animations & poses"),
        (AppearanceCategory.Audio, "Audio & voices"),
        (AppearanceCategory.Other, "Other (effects, UI)"),
    ];

    /// <summary>Capture choices that are not mod groups (they come from Glamourer or the snapshot's settings).</summary>
    public static readonly IReadOnlyList<(AppearanceCategory Category, string Name)> Settings =
    [
        (AppearanceCategory.AdvancedDyes, "Advanced dyes"),
        (AppearanceCategory.ModSettings, "Mod options & priorities"),
    ];

    public static string Name(AppearanceCategory c)
        => Groups.Concat(Settings).FirstOrDefault(g => g.Category == c).Name ?? c.ToString();

    /// <summary>Names of every single part in <paramref name="set"/>.</summary>
    public static IEnumerable<string> Names(AppearanceCategory set)
        => Groups.Concat(Settings).Where(g => (set & g.Category) != 0).Select(g => g.Name);

    /// <summary>The first group a mod with these parts is listed under (its most visible part).</summary>
    public static AppearanceCategory PrimaryGroup(AppearanceCategory set)
    {
        foreach (var (c, _) in Groups)
            if ((set & c) != 0)
                return c;
        return AppearanceCategory.Other;
    }

    public static AppearanceCategory Classify(string gamePath)
    {
        var r = GamePathParser.Parse(gamePath);
        var name = r.Name?.ToLowerInvariant() ?? string.Empty;
        var path = r.Path;
        switch (r.Domain)
        {
            case ResourceDomain.Equipment:
                // Bare body parts that live in the equipment folders (e0000 "smallclothes") still dress the character.
                return AppearanceCategory.Clothing;
            case ResourceDomain.Accessory:
                return AppearanceCategory.Accessories;
            case ResourceDomain.Weapon:
                return AppearanceCategory.Weapons;
            case ResourceDomain.Human:
                return r.Part switch
                {
                    "hair" => AppearanceCategory.Hair,
                    "eye" => AppearanceCategory.Eyes,
                    "face" => FacePart(name),
                    "body" => BodyPart(name),
                    "tail" or "zear" => AppearanceCategory.RacialFeatures,
                    "skeleton" => SkeletonPart(r.Section),
                    "animation" or "facial" => AppearanceCategory.Animations,
                    _ => AppearanceCategory.Body,
                };
            case ResourceDomain.CommonTexture:
                if (path.Contains("decal_face", StringComparison.Ordinal))
                    return AppearanceCategory.Face;
                if (path.Contains("decal_equip", StringComparison.Ordinal))
                    return AppearanceCategory.Clothing;
                if (path.Contains("/eye", StringComparison.Ordinal) || name.Contains("eye", StringComparison.Ordinal))
                    return AppearanceCategory.Eyes;
                if (name.Contains("skin", StringComparison.Ordinal) || path.Contains("/skin", StringComparison.Ordinal))
                    return AppearanceCategory.Skin;
                return AppearanceCategory.Dependencies;
            case ResourceDomain.Custom:
                // Paths invented by mods: almost always body-framework or skin textures other mods' materials point at.
                return AppearanceCategory.Dependencies | (LooksLikeBody(path) ? AppearanceCategory.Body : AppearanceCategory.None);
            case ResourceDomain.ActionTimeline:
                return AppearanceCategory.Animations;
            case ResourceDomain.Sound:
            case ResourceDomain.Music:
                return AppearanceCategory.Audio;
            case ResourceDomain.Shader:
                // Shader packages (iris/skin/hair frameworks) are shared by every character's materials: a look whose materials use a
                // custom shader needs the mod that supplies it, like a body framework.
                return AppearanceCategory.Dependencies;
            case ResourceDomain.Vfx:
            case ResourceDomain.Ui:
            case ResourceDomain.Background:
            case ResourceDomain.Monster:
            case ResourceDomain.Demihuman:
            default:
                return AppearanceCategory.Other;
        }
    }

    /// <summary>Every part the given files belong to (plus nails/teeth when file names say so).</summary>
    public static AppearanceCategory ForPaths(IEnumerable<string> gamePaths)
    {
        var set = AppearanceCategory.None;
        foreach (var p in gamePaths)
            set |= Classify(p);
        return set;
    }

    /// <summary>Parts a mod's name names that its files cannot show (nails and teeth live inside body and face files).</summary>
    public static AppearanceCategory FromName(string modName)
    {
        var n = modName.ToLowerInvariant();
        return n.Contains("nail") || n.Contains("teeth") || n.Contains("fang") || n.Contains("tooth")
            ? AppearanceCategory.NailsTeeth
            : AppearanceCategory.None;
    }

    /// <summary>
    /// Parts from metadata manipulation types: racial scaling (Rsp) changes proportions; attribute/shape (Atr, Shp) switch body or
    /// clothing shape variants; Eqp/Eqdp/Est/Imc/Gmp follow gear.
    /// </summary>
    public static AppearanceCategory FromManipulations(IEnumerable<string> types)
    {
        var set = AppearanceCategory.None;
        foreach (var t in types)
            set |= t.ToLowerInvariant() switch
            {
                "rsp" => AppearanceCategory.BodyScaling,
                "atr" or "shp" or "atch" => AppearanceCategory.Body,
                "eqp" or "eqdp" or "est" or "imc" or "gmp" => AppearanceCategory.Clothing,
                _ => AppearanceCategory.None,
            };
        return set;
    }

    /// <summary>
    /// A shared foundation many looks rely on (a body framework or skin set): its files are body/skin bases, skeletons or invented
    /// texture paths, and it changes no clothing. Wardrobe never switches these off to make room for an outfit.
    /// </summary>
    public static bool IsFoundation(IEnumerable<string> gamePaths)
    {
        var any = false;
        foreach (var p in gamePaths)
        {
            any = true;
            if (!Priority.ActiveResources.IsSharedDependency(p))
                return false;
        }

        return any;
    }

    /// <summary>A shader package (<c>shader/…/*.shpk</c>), which every character's materials share.</summary>
    public static bool IsShader(string gamePath) => GamePathParser.Parse(gamePath).Domain == ResourceDomain.Shader;

    private static AppearanceCategory FacePart(string name)
        => name.Contains("_etc", StringComparison.Ordinal) || name.Contains("_iri", StringComparison.Ordinal) ? AppearanceCategory.Eyes
            : name.Contains("_fac_", StringComparison.Ordinal) && name.EndsWith("_mask", StringComparison.Ordinal) ? AppearanceCategory.Face
            : AppearanceCategory.Face;

    private static AppearanceCategory BodyPart(string name)
        => name.EndsWith("_d", StringComparison.Ordinal) || name.EndsWith("_base", StringComparison.Ordinal) || name.Contains("skin", StringComparison.Ordinal)
            ? AppearanceCategory.Body | AppearanceCategory.Skin
            : AppearanceCategory.Body;

    /// <summary>Skeleton/physics files: chara/human/cXXXX/skeleton/{base,face,hair,met,top}/…</summary>
    private static AppearanceCategory SkeletonPart(string? sub) => sub switch
    {
        "hair" => AppearanceCategory.Hair,
        "face" => AppearanceCategory.Face,
        "met" or "top" => AppearanceCategory.Clothing,
        _ => AppearanceCategory.Body | AppearanceCategory.BodyScaling,
    };

    private static bool LooksLikeBody(string path)
        => path.Contains("bibo", StringComparison.Ordinal) || path.Contains("gen3", StringComparison.Ordinal) || path.Contains("tbse", StringComparison.Ordinal)
           || path.Contains("body", StringComparison.Ordinal) || path.Contains("skin", StringComparison.Ordinal) || path.Contains("yab", StringComparison.Ordinal)
           || path.Contains("rue", StringComparison.Ordinal) || path.Contains("hrbody", StringComparison.Ordinal);
}
