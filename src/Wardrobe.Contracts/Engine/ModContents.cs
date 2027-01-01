namespace Wardrobe.Contracts.Engine;

public enum RedirectKind
{
    /// <summary>Game path is replaced by a file shipped in the mod.</summary>
    File,
    /// <summary>Game path is replaced by another game path.</summary>
    Swap,
}

/// <summary>One affected game path. <see cref="Target"/> is a mod-relative file or, for swaps, another game path.</summary>
public sealed record ResourceRedirect(string GamePath, string Target, RedirectKind Kind);

/// <summary>Everything one option (or the default data, when <see cref="Group"/> is null) changes.</summary>
/// <remarks>
/// <see cref="Manipulations"/>: each manipulation as its JSON object text (<c>{"Type": "Eqp", "Manipulation": {…}}</c>), when read
/// from the mod's definition; null when the contents came from storage (only counts are kept there).
/// <see cref="GroupPriority"/> and <see cref="OptionPriority"/> decide which option wins a file inside the mod; 0 when from storage.
/// </remarks>
public sealed record ModOptionContents(
    string? Group,
    string? Option,
    IReadOnlyList<ResourceRedirect> Redirects,
    IReadOnlyDictionary<string, int> ManipulationCounts,
    IReadOnlyList<string>? Manipulations = null,
    int GroupPriority = 0,
    int OptionPriority = 0)
{
    public bool IsDefault => Group is null;

    /// <summary>Stable key: empty for default data, otherwise "Group/Option".</summary>
    public string Key => Group is null ? string.Empty : $"{Group}/{Option}";
}

/// <summary>Author-provided text about the mod (used by metadata classification).</summary>
public sealed record ModText(string? Name, string? Author, string? Description, IReadOnlyList<string> Tags);

/// <summary>
/// All resources a mod can affect across all of its options (not only the selected ones).
/// <see cref="Fingerprint"/> changes whenever the definition changes, so analysis can be skipped when it doesn't.
/// </summary>
/// <remarks><see cref="DefaultSelections"/>: group → option names a fresh install selects (from the definition), when known.</remarks>
public sealed record ModContents(ModId Mod, string Fingerprint, int FormatVersion, IReadOnlyList<ModOptionContents> Options, string? Warning = null, ModText? Text = null,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? DefaultSelections = null)
{
    /// <summary>Groups that switch parts of a gear item on and off; empty when the contents came from storage.</summary>
    public IReadOnlyList<ImcGroupContents> ImcGroups { get; init; } = [];
}

/// <summary>
/// A group of type Imc: always sets the variant entry of one gear item, and each ticked option flips its <see cref="ImcGroupOption.AttributeMask"/>
/// in it. <see cref="DefaultEntry"/> is the entry's JSON object text.
/// </summary>
/// <param name="AllVariants">For every variant of the item, not only <paramref name="Variant"/>.</param>
/// <param name="OnlyAttributes">Everything but the parts comes from the game's own entry.</param>
public sealed record ImcGroupContents(string Group, int Priority, string ObjectType, int PrimaryId, int Variant, string EquipSlot, string DefaultEntry,
    bool AllVariants, bool OnlyAttributes, IReadOnlyList<ImcGroupOption> Options);

/// <param name="Disables">Ticked, it switches the whole group off.</param>
public sealed record ImcGroupOption(string Name, int AttributeMask, bool Disables);
