using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Map;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1393 (B9 R22, ADR-0010): a neighbour island is a region map of its own, generated from the world seed when an inhabitant first
/// reaches it - never before; its small group lives at its start places. Until then nothing of it is in the world: the start
/// island runs the same with and without a reached region; the population limits how much new land it reaches; a reached
/// region is saved like the start island.
/// </summary>
public sealed class RegionTests
{
    private const string Preset = "start_island";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void ARegionIsAPureFunctionOfTheWorldAndItsIndexCentredOnItsNeighbourIsland()
    {
        var host = World(7);
        var start = host.Map!.Island;
        Assert.NotEmpty(start.Neighbours);
        var a = WorldGenerator.GenerateRegion(host.Content.WorldGen, host.Content.Objects, Preset, start, 0)!;
        var again = WorldGenerator.GenerateRegion(host.Content.WorldGen, host.Content.Objects, Preset, start, 0)!;
        Assert.Equal(a.Island.Hash(), again.Island.Hash());

        var size = host.Content.WorldGen.Presets[Preset].Neighbours.RegionGridCells!.Value;
        Assert.Equal((size, size), (a.Island.Map.WidthCells, a.Island.Map.DepthCells));
        Assert.Equal((start.Neighbours[0].X - (size / 2), start.Neighbours[0].Z - (size / 2)), (a.OffsetX, a.OffsetZ));
        Assert.Empty(a.Island.Neighbours); // no neighbours of its own
        Assert.Equal(Math.Max(1, (start.Neighbours[0].GroupSize + 1) / 2), a.Island.Starts.Select(s => s.Pair).Distinct().Count());
        Assert.False(a.Contains(0, 0)); // the start island's cells are not the region's

        Assert.Null(WorldGenerator.GenerateRegion(host.Content.WorldGen, host.Content.Objects, Preset, start, start.Neighbours.Count));
    }

    [Fact]
    public void TheStartIslandRunsTheSameWithAndWithoutAReachedRegionUntilTheCrossing()
    {
        // Review GWTL #52066: the same world with and without a reached region has the same state on the start island.
        var without = World(7);
        var with = World(7);
        without.World.Run(200);
        with.World.Run(200);
        Assert.Equal(without.World.StateHash(), with.World.StateHash());

        var who = with.Inhabitants.All.First().Id;
        Assert.True(with.ReachRegion(who, 0));
        Assert.NotEqual(without.World.StateHash(), with.World.StateHash()); // the region is world state from now on
        without.World.Run(200);
        with.World.Run(200);

        Assert.Equal(Inhabitants(without), Inhabitants(with));
        Assert.Equal(Objects(without), Objects(with));
        Assert.Equal(without.Map!.Occurrences, with.Map!.Occurrences);
        Assert.Contains(with.Inhabitants.All, i => i.Id == who);
    }

    [Fact]
    public void ARegionComesIntoBeingOnlyOnceAndOnlyWithinTheNewLandOfThePopulation()
    {
        var host = World(7);
        var who = host.Inhabitants.All.First().Id;
        var perInhabitant = host.Content.Population!.NewLand!.AreaPerInhabitantCells;
        var living = host.Inhabitants.All.Count();
        var size = (long)host.Content.WorldGen.Presets[Preset].Neighbours.RegionGridCells!.Value;
        var fits = (int)(living * perInhabitant / (size * size));

        var reached = 0;
        for (var index = 0; index < host.Map!.Island.Neighbours.Count; index++)
        {
            reached += host.ReachRegion(who, index) ? 1 : 0;
        }

        Assert.Equal(Math.Min(fits, host.Map.Island.Neighbours.Count), reached);
        Assert.True(host.Map.RegionCells <= living * perInhabitant);
        Assert.False(host.ReachRegion(who, 0)); // already there (or beyond the new land)
    }

    [Fact]
    public void AReachedRegionIsSavedLikeTheStartIslandAndFoundAfterLoading()
    {
        var host = World(7);
        Assert.True(host.ReachRegion(host.Inhabitants.All.First().Id, 0));
        var region = host.Map!.Regions.Single().Region;
        var place = new Position(((region.OffsetX + (region.Island.Map.WidthCells / 2)) * host.Map.CellSizeCm) / 100.0, ((region.OffsetZ + (region.Island.Map.DepthCells / 2)) * host.Map.CellSizeCm) / 100.0);
        Assert.Equal(region.Index, host.Map.RegionAt(place)!.Value.Region.Index);
        Assert.Null(host.Map.CellOf(place)); // the start island's map does not reach there

        var path = Path.Combine(Path.GetTempPath(), "gw-regions-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, ContractSerializer.Deserialize<Contracts.DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json"))), new MockDecisionPort(), "de"), SaveGameStore.Load(path));
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
            Assert.Equal(region.Island.Hash(), loaded.Map!.Regions.Single().Hash);
            Assert.True(loaded.Map.Reached(0));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static SimulationHost World(ulong seed) => SimulationHost.CreateGeneratedWorld(ContentDirectory, seed, new MockDecisionPort(), "de", Preset);

    private static List<string> Inhabitants(SimulationHost host) =>
        [.. host.Inhabitants.All.Select(i => FormattableString.Invariant($"{i.Id} {i.Position.X:F3} {i.Position.Z:F3} {string.Join(',', i.Needs.Select(n => $"{n.Key}={n.Value:F4}"))}"))];

    private static List<string> Objects(SimulationHost host) =>
        [.. host.Objects.All.Select(o => FormattableString.Invariant($"{o.Id} {o.TypeId} {o.Position.X:F3} {o.Position.Z:F3}"))];
}
