using System.Threading;
using Dalamud.Plugin;

namespace Wardrobe.Plugin;

/// <summary>Counts how often another plugin stopped (switched off, updated or reloaded), which loses what it kept in memory only.</summary>
internal sealed class PluginStops : IDisposable
{
    private readonly IDalamudPluginInterface pi;
    private readonly string internalName;
    private int count;

    public PluginStops(IDalamudPluginInterface pi, string internalName)
    {
        this.pi = pi;
        this.internalName = internalName;
        pi.ActivePluginsChanged += OnChanged;
    }

    public int Count => Volatile.Read(ref count);

    // An update or reload also reports the stop on its own, before the plugin runs again.
    private void OnChanged(IActivePluginsChangedEventArgs args)
    {
        if (args.Kind == PluginListInvalidationKind.Unloaded && args.AffectedInternalNames.Contains(internalName))
            Interlocked.Increment(ref count);
    }

    public void Dispose() => pi.ActivePluginsChanged -= OnChanged;
}
