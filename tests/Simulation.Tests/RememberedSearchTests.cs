using System.Text.Json;
using GlassWorld.Contracts;
using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3261 (GWTL #55621, #56505): a search for what a need wants looks first where the inhabitant remembers it - a thing it believes
/// helpful (its own place memory), or another inhabitant where it last saw them - near before far, fresh before old; only without
/// such a place does it walk at random nearby. It walks to its memory, never to the truth: standing at the spot without seeing the
/// thing it forgets the place, and a spot where it does not find the other leads no more for a while. Found in the 30-day
/// acceptance world (seed 2026, L12354): two adults knew the springs 80 m away for 25 days, searched at random, drifted 400 m off
/// and stayed at thirst 0 for 7 days.
/// </summary>
public sealed class RememberedSearchTests
{
    private const string Spring = "spring_water";
    private static readonly ContentSet Shipped = ContentSet.Load(Path.Combine(TestData.Root, "content"));

    [Fact]
    public void TheShippedDataLooksWhereItRemembersForFoodWaterShelterAndCompany()
    {
        var weights = Shipped.Brain.Weights;
        Assert.NotNull(weights.SearchRememberedHalfM);
        Assert.NotNull(weights.SearchRememberedHalfHours);
        Assert.NotNull(weights.SearchArrivedM);
        foreach (var need in new[] { "hunger", "thirst", "warmth", "company" })
        {
            Assert.Contains(weights.Considerations, c => c.Need == need && c.SearchAction is not null && c.SearchRemembered == true);
        }

        // Children follow the grown-ups (GWTL #55621 point 7): they keep the search at random nearby.
        Assert.DoesNotContain("child", weights.SearchRememberedStages!);
        Assert.Contains("adult", weights.SearchRememberedStages!);
    }

    [Fact]
    public void AThirstyInhabitantWalksToTheSpringItRemembersBeyondSightAndDrinks()
    {
        var scene = Scene(Shipped, null, new Position(120, 0));
        Assert.Equal(scene.Springs[0].Position, FirstSearch(scene));

        var (drank, farthest) = Live(scene, 600);
        Assert.True(drank, "it never drank at the spring it remembers");
        Assert.True(farthest <= 125, $"it drifted {farthest:0} m away from the spring it remembers");
    }

    [Fact]
    public void WithoutTheSwitchItSearchesAtRandomNearby()
    {
        // The old behaviour the data switch changes: a random spot around itself, the remembered spring plays no part.
        var content = ContentSet.Load(Path.Combine(TestData.Root, "content"));
        content.Brain.Weights.Considerations.Single(c => c.Need == "thirst" && c.SearchAction is not null).SearchRemembered = false;
        var scene = Scene(content, null, new Position(120, 0));
        var aim = FirstSearch(scene);
        Assert.True(Distance(aim, new Position(0, 0)) <= content.Brain.Weights.PerceptionRadiusM * Math.Sqrt(2) + 0.01, $"a random spot nearby, not {aim}");
        Assert.True(Distance(aim, scene.Springs[0].Position) > 30, "without the switch the remembered spring does not lead");
    }

    [Fact]
    public void AnEmptyRememberedPlaceIsForgottenThereAndTheNextOneLeads()
    {
        // It remembers a spring 90 m east (gone by now - it cannot know) and one 110 m west. The nearer leads; there it sees nothing,
        // forgets that place and goes to the other, where it drinks.
        var scene = Scene(Shipped, null, new Position(90, 0), new Position(-110, 0));
        var gone = scene.Springs[0];
        Assert.True(scene.Objects.Remove(gone.Id));
        Assert.Equal(gone.Position, FirstSearch(scene));

        var (drank, _) = Live(scene, 900);
        Assert.True(drank, "it never drank at the second spring it remembers");
        Assert.DoesNotContain(gone.Id, scene.Who.Places.Keys);
        Assert.Contains(scene.Springs[1].Id, scene.Who.Places.Keys);
    }

    [Fact]
    public void NearBeforeFarAndFreshBeforeOld()
    {
        // Two springs at the same distance: the one seen lately leads. One far and fresh against one near and old: the data's halves decide.
        var scene = Scene(Shipped, null, new Position(100, 0), new Position(-100, 0));
        var halfHours = Shipped.Brain.Weights.SearchRememberedHalfHours!.Value;
        var ticksPerHour = scene.World.Calendar.Settings.TicksPerHour;
        scene.Who.RememberPlace(scene.Springs[0].Id, new PlaceMemory(Spring, scene.Springs[0].Position, -(long)(halfHours * 2 * ticksPerHour)), 64);
        Assert.Equal(scene.Springs[1].Position, FirstSearch(scene));

        var near = Scene(Shipped, null, new Position(80, 0), new Position(-200, 0));
        Assert.Equal(near.Springs[0].Position, FirstSearch(near));
    }

    [Fact]
    public void AChildKeepsSearchingAtRandomNearby()
    {
        var scene = Scene(Shipped, null, new Position(120, 0));
        scene.Who.LifeStage = "child";
        Assert.True(Distance(FirstSearch(scene), scene.Springs[0].Position) > 30, "a child follows the grown-ups and does not set off alone");
    }

    [Fact]
    public void LonelyItLooksWhereItLastSawAFamiliarOneAndNotThereAgainWhenNobodyIsThere()
    {
        var (scene, spot) = Lonely();
        var other = scene.Other!;
        Assert.Equal(spot, FirstSearch(scene, "company"));

        // There nobody is to be seen: the spot is fruitless for the search, and the next walk goes elsewhere.
        for (var t = 0; t < 600 && Distance(scene.Who.Position, spot) > Shipped.Brain.Weights.SearchArrivedM!.Value; t++)
        {
            Keep(scene, "company");
            scene.World.Step();
        }

        for (var t = 0; t < 5; t++)
        {
            Keep(scene, "company");
            scene.Who.Activity = null;
            scene.Who.Planned = null;
            scene.World.Step();
        }

        Assert.Contains(scene.Who.Fruitless, f => f.TargetId == other.Id && f.Action == "wander");
        Assert.True(scene.Who.Activity is not { Action: "wander" } walk || walk.Destination != spot, "it went back to the empty spot");
    }

    [Fact]
    public void ADeathItDoesNotKnowOfLeadsTheSearchToWhereItLastSawThemOneItKnowsOfDoesNot()
    {
        // GWTL #56512: only its own knowledge (A3251) - the dead one is gone from the world, but whoever does not know goes and finds out.
        var (unknown, spot) = Lonely();
        unknown.Inhabitants.RemoveDeceased(unknown.Other!.Id);
        unknown.Inhabitants.KnowsDeath = (_, _) => false;
        Assert.Equal(spot, FirstSearch(unknown, "company"));

        var (known, _) = Lonely();
        var dead = known.Other!.Id;
        known.Inhabitants.RemoveDeceased(dead);
        known.Inhabitants.KnowsDeath = (_, d) => d == dead;
        Assert.True(Distance(FirstSearch(known, "company"), spot) > 1, "it knows of the death and does not look for them there");
    }

    [Fact]
    public void SearchRememberedWithoutItsDataIsRefused()
    {
        var needs = Shipped.Vocabularies[VocabularyKind.Need].Entries.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        var targetless = Shipped.Vocabularies[VocabularyKind.Action].Entries
            .Where(e => (e.Target ?? VocabularyEntryTarget.None) == VocabularyEntryTarget.None).Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        _ = new UtilityBrain(Shipped.Brain.Weights, Shipped.Actions, needs, Shipped.Objects.PropertyVocabulary, targetless);

        var noHalf = Clone(Shipped.Brain.Weights);
        noHalf.SearchRememberedHalfM = null;
        var noSearch = Clone(Shipped.Brain.Weights);
        noSearch.Considerations.First(c => c.Action == "sleep" && c.SleepPlace is null).SearchRemembered = true;
        foreach (var weights in new[] { noHalf, noSearch })
        {
            Assert.Contains("search_remembered", Assert.Throws<InvalidDataException>(() => new UtilityBrain(weights, Shipped.Actions, needs, Shipped.Objects.PropertyVocabulary, targetless)).Message, StringComparison.Ordinal);
        }
    }

    /// <summary>A lonely adult that last saw a familiar one 100 m east (the other is kept 400 m east, out of sight); thirst met.</summary>
    private static (Setting Scene, Position Spot) Lonely()
    {
        var scene = Scene(Shipped, new Position(400, 0));
        var other = scene.Other!;
        var together = Shipped.InhabitantModel.Togetherness!;
        scene.Who.Met.Add(other.Id);
        scene.Who.Relationships.Set(other.Id, new Relation(together.MinAffection, together.MinTrust, 0));
        var spot = new Position(100, 0);
        scene.Who.LastSeen[other.Id] = new SeenAt(spot, scene.World.Tick);
        scene.Who.Needs["thirst"] = 1.0;
        scene.Who.Needs["company"] = 0.05;
        return (scene, spot);
    }

    /// <summary>Where the first search walk of the inhabitant leads (the need named stays urgent, every other one met).</summary>
    private static Position FirstSearch(Setting scene, string need = "thirst")
    {
        scene.Who.Activity = null;
        scene.Who.Planned = null;
        for (var t = 0; t < 5; t++)
        {
            Keep(scene, need);
            scene.World.Step();
            if (scene.Who.Activity is { Action: "wander" } walk)
            {
                return walk.Destination;
            }
        }

        throw new InvalidOperationException($"no search walk, but {scene.Who.Activity?.Action}");
    }

    /// <summary>Runs the scene; whether thirst was met (drank) and how far it got from the last remembered spring at most.</summary>
    private static (bool Drank, double Farthest) Live(Setting scene, int ticks)
    {
        var farthest = 0.0;
        for (var t = 0; t < ticks; t++)
        {
            Keep(scene, "thirst");
            scene.World.Step();
            farthest = Math.Max(farthest, Distance(scene.Who.Position, scene.Springs[^1].Position));
            if (scene.Who.Needs["thirst"] > 0.5)
            {
                return (true, farthest);
            }
        }

        return (false, farthest);
    }

    private static void Keep(Setting scene, string need)
    {
        foreach (var other in scene.Who.Needs.Keys.Where(n => n != need).ToList())
        {
            scene.Who.Needs[other] = 1.0;
        }

        if (scene.Other is { } far)
        {
            far.Position = new Position(400, 0); // out of sight the whole time
            far.Activity = null;
        }
    }

    /// <summary>
    /// One adult at (0,0), thirsty, on a world without a map; springs it believes drinkable and remembers (none in sight); with
    /// <paramref name="other"/> a second inhabitant kept there, out of sight.
    /// </summary>
    private static Setting Scene(ContentSet content, Position? other, params Position[] springs)
    {
        var world = new World(3, content.Calendar);
        var objects = new WorldObjects(content.Objects);
        var inhabitants = new InhabitantsSystem(content.InhabitantModel, content.Actions, content.Brain, content.Gaits, objects, world.Calendar.Settings.TicksPerHour)
        {
            Knowledge = content.Knowledge,
        };
        world.Add(objects).Add(inhabitants);
        inhabitants.SpawnStartInhabitants(world, other is { } at ? [new Position(0, 0), at] : [new Position(0, 0)], other is null ? 1 : 2);
        var who = inhabitants.Get("inh-000001");
        who.LifeStage ??= "adult";
        who.Beliefs.Set(Spring, "drinkable", true, 1.0);
        who.Beliefs.Set(Spring, "water", true, 1.0);
        var placed = new List<WorldObject>();
        foreach (var spot in springs)
        {
            var spring = objects.Spawn(Spring, spot);
            who.RememberPlace(spring.Id, new PlaceMemory(Spring, spring.Position, world.Tick), 64);
            placed.Add(spring);
        }

        who.Needs["thirst"] = 0.05;
        return new Setting(world, objects, inhabitants, who, other is null ? null : inhabitants.Get("inh-000002"), placed);
    }

    private static double Distance(Position a, Position b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));

    private static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;

    private sealed record Setting(World World, WorldObjects Objects, InhabitantsSystem Inhabitants, Inhabitant Who, Inhabitant? Other, List<WorldObject> Springs);
}
