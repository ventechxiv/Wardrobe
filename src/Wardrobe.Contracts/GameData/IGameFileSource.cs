namespace Wardrobe.Contracts.GameData;

/// <summary>Read-only access to the installed game's files by game path (e.g. "chara/equipment/e0797/e0797.imc").</summary>
public interface IGameFileSource
{
    /// <summary>The file's bytes, or null when the game has no such file.</summary>
    byte[]? Read(string gamePath);

    bool Exists(string gamePath);
}
