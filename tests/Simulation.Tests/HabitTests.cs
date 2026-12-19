using System.Globalization;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1391 PR4 (B9-5 R12): habits are the inhabitant's own imprinting (B4a R6), never a plan in the code - a habit of the time
/// of day raises the routine's weight of its action; a time of day that passes without one of its habits is the event
/// habit_missed. When each imprinted action was last started is saved and hashed.
/// </summary>
public sealed class HabitTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-habits-" + Guid.NewGuid().ToString("N"));

    public HabitTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void AHabitOfTheTimeOfDayRaisesItsActionInTheRoutineAndNothingElse()
    {
        var (host, one) = World();
        var imprinting = host.Content.Knowledge!.Imprinting!;
        var now = Phase(host);
        var options = new List<Candidate> { new("wander", null, 0.2), new("idle", null, 0.2) };

        host.Inhabitants.WeighHabits(host.World, one, options);
        Assert.Equal(0.2, options[0].Score, 9); // no habit, no weight

        one.Imprints[new ImprintKey("wander", string.Empty, string.Empty, now)] = imprinting.FullAt;
        host.Inhabitants.WeighHabits(host.World, one, options);
        Assert.Equal(0.2 * (1 + imprinting.HabitWeight!.Value), options[0].Score, 9);
        Assert.Equal(0.2, options[1].Score, 9);

        // Kept already in this time of day: the habit draws to it once, not again and again.
        one.HabitStarted[new ImprintKey("wander", string.Empty, string.Empty, now)] = host.World.Tick;
        var kept = new List<Candidate> { new("wander", null, 0.2) };
        host.Inhabitants.WeighHabits(host.World, one, kept);
        Assert.Equal(0.2, kept[0].Score, 9);

        // A habit of another time of day does not count now.
        one.Imprints.Clear();
        one.Imprints[new ImprintKey("idle", string.Empty, string.Empty, now == "night" ? "day" : "night")] = imprinting.FullAt;
        var other = new List<Candidate> { new("idle", null, 0.2) };
        host.Inhabitants.WeighHabits(host.World, one, other);
        Assert.Equal(0.2, other[0].Score, 9);
    }

    [Fact]
    public void ATimeOfDayThatEndsWithoutAHabitIsAMissedHabitAndAKeptOneIsNot()
    {
        var (host, one) = World();
        var imprinting = host.Content.Knowledge!.Imprinting!;
        var missed = new List<WorldEvent>();
        host.Inhabitants.Reported += e => missed.AddRange(e.Kind == "habit_missed" && e.InhabitantId == one.Id ? [e] : []);

        // Run to the start of a time of day, give the inhabitant two habits of it, keep one of them.
        RunToPhaseChange(host);
        var phase = Phase(host);
        var kept = new ImprintKey("idle", string.Empty, string.Empty, phase);
        var skipped = new ImprintKey("carve", "type", "sandstone", phase); // nothing to carve here: never started
        one.Imprints[kept] = imprinting.FullAt;
        one.Imprints[skipped] = imprinting.FullAt;
        one.HabitStarted[kept] = host.World.Tick;
        one.HabitStarted.Remove(skipped);

        RunToPhaseChange(host, keep: () => one.Imprints[kept] = one.Imprints[skipped] = imprinting.FullAt);
        one.Imprints[kept] = one.Imprints[skipped] = imprinting.FullAt;
        host.World.Step(); // the first step of the new time of day looks back on the one that ended
        var e = Assert.Single(missed);
        Assert.Equal(("carve", "sandstone", phase), (e.Action, e.TargetId, e.Detail));
    }

    [Fact]
    public void WhenTheImprintedActionsWereLastStartedIsSavedAndHashed()
    {
        var (host, one) = World();
        host.World.Run(2);
        var before = host.World.StateHash();
        one.HabitStarted[new ImprintKey("wander", string.Empty, string.Empty, Phase(host))] = host.World.Tick;
        Assert.NotEqual(before, host.World.StateHash());

        var path = Path.Combine(_directory, "habits.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
        Assert.Equal(one.HabitStarted, loaded.Inhabitants.Get(one.Id).HabitStarted);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
    }

    private static string Phase(SimulationHost host) => host.World.Now.Phase.ToString().ToLower(CultureInfo.InvariantCulture);

    private static void RunToPhaseChange(SimulationHost host, Action? keep = null)
    {
        var start = host.World.Now.Phase;
        for (var t = 0; t < host.World.Calendar.TicksPerDay && host.World.Now.Phase == start; t++)
        {
            keep?.Invoke();
            host.World.Step();
        }
    }

    private static (SimulationHost Host, Inhabitant One) World()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 3, new SilentPort(), "de");
        var model = host.Content.InhabitantModel;
        var one = new Inhabitant("inh-000001", "female", 1, new Position(0, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0);
        host.Inhabitants.Add(one);
        return (host, one);
    }

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
