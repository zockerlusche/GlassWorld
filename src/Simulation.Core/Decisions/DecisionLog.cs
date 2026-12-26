using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace GlassWorld.Simulation.Decisions;

/// <summary>Kind of a decision log entry.</summary>
public enum DecisionLogKind
{
    /// <summary>A request was sent.</summary>
    Request,

    /// <summary>A valid answer took effect.</summary>
    Response,

    /// <summary>The decider reported an error, or its answer violated the contract.</summary>
    Error,

    /// <summary>An answer arrived but no longer fitted (question closed, option unknown).</summary>
    Discarded,

    /// <summary>A player command took effect (part of the replay, it changes the world).</summary>
    Command,

    /// <summary>A generation job the core submitted (job log).</summary>
    JobRequest,

    /// <summary>A final job state that took effect (job log).</summary>
    JobResult,

    /// <summary>A service error or failed job that took effect (job log).</summary>
    JobError,

    /// <summary>A job outcome the core did not use (unknown job, contract violation).</summary>
    JobDiscarded,
}

/// <summary>One entry of the authoritative replay log (ADR-0006: the core keeps it).</summary>
/// <param name="Kind">What happened.</param>
/// <param name="RequestId">Request id.</param>
/// <param name="Tick">Tick at which the entry was written (request: sent; others: took effect).</param>
/// <param name="Json">Raw JSON of the request or of the received message.</param>
/// <param name="Note">Short reason for errors and discards.</param>
public sealed record DecisionLogEntry(DecisionLogKind Kind, string RequestId, long Tick, string Json, string? Note);

/// <summary>
/// Everything that went to and came from the decider, with the tick it took effect. With the world seed
/// this log reproduces a run exactly (<see cref="ReplayDecisionPort"/>), whatever the hardware.
/// A1750 (B2768): a request older than <see cref="FullRequestTicks"/> keeps only its fingerprint - the replay
/// needs the answers and commands, and checks a replayed request against the fingerprint (<see cref="Agree"/>).
/// </summary>
public sealed class DecisionLog
{
    private const string CompactedStart = "{\"compacted\":\"";
    private readonly List<DecisionLogEntry> _entries = [];
    private int _compacted;

    /// <summary>Ticks a request stays whole (data: decider request_log_full_hours); null = every request stays whole.</summary>
    public long? FullRequestTicks { get; set; }

    /// <summary>All entries in order.</summary>
    public IReadOnlyList<DecisionLogEntry> Entries => _entries;

    /// <summary>How many entries carry a note (e.g. <see cref="ReplayNotes.RequestRejected"/>).</summary>
    public int CountOf(string note)
    {
        var count = 0;
        foreach (var entry in _entries)
        {
            count += string.Equals(entry.Note, note, StringComparison.Ordinal) ? 1 : 0;
        }

        return count;
    }

    /// <summary>Appends an entry; requests that are now older than the window keep only their fingerprint.</summary>
    public void Add(DecisionLogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _entries.Add(entry);
        if (FullRequestTicks is not { } window)
        {
            return;
        }

        for (; _compacted < _entries.Count && _entries[_compacted].Tick < entry.Tick - window; _compacted++)
        {
            var old = _entries[_compacted];
            if (old.Kind is DecisionLogKind.Request or DecisionLogKind.JobRequest && !IsCompacted(old.Json))
            {
                _entries[_compacted] = old with { Json = Compacted(old.Json) };
            }
        }
    }

    /// <summary>The fingerprint of a JSON text (sha256 of its UTF-8 bytes and its length in UTF-16 chars, itself JSON); a fingerprint stays as it is.</summary>
    public static string Compacted(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return IsCompacted(json)
            ? json
            : string.Create(CultureInfo.InvariantCulture, $"{CompactedStart}sha256:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)))}\",\"length\":{json.Length}}}");
    }

    /// <summary>
    /// The whole JSON of each request this log still holds, by request id (A3222): what a loaded world sends again
    /// with the same id; a request kept only as its fingerprint is missing here and has to be asked anew.
    /// </summary>
    public IReadOnlyDictionary<string, string> WholeRequests() =>
        _entries.Where(e => e.Kind == DecisionLogKind.JobRequest && !IsCompacted(e.Json))
            .GroupBy(e => e.RequestId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last().Json, StringComparer.Ordinal);

