using Dalamud.Plugin.Services;
using Wardrobe.Contracts.GameData;

namespace Wardrobe.GameData;

/// <summary>Game data from the running client, in the client's language.</summary>
public sealed class DalamudGameDataSource(IDataManager data) : IGameDataSource
{
    public GameDataSnapshot Load() => LuminaSnapshotBuilder.Build(data.Excel, $"client:{data.Language}");
}
