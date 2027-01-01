namespace Wardrobe.Contracts.Engine;

public sealed record ModSummary(ModId Id, string Name);

public sealed record ModMetadata(
    ModId Id,
    string Name,
    string? Author,
    string? Description,
    string? Version,
    string? Website,
    IReadOnlyList<string> Tags,
    Guid? EngineIdentifier = null);

public enum OptionGroupType
{
    Single,
    Multi,
    Imc,
    Combining,
    Unknown,
}

public sealed record ModOptionGroup(string Name, OptionGroupType Type, IReadOnlyList<string> Options);

public sealed record ModSettings(
    bool Enabled,
    int Priority,
    IReadOnlyDictionary<string, IReadOnlyList<string>> SelectedOptions,
    bool Inherited,   // settings come from a parent collection rather than this one
    bool Temporary);  // a temporary (plugin-applied) setting is in effect

public sealed record CollectionInfo(CollectionId Id, string Name);

public enum CollectionRole
{
    Base,
    Interface,
    Current,
    Yourself,
    Individual,
    Other,
}

public sealed record CollectionAssignment(CollectionRole Role, CollectionId Collection, string? ActorDescription);

/// <summary>Parents in priority order (first parent wins) — mirrors how engines resolve inheritance.</summary>
public sealed record CollectionInheritance(CollectionId Collection, IReadOnlyList<CollectionId> Parents);

public enum EngineHealthState
{
    NotInitialized,
    Ready,
    /// <summary>Usable but some capabilities are missing (e.g. older host plugin).</summary>
    Degraded,
    Unavailable,
}

public sealed record EngineHealth(EngineHealthState State, string Summary, string? HostVersion);

public enum RedrawScope
{
    LocalPlayer,
    All,
    CollectionMembers,
}

public enum ModChangeKind
{
    Added,
    Deleted,
    Moved,
    /// <summary>Name, author, description, tags or similar changed; the mod folder is unchanged.</summary>
    MetadataChanged,
    SettingsChanged,
    EngineStateChanged,
    /// <summary>The engine now uses another folder of mods: everything has to be read again.</summary>
    LibraryMoved,
}

public sealed record ModChange(ModChangeKind Kind, ModId? Mod, CollectionId? Collection, string? Detail = null);
