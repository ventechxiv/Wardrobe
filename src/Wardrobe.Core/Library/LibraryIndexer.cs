using System.Collections.Concurrent;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;
using Wardrobe.Core.Classification;
using Wardrobe.Core.GameData;

namespace Wardrobe.Core.Library;

/// <summary>
/// Builds <see cref="IndexedMod"/> records from the engine (list + metadata) and writes them to the store.
/// Read-only towards the engine. Metadata reads run with bounded concurrency.
/// </summary>
public sealed class LibraryIndexer(IModEngine engine, ILibraryStore store, GameDataHolder? gameData = null, int maxConcurrency = 4)
{
    public async Task<ScanResult> FullScanAsync(CancellationToken ct = default)
    {
        var started = DateTimeOffset.Now;
        var list = await engine.Mods.GetModsAsync(ct).ConfigureAwait(false);
        if (!list.IsSuccess || list.Value is null)
            return new ScanResult(ScanKind.Full, started, DateTimeOffset.Now, 0, 0, 0, 0, list.Message ?? list.Status.ToString());

        var (indexed, failed) = await IndexAsync(list.Value, ct).ConfigureAwait(false);
        await store.SyncCategoriesAsync(Taxonomy.BuiltIn, ct).ConfigureAwait(false);
        var result = await store.ApplyFullScanAsync(indexed, failed, started, ct).ConfigureAwait(false);
        var analyzed = await AnalyzeAsync(list.Value.Select(m => m.Id).ToList(), ct).ConfigureAwait(false);
        return result with { Analyzed = analyzed, FinishedAt = DateTimeOffset.Now };
    }

    /// <summary>Applies engine change notifications. Settings changes don't affect the index.</summary>
    public async Task<ScanResult?> ApplyChangesAsync(IReadOnlyCollection<ModChange> changes, CancellationToken ct = default)
    {
        var started = DateTimeOffset.Now;
        var removed = new HashSet<ModId>();
        var touched = new HashSet<ModId>();

        foreach (var c in changes)
        {
            switch (c.Kind)
            {
                case ModChangeKind.Added when c.Mod is { } m:
                    touched.Add(m);
                    removed.Remove(m);
                    break;
                case ModChangeKind.MetadataChanged when c.Mod is { } m:
                    if (!removed.Contains(m)) // a later Added clears 'removed'; never upsert something we're about to remove
                        touched.Add(m);
                    break;
                case ModChangeKind.Deleted when c.Mod is { } m:
                    removed.Add(m);
                    touched.Remove(m);
                    break;
                case ModChangeKind.Moved when c.Mod is { } m:
                    if (!string.IsNullOrEmpty(c.Detail))
                    {
                        removed.Add(new ModId(c.Detail));
                        touched.Remove(new ModId(c.Detail));
                    }
                    touched.Add(m);
                    removed.Remove(m);
                    break;
            }
        }

        if (touched.Count == 0 && removed.Count == 0)
            return null;

        var names = new Dictionary<ModId, string>();
        if (touched.Count > 0)
        {
            var list = await engine.Mods.GetModsAsync(ct).ConfigureAwait(false);
            if (list.IsSuccess && list.Value is not null)
                foreach (var m in list.Value)
                    names[m.Id] = m.Name;
        }

        var summaries = touched
            .Where(names.ContainsKey) // a mod added then deleted before we looked is skipped
            .Select(id => new ModSummary(id, names[id]))
            .ToList();
        var (indexed, failed) = await IndexAsync(summaries, ct).ConfigureAwait(false);
        var result = await store.ApplyIncrementalAsync(indexed, removed.ToList(), failed, started, ct).ConfigureAwait(false);
        var analyzed = await AnalyzeAsync(summaries.Select(s => s.Id).ToList(), ct).ConfigureAwait(false);
        return result with { Analyzed = analyzed, FinishedAt = DateTimeOffset.Now };
    }

    /// <summary>
    /// Reads each mod's contents and classifies it, skipping mods whose definition and rules are unchanged
    /// since the last analysis. Returns how many mods were (re)analysed.
    /// </summary>
    public async Task<int> AnalyzeAsync(IReadOnlyCollection<ModId> mods, CancellationToken ct = default)
    {
        if (mods.Count == 0 || !engine.Capabilities.Supports(EngineCapability.ReadModContents))
            return 0;

        var known = await store.GetAnalysisFingerprintsAsync(ct).ConfigureAwait(false);
        var data = gameData?.Current;
        var pending = new ConcurrentBag<ModAnalysis>();
        await Parallel.ForEachAsync(mods, new ParallelOptions { MaxDegreeOfParallelism = maxConcurrency, CancellationToken = ct }, async (id, token) =>
        {
            var r = await engine.Mods.GetContentsAsync(id, token).ConfigureAwait(false);
            if (!r.IsSuccess || r.Value is null)
                return;
            if (known.TryGetValue(id, out var fp) && fp == ModAnalyzer.FingerprintFor(r.Value, data))
                return;
            pending.Add(ModAnalyzer.Analyze(r.Value, data));
        }).ConfigureAwait(false);

        foreach (var batch in pending.Chunk(AnalysisBatchSize))
            await store.SaveAnalysesAsync(batch, ct).ConfigureAwait(false);
        return pending.Count;
    }

    private const int AnalysisBatchSize = 50;

    private async Task<(IReadOnlyList<IndexedMod> Indexed, int Failed)> IndexAsync(IReadOnlyList<ModSummary> mods, CancellationToken ct)
    {
        var results = new ConcurrentBag<IndexedMod>();
        var failed = 0;
        var canReadMeta = engine.Capabilities.Supports(EngineCapability.ReadModMetadata);

        await Parallel.ForEachAsync(mods, new ParallelOptions { MaxDegreeOfParallelism = maxConcurrency, CancellationToken = ct }, async (m, token) =>
        {
            ModMetadata? meta = null;
            if (canReadMeta)
            {
                var r = await engine.Mods.GetMetadataAsync(m.Id, token).ConfigureAwait(false);
                if (r.IsSuccess)
                    meta = r.Value;
                else
                    Interlocked.Increment(ref failed);
            }

            // A mod whose metadata can't be read is still indexed by name, so it never disappears from the library.
            results.Add(new IndexedMod(
                m.Id,
                m.Name,
                meta?.EngineIdentifier,
                meta?.Author,
                meta?.Version,
                meta?.Website,
                meta?.Description,
                meta?.Tags ?? []));
        }).ConfigureAwait(false);

        return (results.ToList(), failed);
    }
}
