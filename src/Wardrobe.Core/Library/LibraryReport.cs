using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;
using Wardrobe.Core.Classification;

namespace Wardrobe.Core.Library;

public sealed record CountRow(string Name, int Count);

public sealed record ReportOverview(int Mods, int Analysed, int NeedsReview, int Corrected, int WithoutMetadata, IReadOnlyList<CountRow> TopCategories);

/// <summary>A file overlap with each mod's state in the current collection.</summary>
public sealed record OverlapRow(FileOverlap Overlap, ModRow? A, ModRow? B, string NameA, string NameB)
{
    public bool BothEnabled => A?.Enabled == true && B?.Enabled == true;

    /// <summary>Which mod's files are used when both are enabled, by priority; null when tied (Penumbra decides).</summary>
    public string? Winner => !BothEnabled || A!.Priority == B!.Priority ? null : A.Priority > B.Priority ? NameA : NameB;
}

public sealed record DuplicateRow(ModId A, ModId B, string NameA, string NameB, string Reason);

public sealed record CompatibilityRow(ModId Mod, string Name, IReadOnlyList<string> Evidence);

public sealed record CompatibilitySummary(int FemaleOnly, int MaleOnly, int Both, int NoRaceFiles, int WithOwnLalafell, int WithOwnHrothgar, IReadOnlyList<CompatibilityRow> Mismatches);

public sealed record FolderRow(string Folder, int Mods, IReadOnlyList<CountRow> TopCategories);

public sealed record LibraryReport(
    DateTimeOffset BuiltAt,
    ReportOverview Overview,
    IReadOnlyList<DuplicateRow> Duplicates,
    IReadOnlyList<OverlapRow> Overlaps,
    CompatibilitySummary Compatibility,
    IReadOnlyList<FolderRow> Folders,
    string? FoldersUnavailable,
    PenumbraLocalSummary? PenumbraLocal = null,
    string? PenumbraLocalUnavailable = null,
    IReadOnlyList<AlternativeGroup>? Alternatives = null);

/// <summary>
/// Mods that replace exactly the same game files with (usually) different content, e.g. colour variants of one effect.
/// Only one of them can show at a time.
/// </summary>
public sealed record AlternativeGroup(IReadOnlyList<ModRow> Mods, int SharedFiles)
{
    public int Enabled => Mods.Count(m => m.Enabled);
}

public sealed record LocalDataRow(ModId Mod, string Name, bool Favorite, IReadOnlyList<string> Tags, string? Note);

public sealed record ImportRow(ModId Mod, string Name, DateTimeOffset Imported);

/// <summary>Penumbra's own per-mod notes/tags/favourites. Entries can outlive the mod, hence the two counts.</summary>
public sealed record PenumbraLocalSummary(
    int Entries,
    int ForInstalledMods,
    int Favorites,
    int WithNotes,
    int WithTags,
    IReadOnlyList<LocalDataRow> Rows,
    IReadOnlyList<ImportRow> RecentImports);

