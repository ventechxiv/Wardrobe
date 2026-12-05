using System.Reflection;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using Wardrobe.Contracts.Automation;

namespace Wardrobe.GameData;

/// <summary>
/// Classes and jobs from the game's ClassJob sheet (read once, lazily), grouped by <see cref="JobGroups.Classify"/>. Icons are the game's job
/// icons at 62100 + ClassJob id (checked to exist in the game files for several jobs, 2026-12-05). ClassJobCategory rows are mapped
/// to jobs through the sheet's per-job columns, which Lumina names after the job abbreviations.
/// </summary>
public sealed class DalamudJobCatalog(IDataManager data) : IJobCatalog
{
    private readonly Lazy<IReadOnlyList<GameJob>> jobs = new(() => Load(data));
    private readonly Dictionary<uint, IReadOnlySet<uint>> categories = [];
    private readonly object gate = new();

    public IReadOnlyList<GameJob> Jobs => jobs.Value;

    public IReadOnlySet<uint> JobsInCategory(uint category)
    {
        lock (gate)
        {
            if (categories.TryGetValue(category, out var known))
                return known;
            var set = new HashSet<uint>();
            if (data.GetExcelSheet<ClassJobCategory>().GetRowOrDefault(category) is { } row)
            {
                var byAbbreviation = Jobs.ToDictionary(j => j.Abbreviation, j => j.Id, StringComparer.OrdinalIgnoreCase);
                foreach (var p in typeof(ClassJobCategory).GetProperties(BindingFlags.Public | BindingFlags.Instance))
                    if (p.PropertyType == typeof(bool) && byAbbreviation.TryGetValue(p.Name, out var id) && (bool)p.GetValue(row)!)
                        set.Add(id);
            }

            categories[category] = set;
            return set;
        }
    }

    private static IReadOnlyList<GameJob> Load(IDataManager data)
    {
        var list = new List<GameJob>();
        foreach (var j in data.GetExcelSheet<ClassJob>())
        {
            var abbreviation = j.Abbreviation.ExtractText();
            if (abbreviation.Length == 0)
                continue;
            if (JobGroups.Classify(j.ClassJobCategory.RowId, j.Role, j.JobIndex, j.IsLimitedJob) is not { } group)
                continue;
            list.Add(new GameJob(j.RowId, abbreviation, j.Name.ExtractText(), group, j.UIPriority, 62100 + j.RowId));
        }

        return list.OrderBy(j => j.Group).ThenBy(j => j.SortOrder).ToList();
    }
}
