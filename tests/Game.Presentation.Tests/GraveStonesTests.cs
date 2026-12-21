using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;

namespace GlassWorld.Presentation.Tests;

/// <summary>A1394 part 6a (B9 R28, A3160): the stones at a grave are drawn from the core's count.</summary>
public sealed class GraveStonesTests
{
    [Fact]
    public void EachCountedStoneLiesInTheRingAndTheRingHoldsOnlyItsPlaces()
    {
        Assert.Empty(GraveStones.Places(0, 12, 1.0, 5, 7));
        var three = GraveStones.Places(3, 12, 1.0, 5, 7);
        Assert.Equal(3, three.Count);
        Assert.All(three, s => Assert.Equal(1.0, Math.Sqrt(((s.X - 5) * (s.X - 5)) + ((s.Z - 7) * (s.Z - 7))), 6));
        Assert.Equal(3, three.Select(s => (Math.Round(s.X, 3), Math.Round(s.Z, 3))).Distinct().Count());
        Assert.Equal(12, GraveStones.Places(40, 12, 1.0, 0, 0).Count);
    }

    [Fact]
    public void AnotherStoneKeepsTheStonesThatLayThereAlready()
    {
        var before = GraveStones.Places(4, 12, 1.1, 2, 3);
        var after = GraveStones.Places(5, 12, 1.1, 2, 3);
        Assert.Equal(before, after.Take(4));
    }

    [Fact]
    public void TheDataNameAStoneVisualThatExists()
    {
        var looks = ContractSerializer.Deserialize<LookObjects>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "look", "objects.json")));
        var stones = Assert.IsType<LookGraveStones>(looks.GraveStones);
        Assert.Contains(looks.Visuals, v => v.Id == stones.Visual);
        Assert.True(stones.RingM > 0.75, "the stones lie around the mound, not on it");
    }
}
