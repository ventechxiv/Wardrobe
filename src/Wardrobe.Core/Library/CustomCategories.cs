using System.Text;
using Wardrobe.Contracts.Library;
using Wardrobe.Core.Classification;

namespace Wardrobe.Core.Library;

/// <summary>
/// Categories the user makes in the library sidebar. They are stored in Wardrobe's own database (never in Penumbra), kept across
/// rescans, and filled by ticking them for a mod in "Edit categories". Keys are paths under the parent with a "u-" prefix
/// ("clothing/tops/u-crop-hoodies", or "u-favourite-sets" at the top level), so they never collide with built-in keys.
/// </summary>
public sealed class CustomCategories(ILibraryStore store, CategoryIndex index)
{
    public const int MaxNameLength = 60;

    public string? LastError { get; private set; }

    /// <summary>True for a category the user made (built-in categories cannot be deleted).</summary>
    public static bool IsUserMade(string key) => Taxonomy.Find(key) is null;

    /// <summary>Why the name cannot be used under that parent, or null when it can.</summary>
    public static string? Problem(string name, string? parentKey, IReadOnlyList<CategoryDefinition> existing)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0)
            return "Type a name.";
        if (trimmed.Length > MaxNameLength)
            return $"Use at most {MaxNameLength} characters.";
        if (Slug(trimmed).Length == 0)
            return "Use at least one letter or number.";
        if (existing.Any(c => c.ParentKey == parentKey && string.Equals(c.Name.Trim(), trimmed, StringComparison.OrdinalIgnoreCase)))
            return parentKey is null ? "A category with that name already exists." : "That category already has one with this name.";
        return null;
    }

    /// <summary>A new unique key for the name under the parent.</summary>
    public static string MakeKey(string name, string? parentKey, IReadOnlyList<CategoryDefinition> existing)
    {
        var keys = existing.Select(c => c.Key).ToHashSet(StringComparer.Ordinal);
        var stem = (parentKey is null ? string.Empty : parentKey + "/") + "u-" + Slug(name.Trim());
        var key = stem;
        for (var i = 2; keys.Contains(key); i++)
            key = $"{stem}-{i}";
        return key;
    }

    /// <summary>Creates the category; returns its key, or null with <see cref="LastError"/> set.</summary>
    public async Task<string?> CreateAsync(string name, string? parentKey)
    {
        LastError = null;
        var existing = index.Categories;
        if (Problem(name, parentKey, existing) is { } problem)
        {
            LastError = problem;
            return null;
        }

        if (parentKey is not null && existing.All(c => c.Key != parentKey))
        {
            LastError = "The parent category no longer exists.";
            return null;
        }

        var key = MakeKey(name, parentKey, existing);
        var order = existing.Count == 0 ? 0 : existing.Max(c => c.SortOrder) + 1;
        try
        {
            await store.AddUserCategoryAsync(new CategoryDefinition(key, name.Trim(), parentKey, order)).ConfigureAwait(false);
            await index.ReloadAsync().ConfigureAwait(false);
            return key;
        }
        catch (Exception ex)
        {
            LastError = $"Could not create the category: {ex.Message}";
            return null;
        }
    }

    /// <summary>Deletes a user-made category, the ones below it, and its mod assignments. Mods themselves are not touched.</summary>
    public async Task DeleteAsync(string key)
    {
        LastError = null;
        if (!IsUserMade(key))
        {
            LastError = "Built-in categories cannot be deleted.";
            return;
        }

        try
        {
            await store.DeleteUserCategoryAsync(key).ConfigureAwait(false);
            await index.ReloadAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LastError = $"Could not delete the category: {ex.Message}";
        }
    }

    private static string Slug(string name)
    {
        var sb = new StringBuilder();
        foreach (var ch in name.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch))
                sb.Append(ch);
            else if (sb.Length > 0 && sb[^1] != '-')
                sb.Append('-');
        }

        return sb.ToString().Trim('-');
    }
}
