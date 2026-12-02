namespace Wardrobe.Contracts.Engine;

/// <summary>
/// What the user recorded about a mod inside the backend itself (Penumbra: notes, local tags, favourite,
/// import date). Read-only; used for reports and migration.
/// </summary>
public sealed record ModLocalData(ModId Mod, string? Note, IReadOnlyList<string> LocalTags, bool Favorite, DateTimeOffset? ImportDate);
