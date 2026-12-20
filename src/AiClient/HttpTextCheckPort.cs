using System.Net.Http.Headers;
using System.Text;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;

namespace GlassWorld.AiClient;

/// <summary>The AI text check's verdict on a text, or why there is none.</summary>
/// <param name="Response">Valid response for exactly this request; null on any problem.</param>
/// <param name="Problem">Why there is no verdict (for the log, never shown); null when there is one.</param>
public sealed record TextCheckAnswer(TextCheckResponse? Response, string? Problem)
{
    /// <summary>True only with a verdict that allows the text; no verdict counts as not allowed (GWTL #52681).</summary>
    public bool Allowed => Response is { Allowed: true };
}

/// <summary>
/// Asks the AI service whether a text the player enters outside the world may be used (<c>POST /text-check</c>,
/// A3145, B6 R13): the player's name in the settings, after the prefilter. Every answer is checked against the
/// contract and must echo the request; any problem gives no verdict, and the game then uses the name nowhere until a
/// later check passes (GWTL #52681 A).
/// </summary>
public sealed class HttpTextCheckPort : IDisposable
{
    private readonly HttpClient _http;

    /// <summary>Creates the port for a running service.</summary>
    /// <param name="baseAddress">Service address, <c>http://127.0.0.1:&lt;port&gt;/</c>.</param>
    /// <param name="token">Session token, never logged.</param>
    /// <param name="clientTimeout">Safety limit per call; the service answers within the request's deadline.</param>
    /// <param name="handler">Optional message handler (tests).</param>
    public HttpTextCheckPort(Uri baseAddress, string token, TimeSpan clientTimeout, HttpMessageHandler? handler = null)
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

    /// <summary>Port for a started service (deadline plus the same safety margin as decisions).</summary>
    public static HttpTextCheckPort ForService(AiServiceProcess service, int deadlineMs)
    {
        ArgumentNullException.ThrowIfNull(service);
        return new HttpTextCheckPort(service.BaseAddress, service.Token, TimeSpan.FromMilliseconds(deadlineMs) + HttpDecisionPort.SafetyMargin);
    }

    /// <summary>Asks for a verdict; never throws for service problems (they give an answer without verdict).</summary>
    public async Task<TextCheckAnswer> CheckAsync(TextCheckRequest request, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            using var content = new StringContent(ContractSerializer.Serialize(request), Encoding.UTF8, "application/json");
            using var response = await _http.PostAsync(new Uri("text-check", UriKind.Relative), content, cancellation).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new TextCheckAnswer(null, $"service answered {(int)response.StatusCode}");
            }

            return Check(request, body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or ObjectDisposedException)
        {
            return new TextCheckAnswer(null, "AI service not reachable (" + ex.GetType().Name + ")");
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _http.Dispose();

    /// <summary>A body counts only if it matches the contract and answers exactly this request.</summary>
    internal static TextCheckAnswer Check(TextCheckRequest request, string body)
    {
        var problems = ContractValidator.Validate("text-check-response", body);
        if (problems.Count > 0)
        {
            return new TextCheckAnswer(null, "invalid response: " + string.Join("; ", problems.Take(3)));
        }

        var response = ContractSerializer.Deserialize<TextCheckResponse>(body);
        return response.RequestId == request.RequestId
            ? new TextCheckAnswer(response, null)
            : new TextCheckAnswer(null, "response for another request");
    }
}
