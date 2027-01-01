using System.Text.Json;
using Wardrobe.Contracts.Imports;
using Wardrobe.Contracts.Outfits;

namespace Wardrobe.Core.Studio;

/// <summary>
/// Wardrobe Studio presets and where they apply. Built-in presets can't be changed (editing one makes a copy). Which preset an outfit
/// uses: its own choice, then its category, then its character profile, then the global default. Saved in Wardrobe's settings;
/// presentation only — never touches screenshots, mods, appearance or automation.
/// </summary>
public sealed class StudioService(ISettingsStore settings)
{
    public const string PresetsKey = "studio.presets";
    public const string AssignmentsKey = "studio.assignments";
    public const string DefaultPresetId = "midnight";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private readonly SemaphoreSlim writes = new(1, 1);
    private List<StudioPreset> custom = [];

    public static IReadOnlyList<StudioPreset> BuiltIn { get; } =
    [
        Make("midnight", "Midnight", new StudioBackground(StudioBackgroundKind.Linear, Rgb(44, 42, 48), Rgb(26, 25, 29))),
        Make("moonlight", "Moonlight", new StudioBackground(StudioBackgroundKind.Linear, Rgb(206, 210, 218), Rgb(140, 146, 158))),
        Make("plum", "Plum", new StudioBackground(StudioBackgroundKind.Radial, Rgb(96, 62, 110), Rgb(34, 22, 44), Vignette: 0.25f), true),
        Make("rose", "Rose", new StudioBackground(StudioBackgroundKind.Linear, Rgb(246, 210, 218), Rgb(214, 146, 166))),
        Make("ivory", "Ivory", new StudioBackground(StudioBackgroundKind.Solid, Rgb(245, 239, 226), Rgb(245, 239, 226)), true),
        Make("obsidian", "Obsidian", new StudioBackground(StudioBackgroundKind.Linear, Rgb(30, 30, 34), Rgb(6, 6, 8))),
        Make("eorzean-studio", "Eorzean Studio", new StudioBackground(StudioBackgroundKind.Radial, Rgb(128, 122, 112), Rgb(46, 44, 42), Vignette: 0.35f), true),
        Make("transparent", "Transparent", new StudioBackground(StudioBackgroundKind.Transparent)),
    ];

    public IReadOnlyList<StudioPreset> Presets => [.. BuiltIn, .. custom];

    public StudioAssignments Assignments { get; private set; } = new();

    public bool Loaded { get; private set; }

    public static uint Rgb(int r, int g, int b) => 0xFF000000u | ((uint)b << 16) | ((uint)g << 8) | (uint)r;

    private static StudioPreset Make(string id, string name, StudioBackground bg, bool shadow = false)
        => new(id, name, StudioFraming.FullBody, StudioAlignment.Feet, true, StudioScaling.Uniform, 0.06f, 0.05f, 0.06f, bg,
            new StudioShadow(shadow), BuiltIn: true);

    private readonly Lock loading = new();
    private Task? load;

    /// <summary>Reads the saved presets once (again after a failure). Every change waits for it, so none is overwritten by a late read.</summary>
    public Task LoadAsync(CancellationToken ct = default)
    {
        lock (loading)
            return load is null or { IsFaulted: true } or { IsCanceled: true } ? load = ReadAsync(ct) : load;
    }

    private async Task ReadAsync(CancellationToken ct)
    {
        try
        {
            if (await settings.GetAsync(PresetsKey, ct).ConfigureAwait(false) is { } p)
                custom = (JsonSerializer.Deserialize<List<StudioPreset>>(p, Json) ?? []).Where(x => !BuiltIn.Any(b => b.Id == x.Id))
                    .Select(x => x with { BuiltIn = false }).ToList();
            if (await settings.GetAsync(AssignmentsKey, ct).ConfigureAwait(false) is { } a)
                Assignments = JsonSerializer.Deserialize<StudioAssignments>(a, Json) ?? new();
        }
        catch (JsonException)
        {
            // Unreadable settings: keep the defaults rather than fail.
        }

        Loaded = true;
    }

    public StudioPreset? Find(string? id) => id is null ? null : Presets.FirstOrDefault(p => p.Id == id);

    public StudioPreset Default => Find(Assignments.Global) ?? Find(DefaultPresetId)!;

    /// <summary>The preset for an outfit and where it came from ("outfit", "category", "profile", "default").</summary>
    public (StudioPreset Preset, string From) Resolve(Outfit outfit) => Resolve(outfit.PictureEdit?.Studio?.PresetId, outfit.Category, outfit.ProfileId);

    /// <summary>The preset for an outfit's own choice, category and profile (also for an outfit that is not saved yet).</summary>
    public (StudioPreset Preset, string From) Resolve(string? ownPresetId, string? category, long? profileId)
    {
        if (Find(ownPresetId) is { } own)
            return (own, "outfit");
        if (category is { } cat && Assignments.Categories?.GetValueOrDefault(cat) is { } c && Find(c) is { } byCategory)
            return (byCategory, "category");
        if (profileId is { } pid && Assignments.Profiles?.GetValueOrDefault(pid) is { } p && Find(p) is { } byProfile)
            return (byProfile, "profile");
        return (Default, "default");
    }

