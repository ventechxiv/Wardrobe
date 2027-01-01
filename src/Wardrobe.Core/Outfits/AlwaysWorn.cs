using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Imports;
using Wardrobe.Contracts.Outfits;

namespace Wardrobe.Core.Outfits;

/// <summary>An item every outfit wears in its slot, with the dyes it had when it was chosen. <see cref="Mod"/> is the mod it was chosen for.</summary>
public sealed record AlwaysWornItem(string Mod, GearSlot Slot, uint ItemId, string Name, byte Stain = 0, byte Stain2 = 0);

/// <summary>
/// "Always wear this item": the chosen items (one per slot) go on with every outfit that puts gear on, in place of what the outfit has there.
/// Saved outfits are never changed; the items are put into a copy of the look when it is worn and when it is compared. Remembered.
/// </summary>
public sealed class AlwaysWorn(ISettingsStore settings, IGlamourerBridge? glamourer = null)
{
    public const string SettingsKey = "outfits.alwaysWorn";

    private readonly Lock change = new();
    private readonly SemaphoreSlim saving = new(1, 1);
    private volatile IReadOnlyList<AlwaysWornItem> items = [];

    public IReadOnlyList<AlwaysWornItem> Items => items;

    /// <summary>False until the saved items were read: nothing may be changed before, or they would be lost.</summary>
    public bool Loaded { get; private set; }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (await settings.GetAsync(SettingsKey, ct).ConfigureAwait(false) is { Length: > 0 } json)
            items = JsonSerializer.Deserialize<List<AlwaysWornItem>>(json) ?? [];
        Loaded = true;
    }

    public bool Has(ModId mod, WearItem item) => items.Any(i => i.Mod == mod.Directory && i.Slot == item.Slot && i.ItemId == item.ItemId);

    /// <summary>Counts at once, in place of another item of that slot. Its dyes are read and everything is saved in the background.</summary>
    public async Task AddAsync(ModId mod, WearItem item, CancellationToken ct = default)
    {
        var added = new AlwaysWornItem(mod.Directory, item.Slot, item.ItemId, item.Name);
        Replace(item.Slot, added);
        if (glamourer is { IsAvailable: true })
        {
            var (_, worn) = await glamourer.GetWornAsync(ct).ConfigureAwait(false);
            if (worn.FirstOrDefault(w => w.Slot == item.Slot && w.ItemId == item.ItemId) is { } now)
                lock (change)
                    items = items.Select(i => ReferenceEquals(i, added) ? i with { Stain = now.Stains.ElementAtOrDefault(0), Stain2 = now.Stains.ElementAtOrDefault(1) } : i).ToList();
        }

        await SaveAsync(ct).ConfigureAwait(false);
    }

    public Task RemoveAsync(GearSlot slot, CancellationToken ct = default)
    {
        Replace(slot, null);
        return SaveAsync(ct);
    }

    private void Replace(GearSlot slot, AlwaysWornItem? with)
    {
        if (!Loaded)
            throw new InvalidOperationException("The items you always wear could not be read yet, so nothing was changed.");
        lock (change)
            items = items.Where(i => i.Slot != slot).Concat(with is null ? [] : [with]).OrderBy(i => i.Slot).ToList();
    }

    /// <summary>One at a time and always the newest list, so a slow save can't bring an old one back.</summary>
    private async Task SaveAsync(CancellationToken ct)
    {
        await saving.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await settings.SetAsync(SettingsKey, JsonSerializer.Serialize(items), ct).ConfigureAwait(false);
        }
        finally
        {
            saving.Release();
        }
    }

    /// <summary>The outfit as it is worn: its saved look with the chosen items in it. The same outfit when nothing changes.</summary>
    public Outfit Into(Outfit outfit)
        => outfit.Snapshot is { HasGlamourer: true, GlamourerState: { } look } snapshot && Into(look, snapshot.Parts) is var worn && worn != look
            ? outfit with { Snapshot = snapshot with { GlamourerState = worn } }
            : outfit;

    /// <summary>
    /// The state JSON with the chosen items in their slots. A look that puts no gear on stays as it is, and so does a slot that has the item already
    /// (with the outfit's own dyes). Advanced dyes and the crest of the item that was there go with it. An unreadable look is returned as it is.
    /// </summary>
    public string Into(string look, LookParts parts)
    {
        var now = items;
        if (now.Count == 0 || (parts & LookParts.Equipment) == 0)
            return look;
        try
        {
            if (JsonNode.Parse(look) is not JsonObject root)
                return look;
            if (root["Equipment"] is not JsonObject gear)
                root["Equipment"] = gear = new JsonObject();
            var changed = false;
            foreach (var item in now)
            {
                var key = GlamourerFormat.Key(item.Slot);
                if (gear[key] is JsonObject there && Number(there["ItemId"]) == item.ItemId && there["Apply"]?.GetValueKind() == JsonValueKind.True)
                    continue;
                gear[key] = new JsonObject
                {
                    ["ItemId"] = item.ItemId, ["Stain"] = item.Stain, ["Stain2"] = item.Stain2, ["Apply"] = true, ["ApplyStain"] = true,
                };
                if (root["Materials"] is JsonObject dyes)
                    foreach (var row in dyes.Select(d => d.Key).Where(k => WornLook.DyeSlot(k) == item.Slot).ToList())
                        dyes.Remove(row);
                changed = true;
            }

            return changed ? root.ToJsonString() : look;
        }
        catch (JsonException)
        {
            return look; // wearing it reports what is wrong
        }
    }

    /// <summary>
    /// A look that only sets the advanced dyes of <paramref name="put"/> right after a Glamourer design: Glamourer keeps those the design meant for its
    /// own item for whatever the slot loads next, and drops the chosen item's own. What the design brought comes off; what the chosen item had
    /// <paramref name="before"/> the design goes back on. Null when there are neither.
    /// </summary>
    public static string? OwnDyes(string? before, string now, IReadOnlyList<AlwaysWornItem> put)
    {
        try
        {
            var earlier = before is null ? null : WornLook.Parse(before);
            var shown = WornLook.Parse(now).AdvancedDyes;
            var rows = new List<KeyValuePair<string, string>>();
            foreach (var item in put)
            {
                var own = earlier is not null && earlier.Gear.TryGetValue(item.Slot, out var had) && had.ItemId == item.ItemId
                    ? earlier.At(item.Slot).AdvancedDyes : ImmutableDictionary<string, string>.Empty;
                rows.AddRange(own); // also those still listed: Glamourer may drop them only when the item has loaded
                foreach (var (key, row) in shown.Where(r => WornLook.DyeSlot(r.Key) == item.Slot && !own.ContainsKey(r.Key)))
                {
                    if (JsonNode.Parse(row) is not JsonObject values)
                        continue;
                    values["Enabled"] = true;
                    values["Revert"] = true;
                    rows.Add(new(key, values.ToJsonString()));
                }
            }

            return rows.Count == 0 ? null : LookFilter.AdvancedDyesOnly(now, rows);
        }
        catch (Exception e) when (e is JsonException or FormatException)
        {
            return null;
        }
    }

    private static ulong? Number(JsonNode? node)
        => node is not null && ulong.TryParse(node.ToJsonString(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
}
