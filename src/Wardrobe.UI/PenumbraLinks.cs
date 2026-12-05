using System.Numerics;
using Dalamud.Bindings.ImGui;
using Wardrobe.Contracts.Engine;
using Wardrobe.Core.Library;

namespace Wardrobe.UI;

/// <summary>
/// The "Open in Penumbra" button and menu entry, shared by every view that shows a mod (one navigation service behind them all).
/// Greyed out with the reason when the engine has no window to open.
/// </summary>
public sealed class PenumbraLinks(ModNavigationService navigation)
{
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);
    private static readonly Vector4 Warn = new(1f, 0.75f, 0.3f, 1f);

    public ModNavigationService Navigation => navigation;

    private string Label => $"Open in {navigation.EngineName}";

    /// <summary>A normal (or small) button. Returns true when clicked.</summary>
    public bool Button(ModId mod, string? name, bool small = false, string? id = null)
    {
        var available = navigation.IsAvailable;
        if (!available)
            ImGui.BeginDisabled();
        var label = $"{Label}##pen_{id ?? mod.Directory}";
        var clicked = small ? ImGui.SmallButton(label) : ImGui.Button(label);
        if (!available)
            ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(navigation.Describe(mod, name));
        if (clicked && available)
            _ = navigation.OpenAsync(mod, name);
        return clicked && available;
    }

    /// <summary>An entry for a right-click menu.</summary>
    public void MenuItem(ModId mod, string? name)
    {
        if (ImGui.MenuItem(Label, string.Empty, false, navigation.IsAvailable))
            _ = navigation.OpenAsync(mod, name);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(navigation.Describe(mod, name));
    }

    /// <summary>The last result when it failed (e.g. the mod was not found), in a line of its own.</summary>
    public void DrawLastProblem()
    {
        if (navigation.LastFailed && navigation.LastMessage is { } m)
            ImGui.TextColored(Warn, m);
    }

    public static void Hint(string text) => ImGui.TextColored(Dim, text);
}
