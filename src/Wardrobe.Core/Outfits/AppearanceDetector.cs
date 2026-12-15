using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Core.Library;
using Wardrobe.Core.Priority;
using Wardrobe.Core.Resources;

namespace Wardrobe.Core.Outfits;

/// <summary>A mod found behind the current look.</summary>
public sealed record DetectedMod(
    ModId Mod,
    string Name,
    AppearanceCategory Categories,
    ModEvidence Evidence,
    int WinningFiles,
    IReadOnlyList<string> SamplePaths,
    bool Foundation,
    string Reason)
{
    public ModAppearance ToAppearance(string? version = null) => new(Categories, Evidence, WinningFiles, SamplePaths, version);
}

/// <summary>
/// The mods behind the current look. <see cref="FromCharacter"/> is true when Penumbra listed the files the character has loaded (each
/// mod there is verified); otherwise every enabled mod's analysed files are used and the result is inferred.
/// </summary>
public sealed record AppearanceDetection(
    IReadOnlyList<DetectedMod> Mods,
    bool FromCharacter,
    int LoadedFiles,
    int UnattributedFiles,
    string? Problem)
{
    public static readonly AppearanceDetection Empty = new([], false, 0, 0, null);

    /// <summary>Mods with at least one wanted part. Required dependencies come along whenever "Required dependencies" is wanted.</summary>
    public IReadOnlyList<DetectedMod> For(AppearanceCategory wanted)
        => Mods.Where(m => (m.Categories & wanted & ~AppearanceCategory.Dependencies) != 0
                           || ((wanted & AppearanceCategory.Dependencies) != 0 && (m.Categories & AppearanceCategory.Dependencies) != 0))
            .ToList();
}

/// <summary>
/// Finds every mod contributing to the local player's current appearance — clothing, hair, body, face, skin, racial features and the
/// frameworks they rely on — from what the character actually has loaded (Penumbra's resource list: the winning file of each game path,
/// after options, priorities and collection inheritance). Mods that may contribute without being visible there (file swaps, metadata such as
/// racial scaling) are added as inferred. Categories come from the files, never from the mod's name or Wardrobe category alone.
/// Read-only.
/// </summary>
public sealed class AppearanceDetector(IModEngine engine, ModLibraryService library, SmartPriorityService? priority)
{
    private const int Samples = 12;

    public bool CanReadCharacter => engine.Capabilities.Supports(EngineCapability.ReadLoadedResources);

