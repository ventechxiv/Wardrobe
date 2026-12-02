using Wardrobe.Contracts.GameData;
using Wardrobe.Core.GameFiles;

namespace Wardrobe.Core.Reassignment;

/// <summary>
/// The game's metadata tables, read on demand from the installed game and cached. Thread-safe enough for UI use
/// (tables are immutable once read; a race on first read only reads twice).
/// </summary>
public sealed class GameTables(IGameFileSource files)
{
    private readonly Dictionary<string, object?> cache = new();
    private readonly object gate = new();

    public IGameFileSource Files => files;

    public EqpTable? Eqp => Get("chara/xls/equipmentparameter/equipmentparameter.eqp", d => new EqpTable(d));
    public EqpTable? Gmp => Get("chara/xls/equipmentparameter/gimmickparameter.gmp", d => new EqpTable(d));

    public EqdpTable? Eqdp(char kind, int genderRace)
        => Get($"chara/xls/charadb/{(kind == 'a' ? "accessory" : "equipment")}deformerparameter/c{genderRace:0000}.eqdp", d => new EqdpTable(d));

    /// <summary>Extra skeleton table for head ("met") or body ("top") gear; null for other slots.</summary>
    public EstTable? Est(string slot) => slot switch
    {
        "met" => Get("chara/xls/charadb/extra_met.est", d => new EstTable(d)),
        "top" => Get("chara/xls/charadb/extra_top.est", d => new EstTable(d)),
        _ => null,
    };

    public ImcTable? Imc(char kind, int set)
        => Get($"{GearPaths.Folder(kind, set)}/{kind}{set:0000}.imc", d => new ImcTable(d));

    private T? Get<T>(string path, Func<byte[], T> parse) where T : class
    {
        lock (gate)
        {
            if (cache.TryGetValue(path, out var hit))
                return hit as T;
        }

        T? value = null;
        if (files.Read(path) is { } data)
        {
            try { value = parse(data); }
            catch (InvalidDataException) { value = null; }
        }

        lock (gate)
            cache[path] = value;
        return value;
    }
}

/// <summary>Game path helpers for gear.</summary>
public static class GearPaths
{
    public static string Folder(char kind, int set) => $"chara/{(kind == 'a' ? "accessory" : "equipment")}/{kind}{set:0000}";

    public static string Model(char kind, int set, int genderRace, string slot) => $"{Folder(kind, set)}/model/c{genderRace:0000}{kind}{set:0000}_{slot}.mdl";

    /// <summary>Material folder plus the name stored in the model ("/mt_c0101e0797_top_a.mtrl").</summary>
    public static string Material(char kind, int set, int materialId, string nameInModel) => $"{Folder(kind, set)}/material/v{materialId:0000}{nameInModel}";
}
