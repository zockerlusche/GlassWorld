using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1393 PR2a2 (ADR-0010, review GWTL #52151): a reached region has its own seen cells - its own bit field for the player's view
/// and for each inhabitant who looked there, hashed and saved only once somebody has; the start island's view stays its own.
/// </summary>
public sealed class RegionSightTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-region-sight-" + Guid.NewGuid().ToString("N"));

    public RegionSightTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void TheIslandGroupUncoversItsRegionNotTheStartIslandAndFindsWhereTheUnseenBegins()
    {
        var host = World(7);
        var before = host.Inhabitants.All.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        Assert.Null(host.Exploration!.Capture().Regions); // nobody has crossed: nothing of a region in the state
        Assert.Empty(host.Snapshot().ExploredRegionVersions!);
        Assert.True(host.ReachRegion(host.Inhabitants.All.First().Id, 0));
        var startView = host.Exploration.Version;
        Assert.Equal(0, host.Exploration.RegionVersion(0));

        host.Exploration.Look();
        var group = host.Inhabitants.All.Where(i => !before.Contains(i.Id)).ToList();
        Assert.True(host.Exploration.RegionVersion(0) > 0);
        Assert.Equal(startView, host.Exploration.Version); // the start island's view does not grow from the region
        Assert.Equal(host.Exploration.RegionVersion(0), host.Exploration.RegionRevealedSince(0, 0).Length);
        var region = host.Map!.Regions.Single().Region;
        var where = host.Map.RegionAt(group[0].Position)!.Value;
        Assert.True(host.Exploration.HasSeenInRegion(group[0].Id, 0, where.X, where.Z));

        // The presentation's view (GW3 #52278): one version per reached region, and where its grid lies.
        Assert.Equal([host.Exploration.RegionVersion(0)], host.Snapshot().ExploredRegionVersions);
        var view = host.Map.RegionViews.Single();
        Assert.Equal((region.Index, region.OffsetX, region.OffsetZ, region.Island.Map.WidthCells), (view.Index, view.OffsetX, view.OffsetZ, view.Width));

        // The frontier lies on the region, where the walker can go.
        var frontier = host.Exploration.Frontier(group[0]);
        Assert.NotNull(frontier);
        Assert.Equal(region.Index, host.Map.RegionAt(frontier!.Value)?.Region.Index);
        Assert.True(host.Map.Connected(group[0].Position, frontier.Value));
    }

    [Fact]
    public void ARegionsSeenCellsAreHashedAndSavedAndComeBackTheSame()
    {
        var host = World(7);
        Assert.True(host.ReachRegion(host.Inhabitants.All.First().Id, 0));
        host.World.Run(host.World.Calendar.Settings.TicksPerHour);
        Assert.True(host.Exploration!.RegionVersion(0) > 0);

        var path = Path.Combine(_directory, "region-sight.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = ContractSerializer.Deserialize<Contracts.DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        Assert.Equal(host.Exploration.RegionVersion(0), loaded.Exploration!.RegionVersion(0));

        // Both go on alike.
        host.World.Run(host.World.Calendar.Settings.TicksPerHour);
        loaded.World.Run(loaded.World.Calendar.Settings.TicksPerHour);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
    }

    // Eight inhabitants: a population grown beyond its start island's land reaches new land (review GWTL #52275).
    private static SimulationHost World(ulong seed) => SimulationHost.CreateGeneratedWorld(ContentDirectory, seed, new MockDecisionPort(), "de", "start_island", inhabitants: 8);
}
