using Wardrobe.Contracts.Engine;

namespace Wardrobe.Contracts.Priority;

/// <summary>
/// User protection marks. Automatic priority changes never make a mod carrying any of these lose resources
/// it currently wins, unless the user explicitly overrides after reviewing the consequences.
/// </summary>
public enum ProtectionKind
{
    // General protection: never overridden automatically.
    Protected,
    // Wardrobe never changes this mod's own priority.
    PriorityLocked,
    EssentialDependency,
    BodyFramework,
    SharedResource,
    // Outfits and automation never switch the mod off, change its settings, or put one of their mods over it.
    AlwaysOn,
}

public sealed record ModProtection(ModId Mod, ProtectionKind Kind, DateTimeOffset CreatedAt);

/// <summary>What a game path is, decided by its extension.</summary>
public enum ResourceKind
{
    Model,
    Texture,
    Material,
    Animation,
    Vfx,
    Sound,
    Skeleton,
    Other,
}

public enum ConflictKind
{
    // The other mod changes exactly the same resources: one replaces the other entirely.
    MutuallyExclusive,
    // Every active resource of the other mod is also changed by the selected one.
    Direct,
    // Only some resources overlap; the other mod keeps the rest, which can give mixed results.
    Partial,
}

/// <summary>An enabled mod sharing active resources with the selected mod.</summary>
public sealed record ResourceConflict(
    ModId Mod,
    string Name,
    int Priority,
    bool Inherited,
    ConflictKind Kind,
    // Shared active game paths.
    IReadOnlyList<string> SharedPaths,
    int OtherActivePaths,
    IReadOnlyDictionary<ResourceKind, int> SharedKinds,
    // Shared paths that are body, skin or other shared dependency resources.
    IReadOnlyList<string> SharedDependencyPaths,
    // Shared paths in an equipment slot the selected mod is not mainly about.
    IReadOnlyList<string> CrossSlotPaths,
    IReadOnlyList<ProtectionKind> Protections,
    // Priority comparison now: true = the other mod is higher, false = lower, null = equal (Wardrobe does not guess who wins a tie).
    bool? OtherWinsNow,
    // The other mod stops winning the shared paths once the plan is applied (it wins or ties now, or the selected mod is off).
    bool WillLose);

/// <summary>An enabled mod that would only conflict if the selected mod used options that are not selected now.</summary>
public sealed record PotentialConflict(ModId Mod, string Name, IReadOnlyList<string> Options, int SharedPaths);

public enum PlanOutcome
{
    // No enabled mod shares an active resource. Only enabling is needed.
    NoConflicts,
    // The selected mod already has a higher priority than every conflicting mod.
    AlreadyWins,
    // A priority increase to <see cref="PriorityPlan.NewPriority"/> makes it win.
    RaisePriority,
    // Protected mods or a priority lock stand in the way; nothing is changed without an explicit override.
    Blocked,
    // The selected mod cannot win (a conflicting mod is already at the highest priority).
    CannotWin,
}

public sealed record PriorityPlan(
    ModId Mod,
    string ModName,
    CollectionId Collection,
    string CollectionName,
    bool CurrentlyEnabled,
    int CurrentPriority,
    bool CurrentlyInherited,
    bool HasSettings,
    PlanOutcome Outcome,
    int NewPriority,
    IReadOnlyList<ResourceConflict> Conflicts,
    IReadOnlyList<PotentialConflict> PotentialConflicts,
    // Selected options the plan was computed for (group → options).
    IReadOnlyDictionary<string, IReadOnlyList<string>> Options,
    int ActivePaths,
    // Explanations of side effects; non-empty means the user should confirm.
    IReadOnlyList<string> SideEffects,
    IReadOnlyList<string> Notes,
    // Why the plan is blocked or cannot win.
    string? BlockReason)
{
    public bool ChangesPriority => Outcome is PlanOutcome.RaisePriority && NewPriority != CurrentPriority;
    public bool RequiresConfirmation => SideEffects.Count > 0;

    /// <summary>Conflicting mods that would stop winning shared resources.</summary>
    public IEnumerable<ResourceConflict> Losers => Conflicts.Where(c => c.WillLose);
}

/// <summary>One mod's settings change inside a transaction. <c>Previous*</c> are what undo restores.</summary>
public sealed record PriorityChange(
    ModId Mod,
    string ModName,
    int PreviousPriority,
    int NewPriority,
    bool PreviousEnabled,
    bool NewEnabled,
    bool PreviousInherited,
    bool PreviousHadSettings);

public enum TransactionKind
{
    Activation,
    Normalization,
    Undo,
    Restore,
}

/// <summary>A recorded set of setting changes that can be undone.</summary>
public sealed record ModTransaction(
    long Id,
    TransactionKind Kind,
    CollectionId Collection,
    string CollectionName,
    DateTimeOffset CreatedAt,
    string Reason,
    bool Automatic,
    IReadOnlyList<PriorityChange> Changes,
    IReadOnlyList<string> ConflictingMods,
    IReadOnlyList<string> AffectedResources,
    DateTimeOffset? UndoneAt);

/// <summary>Smart Priority preferences (stored in the settings table).</summary>
public sealed record SmartPrioritySettings(
    bool Enabled = true,
    // Make the mod you enable win its conflicts. Off = enabling never changes priorities.
    bool LastSelectedWins = true,
    // Treat mods detected as body frameworks or dependencies as protected even without a mark.
    bool ProtectEssentialDependencies = true,
    bool RecordHistory = true,
    bool RedrawAfterChange = true);

/// <summary>User protections, priority history and transactions (schema v9). Scans never write here.</summary>
public interface IPriorityStore
{
    Task<IReadOnlyList<ModProtection>> GetProtectionsAsync(CancellationToken ct = default);
    Task SetProtectionAsync(ModId mod, ProtectionKind kind, bool on, CancellationToken ct = default);

    Task<long> AddTransactionAsync(ModTransaction transaction, CancellationToken ct = default);
    Task<IReadOnlyList<ModTransaction>> GetTransactionsAsync(int limit = 200, CancellationToken ct = default);
    Task MarkUndoneAsync(long transactionId, DateTimeOffset at, CancellationToken ct = default);

    /// <summary>Contents of the given mods rebuilt from the stored analysis (absent = never analysed).</summary>
    Task<IReadOnlyDictionary<ModId, ModContents>> GetStoredContentsAsync(IReadOnlyCollection<ModId> mods, CancellationToken ct = default);
}
