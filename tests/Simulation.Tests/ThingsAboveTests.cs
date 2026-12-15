using GlassWorld.Simulation.Decisions;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// D1105 H2 (A1723, B2738/B2741): things up high come only from nature - an apple hangs in its tree's crown at its
/// own height (seeded from its id) and falls with a chance per day; fallen it lies on the ground. The decider sees
/// the height (above_m); whether it can be reached is the core's later step (H3).
/// </summary>
public sealed class ThingsAboveTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void ApplesHangInTheCrownEachAtItsOwnHeight()
    {
        var host = Island();
        var map = host.Map!;
        var (min, max, _, plants) = map.Hangs["apple"];
        var plant = Assert.Single(plants.Values);
        var hanging = host.Objects.All.Where(o => o.TypeId == "apple" && map.GrowsInPlace(o.Id)).ToList();
        Assert.NotEmpty(hanging);
        var heights = hanging.Select(o => map.AboveCm(o.Id)).ToList();
        Assert.All(heights, h => Assert.InRange(h, plant * min / 1000, plant * max / 1000));
        Assert.True(heights.Distinct().Count() > 1 || heights.Count == 1, "each apple at its own height");
        Assert.Equal(heights, hanging.Select(o => map.AboveCm(o.Id)).ToList());

        // Things on the ground stay at 0 (berries on bushes, stones).
        Assert.All(host.Objects.All.Where(o => o.TypeId == "fieldstone"), o => Assert.Equal(0, map.AboveCm(o.Id)));
    }

    [Fact]
    public void ApplesFallOverTheDaysAndLieOnTheGround()
    {
        var host = Island();
        var map = host.Map!;
        var apples = host.Objects.All.Where(o => o.TypeId == "apple" && map.GrowsInPlace(o.Id)).Select(o => o.Id).ToList();
        host.World.Run(4 * host.World.Calendar.TicksPerDay);

        var fallen = apples.Where(id => host.Objects.TryGet(id, out _) && !map.GrowsInPlace(id) && host.Objects.HeldBy(id) is null).ToList();
        Assert.NotEmpty(fallen);
        Assert.All(fallen, id => Assert.Equal(0, map.AboveCm(id)));
    }

    [Fact]
    public void TheDeciderSeesHowHighAThingHangs()
    {
        var host = Island();
        var apple = host.Objects.All.First(o => o.TypeId == "apple" && host.Map!.GrowsInPlace(o.Id));
        Assert.True(host.Decisions.AboveCm!(apple.Id) > 0);
    }

    [Fact]
    public void AnEggInTheReedsStaysOnTheGroundAnEggInATreeHangsInItsCrownAndBothGrowBack()
    {
        // A2804 (GWTL #48326/#48335, D1105 section 4b): eggs grow on any plant birds may nest in (nest_possible) - the reed
        // has no crown height, so its egg lies on the ground as before; in a tree the egg hangs at that tree's height.
        // The water rules may use bank trees as well, so the first of a few fixed seeds with both kinds is taken.
        var host = new ulong[] { 23, 1, 7, 2026 }.Select(Island).First(h => h.Objects.All.Any(o => o.TypeId == "egg" && h.Map!.PlantOf(o)?.TypeId == "reed")
            && h.Objects.All.Any(o => o.TypeId == "egg" && h.Map!.PlantOf(o) is { } p && p.TypeId != "reed"));
        var map = host.Map!;
        var content = host.Content;
        var (min, max, falls, heights) = map.Hangs["egg"];
        Assert.Equal(0, falls);
        var eggs = host.Objects.All.Where(o => o.TypeId == "egg" && map.GrowsInPlace(o.Id)).ToList();
        var inReeds = eggs.Where(o => map.PlantOf(o)?.TypeId == "reed").ToList();
        var inTrees = eggs.Where(o => map.PlantOf(o) is { } p && p.TypeId != "reed").ToList();
        Assert.NotEmpty(inReeds);
        Assert.NotEmpty(inTrees);
        Assert.All(inReeds, o => Assert.Equal(0, map.AboveCm(o.Id)));
        Assert.All(inTrees, o =>
        {
            var tree = map.PlantOf(o)!;
            Assert.True(content.Objects.Params(tree.TypeId).NestPossible == true, tree.TypeId);
            var height = heights[tree.TypeId];
            Assert.InRange(map.AboveCm(o.Id), (height * min / 1000) + 1, height * max / 1000);
        });

        // Both are places that grow back (through the nesting group of the nature takt, from the animal stock).
        Assert.All(eggs, o => Assert.True(map.GrowsInPlace(o.Id)));
    }

    private static SimulationHost Island() => Island(23);

    private static SimulationHost Island(ulong seed)
    {
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, seed, new MockDecisionPort(), "de", "start_island");
        host.World.Run(1);
        return host;
    }
}
