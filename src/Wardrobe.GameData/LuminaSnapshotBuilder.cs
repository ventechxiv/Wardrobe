using Lumina.Excel;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using Wardrobe.Contracts.GameData;

namespace Wardrobe.GameData;

/// <summary>
/// Extracts the model ↔ name relationships Wardrobe needs from the game's sheets.
/// Encodings were verified against the user's game files on 2026-12-01 (see docs/API_COMPATIBILITY.md):
/// gear ModelMain = set | variant&lt;&lt;16; weapon ModelMain = weapon | body&lt;&lt;16 | variant&lt;&lt;32;
/// ModelChara.Type 3 = chara/monster, 2 = chara/demihuman; Ornament.Model is a ModelChara row id.
/// Works with any <see cref="ExcelModule"/> (Dalamud's IDataManager.Excel, or Lumina.GameData for offline checks).
/// </summary>
public static class LuminaSnapshotBuilder
{
    public static GameDataSnapshot Build(ExcelModule excel, string sourceLabel)
    {
        var slots = excel.GetSheet<EquipSlotCategory>();
        var modelChara = excel.GetSheet<ModelChara>();

        // Icon ids (Item/Mount/Companion/Ornament.Icon, Emote.Icon; verified by reflection 2026-12-01). UI-only: not part
        // of the snapshot version, so a new icon never forces re-analysis.
        var icons = new Dictionary<GameEntityKey, uint>();
        var equipment = new List<EquipmentModel>();
        var weapons = new List<WeaponModel>();
        foreach (var item in excel.GetSheet<Item>())
        {
            var name = Text(item.Name);
            if (name.Length == 0 || item.ModelMain == 0 || !slots.TryGetRow(item.EquipSlotCategory.RowId, out var slot))
                continue;

            if (item.Icon != 0)
                icons[new GameEntityKey(GameEntityKind.Item, item.RowId)] = item.Icon;

            if (slot.MainHand != 0 || slot.OffHand != 0)
            {
                AddWeapon(weapons, item.RowId, name, item.ModelMain);
                if (item.ModelSub != 0)
                    AddWeapon(weapons, item.RowId, name, item.ModelSub);
                continue;
            }

            var set = (int)(item.ModelMain & 0xFFFF);
            var variant = (int)((item.ModelMain >> 16) & 0xFFFF);
            foreach (var code in SlotCodes(slot))
                equipment.Add(new EquipmentModel(item.RowId, name, code, set, variant));
        }

        var creatures = new List<CreatureModel>();
        void AddCreature(GameEntityKind kind, uint id, ReadOnlySeString rawName, uint modelCharaId, uint icon)
        {
            if (icon != 0)
                icons[new GameEntityKey(kind, id)] = icon;
            var name = Capitalize(Text(rawName));
            if (name.Length == 0 || modelCharaId == 0 || !modelChara.TryGetRow(modelCharaId, out var mc))
                return;
            creatures.Add(new CreatureModel(kind, id, name, modelCharaId, mc.Type, mc.Model, mc.Base, mc.Variant));
        }

        foreach (var m in excel.GetSheet<Mount>())
            AddCreature(GameEntityKind.Mount, m.RowId, m.Singular, m.ModelChara.RowId, m.Icon);
        foreach (var c in excel.GetSheet<Companion>())
            AddCreature(GameEntityKind.Minion, c.RowId, c.Singular, c.Model.RowId, c.Icon);
        foreach (var o in excel.GetSheet<Ornament>())
            AddCreature(GameEntityKind.FashionAccessory, o.RowId, o.Singular, o.Model, o.Icon);

        var emotes = new List<EmoteTimelines>();
        foreach (var e in excel.GetSheet<Emote>())
        {
            var name = Text(e.Name);
            if (name.Length == 0)
                continue;
            var keys = new List<string>();
            foreach (var t in e.ActionTimeline)
                if (t.RowId != 0 && t.ValueNullable is { } timeline && Text(timeline.Key) is { Length: > 0 } key)
                    keys.Add(key);
            if (e.Icon != 0)
                icons[new GameEntityKey(GameEntityKind.Emote, e.RowId)] = e.Icon;
            if (keys.Count > 0)
                emotes.Add(new EmoteTimelines(e.RowId, name, keys.Distinct().ToList()));
        }

        return new GameDataSnapshot(sourceLabel, equipment, weapons, creatures, emotes, icons);
    }

    private static void AddWeapon(List<WeaponModel> into, uint id, string name, ulong model)
    {
        var weapon = (int)(model & 0xFFFF);
        if (weapon == 0)
            return;
        into.Add(new WeaponModel(id, name, weapon, (int)((model >> 16) & 0xFFFF), (int)((model >> 32) & 0xFFFF)));
    }

    /// <summary>File-name slot codes. Rings use the same model for both hands, so they map to both codes.</summary>
    private static IEnumerable<string> SlotCodes(EquipSlotCategory s)
    {
        if (s.Head == 1) yield return "met";
        if (s.Body == 1) yield return "top";
        if (s.Gloves == 1) yield return "glv";
        if (s.Legs == 1) yield return "dwn";
        if (s.Feet == 1) yield return "sho";
        if (s.Ears == 1) yield return "ear";
        if (s.Neck == 1) yield return "nek";
        if (s.Wrists == 1) yield return "wrs";
        if (s.FingerL == 1 || s.FingerR == 1)
        {
            yield return "rir";
            yield return "ril";
        }
    }

    private static string Text(ReadOnlySeString s) => s.IsEmpty ? string.Empty : s.ExtractText().Trim();

    /// <summary>Mount/minion names are stored lowercase ("wind-up airship").</summary>
    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