/// <summary>Pure report assembly from already loaded data (testable without a database or engine).</summary>
public static class LibraryReportBuilder
{
    public static LibraryReport Build(
        IReadOnlyList<ModRow> mods,
        CategoryIndex index,
        IReadOnlyList<FileOverlap> overlaps,
        IReadOnlyDictionary<ModId, string>? organizationPaths,
        string? organizationError,
        int withoutMetadata,
        DateTimeOffset now,
        IReadOnlyList<ModLocalData>? localData = null,
        string? localDataError = null)
    {
        var byId = mods.ToDictionary(m => m.Id);
        string Name(ModId id) => byId.TryGetValue(id, out var m) ? m.Name : id.Directory;

        var analysed = mods.Where(m => index.IsAnalyzed(m.Id)).ToList();
        var overview = new ReportOverview(
            mods.Count,
            analysed.Count,
            index.ReviewCount,
            mods.Count(m => !index.EditsFor(m.Id).IsEmpty),
            withoutMetadata,
            index.Categories.Where(c => c.ParentKey is null)
                .Select(c => new CountRow(c.Name, index.Count(c.Key)))
                .Where(r => r.Count > 0)
                .OrderByDescending(r => r.Count)
                .ToList());

        // Duplicates need the same name: identical game paths alone also describe colour variants of one effect
        // (verified on the user's library: 7 "Elpis Glow" colours share the same 6 paths).
        var identical = overlaps.Where(o => o.Identical).ToList();
        var duplicates = new List<DuplicateRow>();
        foreach (var g in mods.GroupBy(m => NormalizeName(m.Name)).Where(g => g.Key.Length > 0 && g.Count() > 1))
        {
            var list = g.OrderBy(m => m.Id.Directory, StringComparer.Ordinal).ToList();
            for (var i = 0; i < list.Count; i++)
                for (var j = i + 1; j < list.Count; j++)
                {
                    var same = identical.FirstOrDefault(o => SamePair(o.A, o.B, list[i].Id, list[j].Id));
                    duplicates.Add(new DuplicateRow(list[i].Id, list[j].Id, list[i].Name, list[j].Name,
                        same is null ? "Same name, different game files" : $"Same name, same game files ({same.Shared})"));
                }
        }

        var alternatives = Alternatives(identical.Where(o => !duplicates.Any(d => SamePair(d.A, d.B, o.A, o.B))).ToList(), byId);

        var overlapRows = overlaps
            .Where(o => !o.Identical)
            .Select(o => new OverlapRow(o, byId.GetValueOrDefault(o.A), byId.GetValueOrDefault(o.B), Name(o.A), Name(o.B)))
            .ToList();

        return new LibraryReport(now, overview, duplicates, overlapRows, Compatibility(analysed, index), Folders(mods, index, organizationPaths),
            organizationPaths is null ? organizationError ?? "Not available from the engine." : null,
            localData is null ? null : Local(localData, byId),
            localData is null ? localDataError ?? "Not available from the engine." : null,
            alternatives);
    }

    /// <summary>Groups mods connected by identical game-file sets (identical is transitive, so groups are exact).</summary>
    private static IReadOnlyList<AlternativeGroup> Alternatives(IReadOnlyList<FileOverlap> identical, IReadOnlyDictionary<ModId, ModRow> mods)
    {
        var parent = new Dictionary<ModId, ModId>();
        ModId Find(ModId x)
        {
            while (parent.TryGetValue(x, out var p) && p != x)
                x = p;
            return x;
        }

        foreach (var o in identical)
        {
            parent.TryAdd(o.A, o.A);
            parent.TryAdd(o.B, o.B);
            parent[Find(o.A)] = Find(o.B);
        }

        var shared = identical.GroupBy(o => Find(o.A)).ToDictionary(g => g.Key, g => g.Max(o => o.Shared));
        return parent.Keys
            .Where(mods.ContainsKey)
            .GroupBy(Find)
            .Where(g => g.Count() > 1)
            .Select(g => new AlternativeGroup(g.Select(id => mods[id]).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList(), shared.GetValueOrDefault(g.Key)))
            .OrderByDescending(a => a.Mods.Count).ThenByDescending(a => a.SharedFiles)
            .ToList();
    }

