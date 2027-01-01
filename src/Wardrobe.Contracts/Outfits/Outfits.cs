using Wardrobe.Contracts.Engine;

namespace Wardrobe.Contracts.Outfits;

/// <summary>
/// A mod in an outfit and the options chosen for it (group → selected options) when the outfit was saved.
/// <see cref="Priority"/> is the mod's Penumbra priority at that time (null for outfits saved before snapshots).
/// </summary>
public sealed record OutfitMod(ModId Mod, string Name, IReadOnlyDictionary<string, IReadOnlyList<string>> Options, int? Priority = null,
    // What the mod contributes to a complete appearance snapshot; null for mods saved before those (clothing-only looks).
    ModAppearance? Appearance = null);

/// <summary>What a saved look was captured as.</summary>
public enum CaptureMode
{
    /// <summary>The Glamourer look plus the clothing and accessory mods that make it.</summary>
    CompleteOutfit = 0,

    /// <summary>Only the Glamourer look; no mods.</summary>
    AppearanceOnly = 1,

    /// <summary>The Glamourer look plus every mod that was on in the collection.</summary>
    FullCollection = 2,
}

/// <summary>Which parts of a saved look are put back when it is worn. Parts left out stay as they are then.</summary>
[Flags]
public enum LookParts
{
    None = 0,
    Equipment = 1,
    Customization = 2,
    Dyes = 4,
    AdvancedDyes = 8,
    EnabledMods = 16,
    ModPriorities = 32,
    ModOptions = 64,
    ChangedItems = 128,

    /// <summary>Customize+ body scaling (skeleton transforms).</summary>
    BodyScale = 256,

    /// <summary>Simple Heels offsets.</summary>
    Heels = 512,
    Glamourer = Equipment | Customization | Dyes | AdvancedDyes,
    Mods = EnabledMods | ModPriorities | ModOptions | ChangedItems,
    External = BodyScale | Heels,
    All = Glamourer | Mods | External,
}

/// <summary>
/// A complete appearance snapshot taken when the outfit was saved. <see cref="GlamourerState"/> is Glamourer's full state JSON
/// for the local player (unfiltered; <see cref="Parts"/> decides what is applied). <see cref="ChangedItems"/> are the game items the
/// outfit's mods change, kept for display and search.
/// </summary>
public sealed record OutfitSnapshot(CaptureMode Mode, LookParts Parts, string? GlamourerState, IReadOnlyList<string> ChangedItems, string? CollectionName,
    // The appearance parts this snapshot captured; null = a snapshot from before complete appearance capture (clothing and accessories only).
    AppearanceCategory? Categories = null,
    BodyScaleSnapshot? BodyScale = null,
    HeelsSnapshot? Heels = null,
    // What could not be captured (e.g. "Customize+ not available"), shown on the outfit so it never claims to be complete.
    IReadOnlyList<string>? Gaps = null)
{
    public bool HasGlamourer => GlamourerState is not null && (Parts & LookParts.Glamourer) != 0;

    /// <summary>Saved before complete appearance capture: only the clothing and accessory mods were picked.</summary>
    public bool IsLegacy => Categories is null;

    public bool RestoresBodyScale => BodyScale is not null && (Parts & LookParts.BodyScale) != 0;

    public bool RestoresHeels => Heels is not null && (Parts & LookParts.Heels) != 0;
}

/// <summary>
/// A saved look: a set of mods (with options) and optionally a Glamourer design or a full snapshot. <see cref="Scope"/> lists the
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
    long? ProfileId = null,
    string? Category = null,
    IReadOnlyList<string>? Tags = null,
    // File name of the outfit's picture inside Wardrobe's outfit-images folder.
    string? ImageFile = null,
    OutfitSnapshot? Snapshot = null,
    bool Favourite = false,
    // How ImageFile was made from the original screenshot (crop, rotation, flips). Null = ImageFile is the screenshot as imported.
    PictureEdit? PictureEdit = null)
{
    /// <summary>The untouched screenshot the picture comes from (ImageFile itself when it was never edited).</summary>
    public string? OriginalImage => PictureEdit?.OriginalFile ?? ImageFile;

    /// <summary>Every picture file this outfit uses (the shown picture, its original and its background removal mask).</summary>
    public IEnumerable<string> PictureFiles => new[] { ImageFile, PictureEdit?.OriginalFile, PictureEdit?.Mask?.MaskFile }.OfType<string>().Distinct();
}

/// <summary>User-owned outfits. Only explicit user actions write here.</summary>
public interface IOutfitStore
{
    Task<IReadOnlyList<Outfit>> GetAllAsync(CancellationToken ct = default);

    /// <summary>
    /// Inserts (Id 0) or replaces an outfit; returns its id. The star of an existing outfit stays as stored (<see cref="SetFavouriteAsync"/>),
    /// so a save that started before a star click does not take it back.
    /// </summary>
    Task<long> SaveAsync(Outfit outfit, CancellationToken ct = default);

    /// <summary>Sets only the star; the date of the last change stays. Nothing happens for an unknown id.</summary>
    Task SetFavouriteAsync(long id, bool favourite, CancellationToken ct = default);

