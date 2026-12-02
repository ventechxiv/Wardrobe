using System.Text.Json;
using Wardrobe.Contracts.Imports;

namespace Wardrobe.Core.Formats.Penumbra;

/// <summary>
/// Reads Penumbra's own download-watcher settings from <c>pluginConfigs/Penumbra/config/io.json</c>, section "Watcher"
/// (layout verified against the Penumbra repository, 2026-12-01). Penumbra writes a value only when it differs from the
/// default, and both switches default to off, so a missing file or key means "off". Read-only, shared access.
/// </summary>
public static class PenumbraIoConfig
{
    public const string Owner = "Penumbra";

    public static ExternalWatcherState Read(string ioJsonPath)
    {
        if (!File.Exists(ioJsonPath))
            return new ExternalWatcherState(Owner, false, false, null, null);
        try
        {
            using var stream = new FileStream(ioJsonPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Parse(stream);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new ExternalWatcherState(Owner, false, false, null, $"Could not read Penumbra's io.json: {e.Message}");
        }
    }

    public static ExternalWatcherState Parse(Stream json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("Watcher", out var w) || w.ValueKind != JsonValueKind.Object)
            return new ExternalWatcherState(Owner, false, false, null, null);

        bool Flag(string name) => w.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        var folder = w.TryGetProperty("WatchDirectory", out var d) && d.ValueKind == JsonValueKind.String && d.GetString() is { Length: > 0 } s ? s : null;
        return new ExternalWatcherState(Owner, Flag("EnableDirectoryWatch"), Flag("EnableAutomaticModImport"), folder, null);
    }
}
