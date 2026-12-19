using System.Text.Json.Nodes;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3118 (TH171, B4a): the first pain is unknown and is learnt through a question, its consequence and remembering. The first
/// pain becomes one question (trigger unknown_feeling, occasion and feeling in the request); the answer's words stay as a belief
/// (memory feeling_believed), never a truth the core confirms. A pain already remembered asks nothing; the question goes out even
/// when the pain has eased by then; without the trigger in the decider data nothing is asked.
/// </summary>
public sealed class UnknownFeelingTests
{
    private const string Words = "Das brennt so komisch an der Hand.";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<string> WithoutTrigger = new(CopyWithoutTrigger);

    [Fact]
    public void TheFirstPainBecomesOneQuestionAndItsAnswerStaysAsABeliefWithItsWords()
    {
        var port = new ThinkingPort(Words);
        var (host, a) = One(ContentDirectory, port);
        var slip = host.Content.Pain!.ByEvent.Single(h => h.Event == "slipped");

        host.Inhabitants.Report(new WorldEvent("slipped", host.World.Tick, a.Id, "climb", "obj-000001"));
        host.World.Run(5);

        var asked = Assert.Single(port.Requests, r => r.Occasion == DecisionsSystem.UnknownFeeling);
        Assert.Equal(a.Id, asked.Inhabitant.Id);
        Assert.Equal((host.Content.Pain.FeltCondition, slip.Place), (asked.Feeling!.Condition, asked.Feeling.BodyPart));
        Assert.Null(host.Pain!.WonderOf(a.Id));
        var believed = Assert.Single(a.Memory.Events, e => e.Kind == DecisionsSystem.FeelingBelieved);
        Assert.Equal(Words, believed.Said);
        Assert.False(a.Beliefs.Knows(host.Content.Pain.FeltCondition), "no belief entry the core confirms");

        // A pain it already remembers is no longer unknown: no second question.
        host.World.Run(host.World.Calendar.Settings.TicksPerHour);
        host.Inhabitants.Report(new WorldEvent("slipped", host.World.Tick, a.Id, "climb", "obj-000001"));
        host.World.Run(5);
        Assert.Single(port.Requests, r => r.Occasion == DecisionsSystem.UnknownFeeling);
    }

    [Fact]
    public void TheQuestionGoesOutEvenWhenThePainHasEasedByThen()
    {
        var port = new ThinkingPort(Words);
        var (host, a) = One(ContentDirectory, port);
        host.Pain!.Restore(new PainState([], null, [new HeldWonder(a.Id, host.Content.Pain!.FeltCondition, "leg")]));

        host.World.Run(2);

        var asked = Assert.Single(port.Requests, r => r.Occasion == DecisionsSystem.UnknownFeeling);
        Assert.Equal((host.Content.Pain.FeltCondition, "leg"), (asked.Feeling!.Condition, asked.Feeling.BodyPart));
        Assert.DoesNotContain(asked.Inhabitant.Conditions ?? [], f => f.Condition == host.Content.Pain.FeltCondition);
    }

    [Fact]
    public void WithoutTheTriggerInTheDeciderDataNothingIsAsked()
    {
        var port = new ThinkingPort(Words);
        var (host, a) = One(WithoutTrigger.Value, port);

        host.Inhabitants.Report(new WorldEvent("slipped", host.World.Tick, a.Id, "climb", "obj-000001"));
        host.World.Run(5);

        Assert.DoesNotContain(port.Requests, r => r.Occasion == DecisionsSystem.UnknownFeeling);
        Assert.DoesNotContain(a.Memory.Events, e => e.Kind == DecisionsSystem.FeelingBelieved);
        Assert.NotNull(host.Pain!.WonderOf(a.Id));
    }

    [Fact]
    public void AWonderOfOneWhoIsGoneIsDropped()
    {
        var (host, _) = One(WithoutTrigger.Value, new ThinkingPort(Words));
        host.Pain!.Restore(new PainState([], null, [new HeldWonder("inh-000099", host.Content.Pain!.FeltCondition, "leg")]));

        host.World.Run(1);

        Assert.Null(host.Pain.WonderOf("inh-000099"));
    }

    // One adult in an empty world.
    private static (SimulationHost Host, Inhabitant A) One(string content, IDecisionPort port)
    {
        var host = SimulationHost.CreateEmpty(content, 5, port, "de");
        var model = host.Content.InhabitantModel;
        var a = new Inhabitant("inh-000001", "female", 25, new Position(3, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0)
        {
            LifeStage = "adult",
        };
        host.Inhabitants.Add(a);
        return (host, a);
    }

    private static string CopyWithoutTrigger()
    {
        var target = Path.Combine(Path.GetTempPath(), "glassworld-feeling-content-" + Path.GetRandomFileName());
        foreach (var file in Directory.EnumerateFiles(ContentDirectory, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(target, Path.GetRelativePath(ContentDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        var path = Path.Combine(target, "decider", "settings.json");
        var settings = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var triggers = settings["triggers"]!.AsArray();
        triggers.Remove(triggers.Single(t => (string?)t!["kind"] == DecisionsSystem.UnknownFeeling));
        File.WriteAllText(path, settings.ToJsonString());
        return target;
    }

    // Answers every request with its first option and a thought; keeps what was asked.
    private sealed class ThinkingPort(string thought) : IDecisionPort
    {
        private readonly Queue<PortMessage> _ready = new();

        public List<DecisionRequest> Requests { get; } = [];

        public void Send(string requestId, string requestJson)
        {
            var request = ContractSerializer.Deserialize<DecisionRequest>(requestJson);
            Requests.Add(request);
            var response = new DecisionResponse
            {
                ContractVersion = request.ContractVersion,
                RequestId = request.RequestId,
                Tick = request.Tick,
                OptionId = request.Options.First().OptionId,
                Expression = null,
                Rationale = "test",
                Thought = new Thought { Locale = request.DisplayLocale, Text = thought },
                Meta = new ResponseMeta { Source = ResponseMetaSource.Mock, Model = "test", LatencyMs = 0, Attempts = 1 },
            };
            _ready.Enqueue(new PortMessage(requestId, ContractSerializer.Serialize(response), IsError: false));
        }

        public IReadOnlyList<PortMessage> Receive(long tick)
        {
            var messages = _ready.ToList();
            _ready.Clear();
            return messages;
        }
    }
}
