using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Headless.Tests;

/// <summary>
/// A2843 (D3723 B10 point 5, B4, B14): every system of the composed world with hashed state has an observable effect -
/// listed in golden/effects.json, each one checked: events, request fields and jobs are really seen in an island run
/// with the stores on (two days, mock AI); readers and the presentation statically, by the code that reads the state.
/// State without any effect is a known gap with its open task, and the test fails once the gap heals (the list only
/// shrinks). Hashed state nobody can observe protects nothing (B17) - this list makes it visible.
/// </summary>
public sealed class EffectsTests
{
    private static readonly string Content = ContentFolder.Find();
    private static readonly string Root = Path.GetDirectoryName(Content)!;
    private static readonly JsonObject List = JsonNode.Parse(File.ReadAllText(Path.Combine(Root, "tests", "Simulation.Headless.Tests", "golden", "effects.json")))!.AsObject();
    private static readonly Lazy<Seen> Run = new(Observe);

    [Fact]
    public void EverySystemHasAnEffectOrAKnownGap()
    {
        var unhashed = Strings(List["unhashed"]);
        var listed = Entries("effects").Concat(Entries("gaps")).Select(e => e["system"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        var systems = Run.Value.Systems;

        var unlisted = systems.Where(s => !unhashed.Contains(s) && !listed.Contains(s)).ToList();
        Assert.True(unlisted.Count == 0, "systems without an effect or a known gap in effects.json: " + string.Join(", ", unlisted));
        var unknown = listed.Concat(unhashed).Where(s => !systems.Contains(s)).ToList();
        Assert.True(unknown.Count == 0, "effects.json names systems the world does not have: " + string.Join(", ", unknown));
        var hashed = Run.Value.Parts.Where(unhashed.Contains).ToList();
        Assert.True(hashed.Count == 0, "listed as unhashed but in the state hash: " + string.Join(", ", hashed));
    }

    [Fact]
    public void TheEventsRequestFieldsAndJobsOfTheListAreSeenInARun()
    {
        var seen = Run.Value;
        var missing = Entries("effects").Where(e => Kind(e) switch
        {
            "event" => !seen.Events.Contains(Id(e)),
            "request" => !seen.Request.Contains(e["path"]!.GetValue<string>()),
            "job" => !seen.Jobs.Contains(Id(e)),
            _ => false,
        }).Select(Describe).ToList();

        Assert.True(missing.Count == 0, "not seen in two island days (the effect died, or the list is out of date): " + string.Join("; ", missing));
    }

    [Fact]
    public void TheReadersAndThePresentationOfTheListStillReadTheState()
    {
        var gone = Entries("effects").Where(e => Kind(e) is "reader" or "ui")
            .Where(e => !File.Exists(Path.Combine(Root, e["file"]!.GetValue<string>())) || !File.ReadAllText(Path.Combine(Root, e["file"]!.GetValue<string>())).Contains(e["text"]!.GetValue<string>(), StringComparison.Ordinal))
            .Select(Describe).ToList();
        Assert.True(gone.Count == 0, "the code named no longer has the text: " + string.Join("; ", gone));
        var odd = Entries("effects").Where(e => Kind(e) is not ("event" or "request" or "job" or "reader" or "ui")).Select(Describe).ToList();
        Assert.True(odd.Count == 0, "unknown kinds: " + string.Join("; ", odd));
    }

    [Fact]
    public void AKnownGapHoldsUntilSomethingReadsTheState()
    {
        var code = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(Root, "game"), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Path: Path.GetRelativePath(Root, f).Replace('\\', '/'), Text: File.ReadAllText(f)))
            .ToList();
        var healed = new List<string>();
        foreach (var gap in Entries("gaps"))
        {
            var allowed = Strings(gap["allowed"]);
            var symbols = Strings(gap["symbols"]).Select(s => new Regex(s, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5))).ToList();
            var readers = code.Where(c => !allowed.Contains(c.Path) && symbols.Any(s => s.IsMatch(c.Text))).Select(c => c.Path).ToList();
            if (readers.Count > 0)
            {
                healed.Add($"{gap["system"]} ({gap["state"]}): read in {string.Join(", ", readers)} - if {gap["task"]} gave it an effect, list that effect and take the gap out");
            }
        }

        Assert.True(healed.Count == 0, string.Join("; ", healed));
    }

    private static Seen Observe()
    {
        var options = new SimulationHostOptions { ValidateRequests = true, Spec = new WorldSpec(Switches: new Dictionary<string, string> { ["body.stores.enabled"] = "true" }) };
        var decider = new SeenDecisions(MockDecisionPort.FromContent(Content));
        var jobs = new SeenJobs(MockJobPort.FromContent(Content));
        var host = SimulationHost.CreateGeneratedWorld(Content, 1, decider, "de", "start_island", jobs, options);
        var events = new HashSet<string>(StringComparer.Ordinal);
        var parts = new HashSet<string>(StringComparer.Ordinal);
        host.Inhabitants.Reported += e => events.Add(e.Kind);
        for (var day = 0; day < 2; day++)
        {
            host.World.Run(host.World.Calendar.TicksPerDay);
            parts.UnionWith(host.World.StateHashes().Select(p => p.Part));
        }

        var request = new HashSet<string>(StringComparer.Ordinal);
        foreach (var json in decider.Sent)
        {
            Paths(JsonNode.Parse(json), string.Empty, request);
        }

        var kinds = jobs.Sent.Select(j => JsonNode.Parse(j)!["kind"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        return new Seen([.. host.World.SystemNames], parts, events, request, kinds);
    }

    private static void Paths(JsonNode? node, string path, HashSet<string> into)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (key, value) in o.Where(p => p.Value is not null))
                {
                    var here = path.Length == 0 ? key : path + "." + key;
                    into.Add(here);
                    Paths(value, here, into);
                }

                break;
            case JsonArray a:
                foreach (var item in a)
                {
                    Paths(item, path + "[]", into);
                }

                break;
        }
    }

    private static IEnumerable<JsonObject> Entries(string name) => List[name]!.AsArray().Select(e => e!.AsObject());

    private static HashSet<string> Strings(JsonNode? node) => [.. node!.AsArray().Select(s => s!.GetValue<string>())];

    private static string Kind(JsonObject entry) => entry["kind"]!.GetValue<string>();

    private static string Id(JsonObject entry) => entry["id"]!.GetValue<string>();

    private static string Describe(JsonObject entry) => entry.ToJsonString();

    private sealed record Seen(IReadOnlyList<string> Systems, HashSet<string> Parts, HashSet<string> Events, HashSet<string> Request, HashSet<string> Jobs);

    /// <summary>The mock decider, recording every request as it leaves the core.</summary>
    private sealed class SeenDecisions(IDecisionPort inner) : IDecisionPort
    {
        public List<string> Sent { get; } = [];

        public void Send(string requestId, string requestJson)
        {
            Sent.Add(requestJson);
            inner.Send(requestId, requestJson);
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => inner.Receive(tick);
    }

    /// <summary>The job mock, recording every job as it leaves the core.</summary>
    private sealed class SeenJobs(IJobPort inner) : IJobPort
    {
        public List<string> Sent { get; } = [];

        public void Submit(string requestId, string jobJson)
        {
            Sent.Add(jobJson);
            inner.Submit(requestId, jobJson);
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => inner.Receive(tick);

        public void SetPhase(string phase, long tick, bool force = false) => inner.SetPhase(phase, tick, force);
    }
}
