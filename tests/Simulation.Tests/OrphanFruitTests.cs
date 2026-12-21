using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3184 (follow-up to A1503, GWTL #53674): a fruit grows only at its plant. When the plant goes (the nest reed picked
/// up, a bush gone), the fruit falls from its place within the hour and lies loose - it ages and can be found, nothing
/// vanishes; its place grows again only once a plant of its kind stands in reach. The plants and reaches come from the
/// spawn data (grows_on).
/// </summary>
public sealed class OrphanFruitTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly ITestOutputHelper _output;

    public OrphanFruitTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void EveryRuleOfAThingCountsAndOnTheNewIslandEveryGrowingFruitHasItsPlant()
    {
        var host = Island(7);
        var map = host.Map!;

        // A feather grows under conifers and under broad-leaved trees (two rules): both kinds of plant count.
        var feather = Assert.Single(map.PlantRules["feather"]);
        Assert.Contains("conifer_tree", feather.Plants);
        Assert.Contains("deciduous_tree", feather.Plants);
        Assert.Contains("reed", map.PlantRules["egg"].SelectMany(r => r.Plants));
        Assert.DoesNotContain("berry_bush", map.PlantRules.Keys);

        var growing = map.Occurrences.Where(o => o.GoneSinceTick is null && map.PlantRules.ContainsKey(o.TypeId)).ToList();
        Assert.NotEmpty(growing);

        // GWTL #53674: how many checks an hour brings on the large island (only growing things bound to a plant).
        _output.WriteLine($"A3184 checks per hour, seed 7: {growing.Count} of {map.Occurrences.Count} places, objects {host.Objects.All.Count()}");
        Assert.All(growing, o => Assert.True(map.HasPlant(o.TypeId, o.X, o.Z), $"{o.TypeId} {o.ObjectId} at {o.X},{o.Z}"));
    }

    [Fact]
    public void OnAReachedNeighbourIslandEveryGrowingFruitHasItsPlantAndStaysAtItsPlace()
    {
        // A3184 (CI, L11457): the places of a reached region lie beyond the start island's cells, in the one grid all islands share -
        // the plants there count too, so its fruits stay (the first version let every one of them fall and never grow again).
        // Eight inhabitants, as RegionLifeTests: the population reaches new land only when it outgrows the start island (new_land).
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 7, new SilentPort(), "de", "start_island", inhabitants: 8);
        host.World.Run(1);
        var map = host.Map!;
        var before = map.Occurrences.Select(o => o.ObjectId).ToHashSet(StringComparer.Ordinal);
        Assert.True(host.ReachRegion(host.Inhabitants.All.First().Id, 0));
        var region = map.Occurrences.Where(o => !before.Contains(o.ObjectId) && o.GoneSinceTick is null && map.PlantRules.ContainsKey(o.TypeId)).ToList();
        Assert.NotEmpty(region);
        Assert.All(region, o => Assert.True(map.HasPlant(o.TypeId, o.X, o.Z), $"{o.TypeId} {o.ObjectId} at {o.X},{o.Z}"));

        RunToNextHour(host);
        Assert.All(region.Where(o => host.Objects.TryGet(o.ObjectId, out _) && host.Objects.HeldBy(o.ObjectId) is null && !map.Hangs.ContainsKey(o.TypeId)),
            o => Assert.True(map.GrowsInPlace(o.ObjectId), $"{o.TypeId} {o.ObjectId} fell"));
    }

    [Fact]
    public void AnEggWhoseReedIsPickedUpFallsWithinTheHourLiesLooseAndItsPlaceWaitsForAPlant()
    {
        var host = Island(7);
        var map = host.Map!;
        var egg = Orphan(host, "egg", out var plants);
        var place = map.Occurrences.Single(o => o.ObjectId == egg.Id);

        // The reed is taken (held, like a pick_up): it no longer stands at the nest.
        foreach (var plant in plants)
        {
            host.Objects.SetHeld(plant.Id, "inh-000001");
        }

        Assert.True(map.GrowsInPlace(egg.Id));
        var left = new List<(string Id, long Tick)>();
        map.LeftPlace += (id, tick) => left.Add((id, tick));
        RunToNextHour(host);

        Assert.True(host.Objects.TryGet(egg.Id, out _), "the egg is still there");
        Assert.False(map.GrowsInPlace(egg.Id));
        Assert.Equal(0, map.AboveCm(egg.Id));
        Assert.Contains(left, l => l.Id == egg.Id);
        Assert.NotNull(map.Occurrences.Single(o => o.X == place.X && o.Z == place.Z && o.TypeId == "egg" && o.ObjectId == egg.Id).GoneSinceTick);

        // Long past its regrow time no new egg grows at the empty nest.
        host.World.Run(host.World.Calendar.TicksPerDay * 5);
        var now = map.Occurrences.Single(o => o.X == place.X && o.Z == place.Z && o.TypeId == "egg");
        Assert.Equal(egg.Id, now.ObjectId);
        Assert.NotNull(now.GoneSinceTick);
        Assert.False(map.HasPlant("egg", place.X, place.Z));
    }

    [Fact]
    public void ABerryWhoseBushIsGoneFallsAndGrowsAgainOnceABushStandsThere()
    {
        var host = Island(7);
        var map = host.Map!;
        var berry = Orphan(host, "red_berry", out var plants);
        var place = map.Occurrences.Single(o => o.ObjectId == berry.Id);
        var stood = plants.Select(p => (p.TypeId, p.Position)).ToList();
        foreach (var plant in plants)
        {
            host.Objects.Remove(plant.Id);
        }

        RunToNextHour(host);
        Assert.False(map.GrowsInPlace(berry.Id));
        host.World.Run(host.World.Calendar.TicksPerDay * 5);
        Assert.Equal(berry.Id, map.Occurrences.Single(o => o.X == place.X && o.Z == place.Z && o.TypeId == "red_berry").ObjectId);

        // The bush stands again: the place grows a new berry (its regrow time is long past).
        foreach (var (type, at) in stood)
        {
            host.Objects.Spawn(type, at);
        }

        Assert.True(map.HasPlant("red_berry", place.X, place.Z));
        host.World.Run(host.World.Calendar.TicksPerDay * 10);
        var grown = map.Occurrences.Single(o => o.X == place.X && o.Z == place.Z && o.TypeId == "red_berry");
        Assert.NotEqual(berry.Id, grown.ObjectId);
        Assert.True(map.GrowsInPlace(grown.ObjectId) || grown.GoneSinceTick is not null);
    }

    [Fact]
    public void AFallenFruitIsTheSameAfterSavingAndLoading()
    {
        var host = Island(7);
        var map = host.Map!;
        var egg = Orphan(host, "egg", out var plants);
        foreach (var plant in plants)
        {
            host.Objects.Remove(plant.Id);
        }

        RunToNextHour(host);
        Assert.False(map.GrowsInPlace(egg.Id));

        var content = ContentSet.Load(ContentDirectory);
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var path = Path.Combine(Path.GetTempPath(), "gw-orphan-fruit-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var loaded = StateCodec.Restore(new SimulationHostFactory(content, settings, new SilentPort(), "de"), SaveGameStore.Load(path));
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
            Assert.False(loaded.Map!.GrowsInPlace(egg.Id));

            host.World.Run(host.World.Calendar.TicksPerDay);
            loaded.World.Run(loaded.World.Calendar.TicksPerDay);
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static SimulationHost Island(ulong seed)
    {
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, seed, new SilentPort(), "de", "start_island");
        host.World.Run(1);
        return host;
    }

    private static void RunToNextHour(SimulationHost host)
    {
        var hour = host.World.Calendar.Settings.TicksPerHour;
        host.World.Run(hour - (host.World.Tick % hour) + 1);
    }

    // A growing thing of the type far from every inhabitant (nobody picks it meanwhile), with the plants that keep it.
    private static WorldObject Orphan(SimulationHost host, string typeId, out List<WorldObject> plants)
    {
        var map = host.Map!;
        var people = host.Inhabitants.All.Select(i => i.Position).ToList();
        var place = map.Occurrences
            .Where(o => o.TypeId == typeId && o.GoneSinceTick is null && map.GrowsInPlace(o.ObjectId))
            .OrderByDescending(o => people.Min(p => Math.Abs(p.X - map.CentreOf(o.X, o.Z).X) + Math.Abs(p.Z - map.CentreOf(o.X, o.Z).Z)))
            .ThenBy(o => o.ObjectId, StringComparer.Ordinal)
            .First();
        var rules = map.PlantRules[typeId];
        plants = [.. host.Objects.All.Where(p => rules.Any(r => r.Plants.Contains(p.TypeId) && map.CellOf(p.Position) is { } c
            && Math.Abs(c.X - place.X) <= r.WithinCells && Math.Abs(c.Z - place.Z) <= r.WithinCells))];
        Assert.NotEmpty(plants);
        Assert.True(host.Objects.TryGet(place.ObjectId, out var thing));
        return thing!;
    }

    /// <summary>A decider that never answers.</summary>
    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
