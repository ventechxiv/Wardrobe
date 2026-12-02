using System.Diagnostics;
using Wardrobe.Contracts.GameData;

namespace Wardrobe.Core.GameData;

/// <summary>Loads game data once and exposes it (or the reason it is missing). Analysis works without it, just with fewer names.</summary>
public sealed class GameDataHolder(IGameDataSource? source = null)
{
    private volatile GameDataIndex? current;

    public GameDataIndex? Current => current;
    public string? Error { get; private set; }
    public TimeSpan LoadTime { get; private set; }

    /// <summary>Blocking; call off the framework thread.</summary>
    public GameDataIndex? Load()
    {
        if (source is null)
        {
            Error = "No game data source configured.";
            return null;
        }

        try
        {
            var sw = Stopwatch.StartNew();
            current = new GameDataIndex(source.Load());
            LoadTime = sw.Elapsed;
            Error = null;
        }
        catch (Exception ex)
        {
            Error = $"{ex.GetType().Name}: {ex.Message}";
        }

        return current;
    }

    /// <summary>For tests and offline tools.</summary>
    public void Set(GameDataIndex index) => current = index;
}
