using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Priority;

namespace Wardrobe.Core.Priority;

public enum PairWinner
{
    A,
    B,
    /// <summary>Equal priority: Penumbra decides; Wardrobe does not guess.</summary>
    Tie,
}

/// <summary>Two enabled mods that change some of the same game files in the collection.</summary>
public sealed record ConflictPair(
    ModId A, string NameA, int PriorityA,
    ModId B, string NameB, int PriorityB,
    // Up to 200 shared paths, sorted; SharedCount is the full number.
    IReadOnlyList<string> SharedPaths,
    int SharedCount,
    IReadOnlyDictionary<ResourceKind, int> SharedKinds,
    int SharedDependencyCount,
    PairWinner Winner,
    // Both mods change exactly the same files.
    bool Identical,
    IReadOnlyList<ProtectionKind> ProtectionsA,
    IReadOnlyList<ProtectionKind> ProtectionsB)
{
    public ModId? WinnerId => Winner switch { PairWinner.A => A, PairWinner.B => B, _ => null };
    public string? WinnerName => Winner switch { PairWinner.A => NameA, PairWinner.B => NameB, _ => null };
    public ModId? LoserId => Winner switch { PairWinner.A => B, PairWinner.B => A, _ => null };
    public string? LoserName => Winner switch { PairWinner.A => NameB, PairWinner.B => NameA, _ => null };
    public IReadOnlyList<ProtectionKind> LoserProtections => Winner switch { PairWinner.A => ProtectionsB, PairWinner.B => ProtectionsA, _ => [] };
}

public enum ModConflictState
{
    /// <summary>Wins every file it shares.</summary>
    Wins,
    /// <summary>Loses some files, keeps others: you may see a mix.</summary>
    PartlyHidden,
    /// <summary>Every file it changes is won by another mod: it changes nothing right now.</summary>
    FullyHidden,
    /// <summary>Shares files at equal priority, so who shows is up to Penumbra.</summary>
    Undecided,
}

public sealed record ModConflictSummary(ModId Mod, string Name, int Priority, int ActivePaths, int Won, int Lost, int Tied, ModConflictState State,
    IReadOnlyList<ProtectionKind> Protections);

public sealed record ConflictReport(
    CollectionInfo Collection,
    IReadOnlyList<ConflictPair> Pairs,
    IReadOnlyList<ModConflictSummary> Mods,
    IReadOnlyList<string> NotAnalysed,
    DateTimeOffset BuiltAt)
{
    public IEnumerable<ModConflictSummary> FullyHidden => Mods.Where(m => m.State == ModConflictState.FullyHidden);
    public IEnumerable<ConflictPair> Ties => Pairs.Where(p => p.Winner == PairWinner.Tie);

    /// <summary>Protected mods that currently lose files to another mod.</summary>
    public IEnumerable<ConflictPair> ProtectedOverridden => Pairs.Where(p => p.LoserProtections.Count > 0);

    /// <summary>What Wardrobe suggests for a pair. Suggestions only; nothing is changed without the user.</summary>
    public string Recommend(ConflictPair p)
    {
        var a = Mods.FirstOrDefault(m => m.Mod == p.A);
        var b = Mods.FirstOrDefault(m => m.Mod == p.B);
        if (p.Winner == PairWinner.Tie)
            return "Same priority, so Penumbra decides which shows. Pick the one you want to win.";
        var loser = p.LoserId == p.A ? a : b;
        if (p.LoserProtections.Count > 0)
            return $"'{p.LoserName}' is protected ({string.Join(", ", p.LoserProtections)}) but loses these files. Make it win, or remove the protection if this is intended.";
        if (p.Identical)
            return $"Both change exactly the same files, so only '{p.WinnerName}' shows. Disable one, or make '{p.LoserName}' win to switch.";
        if (loser?.State == ModConflictState.FullyHidden)
            return $"'{p.LoserName}' changes nothing right now: everything it changes is covered. Disable it, or make it win.";
        if (p.SharedDependencyCount > 0)
            return $"Includes {p.SharedDependencyCount} body/skin/shared file(s). Check that '{p.WinnerName}' is the one you want for those.";
        return $"'{p.WinnerName}' wins by priority; '{p.LoserName}' keeps its other files, so you may see a mix. Fine if intended.";
    }
}

