using Wardrobe.Contracts.Engine;

namespace Wardrobe.Contracts.Library;

public enum ResourceDomain
{
    Equipment,
    Accessory,
    Weapon,
    Human,
    Monster,
    Demihuman,
    CommonTexture,
    ActionTimeline,
    Vfx,
    Sound,
    Music,
    Ui,
    Background,
    Shader,
    /// <summary>A path that is not a game path, invented by the mod and referenced by its other files.</summary>
    Custom,
    Unknown,
}

/// <summary>
/// What a game path refers to, decoded from the path alone (no game data lookup).
/// Fields are null when the path does not encode them.
/// </summary>
public sealed record GameResource(
    string Path,
    ResourceDomain Domain,
    string Extension,
    string? RaceCode,
    int? PrimaryId,
    string? Slot,
    string? Part,
    string? Section,
    string? Name);

/// <summary>A category assigned with its evidence. Never user data: user corrections live separately.</summary>
public sealed record CategoryClaim(
    string CategoryKey,
    double Confidence,
    bool IsPrimary,
    int FileCount,
    string Stage,
    IReadOnlyList<string> Evidence);

public sealed record ModAnalysis(
    ModId Mod,
    string Fingerprint,
    ModContents Contents,
    IReadOnlyDictionary<string, GameResource> Resources,
    IReadOnlyList<CategoryClaim> Claims,
    IReadOnlyList<AffectedItem>? AffectedItems = null,
    IReadOnlyList<DerivedTag>? Tags = null);

/// <summary>
/// A searchable tag derived automatically (e.g. "body:bibo+"). Separate from categories and from user tags.
/// </summary>
public sealed record DerivedTag(string Tag, double Confidence, string Stage, IReadOnlyList<string> Evidence);

/// <summary>
/// A named game entity a mod changes, found by matching its resources against game data.
/// <see cref="Via"/> explains the match (e.g. "e6075 legs").
/// </summary>
public sealed record AffectedItem(GameData.GameEntityKind Kind, uint Id, string Name, string Via);

public sealed record CategoryDefinition(string Key, string Name, string? ParentKey, int SortOrder);

public static class GamePaths
{
    /// <summary>Canonical form used for storage and comparison: trimmed, forward slashes, no leading slash, lowercase.</summary>
    public static string Normalize(string path) => path.Trim().Replace('\\', '/').TrimStart('/').ToLowerInvariant();
}
