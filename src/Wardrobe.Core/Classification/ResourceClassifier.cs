using Wardrobe.Contracts.GameData;
using Wardrobe.Contracts.Library;

namespace Wardrobe.Core.Classification;

/// <summary>
/// Stage A classification: categories derived only from the game resources a mod changes.
/// Deterministic and explainable: every claim lists sample paths as evidence.
/// It cannot tell garment styles apart (shirt vs. coat, skirt vs. pants); those stay at the
/// parent category (Tops, Bottoms) until metadata or image stages refine them.
/// </summary>
public static class ResourceClassifier
{
    /// <summary>Bump whenever rules change so stored analyses are recomputed.</summary>
    /// <remarks>v2: game data names mounts/minions/fashion accessories; removed the m8xxx "props" guess (they are minions).</remarks>
    public const int Version = 2;

    public const string Stage = "A:resources";

    /// <summary>A category is primary when it holds at least this share of the mod's weighted resources.</summary>
    public const double PrimaryShare = 0.10;

    private const int MaxEvidence = 3;

    /// <param name="resolve">Optional game-data lookup; without it, creatures stay unresolved and evidence has no item names.</param>
    public static IReadOnlyList<CategoryClaim> Classify(
        IEnumerable<GameResource> resources,
        IReadOnlyDictionary<string, int>? manipulations = null,
        Func<GameResource, IReadOnlyList<AffectedItem>>? resolve = null)
    {
        var acc = new Dictionary<string, Accumulator>();

        // Rsp = racial scaling parameters (height/body size). Other manipulation types (Eqdp, Eqp, Est, Imc,
        // Atr, Shp, Atch, Gmp) support gear and body frameworks and are not category evidence on their own.
        if (manipulations is not null && manipulations.TryGetValue("Rsp", out var rsp) && rsp > 0)
            acc["appearance/body-scaling"] = new Accumulator { Score = 0.8, MaxWeight = 0.8, Files = rsp, Evidence = { $"Racial scaling manipulations: Rsp×{rsp}" } };

        foreach (var r in resources)
        {
            var resolved = resolve?.Invoke(r) ?? [];
            if (Rule(r, resolved) is not { } hit)
                continue;
            var weight = TypeWeight(r.Extension) * hit.Strength;
            if (!acc.TryGetValue(hit.Key, out var a))
                acc[hit.Key] = a = new Accumulator();
            a.Score += weight;
            a.MaxWeight = Math.Max(a.MaxWeight, weight);
            a.Files++;
            if (a.Evidence.Count < MaxEvidence)
                a.Evidence.Add($"{hit.Reason}{Named(resolved)}: {r.Path}");
        }

        if (acc.Count == 0)
            return [];

        var total = acc.Values.Sum(a => a.Score);
        var claims = acc
            .Select(kv =>
            {
                var share = kv.Value.Score / total;
                var primary = share >= PrimaryShare && kv.Value.MaxWeight >= 0.45;
                return new CategoryClaim(kv.Key, Math.Round(Math.Min(0.95, kv.Value.MaxWeight), 2), primary, kv.Value.Files, Stage, kv.Value.Evidence);
            })
            .ToList();

        // Every classified mod has at least one primary category: promote the strongest.
        if (!claims.Any(c => c.IsPrimary))
        {
            var best = claims.OrderByDescending(c => acc[c.CategoryKey].Score).First();
            claims[claims.IndexOf(best)] = best with { IsPrimary = true };
        }

        AddFullOutfit(claims);
        return claims.OrderByDescending(c => c.IsPrimary).ThenByDescending(c => c.Confidence).ThenBy(c => c.CategoryKey).ToList();
    }

    /// <summary>Body + legs together, with hands or feet, reads as a full outfit (in addition to the slot categories).</summary>
    private static void AddFullOutfit(List<CategoryClaim> claims)
    {
        var primary = claims.Where(c => c.IsPrimary).Select(c => c.CategoryKey).ToHashSet();
        if (primary.Contains("clothing/tops") && primary.Contains("clothing/bottoms")
            && (primary.Contains("clothing/shoes") || primary.Contains("clothing/gloves")))
        {
            var slots = claims.Where(c => c.CategoryKey is "clothing/tops" or "clothing/bottoms" or "clothing/shoes" or "clothing/gloves").ToList();
            claims.Add(new CategoryClaim("clothing/full-outfits", slots.Min(c => c.Confidence), true, slots.Sum(c => c.FileCount), Stage,
                ["Replaces body, legs and hands/feet gear together"]));
        }
    }

