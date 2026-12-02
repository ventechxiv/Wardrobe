using Dalamud.Plugin.Services;
using Wardrobe.Contracts.GameData;

namespace Wardrobe.GameData;

/// <summary>
/// The installed game's own files through Dalamud's <see cref="IDataManager"/> (read from the game's data, never through
/// Penumbra, so always the unmodded file). Read-only.
/// </summary>
public sealed class DalamudGameFileSource(IDataManager data) : IGameFileSource
{
    public byte[]? Read(string gamePath)
    {
        try { return data.GetFile(gamePath)?.Data; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public bool Exists(string gamePath)
    {
        try { return data.FileExists(gamePath); }
        catch (ArgumentException) { return false; }
    }
}
