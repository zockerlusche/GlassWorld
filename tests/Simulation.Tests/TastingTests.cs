using System.Text.Json;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1506 (GW2 #20688 proposal A, TL #53352): curiosity also when eating - a curious inhabitant whose needs are calm may try
/// something it does not know to be edible, by its own beliefs only (never the truth), and once tried it is no longer new.
/// </summary>
public sealed class TastingTests
{
    private const string Curiosity = "curiosity";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly ContentSet Content = ContentSet.Load(ContentDirectory);
    private static readonly DeciderSettings Settings = ContractSerializer.Deserialize<DeciderSettings>(
        File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));

    // The routine lists every eat it weighed, a zero score among them (the hunger line on a sated inhabitant): an option counts
    // as tried only with a score above zero.

    /// <summary>The tasting line of the data: eat by curiosity (a novelty curve on a target property).</summary>
    private static readonly Consideration Tasting = Content.Brain.Weights.Considerations.Single(c => c.NoveltyCurve is not null && c.TargetProperty is not null);

    /// <summary>The same brain without the tasting line: what the routine did before A1506.</summary>
    private static readonly UtilityBrain Before = Brain(Without(Content.Brain.Weights, c => c.NoveltyCurve is not null && c.TargetProperty is not null));

    [Fact]
    public void ACuriousInhabitantWithCalmNeedsMayTryTheBerryItOnlyGuessesIsEdible()
    {
        var w = NewWorld();
        var curious = Calm(w.Inhabitants.Get("inh-000001"), 0.9);
        var incurious = Calm(w.Inhabitants.Get("inh-000002"), 0.0);
        var (blue, red) = Berries(w);
        foreach (var who in new[] { curious, incurious })
        {
            Knows(who);
        }

        // Not hungry enough to eat what it knows - but the guessed berry is new: the curious one may try it, the other one not.
        Assert.Contains(Content.Brain.Score(curious, [blue, red]), o => o.Score > 0 && o.Action == Tasting.Action && o.TargetId == red.Id);
        Assert.DoesNotContain(Content.Brain.Score(curious, [blue, red]), o => o.Score > 0 && o.Action == Tasting.Action && o.TargetId == blue.Id);
        Assert.DoesNotContain(Before.Score(curious, [blue, red]), o => o.Score > 0 && o.Action == Tasting.Action);
        Assert.DoesNotContain(Content.Brain.Score(incurious, [blue, red]), o => o.Score > 0 && o.Action == Tasting.Action);

        // The decider is offered eating the red berry only while the curious one is curious about it.
        Assert.True(Content.Brain.NeedSuggests(curious, Tasting.Action, "red_berry"));
        Assert.False(Content.Brain.NeedSuggests(curious, Tasting.Action, "blue_berry"));
        Assert.False(Content.Brain.NeedSuggests(incurious, Tasting.Action, "red_berry"));
    }

    [Fact]
    public void TryingYieldsToPressingNeedsAndStopsWhenSated()
    {
        var w = NewWorld();
        var curious = Knows(Calm(w.Inhabitants.Get("inh-000001"), 0.9));
        var (blue, red) = Berries(w);
        Assert.Contains(Content.Brain.Score(curious, [blue, red]), o => o.Score > 0 && o.Action == Tasting.Action && o.TargetId == red.Id);

        // A need below its neglect threshold: nothing is tried.
        var pressing = Content.InhabitantModel.Needs.First(n => n.NeglectBelow > 0 && n.Id != Tasting.Need);
        curious.Needs[pressing.Id] = pressing.NeglectBelow / 2;
        Assert.DoesNotContain(Content.Brain.Score(curious, [blue, red]), o => o.Score > 0 && o.Action == Tasting.Action && o.TargetId == red.Id);

        // Sated: nothing is tried either.
        curious.Needs[pressing.Id] = 1.0;
        curious.Needs[Tasting.Need!] = 1.0;
        Assert.DoesNotContain(Content.Brain.Score(curious, [blue, red]), o => o.Score > 0 && o.Action == Tasting.Action && o.TargetId == red.Id);
    }

    [Fact]
    public void OnlyItsOwnBeliefsCountNeverTheTruth()
    {
        // Red berries are poisonous in the catalog - one who does not believe so may still try them.
        Assert.True(Content.Objects.HasProperty("red_berry", "poisonous"));
        var w = NewWorld();
        var curious = Knows(Calm(w.Inhabitants.Get("inh-000001"), 0.9));
        var (blue, red) = Berries(w);
        Assert.Contains(Content.Brain.Score(curious, [blue, red]), o => o.Score > 0 && o.Action == Tasting.Action && o.TargetId == red.Id);

        // Who believes it poisonous (told so, not tried) leaves it - by its own belief.
        curious.Beliefs.Set("red_berry", "poisonous", true, 1.0, KnowledgeSources.Heard, "inh-000002", 3);
        Assert.DoesNotContain(Content.Brain.Score(curious, [blue, red]), o => o.Score > 0 && o.Action == Tasting.Action && o.TargetId == red.Id);

        // Something it has not seen to look like fruit is never tried by curiosity (a stone is no berry).
        var flint = w.Objects.Spawn("flint", new Position(1, 1));
        Assert.DoesNotContain(Content.Brain.Score(curious, [flint]), o => o.Score > 0 && o.Action == Tasting.Action && o.TargetId == flint.Id);
    }

    [Fact]
    public void OnceTriedTheBerryIsNoLongerNew()
    {
        var w = NewWorld();
        var curious = Knows(Calm(w.Inhabitants.Get("inh-000001"), 0.9));
        var (_, red) = Berries(w);
        var before = UtilityBrain.Novelty(curious, "red_berry", Tasting.TargetProperty!);
        Assert.True(before > 0.5, $"novelty before trying {before}");

        curious.Activity = new Activity(Tasting.Action, red.Id, red.Position, null);
        RunUntil(w.World, () => curious.Activity is null);

        // Tried: what it learned is experience - no novelty left, nothing more to try on it.
        var after = UtilityBrain.Novelty(curious, "red_berry", Tasting.TargetProperty!);
        Assert.True(after < before, $"novelty after trying {after} (before {before})");
        foreach (var need in curious.Needs.Keys.ToList())
        {
            curious.Needs[need] = 1.0;
        }

        curious.Needs[Tasting.Need!] = 0.82;
        var other = w.Objects.Spawn("red_berry", new Position(1, -1));
        Assert.Equal(
            Before.Score(curious, [other]).Where(o => o.Score > 0 && o.Action == Tasting.Action).Select(o => (o.TargetId, o.Score)),
            Content.Brain.Score(curious, [other]).Where(o => o.Score > 0 && o.Action == Tasting.Action).Select(o => (o.TargetId, o.Score)));
    }

    [Fact]
    public void TheDataDecidesAndANoveltyLineMayNotSearch()
    {
        var w = NewWorld();
        var curious = Knows(Calm(w.Inhabitants.Get("inh-000001"), 0.9));
        var (blue, red) = Berries(w);

        var timid = Clone(Content.Brain.Weights);
        timid.Considerations.Single(c => c.NoveltyCurve is not null && c.TargetProperty is not null).Weight = 0.0;
        Assert.DoesNotContain(Brain(timid).Score(curious, [blue, red]), o => o.Score > 0 && o.Action == Tasting.Action);

        var searching = Clone(Content.Brain.Weights);
        searching.Considerations.Single(c => c.NoveltyCurve is not null && c.TargetProperty is not null).SearchAction = "wander";
        Assert.Throws<InvalidDataException>(() => Brain(searching));

        // Trying the unknown is no pressing need: the tasting line does not make the needs less calm.
        var calm = Content.Brain.Calm(curious);
        Assert.Equal(Before.Calm(curious), calm, 12);
    }

    [Fact]
    public void TheSameWorldTriesTheSame()
    {
        static string Run()
        {
            var w = NewWorld();
            Knows(Calm(w.Inhabitants.Get("inh-000001"), 0.9));
            Berries(w);
            w.World.Run(600);
            return w.World.StateHash();
        }

        Assert.Equal(Run(), Run());
    }

    /// <summary>All needs met but hunger just above where eating what it knows stops; curiosity as given.</summary>
    private static Inhabitant Calm(Inhabitant inhabitant, double curiosity)
    {
        foreach (var need in inhabitant.Needs.Keys.ToList())
        {
            inhabitant.Needs[need] = 1.0;
        }

        inhabitant.Needs[Tasting.Need!] = 0.82;
        inhabitant.Traits[Curiosity] = curiosity;
        return inhabitant;
    }

    /// <summary>Blue berries eaten (edible, experienced); red berries looked at (fruit, seen) and guessed edible (0.4).</summary>
    private static Inhabitant Knows(Inhabitant inhabitant)
    {
        inhabitant.Beliefs.Set("blue_berry", "fruit", true, Content.Knowledge.Looking!.InspectConfidence, KnowledgeSources.Seen, null, 1);
        inhabitant.Beliefs.Set("blue_berry", "edible", true, 1.0, KnowledgeSources.Experienced, null, 1);
        inhabitant.Beliefs.Set("red_berry", "fruit", true, Content.Knowledge.Looking!.InspectConfidence, KnowledgeSources.Seen, null, 1);
        inhabitant.Beliefs.Set("red_berry", "edible", true, Content.Knowledge.Looking!.GuessedConfidence, KnowledgeSources.Guessed, null, 1);
        return inhabitant;
    }

    private static (WorldObject Blue, WorldObject Red) Berries((World World, WorldObjects Objects, InhabitantsSystem Inhabitants, DecisionsSystem Decisions) w) =>
        (w.Objects.Spawn("blue_berry", new Position(1, 0)), w.Objects.Spawn("red_berry", new Position(0, 1)));

    private static UtilityBrain Brain(UtilityWeights weights) =>
        new(weights, Content.Actions, Content.InhabitantModel.Needs.Select(n => n.Id).ToHashSet(StringComparer.Ordinal), Content.Objects.PropertyVocabulary, null, null,
            Content.InhabitantModel.Needs.Where(n => n.NeglectBelow > 0).ToDictionary(n => n.Id, n => n.NeglectBelow, StringComparer.Ordinal));

    private static UtilityWeights Without(UtilityWeights weights, Func<Consideration, bool> drop)
    {
        var copy = Clone(weights);
        foreach (var c in copy.Considerations.Where(drop).ToList())
        {
            copy.Considerations.Remove(c);
        }

        return copy;
    }

    private static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;

    private static (World World, WorldObjects Objects, InhabitantsSystem Inhabitants, DecisionsSystem Decisions) NewWorld()
    {
        var world = new World(1, Content.Calendar);
        var objects = new WorldObjects(Content.Objects);
        var inhabitants = new InhabitantsSystem(Content.InhabitantModel, Content.Actions, Content.Brain, Content.Gaits, objects, world.Calendar.Settings.TicksPerHour)
        {
            Knowledge = Content.Knowledge,
            EventKinds = Content.EventKinds,
        };
        var decisions = new DecisionsSystem(Settings, inhabitants, objects, Content.Actions, Content.Brain, Content.Vocabularies[VocabularyKind.Action], new SilentPort(), Content.Inventions.Guard, "de")
        {
            Knowledge = Content.Knowledge,
        };
        inhabitants.QuestionOpen = decisions.IsAskingAbout;
        world.Add(objects).Add(decisions).Add(inhabitants);
        inhabitants.SpawnStartInhabitants(world, [new Position(0, 0), new Position(1000, 0), new Position(0, 1000), new Position(1000, 1000)]);
        return (world, objects, inhabitants, decisions);
    }

    private static void RunUntil(World world, Func<bool> done, int maxTicks = 5_000)
    {
        for (var i = 0; i < maxTicks && !done(); i++)
        {
            world.Step();
        }
    }

    /// <summary>A decider that never answers.</summary>
    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
