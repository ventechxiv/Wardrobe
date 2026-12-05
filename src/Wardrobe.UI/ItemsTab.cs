using System.Numerics;
using Dalamud.Bindings.ImGui;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.GameData;
using Wardrobe.Core.Library;

namespace Wardrobe.UI;

/// <summary>
/// Items: start from something in the game and see the mods that change it. "Gear" is the full equipment browser (every gear
/// item, with or without mods: status, items sharing a model, reservations); the other kinds list what mods change (weapons,
/// mounts, minions, fashion accessories, emotes) with every mod for it and which one shows. Merges the former Items and
/// Equipment tabs.
/// </summary>
public sealed class ItemsTab(CategoryIndex categories, ModLibraryService library, ModThumbnails thumbnails, SmartPriorityUi priority, EquipmentTab equipment,
    PanelLayout panels, PenumbraLinks penumbra)
{
    private static readonly Vector4 Good = new(0.45f, 0.85f, 0.45f, 1f);
    private static readonly Vector4 Warn = new(1f, 0.75f, 0.3f, 1f);
    private static readonly Vector4 Bad = new(1f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);

    private const int GearIndex = 0;
    private const int WeaponsIndex = 2;

    private static readonly (GameEntityKind? Kind, string Label)[] Kinds =
    [
        (GameEntityKind.Item, "Gear (all items)"), (null, "Everything mods change"), (GameEntityKind.Item, "Weapons & tools"),
        (GameEntityKind.Mount, "Mounts"), (GameEntityKind.Minion, "Minions"), (GameEntityKind.FashionAccessory, "Fashion accessories"),
        (GameEntityKind.Emote, "Emotes"),
    ];

    private string search = string.Empty;
    private int kindIndex;
    private bool onlyConflicts;
    private GameEntityKey? selected;
    private string? actionError;

    /// <summary>Raised when the user asks to see a mod in the All Mods tab.</summary>
    public event Action<ModId>? ShowMod;

    public void Draw()
    {
        ImGui.SetNextItemWidth(170 * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        if (ImGui.BeginCombo("##kind", Kinds[kindIndex].Label))
        {
            for (var i = 0; i < Kinds.Length; i++)
                if (ImGui.Selectable(Kinds[i].Label, i == kindIndex))
                    kindIndex = i;
            ImGui.EndCombo();
        }

        ImGui.SameLine();
        if (kindIndex == GearIndex)
        {
            equipment.Draw();
            return;
        }

        var entities = categories.Entities;
        if (entities.Count == 0)
        {
            ImGui.NewLine();
            ImGui.TextColored(Dim, "No mod changes a known game item yet (game data or the library scan may still be loading).");
            return;
        }

        var rows = library.Snapshot.Mods.ToDictionary(m => m.Id);
        var kind = Kinds[kindIndex].Kind;

        ImGui.SetNextItemWidth(240 * Dalamud.Interface.Utility.ImGuiHelpers.GlobalScale);
        ImGui.InputTextWithHint("##itemsearch", "Search", ref search, 128);
        ImGui.SameLine();
        ImGui.Checkbox("Changed by several enabled mods", ref onlyConflicts);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Only items where more than one enabled mod competes.");
        if (actionError is { } err)
            ImGui.TextColored(Bad, err);

        var visible = entities
            .Where(e => kind is null || e.Key.Kind == kind)
            .Where(e => kindIndex != WeaponsIndex || e.Via.Any(v => v.StartsWith('w')))
            .Where(e => search.Length == 0 || e.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
            .Where(e => !onlyConflicts || e.Mods.Count(m => rows.TryGetValue(m, out var r) && r.Enabled) > 1)
            .ToList();

        var avail = ImGui.GetContentRegionAvail();
        panels.Left("items", 360f, avail.Y, size => DrawList(visible, rows, size));
        if (ImGui.BeginChild("##itemdetail", new Vector2(0, avail.Y), true))
        {
            if (selected is { } key && entities.FirstOrDefault(e => e.Key == key) is { } entity)
                DrawDetail(entity, rows);
            else
                ImGui.TextColored(Dim, "Pick something on the left to see every mod that changes it.");
        }

        ImGui.EndChild();
    }

    private void DrawList(IReadOnlyList<AffectedEntity> visible, IReadOnlyDictionary<ModId, ModRow> rows, Vector2 size)
    {
        if (!ImGui.BeginChild("##itemlist", size, true))
        {
            ImGui.EndChild();
            return;
        }

        ImGui.TextColored(Dim, $"{visible.Count} shown");
        const float icon = 28f;
        var rowH = Math.Max(icon, ImGui.GetTextLineHeightWithSpacing()) + ImGui.GetStyle().ItemSpacing.Y;
        var first = Math.Max(0, (int)(ImGui.GetScrollY() / rowH) - 1);
        var last = Math.Min(visible.Count, first + (int)(ImGui.GetWindowHeight() / rowH) + 3);
        var origin = ImGui.GetCursorPos();

        for (var i = first; i < last; i++)
        {
            var e = visible[i];
            ImGui.SetCursorPos(origin + new Vector2(0, i * rowH));
            ImGui.PushID($"{(int)e.Key.Kind}_{e.Key.Id}");
            var start = ImGui.GetCursorPos();
            if (ImGui.Selectable("##row", selected == e.Key, ImGuiSelectableFlags.None, new Vector2(0, icon)))
                selected = e.Key;
            ImGui.SetCursorPos(start);
            if (thumbnails.GameIcon(thumbnails.IconForItem(e.Key.Kind, e.Key.Id)) is { } tex)
                ImGui.Image(tex.Handle, new Vector2(icon));
            else
                ImGui.Dummy(new Vector2(icon));
            ImGui.SameLine();
            var enabled = e.Mods.Count(m => rows.TryGetValue(m, out var r) && r.Enabled);
            ImGui.SetCursorPosY(start.Y + (icon - ImGui.GetTextLineHeight()) / 2);
            ImGui.TextUnformatted(e.Name);
            ImGui.SameLine();
            ImGui.TextColored(enabled > 1 ? Warn : Dim, $"{e.Mods.Count} mod{(e.Mods.Count == 1 ? "" : "s")}{(enabled > 0 ? $", {enabled} on" : "")}");
            ImGui.PopID();
        }

        ImGui.SetCursorPos(origin + new Vector2(0, visible.Count * rowH));
        ImGui.Dummy(new Vector2(1, 1));
        ImGui.EndChild();
    }

    private void DrawDetail(AffectedEntity e, IReadOnlyDictionary<ModId, ModRow> rows)
    {
        if (thumbnails.GameIcon(thumbnails.IconForItem(e.Key.Kind, e.Key.Id)) is { } tex)
        {
            ImGui.Image(tex.Handle, new Vector2(64));
            ImGui.SameLine();
        }

        ImGui.BeginGroup();
        ImGui.TextUnformatted(e.Name);
        ImGui.TextColored(Dim, $"{KindLabel(e.Key.Kind)} · {string.Join(", ", e.Via.Take(4))}");
        var mods = e.Mods.Select(m => rows.GetValueOrDefault(m)).ToList();
        var (state, winner) = AffectedEntities.Ownership(mods);
        switch (state)
        {
            case OwnershipState.Vanilla:
                ImGui.TextColored(Dim, "No mod for it is enabled: it looks like the original.");
                break;
            case OwnershipState.Single:
                ImGui.TextColored(Good, $"Shows: {winner!.Name}");
                break;
            case OwnershipState.WinnerByPriority:
                ImGui.TextColored(Warn, $"Several enabled; where they change the same files, {winner!.Name} wins (priority {winner.Priority}).");
                break;
            case OwnershipState.Tie:
                ImGui.TextColored(Warn, "Several enabled with the same priority: Penumbra decides which files win.");
                break;
        }

        ImGui.EndGroup();
        ImGui.TextColored(Dim, "Per item, not per file: mods that change different parts (e.g. one the model, one a texture) can both show.");
        ImGui.Separator();

        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.ScrollY;
        if (!ImGui.BeginTable("##itemmods", 5, flags, new Vector2(0, ImGui.GetContentRegionAvail().Y)))
            return;
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 56);
        ImGui.TableSetupColumn("On", ImGuiTableColumnFlags.WidthFixed, 32);
        ImGui.TableSetupColumn("Mod", ImGuiTableColumnFlags.WidthStretch, 1);
        ImGui.TableSetupColumn("Priority", ImGuiTableColumnFlags.WidthFixed, 60);
        ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 110);
        ImGui.TableHeadersRow();

        foreach (var row in mods.OfType<ModRow>().OrderByDescending(m => m.Enabled).ThenByDescending(m => m.Priority).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
        {
            ImGui.PushID(row.Id.Directory);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            thumbnails.Draw(row.Id, 48f, string.Empty);

            ImGui.TableNextColumn();
            var on = row.Enabled;
            if (ImGui.Checkbox("##on", ref on))
                Toggle(row.Id, on);

            ImGui.TableNextColumn();
            ImGui.TextWrapped(row.Name);
            if (winner?.Id == row.Id && state != OwnershipState.Single)
                ImGui.TextColored(Good, "wins by priority");

            ImGui.TableNextColumn();
            ImGui.TextUnformatted(row.HasSettings ? row.Priority.ToString() : "-");

            ImGui.TableNextColumn();
            if (ImGui.SmallButton("Show in All Mods"))
                ShowMod?.Invoke(row.Id);
            ImGui.SameLine();
            penumbra.Button(row.Id, row.Name, small: true, id: $"item_{row.Id.Directory}");
            ImGui.PopID();
        }

        ImGui.EndTable();
    }

    private void Toggle(ModId mod, bool enabled)
    {
        actionError = null;
        priority.Toggle(mod, enabled, error => actionError = error);
    }

    private static string KindLabel(GameEntityKind k) => k switch
    {
        GameEntityKind.Item => "Item",
        GameEntityKind.Mount => "Mount",
        GameEntityKind.Minion => "Minion",
        GameEntityKind.FashionAccessory => "Fashion accessory",
        GameEntityKind.Emote => "Emote",
        _ => k.ToString(),
    };
}
