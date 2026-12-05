using Wardrobe.Contracts.Engine;

namespace Wardrobe.Core.Library;

/// <summary>
/// "Open in Penumbra" for every place that shows a mod: opens the engine's own window with the mod selected, by its stable directory
/// first and its current (or saved) name second. Optional: engines without a window of their own (the future native engine) simply
/// report it as unavailable, and every button greys out.
/// </summary>
public sealed class ModNavigationService(IModEngine engine, ModLibraryService library)
{
    /// <summary>The last result (shown under the buttons for a moment), or null.</summary>
    public string? LastMessage { get; private set; }

    public bool LastFailed { get; private set; }

    public string EngineName => engine.DisplayName;

    public bool IsAvailable => engine.Ui is not null && engine.Capabilities.Supports(EngineCapability.OpenModInUi);

    /// <summary>Why the action is greyed out, or null when it is available.</summary>
    public string? UnavailableReason
        => engine.Ui is null ? $"{engine.DisplayName} has no window to open."
            : !engine.Capabilities.Supports(EngineCapability.OpenModInUi) ? engine.Capabilities[EngineCapability.OpenModInUi].Reason ?? $"{engine.DisplayName} is not available."
            : null;

    public bool IsInstalled(ModId mod) => library.Snapshot.Mods.Any(r => r.Id == mod);

    /// <summary>
    /// Tooltip text for the button: what will be selected, and which collection's settings the engine shows (Penumbra's API cannot pick the
    /// collection its settings panel uses; it keeps the one selected in Penumbra).
    /// </summary>
    public string Describe(ModId mod, string? name)
    {
        if (UnavailableReason is { } why)
            return why;
        var installed = IsInstalled(mod);
        var text = installed
            ? $"Opens {engine.DisplayName} with \"{name ?? mod.Directory}\" selected."
            : $"\"{name ?? mod.Directory}\" is not installed under that folder; {engine.DisplayName} is searched by name instead.";
        if (library.Snapshot.Collection is { } c)
            text += $"\nWardrobe uses the collection \"{c.Name}\". {engine.DisplayName} shows the settings of the collection selected in its own window.";
        return text;
    }

    /// <summary>Opens the mod. The current name from the library is preferred over <paramref name="savedName"/> (mods can be renamed).</summary>
    public async Task<bool> OpenAsync(ModId mod, string? savedName, CancellationToken ct = default)
    {
        if (engine.Ui is not { } ui || UnavailableReason is { } why)
        {
            Report(UnavailableReason ?? "Not available.", true);
            return false;
        }

        var name = library.Snapshot.Mods.FirstOrDefault(r => r.Id == mod)?.Name ?? savedName;
        var r = await ui.OpenModAsync(mod, name, ct).ConfigureAwait(false);
        if (r.IsSuccess || r.Status == EngineStatus.NothingChanged)
        {
            Report($"Opened {engine.DisplayName}: {name ?? mod.Directory}.", false);
            return true;
        }

        Report(r.Status == EngineStatus.NotFound
            ? $"{r.Message} Opened {engine.DisplayName}'s mod list instead."
            : r.Message ?? $"{engine.DisplayName} could not open the mod ({r.Status}).", true);
        return false;
    }

    private void Report(string message, bool failed)
    {
        LastMessage = message;
        LastFailed = failed;
    }
}
