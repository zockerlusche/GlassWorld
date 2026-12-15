using System.Text.Json;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Decisions;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A2843 (D3723 B10): the one job port the core tests script - it records what the core sends and hands back exactly
/// the answers a test queues, on the next <see cref="Receive"/>. It replaces the eleven own copies the test classes had.
/// <paramref name="keep"/> limits <see cref="Submitted"/> to the kinds a test is about (the others still count in
/// <see cref="SubmittedIds"/>, <see cref="Json"/> and <see cref="Kinds"/>). Jobs are read lazily: a test that sends
/// hand-made job lines (night queue) or no job at all (a claimed part's "{}") never has them checked against the contract.
/// </summary>
internal sealed class ScriptedJobPort(Func<GenerationJob, bool>? keep = null) : IJobPort
{
    private readonly Queue<PortMessage> _ready = new();
    private readonly List<string> _sent = [];
    private readonly List<GenerationJob> _kept = [];
    private int _read;

    /// <summary>Request ids of every submit, in order.</summary>
    public List<string> SubmittedIds { get; } = [];

    /// <summary>Every submitted line as it left the core, by request id.</summary>
    public Dictionary<string, string> Json { get; } = new(StringComparer.Ordinal);

    /// <summary>Every phase the core told the port, in order.</summary>
    public List<(string Phase, long Tick, bool Force)> Phases { get; } = [];

    /// <summary>The submitted jobs this port keeps (all, or those <c>keep</c> lets through), in order.</summary>
    public IReadOnlyList<GenerationJob> Submitted
    {
        get
        {
            for (; _read < _sent.Count; _read++)
            {
                if (KindOf(_sent[_read]) is not null && ContractSerializer.Deserialize<GenerationJob>(_sent[_read]) is var job && (keep?.Invoke(job) ?? true))
                {
                    _kept.Add(job);
                }
            }

            return _kept;
        }
    }

    /// <summary>The <c>kind</c> of every submitted line that has one, in order.</summary>
    public IReadOnlyList<string> Kinds => [.. _sent.Select(KindOf).OfType<string>()];

    public void Submit(string requestId, string jobJson)
    {
        SubmittedIds.Add(requestId);
        Json[requestId] = jobJson;
        _sent.Add(jobJson);
    }

    public void Answer(GenerationJob job, JobStatus status) => _ready.Enqueue(new PortMessage(job.RequestId, ContractSerializer.Serialize(status), IsError: false));

    /// <summary>An answer the contract would refuse, so the core's own checks are what is tested.</summary>
    public void AnswerUnchecked(GenerationJob job, JobStatus status) => _ready.Enqueue(new PortMessage(job.RequestId, ContractSerializer.Serialize(status, validate: false), IsError: false));

    public void AnswerRaw(string requestId, string json) => _ready.Enqueue(new PortMessage(requestId, json, IsError: false));

    public void AnswerError(string requestId, string json) => _ready.Enqueue(new PortMessage(requestId, json, IsError: true));

    public IReadOnlyList<PortMessage> Receive(long tick)
    {
        var ready = _ready.ToList();
        _ready.Clear();
        return ready;
    }

    public void SetPhase(string phase, long tick, bool force = false) => Phases.Add((phase, tick, force));

    private static string? KindOf(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("kind", out var kind) ? kind.GetString() : null;
    }
}
