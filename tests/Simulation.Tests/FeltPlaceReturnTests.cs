using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A2839 (D3723 B14, B5 R32): the place memory has a reader - about to sleep (or idle in the rain), an inhabitant that
/// remembers a place it felt good at for it (slept_well, dry_in_rain) within the data's reach goes there first.
/// </summary>
public sealed class FeltPlaceReturnTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void AboutToSleepItGoesFirstToAPlaceWhereItSleptWellAndSleepsThere()
    {
        var (host, sleeper) = Island();
        var places = host.Content.Body!.FeltPlaces!;
        var within = places.ReturnTo!.Single(r => r.Felt == places.RestedWell && r.Action == "sleep").WithinM;
        var (key, centre) = DryCellNear(host, sleeper.Position, within * 0.6);
        sleeper.FeltPlaces[key] = new FeltPlace(places.RestedWell!, host.World.Tick);

        sleeper.Needs["sleep"] = 0.1;
        sleeper.Activity = new Activity("sleep", null, sleeper.Position, null);
        host.World.Step();
        Assert.Equal(("sleep", centre), (sleeper.Activity!.Action, sleeper.Activity.Destination));

        // Once in that place's cell it lies down there (the activity starts and runs).
        for (var t = 0; t < 2000 && sleeper.Activity is { RemainingTicks: null }; t++)
        {
            host.World.Step();
        }

        Assert.Equal("sleep", sleeper.Activity?.Action);
        Assert.NotNull(sleeper.Activity!.RemainingTicks);
        Assert.Equal(key, CellKey(sleeper.Position, places.CellM));
    }

    [Fact]
    public void APlaceBeyondTheReachOrTheCellItStandsInIsNoReasonToGo()
    {
        var (host, sleeper) = Island();
        var places = host.Content.Body!.FeltPlaces!;
        var within = places.ReturnTo!.Single(r => r.Felt == places.RestedWell && r.Action == "sleep").WithinM;
        var (far, _) = DryCellNear(host, sleeper.Position, within * 2.5);
        sleeper.FeltPlaces[far] = new FeltPlace(places.RestedWell!, host.World.Tick);
        Assert.Null(host.Body!.ReturnPlaceFor(host.World, sleeper, "sleep"));

        sleeper.FeltPlaces.Clear();
        sleeper.FeltPlaces[CellKey(sleeper.Position, places.CellM)] = new FeltPlace(places.RestedWell!, host.World.Tick);
        Assert.Null(host.Body.ReturnPlaceFor(host.World, sleeper, "sleep"));

        // Another feeling, or an action the data do not name, reads nothing either.
        var (near, _) = DryCellNear(host, sleeper.Position, within * 0.6);
        sleeper.FeltPlaces.Clear();
        sleeper.FeltPlaces[near] = new FeltPlace("cold", host.World.Tick);
        Assert.Null(host.Body.ReturnPlaceFor(host.World, sleeper, "sleep"));
        sleeper.FeltPlaces[near] = new FeltPlace(places.RestedWell!, host.World.Tick);
        Assert.Null(host.Body.ReturnPlaceFor(host.World, sleeper, "eat"));
        Assert.NotNull(host.Body.ReturnPlaceFor(host.World, sleeper, "sleep"));
    }

    [Fact]
    public void APlaceThatKeptItDryCountsOnlyInTheRain()
    {
        var (host, one) = Island();
        var places = host.Content.Body!.FeltPlaces!;
        var within = places.ReturnTo!.Where(r => r.Felt == places.KeptDry && r.Action == "idle").Single().WithinM;
        // Find an hour with rain and one without where it stands (the island's own weather).
        bool? sawRain = null;
        bool? sawDry = null;
        for (var hour = 0; hour < 24 * 20 && (sawRain is null || sawDry is null); hour++)
        {
            var (key, centre) = DryCellNear(host, one.Position, within * 0.6);
            one.FeltPlaces.Clear();
            one.FeltPlaces[key] = new FeltPlace(places.KeptDry!, host.World.Tick);
            var raining = host.Body!.AirAt!(host.World, one.Position) is { Precipitation: true };
            var place = host.Body.ReturnPlaceFor(host.World, one, "idle");
            if (raining)
            {
                Assert.Equal(centre, place);
                sawRain = true;
            }
            else
            {
                Assert.Null(place);
                sawDry = true;
            }

            host.World.Run(host.World.Calendar.Settings.TicksPerHour);
        }

        Assert.True(sawRain == true && sawDry == true, "no hour with and without rain in twenty days");
    }

    private static (SimulationHost Host, Inhabitant One) Island()
    {
        // A decider that never answers: nothing but the routine moves the inhabitants.
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 23, new SilentPort(), "de", "start_island");
        host.World.Run(1);
        var one = host.Inhabitants.All.First();
        return (host, one);
    }

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }

    private static string CellKey(Position at, double cellM) =>
        FormattableString.Invariant($"{(long)Math.Floor(at.X / cellM)}/{(long)Math.Floor(at.Z / cellM)}");

    private static (string Key, Position Centre) KeyAndCentre(string key, double cellM)
    {
        var parts = key.Split('/');
        var (x, z) = (long.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), long.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture));
        return (key, new Position((x + 0.5) * cellM, (z + 0.5) * cellM));
    }

    // A place cell on dry ground about this far away (searched around in eight directions).
    private static (string Key, Position Centre) DryCellNear(SimulationHost host, Position from, double distanceM)
    {
        var cellM = host.Content.Body!.FeltPlaces!.CellM;
        foreach (var (dx, dz) in new[] { (1, 0), (0, 1), (-1, 0), (0, -1), (1, 1), (-1, 1), (1, -1), (-1, -1) })
        {
            var at = new Position(from.X + (dx * distanceM / Math.Sqrt((dx * dx) + (dz * dz))), from.Z + (dz * distanceM / Math.Sqrt((dx * dx) + (dz * dz))));
            var (key, centre) = KeyAndCentre(CellKey(at, cellM), cellM);
            if (key != CellKey(from, cellM) && host.Map!.DryGroundNear(centre, 0) == centre && host.Map.Connected(from, centre))
            {
                return (key, centre);
            }
        }

        throw new InvalidOperationException("no dry place cell found");
    }
}
