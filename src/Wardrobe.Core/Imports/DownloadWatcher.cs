using System.Collections.Concurrent;
using System.Text.Json;
using Wardrobe.Contracts.Imports;

namespace Wardrobe.Core.Imports;

/// <summary>A watched folder. Files that already existed before <see cref="AddedAt"/> are "baseline": never auto-imported.</summary>
public sealed record WatchedFolder(string Path, DateTimeOffset AddedAt);

/// <summary>
/// Watches folders for downloaded mod packages, waits until each file is complete, inspects and hashes it, and records
/// it in the import history. Strictly read-only towards the folders: it never moves, renames or deletes a file.
/// A periodic reconciliation scan covers events the OS watcher drops.
/// </summary>
public sealed class DownloadWatcher : IDisposable
{
    public const string FoldersKey = "imports.folders";

    private readonly IImportHistoryStore history;
    private readonly ISettingsStore settings;
    private readonly IExternalImportWatcher? external;
    private readonly Func<string?> defaultFolder;
    private readonly TimeSpan settle;
    private readonly TimeSpan reconcileEvery;
    private readonly TimeProvider time;
    private readonly ConcurrentDictionary<string, Observation> pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<FileSystemWatcher> watchers = [];
    private readonly SemaphoreSlim processGate = new(1, 1);
    private readonly SemaphoreSlim reloadGate = new(1, 1); // an older read must not replace a newer one
    private readonly CancellationTokenSource stop = new();
    private volatile IReadOnlyList<WatchedFolder> folders = [];
    private volatile IReadOnlyList<ImportRecord> records = [];
    private Task? loop;
    private DateTimeOffset lastReconcile = DateTimeOffset.MinValue;

    public DownloadWatcher(IImportHistoryStore history, ISettingsStore settings, IExternalImportWatcher? external, Func<string?> defaultFolder,
        TimeSpan? settle = null, TimeSpan? reconcileEvery = null, TimeProvider? time = null)
    {
        this.history = history;
        this.settings = settings;
        this.external = external;
        this.defaultFolder = defaultFolder;
        this.settle = settle ?? TimeSpan.FromSeconds(3);
        this.reconcileEvery = reconcileEvery ?? TimeSpan.FromMinutes(5);
        this.time = time ?? TimeProvider.System;
    }

    public event Action? Changed;

    public IReadOnlyList<WatchedFolder> Folders => folders;
    public IReadOnlyList<ImportRecord> Records => records;

    /// <summary>Files seen but not yet complete (still downloading, or within the settle period).</summary>
    public int Waiting => pending.Count;

    public ExternalWatcherState? External { get; private set; }
    public string? LastError => watchError ?? fileError;

    private string? watchError; // until the folders are watched again
    private string? fileError; // until the next look at the folders or files
    public bool IsRunning => loop is { IsCompleted: false };

    /// <summary>Loads settings (first run: the default folder), starts OS watchers and the processing loop.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        var json = await settings.GetAsync(FoldersKey, ct).ConfigureAwait(false);
        var loaded = json is null ? null : JsonSerializer.Deserialize<List<WatchedFolder>>(json);
        if (loaded is null && defaultFolder() is { } d && Directory.Exists(d))
        {
            loaded = [new WatchedFolder(Path.GetFullPath(d), time.GetUtcNow())];
            await SaveFoldersAsync(loaded, ct).ConfigureAwait(false);
        }

