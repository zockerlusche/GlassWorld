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
        OutlineWidthM = 0.02,
        Species = [new CreatureLook { Id = "deer", Color = "#9a6b43", LengthM = 1.3, HeightM = 0.9, YoungDays = 60, YoungScale = 0.5 }],
    };

    private static CreatureSnapshot Deer(double x, double z, bool fleeing = false, long age = 100, string? keptBy = null) =>
        new("cre-000001", "deer", new Position(x, z), fleeing, age, keptBy);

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

    [Fact]
    public void AKeptAnimalWearsItsBandOnlyWhileSomeoneKeepsIt()
    {
        // A2806 PR4: kept_by of the core reaches the screen; the band is a piece of the animal, no floating symbol.
        var motion = new CreatureMotion(Look);
        motion.Update([Deer(10, 10)], 0);
        Assert.False(motion.Frame(1).Single().Kept);
        motion.Update([Deer(10, 10, keptBy: "inh-000001")], 1);
        Assert.True(motion.Frame(2).Single().Kept);
        motion.Update([Deer(12, 10, keptBy: null)], 2);
        Assert.False(motion.Frame(3).Single().Kept);
    }

    [Fact]
    public void EverySpeciesIsDrawnFromPiecesAndOnlyTheTameableWearABand()
    {
        // A3125: the wild animals too - no placeholder box is left; a wild animal is never kept, so it has no band.
        var looks = ContractSerializer.Deserialize<LookCreatures>(File.ReadAllText(Path.Combine(Content, "look", "creatures.json")));
        var core = ContractSerializer.Deserialize<NatureCreatures>(File.ReadAllText(Path.Combine(Content, "nature", "creatures.json")));
        foreach (var species in core.Species)
        {
            var look = looks.Species.Single(s => s.Id == species.Id);
            Assert.True(look.Parts is { Count: > 1 }, $"{species.Id}: drawn from pieces");
            Assert.Equal(species.Tameable == true, look.KeptMark is not null);
            Assert.All(look.Parts!, part =>
            {
                Assert.InRange(Math.Abs(part.AtM.ElementAt(0)), 0, look.LengthM / 2);
                Assert.InRange(part.AtM.ElementAt(1), 0, look.HeightM * 1.5);
                Assert.InRange(Math.Abs(part.AtM.ElementAt(2)), 0, look.LengthM * 0.6);
            });
        }
    }

    [Fact]
    public void EveryTameableSpeciesIsDrawnFromPiecesWithAColouredBandInsideItsSize()
    {
        var looks = ContractSerializer.Deserialize<LookCreatures>(File.ReadAllText(Path.Combine(Content, "look", "creatures.json")));
        var core = ContractSerializer.Deserialize<NatureCreatures>(File.ReadAllText(Path.Combine(Content, "nature", "creatures.json")));
        var tameable = core.Species.Where(s => s.Tameable == true).Select(s => s.Id).ToList();
        Assert.NotEmpty(tameable);
        Assert.True(looks.OutlineWidthM > 0, "the pieces carry the ink outline like plants and stones (TH144)");
        foreach (var id in tameable)
        {
            var look = looks.Species.Single(s => s.Id == id);
            Assert.True(look.Parts is { Count: > 1 }, $"{id}: drawn from pieces, not the placeholder box");
            Assert.True(look.KeptMark?.Color is not null, $"{id}: a kept animal wears a coloured band");
            foreach (var part in look.Parts!.Append(look.KeptMark!))
            {
                // Every piece within the animal's measures (the head may rise above the back).
                Assert.InRange(Math.Abs(part.AtM.ElementAt(0)), 0, look.LengthM / 2);
                Assert.InRange(part.AtM.ElementAt(1), 0, look.HeightM * 1.5);
                Assert.InRange(Math.Abs(part.AtM.ElementAt(2)), 0, look.LengthM * 0.6);
                Assert.All(part.SizeM, s => Assert.InRange(s, 0.001, look.LengthM));
            }
        }
    }
}
