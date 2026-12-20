using GlassWorld.Contracts;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation.Inhabitants;

namespace GlassWorld.Presentation.Tests;

/// <summary>
/// A1394 (B9 R28, GWTL #52878): a figure is built again only when its appearance changed (a new life stage), calmly -
/// out of sight at once, in sight after the wait with a soft change of size.
/// </summary>
public sealed class FigureRebuildTests
{
    private static readonly FigureStageChange Change = new() { OffCameraWaitS = 20, GrowS = 3 };

    private static Appearance Child() => new(
        170, 500, "#c8a080", "short", "#3a2a20", "tunic", "#80a060", "#604020", "child",
        new SortedDictionary<string, double>(StringComparer.Ordinal), 1.0);

    [Fact]
    public void TheSameAppearanceNeverRebuildsAlsoAsANewRecord()
    {
        var watch = new FigureRebuild(Change);
        watch.Built("a", Child());

        Assert.Equal(FigureSwap.None, watch.Decide("a", Child(), inSight: false, nowS: 0));
        Assert.Equal(FigureSwap.None, watch.Decide("a", Child(), inSight: true, nowS: 999));
    }

    [Fact]
    public void ANewLifeStageRebuildsAtOnceOutOfSight()
    {
        var watch = new FigureRebuild(Change);
        watch.Built("a", Child());

        Assert.Equal(FigureSwap.Now, watch.Decide("a", Child() with { AgeStage = "youth" }, inSight: false, nowS: 5));
    }

    [Fact]
    public void InSightTheNewShapeWaitsThenGrowsSoftly()
    {
        var watch = new FigureRebuild(Change);
        watch.Built("a", Child());
        var youth = Child() with { AgeStage = "youth" };

        Assert.Equal(FigureSwap.None, watch.Decide("a", youth, inSight: true, nowS: 100));
        Assert.Equal(FigureSwap.None, watch.Decide("a", youth, inSight: true, nowS: 119.9));
        Assert.Equal(FigureSwap.Grow, watch.Decide("a", youth, inSight: true, nowS: 120));

        // A moment out of sight before the wait is over: at once, nobody sees it.
        var other = new FigureRebuild(Change);
        other.Built("a", Child());
        Assert.Equal(FigureSwap.None, other.Decide("a", youth, inSight: true, nowS: 0));
        Assert.Equal(FigureSwap.Now, other.Decide("a", youth, inSight: false, nowS: 1));
    }

    [Fact]
    public void AfterTheRebuildTheFigureIsQuietAgain()
    {
        var watch = new FigureRebuild(Change);
        watch.Built("a", Child());
        var youth = Child() with { AgeStage = "youth" };
        Assert.Equal(FigureSwap.Now, watch.Decide("a", youth, inSight: false, nowS: 0));

        watch.Built("a", youth); // the presenter built the new shape
        Assert.Equal(FigureSwap.None, watch.Decide("a", youth, inSight: false, nowS: 1));
    }

    [Fact]
    public void GreyHairOrNewProportionsAreANewShapeToo()
    {
        var watch = new FigureRebuild(Change);
        watch.Built("a", Child());

        Assert.Equal(FigureSwap.Now, watch.Decide("a", Child() with { HairColor = "#c0c0c0" }, inSight: false, nowS: 0));
        var shaped = Child() with { Shapes = new SortedDictionary<string, double>(StringComparer.Ordinal) { ["waist"] = 0.5 } };
        Assert.Equal(FigureSwap.Now, watch.Decide("a", shaped, inSight: false, nowS: 0));
    }

    [Fact]
    public void UnknownOrForgottenFiguresAreLeftToTheRoster()
    {
        var watch = new FigureRebuild(Change);
        Assert.Equal(FigureSwap.None, watch.Decide("new", Child(), inSight: false, nowS: 0));

        watch.Built("a", Child());
        watch.Forget("a");
        Assert.Equal(FigureSwap.None, watch.Decide("a", Child() with { AgeStage = "youth" }, inSight: false, nowS: 0));
    }

    [Fact]
    public void WithoutStageChangeDataTheNewShapeComesAtOnce()
    {
        var watch = new FigureRebuild(null);
        watch.Built("a", Child());

        Assert.Equal(FigureSwap.Now, watch.Decide("a", Child() with { AgeStage = "youth" }, inSight: true, nowS: 0));
    }

    [Fact]
    public void TheNewShapeStartsAtTheOldHeight()
    {
        Assert.Equal(0.6 / 0.85, FigureRebuild.GrowFrom(0.6, 0.85), 6);
        Assert.Equal(1, FigureRebuild.GrowFrom(0, 0.85));
    }

    [Fact]
    public void TheShippedFigureLookChangesCalmly()
    {
        var figures = GlassWorld.Contracts.Validation.ContractSerializer.Deserialize<LookFigures>(
            File.ReadAllText(Path.Combine(TestPaths.Root, "content", "look", "figures.json")));

        Assert.NotNull(figures.StageChange);
        Assert.True(figures.StageChange.OffCameraWaitS > 0 && figures.StageChange.GrowS > 0);
    }
}
