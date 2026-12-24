using Wardrobe.Contracts.Engine;
using Wardrobe.Contracts.Outfits;
using Wardrobe.Contracts.Profiles;

namespace Wardrobe.Core.Outfits;

/// <summary>What a wear button did, as one message. <see cref="Ok"/> is false when something was left out or nothing happened.</summary>
public sealed record WearReport(bool Ok, string Title, string Text);

/// <summary>
/// "Wear this", "Wear all", "Remove all" and "Undo wear": reads the look once, asks <see cref="WearPlanner"/> and <see cref="WearLedger"/>
/// what may happen, and does it through Glamourer for the local player (never locked). Remembered until Wardrobe unloads, another
/// character logs in, or an outfit replaces the look.
/// </summary>
public sealed class WearService
{
    private readonly IGlamourerBridge glamourer;
    private readonly ICurrentCharacterSource? character;
    private readonly SemaphoreSlim gate = new(1, 1);
    private volatile WearLedger ledger = WearLedger.Empty;
    private ulong? owner;

    public WearService(IGlamourerBridge glamourer, ICurrentCharacterSource? character = null, OutfitService? outfits = null)
    {
        this.glamourer = glamourer;
        this.character = character;
        if (outfits is not null)
            outfits.LookReplaced += Forget;
    }

    /// <summary>Label of what "Undo wear" takes back, or null when there is nothing to undo.</summary>
    public string? UndoLabel => ledger.Undo?.Label;

    /// <summary>Items of this mod that Wardrobe put on and has not taken off.</summary>
    public IReadOnlyList<WearItem> ItemsOn(ModId mod) => ledger.ItemsOf(mod);

    /// <summary>Forgets everything worn: the look was replaced as a whole, so nothing remembered fits it any more.</summary>
    public void Forget() => ledger = WearLedger.Empty;

    /// <summary>Puts the items on, one per slot, keeping each slot's dyes. A slot that fails does not stop the others.</summary>
    public Task<WearReport> WearAsync(ModId mod, IReadOnlyList<WearItem> items, CancellationToken ct = default) => Locked(async () =>
    {
        var what = items.Count == 1 ? items[0].Name : $"{items.Count} items";
        if (await ReadyAsync(ct).ConfigureAwait(false) is { } problem)
            return new WearReport(false, "Glamourer not available", $"Could not put on {what}: {problem}");
        var (before, readError) = await ReadAsync(ct).ConfigureAwait(false);
        if (before is null)
            return NotSaved(what, readError);

        string? state = null;
        if (!ledger.KeepsUndo(mod, before))
        {
            var (saved, look) = await glamourer.GetPlayerStateAsync(ct).ConfigureAwait(false);
            if (!saved.Ok || look is null)
                return NotSaved(what, saved.Error);
            state = look;
        }

        var on = new List<WearItem>();
        var failed = new List<(WearItem Item, string Why)>();
        var expected = before;
        foreach (var item in items.DistinctBy(i => i.Slot))
        {
            if (!before.Gear.TryGetValue(item.Slot, out var now))
            {
                failed.Add((item, "Glamourer did not say what the slot has now"));
                continue;
            }

            if (await SetAsync(item.Slot, item.ItemId, now.Stains, ct).ConfigureAwait(false) is { } why)
            {
                failed.Add((item, why));
                continue;
            }

            on.Add(item);
            expected = expected.With(new WornItem(item.Slot, item.ItemId, now.Stains));
        }

        // Glamourer also reports success for some changes it skipped, so look again.
        var (after, _) = on.Count > 0 ? await ReadAsync(ct).ConfigureAwait(false) : (null, null);
        if (after is not null)
            foreach (var item in on.ToList())
                if (!after.Gear.TryGetValue(item.Slot, out var shown) || shown.ItemId != item.ItemId)
                {
                    on.Remove(item);
                    failed.Add((item, "Glamourer did not change the slot"));
                }

        ledger = ledger.Wear(mod, on.Count == 1 ? on[0].Name : $"{on.Count} items", state, before, after ?? expected, on);
        return WearMessage(on, failed);
    });

    /// <summary>Takes this mod's items off again, each slot back to the item and dyes from before. Slots changed since are left alone.</summary>
    public Task<WearReport> RemoveAsync(ModId mod, CancellationToken ct = default) => Locked(async () =>
    {
        if (await ReadyAsync(ct).ConfigureAwait(false) is { } problem)
            return new WearReport(false, "Glamourer not available", $"Nothing was taken off: {problem}");
        if (ledger.ItemsOf(mod).Count == 0)
            return new WearReport(false, "Nothing to remove", "Wardrobe has no items of this mod on this character to take off.");
        var (now, readError) = await ReadAsync(ct).ConfigureAwait(false);
        if (now is null)
            return new WearReport(false, "Not changed", $"Glamourer could not read your look, so nothing was taken off: {readError}");

        var plan = ledger.PlanRemoval(mod, now);
        var off = new List<WearItem>();
        var failed = new List<(WearItem Item, string Why)>();
        foreach (var r in plan.Restore)
            if (await SetAsync(r.Item.Slot, r.Target.ItemId, r.Target.Stains, ct).ConfigureAwait(false) is { } why)
                failed.Add((r.Item, why));
            else
                off.Add(r.Item);

        ledger = ledger.Removed(mod, now, failed.Select(f => f.Item.Slot).ToHashSet());
        return RemoveMessage(off, plan.Leave, failed);
    });

