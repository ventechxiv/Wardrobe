using System.IO.Compression;
using System.Threading.Channels;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Imports;
using Wardrobe.Core.Library;

namespace Wardrobe.Core.Imports;

public enum NoticeKind
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>Shows a short message to the user (a toast in game). Implemented outside Core.</summary>
public interface IUserNotifier
{
    void Notify(string title, string content, NoticeKind kind);
}

/// <summary>
/// Installs packages through the engine, one at a time. Penumbra's install call only queues, so each install waits for
/// the engine's "mod added" event and links it by name. Afterwards every collection is checked: the new mod must be
/// disabled. Wardrobe never enables, overwrites or deletes mods, and never deletes the user's download; the only files
/// it deletes are its own staging copies of packages taken out of a container.
/// </summary>
public sealed class ImportQueue : IDisposable
{
    public const string AutoImportKey = "imports.auto";

    private readonly IModEngine engine;
    private readonly DownloadWatcher watcher;
    private readonly IImportHistoryStore history;
    private readonly ISettingsStore settings;
    private readonly ModLibraryService library;
    private readonly IUserNotifier? notifier;
    private readonly string stagingRoot;
    private readonly TimeSpan addedTimeout;
    private readonly Channel<Request> requests = Channel.CreateUnbounded<Request>(new UnboundedChannelOptions { SingleReader = true });
    private readonly HashSet<long> handled = []; // never queued automatically (again)
    private readonly HashSet<long> active = []; // waiting or being imported now; both sets under the lock on "handled"
    private readonly CancellationTokenSource stop = new();
    private Task? worker;

    public ImportQueue(IModEngine engine, DownloadWatcher watcher, IImportHistoryStore history, ISettingsStore settings,
        ModLibraryService library, IUserNotifier? notifier, string stagingRoot, TimeSpan? addedTimeout = null)
    {
        this.engine = engine;
        this.watcher = watcher;
        this.history = history;
        this.settings = settings;
        this.library = library;
        this.notifier = notifier;
        this.stagingRoot = stagingRoot;
        this.addedTimeout = addedTimeout ?? TimeSpan.FromMinutes(3);
    }

    /// <summary>Import new, unambiguous downloads without asking. Off until the user turns it on.</summary>
    public bool AutoImport { get; private set; }

    /// <summary>The record currently being installed, if any.</summary>
    public long? Current { get; private set; }

    /// <summary>Imports waiting behind the current one. (Unbounded single-reader channels cannot count, so this is tracked here.)</summary>
    public int Pending => Volatile.Read(ref pending);

    private int pending;

    public bool CanInstall => engine.Capabilities.Supports(EngineCapability.ImportPackage)
                              && engine.Capabilities.Supports(EngineCapability.ChangeNotifications);

    public async Task StartAsync(CancellationToken ct = default)
    {
        AutoImport = await settings.GetAsync(AutoImportKey, ct).ConfigureAwait(false) == "true";

        // An import cut short by closing the game may or may not have reached Penumbra: never retry it blindly.
        foreach (var r in await history.GetRecentAsync(ct: ct).ConfigureAwait(false))
            if (r.State is ImportState.Queued or ImportState.Installing)
                await history.SetStateAsync(r.Id, ImportState.Failed, "Interrupted (Wardrobe was closed). Check Penumbra before importing again.", ct: ct).ConfigureAwait(false);

        // Staging copies left by an interrupted import are Wardrobe's own files.
        if (Directory.Exists(stagingRoot))
            foreach (var d in Directory.EnumerateDirectories(stagingRoot, "import-*"))
                TryDelete(d);

        watcher.RequestReload();
        watcher.Changed += OnWatcherChanged;
        library.Updated += OnLibraryUpdated;
        worker = Task.Run(() => RunAsync(stop.Token), CancellationToken.None);
        OnWatcherChanged();
    }

    public async Task SetAutoImportAsync(bool enabled, CancellationToken ct = default)
    {
        await settings.SetAsync(AutoImportKey, enabled ? "true" : "false", ct).ConfigureAwait(false);
        AutoImport = enabled;
        if (enabled)
            OnWatcherChanged();
    }

