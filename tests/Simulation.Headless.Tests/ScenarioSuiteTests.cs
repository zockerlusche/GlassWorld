using System.Text.Json;
using System.Text.Json.Nodes;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Headless.Tests;

/// <summary>
/// A2843 (D3723 B10, "Empfehlung Szenario-Tests"): the composed world as a whole, in every kind of world - the placeholder
/// start and the island, each with the data switches off and with the parameter core on - with the mock decider and the
/// mock job port, so the night, inventions, dialogues and the chronicle run end to end. Every scenario holds three
/// equations: (a) the same seed twice gives the same state; (b) saved at the day boundary and in the compute night with a
/// job out, loaded with fresh mocks and run on, it ends where the straight run ends; (c) the replay from seed and log
/// ends there too. A break names the parts of the state that differ (World.StateHashes). And each scenario's end hash is
/// a golden value: a deliberate change rewrites golden/scenarios.json (GLASSWORLD_UPDATE_GOLDEN=1) in the same pull
/// request, with the reason. The long form (more days, more seeds) runs in tools/check.py --lang.
/// </summary>
public sealed class ScenarioSuiteTests : IDisposable
{
    private const int Days = 2;
    private const string StoresSwitch = "body.stores.enabled";

    /// <summary>
    /// Known gaps: saves that do not yet end like the straight run, each with the open task that heals it. While listed,
    /// a break of that save is expected; once it holds, the test fails until the gap leaves this list - the list only
    /// shrinks. Empty since A3066: a save in the compute night with a look back out ends alike, since the open night jobs
    /// go out again after loading as they were sent.
    /// </summary>
    private static readonly Dictionary<string, string> KnownGaps = new(StringComparer.Ordinal);
    private static readonly string Content = ContentFolder.Find();
    private static readonly string GoldenFile = Path.Combine(Path.GetDirectoryName(Content)!, "tests", "Simulation.Headless.Tests", "golden", "scenarios.json");
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "gw-scenarios-" + Guid.NewGuid().ToString("N"));

    public ScenarioSuiteTests() => Directory.CreateDirectory(_folder);

    public static TheoryData<string> Scenarios() => ["placeholder-off-1", "placeholder-stores-1", "island-off-1", "island-stores-1"];

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // SQLite may still hold a handle for a moment on Windows.
        }
    }

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void TheWorldEndsAlikeFromTheSameSeedFromItsSavesAndFromItsLog(string name)
    {
        var scenario = Scenario.Of(name);
        var straight = scenario.New();
        var end = Days * straight.World.Calendar.TicksPerDay;
        var saves = new SortedDictionary<long, (string Kind, string Path)>();
        var night = false;
        var asking = false;
        while (straight.World.Tick < end)
        {
            var tick = straight.World.Tick;
            if (tick > 0 && tick % straight.World.Calendar.TicksPerDay == 0)
            {
                saves[tick] = ("day", Save(straight, $"day-{tick}"));
            }

            // The compute night with a look back out: what is in flight must come back after loading.
            if (!night && straight.NightJobs.IsNightNow(straight.World) && straight.NightJobs.MemoryJobs.Any())
            {
                night = true;
                saves[tick] = ("night", Save(straight, $"night-{tick}"));
            }

            // GWTL #50680: a question out with the decider must come back after loading as it was sent.
            if (!asking && tick > 0 && !saves.ContainsKey(tick) && straight.Decisions.Open.Any(q => q.RequestId.Length > 0 && q.RetryAtTick is null))
            {
                asking = true;
                saves[tick] = ("question", Save(straight, $"question-{tick}"));
            }

            straight.World.Step();
        }

        var parts = straight.World.StateHashes();
        var hash = straight.World.StateHash();
        Assert.True(night, $"{name}: no compute night with a job out in {Days} days");
        Assert.True(asking, $"{name}: no question out with the decider in {Days} days");

        // Every equation is checked, and a break of one does not hide the others.
        var problems = new List<string>();

        // (a) The same seed again.
        var again = scenario.New();
        again.World.Run(end);
        Same(problems, parts, again, "the same seed again");

        // (b) Every save, loaded with fresh mocks and run to the end.
        foreach (var (tick, (kind, path)) in saves)
        {
            var loaded = Scenario.Load(path);
            loaded.World.Run(end - tick);
            var broken = new List<string>();
            Same(broken, parts, loaded, $"saved at tick {tick} ({kind})");
            if (KnownGaps.TryGetValue(kind, out var task))
            {
                if (broken.Count == 0)
                {
                    problems.Add($"saved at tick {tick} ({kind}) holds now - {task} healed it: take '{kind}' out of KnownGaps");
                }
            }
            else
            {
                problems.AddRange(broken);
            }
        }

        // (c) The replay from seed and log.
        var log = Save(straight, "end");
        var replay = ReplayCommand.Replay(Content, SaveGameStore.Load(log));
        if (replay.Code != ExitCodes.Ok || !replay.Line.StartsWith($"REPLAY_OK hash={hash} ", StringComparison.Ordinal))
        {
            problems.Add($"replay: {replay.Line}");
        }

        // First: a new end hash must not hide a world that ends differently from its save or its log.
        Assert.True(problems.Count == 0, $"{name}: {string.Join("; ", problems)}");
        Golden(name, hash);
    }

    private static void Same(List<string> problems, IReadOnlyList<(string Part, string Hash)> expected, SimulationHost host, string what)
    {
        if (World.DifferentParts(expected, host.World.StateHashes()) is { Count: > 0 } differ)
        {
            problems.Add($"{what}: the parts {string.Join(", ", differ)} differ");
        }
    }

    private string Save(SimulationHost host, string label)
    {
        var path = Path.Combine(_folder, $"{label}-{Guid.NewGuid():N}.db");
        SaveGameStore.Save(path, StateCodec.Capture(host) with { ContentFingerprint = ContentFingerprint.Compute(Content) });
        return path;
    }

    /// <summary>
    /// The scenario's end hash against golden/scenarios.json. With GLASSWORLD_UPDATE_GOLDEN=1 the file is written and the
    /// test fails once, so a rewrite never passes unnoticed.
    /// </summary>
    private static void Golden(string name, string hash)
    {
        var golden = File.Exists(GoldenFile) ? JsonNode.Parse(File.ReadAllText(GoldenFile))!.AsObject() : [];
        var known = golden[name]?.GetValue<string>();
        if (Environment.GetEnvironmentVariable("GLASSWORLD_UPDATE_GOLDEN") == "1")
        {
            golden[name] = hash;
            var sorted = new JsonObject(golden.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone())));
            File.WriteAllText(GoldenFile, sorted.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
            Assert.Fail($"{name}: golden end hash written ({known ?? "new"} -> {hash}); run again without GLASSWORLD_UPDATE_GOLDEN.");
        }

        Assert.True(known == hash, $"{name}: end hash {hash}, golden {known ?? "missing"} - a deliberate change rewrites {GoldenFile} with GLASSWORLD_UPDATE_GOLDEN=1, with the reason in the pull request.");
    }

    private sealed record Scenario(string? Preset, bool Stores, ulong Seed)
    {
        public static Scenario Of(string name)
        {
            var parts = name.Split('-');
            return new Scenario(parts[0] == "island" ? "start_island" : null, parts[1] == "stores", ulong.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture));
        }

        private SimulationHostOptions Options() => new()
        {
            ValidateRequests = true,
            Spec = Stores ? new WorldSpec(Switches: new Dictionary<string, string> { [StoresSwitch] = "true" }) : null,
        };

        public SimulationHost New() => Preset is null
            ? SimulationHost.CreatePlaceholderWorld(Content, Seed, MockDecisionPort.FromContent(Content), "de", MockJobPort.FromContent(Content), Options())
            : SimulationHost.CreateGeneratedWorld(Content, Seed, MockDecisionPort.FromContent(Content), "de", Preset, MockJobPort.FromContent(Content), Options());

        /// <summary>As a headless run loads: fresh mocks, then the core sends again what was out.</summary>
        public static SimulationHost Load(string path)
        {
            var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(Content, "decider", "settings.json")));
            var factory = new SimulationHostFactory(ContentSet.Load(Content), settings, MockDecisionPort.FromContent(Content), "de", MockJobPort.FromContent(Content), new SimulationHostOptions { ValidateRequests = true });
            var host = StateCodec.Restore(factory, SaveGameStore.Load(path));
            host.ResendPendingAfterLoad();
            return host;
        }
    }
}
