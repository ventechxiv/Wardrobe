namespace Wardrobe.Core.Classification;

/// <summary>
/// Stage B vocabulary. Edit freely, then bump <see cref="MetadataClassifier.Version"/> so mods are re-analysed.
/// Terms are matched as whole words (case-insensitive); spaces/hyphens/underscores are interchangeable and a
/// plural "s"/"es" is allowed. Built from the user's library vocabulary (2026-12-01) plus common modding terms.
/// </summary>
public static class MetadataDictionary
{
    /// <summary>
    /// Refines or adds a category, but only when stage A (game files) already found one of <see cref="RequiresAny"/>
    /// (or a child of it). Text alone never creates a category the files don't support.
    /// </summary>
    public sealed record CategoryRule(string Key, string[] Terms, string[] RequiresAny);

    /// <summary>Adds a searchable tag. Tags describe compatibility/style; they never change categories.</summary>
    public sealed record TagRule(string Tag, string[] Terms, bool AllowDescription = true);

    private static readonly string[] Body = ["clothing/tops"];
    private static readonly string[] Legs = ["clothing/bottoms"];
    private static readonly string[] BodyOrLegs = ["clothing/tops", "clothing/bottoms"];
    private static readonly string[] Feet = ["clothing/shoes"];
    private static readonly string[] AnyClothing = ["clothing", "accessories"];

    public static readonly IReadOnlyList<CategoryRule> Categories =
    [
        new("clothing/tops/crop-tops", ["crop top", "croptop", "crop", "cropped", "crop hoodie", "bralette", "tube top"], Body),
        new("clothing/tops/sweaters", ["sweater", "hoodie", "jumper", "cardigan", "pullover", "knit", "turtleneck"], Body),
        new("clothing/tops/jackets", ["jacket", "blazer", "bomber", "windbreaker", "vest"], Body),
        new("clothing/tops/coats", ["coat", "trench", "overcoat", "parka", "cloak", "cape"], Body),
        new("clothing/tops/shirts", ["shirt", "t shirt", "tshirt", "tee", "blouse", "button up", "tank top", "camisole", "corset"], Body),
        new("clothing/dresses", ["dress", "gown", "sundress", "qipao", "cheongsam", "kimono"], Body),
        new("clothing/swimwear", ["swimsuit", "swimwear", "bikini", "one piece swimsuit", "monokini"], BodyOrLegs),
        new("clothing/lingerie", ["lingerie", "bra", "panty", "panties", "garter", "thong", "negligee", "babydoll", "teddy"], BodyOrLegs),
        new("clothing/bottoms/skirts", ["skirt", "miniskirt", "mini skirt", "skort"], Legs),
        new("clothing/bottoms/pants", ["pants", "trousers", "jeans", "leggings", "slacks", "joggers", "cargo"], Legs),
        new("clothing/bottoms/shorts", ["shorts", "hotpants", "hot pants", "bloomers"], Legs),
        new("clothing/shoes/heels", ["heels", "high heels", "pumps", "stilettos", "platforms", "wedges"], Feet),
        new("clothing/shoes/boots", ["boots", "thigh highs", "knee highs", "booties"], Feet),

        new("accessories/belts", ["belt", "harness"], AnyClothing),
        new("accessories/bags", ["bag", "purse", "backpack", "satchel", "pouch"], AnyClothing),
        new("accessories/glasses", ["glasses", "spectacles", "sunglasses", "goggles", "monocle"], ["accessories/hats", "accessories"]),
        new("accessories/chokers", ["choker"], ["accessories/necklaces", "clothing/tops"]),
        new("accessories/collars", ["collar"], ["accessories/necklaces", "clothing/tops"]),

        new("appearance/makeup", ["makeup", "make up", "lipstick", "eyeliner", "eyeshadow", "blush", "lashes", "eyelashes", "freckles"], ["appearance/faces", "appearance/skin"]),
        new("appearance/tattoos", ["tattoo", "tattoos", "face paint", "facepaint", "body paint"], ["appearance"]),
        new("appearance/scars", ["scar", "scars"], ["appearance"]),
        new("appearance/nails", ["nails", "manicure", "claws"], ["clothing/gloves", "appearance/skin", "appearance/body-replacements", "accessories/rings"]),
        new("appearance/horns", ["horns", "horn"], ["appearance", "accessories/hats"]),
        new("appearance/teeth", ["teeth", "fang", "fangs", "tooth"], ["appearance/faces"]),

        new("animations/couple", ["couple", "duo", "partner", "two person", "2 person"], ["animations"]),
        new("animations/walking", ["walk", "walking"], ["animations"]),
        // Not plain "run" or "sprint": matched "Home Run" and "Sprint VFX" in the user's library.
        new("animations/running", ["running", "run cycle", "jog", "jogging"], ["animations"]),
    ];

    /// <summary>Body frameworks: the most frequent compatibility signal in the user's library.</summary>
    public static readonly IReadOnlyList<TagRule> Tags =
    [
        new("body:bibo+", ["bibo", "bibo+", "bibo plus", "bibopube"]),
        new("body:tbse", ["tbse", "the body se"]), // not plain "the body": too common in descriptions
        new("body:yab", ["yab", "yet another body"]),
        new("body:rue", ["rue"]),
        new("body:gen3", ["gen3", "gen 3", "tight&firm", "tight & firm", "t&f"]),
        new("body:gen2", ["gen2", "gen 2"]),
        new("body:lavabod", ["lavabod"]),
        new("body:pythia", ["pythia"]),
        new("body:hrbody", ["hrbody", "hr body"]),

        // Skin features (not categories: Au Ra scale mods are skin/face textures).
        new("feature:scales", ["scales", "scale"], AllowDescription: false),
    ];
}
