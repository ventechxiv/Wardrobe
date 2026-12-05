using Dalamud.Plugin;
using Wardrobe.Contracts.Automation;
using Wardrobe.Core.Automation;

namespace Wardrobe.Integrations.Glamourer;

/// <summary>
/// Reads Glamourer's automation sets from its own config file (<c>pluginConfigs/Glamourer/automation.json</c>), read only and with
/// shared access, because Glamourer.Api 2.8.2 has no IPC for them. Used only to warn about overlapping rules; never written.
/// The file is read again only when it changed.
/// </summary>
public sealed class GlamourerAutomationFile(IDalamudPluginInterface pi) : IGlamourerAutomationSource
{
    private (DateTime Stamp, IReadOnlyList<GlamourerAutomationSet> Sets)? cache;

    public IReadOnlyList<GlamourerAutomationSet> Read()
    {
        var parent = pi.ConfigDirectory.Parent;
        if (parent is null)
            return [];
        var file = new FileInfo(Path.Combine(parent.FullName, "Glamourer", "automation.json"));
        if (!file.Exists)
            return [];
        if (cache is { } c && c.Stamp == file.LastWriteTimeUtc)
            return c.Sets;
        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var sets = Jobs.ParseGlamourerAutomation(reader.ReadToEnd());
        cache = (file.LastWriteTimeUtc, sets);
        return sets;
    }
}
