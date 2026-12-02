using Dalamud.Plugin;
using Wardrobe.Contracts.Imports;
using Wardrobe.Core.Formats.Penumbra;

namespace Wardrobe.Engine.Penumbra;

/// <summary>Penumbra's own download watcher settings (read-only), so Wardrobe never imports a file Penumbra also imports.</summary>
public sealed class PenumbraWatcherSettings(IDalamudPluginInterface pi) : IExternalImportWatcher
{
    private string IoJsonPath => Path.Combine(pi.ConfigDirectory.Parent?.FullName ?? string.Empty, "Penumbra", "config", "io.json");

    public ExternalWatcherState Read() => PenumbraIoConfig.Read(IoJsonPath);
}