    /// <summary>Case-, space- and punctuation-insensitive name used to spot copies of the same mod.</summary>
    public static string NormalizeName(string name)
        => new(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static bool SamePair(ModId a, ModId b, ModId x, ModId y) => (a == x && b == y) || (a == y && b == x);

    private static CompatibilitySummary Compatibility(IReadOnlyList<ModRow> mods, CategoryIndex index)
    {
        int female = 0, male = 0, both = 0, none = 0, lala = 0, hroth = 0;
        var mismatches = new List<CompatibilityRow>();
        foreach (var m in mods)
        {
            var fileTags = index.AutoTagsFor(m.Id).Where(t => t.Stage == CompatibilityAnalyzer.Stage).Select(t => t.Tag).ToList();
            var races = fileTags
                .Where(t => t.StartsWith(CompatibilityAnalyzer.RaceTagPrefix, StringComparison.Ordinal))
                .Select(t => t[CompatibilityAnalyzer.RaceTagPrefix.Length..])
                .ToList();
            var hasF = fileTags.Contains(CompatibilityAnalyzer.GenderTagPrefix + "female");
            var hasM = fileTags.Contains(CompatibilityAnalyzer.GenderTagPrefix + "male");
            if (hasF && hasM) both++;
            else if (hasF) female++;
            else if (hasM) male++;
            else none++;
            if (races.Any(r => r.StartsWith("lalafell", StringComparison.Ordinal))) lala++;
            if (races.Any(r => r.StartsWith("hrothgar", StringComparison.Ordinal))) hroth++;

            if (index.AutoTagsFor(m.Id).FirstOrDefault(t => t.Tag == CompatibilityAnalyzer.MismatchTag) is { } mismatch)
                mismatches.Add(new CompatibilityRow(m.Id, m.Name, mismatch.Evidence));
        }

        return new CompatibilitySummary(female, male, both, none, lala, hroth, mismatches.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList());
    }

    private static PenumbraLocalSummary Local(IReadOnlyList<ModLocalData> data, IReadOnlyDictionary<ModId, ModRow> mods)
    {
        var installed = data.Where(d => mods.ContainsKey(d.Mod)).ToList();
        return new PenumbraLocalSummary(
            data.Count,
            installed.Count,
            installed.Count(d => d.Favorite),
            installed.Count(d => d.Note is not null),
            installed.Count(d => d.LocalTags.Count > 0),
            installed.Where(d => d.Favorite || d.Note is not null || d.LocalTags.Count > 0)
                .Select(d => new LocalDataRow(d.Mod, mods[d.Mod].Name, d.Favorite, d.LocalTags, d.Note))
                .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            installed.Where(d => d.ImportDate is not null)
                .OrderByDescending(d => d.ImportDate)
                .Take(15)
                .Select(d => new ImportRow(d.Mod, mods[d.Mod].Name, d.ImportDate!.Value))
                .ToList());
    }

    private static IReadOnlyList<FolderRow> Folders(IReadOnlyList<ModRow> mods, CategoryIndex index, IReadOnlyDictionary<ModId, string>? paths)
    {
        if (paths is null)
            return [];

        return mods
            .GroupBy(m => paths.TryGetValue(m.Id, out var p) && p.LastIndexOf('/') is var i and > 0 ? p[..i] : "(top level)")
            .Select(g => new FolderRow(
                g.Key,
                g.Count(),
                g.SelectMany(m => index.MostSpecificPrimary(m.Id).Select(c => index.NameOf(c.CategoryKey)))
                    .GroupBy(n => n)
                    .Select(n => new CountRow(n.Key, n.Count()))
                    .OrderByDescending(r => r.Count).ThenBy(r => r.Name, StringComparer.Ordinal)
                    .Take(4)
                    .ToList()))
            .OrderBy(f => f.Folder, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

/// <summary>Gathers report inputs (read-only: database, engine organisation paths, current collection state).</summary>
public sealed class LibraryReportService(IModEngine engine, ModLibraryService library, CategoryIndex index, ILibraryReportStore store, LibrarySyncService sync)
{
    public LibraryReport? Current { get; private set; }
    public string? Error { get; private set; }
    public bool IsBuilding { get; private set; }

    public async Task BuildAsync(CancellationToken ct = default)
    {
        if (IsBuilding)
            return;
        IsBuilding = true;
        Error = null;
        try
        {
            var snapshot = library.Snapshot.Mods.Count > 0 ? library.Snapshot : await library.RefreshAsync(ct).ConfigureAwait(false);
            var overlaps = await store.GetFileOverlapsAsync(ct).ConfigureAwait(false);

            IReadOnlyDictionary<ModId, string>? paths = null;
            string? pathError = null;
            if (engine.Capabilities.Supports(EngineCapability.ReadModOrganization))
            {
                var r = await engine.Mods.GetOrganizationPathsAsync(ct).ConfigureAwait(false);
                if (r.IsSuccess) paths = r.Value;
                else pathError = r.Message ?? r.Status.ToString();
            }
            else
            {
                pathError = engine.Capabilities[EngineCapability.ReadModOrganization].Reason ?? "Not supported by the engine.";
            }

            IReadOnlyList<ModLocalData>? local = null;
            string? localError;
            if (engine.Capabilities.Supports(EngineCapability.ReadModLocalData))
            {
                var r = await engine.Mods.GetLocalDataAsync(ct).ConfigureAwait(false);
                local = r.IsSuccess ? r.Value : null;
                localError = r.IsSuccess ? null : r.Message ?? r.Status.ToString();
            }
            else
            {
                localError = engine.Capabilities[EngineCapability.ReadModLocalData].Reason ?? "Not supported by the engine.";
            }

            Current = LibraryReportBuilder.Build(snapshot.Mods, index, overlaps, paths, pathError, sync.LastScan?.Failed ?? 0, DateTimeOffset.Now, local, localError);
        }
        catch (Exception e)
        {
            Error = e.Message;
        }
        finally
        {
            IsBuilding = false;
        }
    }
}

/// <summary>Plain-text rendering of a report, for copying into a message or a bug report.</summary>
public static class LibraryReportText
{
    public static string Format(LibraryReport r, int maxRows = 50)
    {
        var sb = new System.Text.StringBuilder();
        var o = r.Overview;
        sb.AppendLine($"Wardrobe library report, {r.BuiltAt.LocalDateTime:g}");
        sb.AppendLine($"Mods: {o.Mods} ({o.Analysed} analysed, {o.NeedsReview} need review, {o.Corrected} corrected by you, {o.WithoutMetadata} without metadata)");
        sb.AppendLine("Categories: " + string.Join(", ", o.TopCategories.Select(c => $"{c.Name} {c.Count}")));

        sb.AppendLine().AppendLine($"Possible duplicates ({r.Duplicates.Count})");
        foreach (var d in r.Duplicates.Take(maxRows))
            sb.AppendLine($"  {d.NameA}  |  {d.NameB}  ({d.Reason})");

        var alternatives = r.Alternatives ?? [];
        sb.AppendLine().AppendLine($"Alternatives: {alternatives.Count} groups of mods replacing exactly the same files");
        foreach (var a in alternatives.Take(maxRows))
            sb.AppendLine($"  {a.SharedFiles} files, {a.Enabled} of {a.Mods.Count} enabled: {string.Join(" | ", a.Mods.Select(m => m.Name))}");

        var together = r.Overlaps.Where(x => x.BothEnabled).ToList();
        sb.AppendLine().AppendLine($"File overlaps: {r.Overlaps.Count} pairs, {together.Count} with both mods enabled");
        foreach (var x in together.Take(maxRows))
            sb.AppendLine($"  {x.NameA}  |  {x.NameB}: {x.Overlap.Shared} shared files, {(x.Winner is { } w ? $"{w} wins by priority" : "same priority")}");

        var c = r.Compatibility;
        sb.AppendLine().AppendLine($"Body compatibility (from files): female only {c.FemaleOnly}, male only {c.MaleOnly}, both {c.Both}, no gear/body files {c.NoRaceFiles}; with Lalafell files {c.WithOwnLalafell}, with Hrothgar files {c.WithOwnHrothgar}");
        foreach (var m in c.Mismatches)
            sb.AppendLine($"  {m.Name}: {string.Join("; ", m.Evidence)}");

        sb.AppendLine().AppendLine(r.FoldersUnavailable is { } why ? $"Penumbra folders: unavailable ({why})" : $"Penumbra folders ({r.Folders.Count})");
        foreach (var f in r.Folders)
            sb.AppendLine($"  {f.Folder} ({f.Mods}): {string.Join(", ", f.TopCategories.Select(t => $"{t.Name} {t.Count}"))}");

        sb.AppendLine();
        if (r.PenumbraLocal is { } l)
        {
            sb.AppendLine($"Penumbra local data: {l.ForInstalledMods} installed mods ({l.Entries} entries), {l.Favorites} favourites, {l.WithNotes} with notes, {l.WithTags} with local tags");
            foreach (var x in l.Rows)
                sb.AppendLine($"  {x.Name}:{(x.Favorite ? " favourite;" : "")}{(x.Tags.Count > 0 ? $" tags {string.Join(", ", x.Tags)};" : "")}{(x.Note is { } n ? $" note \"{n}\"" : "")}");
        }
        else
        {
            sb.AppendLine($"Penumbra local data: unavailable ({r.PenumbraLocalUnavailable})");
        }

        return sb.ToString();
    }
}
