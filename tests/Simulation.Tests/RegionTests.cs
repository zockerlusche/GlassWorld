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
    public void ARegionIsAPureFunctionOfTheWorldAndItsIndexPlacedAtItsNeighbourIsland()
    {
        var host = World(7);
        var start = host.Map!.Island;
        Assert.NotEmpty(start.Neighbours);
        var a = WorldGenerator.GenerateRegion(host.Content.WorldGen, host.Content.Objects, Preset, start, 0)!;
        var again = WorldGenerator.GenerateRegion(host.Content.WorldGen, host.Content.Objects, Preset, start, 0)!;
        Assert.Equal(a.Island.Hash(), again.Island.Hash());

        var size = host.Content.WorldGen.Presets[Preset].Neighbours.RegionGridCells!.Value;
        Assert.Equal((size, size), (a.Island.Map.WidthCells, a.Island.Map.DepthCells));
        Assert.Equal(WorldGenerator.RegionOffset(start, size, 0), (a.OffsetX, a.OffsetZ)); // centred on its point unless that overlaps (GWTL #52134)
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

        Assert.Equal(Inhabitants(without), Inhabitants(with));
        Assert.Equal(Objects(without), Objects(with));

        // The crossing: from now on the region, its things and its group are world state.
        Assert.True(with.ReachRegion(with.Inhabitants.All.First().Id, 0));
        Assert.NotEqual(without.World.StateHash(), with.World.StateHash());
    }

    [Fact]
    public void ReachingBringsTheRegionsThingsAndItsSmallGroupOfStrangersWhoWalkOnTheirOwnIsland()
    {
        var host = World(7);
        var before = host.Inhabitants.All.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        var objectsBefore = host.Objects.All.Count();
        Assert.True(host.ReachRegion(host.Inhabitants.All.First().Id, 0));
        var region = host.Map!.Regions.Single().Region;

        var group = host.Inhabitants.All.Where(i => !before.Contains(i.Id)).ToList();
        Assert.Equal(host.Map.Island.Neighbours[0].GroupSize, group.Count);
        Assert.All(group, g => Assert.Equal(region.Index, host.Map.RegionAt(g.Position)!.Value.Region.Index));
        Assert.All(group, g => Assert.Empty(g.Met)); // strangers
        Assert.Single(group.Select(g => g.Group).Distinct());
        Assert.DoesNotContain(group, g => host.Inhabitants.All.Any(o => before.Contains(o.Id) && o.Group == g.Group));
        Assert.Equal(objectsBefore + region.Island.Objects.Count, host.Objects.All.Count());

        // A route keeps to the region's own grid; between the islands there is none.
        var a = group[0].Position;
        var target = host.Objects.All.Where(o => host.Map.RegionAt(o.Position) is not null)
            .Select(o => o.Position).FirstOrDefault(p => host.Map.Find(a, p).Status == PathStatus.Found);
        Assert.NotEqual(default, target);
        Assert.Equal(PathStatus.Unreachable, host.Map.Find(host.Inhabitants.All.First(i => before.Contains(i.Id)).Position, a).Status);
    }

    [Fact]
    public void ARegionComesIntoBeingOnlyOnceAndOnlyWithinTheNewLandOfThePopulation()
    {
        // Review GWTL #52275: the four start inhabitants' land is just enough for four - no new land for them.
        var four = World(7, 4);
        Assert.False(four.ReachRegion(four.Inhabitants.All.First().Id, 0));
        Assert.False(four.Map!.Reached(0));

        var host = World(7);
        var who = host.Inhabitants.All.First().Id;
        var perInhabitant = host.Content.Population!.NewLand!.AreaPerInhabitantCells;
        var size = (long)host.Content.WorldGen.Presets[Preset].Neighbours.RegionGridCells!.Value;
        var startCells = (long)host.Map!.Island.Map.WidthCells * host.Map.Island.Map.DepthCells;
        for (var index = 0; index < host.Map.Island.Neighbours.Count; index++)
        {
            // Allowed exactly while the land lived on (start island, reached regions) and this one stay within the living times the data's area.
            var allowed = startCells + host.Map.RegionCells + (size * size) <= host.Inhabitants.All.Count() * perInhabitant;
            Assert.Equal(allowed, host.ReachRegion(who, index));
            Assert.False(host.ReachRegion(who, index)); // never twice
        }

        Assert.True(host.Map.Reached(0)); // eight inhabitants reach one region as large as the start island (placeholder data)
    }

    [Fact]
    public void RegionMapsOverlapNeitherTheStartMapNorEachOther()
    {
        // Review GWTL #52134: no world position may lie on two grids - over all neighbours of many seeds.
        var host = World(7);
        var content = host.Content.WorldGen;
        var size = content.Presets[Preset].Neighbours.RegionGridCells!.Value;
        var checkedRegions = 0;
        for (var seed = 1UL; seed <= 12UL; seed++)
        {
            var start = WorldGenerator.Generate(content, host.Content.Objects, Preset, seed);
            var rects = Enumerable.Range(0, start.Neighbours.Count).Select(i => WorldGenerator.RegionOffset(start, size, i)).ToList();
            for (var i = 0; i < rects.Count; i++)
            {
                var (x, z) = rects[i];
                Assert.False(x < start.Map.WidthCells && 0 < x + size && z < start.Map.DepthCells && 0 < z + size, $"seed {seed} region {i} overlaps the start map");
                for (var j = 0; j < i; j++)
                {
                    var (ox, oz) = rects[j];
                    Assert.False(x < ox + size && ox < x + size && z < oz + size && oz < z + size, $"seed {seed} regions {j} and {i} overlap");
                }

                checkedRegions++;
            }
        }

        Assert.True(checkedRegions > 0);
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

    // Eight inhabitants (review GWTL #52275): with the placeholder data a population that has grown beyond its start island's land.
    private static SimulationHost World(ulong seed, int inhabitants = 8) => SimulationHost.CreateGeneratedWorld(ContentDirectory, seed, new MockDecisionPort(), "de", Preset, inhabitants: inhabitants);

    private static List<string> Inhabitants(SimulationHost host) =>
        [.. host.Inhabitants.All.Select(i => FormattableString.Invariant($"{i.Id} {i.Position.X:F3} {i.Position.Z:F3} {string.Join(',', i.Needs.Select(n => $"{n.Key}={n.Value:F4}"))}"))];

    private static List<string> Objects(SimulationHost host) =>
        [.. host.Objects.All.Select(o => FormattableString.Invariant($"{o.Id} {o.TypeId} {o.Position.X:F3} {o.Position.Z:F3}"))];
}
