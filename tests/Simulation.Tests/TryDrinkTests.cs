using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1713 (D1112 #11, Marcel's test 14.11.): drinking an unknown thing is suggested only where the inhabitant has seen
/// water in it - its own belief, never the world's truth. Without any AI: the routine and what the needs suggest to the decider.
/// </summary>
public sealed class TryDrinkTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));

    [Fact]
    public void AThirstyInhabitantTriesToDrinkOnlyWhereItHasSeenWater()
    {
        var content = Content.Value;
        var world = new World(3, content.Calendar);
        var objects = new WorldObjects(content.Objects);
        var inhabitants = new InhabitantsSystem(content.InhabitantModel, content.Actions, content.Brain, content.Gaits, objects, world.Calendar.Settings.TicksPerHour);
        world.Add(objects);
        inhabitants.SpawnStartInhabitants(world, [new(0, 0), new(1, 0), new(60, 60), new(-60, -60)]);
        var who = inhabitants.Get("inh-000001");
        who.Needs["thirst"] = 0.1;

        var waterType = content.Objects.TypeIds.First(t => content.Objects.HasProperty(t, "water") && content.Objects.HasProperty(t, "drinkable") && !content.Objects.HasProperty(t, "salty"));
        var stoneType = content.Objects.TypeIds.First(t => content.Objects.HasProperty(t, "stone") && !content.Objects.HasProperty(t, "water"));
        var water = objects.Spawn(waterType, new Position(2, 0));
        var stone = objects.Spawn(stoneType, new Position(0, 2));
        var brain = content.Brain;

        double DrinkOn(WorldObject thing) => brain.Score(who, [water, stone]).Where(o => o.Action == "drink" && o.TargetId == thing.Id).Select(o => o.Score).DefaultIfEmpty(0).Max();

        // Nothing seen yet: no trying to drink anything, not even the water (the truth does not count).
        Assert.Equal(0, DrinkOn(water));
        Assert.Equal(0, DrinkOn(stone));
        Assert.False(brain.NeedSuggests(who, "drink", stoneType));
        Assert.False(brain.NeedSuggests(who, "drink", waterType));

        // It has looked at the water and seen it is water: now it tries it - and still never the stone.
        who.Beliefs.Set(waterType, "water", true, 0.8, KnowledgeSources.Seen, null, 0);
        Assert.True(DrinkOn(water) > 0);
        Assert.Equal(0, DrinkOn(stone));
        Assert.True(brain.NeedSuggests(who, "drink", waterType));
        Assert.False(brain.NeedSuggests(who, "drink", stoneType));

        // What it already believes drinkable is not affected (heard from someone, without having seen water).
        who.Beliefs.Set(stoneType, "drinkable", true, 0.5, KnowledgeSources.Heard, "inh-000002", 0);
        Assert.True(DrinkOn(stone) > 0);
    }
}
