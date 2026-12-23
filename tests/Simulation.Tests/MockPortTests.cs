using System.Text.Json.Nodes;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Decisions;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3255 (GWTL #56139, D4783): the mock reads of a request only what its answer needs. Its answer is the one it gave
/// when it read the whole contract, byte for byte; the schema check is on unless a caller turns it off; a broken
/// request fails with the name of what is missing even without the check.
/// </summary>
public sealed class MockPortTests
{
    private const int RealRequests = 200;
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly string Examples = Path.Combine(TestData.Root, "contracts", "examples");
    private static readonly Lazy<MockWeights> Weights = new(() =>
        ContractSerializer.Deserialize<MockWeights>(File.ReadAllText(Path.Combine(ContentDirectory, MockDecisionPort.WeightsFile))));

    public static TheoryData<string> ExampleRequests()
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.GetFiles(Path.Combine(Examples, "valid"), "decision-request.*.json").Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetFileName(file));
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ExampleRequests))]
    public void EveryExampleRequestGetsTheAnswerOfTheWholeContractRead(string file)
    {
        var json = File.ReadAllText(Path.Combine(Examples, "valid", file));
        var expected = AnswerAsBefore(json);
        Assert.Equal(expected, Answer(new MockDecisionPort(Weights.Value), json));
        Assert.Equal(expected, Answer(new MockDecisionPort(Weights.Value, validateRequests: false), json));
    }

    [Fact]
    public void ThereAreExampleRequests() => Assert.True(ExampleRequests().Count >= 10);

    [Fact]
    public void TheRequestsOfARealWorldGetTheAnswerOfTheWholeContractRead()
    {
        // The core's own requests of seed 7 on the start island, as many as the shared rule meets in a game - the answers
        // drive the world on, so the recorded requests are those the old mock would have seen too.
        var port = new RecordingPort(MockDecisionPort.FromContent(ContentDirectory));
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 7, port, "de", "start_island");
        for (var tick = 0; tick < 4 * 1440 && port.Requests.Count < RealRequests; tick++)
        {
            host.World.Step();
        }

        Assert.True(port.Requests.Count >= RealRequests, $"only {port.Requests.Count} requests");
        var light = new MockDecisionPort(Weights.Value, validateRequests: false);
        Assert.All(port.Requests, json => Assert.Equal(AnswerAsBefore(json), Answer(light, json)));
    }

    [Fact]
    public void TheSchemaCheckIsOnUnlessACallerTurnsItOff()
    {
        // A request the schema refuses (an unknown field) but that holds everything the answer needs.
        var node = JsonNode.Parse(File.ReadAllText(Path.Combine(Examples, "valid", "decision-request.hungry-berries.json")))!;
        node["not_in_the_contract"] = 1;
        var json = node.ToJsonString();
        Assert.Throws<ContractViolationException>(() => new MockDecisionPort().Send("r", json));
        Assert.Throws<ContractViolationException>(() => MockDecisionPort.FromContent(ContentDirectory).Send("r", json));
        Assert.NotEmpty(Answer(new MockDecisionPort(validateRequests: false), json));
    }

    [Theory]
    [InlineData("seed")]
    [InlineData("tick")]
    [InlineData("contract_version")]
    [InlineData("request_id")]
    [InlineData("options")]
    [InlineData("option_id")]
    [InlineData("action")]
    public void ABrokenRequestFailsWithTheNameOfWhatIsMissingEvenWithoutTheCheck(string missing)
    {
        var node = JsonNode.Parse(File.ReadAllText(Path.Combine(Examples, "valid", "decision-request.hungry-berries.json")))!.AsObject();
        if (node.ContainsKey(missing))
        {
            node.Remove(missing);
        }
        else
        {
            node["options"]!.AsArray()[0]!.AsObject().Remove(missing);
        }

        var port = new MockDecisionPort(validateRequests: false);
        var error = Assert.Throws<ContractViolationException>(() => port.Send("r", node.ToJsonString()));
        Assert.Contains(missing, error.Message, StringComparison.Ordinal);
        Assert.Empty(port.Receive(0));
    }

    /// <summary>The answer as the mock gave it before A3255: the whole contract read and checked, then the shared rule.</summary>
    private static string AnswerAsBefore(string json)
    {
        var request = ContractSerializer.Deserialize<DecisionRequest>(json);
        var response = new DecisionResponse
        {
            ContractVersion = request.ContractVersion,
            RequestId = request.RequestId,
            Tick = request.Tick,
            OptionId = MockDecisionPort.Pick(request.Options.Select(o => (o.OptionId, o.Action)), request.Seed, Weights.Value),
            Expression = null,
            Rationale = "mock",
            Thought = null,
            Meta = new ResponseMeta { Source = ResponseMetaSource.Mock, Model = "mock", LatencyMs = 0, Attempts = 1 },
        };
        return ContractSerializer.Serialize(response);
    }

    private static string Answer(MockDecisionPort port, string json)
    {
        port.Send("r", json);
        return Assert.Single(port.Receive(0)).Json;
    }

    private sealed class RecordingPort(MockDecisionPort mock) : IDecisionPort
    {
        public List<string> Requests { get; } = [];

        public void Send(string requestId, string requestJson)
        {
            Requests.Add(requestJson);
            mock.Send(requestId, requestJson);
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => mock.Receive(tick);
    }
}