    /// <summary>Queues a user-requested import. For containers, <paramref name="nestedEntry"/> names the chosen package.</summary>
    public void Enqueue(long recordId, string? nestedEntry = null)
    {
        lock (handled)
        {
            handled.Add(recordId);
            if (!active.Add(recordId))
                return; // a second click while it waits or runs must not install it twice
        }

        Queue(new Request(recordId, nestedEntry, Automatic: false), null);
    }

    private void Queue(Request request, string? message)
    {
        var written = history.SetStateAsync(request.RecordId, ImportState.Queued, message, chosenEntry: request.NestedEntry);
        _ = written.ContinueWith(_ => watcher.RequestReload(), TaskScheduler.Default);
        Interlocked.Increment(ref pending);
        requests.Writer.TryWrite(request with { Written = written });
    }

    private const string NameTaken = "An installed mod has this name";

    /// <summary>Why this record would not be imported automatically, or null when it would be.</summary>
    public string? AutoImportBlocker(ImportRecord r)
    {
        if (r.State != ImportState.Ready)
            return "Only checked packages (or archives of packages) are imported automatically.";
        if (r.Baseline)
            return "Was already in the folder when Wardrobe started watching it.";
        if (r.Message is DownloadWatcher.RecheckedNote or DownloadWatcher.UnignoredNote)
            return "It waits for you.";
        if (library.Snapshot is not { Error: null } known || known.LoadedAt == DateTimeOffset.MinValue)
            return "The list of installed mods has not been read yet.";
        if (!watcher.IsWatched(r.SourcePath))
            return "Its folder is no longer watched.";
        if (watcher.External?.Error is not null)
            return "Penumbra's own import settings could not be read.";
        if (watcher.IsClaimedByExternal(Path.GetDirectoryName(r.SourcePath) ?? string.Empty))
            return "Penumbra's own watcher imports from this folder.";
        if (InstalledNameMatch(r) is { } match)
            return $"{NameTaken} (\"{match}\").";
        if (watcher.Records.Any(o => o.Id != r.Id && o.Sha256 == r.Sha256 && o.State is ImportState.Installed or ImportState.Queued or ImportState.Installing))
            return "The same file is already being imported or was imported.";
        return null;
    }

    public string? InstalledNameMatch(ImportRecord r)
    {
        return InstalledNameMatch(r.Info?.Name);
    }

    private string? InstalledNameMatch(string? name, LibrarySnapshot? known = null)
    {
        if (name is null)
            return null;
        var key = LibraryReportBuilder.NormalizeName(name);
        return (known ?? library.Snapshot).Mods.FirstOrDefault(m => LibraryReportBuilder.NormalizeName(m.Name) == key)?.Name;
    }

    private void OnLibraryUpdated(LibrarySnapshot _) => OnWatcherChanged();

