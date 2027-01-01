using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Equipment;
using Wardrobe.Contracts.GameData;
using Wardrobe.Core.Equipment;
using Wardrobe.Core.Library;
using Wardrobe.Core.Profiles;

namespace Wardrobe.UI;

/// <summary>
/// Equipment availability browser: every gear item, which mods change its model, items sharing the model, reservations,
/// and a status (available, has mods, in use, conflict, reserved). Read-only except reservations and mod toggles.
/// </summary>
public sealed class EquipmentTab
{
    private static readonly Vector4 Good = new(0.45f, 0.85f, 0.45f, 1f);
    private static readonly Vector4 Warn = new(1f, 0.75f, 0.3f, 1f);
    private static readonly Vector4 Bad = new(1f, 0.45f, 0.4f, 1f);
    private static readonly Vector4 Dim = new(0.6f, 0.6f, 0.6f, 1f);
    private static readonly Vector4 Blue = new(0.55f, 0.75f, 1f, 1f);

    private static readonly (string Label, string[] Codes)[] Slots =
    [
        ("All slots", []), ("Head", ["met"]), ("Body", ["top"]), ("Hands", ["glv"]), ("Legs", ["dwn"]), ("Feet", ["sho"]),
        ("Ears", ["ear"]), ("Neck", ["nek"]), ("Wrists", ["wrs"]), ("Rings", ["rir", "ril"]),
    ];

    private static readonly string[] StatusLabels = ["Any status", "Available (no mods)", "Has mods (none on)", "In use (one mod on)", "Conflict (several on)", "Reserved"];

    private readonly EquipmentService service;
    private readonly ModLibraryService library;
    private readonly ModThumbnails thumbnails;
    private readonly SmartPriorityUi priority;
    private readonly ProfileService profiles;

    private Task<EquipmentAvailability?>? building;
    private EquipmentAvailability? data;
    private volatile bool stale = true;
    private bool loaded;
    private int slot;
    private int status;
    private string search = string.Empty;
    private bool onlyWithMods;
    private (int Slot, int Status, string Search, bool Only, EquipmentAvailability? Data) cacheKey;
    private IReadOnlyList<EquipmentEntry> visible = [];
    private uint? selected;
    private int reserveScope;
    private string reserveNote = string.Empty;
    private string? message;

    public event Action<ModId>? ShowMod;

    private readonly PenumbraLinks penumbra;
    private readonly PanelLayout panels;

    public EquipmentTab(EquipmentService service, CategoryIndex categories, ModLibraryService library, ModThumbnails thumbnails, SmartPriorityUi priority,
        ProfileService profiles, PanelLayout panels, PenumbraLinks penumbra)
    {
        this.penumbra = penumbra;
        this.panels = panels;
        this.service = service;
        this.library = library;
        this.thumbnails = thumbnails;
        this.priority = priority;
        this.profiles = profiles;
        categories.Updated += () => stale = true;
        library.Updated += _ => stale = true;
        service.Changed += () => stale = true;
        profiles.Changed += () => stale = true;
    }

    public void Draw()
    {
        if (!loaded)
        {
            loaded = true;
            _ = service.ReloadAsync();
        }

        if (building is { IsCompleted: true } b)
        {
            building = null;
            if (b.IsCompletedSuccessfully)
                data = b.Result;
        }

        if (stale && building is null)
        {
            stale = false;
            building = Task.Run(service.Build);
        }

        if (data is null)
        {
            ImGui.TextColored(Dim, building is null ? "Game data is not loaded yet." : "Building the equipment list…");
            if (building is null)
                stale = true;
            return;
        }

        DrawFilters();
        var avail = ImGui.GetContentRegionAvail();
        panels.Left("gear", 400f, avail.Y, DrawList);
        if (ImGui.BeginChild("##equipdetail", new Vector2(0, avail.Y), true))
        {
            if (selected is { } id && data.Entries.FirstOrDefault(e => e.ItemId == id) is { } entry)
                DrawDetail(entry);
            else
                ImGui.TextWrapped("Pick an item. Items that share a model share its files: a mod for one shows on all of them. "
                                  + "Use the filters to find free items in a slot (no mod and no reservation).");
        }

        ImGui.EndChild();
    }

