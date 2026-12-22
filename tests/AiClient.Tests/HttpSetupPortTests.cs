using System.Net;
using System.Text;
using GlassWorld.Contracts;

namespace GlassWorld.AiClient.Tests;

public sealed class HttpSetupPortTests
{
    private static readonly string Root = FindRoot();

    [Fact]
    public async Task TheSelfCheckIsReadFromGetSetupCheck()
    {
        var paths = new List<string>();
        using var port = NewPort(request =>
        {
            paths.Add(request.Method + " " + request.RequestUri!.AbsolutePath);
            return Json(HttpStatusCode.OK, Example("self-check.nodes-missing.json"));
        });

        var answer = await port.CheckAsync(TestContext.Current.CancellationToken);

        Assert.Null(answer.Problem);
        Assert.Equal(["GET /setup/check"], paths);
        var image = Assert.Single(answer.Check!.Checks, c => c.Ai == AiCheckAi.Image);
        Assert.Equal(AiCheckState.Problem, image.State);
        Assert.Equal("msg.selfcheck.image.nodes_missing.fix", image.FixKey);
        Assert.Equal(["UnetLoaderGGUF"], image.Detail);
    }

    [Fact]
    public async Task TheMeasurementIsReadFromGetBenchmark()
    {
        // A3183: the measured job time the game hands to the core.
        var paths = new List<string>();
        using var port = NewPort(request =>
        {
            paths.Add(request.Method + " " + request.RequestUri!.AbsolutePath);
            return Json(HttpStatusCode.OK, Example("benchmark-status.standard.json"));
        });

        var answer = await port.BenchmarkAsync(TestContext.Current.CancellationToken);

        Assert.Null(answer.Problem);
        Assert.Equal(["GET /benchmark"], paths);
        Assert.Equal(BenchmarkStatusState.Done, answer.Status!.State);
        Assert.Equal(2.9, answer.Status.Result!.Language!.SecondsPerJob);
    }

    [Fact]
    public async Task ABrokenMeasurementAnswerIsNoAnswer()
    {
        using var port = NewPort(_ => Json(HttpStatusCode.OK, "{\"state\": \"done\"}"));
        var answer = await port.BenchmarkAsync(TestContext.Current.CancellationToken);
        Assert.Null(answer.Status);
        Assert.NotNull(answer.Problem);
    }

    [Fact]
    public async Task TheReportIsReadFromPostDiagnostics()
    {
        var paths = new List<string>();
        using var port = NewPort(request =>
        {
            paths.Add(request.Method + " " + request.RequestUri!.AbsolutePath);
            return Json(HttpStatusCode.OK, Example("diagnostics-report.comfyui-down.json"));
        });

        var answer = await port.DiagnosticsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["POST /diagnostics"], paths);
        Assert.Equal("diagnostics-20261110-101500.md", answer.Report!.FileName);
        Assert.Contains("Self-check", answer.Report.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("self-check.unknown-ai.json")]
    [InlineData("diagnostics-report.path-in-name.json")]
    public async Task AnAnswerAgainstTheContractIsNoAnswer(string invalid)
    {
        using var port = NewPort(_ => Json(HttpStatusCode.OK, File.ReadAllText(Path.Combine(Root, "contracts", "examples", "invalid", invalid))));

        var check = await port.CheckAsync(TestContext.Current.CancellationToken);
        var report = await port.DiagnosticsAsync(TestContext.Current.CancellationToken);

        Assert.Null(check.Check);
        Assert.Null(report.Report);
        Assert.NotNull(check.Problem);
        Assert.NotNull(report.Problem);
    }

    [Fact]
    public async Task AServiceProblemNeverThrows()
    {
        using var down = NewPort(_ => throw new HttpRequestException("refused"));
        using var error = NewPort(_ => Json(HttpStatusCode.ServiceUnavailable, "{}"));

        Assert.Null((await down.CheckAsync(TestContext.Current.CancellationToken)).Check);
        Assert.Null((await down.DiagnosticsAsync(TestContext.Current.CancellationToken)).Report);
        Assert.Equal("service answered 503", (await error.CheckAsync(TestContext.Current.CancellationToken)).Problem);
    }

