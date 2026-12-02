namespace Wardrobe.Contracts.GameData;

public enum GameEntityKind
{
    Item,
    Mount,
    Minion,
    /// <summary>Fashion accessory (wings, parasols, …), sheet "Ornament".</summary>
    FashionAccessory,
    Emote,
}

/// <summary>An equippable item whose model is <c>chara/equipment/e{SetId}</c> or <c>chara/accessory/a{SetId}</c>.</summary>
public sealed record EquipmentModel(uint ItemId, string Name, string SlotCode, int SetId, int Variant);

/// <summary>A weapon/tool whose model is <c>chara/weapon/w{WeaponId}/obj/body/b{BodyId}</c>.</summary>
public sealed record WeaponModel(uint ItemId, string Name, int WeaponId, int BodyId, int Variant);

/// <summary>A mount, minion or fashion accessory and the model it uses (via the ModelChara sheet).</summary>
public sealed record CreatureModel(GameEntityKind Kind, uint Id, string Name, uint ModelCharaId, byte ModelType, int ModelId, int BaseId, int Variant);

/// <summary>An emote and the action timeline keys it plays (e.g. "emote/dance04_loop").</summary>
public sealed record EmoteTimelines(uint EmoteId, string Name, IReadOnlyList<string> TimelineKeys);

/// <summary>
/// Plain data extracted from the game's sheets. Produced by the plugin (Lumina via Dalamud),
/// consumed by Core without any game dependency, so it can be built by hand in tests.
/// </summary>
public sealed record GameDataSnapshot(
    string Version,
    IReadOnlyList<EquipmentModel> Equipment,
    IReadOnlyList<WeaponModel> Weapons,
    IReadOnlyList<CreatureModel> Creatures,
    IReadOnlyList<EmoteTimelines> Emotes,
    IReadOnlyDictionary<GameEntityKey, uint>? Icons = null);

/// <summary>Identifies a named game entity across sheets.</summary>
public readonly record struct GameEntityKey(GameEntityKind Kind, uint Id);

public interface IGameDataSource
{
    /// <summary>Reads the sheets. May take a moment; call off the framework thread.</summary>
    GameDataSnapshot Load();
}
