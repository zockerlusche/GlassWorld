using System.Collections.Frozen;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.View;

namespace GlassWorld.Presentation.Tests;

/// <summary>A3352: what lies in a container is not shown as a thing of its own beside it.</summary>
public sealed class InContainersTests
{
    private static readonly Position Here = new(3, 4);

    [Fact]
    public void TheWaterInAHeldAndInAStandingJugIsInsideTheJugsThemselvesAreNot()
    {
        var holder = Somebody() with { Held = "obj-held", Carried = ["obj-water1"] };
        WorldObject[] things =
        [
            new("obj-held", "shell", Here),
            new("obj-water1", "scooped_water", Here),
            new("obj-standing", "shell", Here),
            new WorldObject("obj-water2", "scooped_water", Here) with { In = "obj-standing" },
            new("obj-stone", "flint", Here),
        ];
        Assert.Equal(["obj-water1", "obj-water2"], InContainers.Ids([holder], things).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void WhatWasTakenOutIsShownAgain()
    {
        var inside = new WorldObject("obj-water", "scooped_water", Here) with { In = "obj-standing" };
        Assert.Single(InContainers.Ids([Somebody()], [inside]));
        Assert.Empty(InContainers.Ids([Somebody()], [inside with { In = null }]));
    }

    private static InhabitantSnapshot Somebody() =>
        new("inh-000001", "female", Here, FrozenDictionary<string, double>.Empty, FrozenDictionary<string, double>.Empty, FrozenDictionary<string, double>.Empty, 1, false, null, null, []);
}
