using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Decisions;

namespace GlassWorld.Simulation.Headless;

/// <summary>
/// A2843 (D3723 B10): the generation-job mock of a headless run with <c>--ai mock</c>. It answers every job the core
/// sends by the rules of the AI service's mocks (MockQuestions, MockMemory, MockReviews, MockInventions, MockBuilder,
/// MockProcesses, MockChronicles, MockDialogues; shared cases in <c>tests/mock/job-cases.json</c>), with the words and
/// values of <c>content/ai/mock-jobs.json</c>. So inventions, the compute night, the chronicle night, process judgements
/// and dialogues run end to end in a mock run. Deterministic: an answer depends only on the job and the data.
/// A job comes back on the next <see cref="Receive"/>; a kind the service runs only at night
/// (<c>content/hardware/night.json</c>, <c>when: night</c>) waits until the core says the night has begun, as in the
/// service's queue. A headless run has no hardware for pictures and sounds: image and sound jobs fail as the service's
/// image mock does on a machine without an image tier (<c>model_unavailable</c>, not retryable).
/// </summary>
internal sealed class MockJobPort : IJobPort
{
    /// <summary>The mock's data, under the content folder.</summary>
    public const string DataFile = "ai/mock-jobs.json";

    private const string ModelUnavailable = "model_unavailable";

    // The contract's limit for a name (common.schema.json LocalizedName), not a balancing value.
    private const int NameMaxChars = 40;

    private readonly MockJobs _data;
    private readonly string[] _actions;

    // The purpose of an invention whose want is no action: the first action a thing may be for (no occasion, not reserved,
    // not no_invention - A1390 PR2), as the service's mock takes it.
    private readonly string _fallbackPurpose;
    private readonly string[] _processes;
    private readonly HashSet<string> _nightKinds;
    private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> _things;
    private readonly List<(string RequestId, string Kind, string Json)> _waiting = [];
    private bool _night;