    private void DrawFilters()
    {
        ImGui.SetNextItemWidth(130);
        ImGui.Combo("##eqslot", ref slot, Slots.Select(s => s.Label).ToArray(), Slots.Length);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(190);
        ImGui.Combo("##eqstatus", ref status, StatusLabels, StatusLabels.Length);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(220);
        ImGui.InputTextWithHint("##eqsearch", "Name, item id or model (e0797)", ref search, 100);
        ImGui.SameLine();
        ImGui.Checkbox("Only items with mods", ref onlyWithMods);
        if (message is not null)
            ImGui.TextColored(Dim, message);

        var key = (slot, status, search, onlyWithMods, data);
        if (key == cacheKey)
            return;
        cacheKey = key;
        var codes = Slots[slot].Codes;
        IEnumerable<EquipmentEntry> q = data!.Entries;
        if (codes.Length > 0)
            q = q.Where(e => e.Models.Any(m => codes.Contains(m.Slot)));
        if (status > 0)
            q = q.Where(e => e.Status == (Availability)(status - 1));
        if (onlyWithMods)
            q = q.Where(e => e.Mods.Count > 0);
        if (search.Length > 0)
            q = q.Where(e => e.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                             || e.ItemId.ToString(CultureInfo.InvariantCulture) == search
                             || e.Models.Any(m => m.ToString().Contains(search, StringComparison.OrdinalIgnoreCase)));
        visible = q.ToList();
    }

    private void DrawList(Vector2 size)
    {
        if (!ImGui.BeginChild("##equiplist", size, true))
        {
            ImGui.EndChild();
            return;
        }

        ImGui.TextColored(Dim, $"{visible.Count} item(s)");
        const float icon = 28f;
        var rowH = Math.Max(icon, ImGui.GetTextLineHeightWithSpacing()) + ImGui.GetStyle().ItemSpacing.Y;
        var first = Math.Max(0, (int)(ImGui.GetScrollY() / rowH) - 1);
        var last = Math.Min(visible.Count, first + (int)(ImGui.GetWindowHeight() / rowH) + 3);
        var origin = ImGui.GetCursorPos();
        for (var i = first; i < last; i++)
        {
            var e = visible[i];
            ImGui.SetCursorPos(origin + new Vector2(0, i * rowH));
            ImGui.PushID((int)e.ItemId);
            var start = ImGui.GetCursorPos();
            if (ImGui.Selectable("##row", selected == e.ItemId, ImGuiSelectableFlags.None, new Vector2(0, icon)))
                selected = e.ItemId;
            ImGui.SetCursorPos(start);
            if (thumbnails.GameIcon(thumbnails.IconForItem(GameEntityKind.Item, e.ItemId)) is { } tex)
                ImGui.Image(tex.Handle, new Vector2(icon));
            else
                ImGui.Dummy(new Vector2(icon));
            ImGui.SameLine();
            ImGui.SetCursorPosY(start.Y + (icon - ImGui.GetTextLineHeight()) / 2);
            ImGui.TextUnformatted(e.Name);
            ImGui.SameLine();
            var (label, colour) = Describe(e);
            ImGui.TextColored(colour, label);
            ImGui.PopID();
        }

        ImGui.SetCursorPos(origin + new Vector2(0, visible.Count * rowH));
        ImGui.Dummy(new Vector2(1, 1));
        ImGui.EndChild();
    }

    private static (string, Vector4) Describe(EquipmentEntry e) => e.Status switch
    {
        Availability.Available => ("available", Good),
        Availability.Associated => ($"{e.Mods.Count} mod(s), none on", Dim),
        Availability.InUse => ($"in use · {e.Mods.Count} mod(s)", Blue),
        Availability.Conflict => ($"{e.EnabledMods} mods on: conflict", Warn),
        Availability.Reserved => ("reserved", Bad),
        _ => (e.Status.ToString(), Dim),
    };

