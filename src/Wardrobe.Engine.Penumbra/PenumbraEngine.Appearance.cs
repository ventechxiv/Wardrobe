using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;
using Wardrobe.Contracts.Engine;

namespace Wardrobe.Engine.Penumbra;

/// <summary>
/// "Open in Penumbra" (<c>OpenMainWindow</c>) and the local player's loaded files (<c>GetPlayerResourcePaths</c>), both from
/// Penumbra.Api 5.19.2. Read-only apart from showing Penumbra's own window.
/// </summary>
public sealed partial class PenumbraEngine : IEngineUi
{
    private OpenMainWindow? openMainWindow;
    private GetPlayerResourcePaths? getPlayerResourcePaths;

    public IEngineUi Ui => this;

    private OpenMainWindow OpenWindowGate => openMainWindow ??= new OpenMainWindow(pi);
    private GetPlayerResourcePaths PlayerResourcesGate => getPlayerResourcePaths ??= new GetPlayerResourcePaths(pi);

    /// <summary>
    /// Selects the mod in Penumbra's Mods tab, by directory first (stable across renames of the display name), then by name.
    /// Penumbra's API cannot choose which collection its settings panel shows: it keeps the one selected in Penumbra.
    /// </summary>
    public Task<EngineResult> OpenModAsync(ModId mod, string? name, CancellationToken ct = default)
        => Call(EngineCapability.OpenModInUi, () =>
        {
            var ec = OpenWindowGate.Invoke(TabType.Mods, mod.Directory, string.Empty);
            if (ec == PenumbraApiEc.ModMissing && !string.IsNullOrWhiteSpace(name))
                ec = OpenWindowGate.Invoke(TabType.Mods, string.Empty, name);
            if (ec == PenumbraApiEc.ModMissing)
            {
                // Still show Penumbra's mod list, so the user can look for it.
                OpenWindowGate.Invoke(TabType.Mods, string.Empty, string.Empty);
                return EngineResult.Fail(EngineStatus.NotFound, $"Penumbra has no mod \"{name ?? mod.Directory}\" (folder \"{mod.Directory}\").");
            }

            return Map(ec, "Open in Penumbra");
        });

    /// <summary>
    /// The local player's loaded files. Penumbra reports actual paths (a file inside a mod folder for redirected files, a game path for
    /// vanilla or swapped files) mapped to the game paths they serve. Files inside Penumbra's mod folder are attributed to that mod.
    /// </summary>
    public Task<EngineResult<IReadOnlyList<LoadedResource>>> GetLocalPlayerResourcesAsync(CancellationToken ct = default)
        => Call(EngineCapability.ReadLoadedResources, () =>
        {
            var all = PlayerResourcesGate.Invoke();
            if (all is null || all.Count == 0)
                return EngineResult<IReadOnlyList<LoadedResource>>.Fail(EngineStatus.NotFound, "Penumbra reported no character (are you logged in?).");
            // Object 0 is the local player. The list also holds other players, so no other entry is guessed at (in GPose the copy of the
            // player has another index; detection then falls back to the enabled mods and says so).
            if (!all.TryGetValue(0, out var paths))
                return EngineResult<IReadOnlyList<LoadedResource>>.Fail(EngineStatus.NotFound, "Penumbra listed no files for your character (object 0).");
            var root = modRoot is { } r ? Path.GetFullPath(r).TrimEnd('\\', '/') + Path.DirectorySeparatorChar : null;
            var list = new List<LoadedResource>(paths.Count);
            foreach (var (actual, games) in paths)
                list.Add(new LoadedResource(actual, games.ToList(), ModOf(actual, root)));
            return EngineResult<IReadOnlyList<LoadedResource>>.Ok(list);
        });

    /// <summary>The mod folder a full file path lies in (first folder below Penumbra's mod root), or null.</summary>
    internal static ModId? ModOf(string actualPath, string? rootWithSeparator)
    {
        if (rootWithSeparator is null || !Path.IsPathRooted(actualPath))
            return null;
        string full;
        try
        {
            full = Path.GetFullPath(actualPath);
        }
        catch (Exception)
        {
            return null;
        }

        if (!full.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
            return null;
        var rest = full[rootWithSeparator.Length..];
        var cut = rest.IndexOfAny(['\\', '/']);
        return cut > 0 ? new ModId(rest[..cut]) : null;
    }
}
