namespace Wardrobe.Contracts.Engine;

/// <summary>Conceptual operations an engine may support. Not a promise that any backend implements them.</summary>
public enum EngineCapability
{
    EnumerateMods,
    ReadModMetadata,
    ReadModOptions,
    ReadModContents,
    /// <summary>The user's folder/sort path of each mod inside the backend.</summary>
    ReadModOrganization,
    /// <summary>The user's notes, local tags, favourites and import dates stored by the backend.</summary>
    ReadModLocalData,
    ImportPackage,
    DeleteMod,
    ReloadMod,

    ReadModSettings,
    SetModEnabled,
    SetModPriority,
    SetModOptions,
    SetModInheritance,

    ListCollections,
    ReadCollectionAssignments,
    AssignCollection,
    ReadCollectionInheritance,
    ModifyCollectionInheritance,
    CreateCollection,

    ResolvePath,
    ReverseResolvePath,
    ReadChangedItems,
    ReadMetaManipulations,
    DetectConflicts,

    Redraw,
    ChangeNotifications,

    /// <summary>The files the local player's character has loaded, with the mod each comes from.</summary>
    ReadLoadedResources,

    /// <summary>Open the backend's own window with a given mod selected.</summary>
    OpenModInUi,

    /// <summary>In-memory mods for one collection (redirects + metadata), gone when the backend restarts.</summary>
    TemporaryMods,

    /// <summary>The engine itself redirects live game resource loading.</summary>
    LiveResourceRedirection,
}

public enum CapabilityLevel
{
    Unsupported,
    /// <summary>Works with a documented limitation (e.g. read from a file instead of IPC).</summary>
    Degraded,
    Supported,
}

public readonly record struct CapabilityState(CapabilityLevel Level, string? Reason = null)
{
    public bool IsUsable => Level != CapabilityLevel.Unsupported;
}

/// <summary>Immutable snapshot of what an engine can currently do.</summary>
public sealed class EngineCapabilitySet
{
    private readonly IReadOnlyDictionary<EngineCapability, CapabilityState> states;

    public EngineCapabilitySet(IReadOnlyDictionary<EngineCapability, CapabilityState> states)
        => this.states = states;

    public static EngineCapabilitySet None(string reason)
        => new(Enum.GetValues<EngineCapability>()
            .ToDictionary(c => c, _ => new CapabilityState(CapabilityLevel.Unsupported, reason)));

    /// <summary>Capabilities absent from the snapshot are reported as unsupported.</summary>
    public CapabilityState this[EngineCapability capability]
        => states.TryGetValue(capability, out var s) ? s : new CapabilityState(CapabilityLevel.Unsupported, "Not reported by engine.");

    public bool Supports(EngineCapability capability) => this[capability].IsUsable;

    public IEnumerable<(EngineCapability Capability, CapabilityState State)> All()
        => Enum.GetValues<EngineCapability>().Select(c => (c, this[c]));
}

public sealed class EngineCapabilitySetBuilder
{
    private readonly Dictionary<EngineCapability, CapabilityState> states = new();

    public EngineCapabilitySetBuilder Supported(EngineCapability c)
    {
        states[c] = new CapabilityState(CapabilityLevel.Supported);
        return this;
    }

    public EngineCapabilitySetBuilder Degraded(EngineCapability c, string reason)
    {
        states[c] = new CapabilityState(CapabilityLevel.Degraded, reason);
        return this;
    }

    public EngineCapabilitySetBuilder Unsupported(EngineCapability c, string reason)
    {
        states[c] = new CapabilityState(CapabilityLevel.Unsupported, reason);
        return this;
    }

    /// <summary>Supported when <paramref name="available"/> is true, otherwise unsupported with the reason.</summary>
    public EngineCapabilitySetBuilder When(EngineCapability c, bool available, string reasonIfNot)
        => available ? Supported(c) : Unsupported(c, reasonIfNot);

    public EngineCapabilitySet Build() => new(new Dictionary<EngineCapability, CapabilityState>(states));
}