    private void DrawDetail(EquipmentEntry e)
    {
        if (thumbnails.GameIcon(thumbnails.IconForItem(GameEntityKind.Item, e.ItemId)) is { } tex)
        {
            ImGui.Image(tex.Handle, new Vector2(48));
            ImGui.SameLine();
        }

        ImGui.BeginGroup();
        ImGui.TextUnformatted(e.Name);
        ImGui.TextColored(Dim, $"Item {e.ItemId} · model {string.Join(", ", e.Models)} · variant {e.Variant}");
        var (label, colour) = Describe(e);
        ImGui.TextColored(colour, label);
        if (e.EnabledMods > 0)
        {
            var rows = library.Snapshot.Mods.ToDictionary(m => m.Id);
            var (state, winner) = AffectedEntities.Ownership(e.Mods.Select(m => rows.GetValueOrDefault(m.Mod)).ToList());
            if (state == OwnershipState.Single)
                ImGui.TextColored(Good, $"Shows: {winner!.Name}");
            else if (state == OwnershipState.WinnerByPriority)
                ImGui.TextColored(Warn, $"Where they change the same files, {winner!.Name} wins (priority {winner.Priority}).");
            else if (state == OwnershipState.Tie)
                ImGui.TextColored(Warn, "Several on with the same priority: Penumbra decides which files win.");
        }

        ImGui.EndGroup();

        ImGui.Separator();
        var sharing = e.Models.SelectMany(m => data!.ItemsOn(m)).Where(i => i.ItemId != e.ItemId).DistinctBy(i => i.ItemId).ToList();
        if (sharing.Count > 0)
        {
            ImGui.TextColored(Warn, $"Shares its model with {sharing.Count} other item(s): a mod for this model changes those too.");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(string.Join("\n", sharing.Take(30).Select(i => $"{i.Name} (variant {i.Variant})")) + (sharing.Count > 30 ? $"\n… +{sharing.Count - 30}" : ""));
        }
        else
            ImGui.TextColored(Dim, "No other item uses this model.");

        foreach (var model in e.Models)
        {
            var free = data!.FreeIn(model.Slot).Count();
            if (ImGui.SmallButton($"Show the {free} free items in this slot##{model}"))
            {
                slot = Array.FindIndex(Slots, s => s.Codes.Contains(model.Slot));
                status = 1;
                search = string.Empty;
                onlyWithMods = false;
            }
        }

        ImGui.Separator();
        ImGui.TextUnformatted(e.Mods.Count == 0 ? "No installed mod changes this model." : $"Mods that change this model ({e.Mods.Count}):");
        foreach (var m in e.Mods)
        {
            ImGui.PushID(m.Mod.Directory);
            var on = m.Enabled;
            if (ImGui.Checkbox("##on", ref on))
                priority.Toggle(m.Mod, on, err => message = err);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(on ? "Turn off" : "Turn on with Smart Priority");
            ImGui.SameLine();
            thumbnails.Draw(m.Mod, 28f, string.Empty);
            ImGui.SameLine();
            ImGui.TextUnformatted(m.Name);
            ImGui.SameLine();
            ImGui.TextColored(Dim, $"priority {m.Priority}");
            ImGui.SameLine();
            if (ImGui.SmallButton("Show in Mods"))
                ShowMod?.Invoke(m.Mod);
            ImGui.SameLine();
            penumbra.Button(m.Mod, m.Name, small: true, id: $"equip_{m.Mod.Directory}");
            ImGui.PopID();
        }

        if (e.Mods.Count > 0)
            ImGui.TextColored(Dim, "A mod is listed when it changes this model's files; one that only recolours another variant is listed too.");

        ImGui.Separator();
        DrawReservations(e);
    }

    private void Watch(Task change)
        => change.ContinueWith(t => message = $"The reservation could not be saved: {t.Exception?.GetBaseException().Message}",
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    private void DrawReservations(EquipmentEntry e)
    {
        var all = service.Reservations.Where(r => e.Models.Contains(r.Model)).ToList();
        ImGui.TextUnformatted(all.Count == 0 ? "Not reserved." : "Reservations:");
        foreach (var r in all)
        {
            ImGui.PushID((int)r.Id);
            ImGui.TextColored(Bad, $"{r.Model} for {service.ScopeLabel(r)}{(r.ItemName is { } n ? $" (picked on {n})" : "")}{(r.Note is { Length: > 0 } note ? $": {note}" : "")}");
            ImGui.SameLine();
            if (ImGui.SmallButton("Remove"))
                Watch(service.UnreserveAsync(r.Id));
            ImGui.PopID();
        }

        var active = profiles.Active;
        var collection = library.Snapshot.Collection;
        var scopes = new List<(string Label, ReservationScope Scope, string? Ref)> { ("Everyone", ReservationScope.Global, null) };
        if (active is not null)
            scopes.Add(($"Profile {active.Name}", ReservationScope.Profile, active.Id.ToString(CultureInfo.InvariantCulture)));
        if (collection is not null)
            scopes.Add(($"Collection {collection.Name}", ReservationScope.Collection, collection.Id.Value.ToString("D")));
        reserveScope = Math.Clamp(reserveScope, 0, scopes.Count - 1);

        ImGui.SetNextItemWidth(180);
        ImGui.Combo("##resscope", ref reserveScope, scopes.Select(s => s.Label).ToArray(), scopes.Count);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(200);
        ImGui.InputTextWithHint("##resnote", "Note (what it is kept for)", ref reserveNote, 200);
        ImGui.SameLine();
        if (ImGui.Button("Reserve model"))
        {
            var (_, scope, scopeRef) = scopes[reserveScope];
            foreach (var model in e.Models)
                Watch(service.ReserveAsync(new EquipmentReservation(0, model, e.ItemId, e.Name, scope, scopeRef,
                    reserveNote.Trim().Length > 0 ? reserveNote.Trim() : null, DateTimeOffset.Now)));
            reserveNote = string.Empty;
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Marks this model as taken, so Wardrobe will not suggest it as a free item. It changes nothing in the game.");
    }
}
