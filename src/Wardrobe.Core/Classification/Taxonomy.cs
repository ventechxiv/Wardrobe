using Wardrobe.Contracts.Library;

namespace Wardrobe.Core.Classification;

/// <summary>
/// Built-in hierarchical categories. Keys are stable identifiers stored in the database;
/// names may change freely. Users can add their own categories later (separate table rows).
/// </summary>
public static class Taxonomy
{
    public const string Unclassified = "other/unclassified";

    public static readonly IReadOnlyList<CategoryDefinition> BuiltIn = Build();

    private static readonly Dictionary<string, CategoryDefinition> ByKey = BuiltIn.ToDictionary(c => c.Key);

    public static CategoryDefinition? Find(string key) => ByKey.GetValueOrDefault(key);

    public static string NameOf(string key) => ByKey.TryGetValue(key, out var c) ? c.Name : key;

    /// <summary>
    /// The key and all its ancestors, most specific first. Categories the user made are not in the built-in list; their keys are paths
    /// under their parent ("clothing/tops/u-crop-hoodies"), so their parent is the key up to the last '/'.
    /// </summary>
    public static IEnumerable<string> SelfAndAncestors(string key)
    {
        for (var k = key; k is not null; k = ByKey.TryGetValue(k, out var def) ? def.ParentKey : PathParent(k))
            yield return k;
    }

    private static string? PathParent(string key)
        => key.LastIndexOf('/') is var i and > 0 ? key[..i] : null;

    private static List<CategoryDefinition> Build()
    {
        var list = new List<CategoryDefinition>();
        var order = 0;

        void Group(string key, string name, params (string Key, string Name, (string Key, string Name)[] Children)[] items)
        {
            list.Add(new CategoryDefinition(key, name, null, order++));
            foreach (var (k, n, children) in items)
            {
                list.Add(new CategoryDefinition($"{key}/{k}", n, key, order++));
                foreach (var (ck, cn) in children)
                    list.Add(new CategoryDefinition($"{key}/{k}/{ck}", cn, $"{key}/{k}", order++));
            }
        }

        (string, string, (string, string)[]) L(string k, string n, params (string, string)[] children) => (k, n, children);

        Group("clothing", "Clothing",
            L("tops", "Tops", ("shirts", "Shirts"), ("crop-tops", "Crop tops"), ("sweaters", "Sweaters"), ("jackets", "Jackets"), ("coats", "Coats")),
            L("dresses", "Dresses"),
            L("bottoms", "Bottoms", ("skirts", "Skirts"), ("pants", "Pants"), ("shorts", "Shorts")),
            L("swimwear", "Swimwear"),
            L("lingerie", "Lingerie"),
            L("gloves", "Gloves"),
            L("shoes", "Shoes", ("heels", "Heels"), ("boots", "Boots")),
            L("full-outfits", "Full outfits"));

        Group("accessories", "Accessories",
            L("hats", "Hats"), L("glasses", "Glasses"), L("earrings", "Earrings"), L("necklaces", "Necklaces"),
            L("chokers", "Chokers"), L("collars", "Collars"), L("bracelets", "Bracelets"), L("rings", "Rings"),
            L("belts", "Belts"), L("bags", "Bags"), L("fashion", "Fashion accessories"), L("other", "Other accessories"));

        Group("appearance", "Character appearance",
            L("hair", "Hair"), L("faces", "Faces"), L("makeup", "Makeup"), L("eyes", "Eyes"), L("skin", "Skin"),
            L("tattoos", "Tattoos & face paint"), L("scars", "Scars"), L("body-replacements", "Body replacements"),
            L("body-scaling", "Body scaling & height"), L("ears", "Ears"), L("tails", "Tails"), L("horns", "Horns"), L("nails", "Nails"), L("teeth", "Teeth"));

        Group("animations", "Animations",
            L("idles", "Idles"), L("walking", "Walking"), L("running", "Running"), L("sitting", "Sitting"),
            L("sleeping", "Sleeping & lying"), L("dancing", "Dancing"), L("emotes", "Emotes"),
            L("facial-expressions", "Facial expressions"), L("combat", "Combat animations"),
            L("couple", "Couple animations"), L("poses", "Poses"));

        Group("other", "Other",
            L("weapons", "Weapons"), L("shields", "Shields"), L("job-effects", "Job effects"), L("vfx", "VFX"),
            L("creatures", "Minions, mounts & monsters"), L("minions", "Minions"), L("mounts", "Mounts"), L("summons", "Summons"),
            L("housing", "Housing"), L("furniture", "Furniture"), L("environment", "Environment"),
            L("music", "Music"), L("sound-effects", "Sound effects"), L("voice", "Voice replacements"),
            L("ui", "UI modifications"), L("body-frameworks", "Body frameworks"), L("shared-resources", "Shared resources"),
            L("compatibility-patches", "Compatibility patches"), L("utilities", "Utilities"), L("unclassified", "Unclassified"));

        return list;
    }
}
