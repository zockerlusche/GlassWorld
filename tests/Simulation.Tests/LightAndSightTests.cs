using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.Time;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1689 (B5-13, R33/R36/R44; acceptance 15): the light at a place - daylight by the phase of the day, moonlight at night,
/// fires near - sets how far one sees, the light level the decider is told and whether it is dark there.
/// </summary>
public sealed class LightAndSightTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void AtNightOneSeesLessThanByDayAndAFireNearGivesLightAndSightBack()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 5, new MockDecisionPort(), "de");
        var sight = host.Inhabitants.Sight;
        var fireAt = new Position(0, 0);
        var far = new Position(50, 0);

        RunTo(host, DayPhase.Day);
        var byDay = sight.PermilleAt(far);
        Assert.Equal("day", sight.LevelAt(far));
        Assert.False(sight.DarkAt(far));

        RunTo(host, DayPhase.Night);
        var byNight = sight.PermilleAt(far);
        Assert.True(byNight < byDay, $"at night {byNight} permille of the sight, by day {byDay}");
        Assert.Equal("night", sight.LevelAt(far));
        Assert.True(sight.DarkAt(far), "away from any light it is dark at night");
        Assert.True(host.Inhabitants.SightRadiusMAt(far) < host.Content.Brain.Weights.PerceptionRadiusM);

        // A fire lights the place around it: more sight, the level 'lit', not dark - and nothing beyond its light radius.
        host.Objects.Spawn("fire", fireAt);
        Assert.True(sight.PermilleAt(fireAt) > byNight, $"by the fire {sight.PermilleAt(fireAt)}, in the dark {byNight}");
        Assert.Equal("lit", sight.LevelAt(fireAt));
        Assert.False(sight.DarkAt(fireAt));
        Assert.Equal(byNight, sight.PermilleAt(far));
        Assert.True(host.Inhabitants.SightRadiusMAt(fireAt) > host.Inhabitants.SightRadiusMAt(far));
    }

    [Fact]
    public void AtNightAnInhabitantRevealsLessOfTheIslandThanByDayButNotNothing()
    {
        // GWTL #50504 (3): with the real data - who sees less at night reveals less at night, but still some.
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 7, new MockDecisionPort(), "de", "start_island");
        var exploration = host.Exploration!;
        var at = host.Map!.CellOf(host.Inhabitants.All.First().Position)!.Value;

        var clear = host.WeatherSystem!.Current; // the same weather both times: only the light differs
        RunTo(host, DayPhase.Night);
        host.WeatherSystem.Force(clear, host.World.Tick);
        var byNight = exploration.SightRangeCells(at.X, at.Z);
        RunTo(host, DayPhase.Day);
        host.WeatherSystem.Force(clear, host.World.Tick);
        var byDay = exploration.SightRangeCells(at.X, at.Z);
        Assert.True(byNight < byDay, $"at night {byNight} cells, by day {byDay}");
        Assert.True(byNight > 0);
    }

    [Fact]
    public void TheFullMoonLightsTheNightMoreThanTheNewMoon()
    {
        var data = LoadedContent.Value.Light!;
        var moon = data.Moon!;
        var host = SimulationHost.CreateEmpty(ContentDirectory, 5, new MockDecisionPort(), "de");
        var calendar = host.World.Calendar;
        long NightOf(long day)
        {
            var tick = day * calendar.TicksPerDay;
            while (calendar.At(tick).Phase != DayPhase.Night)
            {
                tick += calendar.Settings.TicksPerHour;
            }

            return tick;
        }

        int AmbientAt(long tick)
        {
            var world = new World(5, calendar);
            world.Run(tick);
            return new Sight(null, data, world).AmbientPermille;
        }

        var newMoon = AmbientAt(NightOf(0));
        var fullMoon = AmbientAt(NightOf(moon.CycleDays / 2));
        Assert.True(fullMoon > newMoon, $"full moon {fullMoon}, new moon {newMoon}");
    }

    [Fact]
    public void WithoutLightDataTheWeatherAloneDecidesTheSight()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 5, new MockDecisionPort(), "de");
        RunTo(host, DayPhase.Night);
        var plain = new Sight(null, null, host.World);
        Assert.Equal(Sight.Full, plain.PermilleAt(new Position(0, 0)));
        Assert.Null(plain.LevelAt(new Position(0, 0)));
        Assert.False(plain.DarkAt(new Position(0, 0)));
    }

    private static readonly Lazy<GlassWorld.Simulation.Content.ContentSet> LoadedContent = new(() => GlassWorld.Simulation.Content.ContentSet.Load(ContentDirectory));

    private static void RunTo(SimulationHost host, DayPhase phase)
    {
        for (var i = 0; i < 48 && host.World.Now.Phase != phase; i++)
        {
            host.World.Run(host.World.Calendar.Settings.TicksPerHour);
        }

        Assert.Equal(phase, host.World.Now.Phase);
    }
}