    /// <summary>Whether this JSON text is a fingerprint (<see cref="Compacted"/>).</summary>
    public static bool IsCompacted(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return json.StartsWith(CompactedStart, StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether two entries say the same: equal, or equal but for a request that one of them keeps only as its
    /// fingerprint and the other whole (the replay check, A1750).
    /// </summary>
    public static bool Agree(DecisionLogEntry a, DecisionLogEntry b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return a == b || (a with { Json = b.Json } == b && string.Equals(Compacted(a.Json), Compacted(b.Json), StringComparison.Ordinal));
    }
}

/// <summary>Plays the received messages of a log back at the ticks they took effect.</summary>
public sealed class ReplayDecisionPort : IDecisionPort
{
    private readonly ILookup<long, PortMessage> _byTick;

    /// <summary>Creates the replay from a recorded log.</summary>
    public ReplayDecisionPort(DecisionLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        _byTick = log.Entries
            .Where(e => e.Kind is DecisionLogKind.Response or DecisionLogKind.Error or DecisionLogKind.Discarded)
            .ToLookup(e => e.Tick, e => new PortMessage(e.RequestId, e.Json, e.Kind == DecisionLogKind.Error && ReplayNotes.IsServiceError(e.Note)));
    }

    /// <inheritdoc/>
    public void Send(string requestId, string requestJson)
    {
        // Answers come from the log only.
    }

    /// <inheritdoc/>
    public IReadOnlyList<PortMessage> Receive(long tick) => [.. _byTick[tick]];
}

/// <summary>Notes used in the log.</summary>
public static class ReplayNotes
{
    /// <summary>
    /// A talk's job got no answer within the data's hours: the core dropped it itself (DialogueSystem) - no message
    /// came, so a replay must not deliver this line as one (B4b run 15./16.11.: REPLAY_DIFF at the tick after).
    /// </summary>
    public const string DialogueTooLate = "dialogue_too_late";

    /// <summary>
    /// True for a job log line the core wrote on its own, without a message from the service: the replay port leaves it
    /// out, the replayed core writes it again by itself at the same tick.
    /// </summary>
    public static bool IsCoreOnly(string? note) => note is DialogueTooLate;

    /// <summary>The decider answered with a ServiceError.</summary>
    public const string ServiceError = "service_error";

    /// <summary>
    /// The service refused the request as invalid (a ServiceError with code <c>bad_request</c>): its own
    /// name among the errors, because the running game does not validate what it sends (ADR-0009) and a
    /// refusal is the sign that a request form and its contract have come apart. Counted per world
    /// (<see cref="SimulationHost.RejectedRequests"/>).
    /// </summary>
    public const string RequestRejected = "request_rejected";

    /// <summary>
    /// What the service said in an error message (its <c>message</c>), or null when it cannot be read. A
    /// log entry keeps the whole error message as its JSON; for a refused request these words say what was
    /// wrong with it - the only place that does, since the running game does not validate what it sends.
    /// </summary>
    public static string? MessageOf(string errorJson)
    {
        ArgumentNullException.ThrowIfNull(errorJson);
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(errorJson);
            return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && document.RootElement.TryGetProperty("message", out var message)
                && message.ValueKind == System.Text.Json.JsonValueKind.String
                    ? message.GetString()
                    : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>The note for an error message of the service: <see cref="RequestRejected"/> or <see cref="ServiceError"/>.</summary>
    public static string OfError(string errorJson) => IsRejection(errorJson) ? RequestRejected : ServiceError;

    /// <summary>Whether a log note marks an error message of the service (either name).</summary>
    public static bool IsServiceError(string? note) =>
        string.Equals(note, ServiceError, StringComparison.Ordinal) || string.Equals(note, RequestRejected, StringComparison.Ordinal);

    /// <summary>
    /// Whether an error message of the service says that it refused the request as invalid: its
    /// <c>code</c> is <c>bad_request</c>. Read leniently (the conversation port also hands on error bodies
    /// that are no complete ServiceError); anything unreadable is no refusal.
    /// </summary>
    public static bool IsRejection(string errorJson)
    {
        ArgumentNullException.ThrowIfNull(errorJson);
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(errorJson);
            return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && document.RootElement.TryGetProperty("code", out var code)
                && code.ValueKind == System.Text.Json.JsonValueKind.String
                && string.Equals(code.GetString(), "bad_request", StringComparison.Ordinal);
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    /// <summary>The answer violated the contract.</summary>
    public const string ContractViolation = "contract_violation";

    /// <summary>The question was no longer open.</summary>
    public const string QuestionClosed = "question_closed";

    /// <summary>The chosen option was not offered.</summary>
    public const string UnknownOption = "unknown_option";

    /// <summary>
    /// A1390 (B9 R7): the core refused a romantic action - a child or youth involved, or close kin - whatever the decider
    /// answered (protection rule, frame not outcome).
    /// </summary>
    public const string YouthProtection = "youth_protection";

    /// <summary>A1390 (B9 R7, review GWTL #51044): the core refused a romantic action between close kin (parents, children, siblings, the data's more).</summary>
    public const string CloseKin = "close_kin";

    /// <summary>A1390 PR5: a family action answered after the family rules stopped allowing it (no longer partners, the child grown, ...).</summary>
    public const string FamilyRule = "family_rule";

    /// <summary>A1392 PR2 (B2472): an answer whose target is a body or a grave and whose action is not a remains action (or the other way round).</summary>
    public const string RemainsProtected = "remains_protected";

    /// <summary>A1391 PR3 (B9 R11): a child's name the decider proposed was refused (not a proper name, the guard, or a living inhabitant's name).</summary>
    public const string NameRefused = "name_refused";

    /// <summary>A passing option (warn, show, teach) no longer had anything to pass on when the answer came.</summary>
    public const string NothingToPass = "nothing_to_pass";

    /// <summary>A3231: a sleep place the decider chose could no longer be reached before bedtime, or was no longer one, when the answer came.</summary>
    public const string SleepPlaceGone = "sleep_place_gone";

    /// <summary>A3266: a remembered place the decider chose led nowhere any more when the answer came (forgotten, already there, no way).</summary>
    public const string RememberedPlaceGone = "remembered_place_gone";

    /// <summary>An action at the frontier (B2-6 R14) had no unseen land left to walk to when the answer came.</summary>
    public const string NothingToExplore = "nothing_to_explore";
}
