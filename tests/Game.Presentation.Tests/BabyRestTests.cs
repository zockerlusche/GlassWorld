using System.Collections.Frozen;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.View;

namespace GlassWorld.Presentation.Tests;

/// <summary>A1394 part 5 (B9 R28, A3157): a little child is shown where the core says it rests.</summary>
public sealed class BabyRestTests
{
    private static readonly string[] CradleStages = [.. ContractSerializer.Deserialize<FamilySettings>(
        File.ReadAllText(Path.Combine(TestPaths.Root, "content", "family", "settings.json"))).Child!.CradleStages!];

    [Fact]
    public void ABabyInItsCradleLiesThereNotWhereItsPositionIs()
    {
        var baby = Child("baby", at: new Position(10.4, 20)) with { Cradle = "obj-cradle" };
        var rest = BabyRest.For(baby, CradleStages, [baby], [new WorldObject("obj-cradle", "cradle", new Position(10, 20))]);
        Assert.Equal(new BabyRestPlace(BabyRestKind.Cradle, 10, 20), rest);
    }

    [Fact]
    public void CarriedWinsOverTheCradleAndTheChildLiesOnItsCarrier()
    {
        var parent = Child("adult", "inh-000001", new Position(-40, 5));
        var baby = Child("baby") with { Cradle = "obj-cradle", CarriedBy = "inh-000001" };
        var rest = BabyRest.For(baby, CradleStages, [parent, baby], [new WorldObject("obj-cradle", "cradle", new Position(10, 20))]);
        Assert.Equal(new BabyRestPlace(BabyRestKind.Carried, -40, 5, "inh-000001"), rest);
    }

    [Fact]
    public void WithoutCradleOrCarrierABabyLiesWhereItIsAndOthersAreShownAsTheyAre()
    {
        // GWTL #52962: the cradle gone or the child away from it - it lies where it is.
        var baby = Child("baby", at: new Position(3, 4)) with { Cradle = "obj-gone" };
        Assert.Equal(new BabyRestPlace(BabyRestKind.Here, 3, 4), BabyRest.For(baby, CradleStages, [baby], []));

        Assert.Contains("baby", CradleStages);
        Assert.DoesNotContain("toddler", CradleStages);
        var toddler = Child("toddler");
        Assert.Equal(BabyRestKind.None, BabyRest.For(toddler, CradleStages, [toddler], []).Kind); // it walks
        var carriedToddler = toddler with { CarriedBy = "inh-000001" };
        var parent = Child("adult", "inh-000001");
        Assert.Equal(BabyRestKind.Carried, BabyRest.For(carriedToddler, CradleStages, [parent, carriedToddler], []).Kind);
    }

    [Fact]
    public void TheFigureDataSaysHowAResterLies()
    {
        var figures = ContractSerializer.Deserialize<LookFigures>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "look", "figures.json")));
        var library = ContractSerializer.Deserialize<AnimationLibrary>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "animation", "library.json")));
        var rest = Assert.IsType<FigureCradleRest>(figures.CradleRest);
        var clip = new AnimationChooser(library).ForAction(rest.Action);
        Assert.False(clip.FellBack);
        Assert.Contains(clip.ClipId, figures.Lying.Clips); // the child lies, not stands
        // A3213 (F5829 = A, GWTL #54248): a child lying where it is lies on the ground itself - no blanket, no pad (a drawn one
        // reads as a made thing); it wears its clothes like everyone (GWTL #53057).
        Assert.DoesNotContain("blanket", File.ReadAllText(Path.Combine(TestPaths.Root, "content", "look", "figures.json")), StringComparison.Ordinal);
    }

    private static InhabitantSnapshot Child(string stage, string id = "inh-000009", Position? at = null) =>
        new(id, "female", at ?? new Position(0, 0), FrozenDictionary<string, double>.Empty, FrozenDictionary<string, double>.Empty, FrozenDictionary<string, double>.Empty, 1, false, null, null, [])
        {
            LifeStage = stage,
        };
}