    Task DeleteAsync(long id, CancellationToken ct = default);
}

public sealed record GlamourerDesign(Guid Id, string Name, string? Path);

/// <summary>A Penumbra mod linked to a Glamourer design ("mod associations"), with the options the design selects.</summary>
public sealed record GlamourerDesignMod(ModId Mod, string Name, bool Enabled, int Priority, IReadOnlyDictionary<string, IReadOnlyList<string>> Options);

/// <summary>An item the local player wears right now according to Glamourer, with its dyes.</summary>
public sealed record WornItem(GearSlot Slot, ulong ItemId, IReadOnlyList<byte> Stains);

/// <summary>A gear item that one item of a mod replaces, which Wardrobe can put on through Glamourer. <see cref="Model"/> is the model it uses.</summary>
public sealed record WearItem(GearSlot Slot, uint ItemId, string Name, Equipment.ModelKey? Model = null);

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

    /// <summary>Glamourer's own automation re-applied or reverted the local player's look (Glamourer's StateFinalized event).</summary>
    event Action? AutomationReapplied;

    Task RefreshAsync(CancellationToken ct = default);

    Task<IReadOnlyList<GlamourerDesign>> GetDesignsAsync(CancellationToken ct = default);

    /// <summary>The local player's full Glamourer state (Base64), to restore later.</summary>
    Task<(BridgeResult Result, string? State)> GetPlayerStateAsync(CancellationToken ct = default);

    Task<BridgeResult> ApplyDesignToPlayerAsync(Guid design, CancellationToken ct = default);

    /// <summary>Applies a state saved by <see cref="GetPlayerStateAsync"/>, without locking it.</summary>
    Task<BridgeResult> ApplyPlayerStateAsync(string state, CancellationToken ct = default);

    /// <summary>The local player's full Glamourer state as JSON (Glamourer's design-file shape), for snapshots.</summary>
    Task<(BridgeResult Result, string? Json)> GetPlayerStateJsonAsync(CancellationToken ct = default);

    /// <summary>Applies a state JSON (possibly with parts switched off by <c>LookFilter</c>), without locking it.</summary>
    Task<BridgeResult> ApplyPlayerStateJsonAsync(string json, CancellationToken ct = default);

    /// <summary>Mods linked to a design, read from Glamourer's own design data. Empty when it has none.</summary>
    Task<(BridgeResult Result, IReadOnlyList<GlamourerDesignMod> Mods)> GetDesignModsAsync(Guid design, CancellationToken ct = default);

    /// <summary>What the local player wears now (equipment slots only).</summary>
    Task<(BridgeResult Result, IReadOnlyList<WornItem> Items)> GetWornAsync(CancellationToken ct = default);

    /// <summary>Puts one game item on the local player's glamour, keeping the dyes that slot has now, without locking it.</summary>
    Task<BridgeResult> SetItemAsync(GearSlot slot, ulong itemId, CancellationToken ct = default);

    /// <summary>Puts one game item with exactly these dyes on the local player's glamour, without locking it.</summary>
    Task<BridgeResult> SetItemAsync(GearSlot slot, ulong itemId, IReadOnlyList<byte> stains, CancellationToken ct = default);
}

/// <summary>Crop shapes offered by the screenshot editor.</summary>
public enum PictureAspect
{
    Freeform = 0,
    Original = 1,
    // The outfit card's picture box.
    WardrobeCard = 2,
    Portrait3x4 = 3,
    Portrait2x3 = 4,
    Portrait4x5 = 5,
    Square = 6,
    Landscape16x9 = 7,
}

/// <summary>
/// A non-destructive picture edit: the outfit's shown picture is made from <see cref="OriginalFile"/> (never changed) with these
/// settings, so it can always be re-cropped from the full original. The image is first turned <see cref="Rotation"/> quarter turns
/// clockwise, then mirrored (<see cref="FlipH"/>, <see cref="FlipV"/>, as seen on screen); the crop (<see cref="X"/>, <see cref="Y"/>,
/// <see cref="Width"/>, <see cref="Height"/>, 0–1) is taken from that turned and mirrored image. <see cref="Swapped"/> turns a
/// preset's shape to the other orientation (portrait ↔ landscape). <see cref="Revision"/> counts how often it was edited.
/// <see cref="Mask"/>, <see cref="Character"/> and <see cref="Studio"/> are optional: outfits saved before them read as null.
/// </summary>
public sealed record PictureEdit(
    string OriginalFile,
    float X,
    float Y,
    float Width,
    float Height,
    PictureAspect Aspect,
    bool Swapped,
    int Rotation,
    bool FlipH,
    bool FlipV,
    int Revision,
    // Background removal (null = the screenshot as taken). The mask belongs to the original, so it survives re-cropping.
    PictureMask? Mask = null,
    // Where the character is in the shown picture (measured from its transparency when the picture was made).
    CharacterBox? Character = null,
    // This outfit's own Wardrobe Studio choice (null = inherit from category, profile or the global default).
    StudioChoice? Studio = null);
