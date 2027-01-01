using System.Collections.Concurrent;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Library;

namespace Wardrobe.Core.Library;

/// <summary>
/// Keeps the in-memory library and the persistent index in sync with the engine:
/// a full scan when the engine becomes available, then debounced incremental updates
/// from change events (including changes made directly in Penumbra).
/// </summary>
public sealed class LibrarySyncService : IDisposable
{
    private readonly IModEngine engine;
    private readonly ModLibraryService library;
    private readonly LibraryIndexer indexer;
    private readonly TimeSpan debounce;
    private readonly ConcurrentQueue<ModChange> pending = new();
    private readonly SemaphoreSlim syncLock = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private long generation;
    private bool fullScanDone;
    private bool engineReady;

    public LibrarySyncService(IModEngine engine, ModLibraryService library, LibraryIndexer indexer, TimeSpan? debounce = null)
    {
        this.engine = engine;
        this.library = library;
        this.indexer = indexer;
        this.debounce = debounce ?? TimeSpan.FromMilliseconds(750);
        engine.Changed += OnChanged;
        engine.HealthChanged += OnHealthChanged;
    }

    public bool AutoRefresh { get; set; } = true;
    public bool IsSyncing => syncLock.CurrentCount == 0;
    public ScanResult? LastScan { get; private set; }
    public string? LastError { get; private set; }

    public event Action<ScanResult>? ScanCompleted;

    /// <summary>Refresh the in-memory view and run a full index scan.</summary>
    public async Task FullSyncAsync(CancellationToken ct = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
        await syncLock.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            pending.Clear(); // a full scan supersedes queued changes
            await library.RefreshAsync(linked.Token).ConfigureAwait(false);
            var result = await indexer.FullScanAsync(linked.Token).ConfigureAwait(false);
            Complete(result);
            fullScanDone |= result.Error is null;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
        finally
        {
            syncLock.Release();
        }
    }

    /// <summary>
    /// Penumbra raises no event when a collection is assigned to the character, so the assignment is checked every <paramref name="interval"/>
    /// (one IPC read; nothing is scanned unless it changed). A change refreshes the library view, which re-reads every mod's settings in
    /// the new collection. Stops when the service is disposed.
    /// </summary>
    public void WatchCollection(TimeSpan interval)
        => _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(interval);
            try
            {
                while (await timer.WaitForNextTickAsync(lifetime.Token).ConfigureAwait(false))
                    await CheckCollectionAsync(lifetime.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        });

    /// <summary>Refreshes when the character's collection is no longer the one the library shows. Returns whether it changed.</summary>
    public async Task<bool> CheckCollectionAsync(CancellationToken ct = default)
    {
        if (!fullScanDone || !AutoRefresh)
            return false;
        var local = await engine.Collections.GetLocalPlayerCollectionAsync(ct).ConfigureAwait(false);
        if (!local.IsSuccess || local.Value is not { } now || library.Snapshot.Collection?.Id == now.Id)
            return false;
        OnChanged(new ModChange(ModChangeKind.EngineStateChanged, null, now.Id, "collection assignment changed"));
        return true;
    }

    private void OnHealthChanged(EngineHealth health)
    {
        var ready = health.State is EngineHealthState.Ready or EngineHealthState.Degraded;
        var back = ready && !engineReady; // mods may have changed unseen while it was away
        engineReady = ready;
        if (back || (ready && !fullScanDone))
            _ = Task.Run(() => FullSyncAsync());
    }

    // Called on the framework thread: only enqueue and schedule.
    private void OnChanged(ModChange change)
    {
        if (!AutoRefresh)
            return;
        pending.Enqueue(change);
        var mine = Interlocked.Increment(ref generation);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(debounce, lifetime.Token).ConfigureAwait(false);
                if (Interlocked.Read(ref generation) == mine)
                    await FlushAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private async Task FlushAsync()
    {
        await syncLock.WaitAsync(lifetime.Token).ConfigureAwait(false);
        try
        {
            var changes = new List<ModChange>();
            while (pending.TryDequeue(out var c))
                changes.Add(c);
            if (changes.Count == 0)
                return;

            await library.RefreshAsync(lifetime.Token).ConfigureAwait(false);
            if (changes.Any(c => c.Kind == ModChangeKind.LibraryMoved))
                Complete(await indexer.FullScanAsync(lifetime.Token).ConfigureAwait(false));
            else if (await indexer.ApplyChangesAsync(changes, lifetime.Token).ConfigureAwait(false) is { } result)
                Complete(result);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
        finally
        {
            syncLock.Release();
        }
    }

    private void Complete(ScanResult result)
    {
        LastScan = result;
        LastError = result.Error;
        ScanCompleted?.Invoke(result);
    }

    public void Dispose()
    {
        engine.Changed -= OnChanged;
        engine.HealthChanged -= OnHealthChanged;
        // Cancel but don't dispose: in-flight tasks may still read the token or release the lock.
        lifetime.Cancel();
    }
}
