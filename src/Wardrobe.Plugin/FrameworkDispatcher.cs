using Dalamud.Plugin.Services;
using Wardrobe.Contracts.Engine;

namespace Wardrobe.Plugin;

/// <summary>Marshals work onto the game's framework thread via Dalamud.</summary>
internal sealed class FrameworkDispatcher(IFramework framework) : IGameThreadDispatcher
{
    public Task RunAsync(Action action) => framework.RunOnFrameworkThread(action);
    public Task<T> RunAsync<T>(Func<T> func) => framework.RunOnFrameworkThread(func);
}
