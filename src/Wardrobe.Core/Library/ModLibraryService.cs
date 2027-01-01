using Wardrobe.Contracts.Engine;

namespace Wardrobe.Core.Library;

public sealed record ModRow(ModId Id, string Name, bool Enabled, int Priority, bool Inherited, bool HasSettings);

public sealed record LibrarySnapshot(
    CollectionInfo? Collection,
    IReadOnlyList<ModRow> Mods,
    DateTimeOffset LoadedAt,
    string? Error)
{
    public static readonly LibrarySnapshot Empty = new(null, [], DateTimeOffset.MinValue, null);
}

/// <summary>
/// Keeps an in-memory view of the installed mods and their state in the local player's collection.
/// Milestone 1: memory only. Milestone 1.5 persists to the database.
/// Never changes any mod setting except through an explicit user call such as <see cref="SetEnabledAsync"/>.
/// </summary>
public sealed class ModLibraryService : IDisposable
{
    private readonly IModEngine engine;
    private readonly SemaphoreSlim refreshLock = new(1, 1);
    private volatile LibrarySnapshot snapshot = LibrarySnapshot.Empty;
    private volatile bool stale = true;

    public ModLibraryService(IModEngine engine)
    {
        this.engine = engine;
        engine.Changed += OnEngineChanged;
        engine.HealthChanged += OnHealthChanged;
    }

    public LibrarySnapshot Snapshot => snapshot;

    /// <summary>True when the engine reported changes since the last refresh.</summary>
    public bool IsStale => stale;

    public bool IsRefreshing => refreshLock.CurrentCount == 0;

    public event Action<LibrarySnapshot>? Updated;

    public async Task<LibrarySnapshot> RefreshAsync(CancellationToken ct = default)
    {
        await refreshLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            stale = false;
            var result = await LoadAsync(ct).ConfigureAwait(false);
            snapshot = result;
            Updated?.Invoke(result);
            return result;
        }
        finally
        {
            refreshLock.Release();
        }
    }

    /// <summary>
    /// The collection your character uses right now; the library is refreshed first when it still shows another one (just after changing
    /// character). Ask this before changing anything.
    /// </summary>
    public async Task<CollectionInfo?> CurrentCollectionAsync(CancellationToken ct = default)
    {
        var live = await engine.Collections.GetLocalPlayerCollectionAsync(ct).ConfigureAwait(false);
        if (snapshot.Collection is not { } known || (live.Value is { } now && now.Id != known.Id))
            await RefreshAsync(ct).ConfigureAwait(false);
        return snapshot.Collection;
    }

    private async Task<LibrarySnapshot> LoadAsync(CancellationToken ct)
    {
        var mods = await engine.Mods.GetModsAsync(ct).ConfigureAwait(false);
        if (!mods.IsSuccess || mods.Value is null)
            return new LibrarySnapshot(null, [], DateTimeOffset.Now, mods.Message ?? mods.Status.ToString());

        var collection = await ResolveCollectionAsync(ct).ConfigureAwait(false);
        IReadOnlyDictionary<ModId, ModSettings> settings = new Dictionary<ModId, ModSettings>();
        string? error = null;
        if (collection is not null)
        {
            var all = await engine.Settings.GetAllAsync(collection.Id, ignoreInheritance: false, ct).ConfigureAwait(false);
            if (all.IsSuccess && all.Value is not null)
                settings = all.Value;
            else
                error = $"Could not read settings: {all.Message ?? all.Status.ToString()}";
        }
        else
        {
            error = "No collection is available for the local player.";
        }

        var rows = mods.Value
            .Select(m => settings.TryGetValue(m.Id, out var s)
                ? new ModRow(m.Id, m.Name, s.Enabled, s.Priority, s.Inherited, true)
                : new ModRow(m.Id, m.Name, false, 0, false, false))
            .ToList();

        return new LibrarySnapshot(collection, rows, DateTimeOffset.Now, error);
    }

    /// <summary>Local player's effective collection, falling back to Penumbra's "Yourself" then "Base" assignment.</summary>
    private async Task<CollectionInfo?> ResolveCollectionAsync(CancellationToken ct)
    {
        var local = await engine.Collections.GetLocalPlayerCollectionAsync(ct).ConfigureAwait(false);
        if (local.IsSuccess && local.Value is not null)
            return local.Value;

        var assignments = await engine.Collections.GetAssignmentsAsync(ct).ConfigureAwait(false);
        if (!assignments.IsSuccess || assignments.Value is null)
            return null;

        var pick = assignments.Value.FirstOrDefault(a => a.Role == CollectionRole.Yourself)
                   ?? assignments.Value.FirstOrDefault(a => a.Role == CollectionRole.Base);
        return pick is null ? null : new CollectionInfo(pick.Collection, pick.ActorDescription ?? pick.Collection.ToString());
    }

    /// <summary>User-initiated enable/disable in the snapshot's collection.</summary>
    public async Task<EngineResult> SetEnabledAsync(ModId mod, bool enabled, CancellationToken ct = default)
    {
        var collection = snapshot.Collection;
        if (collection is null)
            return EngineResult.Fail(EngineStatus.InvalidArgument, "No collection selected.");
        if (await CurrentCollectionAsync(ct).ConfigureAwait(false) is { } live && live.Id != collection.Id)
            return EngineResult.Fail(EngineStatus.InvalidArgument, $"Your character uses the collection \"{live.Name}\" now, so nothing was changed. Try again.");

        var result = await engine.Settings.SetEnabledAsync(collection.Id, mod, enabled, ct).ConfigureAwait(false);
        if (result.IsSuccess)
        {
            var rows = snapshot.Mods
                .Select(r => r.Id == mod ? r with { Enabled = enabled, Inherited = false, HasSettings = true } : r)
                .ToList();
            snapshot = snapshot with { Mods = rows };
            Updated?.Invoke(snapshot);
        }

        return result;
    }

    private void OnEngineChanged(ModChange change) => stale = true;
    private void OnHealthChanged(EngineHealth health) => stale = true;

    public void Dispose()
    {
        engine.Changed -= OnEngineChanged;
        engine.HealthChanged -= OnHealthChanged;
        refreshLock.Dispose();
    }
}