    /// <summary>A custom preset renamed (built-in presets keep their names).</summary>
    public async Task<StudioPreset?> RenameAsync(string id, string name)
    {
        await LoadAsync().ConfigureAwait(false);
        var index = custom.FindIndex(p => p.Id == id);
        if (index < 0 || string.IsNullOrWhiteSpace(name))
            return null;
        var trimmed = name.Trim();
        custom[index] = custom[index] with { Name = string.Equals(custom[index].Name, trimmed, StringComparison.OrdinalIgnoreCase) ? trimmed : UniqueName(trimmed) };
        await SavePresetsAsync().ConfigureAwait(false);
        return custom[index];
    }

    /// <summary>True when Studio draws this outfit (on globally, not turned off for it, and it has a picture).</summary>
    public bool Applies(Outfit outfit) => Assignments.Enabled && outfit.ImageFile is not null && outfit.PictureEdit?.Studio?.Off != true;

    public Task SetEnabledAsync(bool on) => ChangeAsync(a => a with { Enabled = on });

    public Task SetDefaultAsync(string id) => ChangeAsync(a => a with { Global = id });

    public Task AssignCategoryAsync(string category, string? id) => ChangeAsync(a =>
    {
        var map = new Dictionary<string, string>(a.Categories ?? new Dictionary<string, string>());
        if (id is null) map.Remove(category);
        else map[category] = id;
        return a with { Categories = map };
    });

    public Task AssignProfileAsync(long profile, string? id) => ChangeAsync(a =>
    {
        var map = new Dictionary<long, string>(a.Profiles ?? new Dictionary<long, string>());
        if (id is null) map.Remove(profile);
        else map[profile] = id;
        return a with { Profiles = map };
    });

    /// <summary>Saves a preset. A built-in or new one is saved as a new custom preset; returns the saved preset.</summary>
    public async Task<StudioPreset> SaveAsync(StudioPreset preset, string? newName = null)
    {
        await LoadAsync().ConfigureAwait(false);
        var name = string.IsNullOrWhiteSpace(newName) ? preset.Name : newName.Trim();
        StudioPreset saved;
        var index = custom.FindIndex(p => p.Id == preset.Id);
        if (preset.BuiltIn || index < 0)
        {
            saved = preset with { Id = $"custom-{Guid.NewGuid():N}"[..19], Name = UniqueName(name), BuiltIn = false };
            custom.Add(saved);
        }
        else
        {
            saved = preset with { Name = name, BuiltIn = false };
            custom[index] = saved;
        }

        await SavePresetsAsync().ConfigureAwait(false);
        return saved;
    }

    public Task<StudioPreset> DuplicateAsync(StudioPreset preset) => SaveAsync(preset with { BuiltIn = true }, $"{preset.Name} copy");

    /// <summary>Deletes a custom preset; anything assigned to it falls back to the next level.</summary>
    public async Task DeleteAsync(string id)
    {
        await LoadAsync().ConfigureAwait(false);
        if (custom.RemoveAll(p => p.Id == id) == 0)
            return;
        await SavePresetsAsync().ConfigureAwait(false);
        var a = Assignments;
        await SaveAssignmentsAsync(a with
        {
            Global = a.Global == id ? null : a.Global,
            Categories = a.Categories?.Where(kv => kv.Value != id).ToDictionary(kv => kv.Key, kv => kv.Value),
            Profiles = a.Profiles?.Where(kv => kv.Value != id).ToDictionary(kv => kv.Key, kv => kv.Value),
        }).ConfigureAwait(false);
    }

    private string UniqueName(string name)
    {
        var taken = Presets.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(name))
            return name;
        for (var i = 2; ; i++)
            if (!taken.Contains($"{name} {i}"))
                return $"{name} {i}";
    }

    // Writes one at a time in the order they were made (the JSON is taken on the caller's thread; the settings store writes on the
    // thread pool, so two quick changes could otherwise be stored in the wrong order and keep the older one).
    private Task SavePresetsAsync() => WriteAsync(PresetsKey, JsonSerializer.Serialize(custom, Json));

    private async Task ChangeAsync(Func<StudioAssignments, StudioAssignments> change)
    {
        await LoadAsync().ConfigureAwait(false);
        await SaveAssignmentsAsync(change(Assignments)).ConfigureAwait(false);
    }

    private Task SaveAssignmentsAsync(StudioAssignments a)
    {
        Assignments = a;
        return WriteAsync(AssignmentsKey, JsonSerializer.Serialize(a, Json));
    }

    private async Task WriteAsync(string key, string json)
    {
        await writes.WaitAsync().ConfigureAwait(false);
        try
        {
            await settings.SetAsync(key, json).ConfigureAwait(false);
        }
        finally
        {
            writes.Release();
        }
    }
}
