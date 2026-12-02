using Wardrobe.Contracts.Engine;

namespace Wardrobe.Core.Formats.Penumbra;

/// <summary>
/// Watches <c>&lt;root&gt;/&lt;mod&gt;/meta.json</c> files (read-only) and reports which mod changed.
/// Needed because Penumbra's IPC has no event for name/author/description/tag edits;
/// it only reports folder renames (ModMoved).
/// Events arrive on thread-pool threads and may repeat; consumers are expected to debounce.
/// </summary>
public sealed class ModMetaWatcher : IDisposable
{
    private readonly string root;
    private readonly Action<ModId> onChanged;
    private readonly Action<Exception>? onError;
    private FileSystemWatcher? watcher;

    public ModMetaWatcher(string root, Action<ModId> onChanged, Action<Exception>? onError = null)
    {
        this.root = Path.GetFullPath(root);
        this.onChanged = onChanged;
        this.onError = onError;
        Start();
    }

    public string Root => root;

    private void Start()
    {
        var w = new FileSystemWatcher(root, PenumbraModMetaReader.FileName)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
            InternalBufferSize = 64 * 1024,
        };
        w.Changed += OnFileEvent;
        w.Created += OnFileEvent;
        w.Renamed += OnFileEvent; // covers write-to-temp-then-rename saves
        w.Error += OnWatcherError;
        w.EnableRaisingEvents = true;
        watcher = w;
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        if (TryGetModId(root, e.FullPath) is { } id)
            onChanged(id);
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        onError?.Invoke(e.GetException());
        // Buffer overflow or transient failure: restart so we keep watching.
        try
        {
            Stop();
            Start();
        }
        catch (Exception ex)
        {
            onError?.Invoke(ex);
        }
    }

    /// <summary>Maps <c>root/ModFolder/meta.json</c> to <c>ModFolder</c>; anything deeper or elsewhere is ignored.</summary>
    public static ModId? TryGetModId(string root, string fullPath)
    {
        var relative = Path.GetRelativePath(root, fullPath);
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            return null;
        var parts = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2 && parts[1].Equals(PenumbraModMetaReader.FileName, StringComparison.OrdinalIgnoreCase)
            ? new ModId(parts[0])
            : null;
    }

    private void Stop()
    {
        if (watcher is null)
            return;
        watcher.EnableRaisingEvents = false;
        watcher.Changed -= OnFileEvent;
        watcher.Created -= OnFileEvent;
        watcher.Renamed -= OnFileEvent;
        watcher.Error -= OnWatcherError;
        watcher.Dispose();
        watcher = null;
    }

    public void Dispose() => Stop();
}
