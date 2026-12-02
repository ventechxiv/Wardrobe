using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Profiles;
using Wardrobe.Core.Library;

namespace Wardrobe.Core.Profiles;

public enum BodyFit
{
    /// <summary>The profile has no body framework, or the mod is not made for a specific body.</summary>
    Unknown,
    Fits,
    /// <summary>The mod names one or more body frameworks, none of them the profile's.</summary>
    OtherBody,
}

public sealed record FitResult(BodyFit Fit, IReadOnlyList<string> ModBodies, string? ProfileBody)
{
    public string Describe() => Fit switch
    {
        BodyFit.Fits => $"Made for {Label(ProfileBody!)}, like this profile.",
        BodyFit.OtherBody => $"Made for {string.Join(", ", ModBodies.Select(Label))}; this profile uses {Label(ProfileBody!)}.",
        _ => ProfileBody is null ? "The profile has no body framework set." : "The mod does not name a body framework.",
    };

    public static string Label(string tag) => tag.StartsWith("body:", StringComparison.Ordinal) ? tag[5..] : tag;
}

/// <summary>
/// Character profiles: which profile belongs to the logged-in character (by content id, or picked by the user for this session),
/// body-framework fit of mods, and whether Penumbra uses the collection the profile expects. Profiles never change Penumbra:
/// assigning collections to characters stays in Penumbra (its IPC cannot create collections, and Wardrobe does not assign them).
/// </summary>
public sealed class ProfileService
{
    private readonly IProfileStore store;
    private readonly ICurrentCharacterSource character;
    private readonly ModLibraryService library;
    private readonly CategoryIndex categories;

    public ProfileService(IProfileStore store, ICurrentCharacterSource character, ModLibraryService library, CategoryIndex categories)
    {
        this.store = store;
        this.character = character;
        this.library = library;
        this.categories = categories;
        // The library refreshes when you log in or change character; pick up the character then.
        library.Updated += snap =>
        {
            if (loaded && (Character is null || snap.Collection?.Id != lastCollection))
            {
                lastCollection = snap.Collection?.Id;
                _ = ReloadAsync();
            }
        };
    }

    private volatile bool loaded;
    private CollectionId? lastCollection;

    /// <summary>Body framework tags Wardrobe recognises (same names as the automatic <c>body:*</c> tags).</summary>
    public static readonly IReadOnlyList<string> BodyFrameworks =
        ["body:bibo+", "body:gen3", "body:gen2", "body:tbse", "body:yab", "body:rue", "body:lavabod", "body:pythia", "body:hrbody"];

    private volatile IReadOnlyList<CharacterProfile> profiles = [];
    private long? manualActive;

    public IReadOnlyList<CharacterProfile> Profiles => profiles;
    public CurrentCharacter? Character { get; private set; }

    /// <summary>The user's choice this session, else the profile that belongs to the logged-in character.</summary>
    public CharacterProfile? Active
        => manualActive is { } id ? profiles.FirstOrDefault(p => p.Id == id)
            : Character is { } c ? profiles.FirstOrDefault(p => p.ContentId == c.ContentId) : null;

    public bool IsManual => manualActive is not null;

    public event Action? Changed;

    public async Task ReloadAsync(CancellationToken ct = default)
    {
        profiles = await store.GetAllAsync(ct).ConfigureAwait(false);
        Character = await character.GetAsync(ct).ConfigureAwait(false);
        loaded = true;
        Changed?.Invoke();
    }

    /// <summary>Picks a profile for this session (null = back to automatic).</summary>
    public void Choose(long? profileId)
    {
        manualActive = profileId;
        Changed?.Invoke();
    }

    /// <summary>A new profile for the logged-in character, with its current collection and a suggested body framework.</summary>
    public async Task<CharacterProfile> DraftFromCurrentAsync(CancellationToken ct = default)
    {
        Character = await character.GetAsync(ct).ConfigureAwait(false);
        var collection = library.Snapshot.Collection;
        var name = Character is { } c ? (c.World is null ? c.Name : $"{c.Name} @ {c.World}") : "New profile";
        return new CharacterProfile(0, name, Character?.ContentId, Character?.Name, Character?.World,
            collection?.Id.Value, collection?.Name, SuggestBodyFramework(), null, DateTimeOffset.Now, DateTimeOffset.Now);
    }

    public async Task<long> SaveAsync(CharacterProfile profile, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(profile.Name))
            throw new ArgumentException("A profile needs a name.", nameof(profile));
        var id = await store.SaveAsync(profile, ct).ConfigureAwait(false);
        await ReloadAsync(ct).ConfigureAwait(false);
        return id;
    }

    /// <summary>Deletes the profile; its outfits stay and become shared.</summary>
    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await store.DeleteAsync(id, ct).ConfigureAwait(false);
        if (manualActive == id)
            manualActive = null;
        await ReloadAsync(ct).ConfigureAwait(false);
    }

    /// <summary>The body framework most enabled mods are tagged for, as a starting point; the user confirms it.</summary>
    public string? SuggestBodyFramework()
        => library.Snapshot.Mods.Where(m => m.Enabled)
            .SelectMany(m => categories.TagsFor(m.Id))
            .Where(t => t.Confidence >= 0.5 && BodyFrameworks.Contains(t.Tag))
            .GroupBy(t => t.Tag)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .FirstOrDefault();

    public FitResult FitOf(ModId mod) => Fit(Active?.BodyFramework, categories.TagsFor(mod).Select(t => t.Tag));

    public static FitResult Fit(string? profileBody, IEnumerable<string> modTags)
    {
        var bodies = modTags.Where(BodyFrameworks.Contains).Distinct().ToList();
        if (profileBody is null || bodies.Count == 0)
            return new FitResult(BodyFit.Unknown, bodies, profileBody);
        return new FitResult(bodies.Contains(profileBody) ? BodyFit.Fits : BodyFit.OtherBody, bodies, profileBody);
    }

    /// <summary>A warning when Penumbra currently uses a different collection for the character than the profile expects.</summary>
    public string? CollectionWarning()
    {
        if (Active is not { CollectionId: { } expected } p || library.Snapshot.Collection is not { } now)
            return null;
        return now.Id.Value == expected ? null
            : $"Profile '{p.Name}' expects collection '{p.CollectionName ?? expected.ToString()}', but Penumbra uses '{now.Name}' for your character right now. "
              + "Wardrobe changes the collection Penumbra uses; change the assignment in Penumbra if that is not what you want.";
    }
}
