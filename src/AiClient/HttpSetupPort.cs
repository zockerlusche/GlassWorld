using System.Net.Http.Headers;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;

namespace GlassWorld.AiClient;

/// <summary>An answer of the self-check: the checks per AI, or why there are none.</summary>
/// <param name="Check">Valid self-check; null on any problem.</param>
/// <param name="Problem">Why there is none (for the log, never shown as such); null when there is one.</param>
public sealed record SelfCheckAnswer(SelfCheck? Check, string? Problem);

/// <summary>An answer of <c>GET /benchmark</c>: the service's measurement run (B7 S7), or why there is no answer.</summary>
/// <param name="Status">Valid status; null on any problem.</param>
/// <param name="Problem">Short reason (log only) when <paramref name="Status"/> is null.</param>
public sealed record BenchmarkAnswer(BenchmarkStatus? Status, string? Problem);

/// <summary>An answer of <c>GET /phase</c>: how far the compute night is, or why there is no answer.</summary>
/// <param name="Status">Valid status; null on any problem.</param>
/// <param name="Problem">Why there is none (for the log); null when there is one.</param>
public sealed record PhaseAnswer(PhaseStatus? Status, string? Problem);

/// <summary>An answer of <c>GET /night/items</c>: what the night's jobs are about, or why there is no answer.</summary>
/// <param name="Items">Valid page of the night list (without the items left out); null when the page itself is unusable.</param>
/// <param name="Problem">Why there is none (for the log); null when there is one.</param>
/// <param name="Skipped">A3109: items of the page left out because they were invalid, each with its problem (empty: none).</param>
public sealed record NightItemsAnswer(NightItems? Items, string? Problem, IReadOnlyList<string>? Skipped = null);

/// <summary>An answer of <c>POST /setup/ollama/start</c> (A3108): the state of Ollama after the request, or why there is none.</summary>
/// <param name="Status">Valid status (starting, running, failed ...); null on any problem.</param>
/// <param name="Problem">Why there is none (for the log); null when there is one.</param>
public sealed record OllamaStartAnswer(OllamaSetupStatus? Status, string? Problem);

/// <summary>A3102: the service's answer to the player's image AI choice (<c>image-choice</c>), or why there is none.</summary>
public sealed record ImageChoiceAnswer(ImageChoice? Choice, string? Problem);

/// <summary>An answer of the diagnostics endpoint: the report, or why there is none.</summary>
/// <param name="Report">Valid report (file name in the service's log folder and its text); null on any problem.</param>
/// <param name="Problem">Why there is none (for the log); null when there is one.</param>
public sealed record DiagnosticsAnswer(DiagnosticsReport? Report, string? Problem);

/// <summary>
/// The AI service's setup endpoints for the player (W1703, Bogen 35 R11): <c>GET /setup/check</c> (per AI a
/// state with text and fix hint as keys) and <c>POST /diagnostics</c> (a report without tokens or user paths).
/// Every answer is checked against its contract; any problem gives no answer and never throws, so the game
/// keeps running calmly (W1703 rule 3).
/// </summary>
public sealed class HttpSetupPort : IDisposable
{
    private readonly HttpClient _http;

    /// <summary>Creates the port for a running service.</summary>
    /// <param name="baseAddress">Service address, <c>http://127.0.0.1:&lt;port&gt;/</c>.</param>
    /// <param name="token">Session token, never logged.</param>
    /// <param name="clientTimeout">Safety limit per call.</param>
    /// <param name="handler">Optional message handler (tests).</param>
    public HttpSetupPort(Uri baseAddress, string token, TimeSpan clientTimeout, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);
        ArgumentException.ThrowIfNullOrEmpty(token);
        if (baseAddress.Host != "127.0.0.1")
        {
            throw new ArgumentException("The AI service address must be http://127.0.0.1:<port>/.", nameof(baseAddress));
        }

        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.BaseAddress = baseAddress;
        _http.Timeout = clientTimeout;
        _http.DefaultRequestHeaders.Add(HttpDecisionPort.TokenHeader, token);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    /// <summary>The service answers both at once; the report gathers some status first, so allow a little longer.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    /// <summary>Port for a started service.</summary>
    public static HttpSetupPort ForService(AiServiceProcess service)
    {
        ArgumentNullException.ThrowIfNull(service);
        return new HttpSetupPort(service.BaseAddress, service.Token, Timeout);
    }

