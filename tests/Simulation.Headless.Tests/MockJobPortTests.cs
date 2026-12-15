using System.Text.Json;
using System.Text.Json.Nodes;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Decisions;

namespace GlassWorld.Simulation.Headless.Tests;

/// <summary>
/// A2843 (D3723 B10): the headless run's job mock answers by the rules of the AI service's mocks - the shared cases of
/// <c>tests/mock/job-cases.json</c> (the service checks them in test_mock_jobs.py) - and like the service's queue.
/// </summary>
public sealed class MockJobPortTests
{
    private static readonly string Content = ContentFolder.Find();
    private static readonly JsonArray Cases = JsonNode.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(Content)!, "tests", "mock", "job-cases.json")))!["cases"]!.AsArray();

    public static TheoryData<string> CaseIds() => [.. Cases.Select(c => c!["id"]!.GetValue<string>())];

    [Theory]
    [MemberData(nameof(CaseIds))]
    public void TheMockGivesTheSharedAnswer(string id)
    {
        var item = Cases.Single(c => c!["id"]!.GetValue<string>() == id)!;
        var job = item["job"]!.ToJsonString();

        var status = JsonNode.Parse(MockJobPort.FromContent(Content).Answer(job))!;

        Assert.Equal("done", status["state"]!.GetValue<string>());
        Assert.Equal(item["job"]!["request_id"]!.GetValue<string>(), status["job_id"]!.GetValue<string>());
        Assert.Equal(("mock", "mock"), (status["provenance"]!["source"]!.GetValue<string>(), status["provenance"]!["model"]!.GetValue<string>()));
        Assert.True(SameValue(item["result"], status["result"]), $"{id}: expected {item["result"]!.ToJsonString()}, got {status["result"]!.ToJsonString()}");
    }

    [Fact]
    public void TheCasesCoverEveryKindTheMockAnswers()
    {
        Assert.Equal(
            ["build_plan", "chronicle", "dialogue", "invention", "memory", "process", "question", "review"],
            Cases.Select(c => c!["job"]!["kind"]!.GetValue<string>()).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AJobComesBackOnTheNextReceiveAndANightKindWaitsForTheNight()
    {
        var port = MockJobPort.FromContent(Content);
        port.Submit("q", Job("question"));
        port.Submit("r", Job("review"));

        Assert.Equal(["q"], port.Receive(10).Select(m => m.RequestId));
        Assert.Empty(port.Receive(11));

        port.SetPhase(JobPhase.Night, 12);
        var review = Assert.Single(port.Receive(12));
        Assert.Equal(("r", false), (review.RequestId, review.IsError));
        Assert.Equal(JobState.Done, ContractSerializer.Deserialize<JobStatus>(review.Json).State);
        Assert.Empty(port.Receive(13));
    }

    [Fact]
    public void APictureFailsAsOnAMachineWithoutAnImageModel()
    {
        var port = MockJobPort.FromContent(Content);
        port.SetPhase(JobPhase.Night, 1);
        port.Submit("i", File.ReadAllText(Example("image-vessel")));

        var json = Assert.Single(port.Receive(2)).Json;
        var status = JsonNode.Parse(json)!;

        Assert.Equal(JobState.Failed, ContractSerializer.Deserialize<JobStatus>(json).State);
        Assert.Equal(("model_unavailable", false), (status["error"]!["code"]!.GetValue<string>(), status["error"]!["retryable"]!.GetValue<bool>()));
        Assert.Null(status["result"]);
    }

    private static string Job(string kind) => Cases.First(c => c!["job"]!["kind"]!.GetValue<string>() == kind)!["job"]!.ToJsonString();

    private static string Example(string name) => Path.Combine(Path.GetDirectoryName(Content)!, "contracts", "examples", "valid", $"generation-job.{name}.json");

    /// <summary>JSON equality with numbers compared by value (0.3 and 0.30 are the same answer).</summary>
    private static bool SameValue(JsonNode? expected, JsonNode? actual)
    {
        if (expected is null || actual is null)
        {
            return expected is null && actual is null;
        }

        return (expected, actual) switch
        {
            (JsonObject e, JsonObject a) => e.Count == a.Count && e.All(p => a.TryGetPropertyValue(p.Key, out var v) && SameValue(p.Value, v)),
            (JsonArray e, JsonArray a) => e.Count == a.Count && e.Zip(a).All(p => SameValue(p.First, p.Second)),
            (JsonValue e, JsonValue a) when e.GetValueKind() == JsonValueKind.Number && a.GetValueKind() == JsonValueKind.Number =>
                e.GetValue<double>() == a.GetValue<double>(),
            (JsonValue e, JsonValue a) => e.ToJsonString() == a.ToJsonString(),
            _ => false,
        };
    }
}
