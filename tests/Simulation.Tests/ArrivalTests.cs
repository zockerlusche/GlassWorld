using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Map;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1393 PR3 (B9 R24, B3101, GWTL #52437): newcomers only over a connection the inhabitants made by crossing, never before, never
/// beyond the cap; they land on the start island's shore on the side of that island, as strangers who know a little of their land
/// (source origin) - like the group living on a reached neighbour island. Strangers start with low trust only across origins: the
/// start island's own people are unchanged.
/// </summary>
public sealed class ArrivalTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-arrival-" + Guid.NewGuid().ToString("N"));

    public ArrivalTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void NobodyArrivesBeforeTheInhabitantsHaveMadeAConnection()
    {
        var host = World(7);
        Certain(host);
        var events = Record(host);
        host.World.Run(host.World.Calendar.TicksPerDay * 3);

        Assert.NotNull(host.Arrival);
        Assert.DoesNotContain(events, e => e.Kind == ArrivalSystem.Arrival);
        Assert.All(host.Inhabitants.All, i => Assert.Null(i.Origin));
    }

    [Fact]
    public void TheIslandGroupIsOfItsIslandAndKnowsALittleOfItsLandAsTheWorldHasIt()
    {
        var host = World(7);
        var before = host.Inhabitants.All.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        var index = Reach(host);
        var group = host.Inhabitants.All.Where(i => !before.Contains(i.Id)).ToList();

        Assert.NotEmpty(group);
        Assert.All(group, who => Assert.Equal(ArrivalSystem.OriginOf(index), who.Origin));
        Assert.All(group, who => KnowsFromHome(host, who));
    }

    [Fact]
    public void NewcomersArriveOverTheConnectionOnTheStartIslandsShoreAsStrangers()
    {
        var host = World(7);
        var index = Reach(host);
        Certain(host);
        var events = Record(host);
        for (var i = 0; i < host.World.Calendar.TicksPerDay && !events.Exists(e => e.Kind == ArrivalSystem.Arrival); i++)
        {
            host.World.Step();
        }

        var arrived = events.Where(e => e.Kind == ArrivalSystem.Arrival).ToList();
        Assert.NotEmpty(arrived);
        var data = host.Content.Population!.Arrival!;
        Assert.InRange(arrived.GroupBy(e => e.Tick).First().Count(), data.GroupSize.Min, data.GroupSize.Max);
        foreach (var e in arrived)
        {
            var who = host.Inhabitants.Get(e.InhabitantId);
            Assert.Equal(ArrivalSystem.OriginOf(index), e.Detail);
            Assert.Equal(ArrivalSystem.OriginOf(index), who.Origin);
            Assert.StartsWith("sector/", e.TargetId, StringComparison.Ordinal);
            KnowsFromHome(host, who);
        }

        // Landed on the start island's dry land, a group of their own.
        var first = host.Inhabitants.Get(arrived[0].InhabitantId);
        var (x, z) = host.Map!.WorldCellOf(first.Position);
        Assert.True(host.Map.Map.Contains(x, z));
        Assert.Equal(WaterKind.None, host.Map.Map.Cell(x, z).Water);
        Assert.DoesNotContain(host.Inhabitants.All, i => i.Origin is null && i.Group == first.Group);

        // A start inhabitant beside a newcomer: strangers at first meeting - the data's low trust, both ways.
        var local = host.Inhabitants.All.First(i => i.Origin is null);
        local.Position = new Position(first.Position.X + 1, first.Position.Z);
        host.World.Run(2);
        var strangers = host.Content.Population.Strangers!;
        // (being near lets it grow a little from the first tick on - still the strangers' start, far below the usual one)
        Assert.InRange(local.Relationships.Get(first.Id, new Relation(-1, -1, -1)).Trust, strangers.Trust, strangers.Trust + 0.01);
        Assert.InRange(first.Relationships.Get(local.Id, new Relation(-1, -1, -1)).Trust, strangers.Trust, strangers.Trust + 0.01);
        Assert.True(strangers.Trust + 0.01 < host.Content.Knowledge.RelationshipStart.Trust);
    }

    [Fact]
    public void AtTheCapNobodyArrives()
    {
        var host = World(7);
        Reach(host);
        Certain(host);
        host.Content.Population!.Cap = host.Inhabitants.All.Count();
        var events = Record(host);
        host.World.Run(host.World.Calendar.TicksPerDay * 2);

        Assert.DoesNotContain(events, e => e.Kind == ArrivalSystem.Arrival);
    }

    [Fact]
    public void TheStartIslandsPeopleStayAsTheyWereWithStrangersInTheData()
    {
        // GWTL #52437: the start pairs share one origin - the strangers' start changes nothing among them (goldens unchanged).
        var with = World(7, 4);
        var without = World(7, 4);
        without.Inhabitants.StrangerStart = null;
        Assert.NotNull(with.Inhabitants.StrangerStart);
        with.World.Run(with.World.Calendar.TicksPerDay);
        without.World.Run(without.World.Calendar.TicksPerDay);

        Assert.Equal(without.World.StateHash(), with.World.StateHash());
    }

    [Fact]
    public void NewcomersAreSavedWithTheirOriginAndGoOnAlike()
    {
        var host = World(7);
        Reach(host);
        Certain(host);
        var events = Record(host);
        host.World.Run(host.World.Calendar.TicksPerDay);
        var newcomer = events.First(e => e.Kind == ArrivalSystem.Arrival).InhabitantId;

        var path = Path.Combine(_directory, "arrival.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));

        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        Assert.Equal(host.Inhabitants.Get(newcomer).Origin, loaded.Inhabitants.Get(newcomer).Origin);
    }

    // What one knows from home: at most the data's kinds, each with the data's properties as the world has them, source origin.
    private static void KnowsFromHome(SimulationHost host, Inhabitant who)
    {
        var data = host.Content.Population!.OriginKnowledge!;
        var known = who.Beliefs.All.Where(b => b.Belief.Source == KnowledgeSources.Origin).ToList();
        Assert.NotEmpty(known);
        Assert.InRange(known.Select(b => b.TypeId).Distinct(StringComparer.Ordinal).Count(), 1, data.Types);
        Assert.All(known, b =>
        {
            Assert.Contains(b.PropertyId, data.Properties);
            Assert.Equal(host.Types.HasProperty(b.TypeId, b.PropertyId), b.Belief.Value);
            Assert.InRange(b.Belief.Confidence, 0.0, data.Confidence + 1e-9);
        });
    }

    // A connection: the first neighbour island that may be reached (eight inhabitants: new land for so many).
    private static int Reach(SimulationHost host)
    {
        var who = host.Inhabitants.All.First().Id;
        for (var i = 0; i < host.Map!.Island.Neighbours.Count; i++)
        {
            if (host.ReachRegion(who, i))
            {
                return i;
            }
        }

        throw new InvalidOperationException("No neighbour island could be reached.");
    }

    // Some arrive every day (the data's curve made certain) - the draw itself stays the world's.
    private static void Certain(SimulationHost host) =>
        host.Content.Population!.Arrival!.ChancePerDayPermille = [[0, 1000], [1000, 1000]];

    private static SimulationHost World(ulong seed, int inhabitants = 8) =>
        SimulationHost.CreateGeneratedWorld(ContentDirectory, seed, new MockDecisionPort(), "de", "start_island", inhabitants: inhabitants);

    private static List<WorldEvent> Record(SimulationHost host)
    {
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        return events;
    }
}