    /// <summary>Asks for the self-check; never throws for service problems.</summary>
    public async Task<SelfCheckAnswer> CheckAsync(CancellationToken cancellation = default)
    {
        var (body, problem) = await SendAsync(HttpMethod.Get, "setup/check", cancellation).ConfigureAwait(false);
        if (body is null)
        {
            return new SelfCheckAnswer(null, problem);
        }

        var problems = ContractValidator.Validate("self-check", body);
        return problems.Count > 0
            ? new SelfCheckAnswer(null, "invalid self-check: " + string.Join("; ", problems.Take(3)))
            : new SelfCheckAnswer(ContractSerializer.Deserialize<SelfCheck>(body), null);
    }

    /// <summary>A3183: asks for the service's measurement run - the measured time of one AI job (B7 S7); never throws.</summary>
    public async Task<BenchmarkAnswer> BenchmarkAsync(CancellationToken cancellation = default)
    {
        var (body, problem) = await SendAsync(HttpMethod.Get, "benchmark", cancellation).ConfigureAwait(false);
        if (body is null)
        {
            return new BenchmarkAnswer(null, problem);
        }

        var problems = ContractValidator.Validate("benchmark-status", body);
        return problems.Count > 0
            ? new BenchmarkAnswer(null, "invalid benchmark status: " + string.Join("; ", problems.Take(3)))
            : new BenchmarkAnswer(ContractSerializer.Deserialize<BenchmarkStatus>(body), null);
    }

    /// <summary>Asks how far the compute night is (B7, D637 R14: the morning fades in when nothing is left); never throws.</summary>
    public async Task<PhaseAnswer> PhaseAsync(CancellationToken cancellation = default)
    {
        var (body, problem) = await SendAsync(HttpMethod.Get, "phase", cancellation).ConfigureAwait(false);
        if (body is null)
        {
            return new PhaseAnswer(null, problem);
        }

        var problems = ContractValidator.Validate("phase-status", body);
        return problems.Count > 0
            ? new PhaseAnswer(null, "invalid phase status: " + string.Join("; ", problems.Take(3)))
            : new PhaseAnswer(ContractSerializer.Deserialize<PhaseStatus>(body), null);
    }

    /// <summary>Asks for the night list after <paramref name="since"/> (B7 R10, for the dream images); never throws.</summary>
    public async Task<NightItemsAnswer> NightItemsAsync(long since, CancellationToken cancellation = default)
    {
        var path = "night/items?since=" + Math.Max(0, since).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var (body, problem) = await SendAsync(HttpMethod.Get, path, cancellation).ConfigureAwait(false);
        if (body is null)
        {
            return new NightItemsAnswer(null, problem);
        }

        var problems = ContractValidator.Validate("night-items", body);
        if (problems.Count == 0)
        {
            return new NightItemsAnswer(ContractSerializer.Deserialize<NightItems>(body), null);
        }

        // A3109: an invalid item used to throw the whole page away without a trace (the scene then showed nothing all
        // night). Each item is checked on its own; the valid ones stay, the others are left out and named.
        return Salvage(body, problems);
    }

    /// <summary>A3109: the valid items of an invalid page, and the items left out with their problems; null items when the page itself is broken.</summary>
    internal static NightItemsAnswer Salvage(string body, IReadOnlyList<string> pageProblems)
    {
        ArgumentNullException.ThrowIfNull(pageProblems);
        var broken = new NightItemsAnswer(null, "invalid night items: " + string.Join("; ", pageProblems.Take(3)));
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(body) is not System.Text.Json.Nodes.JsonObject page || page["items"] is not System.Text.Json.Nodes.JsonArray items)
            {
                return broken;
            }