    /// <summary>Puts the whole look from before the last wear back, unless the look was changed elsewhere since.</summary>
    public Task<WearReport> UndoAsync(CancellationToken ct = default) => Locked(async () =>
    {
        if (await ReadyAsync(ct).ConfigureAwait(false) is { } problem)
            return new WearReport(false, "Glamourer not available", $"Your look was not restored: {problem}");
        if (ledger.Undo is not { } undo)
            return new WearReport(false, "Nothing to undo", "There is no earlier look to put back on this character.");
        var (now, readError) = await ReadAsync(ct).ConfigureAwait(false);
        if (now is null)
            return new WearReport(false, "Could not restore", $"Glamourer could not read your look: {readError}");
        if (!ledger.CanUndo(now))
        {
            ledger = ledger with { Undo = null };
            return new WearReport(false, "Not changed", "You changed other parts of your look since, so the old look was not put back over them. "
                + "Remove all in the mod's details takes off just that mod's items.");
        }

        var r = await glamourer.ApplyPlayerStateAsync(undo.State, ct).ConfigureAwait(false);
        if (!r.Ok)
            return new WearReport(false, "Could not restore", r.Error ?? "Failed.");
        ledger = ledger.Undone();
        return new WearReport(true, "Look restored", "Your previous Glamourer look is back.");
    });

    private async Task<WearReport> Locked(Func<Task<WearReport>> work)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Null when Glamourer can be used. Forgets what another character wore.</summary>
    private async Task<string?> ReadyAsync(CancellationToken ct)
    {
        if (!glamourer.IsAvailable)
            await glamourer.RefreshAsync(ct).ConfigureAwait(false);
        if (!glamourer.IsAvailable)
            return glamourer.Status;
        if (character is null)
            return null;
        if (await character.GetAsync(ct).ConfigureAwait(false) is not { } me)
            return "no character is logged in.";
        if (owner != me.ContentId)
            Forget();
        owner = me.ContentId;
        return null;
    }

    private async Task<(WornLook? Look, string? Error)> ReadAsync(CancellationToken ct)
    {
        var (r, json) = await glamourer.GetPlayerStateJsonAsync(ct).ConfigureAwait(false);
        if (!r.Ok || json is null)
            return (null, r.Error ?? "unknown error.");
        try
        {
            return (WornLook.Parse(json), null);
        }
        catch (Exception e)
        {
            return (null, e.Message);
        }
    }

    /// <summary>Null when it worked, else why not. Never throws, so one bad slot can't stop the rest or lose what was already recorded.</summary>
    private async Task<string?> SetAsync(GearSlot slot, ulong itemId, IReadOnlyList<byte> stains, CancellationToken ct)
    {
        try
        {
            var r = await glamourer.SetItemAsync(slot, itemId, stains, ct).ConfigureAwait(false);
            return r.Ok ? null : r.Error ?? "Glamourer refused the item";
        }
        catch (Exception e)
        {
            return e.Message;
        }
    }

    private static WearReport NotSaved(string what, string? error)
        => new(false, "Not changed", $"Glamourer could not save your current look, so {what} was not put on: {error}");

    private static WearReport WearMessage(List<WearItem> on, List<(WearItem Item, string Why)> failed)
    {
        const string undo = "Undo wear restores your previous look.";
        if (failed.Count == 0)
            return new WearReport(true, "Wearing", on.Count == 1
                ? $"{on[0].Name} is now on your character (Glamourer). {undo}"
                : $"Put on: {Names(on)}. {undo}");
        return on.Count == 0
            ? new WearReport(false, "Not changed", $"Not put on: {Names(failed)}.")
            : new WearReport(false, "Partly worn", $"Put on: {Names(on)}. Not put on: {Names(failed)}. {undo}");
    }

    private static WearReport RemoveMessage(List<WearItem> off, IReadOnlyList<SlotLeft> left, List<(WearItem Item, string Why)> failed)
    {
        var parts = new List<string>();
        if (off.Count > 0)
            parts.Add($"Taken off: {Names(off)}.");
        if (left.Count > 0)
            parts.Add($"Left alone: {Names(left.Select(l => (l.Item, l.Reason)))}.");
        if (failed.Count > 0)
            parts.Add($"Not taken off: {Names(failed)}.");
        return new WearReport(left.Count == 0 && failed.Count == 0, off.Count > 0 ? "Items removed" : "Not changed", string.Join(" ", parts));
    }

    private static string Names(IEnumerable<WearItem> items) => string.Join(", ", items.Select(i => $"{i.Name} ({WearPlanner.Label(i.Slot)})"));

    private static string Names(IEnumerable<(WearItem Item, string Why)> items)
        => string.Join(", ", items.Select(i => $"{i.Item.Name} ({WearPlanner.Label(i.Item.Slot)}: {i.Why.TrimEnd('.')})"));
}
