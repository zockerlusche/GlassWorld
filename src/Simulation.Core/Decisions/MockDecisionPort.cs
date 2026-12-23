using System.Text.Json;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;

namespace GlassWorld.Simulation.Decisions;

/// <summary>
/// Test double for the decider (CI has no GPU, ADR-0006): answers every request at the next tick with an
/// option picked by the generic mock rule shared with the AI service (Bogen 34 R26,
/// <c>ai-service/src/glassworld_ai/decider/mock.py</c>, vectors in <c>tests/mock/cases.json</c>). Weights per
/// action come from <c>content/ai/mock-weights.json</c>. Deterministic and independent of the world's
/// streams: the only randomness is the request's own seed. It knows nothing about the world and never
/// invents options.
/// <para>A3255 (GWTL #56139, D4783): it reads of a request only what its answer needs (contract version, request id,
/// tick, seed, every option's id and action), not the whole contract. The schema check of the request is on unless a
/// caller turns it off by name (the game without AI, the perf bench): there it cost 3-40 ms in the tick, on the main
/// thread. Without it a request that lacks one of these fields still fails, naming the field.</para>
/// </summary>
public sealed class MockDecisionPort : IDecisionPort
{
    /// <summary>The weights file below the content folder.</summary>
    public const string WeightsFile = "ai/mock-weights.json";

    private const string RequestSchema = "decision-request";

    private readonly Queue<PortMessage> _ready = new();
    private readonly Dictionary<string, long> _permille;
    private readonly long _defaultPermille;
    private readonly bool _validateRequests;

    /// <summary>Every action weighs 1000 permille (tests without a content folder).</summary>
    /// <param name="validateRequests">Check every request against its schema (default); off only where a caller says so.</param>
    public MockDecisionPort(bool validateRequests = true)
        : this(new MockWeights { DefaultPermille = 1000 }, validateRequests)
    {
    }

    /// <summary>Picks by the given weights.</summary>
    /// <param name="weights">The weight of each action (permille).</param>
    /// <param name="validateRequests">Check every request against its schema (default); off only where a caller says so.</param>
    public MockDecisionPort(MockWeights weights, bool validateRequests = true)
    {
        ArgumentNullException.ThrowIfNull(weights);
        (_permille, _defaultPermille) = Table(weights);
        _validateRequests = validateRequests;
    }

    /// <summary>The mock with the weights from <c>content/ai/mock-weights.json</c>.</summary>
    /// <param name="contentDirectory">The content folder.</param>
    /// <param name="validateRequests">Check every request against its schema (default); off only where a caller says so.</param>
    public static MockDecisionPort FromContent(string contentDirectory, bool validateRequests = true) =>
        new(ContractSerializer.Deserialize<MockWeights>(File.ReadAllText(Path.Combine(contentDirectory, WeightsFile))), validateRequests);

    /// <summary>
    /// The shared rule: options sorted by option id (ordinal); total = sum of their weights; total 0 gives
    /// the option with the action idle, else the first by id; otherwise pick = seed mod total and the first
    /// option whose running sum exceeds pick wins. No branch for any single option (A3).
    /// </summary>
    public static string Pick(IEnumerable<(string OptionId, string Action)> options, long seed, MockWeights weights)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(weights);
        var (permille, defaultPermille) = Table(weights);
        return Pick(options, seed, permille, defaultPermille);
    }

    private static (Dictionary<string, long> Permille, long Default) Table(MockWeights weights) =>
        (weights.Weights.ToDictionary(w => w.Action, w => (long)w.Permille, StringComparer.Ordinal), weights.DefaultPermille);

    private static string Pick(IEnumerable<(string OptionId, string Action)> options, long seed, Dictionary<string, long> permille, long defaultPermille)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seed);
        var ordered = options.OrderBy(o => o.OptionId, StringComparer.Ordinal).ToList();
        if (ordered.Count == 0)
        {
            throw new ArgumentException("No options to choose from.", nameof(options));
        }

        long Of(string action) => permille.TryGetValue(action, out var p) ? p : defaultPermille;
        var total = ordered.Sum(o => Of(o.Action));
        if (total == 0)
        {
            return ordered.FirstOrDefault(o => string.Equals(o.Action, "idle", StringComparison.Ordinal)).OptionId ?? ordered[0].OptionId;
        }

        var target = seed % total;
        long running = 0;
        foreach (var (optionId, action) in ordered)
        {
            running += Of(action);
            if (running > target)
            {
                return optionId;
            }
        }

        throw new InvalidOperationException("Unreachable: the running sum reaches the total.");
    }

    /// <inheritdoc/>
    public void Send(string requestId, string requestJson)
    {
        ArgumentNullException.ThrowIfNull(requestJson);
        if (_validateRequests && ContractValidator.Validate(RequestSchema, requestJson) is { Count: > 0 } errors)
        {
            throw new ContractViolationException(RequestSchema, errors);
        }

        var request = Read(requestJson);
        var chosen = Pick(request.Options, request.Seed, _permille, _defaultPermille);
        var response = new DecisionResponse
        {
            ContractVersion = request.ContractVersion,
            RequestId = request.RequestId,
            Tick = request.Tick,
            OptionId = chosen,
            Expression = null,
            Rationale = "mock",
            Thought = null,
            Meta = new ResponseMeta { Source = ResponseMetaSource.Mock, Model = "mock", LatencyMs = 0, Attempts = 1 },
        };
        _ready.Enqueue(new PortMessage(requestId, ContractSerializer.Serialize(response), IsError: false));
    }

    /// <summary>
    /// What the answer needs of a request, read without the whole contract (A3255). A missing or mistyped field fails
    /// with its name - never a quiet first option.
    /// </summary>
    private static (string ContractVersion, string RequestId, long Tick, long Seed, List<(string OptionId, string Action)> Options) Read(string requestJson)
    {
        using var document = JsonDocument.Parse(requestJson);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw Broken("the request is not a JSON object");
        }

        var options = new List<(string OptionId, string Action)>();
        foreach (var option in Field(root, "options", JsonValueKind.Array).EnumerateArray())
        {
            if (option.ValueKind != JsonValueKind.Object)
            {
                throw Broken("an entry of 'options' is not an object");
            }

            options.Add((Text(option, "option_id", "options[].option_id"), Text(option, "action", "options[].action")));
        }

        return (Text(root, "contract_version"), Text(root, "request_id"), Whole(root, "tick"), Whole(root, "seed"), options);
    }

    private static JsonElement Field(JsonElement parent, string name, JsonValueKind kind, string? shown = null) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == kind
            ? value
            : throw Broken($"the field '{shown ?? name}' is missing or not {kind.ToString().ToLowerInvariant()}");

    private static string Text(JsonElement parent, string name, string? shown = null) => Field(parent, name, JsonValueKind.String, shown).GetString()!;

    private static long Whole(JsonElement parent, string name) =>
        Field(parent, name, JsonValueKind.Number).TryGetInt64(out var value) ? value : throw Broken($"the field '{name}' is not a whole number");

    private static ContractViolationException Broken(string why) => new(RequestSchema, [why]);

    /// <inheritdoc/>
    public IReadOnlyList<PortMessage> Receive(long tick)
    {
        var messages = _ready.ToList();
        _ready.Clear();
        return messages;
    }
}