    /// <param name="wornClothing">
    /// Fallback when the character's files cannot be read: the clothing mods that change what is worn (from Glamourer), so clothing that is
    /// merely enabled is not picked.
    /// </param>
    public async Task<AppearanceDetection> DetectAsync(Func<CancellationToken, Task<IReadOnlySet<ModId>?>>? wornClothing = null, CancellationToken ct = default)
    {
        var snap = library.Snapshot;
        if (snap.Collection is not { } collection)
            return AppearanceDetection.Empty with { Problem = "No collection is active for your character." };
        var all = await engine.Settings.GetAllAsync(collection.Id, ct: ct).ConfigureAwait(false);
        if (!all.IsSuccess || all.Value is null)
            return AppearanceDetection.Empty with { Problem = $"Could not read the collection's settings: {all.Message ?? all.Status.ToString()}" };

        var names = snap.Mods.ToDictionary(r => r.Id, r => r.Name);
        var enabled = all.Value.Where(kv => kv.Value.Enabled && names.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        var contents = priority is null
            ? new Dictionary<ModId, ModContents>()
            : await priority.StoredContentsAsync(enabled.Keys.ToHashSet(), ct).ConfigureAwait(false);

        var active = new Dictionary<ModId, HashSet<string>>();
        var manipulations = new Dictionary<ModId, AppearanceCategory>();
        foreach (var (mod, settings) in enabled)
        {
            if (!contents.TryGetValue(mod, out var c))
                continue;
            var selection = ActiveResources.Selection(settings, c);
            active[mod] = ActiveResources.Paths(c, selection);
            manipulations[mod] = AppearanceClassifier.FromManipulations(ActiveResources.ManipulationTypes(c, selection));
        }

        IReadOnlyList<LoadedResource>? loaded = null;
        string? problem = null;
        if (CanReadCharacter)
        {
            var r = await engine.Resolver.GetLocalPlayerResourcesAsync(ct).ConfigureAwait(false);
            if (r.IsSuccess && r.Value is { Count: > 0 })
                loaded = r.Value;
            else
                problem = $"Could not read your character's files ({r.Message ?? r.Status.ToString()}); the mods below are inferred from what is enabled.";
        }
        else
        {
            problem = $"{engine.DisplayName} cannot list your character's files; the mods below are inferred from what is enabled.";
        }

        return loaded is null
            ? await InferAsync(enabled.Keys, names, active, manipulations, wornClothing, problem, ct).ConfigureAwait(false)
            : FromCharacter(loaded, enabled.Keys.ToHashSet(), names, active, manipulations);
    }

    private static AppearanceDetection FromCharacter(IReadOnlyList<LoadedResource> loaded, HashSet<ModId> enabled, IReadOnlyDictionary<ModId, string> names,
        IReadOnlyDictionary<ModId, HashSet<string>> active, IReadOnlyDictionary<ModId, AppearanceCategory> manipulations)
    {
        var won = new Dictionary<ModId, HashSet<string>>();
        var unattributed = new HashSet<string>(StringComparer.Ordinal);
        var loadedCount = 0;
        foreach (var res in loaded)
            foreach (var g in res.GamePaths)
            {
                loadedCount++;
                var path = GamePathParser.Normalize(g);
                if (res.Mod is { } m && names.ContainsKey(m))
                {
                    if (!won.TryGetValue(m, out var set))
                        won[m] = set = new HashSet<string>(StringComparer.Ordinal);
                    set.Add(path);
                }
                else if (res.Mod is null)
                {
                    unattributed.Add(path);
                }
            }

        var result = new List<DetectedMod>();
        foreach (var (mod, paths) in won)
        {
            var cats = AppearanceClassifier.ForPaths(paths) | AppearanceClassifier.FromName(names[mod]) | manipulations.GetValueOrDefault(mod);
            var foundation = AppearanceClassifier.IsFoundation(paths);
            if (foundation)
                cats |= AppearanceCategory.Dependencies;
            result.Add(new DetectedMod(mod, names[mod], cats, ModEvidence.Verified, paths.Count, Sample(paths), foundation,
                $"Your character has {paths.Count} of its file(s) loaded."));
        }

        // Enabled mods not seen as the owner of a loaded file, but serving files the character loads from elsewhere (swaps), or changing
        // racial scaling. They may still shape the look; listed as inferred.
        foreach (var mod in enabled.Where(m => !won.ContainsKey(m)))
        {
            var paths = active.GetValueOrDefault(mod);
            var swapped = paths?.Where(unattributed.Contains).ToHashSet(StringComparer.Ordinal);
            var scaling = manipulations.GetValueOrDefault(mod) & AppearanceCategory.BodyScaling;
            if (swapped is { Count: > 0 })
            {
                var cats = AppearanceClassifier.ForPaths(swapped) | scaling;
                if ((cats & AppearanceCategory.Physical) == 0)
                    continue;
                result.Add(new DetectedMod(mod, names[mod], cats, ModEvidence.Inferred, 0, Sample(swapped), AppearanceClassifier.IsFoundation(swapped),
                    $"Changes {swapped.Count} file(s) your character loads that Penumbra reports as game files (likely file swaps)."));
            }
            else if (scaling != 0)
            {
                result.Add(new DetectedMod(mod, names[mod], scaling, ModEvidence.Inferred, 0, [], false,
                    "Changes racial scaling (body proportions) through metadata, which does not show as files."));
            }
            else if (paths?.Where(AppearanceClassifier.IsShader).ToHashSet(StringComparer.Ordinal) is { Count: > 0 } shaders)
            {
                // Shader frameworks (custom iris, skin or hair shaders) are shared by every character, so they may not be listed as the
                // character's files; eye, skin and hair mods made for them look wrong without them.
                result.Add(new DetectedMod(mod, names[mod], AppearanceCategory.Dependencies, ModEvidence.Inferred, 0, Sample(shaders), false,
                    $"Enabled and supplies {shaders.Count} shader(s) that eye, skin or hair mods can rely on (shaders are shared, so this cannot be confirmed)."));
            }
            else if (paths?.Where(p => AppearanceClassifier.Classify(p) == AppearanceCategory.Animations).ToHashSet(StringComparer.Ordinal) is { Count: > 0 } anims)
            {
                // Animation files (idles, poses, emotes) are not among the character's loaded model/texture files, so an enabled animation
                // mod never shows as verified. Offered under "Animations & poses", which is off unless ticked.
                result.Add(new DetectedMod(mod, names[mod], AppearanceCategory.Animations, ModEvidence.Inferred, 0, Sample(anims), false,
                    $"Enabled and changes {anims.Count} animation file(s) (idles, poses or emotes). Animations are not listed among your character's loaded files."));
            }
        }

        return new AppearanceDetection(Order(result), true, loadedCount, unattributed.Count, null);
    }

    private static async Task<AppearanceDetection> InferAsync(IEnumerable<ModId> enabled, IReadOnlyDictionary<ModId, string> names,
        IReadOnlyDictionary<ModId, HashSet<string>> active, IReadOnlyDictionary<ModId, AppearanceCategory> manipulations,
        Func<CancellationToken, Task<IReadOnlySet<ModId>?>>? wornClothing, string? problem, CancellationToken ct)
    {
        var worn = wornClothing is null ? null : await wornClothing(ct).ConfigureAwait(false);
        var result = new List<DetectedMod>();
        foreach (var mod in enabled)
        {
            if (!active.TryGetValue(mod, out var paths) || paths.Count == 0)
                continue;
            var cats = AppearanceClassifier.ForPaths(paths) | AppearanceClassifier.FromName(names[mod]) | manipulations.GetValueOrDefault(mod);
            const AppearanceCategory gear = AppearanceCategory.Clothing | AppearanceCategory.Accessories | AppearanceCategory.Weapons;
            // Gear-only mods count only when they change something worn (when that is known).
            if ((cats & ~gear & AppearanceCategory.Physical) == 0 && worn is not null && !worn.Contains(mod))
                continue;
            var foundation = AppearanceClassifier.IsFoundation(paths);
            if (foundation)
                cats |= AppearanceCategory.Dependencies;
            result.Add(new DetectedMod(mod, names[mod], cats, ModEvidence.Inferred, 0, Sample(paths), foundation,
                "Enabled and changes these parts (your character's loaded files could not be checked)."));
        }

        return new AppearanceDetection(Order(result), false, 0, 0, problem);
    }

    private static IReadOnlyList<DetectedMod> Order(List<DetectedMod> mods)
        => mods.OrderBy(m => m.Evidence).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();

    private static IReadOnlyList<string> Sample(IEnumerable<string> paths)
        => paths.Order(StringComparer.Ordinal).Take(Samples).ToList();
}
