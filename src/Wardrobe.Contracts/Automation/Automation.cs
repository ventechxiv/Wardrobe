namespace Wardrobe.Contracts.Automation;

/// <summary>What makes a rule fire. Only <see cref="Job"/> exists now; zones, gearsets, gpose and others can be added later.</summary>
public enum AutomationTrigger
{
    Job = 0,
}

/// <summary>
/// "Wear this outfit when …". Rules point at the outfit by its id (renaming never breaks them) and belong to a character profile
/// (null = shared by every character). Within one profile, a job has at most one enabled rule; <see cref="Priority"/> is kept for
/// later conditional rules and is not used yet.
/// </summary>
public sealed record AutomationRule(
    long Id,
    long OutfitId,
    long? ProfileId,
    AutomationTrigger Trigger,
    IReadOnlyList<uint> JobIds,
    bool Enabled,
    bool ApplyOnLogin,
    bool DeferInCombat,
    bool RespectManual,
    int Priority,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>User-owned automation rules. Only explicit user actions write here.</summary>
public interface IAutomationStore
{
    Task<IReadOnlyList<AutomationRule>> GetAllAsync(CancellationToken ct = default);

    /// <summary>Inserts (Id 0) or replaces a rule; returns its id.</summary>
    Task<long> SaveAsync(AutomationRule rule, CancellationToken ct = default);

    Task DeleteAsync(long id, CancellationToken ct = default);
}

/// <summary>What happens on a job that has no outfit assigned.</summary>
public enum AutomationFallback
{
    /// <summary>Nothing changes (default).</summary>
    KeepCurrent = 0,

    /// <summary>Wear the designated default outfit.</summary>
    DefaultOutfit = 1,

    /// <summary>Put back the mods and Glamourer look from before automation first changed them this session.</summary>
    RestoreBefore = 2,
}

/// <summary>Global automation switches (settings key "automation.settings").</summary>
public sealed record AutomationSettings(bool Enabled = true, bool Paused = false, AutomationFallback Fallback = AutomationFallback.KeepCurrent, long? DefaultOutfitId = null);

/// <summary>How the game groups a class or job, read from the ClassJob sheet.</summary>
public enum JobGroup
{
    Tank = 0,
    Healer = 1,
    Melee = 2,
    PhysicalRanged = 3,
    MagicalRanged = 4,
    Limited = 5,
    Crafter = 6,
    Gatherer = 7,
    BaseClass = 8,
}

/// <summary>A class or job from the game's ClassJob sheet. <see cref="Icon"/> is its game icon id (0 = none).</summary>
public sealed record GameJob(uint Id, string Abbreviation, string Name, JobGroup Group, int SortOrder, uint Icon);

/// <summary>The game's classes and jobs, and which jobs each ClassJobCategory row (as used by Glamourer's job groups) contains.</summary>
public interface IJobCatalog
{
    IReadOnlyList<GameJob> Jobs { get; }

    /// <summary>Job ids in a ClassJobCategory row; empty when unknown.</summary>
    IReadOnlySet<uint> JobsInCategory(uint category);
}

/// <summary>Reasons automation waits before changing anything.</summary>
[Flags]
public enum GameBlock
{
    None = 0,
    NotLoggedIn = 1,
    Loading = 2,
    BetweenAreas = 4,
    Cutscene = 8,
    Combat = 16,
}

/// <summary>
/// The local player's state as automation needs it. Values are read on the game's framework thread and cached, so they can be
/// read from anywhere. Events are raised on the framework thread.
/// </summary>
public interface IGameStateSource
{
    /// <summary>Current class/job id; 0 when not logged in.</summary>
    uint CurrentJob { get; }

    /// <summary>Logged-in character name and home world id (for matching Glamourer's automation sets); null when not logged in.</summary>
    (string Name, uint WorldId)? Character { get; }

    GameBlock Blocks { get; }

    event Action<uint>? JobChanged;
    event Action? LoggedIn;
    event Action? TerritoryChanged;

    /// <summary>A blocking condition started or ended (combat, loading, cutscene…).</summary>
    event Action? BlocksChanged;
}

/// <summary>A Glamourer automation set as stored in Glamourer's own automation.json (read only).</summary>
public sealed record GlamourerAutomationSet(string Name, bool Enabled, string? PlayerName, uint? WorldId, IReadOnlyList<uint> JobGroups);

/// <summary>Reads Glamourer's automation sets without changing them.</summary>
public interface IGlamourerAutomationSource
{
    IReadOnlyList<GlamourerAutomationSet> Read();
}

public static class JobGroups
{
    /// <summary>ClassJobCategory rows the ClassJob sheet uses for the four disciplines.</summary>
    public const uint DiscipleOfWar = 30, DiscipleOfMagic = 31, DiscipleOfTheLand = 32, DiscipleOfTheHand = 33;

    /// <summary>
    /// Groups a ClassJob row (checked against the game's sheet, 2026-12-05): crafters and gatherers by discipline; limited jobs
    /// (Blue Mage, Beastmaster) by <c>IsLimitedJob</c>; classes without a job index (Gladiator, Arcanist…) as base classes; the rest by
    /// role (1 tank, 2 melee, 3 ranged, 4 healer), ranged split by discipline (War = physical, Magic = magical).
    /// </summary>
    public static JobGroup? Classify(uint category, byte role, byte jobIndex, bool isLimited)
    {
        if (category == DiscipleOfTheHand)
            return JobGroup.Crafter;
        if (category == DiscipleOfTheLand)
            return JobGroup.Gatherer;
        if (category is not (DiscipleOfWar or DiscipleOfMagic))
            return null;
        if (isLimited)
            return JobGroup.Limited;
        if (jobIndex == 0)
            return JobGroup.BaseClass;
        return role switch
        {
            1 => JobGroup.Tank,
            4 => JobGroup.Healer,
            2 => JobGroup.Melee,
            3 => category == DiscipleOfMagic ? JobGroup.MagicalRanged : JobGroup.PhysicalRanged,
            _ => null,
        };
    }
}
