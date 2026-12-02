namespace Wardrobe.Contracts.Profiles;

/// <summary>The logged-in character, as the game reports it.</summary>
public sealed record CurrentCharacter(ulong ContentId, string Name, string? World);

/// <summary>
/// A character profile: which character it belongs to, the Penumbra collection that character is expected to use,
/// and its body framework (a <c>body:*</c> tag such as "body:bibo+"), used to flag mods made for another body.
/// Outfits can belong to a profile; outfits without one are shared by every character.
/// </summary>
public sealed record CharacterProfile(
    long Id,
    string Name,
    ulong? ContentId,
    string? CharacterName,
    string? World,
    Guid? CollectionId,
    string? CollectionName,
    string? BodyFramework,
    string? Note,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>User-owned profiles (schema v10). Only explicit user actions write here.</summary>
public interface IProfileStore
{
    Task<IReadOnlyList<CharacterProfile>> GetAllAsync(CancellationToken ct = default);

    /// <summary>Inserts (Id 0) or replaces a profile; returns its id.</summary>
    Task<long> SaveAsync(CharacterProfile profile, CancellationToken ct = default);

    /// <summary>Deletes the profile only; its outfits become shared (profile cleared), never deleted.</summary>
    Task DeleteAsync(long id, CancellationToken ct = default);
}

/// <summary>Reads the logged-in character. Implemented by the plugin host.</summary>
public interface ICurrentCharacterSource
{
    /// <returns>Null when no character is logged in.</returns>
    Task<CurrentCharacter?> GetAsync(CancellationToken ct = default);
}
