using Wardrobe.Contracts.Engine;

namespace Wardrobe.Contracts.Imports;

/// <summary>What a downloaded file turned out to be, decided by its content (not its extension).</summary>
public enum PackageKind
{
    /// <summary>Penumbra mod package (.pmp / .pcp): zip with meta.json and default_mod.json.</summary>
    PenumbraPackage,
    /// <summary>TexTools mod pack (.ttmp2 / .ttmp): zip with TTMPL.mpl.</summary>
    TexToolsPackage,
    /// <summary>Zip holding one or more mod packages to choose from.</summary>
    Container,
    /// <summary>7z / rar: recognised but Wardrobe cannot open it.</summary>
    UnsupportedContainer,
    /// <summary>A readable archive with no mod package inside.</summary>
    NotAMod,
    /// <summary>Corrupt, truncated, or rejected by the safety limits.</summary>
    Rejected,
}

public sealed record PackageInfo(string? Name, string? Author, string? Version);

/// <summary>A mod package inside a container.</summary>
public sealed record NestedPackage(string EntryPath, long Size);

public sealed record InspectionResult(PackageKind Kind, PackageInfo? Info, IReadOnlyList<NestedPackage> Nested, string? Problem)
{
    public bool IsInstallable => Kind is PackageKind.PenumbraPackage or PackageKind.TexToolsPackage;
}

public enum ImportState
{
    /// <summary>Found; not yet inspected.</summary>
    Detected,
    /// <summary>Inspected; a single installable package.</summary>
    Ready,
    /// <summary>A container: the user has to pick a package.</summary>
    NeedsChoice,
    /// <summary>Not something Wardrobe can import (7z/rar, not a mod, rejected).</summary>
    NotImportable,
    /// <summary>Same file content as an earlier import.</summary>
    AlreadyImported,
    Ignored,
    Queued,
    Installing,
    Installed,
    Failed,
}

/// <summary>
/// One downloaded file as Wardrobe saw it. Identified by path + size + write time, so a re-download with new
/// content is a new record. <see cref="Baseline"/> marks files that already existed when the folder was first watched:
/// those are never imported automatically.
/// </summary>
public sealed record ImportRecord(
    long Id,
    string SourcePath,
    string FileName,
    long Size,
    DateTimeOffset LastWrite,
    string? Sha256,
    PackageKind? Kind,
    PackageInfo? Info,
    IReadOnlyList<NestedPackage> Nested,
    ImportState State,
    string? Message,
    bool Baseline,
    DateTimeOffset DetectedAt,
    DateTimeOffset UpdatedAt,
    ModId? InstalledMod = null,
    string? ChosenEntry = null);

/// <summary>Import history (user data: scans never prune it; nothing is deleted automatically).</summary>
public interface IImportHistoryStore
{
    /// <summary>Returns the existing record for this file version, or creates one in <see cref="ImportState.Detected"/>.</summary>
    Task<ImportRecord> GetOrAddAsync(string path, long size, DateTimeOffset lastWrite, bool baseline, CancellationToken ct = default);

    Task SaveInspectionAsync(long id, string? sha256, InspectionResult result, ImportState state, string? message, CancellationToken ct = default);

    Task SetStateAsync(long id, ImportState state, string? message, ModId? installedMod = null, string? chosenEntry = null, CancellationToken ct = default);

    Task<IReadOnlyList<ImportRecord>> GetRecentAsync(int limit = 500, CancellationToken ct = default);

    /// <summary>Records with this content hash that were installed or ignored before (excluding <paramref name="exceptId"/>).</summary>
    Task<IReadOnlyList<ImportRecord>> FindByHashAsync(string sha256, long exceptId, CancellationToken ct = default);

    /// <summary>True when any file from this folder has been recorded (i.e. the folder was watched before).</summary>
    Task<bool> HasSeenFolderAsync(string folder, CancellationToken ct = default);
}

/// <summary>Small persistent key/value settings (stored in the database).</summary>
public interface ISettingsStore
{
    Task<string?> GetAsync(string key, CancellationToken ct = default);
    Task SetAsync(string key, string value, CancellationToken ct = default);
}

/// <summary>A mod manager's own download watcher, so Wardrobe never imports the same file a second time.</summary>
public sealed record ExternalWatcherState(string Owner, bool WatchEnabled, bool AutoImportEnabled, string? Folder, string? Error);

public interface IExternalImportWatcher
{
    ExternalWatcherState Read();
}
