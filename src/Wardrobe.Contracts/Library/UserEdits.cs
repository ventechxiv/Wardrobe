using Wardrobe.Contracts.Engine;

namespace Wardrobe.Contracts.Library;

/// <summary>
/// A user correction of one category: <see cref="Include"/> true adds it (or makes it primary),
/// false hides an automatic one. Survives rescans and classifier changes.
/// </summary>
public sealed record UserCategoryEdit(string CategoryKey, bool Include, DateTimeOffset UpdatedAt);

/// <summary>A user tag (<see cref="Include"/> true) or a hidden automatic tag (false).</summary>
public sealed record UserTagEdit(string Tag, bool Include, DateTimeOffset UpdatedAt);

public sealed record UserModEdits(
    IReadOnlyList<UserCategoryEdit> Categories,
    IReadOnlyList<UserTagEdit> Tags,
    DateTimeOffset? ReviewedAt)
{
    public static readonly UserModEdits None = new([], [], null);

    public bool IsEmpty => Categories.Count == 0 && Tags.Count == 0 && ReviewedAt is null;
}

/// <summary>
/// User-owned corrections. Scans and analysis never write here; only explicit user actions do.
/// </summary>
public interface IUserEditStore
{
    /// <summary>Edits for active (not removed) mods.</summary>
    Task<IReadOnlyDictionary<ModId, UserModEdits>> GetUserEditsAsync(CancellationToken ct = default);

    /// <summary>Sets (true/false) or clears (null) the user's decision for one category.</summary>
    Task SetCategoryEditAsync(ModId mod, string categoryKey, bool? include, CancellationToken ct = default);

    /// <summary>Sets (true/false) or clears (null) the user's decision for one tag.</summary>
    Task SetTagEditAsync(ModId mod, string tag, bool? include, CancellationToken ct = default);

    Task SetReviewedAsync(ModId mod, bool reviewed, CancellationToken ct = default);

    /// <summary>Removes every category/tag edit and the review mark of one mod.</summary>
    Task ClearUserEditsAsync(ModId mod, CancellationToken ct = default);
}
