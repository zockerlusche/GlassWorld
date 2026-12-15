using System.Text.RegularExpressions;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1386 (B5-9, spec Bogen 30, acceptance 1, 8 and 9): one game year on the start island with a fixed seed and the mock
/// decider - no crash, the four season boundaries at the end of days 7/14/21/28, winter felt colder than summer, the same
/// seed gives the same hash every game day, a save in the middle of the year runs on to the same hashes, and no request of
/// the whole year names a season. The numbers go to the test output for the acceptance report.
/// </summary>
[Trait("Category", "Acceptance")]
public sealed class B5YearAcceptanceTests : IDisposable
{
    private const ulong Seed = 2026;
    private const string Preset = "start_island";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-b5year-" + Guid.NewGuid().ToString("N"));
    private readonly ITestOutputHelper _output;

    public B5YearAcceptanceTests(ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void OneGameYearOnTheStartIslandRunsDeterministicallyFeelsTheSeasonsAndNeverNamesThem()
    {
        var port = new RecordingPort();
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, Seed, port, "de", Preset);
        var calendar = host.World.Calendar;
        var inhabitants = host.Inhabitants.All.Count();
        var days = calendar.Settings.DaysPerSeason * calendar.Settings.Seasons.Count;
        Assert.Equal(28, days);

        // Acceptance 1: the season boundaries, with the day each falls on.
        var seasonEnds = new List<long>();
        host.World.BoundaryReached += (world, boundary) =>
        {
            if (boundary == TimeBoundary.Season)
            {
                seasonEnds.Add(world.Tick / calendar.TicksPerDay);
            }
        };

        // The felt temperature of every inhabitant once an hour, by season (the season only in the protocol).
        var felt = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var warmth = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        var hashes = new List<string>();
        string? saved = null;
        for (var day = 1; day <= days; day++)
        {
            for (var hour = 0; hour < 24; hour++)
            {
                host.World.Run(calendar.Settings.TicksPerHour);
                var season = host.World.Now.SeasonId;
                foreach (var who in host.Inhabitants.All)
                {
                    if (host.Inhabitants.FeltTenthC(host.World, who) is { } tenth)
                    {
                        Add(felt, season, tenth);
                    }

                    Add(warmth, season, who.Needs["warmth"]);
                }
            }

            hashes.Add(host.World.StateHash());

            // Acceptance 8: a save in the middle of the year (end of day 14).
            if (day == days / 2)
            {
                saved = Path.Combine(_directory, "midyear.db");
                SaveGameStore.Save(saved, StateCodec.Capture(host));
            }
        }

        // Acceptance 1: no crash (we are here), every inhabitant of the start still there (the spec's 2 are the start
        // group of the data today) and none fading.
        Assert.Equal(inhabitants, host.Inhabitants.All.Count());
        _output.WriteLine($"{inhabitants} inhabitants from start to end of the year, none fading");
        Assert.All(host.Inhabitants.All, i => Assert.False(host.Inhabitants.IsFading(i), $"{i.Id} is fading"));
        Assert.Equal([7L, 14L, 21L, 28L], seasonEnds);

        // Winter is felt colder than summer (the data's seasonal offsets and the sun).
        var means = felt.ToDictionary(f => f.Key, f => f.Value.Average() / 10.0, StringComparer.Ordinal);
        foreach (var (season, mean) in means.OrderBy(m => m.Key, StringComparer.Ordinal))
        {
            _output.WriteLine($"season {season}: felt mean {mean:0.0} C, min {felt[season].Min() / 10.0:0.0} C; warmth mean {warmth[season].Average():0.000}, min {warmth[season].Min():0.000}");
        }

        Assert.True(means["winter"] < means["summer"], $"winter felt {means["winter"]:0.0} C, summer {means["summer"]:0.0} C");

        // Acceptance 8: the same seed gives the same hash every game day (a second run of the first season).
        var again = SimulationHost.CreateGeneratedWorld(ContentDirectory, Seed, new MockDecisionPort(), "de", Preset);
        for (var day = 1; day <= calendar.Settings.DaysPerSeason; day++)
        {
            again.World.Run(calendar.TicksPerDay);
            Assert.Equal(hashes[day - 1], again.World.StateHash());
        }

        // Acceptance 8: the save from mid-year runs on to the same hash every day to the end of the year.
        var settings = Contracts.Validation.ContractSerializer.Deserialize<Contracts.DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, new MockDecisionPort(), "de"), SaveGameStore.Load(saved!));
        Assert.Equal(hashes[(days / 2) - 1], loaded.World.StateHash());
        for (var day = (days / 2) + 1; day <= days; day++)
        {
            loaded.World.Run(calendar.TicksPerDay);
            Assert.Equal(hashes[day - 1], loaded.World.StateHash());
        }

        // Acceptance 9 (R2): no request of the whole year names a season - no id as a JSON value or key, no time.season.* key.
        Assert.NotEmpty(port.Requests);
        var pattern = new Regex(
            "\"(" + string.Join('|', calendar.Settings.Seasons.Select(s => Regex.Escape(s.Id))) + ")\"|time\\.season\\.",
            RegexOptions.CultureInvariant);
        var leaks = port.Requests.Where(r => pattern.IsMatch(r)).Select(r => pattern.Match(r).Value).Distinct().ToList();
        Assert.True(leaks.Count == 0, $"{port.Requests.Count} requests, season found: {string.Join(", ", leaks)}");
        _output.WriteLine($"{port.Requests.Count} decision requests over the year, none names a season; day hashes equal in two runs and after the mid-year load");
    }

    private static void Add<T>(Dictionary<string, List<T>> into, string key, T value)
    {
        if (!into.TryGetValue(key, out var list))
        {
            into[key] = list = [];
        }

        list.Add(value);
    }

    private sealed class RecordingPort : IDecisionPort
    {
        private readonly MockDecisionPort _mock = new();

        public List<string> Requests { get; } = [];

        public void Send(string requestId, string requestJson)
        {
            Requests.Add(requestJson);
            _mock.Send(requestId, requestJson);
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => _mock.Receive(tick);
    }
}
