using GlassWorld.Contracts;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.Random;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1394 (B9 R28, GWTL #52880): the appearance record follows the life phase - only the age-bound values (stage, sex
/// proportions of the stage, elder hair) are drawn anew from the inhabitant's own stream; everything else stays,
/// inherited values included (Spec 34 R3).
/// </summary>
public sealed class AppearanceFollowsLifeStageTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));

    private static LookAppearance Looks => Content.Value.Appearance!;

    private static Pcg32 Stream(string id) => RandomStreams.Create(7, $"inhabitant/{id}/appearance");

    private static Appearance Baby(string id, string sex) => Appearance.Draw(Looks, Stream(id), 0, sex, ClothingContext.Unknown);

    [Fact]
    public void OnlyTheAgeBoundValuesChange()
    {
        var baby = Baby("inh-000003", "female");
        var adult = baby.AtStage(Looks, "adult", Stream("inh-000003"), "female");

        Assert.Equal("baby", baby.AgeStage);
        Assert.Equal("adult", adult.AgeStage);
        Assert.Equal(
            (baby.HeightCm, baby.BuildPermille, baby.SkinTone, baby.HairStyle, baby.HairColor, baby.ClothingStyle, baby.TopColor, baby.BottomColor, baby.HeadScale),
            (adult.HeightCm, adult.BuildPermille, adult.SkinTone, adult.HairStyle, adult.HairColor, adult.ClothingStyle, adult.TopColor, adult.BottomColor, adult.HeadScale));

        // The sex proportions of the grown-up stage come in, the body shapes stay.
        var sexShapes = Looks.SexShapes.Where(s => s.Sex == AppearanceSexShapeSex.Female && s.AgeStages.Contains("adult")).Select(s => s.Id).ToList();
        Assert.NotEmpty(sexShapes);
        Assert.All(sexShapes, id => Assert.Contains(id, adult.Shapes.Keys));
        var bodyShapes = Looks.Shapes.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(baby.Shapes.Where(s => bodyShapes.Contains(s.Key)), adult.Shapes.Where(s => bodyShapes.Contains(s.Key)));
    }

    [Fact]
    public void TheOldestStageWearsTheElderHairOnlyThere()
    {
        var baby = Baby("inh-000004", "male");
        var elder = baby.AtStage(Looks, "elder", Stream("inh-000004"), "male");
        var youth = baby.AtStage(Looks, "youth", Stream("inh-000004"), "male");

        Assert.Contains(elder.HairColor, Looks.ElderHairColors);
        Assert.Equal(baby.HairColor, youth.HairColor);
    }

    [Fact]
    public void InheritedValuesAreNotLost()
    {
        // Spec 34 R3 (not yet built): a child may carry values from its parents - the redraw must keep them.
        var inherited = Baby("inh-000005", "female") with { HeightCm = 181, SkinTone = "#8a5a3a", HairColor = "#112233", HeadScale = 1.04 };
        var child = inherited.AtStage(Looks, "child", Stream("inh-000005"), "female");

        Assert.Equal((181, "#8a5a3a", "#112233", 1.04), (child.HeightCm, child.SkinTone, child.HairColor, child.HeadScale));
    }

    [Fact]
    public void TheSameInhabitantAlwaysGetsTheSameValuesAndTheSameStageIsTheSameRecord()
    {
        var baby = Baby("inh-000006", "female");
        Assert.Equal(
            baby.AtStage(Looks, "youth", Stream("inh-000006"), "female").Shapes,
            baby.AtStage(Looks, "youth", Stream("inh-000006"), "female").Shapes);
        Assert.Same(baby, baby.AtStage(Looks, "baby", Stream("inh-000006"), "female"));
        Assert.Throws<InvalidDataException>(() => baby.AtStage(Looks, "giant", Stream("inh-000006"), "female"));
    }

    [Fact]
    public void EveryLifePhaseShowsAKnownAgeStage()
    {
        var phases = Content.Value.Aging!.Phases.Select(p => p.Id).ToList();
        var stages = Looks.AgeStages.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var looks = Looks.LifeStageLooks!;

        Assert.Equal(phases.Order(StringComparer.Ordinal), looks.Select(l => l.LifeStage).Order(StringComparer.Ordinal));
        Assert.All(looks, l => Assert.Contains(l.AgeStage, stages));
    }

    [Fact]
    public void AToddlerBornAsABabyGetsTheChildsShapeOnce()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 7, new MockDecisionPort(), "de");
        var aging = new AgingSystem(Content.Value.Aging!, host.Inhabitants, 7, host.World.Calendar.TicksPerDay, 28);
        var model = Content.Value.InhabitantModel;
        var who = new Inhabitant("inh-000007", "male", 1, new Position(0, 0),
            model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal),
            model.WillToLive.Start)
        {
            // Born two life years ago: a toddler by the aging data.
            BornTick = host.World.Tick - (long)Math.Round(2 * aging.TicksPerYear),
            Appearance = Baby("inh-000007", "male"),
        };
        host.Inhabitants.Add(who);

        aging.Advance(host.World);

        Assert.Equal("toddler", who.LifeStage);
        Assert.Equal("child", who.Appearance!.AgeStage);
        Assert.Equal(Baby("inh-000007", "male").AtStage(Looks, "child", Stream("inh-000007"), "male").Shapes, who.Appearance.Shapes);

        // Checked again the same day: nothing changes any more.
        var shown = who.Appearance;
        aging.Advance(host.World);
        Assert.Same(shown, who.Appearance);
    }
}
