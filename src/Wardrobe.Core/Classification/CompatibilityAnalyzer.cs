using Wardrobe.Contracts.Library;

namespace Wardrobe.Core.Classification;

public enum BodyGender
{
    Male,
    Female,
}

public sealed record RaceModel(string Code, string Name, string TagName, BodyGender Gender, bool Npc);

/// <summary>
/// Stage C: compatibility evidence from the files themselves. Records which race/gender models a mod ships
/// (from model and body paths, which are race-specific) and checks the body frameworks named in the mod's text
/// (stage B tags) against those genders. This is evidence, not proof: Penumbra's racial deformation and EQDP
/// manipulations let one model serve several races, and nothing in a path identifies a body framework.
/// </summary>
public static class CompatibilityAnalyzer
{
    public const string Stage = "C:files";
    public const int Version = 1;
    public const string RaceTagPrefix = "race:";
    public const string MismatchTag = "check:body-mismatch";
    public const string GenderTagPrefix = "gender:";

    private static readonly Dictionary<string, RaceModel> Races = BuildRaces();

    /// <summary>Gender each body framework is made for. Frameworks not listed here are never checked.</summary>
    public static readonly IReadOnlyDictionary<string, BodyGender> FrameworkGender = new Dictionary<string, BodyGender>(StringComparer.Ordinal)
    {
        ["body:bibo+"] = BodyGender.Female,
        ["body:gen3"] = BodyGender.Female,
        ["body:gen2"] = BodyGender.Female,
        ["body:yab"] = BodyGender.Female,
        ["body:rue"] = BodyGender.Female,
        ["body:lavabod"] = BodyGender.Female,
        ["body:pythia"] = BodyGender.Female,
        ["body:tbse"] = BodyGender.Male,
    };

    public static RaceModel? Race(string? code) => code is not null && Races.TryGetValue(code, out var r) ? r : null;

    public sealed record Result(IReadOnlyList<DerivedTag> FileTags, IReadOnlyList<DerivedTag> TextTags);

    public static Result Analyze(IEnumerable<GameResource> resources, IReadOnlyList<DerivedTag> textTags)
    {
        var byRace = new Dictionary<RaceModel, int>();
        var bodyRaces = new HashSet<RaceModel>(); // races seen outside accessories: these decide the gender
        foreach (var r in resources)
        {
            if (!IsRaceSpecific(r) || Race(r.RaceCode) is not { } race)
                continue;
            byRace[race] = byRace.GetValueOrDefault(race) + 1;
            if (r.Domain != ResourceDomain.Accessory)
                bodyRaces.Add(race);
        }

        var fileTags = byRace
            .OrderBy(kv => kv.Key.Code, StringComparer.Ordinal)
            .Select(kv => new DerivedTag(RaceTagPrefix + kv.Key.TagName, 0.95, Stage,
                [$"{kv.Value} model/body file{(kv.Value == 1 ? "" : "s")} for c{kv.Key.Code} ({kv.Key.Name})"]))
            .ToList();

        // Accessory models are shared by both genders (most rings/earrings exist only as c0101), so they never decide it.
        var genders = bodyRaces.Select(r => r.Gender).ToHashSet();
        foreach (var g in genders.Order())
            fileTags.Add(new DerivedTag(GenderTagPrefix + Label(g), 0.95, Stage,
                [$"Gear/body files for {Label(g)} models: {string.Join(", ", bodyRaces.Where(r => r.Gender == g).Select(r => "c" + r.Code).Order(StringComparer.Ordinal))}"]));
        if (genders.Count != 1)
            return new Result(fileTags, textTags); // no gear/body files, or both genders: nothing to check

        var only = genders.Single();
        var codes = string.Join(", ", bodyRaces.Select(r => "c" + r.Code).Order(StringComparer.Ordinal));
        var checkedTags = new List<DerivedTag>(textTags.Count);
        var mismatches = new List<string>();
        foreach (var t in textTags)
        {
            if (!FrameworkGender.TryGetValue(t.Tag, out var expected))
            {
                checkedTags.Add(t);
                continue;
            }

            if (expected == only)
            {
                checkedTags.Add(t with { Evidence = [.. t.Evidence, $"Consistent with the files: {Label(only)} models only ({codes})"] });
            }
            else
            {
                checkedTags.Add(t with
                {
                    Confidence = Math.Min(t.Confidence, 0.3),
                    Evidence = [.. t.Evidence, $"But the files are for {Label(only)} models only ({codes}); {Framework(t.Tag)} is a {Label(expected)} body. Probably a credit, or a size/version you did not install."],
                });
                mismatches.Add($"Mentions {Framework(t.Tag)} ({Label(expected)} body) but only has {Label(only)} model files ({codes})");
            }
        }

        if (mismatches.Count > 0)
            fileTags.Add(new DerivedTag(MismatchTag, 0.9, Stage, mismatches));

        return new Result(fileTags, checkedTags);
    }

    /// <summary>
    /// Only paths whose race code decides which race loads them: models, and anything under chara/human/cXXXX.
    /// Gear materials and textures carry a race code in their name but are shared by every race that uses the model.
    /// </summary>
    public static bool IsRaceSpecific(GameResource r) => r.Domain switch
    {
        ResourceDomain.Equipment or ResourceDomain.Accessory => r.Extension == "mdl",
        ResourceDomain.Human => r.Part is "body" or "face" or "hair" or "tail" or "zear",
        _ => false,
    };

    private static string Label(BodyGender g) => g == BodyGender.Female ? "female" : "male";

    private static string Framework(string tag) => tag.StartsWith("body:", StringComparison.Ordinal) ? tag[5..].ToUpperInvariant() switch
    {
        "BIBO+" => "Bibo+",
        "LAVABOD" => "Lavabod",
        "PYTHIA" => "Pythia",
        "RUE" => "Rue",
        var other => other,
    } : tag;

    private static Dictionary<string, RaceModel> BuildRaces()
    {
        (string Name, string Tag)[] clans =
        [
            ("Hyur Midlander", "midlander"), ("Hyur Highlander", "highlander"), ("Elezen", "elezen"), ("Miqo'te", "miqote"),
            ("Roegadyn", "roegadyn"), ("Lalafell", "lalafell"), ("Au Ra", "aura"), ("Hrothgar", "hrothgar"), ("Viera", "viera"),
        ];

        var map = new Dictionary<string, RaceModel>(StringComparer.Ordinal);
        for (var i = 0; i < clans.Length; i++)
        {
            foreach (var gender in new[] { BodyGender.Male, BodyGender.Female })
            {
                var n = i * 2 + (gender == BodyGender.Male ? 1 : 2); // c01 male midlander, c02 female midlander, …
                var suffix = gender == BodyGender.Male ? "m" : "f";
                var sign = gender == BodyGender.Male ? "♂" : "♀";
                map[$"{n:00}01"] = new RaceModel($"{n:00}01", $"{clans[i].Name} {sign}", $"{clans[i].Tag}-{suffix}", gender, false);
                map[$"{n:00}04"] = new RaceModel($"{n:00}04", $"{clans[i].Name} {sign} NPC", $"{clans[i].Tag}-{suffix}-npc", gender, true);
            }
        }

        return map;
    }
}
