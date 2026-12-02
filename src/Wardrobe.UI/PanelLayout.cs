using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Utility;
using Wardrobe.Contracts.Imports;

namespace Wardrobe.UI;

/// <summary>
/// The left-hand list of a tab (Outfits, Items, Gear, Conflicts) as a resizable, collapsible panel: drag the bar to resize,
/// double-click it or use the arrow to hide/show. Widths are kept per tab in Wardrobe's settings table (key <c>ui.panels</c>),
/// in unscaled pixels so they follow Dalamud's UI scale.
/// </summary>
public sealed class PanelLayout(ISettingsStore settings)
{
    public const string SettingsKey = "ui.panels";

    private sealed record State(float Width, bool Collapsed);

    private Dictionary<string, State> states = new(StringComparer.Ordinal);
    private Task? loading;
    private volatile bool loaded;
    private volatile Dictionary<string, State>? stored; // handed over by the background load, merged on the UI thread
    private string? dragging;

    /// <summary>
    /// Draws the panel through <paramref name="draw"/> (given its size) or, when hidden, a small "show" button; then the resize
    /// bar, and leaves the cursor on the same line for the tab's right side.
    /// </summary>
    public void Left(string id, float defaultWidth, float height, Action<Vector2> draw)
    {
        loading ??= LoadAsync();
        if (stored is { } s)
        {
            stored = null;
            foreach (var (k, v) in s)
                states.TryAdd(k, v); // changes made while loading win
        }

        var scale = ImGuiHelpers.GlobalScale;
        var state = states.GetValueOrDefault(id) ?? new State(defaultWidth, false);
        var avail = ImGui.GetContentRegionAvail().X;

        if (state.Collapsed)
        {
            ImGui.PushID($"panel_{id}");
            if (ImGuiComponents.IconButton(1, FontAwesomeIcon.ChevronRight))
                Save(id, state with { Collapsed = false });
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Show the list");
            ImGui.PopID();
            ImGui.SameLine();
            return;
        }

        var width = Math.Clamp(state.Width * scale, 120f * scale, Math.Max(120f * scale, avail * 0.8f));
        draw(new Vector2(width, height));
        ImGui.SameLine(0, 0);

        ImGui.InvisibleButton($"##split_{id}", new Vector2(8f * scale, height));
        var hovered = ImGui.IsItemHovered();
        var active = ImGui.IsItemActive();
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var x = (min.X + max.X) / 2;
        ImGui.GetWindowDrawList().AddLine(new Vector2(x, min.Y + 4 * scale), new Vector2(x, max.Y - 4 * scale),
            ImGui.GetColorU32(hovered || active ? ImGuiCol.SeparatorHovered : ImGuiCol.Separator), (hovered || active ? 2f : 1f) * scale);
        if (hovered || active)
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);
        if (hovered && !active)
            ImGui.SetTooltip("Drag to resize · double-click to hide");

        if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
        {
            dragging = null;
            Save(id, state with { Collapsed = true });
        }
        else if (active)
        {
            dragging = id;
            var next = Math.Clamp(width + ImGui.GetIO().MouseDelta.X, 120f * scale, Math.Max(120f * scale, avail * 0.8f)) / scale;
            states[id] = state with { Width = next }; // saved when the drag ends
        }
        else if (dragging == id)
        {
            dragging = null;
            Save(id, states[id]);
        }

        ImGui.SameLine(0, 0);
    }

    private void Save(string id, State state)
    {
        states[id] = state;
        if (!loaded)
            return; // stored widths still loading; saving now would overwrite them
        var text = JsonSerializer.Serialize(states);
        _ = Task.Run(async () =>
        {
            try { await settings.SetAsync(SettingsKey, text).ConfigureAwait(false); }
            catch (Exception)
            {
                // A failed save only means the width is not remembered.
            }
        });
    }

    private async Task LoadAsync()
    {
        try
        {
            if (await settings.GetAsync(SettingsKey).ConfigureAwait(false) is { Length: > 0 } text
                && JsonSerializer.Deserialize<Dictionary<string, State>>(text) is { } read)
                stored = read.Where(kv => kv.Value is not null && float.IsFinite(kv.Value.Width)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        }
        catch (Exception)
        {
            // Defaults when the stored text is unreadable or the database is not available.
        }
        finally
        {
            loaded = true;
        }
    }
}
