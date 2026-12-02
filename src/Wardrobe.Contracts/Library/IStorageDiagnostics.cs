namespace Wardrobe.Contracts.Library;

/// <summary>Human-readable facts about the storage backend, shown on the diagnostics screen.</summary>
public interface IStorageDiagnostics
{
    /// <summary>Null until storage is initialised; the string explains a failure when initialisation failed.</summary>
    IReadOnlyList<KeyValuePair<string, string>>? GetDiagnostics(out string? error);
}
