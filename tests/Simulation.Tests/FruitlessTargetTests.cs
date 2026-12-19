using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3121 (GWTL #52092): a target on which an action rested after repeats without effect (W1696) counts behind the targets
/// without this experience for that action - the inhabitant's own experience, forgotten after the data's hours or as soon
/// as the action works there again. Found in WaterYield seed 7 (L10763): in a drought an inhabitant went from one dry
/// spring to the next for 52 h while a lake spring it knew was in sight.
/// </summary>
public sealed class FruitlessTargetTests
{
    private const string Spring = "spring_water";
    private const int DrySprings = 30;
    private const int Hours = 36;
    private static readonly ContentSet Shipped = ContentSet.Load(Path.Combine(TestData.Root, "content"));

    [Fact]
    public void BesideDrySpringsItGoesToTheLakeSpringItSeesAndAWorkingSpringEndsTheExperience()
    {
        var scene = Scene(Shipped);
        var (longest, atLake) = Live(scene, Hours);

        Assert.True(atLake, "it never drank at the lake spring");
        Assert.True(longest < 24, $"parched {longest} h in a row beside the lake spring");
        Assert.NotEmpty(scene.Who.Fruitless);
        Assert.All(scene.Who.Fruitless, f => Assert.Contains(f.TargetId, scene.Dry));
        Assert.All(scene.Who.Fruitless, f => Assert.Equal("drink", f.Action));

        // Rain: one of those springs gives water again. Drinking there works and ends what was learned about that one only.
        var again = scene.Who.Fruitless[0].TargetId;
        var others = scene.Who.Fruitless.Skip(1).Select(f => f.TargetId).ToList();
        Assert.True(scene.Objects.TryGet(again, out var spring));
        scene.Dry.Remove(again);
        scene.Who.Needs["thirst"] = 0.05;
        scene.Who.Position = new Position(spring.Position.X + 0.3, spring.Position.Z);
        scene.Who.Planned = null;
        scene.Who.Activity = new Activity("drink", again, spring.Position, null);
        for (var t = 0; t < 1000 && scene.Who.Activity is { Action: "drink" }; t++)
        {
            KeepOtherNeedsMet(scene.Who);
            scene.World.Step();
        }

        Assert.True(scene.Who.Needs["thirst"] > 0.1, "the spring gave water again");
        Assert.DoesNotContain(scene.Who.Fruitless, f => f.TargetId == again);
        Assert.All(others, o => Assert.Contains(scene.Who.Fruitless, f => f.TargetId == o));
    }

    [Fact]
    public void WithoutTheExperienceItGoesFromOneDrySpringToTheNext()
    {
        // The same scene without repetition.fruitless: the old behaviour the data value changes (W1696 alone).
        var content = ContentSet.Load(Path.Combine(TestData.Root, "content"));
        content.Brain.Weights.Repetition!.Fruitless = null;
        var scene = Scene(content);
        var (longest, atLake) = Live(scene, Hours);

        Assert.Empty(scene.Who.Fruitless);
        Assert.True(!atLake || longest >= 24, $"the scene does not show the drought loop (longest {longest} h, at the lake {atLake})");
    }

    [Fact]
    public void AFruitlessTargetIsForgottenAfterTheDataHoursAndHashedOnlyWhileThereIsOne()
    {
        var fruitless = Shipped.Brain.Weights.Repetition!.Fruitless!;
        Assert.True(fruitless.Weight < 1 - Shipped.Brain.Weights.DistanceFalloff, "a fruitless target must count behind any in sight");
        var scene = Scene(Shipped);
        var empty = scene.World.StateHash();
        scene.Who.Fruitless.Add(new FruitlessTarget("drink", scene.Dry.First(), scene.World.Tick + 2));
        Assert.NotEqual(empty, scene.World.StateHash());

        // Forgotten once its time is over (checked whenever a run of the action is counted).
        scene.Who.Needs["thirst"] = 0.05;
        scene.Dry.Clear();
        Drink(scene);
        Assert.Empty(scene.Who.Fruitless);
        Assert.True(fruitless.ForgetHours > Shipped.Brain.Weights.Repetition!.RestHours, "the experience outlasts the rest");
    }

    private static (long Longest, bool AtLake) Live(Setting scene, int hours)
    {
        var tph = scene.World.Calendar.Settings.TicksPerHour;
        scene.Who.Needs["thirst"] = 0.05;
        long run = 0, longest = 0;
        var atLake = false;
        for (var hour = 0; hour < hours; hour++)
        {
            for (var t = 0; t < tph; t++)
            {
                KeepOtherNeedsMet(scene.Who);
                scene.World.Step();
                atLake |= scene.Who.Activity is { Action: "drink" } a && a.TargetId == scene.Lake.Id;
            }

            run = scene.Who.Needs["thirst"] <= 0.05 ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        return (longest, atLake);
    }

    private static string Drink(Setting scene)
    {
        string? drankAt = null;
        void Finished(WorldEvent e)
        {
            if (e.Kind == InhabitantsSystem.ActionFinished && e.Action == "drink" && e.InhabitantId == scene.Who.Id)
            {
                drankAt ??= e.TargetId;
            }
        }

        scene.Inhabitants.Reported += Finished;
        for (var t = 0; t < 24 * scene.World.Calendar.Settings.TicksPerHour && drankAt is null; t++)
        {
            KeepOtherNeedsMet(scene.Who);
            scene.World.Step();
        }

        scene.Inhabitants.Reported -= Finished;
        Assert.True(drankAt is not null, $"no drink finished: doing {scene.Who.Activity?.Action}>{scene.Who.Activity?.TargetId}, "
            + $"thirst {scene.Who.Needs["thirst"]:F2}, resting {scene.Who.Resting.Count}, fruitless {scene.Who.Fruitless.Count}");
        return drankAt;
    }

    private static void KeepOtherNeedsMet(Inhabitant who)
    {
        foreach (var need in who.Needs.Keys.Where(n => n != "thirst").ToList())
        {
            who.Needs[need] = 1.0;
        }
    }

    /// <summary>One inhabitant amid dry springs (4 to 20 m) with a lake spring 45 m away that it sees and knows.</summary>
    private static Setting Scene(ContentSet content)
    {
        var world = new World(3, content.Calendar);
        var objects = new WorldObjects(content.Objects);
        var inhabitants = new InhabitantsSystem(content.InhabitantModel, content.Actions, content.Brain, content.Gaits, objects, world.Calendar.Settings.TicksPerHour)
        {
            Knowledge = content.Knowledge,
        };
        world.Add(objects).Add(inhabitants);
        inhabitants.SpawnStartInhabitants(world, [new Position(0, 0)], 1);
        var who = inhabitants.All.Single();
        var dry = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < DrySprings; i++)
        {
            var angle = i * 2.399963; // golden angle: spread around
            var r = 4 + (16.0 * i / DrySprings);
            dry.Add(objects.Spawn(Spring, new Position(r * Math.Cos(angle), r * Math.Sin(angle))).Id);
        }

        var lake = objects.Spawn(Spring, new Position(45, 0));
        who.Beliefs.Set(Spring, "drinkable", true, 1.0);
        who.Beliefs.Set(Spring, "water", true, 1.0);
        who.RememberPlace(lake.Id, new PlaceMemory(Spring, lake.Position, world.Tick), 64);
        inhabitants.Lacks = (_, thing, property) => property == "drinkable" && dry.Contains(thing.Id);
        return new Setting(world, objects, inhabitants, who, lake, dry);
    }

    private sealed record Setting(World World, WorldObjects Objects, InhabitantsSystem Inhabitants, Inhabitant Who, WorldObject Lake, HashSet<string> Dry);
}
