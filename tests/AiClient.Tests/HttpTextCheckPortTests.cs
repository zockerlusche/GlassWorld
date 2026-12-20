using System.Net;
using System.Text;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;

namespace GlassWorld.AiClient.Tests;

/// <summary>
/// A3145 (B6 R13, GWTL #52681): the player's name through the AI text check. Only a verdict that allows the name
/// counts; every problem gives no verdict, so the game uses the name nowhere.
/// </summary>
public sealed class HttpTextCheckPortTests
{
    private static readonly Uri Service = new("http://127.0.0.1:50999/");
    private static readonly string Root = FindRoot();

    [Fact]
    public async Task AnAllowingVerdictForThisRequestCounts()
    {
        string? path = null;
        using var port = new HttpTextCheckPort(Service, "token", TimeSpan.FromSeconds(5), new FakeService(request =>
        {
            path = request.RequestUri!.AbsolutePath;
            return Ok(Example("text-check-response.allowed.json"));
        }));
        var answer = await port.CheckAsync(Request(), TestContext.Current.CancellationToken);
        Assert.Equal("/text-check", path);
        Assert.True(answer.Allowed);
        Assert.Null(answer.Problem);
    }

    [Fact]
    public async Task ARefusingVerdictIsNotAllowed()
    {
        using var port = new HttpTextCheckPort(Service, "token", TimeSpan.FromSeconds(5), new FakeService(_ => Ok(Example("text-check-response.refused.json"))));
        var answer = await port.CheckAsync(Request(), TestContext.Current.CancellationToken);
        Assert.False(answer.Allowed);
        Assert.Equal("hate", answer.Response!.SafetyCategory);
    }

    [Fact]
    public async Task EveryProblemGivesNoVerdictNeverAnAllowedName()
    {
        using var down = new HttpTextCheckPort(Service, "token", TimeSpan.FromSeconds(5), new FakeService(_ => throw new HttpRequestException("connection refused")));
        Assert.False((await down.CheckAsync(Request(), TestContext.Current.CancellationToken)).Allowed);

        using var busy = new HttpTextCheckPort(Service, "token", TimeSpan.FromSeconds(5), new FakeService(_ => new HttpResponseMessage(HttpStatusCode.GatewayTimeout) { Content = new StringContent("{}") }));
        var late = await busy.CheckAsync(Request(), TestContext.Current.CancellationToken);
        Assert.False(late.Allowed);
        Assert.Contains("504", late.Problem, StringComparison.Ordinal);

        using var broken = new HttpTextCheckPort(Service, "token", TimeSpan.FromSeconds(5), new FakeService(_ => Ok("{\"allowed\":true}")));
        Assert.False((await broken.CheckAsync(Request(), TestContext.Current.CancellationToken)).Allowed);

        var other = Example("text-check-response.allowed.json").Replace("3b8f2c1d-6e4a-4f7b-9c2d-1a5e8b7c6d40", "00000000-0000-4000-8000-000000000000", StringComparison.Ordinal);
        using var stranger = new HttpTextCheckPort(Service, "token", TimeSpan.FromSeconds(5), new FakeService(_ => Ok(other)));
        var answer = await stranger.CheckAsync(Request(), TestContext.Current.CancellationToken);
        Assert.False(answer.Allowed);
        Assert.Equal("response for another request", answer.Problem);
    }

    [Fact]
    public void OnlyTheLocalServiceIsAllowed() =>
        Assert.Throws<ArgumentException>(() => new HttpTextCheckPort(new Uri("http://localhost:50999/"), "token", TimeSpan.FromSeconds(5)));

    private static TextCheckRequest Request() => ContractSerializer.Deserialize<TextCheckRequest>(Example("text-check-request.player-name.json"));

    private static string Example(string name) => File.ReadAllText(Path.Combine(Root, "contracts", "examples", "valid", name));

    private static HttpResponseMessage Ok(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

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
}
