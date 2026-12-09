using GlassWorld.Presentation.World;
using GlassWorld.Simulation;
using GlassWorld.Simulation.Decisions;

namespace GlassWorld.Presentation.Tests;

/// <summary>A2841 (D3723 B11, B12): the screen asks the core - help suggestions and weather wishes judge as the core does.</summary>
public sealed class GiftFallbackCoreTests
{
    private static readonly string ContentDirectory = Path.Combine(TestPaths.Root, "content");

    [Fact]
    public void TheHelpSuggestionsAreWhatTheCoreCallsHelping()
    {
        // A2841 (D3723 B11): the fallback suggestions ask the core, so screen and core judge alike - salt water never helps thirst.
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 7, new MockDecisionPort(), "de", "start_island");
        foreach (var need in host.Content.Brain.Weights.Considerations.Select(c => c.Need).OfType<string>().Distinct())
        {
            Assert.All(GiftFallback.For(need, host.Player, 99), t => Assert.True(host.Player.Helps(need, t)));
        }

        Assert.False(host.Player.Helps("thirst", "sea_water"));
    }

    [Fact]
    public void EveryWeatherWishCarriesTheCoresOwnAnswer()
    {
        // A2841 (D3723 B12): the wish list shows exactly what the core's check says (unchanged weather, too little favour).
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 7, new MockDecisionPort(), "de", "start_island");
        var wishes = WeatherWishes.For(host);
        Assert.NotEmpty(wishes);
        Assert.All(wishes, w => Assert.Equal(host.WeatherWish!.Check(WeatherWishes.Command(w.Weather)).ReasonKey, w.Reason));
        Assert.Contains(wishes, w => w.Current && w.Reason == GlassWorld.Simulation.Player.WeatherIntervention.ReasonUnchanged);
    }
}