        folders = loaded ?? [];
        RefreshExternal();
        RestartWatchers();
        await ReloadRecordsAsync(ct).ConfigureAwait(false);
        await RecheckRefusedAsync(ct).ConfigureAwait(false);
        loop = Task.Run(() => RunAsync(stop.Token), CancellationToken.None);
    }

    /// <summary>Shown on files refused up to 1.3.1.0 that turned out fine. They wait for the user, however old they are.</summary>
    public const string RecheckedNote = "Refused by mistake by an earlier version of Wardrobe. You can import it now.";

    /// <summary>Un-ignoring means "offer it again", not "import it now".</summary>
    public const string UnignoredNote = "No longer ignored. You can import it now.";

    /// <summary>Up to 1.3.1.0 files with very plain textures were refused. Looks at those still there once more.</summary>
    private async Task RecheckRefusedAsync(CancellationToken ct)
    {
        var refused = records.Where(r => r is { State: ImportState.NotImportable, Kind: PackageKind.Rejected }
                                         && r.Message?.StartsWith("Suspicious compression ratio", StringComparison.Ordinal) == true && FileMatches(r, r.SourcePath)).ToList();
        foreach (var r in refused)
        {
            await history.SetStateAsync(r.Id, ImportState.Detected, RecheckedNote, ct: ct).ConfigureAwait(false);
            pending.TryAdd(r.SourcePath, new Observation(-1, default, time.GetUtcNow()));
        }

        if (refused.Count > 0)
            await ReloadRecordsAsync(ct).ConfigureAwait(false);
    }

    public async Task AddFolderAsync(string path, CancellationToken ct = default)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!Directory.Exists(full))
            throw new DirectoryNotFoundException($"Folder not found: {full}");
        if (folders.Any(f => string.Equals(f.Path, full, StringComparison.OrdinalIgnoreCase)))
            return;
        var list = folders.Append(new WatchedFolder(full, time.GetUtcNow())).ToList();
        await SaveFoldersAsync(list, ct).ConfigureAwait(false);
        folders = list;
        RestartWatchers();
        lastReconcile = DateTimeOffset.MinValue;
        Changed?.Invoke();
    }

    /// <summary>Stops watching a folder. Its history stays.</summary>
    public async Task RemoveFolderAsync(string path, CancellationToken ct = default)
    {
        var list = folders.Where(f => !string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)).ToList();
        await SaveFoldersAsync(list, ct).ConfigureAwait(false);
        folders = list;
        RestartWatchers();
        Changed?.Invoke();
    }

    /// <summary>Reloads the history list (after another component changed a record).</summary>
    public void RequestReload() => _ = ReloadRecordsAsync(CancellationToken.None).ContinueWith(_ => { }, TaskScheduler.Default);

    public void RequestRescan()
    {
        lastReconcile = DateTimeOffset.MinValue;
        RefreshExternal();
    }

    public async Task SetIgnoredAsync(long id, bool ignored, CancellationToken ct = default)
    {
        if (records.FirstOrDefault(r => r.Id == id) is not { } rec)
            return;
        var state = ignored ? ImportState.Ignored : StateFor(rec.Kind, rec.Nested.Count);
        var message = ignored ? "Ignored by you." : state == ImportState.Ready ? UnignoredNote : null;
        if (!ignored && rec.Kind == PackageKind.Rejected && FileMatches(rec, rec.SourcePath))
        {
            (state, message) = (ImportState.Detected, RecheckedNote); // look again: the reason is no longer known, and the rules may have changed
        }

        await history.SetStateAsync(id, state, message, ct: ct).ConfigureAwait(false);
        if (state == ImportState.Detected)
            pending.TryAdd(rec.SourcePath, new Observation(-1, default, time.GetUtcNow()));
        await ReloadRecordsAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Scans every watched folder once (also used by tests).</summary>
    public void Reconcile()
    {
        lastReconcile = time.GetUtcNow();
        fileError = null;
        foreach (var f in folders)
        {
            if (!Directory.Exists(f.Path))
                continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(f.Path, "*", SearchOption.TopDirectoryOnly))
                    Observe(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                fileError = $"Could not list {f.Path}: {e.Message}";
            }
        }
    }

    /// <summary>One pass of the processing loop: completes and processes settled files.</summary>
    public async Task TickAsync(CancellationToken ct = default)
    {
        if (External?.Error is not null)
            RefreshExternal();
        if (time.GetUtcNow() - lastReconcile >= reconcileEvery)
            Reconcile();

        var now = time.GetUtcNow();
        foreach (var (path, seen) in pending.ToArray())
        {
            ct.ThrowIfCancellationRequested();
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                pending.TryRemove(path, out _);
                continue;
            }

            var current = new Observation(info.Length, info.LastWriteTimeUtc, now);
            if (current.Size != seen.Size || current.LastWrite != seen.LastWrite)
            {
                pending[path] = current; // still being written
                continue;
            }

            if (now - seen.Since < settle || !CanOpenWithoutWriters(path))
                continue;

            pending.TryRemove(path, out _);
            await ProcessAsync(info, ct).ConfigureAwait(false);
        }
    }

    private async Task ProcessAsync(FileInfo info, CancellationToken ct)
    {
        await processGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var folder = folders.FirstOrDefault(f => string.Equals(Path.GetDirectoryName(info.FullName), f.Path, StringComparison.OrdinalIgnoreCase));
            var arrived = info.CreationTimeUtc > info.LastWriteTimeUtc ? info.CreationTimeUtc : info.LastWriteTimeUtc;
            var baseline = folder is not null && arrived < folder.AddedAt;
            var rec = await history.GetOrAddAsync(info.FullName, info.Length, info.LastWriteTimeUtc, baseline, ct).ConfigureAwait(false);
            if (rec.State != ImportState.Detected)
                return; // this exact file version was handled before

            RefreshExternal(); // Penumbra's own importer may have been switched on or off since
            var (result, hash) = await Task.Run(() => (PackageInspector.Inspect(info.FullName), PackageInspector.Sha256(info.FullName)), ct).ConfigureAwait(false);
            var state = StateFor(result.Kind, result.Nested.Count);
            var message = state == ImportState.Ready && rec.Message == RecheckedNote ? RecheckedNote : null;
            if (result.Kind is not (PackageKind.Rejected or PackageKind.NotAMod or PackageKind.UnsupportedContainer)
                && (await history.FindByHashAsync(hash, rec.Id, ct).ConfigureAwait(false)).FirstOrDefault() is { } earlier)
            {
                state = ImportState.AlreadyImported;
                message = earlier.State == ImportState.Ignored
                    ? $"Same file as \"{earlier.FileName}\", which you ignored."
                    : $"Same file as \"{earlier.FileName}\", imported {earlier.UpdatedAt.LocalDateTime:g}.";
            }

            await history.SaveInspectionAsync(rec.Id, hash, result, state, message, ct).ConfigureAwait(false);
            fileError = null;
            await ReloadRecordsAsync(ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            pending.TryAdd(info.FullName, new Observation(-1, default, time.GetUtcNow())); // retry later
            fileError = $"{info.Name}: {e.Message}";
        }
        finally
        {
            processGate.Release();
        }
    }

    public static ImportState StateFor(PackageKind? kind, int nested) => kind switch
    {
        PackageKind.PenumbraPackage or PackageKind.TexToolsPackage => ImportState.Ready,
        // Archives holding mod packages are imported whole: every package inside (user's choice, 2026-12-01).
        PackageKind.Container when nested > 0 => ImportState.Ready,
        null => ImportState.Detected,
        _ => ImportState.NotImportable,
    };

    private void Observe(string path)
    {
        if (!PackageInspector.IsCandidate(path))
            return;
        if (records.Any(r => string.Equals(r.SourcePath, path, StringComparison.OrdinalIgnoreCase) && r.State != ImportState.Detected
                             && FileMatches(r, path)))
            return; // already handled, unchanged
        pending.TryAdd(path, new Observation(-1, default, time.GetUtcNow()));
    }

    private static bool FileMatches(ImportRecord r, string path)
    {
        var info = new FileInfo(path);
        return info.Exists && info.Length == r.Size && info.LastWriteTimeUtc == r.LastWrite.UtcDateTime;
    }

    private static bool CanOpenWithoutWriters(string path)
    {
        try
        {
            // FileShare.Read fails while another process still has the file open for writing.
            using var _ = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void RefreshExternal()
    {
        var before = External;
        try
        {
            External = external?.Read();
        }
        catch (Exception e)
        {
            External = new ExternalWatcherState("?", false, false, null, e.Message);
        }

        if (External != before)
            Changed?.Invoke(); // downloads may have been waiting for this
    }

    /// <summary>True when another manager auto-imports from this folder, so Wardrobe must not (step 2).</summary>
    public bool IsClaimedByExternal(string folder)
        => External is { WatchEnabled: true, AutoImportEnabled: true, Folder: { } f }
           && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(f)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), StringComparison.OrdinalIgnoreCase);

    public bool IsWatched(string file)
        => Path.GetDirectoryName(file) is { } folder && folders.Any(f => string.Equals(f.Path, folder, StringComparison.OrdinalIgnoreCase));

    private async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), time);
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    await TickAsync(ct).ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    fileError = e.Message;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void RestartWatchers()
    {
        lock (watchers)
        {
            foreach (var w in watchers)
                w.Dispose();
            watchers.Clear();
            watchError = null;
            foreach (var f in folders.Where(f => Directory.Exists(f.Path)))
            {
                try
                {
                    var w = new FileSystemWatcher(f.Path)
                    {
                        IncludeSubdirectories = false,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                        InternalBufferSize = 64 * 1024,
                    };
                    w.Created += (_, e) => Observe(e.FullPath);
                    w.Changed += (_, e) => Observe(e.FullPath);
                    w.Renamed += (_, e) => Observe(e.FullPath); // browser partial renamed to the final name
                    w.Error += (_, _) => lastReconcile = DateTimeOffset.MinValue;
                    w.EnableRaisingEvents = true;
                    watchers.Add(w);
                }
                catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
                {
                    watchError = $"Cannot watch {f.Path}: {e.Message}";
                }
            }
        }
    }

    private Task SaveFoldersAsync(IReadOnlyList<WatchedFolder> list, CancellationToken ct)
        => settings.SetAsync(FoldersKey, JsonSerializer.Serialize(list), ct);

    private async Task ReloadRecordsAsync(CancellationToken ct)
    {
        await reloadGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            records = await history.GetRecentAsync(ct: ct).ConfigureAwait(false);
        }
        finally
        {
            reloadGate.Release();
        }

        Changed?.Invoke();
    }

    public void Dispose()
    {
        stop.Cancel();
        lock (watchers)
        {
            foreach (var w in watchers)
                w.Dispose();
            watchers.Clear();
        }

        try { loop?.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        stop.Dispose();
    }

    private readonly record struct Observation(long Size, DateTime LastWrite, DateTimeOffset Since);
}
