using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1391 PR2 (B9-5 R10): children ask their own questions. Someone familiar near who believes something about the thing
/// answers without the decider - its own conviction, as heard and as sure as it is times the child's trust, a false one
/// just the same; otherwise the question goes to the decider with the child's life stage and its family. A child has its
/// own limit of open questions.
/// </summary>
public sealed class ChildQuestionTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void SomeoneFamiliarNearAnswersAChildWithItsOwnBeliefsAndNobodyAsksTheDecider()
    {
        var (host, port, child, parent) = World();
        parent.Beliefs.Set("sandstone", "scratchable", true, 0.9);
        var stone = host.Objects.Spawn("sandstone", new Position(child.Position.X + 2, child.Position.Z));
        host.World.Step();

        Assert.True(child.Beliefs.TryGet("sandstone", "scratchable", out var heard));
        Assert.Equal((true, KnowledgeSources.Heard, parent.Id), (heard.Value, heard.Source, heard.ToldBy));
        var trust = child.Relationships.Get(parent.Id, default).Trust;
        Assert.Equal(0.9 * trust, heard.Confidence, 2); // trust grows a little by being together after the answer
        Assert.DoesNotContain(port.Requests, r => r.Inhabitant.Id == child.Id && r.Options.Any(o => o.Target == stone.Id));
    }

    [Fact]
    public void SomethingHeardIsReplacedOnlyByASurerAnswer()
    {
        var (host, _, child, parent) = World();
        child.Beliefs.Set("sandstone", "scratchable", false, 0.95, KnowledgeSources.Heard, "inh-000099", 0);
        parent.Beliefs.Set("sandstone", "scratchable", true, 0.9);
        var stone = host.Objects.Spawn("sandstone", new Position(child.Position.X + 2, child.Position.Z));

        Assert.True(host.Inhabitants.AnswerChild(host.World, child, stone));

        Assert.True(child.Beliefs.TryGet("sandstone", "scratchable", out var kept));
        Assert.Equal((false, 0.95, "inh-000099"), (kept.Value, kept.Confidence, kept.ToldBy));
    }

    [Fact]
    public void PassingOnReplacesWhatOneHeardOnlyBySomethingSurer()
    {
        var (host, _, child, parent) = World();
        var knowledge = host.Content.Knowledge;
        parent.Beliefs.Set("sandstone", "scratchable", true, 0.9);

        child.Beliefs.Set("sandstone", "scratchable", false, 0.95, KnowledgeSources.Heard, "inh-000099", 0);
        Assert.Null(InhabitantsSystem.PassableBelief(knowledge, parent, child, "teach"));

        child.Beliefs.Set("sandstone", "scratchable", false, 0.05, KnowledgeSources.Heard, "inh-000099", 0);
        Assert.Equal(("sandstone", "scratchable", true), InhabitantsSystem.PassableBelief(knowledge, parent, child, "teach") is { } b ? (b.TypeId, b.PropertyId, b.Belief.Value) : default);
    }

    [Fact]
    public void AFalseBeliefOfTheFamiliarOneIsPassedOnAsItIs()
    {
        // The world knows the truth, an inhabitant only believes (B2584): the parent thinks the stone can be eaten.
        var (host, _, child, parent) = World();
        Assert.False(host.Types.HasProperty("sandstone", "edible"));
        parent.Beliefs.Set("sandstone", "edible", true, 0.8);
        host.Objects.Spawn("sandstone", new Position(child.Position.X + 2, child.Position.Z));
        host.World.Step();

        Assert.True(child.Beliefs.TryGet("sandstone", "edible", out var heard));
        Assert.True(heard.Value);
        Assert.Equal(KnowledgeSources.Heard, heard.Source);
    }

    [Fact]
    public void WithNobodyWhoKnowsTheChildAsksTheDeciderWithItsLifeStageAndFamily()
    {
        var (host, port, child, parent) = World();
        child.Partners.Add("inh-000009"); // a tie the family view gives (here: a partner) so the request names family
        var stone = host.Objects.Spawn("sandstone", new Position(child.Position.X + 2, child.Position.Z));
        for (var t = 0; t < 5 && !port.Requests.Exists(r => r.Inhabitant.Id == child.Id); t++)
        {
            host.World.Step();
        }

        var request = Assert.Single(port.Requests, r => r.Inhabitant.Id == child.Id);
        Assert.Equal("child", request.Inhabitant.LifeStage);
        Assert.Contains(request.Inhabitant.Family!, t => t.Other == "inh-000009");
        Assert.False(child.Beliefs.About("sandstone").Any());
        Assert.NotNull(stone);
    }

    [Fact]
    public void AChildHasItsOwnLimitOfOpenQuestions()
    {
        var (host, port, child, _) = World();
        var limit = host.Content.Knowledge!.ChildQuestions!.MaxOpen;
        for (var i = 0; i < limit + 2; i++)
        {
            host.Objects.Spawn(i % 2 == 0 ? "sandstone" : "slate", new Position(child.Position.X + 2 + i, child.Position.Z));
        }

        host.World.Run(5);
        Assert.True(host.Decisions.OpenQuestionIds(child.Id).Count <= limit);
        Assert.NotNull(port);
    }

    // A child and an adult it trusts, 3 m apart; a decider that records and never answers.
    private static (SimulationHost Host, RecordingPort Port, Inhabitant Child, Inhabitant Parent) World()
    {
        var port = new RecordingPort();
        var host = SimulationHost.CreateEmpty(ContentDirectory, 5, port, "de");
        var model = host.Content.InhabitantModel;
        for (var i = 1; i <= 2; i++)
        {
            host.Inhabitants.Add(new Inhabitant($"inh-00000{i}", i == 1 ? "female" : "male", 1, new Position(i * 3, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
                model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
                model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0));
        }

        var child = host.Inhabitants.All.First();
        var parent = host.Inhabitants.All.Last();
        // Seven years old by its birth tick (the aging keeps the stage), the other grown up.
        child.BornTick = host.World.Tick - (long)Math.Round(7 * host.Aging!.TicksPerYear);
        child.LifeStage = "child";
        parent.LifeStage = "adult";
        TestData.Acquaint(child, parent);
        return (host, port, child, parent);
    }

    private sealed class RecordingPort : IDecisionPort
    {
        public List<DecisionRequest> Requests { get; } = [];

        public void Send(string requestId, string requestJson) => Requests.Add(ContractSerializer.Deserialize<DecisionRequest>(requestJson));

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
