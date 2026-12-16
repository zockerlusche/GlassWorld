using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3083 (B5 R48 rest, R37): "here I slept well" stays with the place in the inhabitant's own memory of places, and a
/// comfort that stays low for long is a lack like any other - it may become a wish to invent something (no solution given).
/// </summary>
public sealed class SleptWellTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));

    [Fact]
    public void WhereItSleptWellTheFeelingStaysWithThePlace()
    {
        var places = Content.Value.Body!.FeltPlaces!;
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 7, new MockDecisionPort(), "de", "start_island");
        var who = host.Inhabitants.All.First();
        host.Objects.Spawn("dry_grass", who.Position);
        host.Objects.Spawn("wool", who.Position);
        host.WeatherSystem!.Force("clear", host.World.Tick);
        who.Activity = new Activity("sleep", null, who.Position, null);
        for (var t = 0; t < 2 * host.World.Calendar.Settings.TicksPerHour && who.Activity is { Action: "sleep" }; t++)
        {
            host.World.Step();
        }

        if (host.Inhabitants.RestRating(host.World, who) >= Content.Value.Body!.RestPlace!.WellFromPermille)
        {
            Assert.Contains(who.FeltPlaces.Values, f => f.Felt == places.RestedWell);
        }
        else
        {
            Assert.Fail($"the place was rated {host.Inhabitants.RestRating(host.World, who)} - not a good place in this world");
        }
    }
}
