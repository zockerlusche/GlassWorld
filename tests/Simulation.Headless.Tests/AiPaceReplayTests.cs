using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Headless.Tests;

/// <summary>
/// A2820 (TH145, GWTL #53619): the game's speed, whom the camera follows and how long an AI job takes are logged
/// player commands (A1587 S1, <see cref="AiPace"/>) - a run with all three, given at different ticks, plays back
/// from its seed and its log to the same state at every tick, with the same requests and the same pace.
/// </summary>
public sealed class AiPaceReplayTests : IDisposable
{
    private const ulong Seed = 5;
    private const int Ticks = 1440;

    private static readonly string Content = ContentFolder.Find();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "gw-pace-replay-" + Guid.NewGuid().ToString("N"));

    public AiPaceReplayTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void ARunWithTheThreeCommandsPlaysBackAlikeAtEveryTick()
    {
        var recorded = Record(withRate: true);
        Assert.Contains(recorded.Host.Decisions.Log.Entries, e => e.Kind == DecisionLogKind.Command && e.Json.Contains(AiPace.SetAiRate, StringComparison.Ordinal));

        var log = new DecisionLog();
        foreach (var entry in recorded.Host.Decisions.Log.Entries)
        {
            log.Add(entry);
        }

        var replay = SimulationHost.CreatePlaceholderWorld(Content, Seed, new ReplayDecisionPort(log), "de", null, new SimulationHostOptions());
        replay.Decisions.LoadReplay(log);
        for (var t = 0; t < Ticks; t++)
        {
            replay.World.Step();
            Assert.Equal(recorded.Hashes[t], replay.World.StateHash());
            Assert.Equal(recorded.Paces[t], replay.Pace.ToString());
        }

        var then = recorded.Host.Decisions.Log.Entries;
        var now = replay.Decisions.Log.Entries;
        Assert.Equal(then.Count, now.Count);
        Assert.All(then.Zip(now), pair => Assert.True(DecisionLog.Agree(pair.First, pair.Second), $"log differs at tick {pair.First.Tick}"));
    }

    [Fact]
    public void TheSavedRunReplaysWithTheHeadlessReplay()
    {
        var recorded = Record(withRate: true);
        var save = Path.Combine(_folder, "pace.db");
        SaveGameStore.Save(save, StateCodec.Capture(recorded.Host) with { ContentFingerprint = ContentFingerprint.Compute(Content) });

        var result = ReplayCommand.Replay(Content, SaveGameStore.Load(save));
        Assert.True(result.Ok, result.Line);
        Assert.StartsWith($"REPLAY_OK hash={recorded.Host.World.StateHash()} ticks={Ticks}", result.Line, StringComparison.Ordinal);
    }

    [Fact]
    public void TheJobTimeReallyPacesTheRequests()
    {
        // The counter-check: without set_ai_rate the core counts with the data's fallback time, and fewer requests
        // fit into the fast hours - so the logged job time is part of what a replay must bring back.
        var withRate = Record(withRate: true);
        var without = Record(withRate: false);
        Assert.NotEqual(Requests(withRate.Host), Requests(without.Host));
        Assert.NotEqual(withRate.Hashes[^1], without.Hashes[^1]);
    }

    private static int Requests(SimulationHost host) => host.Decisions.Log.Entries.Count(e => e.Kind == DecisionLogKind.Request);

    /// <summary>
    /// One day with the mock AI: fast forward and the first inhabitant followed from the start, a measured job time
    /// at tick 200, back to normal speed and nobody followed at tick 700, another job time at tick 1000.
    /// </summary>
    private static Recorded Record(bool withRate)
    {
        var host = SimulationHost.CreatePlaceholderWorld(Content, Seed, MockDecisionPort.FromContent(Content), "de", null, new SimulationHostOptions());
        var fastest = host.Content.Calendar.Settings.FastForwardFactors.Max();
        var someone = host.Inhabitants.All.First().Id;
        var hashes = new List<string>();
        var paces = new List<string>();
        for (var t = 0; t < Ticks; t++)
        {
            switch (t)
            {
                case 0:
                    Accept(host, new PlayerCommand(AiPace.SetSpeed, null) { Amount = fastest });
                    Accept(host, new PlayerCommand(AiPace.SetFollowed, someone));
                    break;
                case 200 when withRate:
                    Accept(host, new PlayerCommand(AiPace.SetAiRate, null) { Amount = 100 });
                    break;
                case 700:
                    Accept(host, new PlayerCommand(AiPace.SetSpeed, null) { Amount = 1 });
                    Accept(host, new PlayerCommand(AiPace.SetFollowed, null));
                    break;
                case 1000 when withRate:
                    Accept(host, new PlayerCommand(AiPace.SetAiRate, null) { Amount = 3000 });
                    break;
            }

            host.World.Step();
            hashes.Add(host.World.StateHash());
            paces.Add(host.Pace.ToString());
        }

        return new Recorded(host, hashes, paces);
    }

    private static void Accept(SimulationHost host, PlayerCommand command) => Assert.True(host.Decisions.Submit(command).Accepted, command.Kind);

    private sealed record Recorded(SimulationHost Host, IReadOnlyList<string> Hashes, IReadOnlyList<string> Paces);
}