    private sealed class Accumulator
    {
        public double Score;
        public double MaxWeight;
        public int Files;
        public readonly List<string> Evidence = new();
    }

    private readonly record struct Hit(string Key, double Strength, string Reason);

    /// <summary>How strongly a file type indicates what a mod is "about".</summary>
    private static double TypeWeight(string ext) => ext switch
    {
        "mdl" => 1.0,
        "pap" or "tmb" => 1.0,
        "scd" => 0.9,
        "avfx" => 0.8,
        "mtrl" => 0.6,
        "tex" or "atex" => 0.5,
        "sklb" or "phyb" or "eid" or "pbd" or "skp" => 0.4,
        _ => 0.3,
    };

    /// <summary>
    /// Monster/demihuman models are shared by mounts, minions and fashion accessories; game data says which.
    /// A model used by several kinds is classified by the most specific use: mount, then minion, then accessory.
    /// </summary>
    private static Hit CreatureRule(GameResource r, IReadOnlyList<AffectedItem> resolved)
    {
        var model = $"{(r.Domain == ResourceDomain.Monster ? "m" : "d")}{r.PrimaryId:0000}";
        if (resolved.Any(i => i.Kind == GameEntityKind.Mount))
            return new Hit("other/mounts", 1, $"Mount model {model}");
        if (resolved.Any(i => i.Kind == GameEntityKind.Minion))
            return new Hit("other/minions", 1, $"Minion model {model}");
        if (resolved.Any(i => i.Kind == GameEntityKind.FashionAccessory))
            return new Hit("accessories/fashion", 1, $"Fashion accessory model {model}");
        return new Hit("other/creatures", 1, $"Monster/NPC model {model} (not a mount, minion or fashion accessory in game data)");
    }

    /// <summary>" (Name1, Name2 +3)" for evidence lines.</summary>
    private static string Named(IReadOnlyList<AffectedItem> resolved)
    {
        if (resolved.Count == 0)
            return string.Empty;
        var names = resolved.Select(i => i.Name).Distinct().ToList();
        return names.Count <= 2 ? $" ({string.Join(", ", names)})" : $" ({names[0]}, {names[1]} +{names.Count - 2})";
    }

    private static Hit? Rule(GameResource r, IReadOnlyList<AffectedItem> resolved) => r.Domain switch
    {
        ResourceDomain.Equipment => r.Slot switch
        {
            "met" => new Hit("accessories/hats", 1, "Head gear"),
            "top" => new Hit("clothing/tops", 1, "Body gear"),
            "glv" => new Hit("clothing/gloves", 1, "Hand gear"),
            "dwn" => new Hit("clothing/bottoms", 1, "Leg gear"),
            "sho" => new Hit("clothing/shoes", 1, "Foot gear"),
            _ => new Hit("clothing", 0.6, "Equipment (slot not in path)"),
        },
        ResourceDomain.Accessory => r.Slot switch
        {
            "ear" => new Hit("accessories/earrings", 1, "Earring slot"),
            "nek" => new Hit("accessories/necklaces", 1, "Necklace slot"),
            "wrs" => new Hit("accessories/bracelets", 1, "Bracelet slot"),
            "rir" or "ril" => new Hit("accessories/rings", 1, "Ring slot"),
            _ => new Hit("accessories/other", 0.6, "Accessory (slot not in path)"),
        },
        ResourceDomain.Weapon => new Hit("other/weapons", 1, "Weapon model"),
        ResourceDomain.Human => HumanRule(r),
        ResourceDomain.Monster or ResourceDomain.Demihuman => CreatureRule(r, resolved),
        ResourceDomain.CommonTexture => CommonRule(r),
        ResourceDomain.ActionTimeline => r.Section switch
        {
            "emote" => new Hit("animations/emotes", 1, "Emote timeline"),
            _ => new Hit("animations/combat", 0.8, $"Action timeline ({r.Section})"),
        },
        ResourceDomain.Vfx => r.Section is "action" or "ability" or "ws" or "magic"
            ? new Hit("other/job-effects", 1, "Action VFX")
            : new Hit("other/vfx", 1, "VFX"),
        ResourceDomain.Sound => r.Section == "voice"
            ? new Hit("other/voice", 1, "Voice line")
            : new Hit("other/sound-effects", 1, "Sound"),
        ResourceDomain.Music => new Hit("other/music", 1, "Music"),
        ResourceDomain.Ui => new Hit("other/ui", 1, "UI asset"),
        ResourceDomain.Background => r.Path.StartsWith("bgcommon/hou/", StringComparison.Ordinal)
            ? new Hit("other/furniture", 1, "Housing item")
            : new Hit("other/environment", 1, "Environment"),
        ResourceDomain.Shader => (r.Name ?? "") switch
        {
            var n when n.Contains("iris", StringComparison.Ordinal) => new Hit("appearance/eyes", 0.8, "Iris shader"),
            var n when n.Contains("skin", StringComparison.Ordinal) => new Hit("appearance/skin", 0.8, "Skin shader"),
            var n when n.Contains("hair", StringComparison.Ordinal) => new Hit("appearance/hair", 0.8, "Hair shader"),
            _ => new Hit("other/utilities", 0.6, "Shader"),
        },
        ResourceDomain.Custom => new Hit("other/shared-resources", 0.3, "Custom path used by the mod's own files"),
        _ => null,
    };