            // One page without items as the template, so each item is checked alone without cloning the whole page each
            // time (review GWTL #51781: up to 512 items on the game thread).
            var template = page.DeepClone().AsObject();
            template.Remove("items");
            var kept = new System.Text.Json.Nodes.JsonArray();
            var skipped = new List<string>();
            foreach (var item in items.ToList())
            {
                var single = template.DeepClone().AsObject();
                single["items"] = new System.Text.Json.Nodes.JsonArray(item?.DeepClone());
                var itemProblems = ContractValidator.Validate("night-items", single.ToJsonString());
                if (itemProblems.Count == 0)
                {
                    kept.Add(item?.DeepClone());
                }
                else
                {
                    // As raw JSON: an invalid item may carry a seq or kind that is no number or string.
                    skipped.Add($"item {item?["seq"]?.ToJsonString() ?? "?"} ({item?["kind"]?.ToJsonString() ?? "?"}): {string.Join("; ", itemProblems.Take(2))}");
                }
            }

            page["items"] = kept;
            var rest = page.ToJsonString();
            var left = ContractValidator.Validate("night-items", rest);
            return left.Count > 0
                ? new NightItemsAnswer(null, "invalid night items: " + string.Join("; ", left.Take(3)), skipped)
                : new NightItemsAnswer(ContractSerializer.Deserialize<NightItems>(rest), null, skipped);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or ArgumentException or InvalidOperationException)
        {
            // Not JSON at all, or a key twice (System.Text.Json refuses what the validator let through): never throws
            // (NightItemsAsync promises it, and the scene asks from an async void).
            return broken;
        }
    }

    /// <summary>Asks for a diagnostics report; never throws for service problems.</summary>
    public async Task<DiagnosticsAnswer> DiagnosticsAsync(CancellationToken cancellation = default)
    {
        var (body, problem) = await SendAsync(HttpMethod.Post, "diagnostics", cancellation).ConfigureAwait(false);
        if (body is null)
        {
            return new DiagnosticsAnswer(null, problem);
        }

        var problems = ContractValidator.Validate("diagnostics-report", body);
        return problems.Count > 0
            ? new DiagnosticsAnswer(null, "invalid report: " + string.Join("; ", problems.Take(3)))
            : new DiagnosticsAnswer(ContractSerializer.Deserialize<DiagnosticsReport>(body), null);
    }

    /// <summary>
    /// A3108: asks the service to start the player's installed Ollama - only after the player agreed in the game (the body
    /// carries the consent the service demands); never throws for service problems.
    /// </summary>
    public async Task<OllamaStartAnswer> StartOllamaAsync(CancellationToken cancellation = default)
    {
        var (body, problem) = await SendAsync(HttpMethod.Post, "setup/ollama/start", cancellation, "{\"consent\": true}").ConfigureAwait(false);
        return Status(body, problem);
    }

    /// <summary>
    /// A3102: tells the service the player's image AI choice at once (<c>POST /setup/image</c>, no restart): 'auto' = their
    /// own ComfyUI when ready, 'off' = plain pictures. The answer is checked against <c>image-choice</c>; never throws for
    /// service problems.
    /// </summary>
    /// <param name="choice">'auto' or 'off'.</param>
    /// <param name="cancellation">Stops the request.</param>
    public async Task<ImageChoiceAnswer> SetImageChoiceAsync(string choice, CancellationToken cancellation = default)
    {
        if (choice is not ("auto" or "off"))
        {
            throw new ArgumentOutOfRangeException(nameof(choice), choice, "auto or off");
        }

        var json = "{\"contract_version\": \"" + ContractInfo.Version + "\", \"choice\": \"" + choice + "\"}";
        var (body, problem) = await SendAsync(HttpMethod.Post, "setup/image", cancellation, json).ConfigureAwait(false);
        if (body is null)
        {
            return new ImageChoiceAnswer(null, problem);
        }

        var problems = ContractValidator.Validate("image-choice", body);
        return problems.Count > 0
            ? new ImageChoiceAnswer(null, "invalid choice: " + string.Join("; ", problems.Take(3)))
            : new ImageChoiceAnswer(ContractSerializer.Deserialize<ImageChoice>(body), null);
    }

    /// <summary>
    /// A3108 (review GWTL #54132): how often the game asks how the start goes. The service answers the start at once with
    /// 'starting' and gives up after its <c>ollama_start_timeout_s</c> (60 s by default, ai-service/config.py).
    /// </summary>
    public static readonly TimeSpan OllamaStartPoll = TimeSpan.FromSeconds(1);

    /// <summary>A3108: how long the game waits for the start's outcome at most - a little longer than the service's 60 s.</summary>
    public static readonly TimeSpan OllamaStartLimit = TimeSpan.FromSeconds(75);

    /// <summary>A3108: <c>GET /setup/ollama</c> - the state of Ollama now; never throws for service problems.</summary>
    public async Task<OllamaStartAnswer> OllamaStatusAsync(CancellationToken cancellation = default)
    {
        var (body, problem) = await SendAsync(HttpMethod.Get, "setup/ollama", cancellation).ConfigureAwait(false);
        return Status(body, problem);
    }

    /// <summary>
    /// A3108 (review GWTL #54132): starts Ollama and asks <c>GET /setup/ollama</c> every <paramref name="poll"/> until it is no
    /// longer 'starting' (or <paramref name="limit"/> passed), so a start that fails after some seconds is not silent.
    /// </summary>
    /// <param name="poll">Time between two questions (<see cref="OllamaStartPoll"/>).</param>
    /// <param name="limit">Longest wait (<see cref="OllamaStartLimit"/>); then the last answer counts.</param>
    /// <param name="delay">Waits (tests pass one that does not); null = <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</param>
    /// <param name="cancellation">Stops the waiting.</param>
    public async Task<OllamaStartAnswer> StartOllamaAndWaitAsync(TimeSpan poll, TimeSpan limit, Func<TimeSpan, CancellationToken, Task>? delay = null, CancellationToken cancellation = default)
    {
        var wait = delay ?? Task.Delay;
        var answer = await StartOllamaAsync(cancellation).ConfigureAwait(false);
        for (var waited = TimeSpan.Zero; answer.Status?.State == OllamaSetupStatusState.Starting && waited < limit; waited += poll)
        {
            try
            {
                await wait(poll, cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return answer;
            }

            answer = await OllamaStatusAsync(cancellation).ConfigureAwait(false);
        }

        return answer;
    }

    /// <inheritdoc/>
    public void Dispose() => _http.Dispose();

    private static OllamaStartAnswer Status(string? body, string? problem)
    {
        if (body is null)
        {
            return new OllamaStartAnswer(null, problem);
        }

        var problems = ContractValidator.Validate("ollama-setup-status", body);
        return problems.Count > 0
            ? new OllamaStartAnswer(null, "invalid status: " + string.Join("; ", problems.Take(3)))
            : new OllamaStartAnswer(ContractSerializer.Deserialize<OllamaSetupStatus>(body), null);
    }

    private async Task<(string? Body, string? Problem)> SendAsync(HttpMethod method, string path, CancellationToken cancellation, string? json = null)
    {
        try
        {
            using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
            if (json is not null)
            {
                request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            }

            using var response = await _http.SendAsync(request, cancellation).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? (body, null) : (null, $"service answered {(int)response.StatusCode}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or ObjectDisposedException)
        {
            return (null, "AI service not reachable (" + ex.GetType().Name + ")");
        }
    }
}
