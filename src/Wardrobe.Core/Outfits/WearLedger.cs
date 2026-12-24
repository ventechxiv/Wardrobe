using System.Collections.Immutable;
using System.Text.Json;
using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;

namespace Wardrobe.Core.Outfits;

/// <summary>
/// The character's look at one moment, read from Glamourer's state JSON: item and dyes per gear slot, plus every other value worth
/// comparing (weapons, glasses, customization) as text. Used to tell whether something else changed the look since.
/// </summary>
public sealed record WornLook(ImmutableDictionary<GearSlot, WornItem> Gear, ImmutableDictionary<string, string> Other)
{
    private static readonly (string Section, string[] Fields)[] Compared =
        [("Equipment", ["ItemId", "Stain", "Stain2"]), ("Bonus", ["BonusId"]), ("Customize", ["Value"])];

    private static readonly HashSet<string> GearKeys = ["Head", "Body", "Hands", "Legs", "Feet", "Ears", "Neck", "Wrists", "RFinger", "LFinger"];

    public static WornLook Parse(string stateJson)
    {
        var other = ImmutableDictionary.CreateBuilder<string, string>();
        using var doc = JsonDocument.Parse(stateJson);
        foreach (var (section, fields) in Compared)
        {
            if (!doc.RootElement.TryGetProperty(section, out var s) || s.ValueKind != JsonValueKind.Object)
                continue;
            foreach (var entry in s.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Object || section == "Equipment" && GearKeys.Contains(entry.Name))
                    continue;
                foreach (var field in fields)
                    if (entry.Value.TryGetProperty(field, out var v))
                        other[$"{section}.{entry.Name}.{field}"] = v.GetRawText();
            }
        }

        return new WornLook(GlamourerFormat.Worn(stateJson).ToImmutableDictionary(w => w.Slot), other.ToImmutable());
    }

    public WornLook With(WornItem item) => this with { Gear = Gear.SetItem(item.Slot, item) };

    public bool Shows(WornItem item) => Gear.TryGetValue(item.Slot, out var now) && Same(now, item);

    /// <summary>True when nothing differs outside <paramref name="ignored"/>.</summary>
    public bool SameExcept(WornLook then, IReadOnlySet<GearSlot> ignored)
        => Other.Count == then.Other.Count && Other.All(kv => then.Other.TryGetValue(kv.Key, out var v) && v == kv.Value)
           && Gear.Keys.Union(then.Gear.Keys).Where(s => !ignored.Contains(s))
               .All(s => Gear.TryGetValue(s, out var a) && then.Gear.TryGetValue(s, out var b) && Same(a, b));

    public static bool Same(WornItem a, WornItem b) => a.Slot == b.Slot && a.ItemId == b.ItemId && a.Stains.SequenceEqual(b.Stains);
}

/// <summary>One item Wardrobe put on: what the slot showed right after, and what to put back when it is taken off.</summary>
public sealed record WornLayer(ModId Mod, WearItem Item, WornItem Shown, WornItem Before);

/// <summary>"Undo wear": the full look from before a mod was worn, and what is needed to tell whether that look is still the right one.</summary>
public sealed record WearUndo(ModId Mod, string Label, string State, WornLook After, ImmutableHashSet<GearSlot> Slots,
    ImmutableDictionary<GearSlot, ImmutableList<WornLayer>> LayersBefore);

public sealed record SlotRestore(WearItem Item, WornItem Target);

public sealed record SlotLeft(WearItem Item, string Reason);

/// <summary>What "Remove all" does: slots to put back, and slots it leaves alone with the reason.</summary>
public sealed record RemovalPlan(IReadOnlyList<SlotRestore> Restore, IReadOnlyList<SlotLeft> Leave);

/// <summary>
/// Remembers which mod's items Wardrobe put on, per slot, in the order they were put on. Immutable and pure: every decision about what
/// may be put back is made here. A slot that no longer shows what Wardrobe put there last belongs to the user (or another plugin) again:
/// its history is dropped, so nothing old can come back later.
/// </summary>
public sealed record WearLedger(ImmutableDictionary<GearSlot, ImmutableList<WornLayer>> Layers, WearUndo? Undo)
{
    public static readonly WearLedger Empty = new(ImmutableDictionary<GearSlot, ImmutableList<WornLayer>>.Empty, null);

    public IReadOnlyList<WearItem> ItemsOf(ModId mod)
        => Layers.OrderBy(kv => kv.Key).SelectMany(kv => kv.Value).Where(l => l.Mod == mod).Select(l => l.Item).ToList();