/// <summary>
/// Collection-wide conflict analysis for the dashboard: every enabled mod's active files (default data + selected options),
/// every pair of mods sharing files, who wins by priority, and which mods are fully covered. Pure; uses the same rules as
/// <see cref="SmartPriorityPlanner"/> (ties are never resolved by guessing).
/// </summary>
public static class ConflictAnalyzer
{
    private const int PathSample = 200;

    public static ConflictReport Analyze(CollectionInfo collection, IReadOnlyList<EnabledMod> mods,
        IReadOnlyDictionary<ModId, IReadOnlyList<ProtectionKind>> protections, DateTimeOffset? now = null)
    {
        var enabled = mods.Where(m => m.Settings.Enabled).ToList();
        var notAnalysed = enabled.Where(m => m.Contents is null).Select(m => m.Name).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var analysed = enabled.Where(m => m.Contents is not null).ToList();

        var active = analysed.Select(m => ActiveResources.Paths(m.Contents!, ActiveResources.Selection(m.Settings, m.Contents!))).ToList();
        var byPath = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (var i = 0; i < analysed.Count; i++)
            foreach (var p in active[i])
            {
                if (!byPath.TryGetValue(p, out var list))
                    byPath[p] = list = [];
                list.Add(i);
            }

        var shared = new Dictionary<(int, int), List<string>>();
        var won = new int[analysed.Count];
        var lost = new int[analysed.Count];
        var tied = new int[analysed.Count];
        foreach (var (path, users) in byPath)
        {
            if (users.Count < 2)
                continue;

            var top = users.Max(i => analysed[i].Settings.Priority);
            var atTop = users.Count(i => analysed[i].Settings.Priority == top);
            foreach (var i in users)
            {
                if (analysed[i].Settings.Priority < top)
                    lost[i]++;
                else if (atTop > 1)
                    tied[i]++;
                else
                    won[i]++;
            }

            for (var x = 0; x < users.Count; x++)
                for (var y = x + 1; y < users.Count; y++)
                {
                    var key = users[x] < users[y] ? (users[x], users[y]) : (users[y], users[x]);
                    if (!shared.TryGetValue(key, out var list))
                        shared[key] = list = [];
                    list.Add(path);
                }
        }

        IReadOnlyList<ProtectionKind> Prot(ModId id) => protections.TryGetValue(id, out var p) ? p : [];

        var pairs = shared.Select(kv =>
            {
                var (a, b) = (analysed[kv.Key.Item1], analysed[kv.Key.Item2]);
                var paths = kv.Value;
                paths.Sort(StringComparer.Ordinal);
                var winner = a.Settings.Priority > b.Settings.Priority ? PairWinner.A
                    : b.Settings.Priority > a.Settings.Priority ? PairWinner.B : PairWinner.Tie;
                return new ConflictPair(a.Id, a.Name, a.Settings.Priority, b.Id, b.Name, b.Settings.Priority,
                    paths.Count <= PathSample ? paths : paths.Take(PathSample).ToList(),
                    paths.Count,
                    paths.GroupBy(ActiveResources.KindOf).ToDictionary(g => g.Key, g => g.Count()),
                    paths.Count(ActiveResources.IsSharedDependency),
                    winner,
                    active[kv.Key.Item1].SetEquals(active[kv.Key.Item2]),
                    Prot(a.Id), Prot(b.Id));
            })
            .OrderByDescending(p => p.Winner == PairWinner.Tie)
            .ThenByDescending(p => p.SharedCount)
            .ThenBy(p => p.NameA, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var summaries = analysed.Select((m, i) => new ModConflictSummary(m.Id, m.Name, m.Settings.Priority, active[i].Count, won[i], lost[i], tied[i],
                lost[i] > 0 && won[i] == 0 && tied[i] == 0 && lost[i] == active[i].Count ? ModConflictState.FullyHidden
                : tied[i] > 0 ? ModConflictState.Undecided
                : lost[i] > 0 ? ModConflictState.PartlyHidden
                : ModConflictState.Wins,
                Prot(m.Id)))
            .Where(s => s.Won + s.Lost + s.Tied > 0)
            .OrderBy(s => s.State switch { ModConflictState.FullyHidden => 0, ModConflictState.Undecided => 1, ModConflictState.PartlyHidden => 2, _ => 3 })
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new ConflictReport(collection, pairs, summaries, notAnalysed, now ?? DateTimeOffset.Now);
    }
}
