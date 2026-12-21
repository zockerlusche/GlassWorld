using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Presentation.Tests;

/// <summary>A1524: a close view aims at the thing of its object type nearest its target, so it finds the thing on every world.</summary>
public sealed class ShotTargetTests
{
    private static T Read<T>(params string[] path)
        where T : class => ContractSerializer.Deserialize<T>(File.ReadAllText(Path.Combine([TestPaths.Root, "content", .. path])));

    [Fact]
    public void TheNearestThingOfTheTypeOnEqualDistanceTheSmallerId()
    {
        WorldObject[] things =
        [
            new("b", "apple", new Position(10, 10)),
            new("a", "apple", new Position(14, 10)),
            new("c", "shell", new Position(12, 10)),
            new("d", "apple", new Position(30, 30)),
        ];
        Assert.Equal(new Position(10, 10), ShotTarget.Nearest(things, "apple", 11, 10));
        Assert.Equal(new Position(14, 10), ShotTarget.Nearest(things, "apple", 12, 10)); // both 2 away: "a" before "b"
        Assert.Equal(new Position(12, 10), ShotTarget.Nearest(things, "shell", 0, 0));
        Assert.Null(ShotTarget.Nearest(things, "pyrite", 0, 0));
    }

    [Fact]
    public void EveryCloseViewNamesAThingTheShotWorldHas()
    {
        // The close set is shot on seed 7 (the window script); every point names its thing, and that world holds it.
        var shots = Read<LookShots>("look", "shots_close.json");
        var host = SimulationHost.CreateGeneratedWorld(Path.Combine(TestPaths.Root, "content"), 7, new MockDecisionPort(), "de", "start_island");
        var types = host.Objects.All.Select(o => o.TypeId).ToHashSet(StringComparer.Ordinal);
        Assert.All(shots.Points, p => Assert.Equal(p.Id, "close_" + p.ObjectType));
        Assert.All(shots.Points, p => Assert.Contains(p.ObjectType!, types));
    }
}
