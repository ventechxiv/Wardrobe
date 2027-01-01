using System.Text.Json;

namespace Wardrobe.Core.Reassignment;

/// <summary>
/// Names and shapes of Penumbra's metadata manipulations as written in <c>meta.json</c>
/// (<c>{"Type": "Eqp", "Manipulation": {…}}</c>). Shapes and value encodings checked on the user's library, 2026-12-01:
/// Eqp/Eqdp entries are the slot's bits left in place (Body Eqp ≤ 0xFFFF, Feet Eqdp 512/768), Est entries are skeleton ids,
/// Imc entries are objects, gender "Male"/"Female", races "Midlander" … "Viera", slots "Head" … "LFinger".
/// </summary>
public static class PenumbraMeta
{
    /// <summary>Playable gender-race codes (c0101 = Midlander male … c1801 = Viera female).</summary>
    public static readonly IReadOnlyList<int> PlayableGenderRaces = Enumerable.Range(1, 18).Select(i => i * 100 + 1).ToList();

    private static readonly string[] Races = ["Midlander", "Highlander", "Elezen", "Miqote", "Roegadyn", "Lalafell", "AuRa", "Hrothgar", "Viera"];

    public static (string Gender, string Race) GenderRace(int code)
    {
        var n = code / 100;
        return (n % 2 == 1 ? "Male" : "Female", Races[(n - 1) / 2]);
    }

    public static string DisplayGenderRace(int code)
    {
        var (g, r) = GenderRace(code);
        return $"{(r == "AuRa" ? "Au Ra" : r == "Miqote" ? "Miqo'te" : r)} {g.ToLowerInvariant()}";
    }

    public static string? SlotName(string slot) => slot switch
    {
        "met" => "Head",
        "top" => "Body",
        "glv" => "Hands",
        "dwn" => "Legs",
        "sho" => "Feet",
        "ear" => "Ears",
        "nek" => "Neck",
        "wrs" => "Wrists",
        "rir" => "RFinger",
        "ril" => "LFinger",
        _ => null,
    };

    /// <summary>A mod's manipulations, parsed once for lookups.</summary>
    public sealed class ModManipulations
    {
        private readonly List<(string Type, JsonElement M)> items = [];

        public ModManipulations(IEnumerable<string> raw)
        {
            foreach (var r in raw)
            {
                try
                {
                    using var doc = JsonDocument.Parse(r);
                    if (doc.RootElement.TryGetProperty("Type", out var t) && t.ValueKind == JsonValueKind.String
                        && doc.RootElement.TryGetProperty("Manipulation", out var m) && m.ValueKind == JsonValueKind.Object)
                        items.Add((t.GetString()!, m.Clone()));
                }
                catch (JsonException)
                {
                    // Unreadable entries are ignored here; Penumbra reports them itself.
                }
            }
        }

        public int Count(string type) => items.Count(i => i.Type == type);

        /// <summary>The first matching manipulation's Manipulation object (the caller gives the winning option's first).</summary>
        public JsonElement? Find(string type, Func<JsonElement, bool> match)
        {
            for (var i = 0; i < items.Count; i++)
                if (items[i].Type == type && match(items[i].M))
                    return items[i].M;
            return null;
        }

        public ulong? Eqp(int set, string slotName)
            => Find("Eqp", m => Int(m, "SetId") == set && Str(m, "Slot") == slotName) is { } m && m.GetProperty("Entry").TryGetUInt64(out var v) ? v : null;

        public ushort? Eqdp(int set, string slotName, int genderRace)
        {
            var (g, r) = GenderRace(genderRace);
            return Find("Eqdp", m => Int(m, "SetId") == set && Str(m, "Slot") == slotName && Str(m, "Gender") == g && Str(m, "Race") == r) is { } m
                   && m.GetProperty("Entry").TryGetUInt16(out var v) ? v : null;
        }

        public ushort? Est(int set, string slotName, int genderRace)
        {
            var (g, r) = GenderRace(genderRace);
            return Find("Est", m => Int(m, "SetId") == set && Str(m, "Slot") == slotName && Str(m, "Gender") == g && Str(m, "Race") == r) is { } m
                   && m.GetProperty("Entry").TryGetUInt16(out var v) ? v : null;
        }

        public JsonElement? Gmp(int set) => Find("Gmp", m => Int(m, "SetId") == set) is { } m && m.TryGetProperty("Entry", out var e) ? e : null;

