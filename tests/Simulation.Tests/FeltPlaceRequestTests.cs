using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A2839 (D3723 B14, B5 R32, GWTL #51245): the place memory is read by the decider - its request lists the nearest places the
/// inhabitant remembers how it felt at (what it felt, a direction, a rounded distance, hours ago), never where it stands and
/// never a hint what to do with it (B2584).
/// </summary>
public sealed class FeltPlaceRequestTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void TheRequestListsTheNearestRememberedPlacesWithFeelingDirectionRoundedDistanceAndAge()
    {
        var (host, port, one) = Island();
        var places = host.Content.Body!.FeltPlaces!;
        var listed = places.InRequest!;
        var cell = places.CellM;
        var (x, z) = Cell(one.Position, cell);

        // A place three cells east felt dry in the rain ten hours ago; one five cells north slept well now; more far away.
        var tick = host.World.Tick;
        var perHour = host.World.Calendar.Settings.TicksPerHour;
        one.FeltPlaces[Key(x + 3, z)] = new FeltPlace(places.KeptDry!, tick - (10 * perHour));
        one.FeltPlaces[Key(x, z - 5)] = new FeltPlace(places.RestedWell!, tick);
        for (var far = 0; far < listed.Max + 2; far++)
        {
            one.FeltPlaces[Key(x - 20 - far, z + 20)] = new FeltPlace("cold", tick);
        }

        one.FeltPlaces[Key(x, z)] = new FeltPlace("mild", tick); // where it stands: not listed

        var felt = Ask(host, port, one).Perception.FeltPlaces!;
        Assert.Equal(listed.Max, felt.Count);
        Assert.DoesNotContain(felt, f => f.Felt == "mild");
        var dry = felt.First();
        Assert.Equal((places.KeptDry, "east"), (dry.Felt, dry.Direction));
        Assert.True(dry.HoursAgo >= 10);
        Assert.Equal(0, dry.DistanceM % listed.RoundToM);
        Assert.Contains(felt, f => f.Felt == places.RestedWell && f.Direction == "north");
        Assert.True(felt.Zip(felt.Skip(1)).All(p => p.First.DistanceM <= p.Second.DistanceM), "nearest first");
    }

    [Fact]
    public void WithoutARememberedPlaceTheRequestHasNone()
    {
        var (host, port, one) = Island();
        one.FeltPlaces.Clear();
        Assert.Null(Ask(host, port, one).Perception.FeltPlaces);
    }

    private static (SimulationHost Host, RecordingPort Port, Inhabitant One) Island()
    {
        var port = new RecordingPort();
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 23, port, "de", "start_island");
        host.World.Run(1);
        return (host, port, host.Inhabitants.All.First());
    }

    private static DecisionRequest Ask(SimulationHost host, RecordingPort port, Inhabitant asker)
    {
        // The player's click asks the decider at once; the request is what it remembers now.
        var before = port.Requests.Count;
        Assert.True(host.Decisions.Submit(new PlayerCommand(DecisionsSystem.InhabitantClicked, asker.Id)).Accepted);
        for (var tick = 0; tick < 5 && !port.Requests.Skip(before).Any(r => r.Inhabitant.Id == asker.Id); tick++)
        {
            host.World.Step();
        }

        return port.Requests.Skip(before).Last(r => r.Inhabitant.Id == asker.Id);
    }

    private static (long X, long Z) Cell(Position at, double cellM) => ((long)Math.Floor(at.X / cellM), (long)Math.Floor(at.Z / cellM));

    private static string Key(long x, long z) => FormattableString.Invariant($"{x}/{z}");

    private sealed class RecordingPort : IDecisionPort
    {
        public List<DecisionRequest> Requests { get; } = [];

        public void Send(string requestId, string requestJson) => Requests.Add(ContractSerializer.Deserialize<DecisionRequest>(requestJson));

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
