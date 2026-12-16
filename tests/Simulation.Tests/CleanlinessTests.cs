using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1690 (B5-14, R40; acceptance 17): cleanliness is a need of its own - it falls slowly and faster with hard work, washing
/// with water fills it, rain cleans only partly and only who stands in it unsheltered. No pressure: it never neglects.
/// </summary>
public sealed class CleanlinessTests : IDisposable
{
    private const string Cleanliness = "cleanliness";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-clean-" + Guid.NewGuid().ToString("N"));

    public CleanlinessTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void WorkMakesDirtyAndWashingWithWaterMakesClean()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 5, new MockDecisionPort(), "de");
        var who = Add(host);
        Assert.Equal(0.0, Content.Value.InhabitantModel.Needs.Single(n => n.Id == Cleanliness).NeglectBelow);

        // Digging: the data's rule takes cleanliness.
        var before = who.Needs[Cleanliness];
        Do(host, who, new Activity("dig", null, who.Position, null));
        Assert.True(who.Needs[Cleanliness] < before - 0.01, $"after digging {who.Needs[Cleanliness]:0.000}, before {before:0.000}");

        // Washing at spring water fills it again.
        who.Needs[Cleanliness] = 0.2;
        var water = host.Objects.Spawn("spring_water", new Position(who.Position.X + 0.5, who.Position.Z));
        Do(host, who, new Activity("wash", water.Id, water.Position, null));
        Assert.True(who.Needs[Cleanliness] > 0.7, $"after washing {who.Needs[Cleanliness]:0.000}");
        Assert.True(host.Objects.TryGet(water.Id, out _), "washing uses no water up");
    }

    [Fact]
    public void RainCleansOnlyWhoStandsInItAndOnlyPartly()
    {
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 7, new MockDecisionPort(), "de", "start_island");
        var rain = Content.Value.InhabitantModel.Needs.Single(n => n.Id == Cleanliness).RisesInRain!;
        var who = host.Inhabitants.All.First(i => !host.Body!.Sheltered(i.Position));
        foreach (var other in host.Inhabitants.All)
        {
            other.Needs[Cleanliness] = 0.1;
        }

        host.WeatherSystem!.Force("rain", host.World.Tick);
        host.World.Run(host.World.Calendar.Settings.TicksPerHour * 2);
        host.WeatherSystem.Force("rain", host.World.Tick);
        Assert.True(who.Needs[Cleanliness] > 0.1 + rain.PerHour, $"after two hours of rain {who.Needs[Cleanliness]:0.000}");

        // Never above the data's up_to by rain alone.
        who.Needs[Cleanliness] = rain.UpTo - 0.001;
        host.World.Run(host.World.Calendar.Settings.TicksPerHour);
        Assert.True(who.Needs[Cleanliness] <= rain.UpTo + 1e-9, $"rain alone gave {who.Needs[Cleanliness]:0.000}");
    }

    [Fact]
    public void ASaveFromBeforeCleanlinessLoadsWithItFull()
    {
        var host = SimulationHost.CreatePlaceholderWorld(ContentDirectory, 3, new MockDecisionPort(), "de");
        var state = StateCodec.Capture(host);
        var older = state with
        {
            Inhabitants = [.. state.Inhabitants.Select(i => i with { Needs = i.Needs.Where(n => n.Key != Cleanliness).ToDictionary(n => n.Key, n => n.Value, StringComparer.Ordinal) })],
        };
        var settings = Contracts.Validation.ContractSerializer.Deserialize<Contracts.DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(Content.Value, settings, new MockDecisionPort(), "de"), older);
        Assert.All(loaded.Inhabitants.All, i => Assert.Equal(1.0, i.Needs[Cleanliness]));
    }

    private static Inhabitant Add(SimulationHost host)
    {
        var model = host.Content.InhabitantModel;
        var who = new Inhabitant("inh-000001", "female", 1, new Position(0, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), model.WillToLive.Start);
        host.Inhabitants.Add(who);
        return who;
    }

    private static void Do(SimulationHost host, Inhabitant who, Activity activity)
    {
        who.Resting.Clear();
        who.Repeat = null;
        who.Activity = activity;
        for (var i = 0; i < 400 && who.Activity is { } a && a.Action == activity.Action; i++)
        {
            host.World.Run(1);
        }
    }
}
