using GlassWorld.Presentation.World;

namespace GlassWorld.Presentation.Tests;

/// <summary>Gift suggestions without the AI come from the data (F5238), never from a fixed list.</summary>
public sealed class GiftFallbackTests
{
    // A2841: the suggestions ask the core (the world's catalog), so the tests ask a world.
    private static readonly Lazy<GlassWorld.Simulation.SimulationHost> Host = new(() =>
        GlassWorld.Simulation.SimulationHost.CreatePlaceholderWorld(Path.Combine(TestPaths.Root, "content"), 1, new GlassWorld.Simulation.Decisions.MockDecisionPort(), "de"));

    [Fact]
    public void ThirstGetsFreshWaterNotSaltWater()
    {
        var types = GiftFallback.For("thirst", Host.Value.Player, 3);
        Assert.Contains("spring_water", types);
        Assert.DoesNotContain("sea_water", types);
    }

    [Fact]
    public void HungerGetsEdibleNotPoisonous()
    {
        var types = GiftFallback.For("hunger", Host.Value.Player, 3);
        Assert.Contains("apple", types);
        Assert.DoesNotContain("red_berry", types);
    }

    [Fact]
    public void NeedsWithoutATargetGetNothing() => Assert.Empty(GiftFallback.For("sleep", Host.Value.Player, 3));
}
