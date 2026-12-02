namespace Wardrobe.Core.Engine;

public enum EngineMode
{
    /// <summary>Penumbra loads resources; Wardrobe manages the library. Default.</summary>
    PenumbraCompatibility,
    /// <summary>Penumbra loads resources; the native engine only calculates and compares.</summary>
    NativeShadow,
    /// <summary>The native engine loads resources. Requires Penumbra to be unloaded.</summary>
    NativeStandalone,
}

/// <summary>Facts the controller needs to decide whether a mode is safe. Gathered by the plugin host.</summary>
public sealed record ModeSafetyContext(
    bool PenumbraLoaded,
    bool NativeEngineAvailable,
    bool NativeValidationPassed,
    bool UserApprovedStandalone,
    bool ConfigurationBackupCreated);

public sealed record ModeDecision(bool Allowed, EngineMode Mode, IReadOnlyList<string> Reasons)
{
    public static ModeDecision Allow(EngineMode mode) => new(true, mode, []);
}

/// <summary>
/// Owns the current engine mode and guarantees that Penumbra and the native engine never both
/// redirect live resources.
/// </summary>
public sealed class EngineModeController
{
    private readonly object gate = new();

    public EngineModeController(EngineMode initial = EngineMode.PenumbraCompatibility)
    {
        // Standalone is never restored blindly on startup; it must be re-requested and re-validated.
        Mode = initial == EngineMode.NativeStandalone ? EngineMode.PenumbraCompatibility : initial;
    }

    public EngineMode Mode { get; private set; }

    /// <summary>Whether the native engine may install resource-loading hooks in the current mode.</summary>
    public bool NativeMayRedirect => Mode == EngineMode.NativeStandalone;

    public event Action<EngineMode, string>? ModeChanged;

    public ModeDecision Evaluate(EngineMode target, ModeSafetyContext ctx)
    {
        var reasons = new List<string>();
        switch (target)
        {
            case EngineMode.PenumbraCompatibility:
                break;

            case EngineMode.NativeShadow:
                if (!ctx.NativeEngineAvailable)
                    reasons.Add("The native engine is not available in this build.");
                break;

            case EngineMode.NativeStandalone:
                if (ctx.PenumbraLoaded)
                    reasons.Add("Penumbra is loaded. Disable Penumbra before switching to standalone mode; both cannot control resource loading.");
                if (!ctx.NativeEngineAvailable)
                    reasons.Add("The native engine is not available in this build.");
                if (!ctx.NativeValidationPassed)
                    reasons.Add("The native engine has not passed validation for this game version.");
                if (!ctx.UserApprovedStandalone)
                    reasons.Add("Standalone mode requires explicit approval.");
                if (!ctx.ConfigurationBackupCreated)
                    reasons.Add("A configuration backup must be created first.");
                break;

            default:
                reasons.Add($"Unknown mode {target}.");
                break;
        }

        return new ModeDecision(reasons.Count == 0, target, reasons);
    }

    public ModeDecision TrySetMode(EngineMode target, ModeSafetyContext ctx)
    {
        lock (gate)
        {
            var decision = Evaluate(target, ctx);
            if (!decision.Allowed || target == Mode)
                return decision;

            Mode = target;
            ModeChanged?.Invoke(target, "User request");
            return decision;
        }
    }

    /// <summary>
    /// Call whenever Penumbra's load state changes. If Penumbra appears while the native engine
    /// redirects resources, the controller immediately falls back to compatibility mode.
    /// Returns true if a forced fallback happened.
    /// </summary>
    public bool OnPenumbraStateChanged(bool penumbraLoaded)
    {
        lock (gate)
        {
            if (!penumbraLoaded || Mode != EngineMode.NativeStandalone)
                return false;

            Mode = EngineMode.PenumbraCompatibility;
            ModeChanged?.Invoke(Mode, "Penumbra was loaded while standalone mode was active; native resource loading was stopped.");
            return true;
        }
    }

    /// <summary>Safe-mode / failure recovery: drop to compatibility mode regardless of state.</summary>
    public void ForceSafeMode(string reason)
    {
        lock (gate)
        {
            if (Mode == EngineMode.PenumbraCompatibility)
                return;
            Mode = EngineMode.PenumbraCompatibility;
            ModeChanged?.Invoke(Mode, reason);
        }
    }
}
