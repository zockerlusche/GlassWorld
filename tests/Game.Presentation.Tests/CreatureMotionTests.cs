using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.View;

namespace GlassWorld.Presentation.Tests;

/// <summary>
/// A2805 PR4: the single animals on the screen glide between the core's cell steps, quicker when they move away from someone,
/// fade in where they appear and fade out where they go - never a sudden pop, never a visible death (B2536).
/// </summary>
public sealed class CreatureMotionTests
{
    private static readonly string Content = Path.Combine(TestPaths.Root, "content");

    private static readonly LookCreatures Look = new()
    {
        ContractVersion = "0.2",
        FadeS = 1,
        MoveS = 2,
        FleeMoveS = 0.5,
        Species = [new CreatureLook { Id = "deer", Color = "#9a6b43", LengthM = 1.3, HeightM = 0.9, YoungDays = 60, YoungScale = 0.5 }],
    };

    private static CreatureSnapshot Deer(double x, double z, bool fleeing = false, long age = 100) => new("cre-000001", "deer", new Position(x, z), fleeing, age);

    [Fact]
    public void ANewAnimalFadesInAndGlidesToItsNextCell()
    {
        var motion = new CreatureMotion(Look);
        motion.Update([Deer(10, 10)], 0);
        Assert.Equal(0, motion.Frame(0).Single().Scale, 3);
        Assert.Equal(0.5, motion.Frame(0.5).Single().Scale, 3);
        Assert.Equal(1, motion.Frame(1).Single().Scale, 3);

        motion.Update([Deer(12, 10)], 1);
        var half = motion.Frame(2).Single();
        Assert.Equal(11, half.X, 3); // halfway after half its move_s (eased, symmetric)
        Assert.Equal(Math.PI / 2, half.Yaw, 3); // facing east, where it goes
        Assert.Equal(12, motion.Frame(3).Single().X, 3);
    }

    [Fact]
    public void AnAnimalMovingAwayFromSomeoneIsQuicker()
    {
        var motion = new CreatureMotion(Look);
        motion.Update([Deer(10, 10)], 0);
        motion.Update([Deer(10, 14, fleeing: true)], 5);
        Assert.Equal(14, motion.Frame(5.5).Single().Z, 3); // flee_move_s 0.5 instead of 2
    }

    [Fact]
    public void AnAnimalThatGoesFadesOutWhereItIsAndIsThenForgotten()
    {
        var motion = new CreatureMotion(Look);
        motion.Update([Deer(10, 10)], 0);
        motion.Update([], 3);
        var fading = motion.Frame(3.5).Single();
        Assert.Equal((10.0, 10.0), (fading.X, fading.Z));
        Assert.Equal(0.5, fading.Scale, 3);
        Assert.Empty(motion.Frame(4.1));
    }

    [Fact]
    public void AYoungAnimalIsSmallerAndAPausedClockHoldsEverything()
    {
        var motion = new CreatureMotion(Look);
        motion.Update([Deer(10, 10, age: 5)], 0);
        Assert.Equal(0.5, motion.Frame(2).Single().Scale, 3);
        motion.Update([Deer(14, 10, age: 5)], 2);
        Assert.Equal(motion.Frame(2.5), motion.Frame(2.5)); // the same moment draws the same
    }

    [Fact]
    public void TheShippedLooksNameEverySpeciesOfTheCore()
    {
        var looks = ContractSerializer.Deserialize<LookCreatures>(File.ReadAllText(Path.Combine(Content, "look", "creatures.json")));
        var core = ContractSerializer.Deserialize<NatureCreatures>(File.ReadAllText(Path.Combine(Content, "nature", "creatures.json")));
        Assert.Equal(core.Species.Select(s => s.Id).Order(StringComparer.Ordinal), looks.Species.Select(s => s.Id).Order(StringComparer.Ordinal));
    }
}
