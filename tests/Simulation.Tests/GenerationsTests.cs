using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Family;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1391 PR5 (B9 R20): knowledge over generations. A belief carries how many generations it came down (one more only on the
/// step to a younger generation), saved and hashed only above 0; the old teach the young they trust by their own routine,
/// only what they have to pass on; the census counts what the living know, what was lost with the dead, what was passed on
/// wrongly (the world's truth for that figure alone) and the deepest generation depth.
/// </summary>
public sealed class GenerationsTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void TheGenerationComesFromTheBirths()
    {
        var (host, child, parent) = World();
        Assert.Equal(0, host.Family!.GenerationOf(parent.Id));
        Assert.Equal(1, host.Family.GenerationOf(child.Id));
        Assert.Equal(0, host.Family.GenerationOf("inh-000077")); // a newcomer, not born in the world
        host.Family.Restore(new FamilyState([], [], Births: [new SavedBirth(child.Id, parent.Id, "inh-000003", 0), new SavedBirth("inh-000004", child.Id, "inh-000005", 1)]));
        Assert.Equal(2, host.Family.GenerationOf("inh-000004"));
    }

    [Fact]
    public void ADepthGrowsOnlyOnTheStepToAYoungerGeneration()
    {
        var (host, child, parent) = World();
        parent.Beliefs.Set("sandstone", "scratchable", true, 0.9, KnowledgeSources.Heard, "inh-000003", 0, depth: 2);
        Assert.True(parent.Beliefs.TryGet("sandstone", "scratchable", out var told));

        Assert.Equal(3, host.Inhabitants.DepthPassed(parent, child, told)); // to the younger generation
        Assert.Equal(2, host.Inhabitants.DepthPassed(child, parent, told)); // back to the older one: no step down
        Assert.Equal(2, host.Inhabitants.DepthPassed(parent, parent, told)); // one generation

        var stone = host.Objects.Spawn("sandstone", new Position(child.Position.X + 2, child.Position.Z));
        Assert.True(host.Inhabitants.AnswerChild(host.World, child, stone));
        Assert.True(child.Beliefs.TryGet("sandstone", "scratchable", out var heard));
        Assert.Equal(3, heard.Depth);
    }

    [Fact]
    public void ADepthIsSavedAndHashedOnlyAboveZero()
    {
        var (host, child, _) = World();
        child.Beliefs.Set("sandstone", "scratchable", true, 0.5, KnowledgeSources.Heard, "inh-000002", 0);
        var plain = host.World.StateHash();
        Assert.Null(Assert.Single(StateCodec.Capture(host).Inhabitants.Single(i => i.Id == child.Id).Beliefs).Depth);

        child.Beliefs.Set("sandstone", "scratchable", true, 0.5, KnowledgeSources.Heard, "inh-000002", 0, depth: 1);
        Assert.NotEqual(plain, host.World.StateHash());
        var saved = Assert.Single(StateCodec.Capture(host).Inhabitants.Single(i => i.Id == child.Id).Beliefs);
        Assert.Equal(1, saved.Depth);

        child.Beliefs.Set("sandstone", "scratchable", true, 0.5, KnowledgeSources.Heard, "inh-000002", 0, depth: 0);
        Assert.Equal(plain, host.World.StateHash());
    }

    [Fact]
    public void TheOldTeachTheYoungOnlyWhatTheyHaveToPassOnAndTheDearerMoreReadily()
    {
        var (host, child, parent) = World();
        var brain = host.Content.Brain;
        var teach = brain.Weights.Considerations.Single(c => c.TargetInhabitant?.PassesOn == true);
        Assert.Equal("teach", teach.Action);
        var scratch = new UtilityBrain.Scratch
        {
            HasToPass = (teller, listener, action) => InhabitantsSystem.PassableBelief(host.Content.Knowledge!, teller, listener, action) is not null,
        };

        double Offered() => brain.Candidates(parent, [], new HashSet<string>(StringComparer.Ordinal), null, [child, parent], scratch)
            .Where(o => o.Action == "teach" && o.TargetId == child.Id).Select(o => o.Score).DefaultIfEmpty(0).Max();

        Assert.Equal(0, Offered()); // nothing to pass on
        parent.Beliefs.Set("sandstone", "scratchable", true, 0.9);
        var cool = Offered();
        Assert.True(cool > 0);

        var relation = parent.Relationships.Get(child.Id, default);
        parent.Relationships.Set(child.Id, relation with { Affection = 1.0 });
        Assert.True(Offered() > cool);

        Assert.DoesNotContain(brain.Candidates(child, [], new HashSet<string>(StringComparer.Ordinal), null, [child, parent], scratch), o => o.Action == "teach" && o.TargetId == parent.Id); // never to the grown-up
    }

    [Fact]
    public void AThirstyParentDrinksBeforeTeaching()
    {
        // Review GWTL #52079 (A3121: a 52 h thirst): teach weighs at most 0.12 x 1.4 x 1.5 - below a pressing need.
        var (host, child, parent) = World();
        var brain = host.Content.Brain;
        var scratch = new UtilityBrain.Scratch
        {
            HasToPass = (teller, listener, action) => InhabitantsSystem.PassableBelief(host.Content.Knowledge!, teller, listener, action) is not null,
        };
        parent.LifeStage = "elder";
        parent.Relationships.Set(child.Id, parent.Relationships.Get(child.Id, default) with { Affection = 1.0 });
        parent.Beliefs.Set("sandstone", "scratchable", true, 0.9); // something to pass on
        parent.Beliefs.Set("spring_water", "drinkable", true, 0.9);
        parent.Needs["thirst"] = 0.1;
        var water = host.Objects.Spawn("spring_water", new Position(parent.Position.X + 2, parent.Position.Z));

        var options = brain.Candidates(parent, [water], new HashSet<string>(StringComparer.Ordinal), null, [child, parent], scratch).ToList();
        Assert.Contains(options, o => o.Action == "teach" && o.TargetId == child.Id); // offered - and outweighed
        var best = 0;
        for (var i = 1; i < options.Count; i++)
        {
            if (UtilityBrain.Compare(options[i], i, options[best], best) < 0)
            {
                best = i;
            }
        }

        Assert.Equal(("drink", water.Id), (options[best].Action, options[best].TargetId));
    }

    [Fact]
    public void TheCensusCountsLivingKnowledgeWhatWasPassedOnWronglyTheDepthAndWhatDiedWithTheLastWhoKnew()
    {
        var (host, child, parent) = World();
        parent.Beliefs.Set("sandstone", "scratchable", true, 0.9);
        parent.Beliefs.Set("slate", "edible", false, 0.6);
        child.Beliefs.Set("sandstone", "scratchable", true, 0.5, KnowledgeSources.Heard, parent.Id, 0, depth: 1);
        child.Beliefs.Set("sandstone", "edible", true, 0.4, KnowledgeSources.Heard, parent.Id, 0, depth: 1); // false: the world knows

        var day = CensusSystem.Count(0, host.Inhabitants.All, 0, host.Types.HasProperty);
        Assert.Equal((3, 1, 1, 4), (day.KnowledgeLiving, day.KnowledgeFalse, day.KnowledgeDepth, day.Knowledge));

        var census = host.Census!;
        census.NoteDeparting(parent); // "slate edible" only the parent believed; "sandstone scratchable" the child keeps
        Assert.Equal(1, census.LostToday);
        var path = Path.Combine(Path.GetTempPath(), "gw-generations-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            Data.SaveGameStore.Save(path, StateCodec.Capture(host));
            var loaded = Data.SaveGameStore.Load(path);
            Assert.Equal(1, loaded.CensusLostToday);
            Assert.Equal(1, loaded.Inhabitants.Single(i => i.Id == child.Id).Beliefs.Single(b => b.PropertyId == "edible").Depth);
        }
        finally
        {
            File.Delete(path);
        }

        census.Restore(census.Capture(), 0);
        Assert.Equal(0, census.LostToday);
    }

    // A child (born to the other and someone gone) and a grown-up it trusts, 3 m apart.
    private static (SimulationHost Host, Inhabitant Child, Inhabitant Parent) World()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 5, new SilentPort(), "de");
        var model = host.Content.InhabitantModel;
        for (var i = 1; i <= 2; i++)
        {
            host.Inhabitants.Add(new Inhabitant($"inh-00000{i}", i == 1 ? "female" : "male", 1, new Position(i * 3, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
                model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
                model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0));
        }

        var child = host.Inhabitants.All.First();
        var parent = host.Inhabitants.All.Last();
        child.BornTick = host.World.Tick - (long)Math.Round(7 * host.Aging!.TicksPerYear);
        child.LifeStage = "child";
        parent.LifeStage = "adult";
        TestData.Acquaint(child, parent);
        host.Family!.Restore(new FamilyState([], [], Births: [new SavedBirth(child.Id, parent.Id, "inh-000003", 0)]));
        return (host, child, parent);
    }

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