        public Wardrobe.Core.GameFiles.ImcEntry? Imc(char kind, int set, int variant, string slotName)
        {
            var type = kind == 'a' ? "Accessory" : "Equipment";
            if (Find("Imc", m => Str(m, "ObjectType") == type && Int(m, "PrimaryId") == set && Int(m, "Variant") == variant && Str(m, "EquipSlot") == slotName) is not { } m
                || !m.TryGetProperty("Entry", out var e) || e.ValueKind != JsonValueKind.Object)
                return null;
            return ImcEntry(e);
        }

        /// <summary>An Imc "Entry" object.</summary>
        public static Wardrobe.Core.GameFiles.ImcEntry ImcEntry(JsonElement e)
            => new((byte)Int(e, "MaterialId"), (byte)Int(e, "DecalId"), (ushort)Int(e, "AttributeMask"),
                (byte)Int(e, "SoundId"), (byte)Int(e, "VfxId"), (byte)Int(e, "MaterialAnimationId"));

        private static int Int(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.TryGetInt32(out var v) ? v : -1;
        private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
    }

    /// <summary>
    /// Penumbra's manipulation string for temporary mods: Base64 of GZip of [version byte 0] + UTF-8 JSON array of manipulations in
    /// the meta.json shape. Format from Penumbra's MetaApi.ConvertManips (testing branch, read 2026-12-01, behaviour only): Base64 →
    /// GZip → first byte = version; version 0 = UTF-8 JSON read by MetaDictionary's converter, an array of {"Type", "Manipulation"}
    /// objects, the converter mods use. Penumbra answers InvalidManipulation when it rejects it. Empty for no manipulations.
    /// </summary>
    public static string ManipulationString(IEnumerable<string> manipulations)
    {
        var list = manipulations.ToList();
        if (list.Count == 0)
            return string.Empty;
        var json = System.Text.Encoding.UTF8.GetBytes("[" + string.Join(",", list) + "]");
        using var ms = new MemoryStream();
        using (var gz = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
        {
            gz.WriteByte(0);
            gz.Write(json);
        }

        return Convert.ToBase64String(ms.ToArray());
    }

    // Writers: produce the same shapes as meta.json.

    public static string Eqp(int set, string slotName, ulong entry)
        => Write("Eqp", w => { w.WriteNumber("SetId", set); w.WriteString("Slot", slotName); w.WriteNumber("Entry", entry); });

    public static string Eqdp(int set, string slotName, int genderRace, ushort entry)
    {
        var (g, r) = GenderRace(genderRace);
        return Write("Eqdp", w => { w.WriteString("Gender", g); w.WriteString("Race", r); w.WriteNumber("SetId", set); w.WriteString("Slot", slotName); w.WriteNumber("Entry", entry); });
    }

    public static string Est(int set, string slotName, int genderRace, ushort entry)
    {
        var (g, r) = GenderRace(genderRace);
        return Write("Est", w => { w.WriteString("Gender", g); w.WriteString("Race", r); w.WriteNumber("SetId", set); w.WriteString("Slot", slotName); w.WriteNumber("Entry", entry); });
    }

    public static string Gmp(int set, JsonElement entry)
        => Write("Gmp", w => { w.WriteNumber("SetId", set); w.WritePropertyName("Entry"); entry.WriteTo(w); });

    public static string Imc(char kind, int set, int variant, string slotName, Wardrobe.Core.GameFiles.ImcEntry e)
        => Write("Imc", w =>
        {
            w.WriteString("ObjectType", kind == 'a' ? "Accessory" : "Equipment");
            w.WriteNumber("PrimaryId", set);
            w.WriteNumber("Variant", variant);
            w.WriteString("EquipSlot", slotName);
            w.WriteStartObject("Entry");
            w.WriteNumber("MaterialId", e.MaterialId);
            w.WriteNumber("DecalId", e.DecalId);
            w.WriteNumber("VfxId", e.VfxId);
            w.WriteNumber("MaterialAnimationId", e.MaterialAnimationId);
            w.WriteNumber("AttributeMask", e.AttributeMask);
            w.WriteNumber("SoundId", e.SoundId);
            w.WriteEndObject();
        });

    private static string Write(string type, Action<Utf8JsonWriter> body)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("Type", type);
            w.WriteStartObject("Manipulation");
            body(w);
            w.WriteEndObject();
            w.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }
}
