using System.Text.Json;
using Wardrobe.Contracts.Automation;

namespace Wardrobe.Core.Automation;

public static class Jobs
{
    public static string GroupName(JobGroup g) => g switch
    {
        JobGroup.Tank => "Tanks",
        JobGroup.Healer => "Healers",
        JobGroup.Melee => "Melee DPS",
        JobGroup.PhysicalRanged => "Physical ranged DPS",
        JobGroup.MagicalRanged => "Magical ranged DPS",
        JobGroup.Limited => "Limited jobs",
        JobGroup.Crafter => "Crafters",
        JobGroup.Gatherer => "Gatherers",
        _ => "Base classes",
    };

    /// <summary>
    /// Short text for a set of jobs: "BLM", "DRK, PLD", "All crafters", "All tanks, WHM", or "7 jobs" when longer than
    /// <paramref name="maxParts"/> parts.
    /// </summary>
    public static string Describe(IEnumerable<uint> jobIds, IReadOnlyList<GameJob> catalog, int maxParts = 3)
    {
        var chosen = jobIds.ToHashSet();
        var parts = new List<string>();
        foreach (var group in catalog.GroupBy(j => j.Group).OrderBy(g => g.Key))
        {
            var all = group.Select(j => j.Id).ToList();
            var picked = group.Where(j => chosen.Contains(j.Id)).OrderBy(j => j.SortOrder).ToList();
            if (picked.Count == 0)
                continue;
            if (picked.Count == all.Count && all.Count > 1)
                parts.Add($"All {GroupName(group.Key).ToLowerInvariant()}");
            else
                parts.AddRange(picked.Select(j => j.Abbreviation));
        }

        var unknown = chosen.Count(id => catalog.All(j => j.Id != id));
        if (unknown > 0)
            parts.Add($"{unknown} unknown");
        return parts.Count == 0 ? "no jobs" : parts.Count <= maxParts ? string.Join(", ", parts) : $"{chosen.Count} jobs";
    }

    /// <summary>
    /// Glamourer's automation sets from its automation.json (shape checked on the user's file, 2026-12-05: <c>Data[]</c> with <c>Name</c>,
    /// <c>Enabled</c>, <c>Identifier{Type, PlayerName, HomeWorld}</c>, <c>Designs[]</c> with <c>Conditions.JobGroup</c> = a ClassJobCategory row).
    /// Unknown parts are ignored.
    /// </summary>
    public static IReadOnlyList<GlamourerAutomationSet> ParseGlamourerAutomation(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("Data", out var data) || data.ValueKind != JsonValueKind.Array)
            return [];
        var list = new List<GlamourerAutomationSet>();
        foreach (var s in data.EnumerateArray())
        {
            if (s.ValueKind != JsonValueKind.Object)
                continue;
            string? player = null;
            uint? world = null;
            if (s.TryGetProperty("Identifier", out var id) && id.ValueKind == JsonValueKind.Object)
            {
                player = id.TryGetProperty("PlayerName", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
                world = id.TryGetProperty("HomeWorld", out var w) && w.TryGetUInt32(out var wv) ? wv : null;
            }

            var groups = new List<uint>();
            if (s.TryGetProperty("Designs", out var designs) && designs.ValueKind == JsonValueKind.Array)
                foreach (var d in designs.EnumerateArray())
                {
                    if (d.ValueKind != JsonValueKind.Object)
                        continue;
                    // A design without a job condition applies on every job (ClassJobCategory row 1, "All Classes").
                    groups.Add(d.TryGetProperty("Conditions", out var c) && c.ValueKind == JsonValueKind.Object
                               && c.TryGetProperty("JobGroup", out var g) && g.TryGetUInt32(out var gv) ? gv : 1u);
                }

            list.Add(new GlamourerAutomationSet(
                s.TryGetProperty("Name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : "(unnamed)",
                s.TryGetProperty("Enabled", out var e) && e.ValueKind == JsonValueKind.True,
                player, world, groups.Distinct().ToList()));
        }

        return list;
    }
}
