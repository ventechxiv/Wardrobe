using Wardrobe.Core.Engine;

namespace Wardrobe.Core.Tests;

public class EngineModeControllerTests
{
    private static ModeSafetyContext AllGood(bool penumbraLoaded = false)
        => new(penumbraLoaded, NativeEngineAvailable: true, NativeValidationPassed: true, UserApprovedStandalone: true, ConfigurationBackupCreated: true);

    [Fact]
    public void Defaults_to_penumbra_compatibility_and_native_may_not_redirect()
    {
        var c = new EngineModeController();
        Assert.Equal(EngineMode.PenumbraCompatibility, c.Mode);
        Assert.False(c.NativeMayRedirect);
    }

    [Fact]
    public void Standalone_is_never_restored_on_startup()
    {
        var c = new EngineModeController(EngineMode.NativeStandalone);
        Assert.Equal(EngineMode.PenumbraCompatibility, c.Mode);
    }

    [Fact]
    public void Standalone_refused_while_penumbra_is_loaded()
    {
        var c = new EngineModeController();
        var d = c.TrySetMode(EngineMode.NativeStandalone, AllGood(penumbraLoaded: true));
        Assert.False(d.Allowed);
        Assert.Contains(d.Reasons, r => r.Contains("Penumbra is loaded"));
        Assert.Equal(EngineMode.PenumbraCompatibility, c.Mode);
    }

    [Theory]
    [InlineData(false, true, true, true)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, false)]
    public void Standalone_requires_every_precondition(bool available, bool validated, bool approved, bool backup)
    {
        var c = new EngineModeController();
        var d = c.TrySetMode(EngineMode.NativeStandalone, new ModeSafetyContext(false, available, validated, approved, backup));
        Assert.False(d.Allowed);
        Assert.Single(d.Reasons);
        Assert.Equal(EngineMode.PenumbraCompatibility, c.Mode);
    }

    [Fact]
    public void Standalone_allowed_when_all_preconditions_hold()
    {
        var c = new EngineModeController();
        Assert.True(c.TrySetMode(EngineMode.NativeStandalone, AllGood()).Allowed);
        Assert.True(c.NativeMayRedirect);
    }

    [Fact]
    public void Shadow_mode_allowed_alongside_penumbra_and_never_redirects()
    {
        var c = new EngineModeController();
        Assert.True(c.TrySetMode(EngineMode.NativeShadow, AllGood(penumbraLoaded: true)).Allowed);
        Assert.False(c.NativeMayRedirect);
    }

    [Fact]
    public void Penumbra_appearing_during_standalone_forces_fallback()
    {
        var c = new EngineModeController();
        c.TrySetMode(EngineMode.NativeStandalone, AllGood());
        string? reason = null;
        c.ModeChanged += (_, r) => reason = r;

        Assert.True(c.OnPenumbraStateChanged(penumbraLoaded: true));
        Assert.Equal(EngineMode.PenumbraCompatibility, c.Mode);
        Assert.False(c.NativeMayRedirect);
        Assert.NotNull(reason);
    }

    [Fact]
    public void Penumbra_state_change_outside_standalone_is_a_no_op()
    {
        var c = new EngineModeController();
        Assert.False(c.OnPenumbraStateChanged(true));
        Assert.Equal(EngineMode.PenumbraCompatibility, c.Mode);
    }

    [Fact]
    public void Force_safe_mode_drops_to_compatibility()
    {
        var c = new EngineModeController();
        c.TrySetMode(EngineMode.NativeStandalone, AllGood());
        c.ForceSafeMode("crash");
        Assert.Equal(EngineMode.PenumbraCompatibility, c.Mode);
    }
}