    private static Hit? HumanRule(GameResource r) => r.Part switch
    {
        "hair" => new Hit("appearance/hair", 1, "Hair"),
        "eye" => new Hit("appearance/eyes", 1, "Iris material"),
        "face" => r.Extension == "mdl"
            ? new Hit("appearance/faces", 1, "Face model")
            : new Hit("appearance/faces", 0.9, "Face texture/material"),
        "body" => r.Extension == "mdl"
            ? new Hit("appearance/body-replacements", 1, "Body model")
            : new Hit("appearance/skin", 1, "Body texture/material"),
        "tail" => new Hit("appearance/tails", 1, "Tail"),
        "zear" => new Hit("appearance/ears", 1, "Ears"),
        "facial" => new Hit("animations/facial-expressions", 1, "Facial animation"),
        "skeleton" => new Hit("other/shared-resources", 0.5, "Skeleton/physics"),
        "animation" => AnimationRule(r),
        _ => new Hit("appearance", 0.5, $"Character resource ({r.Part})"),
    };

    private static Hit AnimationRule(GameResource r)
    {
        var sub = r.Section?.Split('/').LastOrDefault() ?? string.Empty;
        var name = r.Name ?? string.Empty;
        bool Has(string s) => name.Contains(s, StringComparison.Ordinal);

        if (sub is "ws" or "ability" or "limitbreak" or "magic" or "battle")
            return new Hit("animations/combat", 1, "Combat animation");
        if (sub == "resident")
        {
            if (Has("idle")) return new Hit("animations/idles", 1, "Idle animation");
            if (Has("run")) return new Hit("animations/running", 1, "Run animation");
            if (Has("walk") || Has("move")) return new Hit("animations/walking", 1, "Walk animation");
            return new Hit("animations/idles", 0.6, "Resident animation");
        }

        if (Has("dance")) return new Hit("animations/dancing", 1, "Dance animation");
        if (Has("s_pose") || Has("j_pose") || Has("chair")) return new Hit("animations/sitting", 1, "Sit/ground-sit pose");
        if (Has("l_pose") || Has("sleep") || Has("doze")) return new Hit("animations/sleeping", 1, "Doze/lying pose");
        if (name.StartsWith("pose", StringComparison.Ordinal) || Has("cpose")) return new Hit("animations/poses", 1, "Idle pose");
        return new Hit("animations/emotes", 1, "Emote animation");
    }

    private static Hit CommonRule(GameResource r)
    {
        var name = r.Name ?? string.Empty;
        if (name.StartsWith("eye", StringComparison.Ordinal) || name.StartsWith("catchlight", StringComparison.Ordinal))
            return new Hit("appearance/eyes", 1, "Shared eye texture");
        if (name.Contains("decal", StringComparison.Ordinal))
            return new Hit("appearance/tattoos", 1, "Face/body decal");
        if (name.StartsWith("skin", StringComparison.Ordinal))
            return new Hit("appearance/skin", 1, "Shared skin texture");
        return new Hit("other/shared-resources", 0.5, "Shared character texture");
    }
}
