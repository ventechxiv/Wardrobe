using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Priority;

namespace Wardrobe.Core.Priority;

/// <summary>An enabled mod in the effective collection, with its definition when Wardrobe has analysed it.</summary>
public sealed record EnabledMod(ModId Id, string Name, ModSettings Settings, ModContents? Contents);

public sealed record PlanRequest(
    ModId Mod,
    string Name,
    CollectionInfo Collection,
    ModSettings? Settings,
    ModContents Contents,
    IReadOnlyList<EnabledMod> Enabled,
    IReadOnlyDictionary<ModId, IReadOnlyList<ProtectionKind>> Protections,
    bool AllowProtectedOverride = false,
    IReadOnlyList<string>? CollectionNotes = null,
    // Mods that do not count as conflicts, e.g. the other mods of the outfit being put on.
    IReadOnlySet<ModId>? Ignore = null);

/// <summary>
/// Pure planning for Smart Priority: which enabled mods share the selected mod's active resources, who wins them now,
/// and the smallest priority that makes the selected mod win. Never decides on a tie: equal priority counts as "not winning".
/// Changes nothing; <see cref="SmartPriorityService"/> applies plans.
/// </summary>
public static class SmartPriorityPlanner
{
    private const int SampleLimit = 50;

    public static PriorityPlan Plan(PlanRequest r)
    {
        var selection = ActiveResources.Selection(r.Settings, r.Contents);
        var active = ActiveResources.Paths(r.Contents, selection);
        var inactive = ActiveResources.InactivePaths(r.Contents, selection);
        var enabled = r.Settings?.Enabled ?? false;
        var current = r.Settings?.Priority ?? 0;
        var mainSlots = MainSlots(active);

        var conflicts = new List<ResourceConflict>();
        var potential = new List<PotentialConflict>();
        var notes = new List<string>();
        var unchecked_ = new List<string>();
        var metadataOverlap = 0;
        var ownMeta = ActiveResources.ManipulationTypes(r.Contents, selection);

        foreach (var other in r.Enabled)
        {
            if (other.Id == r.Mod || !other.Settings.Enabled || r.Ignore?.Contains(other.Id) == true)
                continue;
            if (other.Contents is null)
            {
                unchecked_.Add(other.Name);
                continue;
            }

            var otherSelection = ActiveResources.Selection(other.Settings, other.Contents);
            var otherActive = ActiveResources.Paths(other.Contents, otherSelection);
            var shared = active.Where(otherActive.Contains).OrderBy(p => p, StringComparer.Ordinal).ToList();

            if (shared.Count == 0)
            {
                var maybe = inactive.Where(kv => otherActive.Contains(kv.Key)).ToList();
                if (maybe.Count > 0)
                    potential.Add(new PotentialConflict(other.Id, other.Name,
                        maybe.SelectMany(kv => kv.Value).Distinct().Order(StringComparer.Ordinal).ToList(), maybe.Count));
                if (ownMeta.Overlaps(ActiveResources.ManipulationTypes(other.Contents, otherSelection)))
                    metadataOverlap++;
                continue;
            }

            var kind = otherActive.SetEquals(active) ? ConflictKind.MutuallyExclusive
                : shared.Count == otherActive.Count ? ConflictKind.Direct
                : ConflictKind.Partial;
            var p = other.Settings.Priority;
            bool? otherWins = p > current ? true : p < current ? false : null;
            conflicts.Add(new ResourceConflict(
                other.Id, other.Name, p, other.Settings.Inherited, kind,
                shared,
                otherActive.Count,
                shared.GroupBy(ActiveResources.KindOf).ToDictionary(g => g.Key, g => g.Count()),
                shared.Where(ActiveResources.IsSharedDependency).ToList(),
                shared.Where(s => ActiveResources.SlotOf(s) is { } slot && mainSlots.Count > 0 && !mainSlots.Contains(slot)).ToList(),
                r.Protections.TryGetValue(other.Id, out var prot) ? prot : [],
                otherWins,
                WillLose: !enabled || otherWins != false));
        }

        conflicts.Sort((a, b) => b.Priority != a.Priority ? b.Priority.CompareTo(a.Priority) : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

        if (unchecked_.Count > 0)
            notes.Add($"Not checked because Wardrobe has not analysed them yet: {Join(unchecked_)}.");
        if (metadataOverlap > 0)
            notes.Add($"{metadataOverlap} other enabled mod(s) also change game metadata of the same type (for example Eqdp or Imc). "
                + "Wardrobe cannot compare individual metadata entries yet, so these are not counted as conflicts.");
        if (r.Settings?.Temporary == true)
            notes.Add("Another plugin has applied temporary settings to this mod. Penumbra may refuse changes until they are removed.");
        if (r.Settings?.Inherited == true)
            notes.Add($"This mod's settings come from a parent collection. The change gives it its own setting in '{r.Collection.Name}' only; the parent collection is not changed.");
        if (r.CollectionNotes is not null)
            notes.AddRange(r.CollectionNotes);

        var plan = new PriorityPlan(r.Mod, r.Name, r.Collection.Id, r.Collection.Name, enabled, current, r.Settings?.Inherited ?? false,
            r.Settings is not null, PlanOutcome.NoConflicts, current, conflicts, potential, selection, active.Count, [], notes, null);

        if (conflicts.Count == 0)
            return plan;

        var highest = conflicts.Max(c => c.Priority);
        var losers = conflicts.Where(c => c.WillLose).ToList();
        var sideEffects = SideEffects(losers);

        foreach (var c in losers.Where(c => c.Kind == ConflictKind.Partial))
            notes.Add($"'{c.Name}' keeps {c.OtherActivePaths - c.SharedPaths.Count} of its own files, so you may see a mix of both mods.");
        foreach (var c in conflicts.Where(c => c.Kind == ConflictKind.MutuallyExclusive))
            notes.Add($"'{c.Name}' changes exactly the same files; only one of the two can show. Disabling it is an option.");

        if (current > highest)
            return plan with { Outcome = PlanOutcome.AlreadyWins, SideEffects = sideEffects };

        if (highest == int.MaxValue)
            return plan with { Outcome = PlanOutcome.CannotWin, SideEffects = sideEffects,
                BlockReason = $"'{conflicts[0].Name}' already has the highest possible priority, so no priority can beat it." };

        var needed = highest + 1;
        var locked = r.Protections.TryGetValue(r.Mod, out var own) && own.Contains(ProtectionKind.PriorityLocked);
        var protectedLosers = losers.Where(c => c.Protections.Count > 0).ToList();
        string? block = null;
        if (locked)
            block = $"'{r.Name}' is priority locked, and it needs priority {needed} to win.";
        else if (protectedLosers.Count > 0)
            block = $"It would override protected mod(s): {Join(protectedLosers.Select(c => $"{c.Name} ({string.Join(", ", c.Protections)})"))}.";

        if (block is not null && !r.AllowProtectedOverride)
            return plan with { Outcome = PlanOutcome.Blocked, NewPriority = needed, SideEffects = sideEffects, BlockReason = block };

        if (block is not null)
            sideEffects = [.. sideEffects, $"Protection overridden by you: {block}"];
        return plan with { Outcome = PlanOutcome.RaisePriority, NewPriority = needed, SideEffects = sideEffects };
    }

    /// <summary>Changes beyond "this mod replaces that one" that the user should see before applying.</summary>
    private static List<string> SideEffects(List<ResourceConflict> losers)
    {
        var list = new List<string>();
        foreach (var c in losers)
        {
            if (c.SharedDependencyPaths.Count > 0)
                list.Add($"Takes over {c.SharedDependencyPaths.Count} body, skin or shared file(s) from '{c.Name}' (e.g. {c.SharedDependencyPaths[0]}). This can change more than this outfit.");
            if (c.CrossSlotPaths.Count > 0)
                list.Add($"Also takes over {c.CrossSlotPaths.Count} file(s) of another equipment slot from '{c.Name}' (e.g. {c.CrossSlotPaths[0]}).");
        }

        return list;
    }

    /// <summary>Equipment slots the mod has models for; empty when it has none (then nothing counts as cross-slot).</summary>
    private static HashSet<string> MainSlots(HashSet<string> active)
        => active.Where(p => ActiveResources.KindOf(p) == ResourceKind.Model)
            .Select(ActiveResources.SlotOf).OfType<string>().ToHashSet(StringComparer.Ordinal);

    private static string Join(IEnumerable<string> names)
    {
        var list = names.ToList();
        return list.Count <= 5 ? string.Join(", ", list) : string.Join(", ", list.Take(5)) + $" and {list.Count - 5} more";
    }

    /// <summary>Shared paths shown in the UI are capped; the full count stays in the conflict.</summary>
    public static IReadOnlyList<string> Sample(IReadOnlyList<string> paths) => paths.Count <= SampleLimit ? paths : paths.Take(SampleLimit).ToList();
}

public sealed record NormalizationStep(ModId Mod, string Name, int From, int To);

/// <summary>
/// Optional priority clean-up: maps the distinct priorities of a collection's own settings onto consecutive numbers
/// (negatives stay negative, zero stays zero), so every comparison between two mods — and therefore every winner and tie —
/// is unchanged. Inherited settings are left alone (changing them would create local copies).
/// </summary>
public static class PriorityNormalizer
{
    public static (IReadOnlyList<NormalizationStep> Steps, string? BlockReason) Plan(
        IReadOnlyList<(ModId Id, string Name, ModSettings Settings)> own,
        IReadOnlyDictionary<ModId, IReadOnlyList<ProtectionKind>> protections)
    {
        var mods = own.Where(m => !m.Settings.Inherited).ToList();
        var negatives = mods.Select(m => m.Settings.Priority).Where(p => p < 0).Distinct().OrderDescending().ToList();
        var positives = mods.Select(m => m.Settings.Priority).Where(p => p > 0).Distinct().Order().ToList();
        var map = new Dictionary<int, int> { [0] = 0 };
        for (var i = 0; i < negatives.Count; i++)
            map[negatives[i]] = -(i + 1);
        for (var i = 0; i < positives.Count; i++)
            map[positives[i]] = i + 1;

        var steps = mods.Where(m => map[m.Settings.Priority] != m.Settings.Priority)
            .Select(m => new NormalizationStep(m.Id, m.Name, m.Settings.Priority, map[m.Settings.Priority]))
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var locked = steps.Where(s => protections.TryGetValue(s.Mod, out var p) && p.Contains(ProtectionKind.PriorityLocked)).ToList();
        return locked.Count > 0
            ? (steps, $"Priority-locked mods would change: {string.Join(", ", locked.Select(s => s.Name))}. Unlock them first.")
            : (steps, null);
    }
}