    /// <param name="data">The mock's words and values (content/ai/mock-jobs.json).</param>
    /// <param name="actions">The action ids of the vocabulary.</param>
    /// <param name="processes">The process ids of the vocabulary.</param>
    /// <param name="nightKinds">The job kinds the service runs only at night.</param>
    /// <param name="purposes">The actions an invention may serve; null = all actions.</param>
    /// <param name="things">A3097: per language the names of the kinds of things (i18n vocab.object.&lt;type&gt;); null = none.</param>
    public MockJobPort(MockJobs data, IEnumerable<string> actions, IEnumerable<string> processes, IEnumerable<string> nightKinds, IEnumerable<string>? purposes = null,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? things = null)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _actions = [.. actions.Order(StringComparer.Ordinal)];
        _fallbackPurpose = purposes?.Order(StringComparer.Ordinal).FirstOrDefault() ?? _actions[0];
        _processes = [.. processes.Order(StringComparer.Ordinal)];
        _nightKinds = new HashSet<string>(nightKinds, StringComparer.Ordinal);
        _things = things ?? new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
    }

    /// <summary>The mock with the data, vocabularies and night plan of a content folder.</summary>
    public static MockJobPort FromContent(string contentDirectory)
    {
        var data = ContractSerializer.Deserialize<MockJobs>(File.ReadAllText(Path.Combine(contentDirectory, DataFile)));
        var plan = ContractSerializer.Deserialize<NightPlan>(File.ReadAllText(Path.Combine(contentDirectory, "hardware", "night.json")));
        return new MockJobPort(
            data,
            Ids(contentDirectory, "actions.json"),
            Ids(contentDirectory, "processes.json"),
            plan.Kinds.Where(k => k.When == KindPlanWhen.Night).Select(k => Wire(k.Kind)),
            ContractSerializer.Deserialize<Vocabulary>(File.ReadAllText(Path.Combine(contentDirectory, "vocabulary", "actions.json"))).Entries
                .Where(e => e.OnlyWhen is null && e.Reserved != true && e.NoInvention != true).Select(e => e.Id),
            ThingNames(contentDirectory, data.Invention.Names.Select(n => Wire(n.Locale))));
    }

    /// <summary>A3097: per language the names of the kinds of things (vocab.object.&lt;type&gt;) from content/i18n.</summary>
    private static Dictionary<string, IReadOnlyDictionary<string, string>> ThingNames(string contentDirectory, IEnumerable<string> locales)
    {
        const string Prefix = "vocab.object.";
        var things = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var locale in locales.Distinct(StringComparer.Ordinal))
        {
            var path = Path.Combine(contentDirectory, "i18n", locale + ".json");
            if (File.Exists(path))
            {
                things[locale] = ContractSerializer.Deserialize<I18n>(File.ReadAllText(path)).Entries
                    .Where(e => e.Key.StartsWith(Prefix, StringComparison.Ordinal))
                    .ToDictionary(e => e.Key[Prefix.Length..], e => e.Text, StringComparer.Ordinal);
            }
        }

        return things;
    }

    /// <inheritdoc/>
    public void Submit(string requestId, string jobJson)
    {
        var kind = JsonNode.Parse(jobJson)?["kind"]?.GetValue<string>() ?? string.Empty;
        _waiting.Add((requestId, kind, jobJson));
    }

    /// <inheritdoc/>
    public IReadOnlyList<PortMessage> Receive(long tick)
    {
        var ready = _waiting.Where(w => _night || !_nightKinds.Contains(w.Kind)).ToList();
        _waiting.RemoveAll(ready.Contains);
        return [.. ready.Select(w => new PortMessage(w.RequestId, Answer(w.Json), IsError: false))];
    }

    /// <inheritdoc/>
    public void SetPhase(string phase, long tick, bool force = false) => _night = phase == JobPhase.Night;

    /// <summary>The job status the mock gives for one job line (checked against the contract).</summary>
    public string Answer(string jobJson)
    {
        var job = JsonNode.Parse(jobJson)!.AsObject();
        var kind = job["kind"]!.GetValue<string>();
        var result = kind switch
        {
            "question" => Question(job),
            "memory" => Memory(job),
            "review" => Review(job),
            "invention" => Invention(job),
            "build_plan" => BuildPlan(job),
            "process" => new JsonObject { ["process"] = new JsonObject { ["feasible"] = false, ["rule"] = null, ["rationale"] = "Mock: no new rule." } },
            "chronicle" => new JsonObject { ["chronicle"] = new JsonObject { ["narrative"] = null } },
            "dialogue" => new JsonObject { ["dialogue"] = new JsonObject { ["turns"] = new JsonArray() } },
            _ => null,
        };
        var status = new JsonObject
        {
            ["contract_version"] = ContractInfo.Version,
            ["job_id"] = job["request_id"]!.GetValue<string>(),
            ["tick"] = job["tick"]!.GetValue<long>(),
            ["kind"] = kind,
            ["state"] = result is null ? "failed" : "done",
            ["result"] = result,
            ["error"] = result is null
                ? new JsonObject { ["code"] = ModelUnavailable, ["message"] = $"no {kind} model in the headless mock", ["retryable"] = false }
                : null,
            ["provenance"] = result is null
                ? null
                : new JsonObject
                {
                    ["source"] = "mock",
                    ["model"] = "mock",
                    ["prompt_version"] = null,
                    ["seed"] = job["seed"]!.GetValue<long>(),
                    ["latency_ms"] = 0,
                    ["attempts"] = 1,
                },
        };
        var json = status.ToJsonString();
        _ = ContractSerializer.Deserialize<JobStatus>(json);
        return json;
    }

    private JsonObject Question(JsonObject job)
    {
        var settings = _data.Question;
        var locale = Locale(job);
        var thoughts = settings.Thoughts.FirstOrDefault(t => Wire(t.Locale) == locale)
            ?? settings.Thoughts.First(t => Wire(t.Locale) == Wire(_data.FallbackLocale));
        var seed = job["seed"]!.GetValue<long>();
        JsonObject answer;
        if (seed % settings.NotUnderstoodEvery == 0)
        {
            answer = QuestionAnswer(false, null, null, locale, thoughts.Puzzled, "Mock: not understood (seed).");
        }
        else
        {
            var noticed = job["payload"]!["question"]!["perception"]!.AsArray().Select(p => p!.GetValue<string>()).Order(StringComparer.Ordinal).ToList();
            var idea = _actions.Contains(settings.Idea, StringComparer.Ordinal) ? settings.Idea : null;
            answer = QuestionAnswer(true, noticed.Count > 0 ? noticed[0] : null, idea, locale, thoughts.Guessing, "Mock: cautious guess (seed).");
        }

        return new JsonObject { ["question"] = answer };

        JsonObject QuestionAnswer(bool understood, string? property, string? idea, string language, string thought, string rationale) => new()
        {
            ["understood"] = understood,
            ["guesses"] = property is null
                ? new JsonArray()
                : new JsonArray(new JsonObject { ["property"] = property, ["value"] = true, ["confidence"] = Math.Round(settings.GuessConfidence, 4) }),
            ["idea"] = idea,
            ["thought"] = new JsonObject { ["locale"] = language, ["text"] = thought },
            ["rationale"] = rationale,
        };
    }

    private static JsonObject Memory(JsonObject job)
    {
        var payload = job["payload"]!["memory"]!;
        var events = Events(payload);
        var formative = events.Where(e => e.Formative).Select(e => e.Tick).Distinct().Order().ToList();
        var parts = events.OrderBy(e => !e.Formative).ThenBy(e => e.Tick).Select(e => $"{Humanize(e.Kind)} (tick {e.Tick.ToString(CultureInfo.InvariantCulture)}).").ToList();
        var old = payload["summary"]!.GetValue<string>().Trim();
        var text = string.Join(' ', [.. parts.Take(formative.Count), old, .. parts.Skip(formative.Count)]);
        var summary = Head(string.Join(' ', Words(text)), payload["max_chars"]!.GetValue<int>()).Trim();
        return new JsonObject
        {
            ["memory"] = new JsonObject
            {
                ["summary"] = summary.Length > 0 ? summary : "Nothing special.",
                ["kept"] = new JsonArray([.. formative.Select(t => (JsonNode)t)]),
            },
        };
    }

    private JsonObject Review(JsonObject job)
    {
        var payload = job["payload"]!["review"]!;
        var events = Events(payload);
        var formative = events.Where(e => e.Formative).Select(e => e.Tick).Distinct().Order().ToList();
        var kinds = string.Join(", ", events.Select(e => Humanize(e.Kind)).Distinct(StringComparer.Ordinal));
        var summary = Tail((payload["memory"]!.GetValue<string>().Trim() + $" Today: {kinds}.").Trim(), payload["memory_max_chars"]!.GetValue<int>());
        var locale = Locale(job);
        var dream = _data.Review.Dreams.FirstOrDefault(d => Wire(d.Locale) == locale)
            ?? _data.Review.Dreams.First(d => Wire(d.Locale) == Wire(_data.FallbackLocale));
        var tones = payload["tones"]!.AsArray().Select(t => t!.GetValue<string>()).ToList();
        return new JsonObject
        {
            ["review"] = new JsonObject
            {
                ["summary"] = summary,
                ["kept"] = new JsonArray([.. formative.Select(t => (JsonNode)t)]),
                ["dream"] = new JsonObject
                {
                    ["text"] = new JsonObject { ["locale"] = locale, ["text"] = dream.Text },
                    ["tone"] = tones.Contains(_data.Review.Tone, StringComparer.Ordinal) ? _data.Review.Tone : tones[0],
                    ["about"] = null,
                },
                ["ideas"] = new JsonArray(),
                ["intentions"] = new JsonArray(),
                ["morning_mood"] = null,
            },
        };
    }

    private JsonObject Invention(JsonObject job)
    {
        var payload = job["payload"]!["invention"]!;
        var first = payload["materials"]![0]!["type"]!.GetValue<string>();
        var labels = payload["materials"]![0]!["label"] as JsonObject;
        var steps = _data.Invention.Steps.Where(s => _processes.Contains(s, StringComparer.Ordinal)).ToList();
        if (steps.Count == 0)
        {
            steps = [.. _processes.Take(2)];
        }

        var size = Math.Min(_data.Invention.MaxSizeM, payload["limits"]!["max_size_m"]!.GetValue<double>());
        var want = payload["want"]!.GetValue<string>();
        var name = new JsonObject();
        foreach (var entry in _data.Invention.Names)
        {
            // A3097: the material in this language - its own label (an invented thing), else the name of its kind, else its id in words.
            var locale = Wire(entry.Locale);
            var word = labels?[locale]?.GetValue<string>() is { Length: > 0 } own ? own
                : _things.TryGetValue(locale, out var names) && names.TryGetValue(first, out var named) ? named
                : Humanize(first);
            name[locale] = Head(entry.Text.Replace("{material}", word, StringComparison.Ordinal), NameMaxChars).TrimEnd(); // A3349
        }

        var invention = new JsonObject
        {
            ["name"] = name,
            ["purpose"] = _actions.Contains(want, StringComparer.Ordinal) ? want : _fallbackPurpose,
            ["category"] = "object",
            ["materials"] = new JsonArray(first),
            ["size_m"] = new JsonObject { ["x"] = size, ["y"] = size, ["z"] = size },
            ["steps"] = new JsonArray([.. steps.Concat(steps).Take(2).Select(p => (JsonNode)new JsonObject { ["process"] = p, ["materials"] = new JsonArray(first) })]),
            ["introduces"] = new JsonArray(),
            ["tech_level"] = payload["tech_level"]!.GetValue<string>(),
        };
        return new JsonObject
        {
            ["invention"] = new JsonObject
            {
                ["decision"] = "approve",
                ["invention"] = invention,
                ["rounds"] = new JsonArray(new JsonObject { ["round"] = 1, ["decision"] = "approve", ["reasons"] = new JsonArray(), ["note"] = "Mock: approved." }),
                ["sound"] = null,
                ["thought"] = null,
            },
        };
    }

    private static JsonObject BuildPlan(JsonObject job)
    {
        var payload = job["payload"]!["build_plan"]!;
        var invention = payload["invention"]!;
        var box = invention["size_m"]!;
        var (sx, sy, sz) = (box["x"]!.GetValue<double>(), box["y"]!.GetValue<double>(), box["z"]!.GetValue<double>());
        var steps = invention["steps"]!.AsArray().Count;
        var height = sy / Math.Max(2, steps);
        var parts = new JsonArray();
        for (var n = 1; n <= Math.Max(2, steps); n++)
        {
            parts.Add(new JsonObject
            {
                ["shape"] = payload["shapes"]![0]!.GetValue<string>(),
                ["size_m"] = new JsonObject { ["x"] = Round(sx * 0.9), ["y"] = Round(height), ["z"] = Round(sz * 0.9) },
                ["position_m"] = new JsonObject { ["x"] = 0, ["y"] = Round(height * (n - 0.5)), ["z"] = 0 },
                ["rotation_y_deg"] = 0,
                ["material"] = invention["materials"]![0]!.GetValue<string>(),
                ["color"] = payload["colors"]![0]!.GetValue<string>(),
                ["step"] = Math.Min(n, steps),
            });
        }

        return new JsonObject { ["build_plan"] = new JsonObject { ["parts"] = parts } };
    }

    private static List<(string Kind, long Tick, bool Formative)> Events(JsonNode payload) =>
        [.. payload["events"]!.AsArray().Select(e => (e!["kind"]!.GetValue<string>(), e["tick"]!.GetValue<long>(), e["formative"]!.GetValue<bool>()))];

    private static string Locale(JsonObject job) => job["display_locale"]!.GetValue<string>();

    private static string Humanize(string id) => id.Replace('_', ' ').Replace('.', ' ');

    /// <summary>Python's round(x, 4) on the values the mocks round (half to even).</summary>
    private static double Round(double value) => Math.Round(value, 4, MidpointRounding.ToEven);

    /// <summary>The words of a text, split at any white space (as Python's str.split()).</summary>
    private static string[] Words(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The first <paramref name="count"/> characters, counted as code points (as Python slices a string).</summary>
    private static string Head(string text, int count) => string.Concat(text.EnumerateRunes().Take(count).Select(r => r.ToString()));

    /// <summary>The last <paramref name="count"/> characters, counted as code points.</summary>
    private static string Tail(string text, int count)
    {
        var runes = text.EnumerateRunes().ToList();
        return string.Concat(runes.Skip(Math.Max(0, runes.Count - count)).Select(r => r.ToString()));
    }

    private static IEnumerable<string> Ids(string contentDirectory, string file) =>
        ContractSerializer.Deserialize<Vocabulary>(File.ReadAllText(Path.Combine(contentDirectory, "vocabulary", file))).Entries.Select(e => e.Id);

    /// <summary>The wire text of a generated enum value (its JsonStringEnumMemberName).</summary>
    private static string Wire(Enum value) =>
        value.GetType().GetField(value.ToString())!.GetCustomAttribute<JsonStringEnumMemberNameAttribute>()!.Name;
}
