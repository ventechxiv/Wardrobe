using Wardrobe.Contracts.Engine;
using Wardrobe.Core.Engine;

namespace Wardrobe.Core.Tests;

public class CapabilityTests
{
    [Fact]
    public void Unreported_capabilities_are_unsupported()
    {
        var set = new EngineCapabilitySetBuilder().Supported(EngineCapability.EnumerateMods).Build();
        Assert.True(set.Supports(EngineCapability.EnumerateMods));
        Assert.False(set.Supports(EngineCapability.CreateCollection));
        Assert.Equal(CapabilityLevel.Unsupported, set[EngineCapability.CreateCollection].Level);
    }

    [Fact]
    public void Degraded_counts_as_usable_and_keeps_reason()
    {
        var set = new EngineCapabilitySetBuilder().Degraded(EngineCapability.ReadModMetadata, "from file").Build();
        Assert.True(set.Supports(EngineCapability.ReadModMetadata));
        Assert.Equal("from file", set[EngineCapability.ReadModMetadata].Reason);
    }

    [Fact]
    public void All_lists_every_capability()
        => Assert.Equal(Enum.GetValues<EngineCapability>().Length, EngineCapabilitySet.None("x").All().Count());

    [Fact]
    public void Guard_blocks_unsupported_operations_with_reason()
    {
        var engine = new FakeEngine();
        var r = EngineGuard.Check(engine, EngineCapability.CreateCollection);
        Assert.NotNull(r);
        Assert.Equal(EngineStatus.Unsupported, r!.Value.Status);
    }

    [Fact]
    public void Guard_reports_unavailable_engine_before_capabilities()
    {
        var engine = new FakeEngine { Health = new EngineHealth(EngineHealthState.Unavailable, "Penumbra not loaded", null) };
        var r = EngineGuard.Check(engine, EngineCapability.EnumerateMods);
        Assert.Equal(EngineStatus.EngineUnavailable, r!.Value.Status);
        Assert.Equal("Penumbra not loaded", r.Value.Message);
    }

    [Fact]
    public void Guard_allows_supported_operations()
        => Assert.Null(EngineGuard.Check(new FakeEngine(), EngineCapability.EnumerateMods));
}
