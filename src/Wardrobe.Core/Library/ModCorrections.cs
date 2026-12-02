using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;
using Wardrobe.Core.Classification;

namespace Wardrobe.Core.Library;

/// <summary>
/// Applies the user's category/tag corrections. Edits are stored relative to the automatic analysis:
/// choosing what the analysis already says clears the edit instead of storing a redundant one, so later
/// analysis improvements still reach mods the user never actually changed.
/// </summary>
public sealed class ModCorrections(IUserEditStore store, CategoryIndex index)
{
    public string? LastError { get; private set; }

    /// <summary>Makes <paramref name="key"/> a primary category of the mod (true) or removes it (false).</summary>
    public Task SetCategoryAsync(ModId mod, string key, bool wanted)
    {
        var auto = index.AutoClaimsFor(mod).Any(c => c.IsPrimary && c.CategoryKey == key);
        return Run(() => store.SetCategoryEditAsync(mod, key, wanted == auto ? null : wanted));
    }

    public Task SetTagAsync(ModId mod, string tag, bool wanted)
    {
        var normalized = EffectiveClassification.NormalizeTag(tag);
        if (normalized.Length == 0)
            return Task.CompletedTask;
        var auto = index.AutoTagsFor(mod).Any(t => t.Tag == normalized);
        return Run(() => store.SetTagEditAsync(mod, normalized, wanted == auto ? null : wanted));
    }

    public Task SetReviewedAsync(ModId mod, bool reviewed) => Run(() => store.SetReviewedAsync(mod, reviewed));

    /// <summary>Drops every correction of the mod, returning it to the automatic result.</summary>
    public Task ResetAsync(ModId mod) => Run(() => store.ClearUserEditsAsync(mod));

    private async Task Run(Func<Task> edit)
    {
        LastError = null;
        try
        {
            await edit().ConfigureAwait(false);
            await index.ReloadEditsAsync().ConfigureAwait(false);
        }
        catch (Exception e)
        {
            LastError = e.Message;
        }
    }
}
