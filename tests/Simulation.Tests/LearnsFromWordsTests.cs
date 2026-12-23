using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3220 PR 1 (GWTL #55393/#55405): knowledge from words per life phase (aging data learns_from_words). What another passes
/// on by warn, show or teach is kept as heard; a baby or a toddler takes none of it - neither offered nor carried out - and
/// keeps what it already holds. A child goes on learning.
/// </summary>
public sealed class LearnsFromWordsTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly ContentSet Content = ContentSet.Load(ContentDirectory);
    private static readonly DeciderSettings Settings = ContractSerializer.Deserialize<DeciderSettings>(
        File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));

    private static readonly string[] Passing = ["warn", "show", "teach"];

    [Fact]
    public void TheShippedDataLetBabiesAndToddlersTakeNoKnowledgeFromWordsAndEveryoneOlder()
    {
        var w = NewWorld(new SilentPort());
        var aging = Aging(w.Inhabitants);
        var someone = w.Inhabitants.Get("inh-000002");
        foreach (var phase in Content.Aging!.Phases)
        {
            someone.LifeStage = phase.Id;
            Assert.Equal(phase.Id is not ("baby" or "toddler"), aging.LearnsFromWords(someone));
        }

        someone.LifeStage = null;
        Assert.True(aging.LearnsFromWords(someone), "without a phase everyone takes knowledge from words");
        Assert.Equal(Passing.ToHashSet(StringComparer.Ordinal), Content.Knowledge.Passing.Select(p => p.Action).ToHashSet(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("baby", false)]
    [InlineData("toddler", false)]
    [InlineData("child", true)]
    public void WarnShowAndTeachAreOfferedTowardsOneOnlyIfItsPhaseTakesKnowledgeFromWords(string stage, bool offered)
    {
        var w = NewWorld(new SilentPort());
        var asker = w.Inhabitants.Get("inh-000001");
        var listener = w.Inhabitants.Get("inh-000002");
        listener.LifeStage = stage;
        asker.Beliefs.Set("apple", "poisonous", true, 0.9, KnowledgeSources.Experienced, null, 2);
        asker.Beliefs.Set("blue_berry", "edible", true, 0.9, KnowledgeSources.Experienced, null, 3);
        w.Objects.Spawn("red_berry", new Position(-2, 2)); // unknown to the asker: it asks about it
        w.World.Step();

        var json = w.Decisions.Log.Entries.Where(e => e.Kind == DecisionLogKind.Request).Select(e => e.Json)
            .First(j => ContractSerializer.Deserialize<DecisionRequest>(j).Inhabitant.Id == asker.Id);
        var request = ContractSerializer.Deserialize<DecisionRequest>(json);
        foreach (var action in Passing)
        {
            Assert.Equal(offered, request.Options.Any(o => o.Action == action && o.Target == listener.Id));
            Assert.Equal(offered, InhabitantsSystem.HasPurpose(Content.Knowledge, asker, listener, action, w.Inhabitants.ListensToWords(listener)));
        }
    }

    [Theory]
    [InlineData("warn", "red_berry", "poisonous")]
    [InlineData("show", "blue_berry", "edible")]
    [InlineData("teach", "apple", "poisonous")]
    public void WhatIsPassedOnReachesAChildButNeverABabyAndTheBabyKeepsWhatItHas(string action, string type, string property)
    {
        foreach (var stage in new[] { "child", "baby", "toddler" })
        {
            var w = NewWorld(new SilentPort());
            var teller = w.Inhabitants.Get("inh-000001");
            var listener = w.Inhabitants.Get("inh-000002");
            listener.LifeStage = stage;
            teller.Beliefs.Set(type, property, true, 1.0, KnowledgeSources.Experienced, null, 1);
            listener.Beliefs.Set("pear", "edible", true, 0.6, KnowledgeSources.Heard, teller.Id, 1); // an old save's heard knowledge
            var events = new List<WorldEvent>();
            w.Inhabitants.Reported += events.Add;

            // Chosen before (an answer still arriving, the routine): the effect counts, not only the offer.
            teller.Activity = new Activity(action, listener.Id, listener.Position, null);
            RunUntil(w.World, () => teller.Activity is null);

            var learnt = listener.Beliefs.TryGet(type, property, out var heard);
            Assert.True(learnt == (stage == "child"), $"{action} -> {stage}: learnt {learnt}");
            if (learnt)
            {
                Assert.Equal((KnowledgeSources.Heard, teller.Id), (heard.Source, heard.ToldBy));
            }
            else
            {
                Assert.DoesNotContain(events, e => e.Kind == InhabitantsSystem.KnowledgeGained && e.InhabitantId == listener.Id);
            }

            Assert.True(listener.Beliefs.TryGet("pear", "edible", out var kept), $"{stage} keeps what it heard before");
            Assert.Equal(new Belief(true, 0.6, KnowledgeSources.Heard, teller.Id, 1), kept);
        }
    }

    [Fact]
    public void WithoutTheDataValueABabyIsToldAsBefore()
    {
        var w = NewWorld(new SilentPort(), learnsFromWords: false);
        var teller = w.Inhabitants.Get("inh-000001");
        var listener = w.Inhabitants.Get("inh-000002");
        listener.LifeStage = "baby";
        teller.Beliefs.Set("apple", "poisonous", true, 1.0, KnowledgeSources.Experienced, null, 1);
        Assert.NotNull(InhabitantsSystem.PassableBelief(Content.Knowledge, teller, listener, "teach", w.Inhabitants.ListensToWords(listener)));
        teller.Activity = new Activity("teach", listener.Id, listener.Position, null);
        RunUntil(w.World, () => teller.Activity is null);
        Assert.True(listener.Beliefs.TryGet("apple", "poisonous", out _));
    }

    private static AgingSystem Aging(InhabitantsSystem inhabitants) =>
        new(Content.Aging!, inhabitants, 1, Content.Calendar.TicksPerDay, 360);

    private static KnowledgeSettings Knowledge()
    {
        var knowledge = ContractSerializer.Deserialize<KnowledgeSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "knowledge", "settings.json")));
        knowledge.StartRelationships = null;
        knowledge.RelationshipChanges = null;
        return knowledge;
    }

    private static (World World, WorldObjects Objects, InhabitantsSystem Inhabitants, DecisionsSystem Decisions) NewWorld(IDecisionPort port, bool learnsFromWords = true)
    {
        var knowledge = Knowledge();
        var world = new World(1, Content.Calendar);
        var objects = new WorldObjects(Content.Objects);
        var inhabitants = new InhabitantsSystem(Content.InhabitantModel, Content.Actions, Content.Brain, Content.Gaits, objects, world.Calendar.Settings.TicksPerHour)
        {
            Knowledge = knowledge,
            EventKinds = Content.EventKinds,
        };
        var decisions = new DecisionsSystem(Settings, inhabitants, objects, Content.Actions, Content.Brain, Content.Vocabularies[VocabularyKind.Action], port, Content.Inventions.Guard, "de")
        {
            Knowledge = knowledge,
        };
        inhabitants.QuestionOpen = decisions.IsAskingAbout;
        if (learnsFromWords)
        {
            inhabitants.LearnsFromWords = Aging(inhabitants).LearnsFromWords; // as SimulationHost wires it, the phase set by hand
        }

        world.Add(objects).Add(decisions).Add(inhabitants);
        inhabitants.SpawnStartInhabitants(world, [new Position(0, 0), new Position(4, 0), new Position(1000, 0), new Position(0, 1000)]);
        return (world, objects, inhabitants, decisions);
    }

    private static void RunUntil(World world, Func<bool> done, int maxTicks = 5_000)
    {
        for (var i = 0; i < maxTicks && !done(); i++)
        {
            world.Step();
        }
    }

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