    private void OnWatcherChanged()
    {
        if (!AutoImport || !CanInstall)
            return;
        foreach (var r in watcher.Records)
        {
            if (AutoImportBlocker(r) is { } why)
            {
                // Decided for good: deleting that mod later must not bring this download in by itself.
                if (why.StartsWith(NameTaken, StringComparison.Ordinal))
                {
                    lock (handled)
                        if (!handled.Add(r.Id))
                            continue;
                    _ = Finish(r.Id, ImportState.AlreadyImported, $"Not imported automatically: {why}", null)
                        .ContinueWith(t => watcher.RequestReload(), TaskScheduler.Default);
                }

                continue;
            }

            lock (handled)
            {
                if (!handled.Add(r.Id))
                    continue;
                active.Add(r.Id);
            }

            Queue(new Request(r.Id, null, Automatic: true), "Queued automatically.");
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var request in requests.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                Interlocked.Decrement(ref pending);
                Current = request.RecordId;
                try
                {
                    if (request.Written is { } written)
                        await written.ConfigureAwait(false); // "queued" must not overwrite a later state
                    await InstallAsync(request, ct).ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    await Finish(request.RecordId, ImportState.Failed, $"Import failed: {e.Message}", null).ConfigureAwait(false);
                }
                finally
                {
                    Current = null;
                    lock (handled)
                        active.Remove(request.RecordId);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>One install, start to finish. Internal for tests.</summary>
    internal async Task InstallAsync(Request request, CancellationToken ct)
    {
        var all = await history.GetRecentAsync(ct: ct).ConfigureAwait(false);
        var rec = all.FirstOrDefault(r => r.Id == request.RecordId);
        if (rec is null)
            return;
        if (request.Automatic)
        {
            // Several downloads can be queued together: an earlier one may have brought this mod in by now.
            if (rec.Sha256 is { } same && all.FirstOrDefault(o => o.Id != rec.Id && o.Sha256 == same && o.State == ImportState.Installed) is { } twin)
            {
                await Finish(rec.Id, ImportState.AlreadyImported, $"Same file as \"{twin.FileName}\", which was imported.", null).ConfigureAwait(false);
                return;
            }

            if (library.IsStale)
                await library.RefreshAsync(ct).ConfigureAwait(false); // the import before this one is not in the list yet
            if (InstalledNameMatch(rec) is { } match)
            {
                await Finish(rec.Id, ImportState.AlreadyImported, $"Not imported automatically: {NameTaken} (\"{match}\").", null).ConfigureAwait(false);
                return;
            }
        }

        if (!CanInstall)
        {
            await Finish(rec.Id, ImportState.Failed, "The mod engine cannot import packages right now (is Penumbra loaded?).", null).ConfigureAwait(false);
            return;
        }

        // The download must still be exactly the file that was checked.
        var info = new FileInfo(rec.SourcePath);
        if (!info.Exists || info.Length != rec.Size || info.LastWriteTimeUtc != rec.LastWrite.UtcDateTime)
        {
            await Finish(rec.Id, ImportState.Failed, "The file changed or disappeared after it was checked. It will be checked again if it is still there.", null).ConfigureAwait(false);
            return;
        }

        var staging = Path.Combine(stagingRoot, $"import-{rec.Id}-{Guid.NewGuid():N}");
        var keepStaging = false; // Penumbra may still be reading the copy after a timeout: leave it for the next start
        try
        {
            string package;
            string? expectedName;
            if (request.NestedEntry is { } entry)
            {
                try
                {
                    package = ExtractNested(rec, entry, staging);
                }
                catch (Exception e) when (e is InvalidOperationException or InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    await Finish(rec.Id, ImportState.Failed, e.Message, null).ConfigureAwait(false);
                    return;
                }

                var nested = PackageInspector.Inspect(package);
                if (!nested.IsInstallable)
                {
                    await Finish(rec.Id, ImportState.Failed, $"\"{Path.GetFileName(entry)}\" is not an importable package: {nested.Problem ?? nested.Kind.ToString()}", null).ConfigureAwait(false);
                    return;
                }

                expectedName = nested.Info?.Name;
            }
            else if (rec.Kind == PackageKind.Container)
            {
                keepStaging = await InstallAllAsync(rec, request, staging, ct).ConfigureAwait(false);
                return;
            }
            else
            {
                if (rec.Kind is not (PackageKind.PenumbraPackage or PackageKind.TexToolsPackage))
                {
                    await Finish(rec.Id, ImportState.Failed, "This file is not a single mod package.", null).ConfigureAwait(false);
                    return;
                }

                if (rec.Sha256 is { } expected && await Task.Run(() => PackageInspector.Sha256(rec.SourcePath), ct).ConfigureAwait(false) != expected)
                {
                    await Finish(rec.Id, ImportState.Failed, "The file's content changed after it was checked.", null).ConfigureAwait(false);
                    return;
                }

                package = rec.SourcePath;
                expectedName = rec.Info?.Name;
            }

            await history.SetStateAsync(rec.Id, ImportState.Installing, "Penumbra is importing…", chosenEntry: request.NestedEntry, ct: ct).ConfigureAwait(false);
            watcher.RequestReload();
            var (mod, linkNote) = await InstallAndWaitAsync(package, expectedName, ct).ConfigureAwait(false);
            if (mod is null)
            {
                keepStaging = true;
                await Finish(rec.Id, ImportState.Failed, linkNote, null).ConfigureAwait(false);
                return;
            }

            var enabledIn = await EnabledInAsync(mod.Value, ct).ConfigureAwait(false);
            var name = expectedName ?? mod.Value.Directory;
            string message;
            if (enabledIn is null)
                message = $"Installed as \"{mod.Value.Directory}\". Could not check collections.";
            else if (enabledIn.Count == 0)
                message = $"Installed as \"{mod.Value.Directory}\", disabled in every collection.";
            else
                message = $"Installed as \"{mod.Value.Directory}\", but enabled in: {string.Join(", ", enabledIn)}. Wardrobe did not enable it and did not change it.";
            if (linkNote.Length > 0)
                message += " " + linkNote;

            await Finish(rec.Id, ImportState.Installed, message, mod).ConfigureAwait(false);
            notifier?.Notify(request.Automatic ? "Imported a new download" : "Imported", $"{name} — {(enabledIn is { Count: > 0 } ? "check: enabled in " + string.Join(", ", enabledIn) : "disabled, ready when you are")}",
                enabledIn is { Count: > 0 } ? NoticeKind.Warning : NoticeKind.Success);
        }
        finally
        {
            if (!keepStaging)
                TryDelete(staging);
        }
    }

    /// <summary>
    /// Every mod package inside an archive (.zip, .7z, .rar), one after another: each is copied out to Wardrobe's staging folder,
    /// checked like a download of its own, and handed to the engine. Nothing is extracted into the user's folders.
    /// True when an import was not confirmed: Penumbra may still read that copy.
    /// </summary>
    private async Task<bool> InstallAllAsync(ImportRecord rec, Request request, string staging, CancellationToken ct)
    {
        if (rec.Sha256 is { } expected && await Task.Run(() => PackageInspector.Sha256(rec.SourcePath), ct).ConfigureAwait(false) != expected)
        {
            await Finish(rec.Id, ImportState.Failed, "The file's content changed after it was checked.", null).ConfigureAwait(false);
            return false;
        }

        var before = library.Snapshot; // packages of this archive may share a name with each other, only not with earlier mods
        var unconfirmed = false;
        var skipped = 0;
        var installed = new List<ModId>();
        var problems = new List<string>();
        var i = 0;
        foreach (var n in rec.Nested)
        {
            i++;
            var file = Path.GetFileName(n.EntryPath);
            await history.SetStateAsync(rec.Id, ImportState.Installing, $"Penumbra is importing {i} of {rec.Nested.Count}: {file}…", ct: ct).ConfigureAwait(false);
            watcher.RequestReload();
            string package;
            try
            {
                package = ExtractNested(rec, n.EntryPath, Path.Combine(staging, i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
            catch (Exception e) when (e is InvalidOperationException or InvalidDataException or IOException or UnauthorizedAccessException
                                           or SharpCompress.Common.SharpCompressException)
            {
                problems.Add($"{file}: {e.Message}");
                continue;
            }

            var inner = PackageInspector.Inspect(package);
            if (!inner.IsInstallable)
            {
                problems.Add($"{file}: not an importable package ({inner.Problem ?? inner.Kind.ToString()})");
                continue;
            }

            if (request.Automatic && InstalledNameMatch(inner.Info?.Name, before) is { } match)
            {
                skipped++;
                problems.Add($"{file}: an installed mod has this name (\"{match}\")");
                continue;
            }

            var (mod, note) = await InstallAndWaitAsync(package, inner.Info?.Name, ct).ConfigureAwait(false);
            if (mod is { } m)
                installed.Add(m);
            else
            {
                unconfirmed = true;
                problems.Add($"{file}: {note}");
            }
        }

        var enabledSomewhere = new List<string>();
        foreach (var m in installed)
            if (await EnabledInAsync(m, ct).ConfigureAwait(false) is { Count: > 0 } where)
                enabledSomewhere.Add($"{m.Directory} ({string.Join(", ", where)})");

        if (installed.Count == 0)
        {
            if (skipped == rec.Nested.Count)
                await Finish(rec.Id, ImportState.AlreadyImported, $"Not imported automatically: {string.Join("; ", problems)}", null).ConfigureAwait(false);
            else
                await Finish(rec.Id, ImportState.Failed, $"None of the {rec.Nested.Count} packages could be imported: {string.Join("; ", problems)}", null).ConfigureAwait(false);
            return unconfirmed;
        }

        var message = $"Installed {installed.Count} of {rec.Nested.Count} packages: {string.Join(", ", installed.Select(m => m.Directory))}."
                      + (problems.Count > 0 ? $" Not imported: {string.Join("; ", problems)}." : "")
                      + (enabledSomewhere.Count > 0 ? $" Enabled in a collection (Wardrobe did not do this): {string.Join("; ", enabledSomewhere)}." : " All disabled.");
        await Finish(rec.Id, ImportState.Installed, message, installed[0]).ConfigureAwait(false);
        notifier?.Notify(request.Automatic ? "Imported a new download" : "Imported",
            $"{Path.GetFileName(rec.SourcePath)}: {installed.Count} mod{(installed.Count == 1 ? "" : "s")}, {(enabledSomewhere.Count > 0 ? "check: some are enabled" : "disabled, ready when you are")}",
            problems.Count > 0 || enabledSomewhere.Count > 0 ? NoticeKind.Warning : NoticeKind.Success);
        return unconfirmed;
    }

    /// <summary>
    /// Calls the engine and waits for the "mod added" event. Imports run one at a time, so the first added mod whose
    /// name matches is ours; if no name matches but exactly one mod was added, that one is taken (with a note).
    /// </summary>
    private async Task<(ModId? Mod, string Note)> InstallAndWaitAsync(string package, string? expectedName, CancellationToken ct)
    {
        var added = Channel.CreateUnbounded<ModId>();
        void OnChanged(ModChange c)
        {
            if (c.Kind == ModChangeKind.Added && c.Mod is { } m)
                added.Writer.TryWrite(m);
        }

        engine.Changed += OnChanged;
        try
        {
            var result = await engine.Mods.ImportPackageAsync(package, ct).ConfigureAwait(false);
            if (!result.IsSuccess)
                return (null, $"Penumbra refused the package: {result.Message ?? result.Status.ToString()}");

            var seen = new List<ModId>();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(addedTimeout);
            var key = expectedName is null ? null : LibraryReportBuilder.NormalizeName(expectedName);
            try
            {
                while (true)
                {
                    var mod = await added.Reader.ReadAsync(timeout.Token).ConfigureAwait(false);
                    seen.Add(mod);
                    if (key is null)
                        return (mod, string.Empty);
                    var meta = await engine.Mods.GetMetadataAsync(mod, ct).ConfigureAwait(false);
                    var name = meta.IsSuccess ? meta.Value!.Name : mod.Directory;
                    if (LibraryReportBuilder.NormalizeName(name) == key || LibraryReportBuilder.NormalizeName(mod.Directory).StartsWith(key, StringComparison.Ordinal))
                        return (mod, string.Empty);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return seen.Count == 1
                    ? (seen[0], $"Linked to \"{seen[0].Directory}\", the only mod Penumbra added, although its name differs.")
                    : (null, seen.Count == 0
                        ? $"Penumbra did not report a new mod within {addedTimeout.TotalMinutes:0} minutes. Check Penumbra's import window."
                        : $"Penumbra added {seen.Count} mods and none matched the package name; not linked.");
            }
        }
        finally
        {
            engine.Changed -= OnChanged;
        }
    }

    /// <summary>Names of collections in which the mod is enabled (directly or inherited); null when they cannot be read.</summary>
    private async Task<IReadOnlyList<string>?> EnabledInAsync(ModId mod, CancellationToken ct)
    {
        if (!engine.Capabilities.Supports(EngineCapability.ListCollections) || !engine.Capabilities.Supports(EngineCapability.ReadModSettings))
            return null;
        var collections = await engine.Collections.GetCollectionsAsync(ct).ConfigureAwait(false);
        if (!collections.IsSuccess)
            return null;
        var enabled = new List<string>();
        foreach (var c in collections.Value!)
        {
            var s = await engine.Settings.GetAsync(c.Id, mod, ct: ct).ConfigureAwait(false);
            if (s.IsSuccess && s.Value is { Enabled: true })
                enabled.Add(c.Name);
        }

        return enabled;
    }

    /// <summary>Copies one package out of a container into Wardrobe's own staging folder, within the inspected limits.</summary>
    private static string ExtractNested(ImportRecord rec, string entryPath, string staging)
    {
        if (!rec.Nested.Any(n => n.EntryPath == entryPath) || !PackageInspector.IsSafeEntryName(entryPath))
            throw new InvalidOperationException($"\"{entryPath}\" is not one of the packages found in this archive.");

        var declared = rec.Nested.First(n => n.EntryPath == entryPath).Size;
        Directory.CreateDirectory(staging);
        var target = Path.Combine(staging, SafeFileName(Path.GetFileName(entryPath)));
        if (File.Exists(target))
            target = Path.Combine(staging, $"{Guid.NewGuid():N}_{SafeFileName(Path.GetFileName(entryPath))}"); // same file name twice in one archive

        Span<byte> magic = stackalloc byte[6];
        using (var probe = File.OpenRead(rec.SourcePath))
            magic = magic[..probe.ReadAtLeast(magic, magic.Length, throwOnEndOfStream: false)];
        if (PackageInspector.IsSevenZipOrRar(magic))
        {
            using var archive = SharpCompress.Archives.ArchiveFactory.OpenArchive(rec.SourcePath, new SharpCompress.Readers.ReaderOptions());
            var other = archive.Entries.FirstOrDefault(e => !e.IsDirectory && e.Key is { } k && PackageInspector.EntryPath(k) == entryPath)
                        ?? throw new InvalidOperationException($"\"{entryPath}\" is no longer in the archive.");
            if (other.Size != declared)
                throw new InvalidOperationException("The archive changed after it was checked.");
            using var src = other.OpenEntryStream();
            CopyLimited(src, target, declared);
            return target;
        }

        using var zip = ZipFile.OpenRead(rec.SourcePath);
        var entry = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/') == entryPath)
                    ?? throw new InvalidOperationException($"\"{entryPath}\" is no longer in the archive.");
        if (entry.Length != declared)
            throw new InvalidOperationException("The archive changed after it was checked.");
        using (var src = entry.Open())
            CopyLimited(src, target, declared);
        return target;
    }

    /// <summary>Copies an archive entry to Wardrobe's staging folder, refusing more bytes than the entry declared.</summary>
    private static void CopyLimited(Stream src, string target, long declared)
    {
        using (var dst = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
        {
            var buffer = new byte[1 << 16];
            long total = 0;
            int n;
            while ((n = src.Read(buffer)) > 0)
            {
                total += n;
                if (total > declared)
                    throw new InvalidDataException("Archive entry is larger than it declares.");
                dst.Write(buffer, 0, n);
            }
        }
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
        return clean.Length == 0 ? "package.pmp" : clean;
    }

    private async Task Finish(long id, ImportState state, string message, ModId? mod)
    {
        await history.SetStateAsync(id, state, message, installedMod: mod).ConfigureAwait(false);
        watcher.RequestReload();
        if (state == ImportState.Failed)
            notifier?.Notify("Import failed", message, NoticeKind.Error);
    }

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public void Dispose()
    {
        watcher.Changed -= OnWatcherChanged;
        library.Updated -= OnLibraryUpdated;
        stop.Cancel();
        requests.Writer.TryComplete();
        try { worker?.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        stop.Dispose();
    }

    internal readonly record struct Request(long RecordId, string? NestedEntry, bool Automatic, Task? Written = null);
}
