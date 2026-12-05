using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1652 (D1017 §2, B2707): knowledge used on many game days gets a floor and fades slower; what the nightly look back
/// works on counts as used that night. Without any AI, in the small.
/// </summary>
public sealed class MemoryPracticeTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));

    [Fact]
    public void KnowledgeUsedOnManyDaysKeepsAFloorAndFadesSlowerThanKnowledgeUsedOnce()
    {
        var (world, inhabitants, forgetting) = Bare();
        var often = inhabitants.Get("inh-000001");
        var once = inhabitants.Get("inh-000002");
        const string Type = "hazelnut";
        foreach (var who in new[] { often, once })
        {
            who.Beliefs.Set(Type, "edible", true, 0.9, KnowledgeSources.Experienced, null, 0);
        }

        // The one uses it every day for 20 days, the other only on the first.
        var ticksPerDay = world.Calendar.TicksPerDay;
        world.Run(1);
        for (var day = 0; day < 20; day++)
        {
            Act(inhabitants, world, often, Type);
            if (day == 0)
            {
                Act(inhabitants, world, once, Type);
            }

            world.Run(ticksPerDay);
        }

        Assert.Equal(20, forgetting.DaysUsed(often.Id, Type, "edible"));
        Assert.Equal(1, forgetting.DaysUsed(once.Id, Type, "edible"));

        // A long time without use: the rarely used one is forgotten, the much-used one holds its floor.
        world.Run(ticksPerDay * 200);
        Assert.False(once.Beliefs.TryGet(Type, "edible", out _), "used once: forgotten");
        Assert.True(often.Beliefs.TryGet(Type, "edible", out var kept), "used on 20 days: kept");
        var floor = Content.Value.Knowledge.Forgetting!.Practice!.FloorByDays.Last().Last();
        Assert.True(kept.Confidence >= (0.9 * floor) - 1e-9, $"{kept.Confidence:0.000}");

        // Fading slower: after the same days without use, the strength of much-used knowledge is higher.
        var belief = new Belief(true, 0.9, KnowledgeSources.Experienced, null, 0);
        Assert.True(forgetting.StrengthOf(belief, 0, ticksPerDay * 3, 20) > forgetting.StrengthOf(belief, 0, ticksPerDay * 3, 0));
    }

    [Fact]
    public void WhatTheNightLookBackWorksOnCountsAsUsedThatNight()
    {
        var (world, inhabitants, forgetting) = Bare();
        var who = inhabitants.Get("inh-000001");
        who.Beliefs.Set("hazelnut", "edible", true, 0.9, KnowledgeSources.Heard, "inh-000002", 0);
        world.Run(world.Calendar.TicksPerDay + 1);
        forgetting.Consolidated(who, "hazelnut", "edible", world.Tick);
        Assert.Equal(1, forgetting.DaysUsed(who.Id, "hazelnut", "edible"));
    }

    private static void Act(InhabitantsSystem inhabitants, World world, Inhabitant who, string type) =>
        inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionFinished, world.Tick, who.Id, "eat", null) { TargetType = type, Outcome = ActionOutcomes.Done });

    private static (World World, InhabitantsSystem Inhabitants, ForgettingSystem Forgetting) Bare()
    {
        var content = Content.Value;
        var world = new World(3, content.Calendar);
        var objects = new WorldObjects(content.Objects);
        var inhabitants = new InhabitantsSystem(content.InhabitantModel, content.Actions, content.Brain, content.Gaits, objects, world.Calendar.Settings.TicksPerHour);
        var forgetting = new ForgettingSystem(content.Knowledge.Forgetting, inhabitants, objects, world.Calendar.TicksPerDay);
        world.Add(objects).Add(forgetting);
        inhabitants.SpawnStartInhabitants(world, [new(0, 0), new(1, 0), new(60, 60), new(-60, -60)]);
        return (world, inhabitants, forgetting);
    }
}