    [Fact]
    public async Task OllamaIsStartedOnlyWithTheConsentInTheBody()
    {
        // A3108: the service starts the player's Ollama only with {"consent": true}; the answer is its setup status.
        var seen = new List<string>();
        using var port = NewPort(request =>
        {
            using var body = new StreamReader(request.Content!.ReadAsStream());
            seen.Add(request.Method + " " + request.RequestUri!.AbsolutePath + " " + body.ReadToEnd());
            return Json(HttpStatusCode.Accepted, Example("ollama-setup-status.running-external.json"));
        });

        var answer = await port.StartOllamaAsync(TestContext.Current.CancellationToken);

        Assert.Null(answer.Problem);
        Assert.Equal(["POST /setup/ollama/start {\"consent\": true}"], seen);
        Assert.Equal(OllamaSetupStatusState.Running, answer.Status!.State);
    }

    [Fact]
    public async Task ARefusedOrBrokenStartIsNoAnswerAndNeverThrows()
    {
        using var refused = NewPort(_ => Json(HttpStatusCode.UnprocessableEntity, "{\"code\": \"bad_request\"}"));
        Assert.Equal("service answered 422", (await refused.StartOllamaAsync(TestContext.Current.CancellationToken)).Problem);
        using var broken = NewPort(_ => Json(HttpStatusCode.Accepted, "{\"state\": \"running\"}"));
        var answer = await broken.StartOllamaAsync(TestContext.Current.CancellationToken);
        Assert.Null(answer.Status);
        Assert.StartsWith("invalid status", answer.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyTheLocalServiceIsAsked() =>
        Assert.Throws<ArgumentException>(() => new HttpSetupPort(new Uri("http://example.org/"), "token", TimeSpan.FromSeconds(1)));

    private static HttpSetupPort NewPort(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(new Uri("http://127.0.0.1:5000/"), "token", TimeSpan.FromSeconds(5), new FakeService(respond));

    private static string Example(string name) => File.ReadAllText(Path.Combine(Root, "contracts", "examples", "valid", name));

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "GlassWorld.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new DirectoryNotFoundException("Repository root not found.");
    }

    private sealed class FakeService(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    [Fact]
    public void AnInvalidItemIsLeftOutAndNamedAndTheRestOfThePageStays()
    {
        // A3109: one invalid item (a dream text over the contract's 280 characters) used to throw the whole night page away
        // without a trace - the scene then showed nothing all night.
        var page = File.ReadAllText(Path.Combine(Root, "contracts", "examples", "valid", "night-items.dream.json"));
        var node = System.Text.Json.Nodes.JsonNode.Parse(page)!.AsObject();
        var good = node["items"]![0]!.DeepClone();
        var bad = node["items"]![0]!.DeepClone();
        bad["seq"] = 3;
        bad["dream"]!["text"] = new string('a', 400);
        node["items"] = new System.Text.Json.Nodes.JsonArray(good, bad);
        var body = node.ToJsonString();

        var problems = Contracts.Validation.ContractValidator.Validate("night-items", body);
        Assert.NotEmpty(problems);
        var answer = HttpSetupPort.Salvage(body, problems);
        Assert.Null(answer.Problem);
        Assert.Equal([2L], answer.Items!.Items.Select(i => (long)i.Seq));
        var skipped = Assert.Single(answer.Skipped!);
        Assert.StartsWith("item 3 (\"review\"):", skipped, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("nicht json")]
    [InlineData("{\"contract_version\": \"0.2\", \"session\": \"a\", \"session\": \"b\", \"phase\": \"night\", \"items\": []}")]
    public void ABrokenPageIsReportedAndNeverThrows(string body)
    {
        // Review GWTL #51781: not JSON, or a key twice (System.Text.Json refuses what the validator lets through).
        var answer = HttpSetupPort.Salvage(body, ["broken"]);
        Assert.Null(answer.Items);
        Assert.StartsWith("invalid night items:", answer.Problem, StringComparison.Ordinal);
    }
}