    /// <summary>
    /// True when wearing more of the same mod should keep the undo look from before its first item: the last thing worn was this mod and
    /// nothing changed since.
    /// </summary>
    public bool KeepsUndo(ModId mod, WornLook now)
        => Undo is { } u && u.Mod == mod && now.SameExcept(u.After, ImmutableHashSet<GearSlot>.Empty);

    /// <summary>
    /// Records items that went on. <paramref name="state"/> is the full look saved before the first change; it is ignored when
    /// <see cref="KeepsUndo"/>.
    /// </summary>
    public WearLedger Wear(ModId mod, string label, string? state, WornLook before, WornLook after, IReadOnlyList<WearItem> on)
    {
        if (on.Count == 0)
            return this;
        var layers = Layers;
        foreach (var item in on)
        {
            var stack = Valid(layers.GetValueOrDefault(item.Slot), before);
            var original = before.Gear[item.Slot];
            if (stack.Count > 0 && stack[^1].Mod == mod)
            {
                original = stack[^1].Before; // this mod already had the slot: the look from before it stays the one to restore
                stack = stack.RemoveAt(stack.Count - 1);
            }
            else
            {
                stack = Drop(stack, mod);
            }

            layers = layers.SetItem(item.Slot, stack.Add(new WornLayer(mod, item, after.Gear[item.Slot], original)));
        }

        var slots = on.Select(i => i.Slot).ToImmutableHashSet();
        var undo = KeepsUndo(mod, before)
            ? Undo! with { Label = label, After = after, Slots = Undo.Slots.Union(slots) }
            : state is null ? null : new WearUndo(mod, label, state, after, slots, Layers);
        return new WearLedger(layers, undo);
    }

    public RemovalPlan PlanRemoval(ModId mod, WornLook now)
    {
        var restore = new List<SlotRestore>();
        var leave = new List<SlotLeft>();
        foreach (var (_, stack) in Layers.OrderBy(kv => kv.Key))
        {
            if (stack.FindLast(l => l.Mod == mod) is not { } mine)
                continue;
            if (!now.Shows(stack[^1].Shown))
                leave.Add(new SlotLeft(mine.Item, "changed since"));
            else if (stack[^1].Mod != mod)
                leave.Add(new SlotLeft(mine.Item, $"{stack[^1].Item.Name} from another mod was put on since"));
            else
                restore.Add(new SlotRestore(mine.Item, mine.Before));
        }

        return new RemovalPlan(restore, leave);
    }

    /// <summary>
    /// The ledger after a removal. Slots in <paramref name="failed"/> keep their entry so the user can try again. The undo look is dropped
    /// whenever anything was settled: it still holds this mod's items or an older look.
    /// </summary>
    public WearLedger Removed(ModId mod, WornLook now, IReadOnlySet<GearSlot> failed)
    {
        var layers = Layers;
        var settled = false;
        foreach (var (slot, stack) in Layers)
        {
            if (failed.Contains(slot) || !stack.Any(l => l.Mod == mod))
                continue;
            settled = true;
            var rest = Drop(Valid(stack, now), mod);
            layers = rest.Count == 0 ? layers.Remove(slot) : layers.SetItem(slot, rest);
        }

        return new WearLedger(layers, settled ? null : Undo);
    }

    /// <summary>
    /// Undo wear puts the whole look back, so it is only right while nothing outside the slots it put items on has changed. Changes in
    /// those slots themselves are what the user wants undone.
    /// </summary>
    public bool CanUndo(WornLook now) => Undo is { } u && now.SameExcept(u.After, u.Slots);

    public WearLedger Undone() => Undo is { } u ? new WearLedger(u.LayersBefore, null) : this;

    private static ImmutableList<WornLayer> Valid(ImmutableList<WornLayer>? stack, WornLook now)
        => stack is { Count: > 0 } && now.Shows(stack[^1].Shown) ? stack : [];

    /// <summary>Takes a mod out of a slot's history. What was worn over it now goes back to what was there before it.</summary>
    private static ImmutableList<WornLayer> Drop(ImmutableList<WornLayer> stack, ModId mod)
    {
        for (var i = stack.Count - 1; i >= 0; i--)
        {
            if (stack[i].Mod != mod)
                continue;
            if (i + 1 < stack.Count)
                stack = stack.SetItem(i + 1, stack[i + 1] with { Before = stack[i].Before });
            stack = stack.RemoveAt(i);
        }

        return stack;
    }
}
