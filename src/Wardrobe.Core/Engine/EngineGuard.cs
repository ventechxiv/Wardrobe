using Wardrobe.Contracts.Engine;

namespace Wardrobe.Core.Engine;

/// <summary>Helpers for engine implementations to short-circuit unsupported or unavailable operations.</summary>
public static class EngineGuard
{
    public static EngineResult? Check(IModEngine engine, EngineCapability capability)
    {
        var health = engine.GetHealth();
        if (health.State is EngineHealthState.Unavailable or EngineHealthState.NotInitialized)
            return EngineResult.Unavailable(health.Summary);

        var state = engine.Capabilities[capability];
        return state.IsUsable ? null : EngineResult.Unsupported(state.Reason ?? $"{capability} is not supported by {engine.DisplayName}.");
    }

    public static EngineResult<T>? Check<T>(IModEngine engine, EngineCapability capability)
    {
        var r = Check(engine, capability);
        return r is null ? null : new EngineResult<T>(r.Value.Status, default, r.Value.Message);
    }
}
