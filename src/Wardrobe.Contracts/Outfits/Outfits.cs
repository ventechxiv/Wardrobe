using Wardrobe.Contracts.Engine;

namespace Wardrobe.Contracts.Outfits;

/// <summary>A mod in an outfit and the options chosen for it (group → selected options) when the outfit was saved.</summary>
public sealed record OutfitMod(ModId Mod, string Name, IReadOnlyDictionary<string, IReadOnlyList<string>> Options);

/// <summary>
/// A saved look: a set of mods (with options) and optionally a Glamourer design. <see cref="Scope"/> lists the
/// category keys (e.g. "clothing", "accessories") whose other enabled mods are switched off when the outfit is applied,
/// so outfits do not mix; mods outside the scope (hair, bodies, animations…) are never touched.
/// </summary>
public sealed record Outfit(
    long Id,
    string Name,
    IReadOnlyList<OutfitMod> Mods,
    IReadOnlyList<string> Scope,
    Guid? DesignId,
    string? DesignName,
    string? Note,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    // The character profile this outfit belongs to; null = shared by every character.
    long? ProfileId = null);

/// <summary>User-owned outfits. Only explicit user actions write here.</summary>
public interface IOutfitStore
{
    Task<IReadOnlyList<Outfit>> GetAllAsync(CancellationToken ct = default);

    /// <summary>Inserts (Id 0) or replaces an outfit; returns its id.</summary>
    Task<long> SaveAsync(Outfit outfit, CancellationToken ct = default);

    Task DeleteAsync(long id, CancellationToken ct = default);
}

public sealed record GlamourerDesign(Guid Id, string Name, string? Path);

/// <summary>A Penumbra mod linked to a Glamourer design ("mod associations"), with the options the design selects.</summary>
public sealed record GlamourerDesignMod(ModId Mod, string Name, bool Enabled, int Priority, IReadOnlyDictionary<string, IReadOnlyList<string>> Options);

/// <summary>An item the local player wears right now according to Glamourer, with its dyes.</summary>
public sealed record WornItem(GearSlot Slot, ulong ItemId, IReadOnlyList<byte> Stains);

/// <summary>Equipment slots Wardrobe can dress through Glamourer (values follow Glamourer.Api's ApiEquipSlot).</summary>
public enum GearSlot : byte
{
    Head = 3,
    Body = 4,
    Hands = 5,
    Legs = 7,
    Feet = 8,
    Ears = 9,
    Neck = 10,
    Wrists = 11,
    RightRing = 12,
    LeftRing = 14,
}

public static class GearSlots
{
    /// <summary>Slot from a model file code (met, top, glv, dwn, sho, ear, nek, wrs, rir, ril).</summary>
    public static GearSlot? FromCode(string? code) => code switch
    {
        "met" => GearSlot.Head,
        "top" => GearSlot.Body,
        "glv" => GearSlot.Hands,
        "dwn" => GearSlot.Legs,
        "sho" => GearSlot.Feet,
        "ear" => GearSlot.Ears,
        "nek" => GearSlot.Neck,
        "wrs" => GearSlot.Wrists,
        "rir" => GearSlot.RightRing,
        "ril" => GearSlot.LeftRing,
        _ => null,
    };
}

/// <summary>Result of a bridge call: Ok, or a short reason.</summary>
public readonly record struct BridgeResult(bool Ok, string? Error = null)
{
    public static BridgeResult Success => new(true);
    public static BridgeResult Fail(string error) => new(false, error);
}

/// <summary>
/// The parts of Glamourer Wardrobe uses, for the local player only. Glamourer has no preview-without-applying,
/// so undo works by saving the player's full Glamourer state first and applying it back.
/// </summary>
public interface IGlamourerBridge
{
    /// <summary>True when Glamourer is loaded and every function Wardrobe needs is available.</summary>
    bool IsAvailable { get; }

    /// <summary>Human-readable status, e.g. "Connected (API 1.7)" or why it is unavailable.</summary>
    string Status { get; }

    Task RefreshAsync(CancellationToken ct = default);

    Task<IReadOnlyList<GlamourerDesign>> GetDesignsAsync(CancellationToken ct = default);

    /// <summary>The local player's full Glamourer state (Base64), to restore later.</summary>
    Task<(BridgeResult Result, string? State)> GetPlayerStateAsync(CancellationToken ct = default);

    Task<BridgeResult> ApplyDesignToPlayerAsync(Guid design, CancellationToken ct = default);

    /// <summary>Applies a state saved by <see cref="GetPlayerStateAsync"/>, without locking it.</summary>
    Task<BridgeResult> ApplyPlayerStateAsync(string state, CancellationToken ct = default);

    /// <summary>Mods linked to a design, read from Glamourer's own design data. Empty when it has none.</summary>
    Task<(BridgeResult Result, IReadOnlyList<GlamourerDesignMod> Mods)> GetDesignModsAsync(Guid design, CancellationToken ct = default);

    /// <summary>What the local player wears now (equipment slots only).</summary>
    Task<(BridgeResult Result, IReadOnlyList<WornItem> Items)> GetWornAsync(CancellationToken ct = default);

    /// <summary>Puts one game item on the local player's glamour, keeping the dyes that slot has now, without locking it.</summary>
    Task<BridgeResult> SetItemAsync(GearSlot slot, ulong itemId, CancellationToken ct = default);
}
