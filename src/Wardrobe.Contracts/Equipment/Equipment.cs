namespace Wardrobe.Contracts.Equipment;

/// <summary>
/// A game equipment model ("resource identity"): <c>chara/equipment/e{Set}</c> or <c>chara/accessory/a{Set}</c> for one slot.
/// Every item using the same set and slot shares this model's files, so a mod changing it changes all of them.
/// Written like the affected-items "via" text, e.g. "e0797 top".
/// </summary>
public readonly record struct ModelKey(char Kind, int Set, string Slot)
{
    public override string ToString() => $"{Kind}{Set:0000} {Slot}";

    public static ModelKey? Parse(string? via)
    {
        if (via is null)
            return null;
        var parts = via.Split(' ');
        if (parts.Length != 2 || parts[0].Length != 5 || parts[0][0] is not ('e' or 'a') || !int.TryParse(parts[0].AsSpan(1), out var set) || parts[1].Length != 3)
            return null;
        return new ModelKey(parts[0][0], set, parts[1]);
    }

    public static char KindForSlot(string slot) => slot is "ear" or "nek" or "wrs" or "rir" or "ril" ? 'a' : 'e';
}

public enum ReservationScope
{
    /// <summary>For every character.</summary>
    Global,
    /// <summary>For one character profile.</summary>
    Profile,
    /// <summary>For one Penumbra collection.</summary>
    Collection,
    /// <summary>For one outfit.</summary>
    Outfit,
}

/// <summary>
/// The user keeps an equipment model for a purpose ("my Moonlight Dress lives on this item"). Reservations are on the model,
/// because every item sharing it shares the files; <see cref="ItemId"/> remembers which item the user picked.
/// </summary>
public sealed record EquipmentReservation(
    long Id,
    ModelKey Model,
    uint? ItemId,
    string? ItemName,
    ReservationScope Scope,
    // Profile id, outfit id or collection GUID text, depending on Scope; null for Global.
    string? ScopeRef,
    string? Note,
    DateTimeOffset CreatedAt);

/// <summary>User-owned reservations (schema v11). Only explicit user actions write here.</summary>
public interface IReservationStore
{
    Task<IReadOnlyList<EquipmentReservation>> GetAllAsync(CancellationToken ct = default);
    Task<long> AddAsync(EquipmentReservation reservation, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
}
