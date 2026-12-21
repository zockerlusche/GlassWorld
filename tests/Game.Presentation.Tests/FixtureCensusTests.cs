using GlassWorld.Presentation.World;

namespace GlassWorld.Presentation.Tests;

/// <summary>A1394 part 8 (Spec 34 A13): what the smoke fixture holds is counted from the core's births.</summary>
public sealed class FixtureCensusTests
{
    [Fact]
    public void ThreeGenerationsAreAGrandchildItsParentAndAGrandparent()
    {
        Assert.Equal(1, FixtureCensus.Generations([]));
        Assert.Equal(2, FixtureCensus.Generations([("c", "a", "b")]));
        Assert.Equal(3, FixtureCensus.Generations([("c", "a", "b"), ("e", "c", "d")]));
        Assert.Equal(3, FixtureCensus.Generations([("e", "c", "d"), ("c", "a", "b"), ("f", "c", "d")]));
    }

    [Fact]
    public void ALoopInBrokenDataCountsOnceAndDoesNotHang()
    {
        Assert.InRange(FixtureCensus.Generations([("a", "b", "b"), ("b", "a", "a")]), 2, 3);
    }

    [Fact]
    public void TheMarkerLineNamesEveryPiece() =>
        Assert.Equal(
            "FIXTURE_OK source=core frames=600 generations=3 graves=1 babies=1 boats=1 settlements=2 faulted=False",
            FixtureCensus.Line("core", 600, new FixtureCount(3, 1, 1, 1, 2), faulted: false));
}
