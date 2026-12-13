using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.Player;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A2955 (finding GW3): an inhabitant drinks from a gifted spring; saved, loaded and run on, the state hash parted from the
/// run that was not saved. It did not come from the core: the finding's loaded world got a <see cref="ReplayDecisionPort"/>
/// over the log as it was at the save, while the running world kept its <see cref="MockDecisionPort"/> - the first question
/// asked after the save (the leisure question when the drink ends) was answered in one world and not in the other. With the
/// same decider on both sides, loading is the same as running on, with and without a gift: this test keeps it so.
/// (A replay port answers only what its log holds - it is for replaying from the start, not for running on.)
/// </summary>
public sealed class LoadDrinkTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-loaddrink-" + Guid.NewGuid().ToString("N"));

    public LoadDrinkTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData(true, 40, "silent")]
    [InlineData(false, 40, "silent")]
    [InlineData(true, 3, "silent")]
    [InlineData(true, 40, "mock")]
    [InlineData(false, 40, "mock")]
    [InlineData(true, 3, "mock")]
    public void SavedWhileDrinkingFromAGiftedSpringLoadingIsTheSameAsRunningOn(bool gift, int ticksBeforeSave, string port)
    {
        var host = Thirsty(port == "silent" ? new SilentPort() : new MockDecisionPort());
        if (gift)
        {
            Assert.True(host.Decisions.Submit(new PlayerCommand(PlayerSystem.PlaceGift, null) { TypeId = "spring_water", X = 5, Z = 0 }).Accepted);
        }
        else
        {
            host.Objects.Spawn("spring_water", new Position(5, 0));
        }

        host.World.Run(ticksBeforeSave);
        var path = Path.Combine(_directory, $"world-{gift}-{ticksBeforeSave}.sqlite");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = Contracts.Validation.ContractSerializer.Deserialize<Contracts.DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        IDecisionPort after = port == "silent" ? new SilentPort() : new MockDecisionPort();
        var loaded = StateCodec.Restore(new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, after, "de"), SaveGameStore.Load(path));
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());

        var who = host.Inhabitants.All.First();
        var lines = new List<string>();
        for (var t = 0; t < 400; t++)
        {
            host.World.Step();
            loaded.World.Step();
            var a = host.World.StateHash();
            var b = loaded.World.StateHash();
            if (a != b)
            {
                var other = loaded.Inhabitants.Get(who.Id);
                lines.Add($"tick {host.World.Tick}: running {who.Activity?.Action}/{who.Activity?.TargetId}/{who.Activity?.RemainingTicks} thirst {who.Needs["thirst"]:0.000000}"
                    + $" | loaded {other.Activity?.Action}/{other.Activity?.TargetId}/{other.Activity?.RemainingTicks} thirst {other.Needs["thirst"]:0.000000}");
                lines.Add(Diff(host, loaded));
                break;
            }
        }

        Assert.True(lines.Count == 0, string.Join(" || ", lines));
    }

    /// <summary>Which systems' captured state differs (the save state as JSON, part by part).</summary>
    private static string Diff(SimulationHost a, SimulationHost b)
    {
        var sa = System.Text.Json.JsonSerializer.SerializeToNode(StateCodec.Capture(a))!.AsObject();
        var sb = System.Text.Json.JsonSerializer.SerializeToNode(StateCodec.Capture(b))!.AsObject();
        var parts = new List<string>();
        foreach (var (key, value) in sa)
        {
            var other = sb[key];
            if ((value?.ToJsonString() ?? "null") != (other?.ToJsonString() ?? "null"))
            {
                var x = value?.ToJsonString() ?? "null";
                var y = other?.ToJsonString() ?? "null";
                var at = 0;
                while (at < Math.Min(x.Length, y.Length) && x[at] == y[at])
                {
                    at++;
                }

                parts.Add($"{key}: ...{x.Substring(Math.Max(0, at - 60), Math.Min(160, x.Length - Math.Max(0, at - 60)))} VS ...{y.Substring(Math.Max(0, at - 60), Math.Min(160, y.Length - Math.Max(0, at - 60)))}");
            }
        }

        return parts.Count == 0 ? "no captured part differs (unsaved state)" : string.Join(" ## ", parts);
    }

    private static SimulationHost Thirsty(IDecisionPort port)
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 1, port, "de");
        var needs = host.Content.InhabitantModel.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal);
        needs["thirst"] = 0.05;
        host.Inhabitants.Add(new Inhabitant("inh-000001", "female", 1, new Position(0, 0), needs, new Dictionary<string, double>(StringComparer.Ordinal), new Dictionary<string, double>(StringComparer.Ordinal), 0.8));
        return host;
    }

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
