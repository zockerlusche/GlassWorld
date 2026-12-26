using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// B2681 (W1938, Marcel live): sleep works while sleeping (the value rises instead of sinking and jumping at the
/// end), a pressing need wakes a sleeper (nobody dies of thirst in its sleep), and an answer asked for while sleepy
/// is not carried out once rested. Values come from the data.
/// </summary>
public sealed class SleepTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly ContentSet Content = ContentSet.Load(ContentDirectory);
    private static readonly string SleepAction = Content.InhabitantModel.Togetherness!.SleepAction;
    private static readonly double SleepNeglect = Content.InhabitantModel.Needs.Single(n => n.Id == "sleep").NeglectBelow;
    private static readonly string[] NightThoughts = ["Morgen ist viel zu tun.", "Noch einer."];

    [Fact]
    public void SleepRisesWhileSleepingAndAWholeNightFillsIt()
    {
        var (host, sleeper) = Alone();
        sleeper.Needs["sleep"] = 0.4;
        Start(host, sleeper);
        var duration = host.Content.Actions.Timing(SleepAction).DurationTicks;

        host.World.Run(duration / 2);
        Assert.True(host.Inhabitants.IsAsleep(sleeper));
        Assert.True(sleeper.Needs["sleep"] > 0.6, $"half a night: sleep {sleeper.Needs["sleep"]:0.000}");

        // It wakes by the end of the night at the latest (B2778: rested by day it may wake earlier); what it slept stays.
        double? atWaking = null;
        host.Inhabitants.Reported += e =>
        {
            if (e.InhabitantId == sleeper.Id && e.Action == SleepAction && e.Kind is InhabitantsSystem.ActionFinished or InhabitantsSystem.ActionCancelled)
            {
                atWaking ??= sleeper.Needs["sleep"];
            }
        };
        host.World.Run((duration / 2) + 2);
        Assert.False(host.Inhabitants.IsAsleep(sleeper));

        // Woken by the day once rested (B2828: the day's line, 0.8) or at the night's end - rested either way.
        var rested = Content.InhabitantModel.Togetherness!.WakeRested!.At;
        Assert.True(atWaking >= rested, $"a night: sleep {atWaking:0.000}");
    }

    [Fact]
    public void ASleeperNeitherSpeaksNorThinksAloudButAWakeOneDoes()
    {
        // A1710 (D1112 #8): a late answer or the night look-back must not put words over a sleeping figure.
        var (host, sleeper) = Alone();
        sleeper.Needs["sleep"] = 0.4;
        Start(host, sleeper);
        host.World.Run(2);
        Assert.True(host.Inhabitants.IsAsleep(sleeper));
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        var tick = host.World.Tick;
        host.Inhabitants.Report(new WorldEvent("thought", tick, sleeper.Id, null, null) { Text = "Morgen ist viel zu tun." });
        host.Inhabitants.Report(new WorldEvent("said", tick, sleeper.Id, null, null) { Text = "Hallo." });
        host.Inhabitants.Report(new WorldEvent("action_finished", tick, sleeper.Id, "idle", null));
        Assert.Equal(["action_finished"], events.Select(e => e.Kind));

        // The night's thoughts wait for the morning (data: the latest thoughts_on_waking), the words are gone.
        var keep = host.Content.InhabitantModel.Togetherness!.ThoughtsOnWaking!.Value;
        host.Inhabitants.Report(new WorldEvent("thought", tick, sleeper.Id, null, null) { Text = "Noch einer." });
        sleeper.Activity = null;
        events.Clear();
        host.World.Step();
        var morning = events.Where(e => e.Kind == "thought" && e.InhabitantId == sleeper.Id).Select(e => e.Text).ToList();
        Assert.Equal(NightThoughts.TakeLast(keep), morning);
        Assert.DoesNotContain(events, e => e.Kind == "said");
    }

    [Fact]
    public void ThePlayersWordWakesASleeperSoItsAnswerIsShown()
    {
        // A1710 (GW3/GW2 #455): talking to a sleeper wakes it; it answers awake, nothing hangs.
        var (host, sleeper) = Alone();
        sleeper.Needs["sleep"] = 0.4;
        Start(host, sleeper);
        host.World.Run(2);
        Assert.True(host.Inhabitants.IsAsleep(sleeper));
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        host.Inhabitants.WakeForPlayer(host.World, sleeper);
        Assert.False(host.Inhabitants.IsAsleep(sleeper));
        Assert.Contains(events, e => e.Kind == InhabitantsSystem.ActionCancelled && e.Detail == InhabitantsSystem.WokenByPlayer);
        host.Inhabitants.Report(new WorldEvent("said", host.World.Tick, sleeper.Id, null, null) { Text = "Ich habe geschlafen." });
        Assert.Equal("said", events[^1].Kind);
    }

    [Fact]
    public void ThirstBelowItsThresholdWakesTheSleeperAndWhatItSleptStays()
    {
        var (host, sleeper) = Alone();
        var thirst = Content.InhabitantModel.Needs.Single(n => n.Id == "thirst");
        sleeper.Needs["sleep"] = 0.2;
        sleeper.Needs["thirst"] = thirst.NeglectBelow + 0.02;
        Start(host, sleeper);
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;

        bool Woken(WorldEvent e) => e.Kind == InhabitantsSystem.ActionCancelled && e.InhabitantId == sleeper.Id && e.Action == SleepAction && e.Detail!.StartsWith(InhabitantsSystem.WokenByNeed, StringComparison.Ordinal);
        var limit = host.Content.Actions.Timing(SleepAction).DurationTicks;
        for (var i = 0; i < limit && !events.Any(Woken); i++)
        {
            host.World.Step();
        }

        var woken = Assert.Single(events, Woken);
        Assert.Equal(InhabitantsSystem.WokenByNeed + "/thirst", woken.Detail);
        Assert.DoesNotContain(events, e => e.Kind == InhabitantsSystem.ActionFinished && e.Action == SleepAction);
        Assert.True(sleeper.Needs["sleep"] > 0.2, "the hours it slept count");

        // Awake, still thirsty and not exhausted, it does not lie down again (no sleep-wake loop without water):
        // the next hours while its sleep stays above the exhaustion threshold.
        var exhausted = Content.InhabitantModel.Needs.Single(n => n.Id == "sleep").NeglectBelow;
        for (var i = 0; i < 2 * host.World.Calendar.Settings.TicksPerHour && sleeper.Needs["sleep"] >= exhausted; i++)
        {
            host.World.Step();
        }

        Assert.DoesNotContain(events, e => e.Kind == InhabitantsSystem.ActionStarted && e.Action == SleepAction && e.Tick > woken.Tick);
    }

    [Fact]
    public void AQueuedSleepIsDroppedWhenTheInhabitantIsRested()
    {
        var (host, rested) = Alone();
        rested.Needs["sleep"] = 0.96;
        rested.Planned = new Activity(SleepAction, null, rested.Position, null, DecidedTick: host.World.Tick);
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;

        host.World.Step();
        Assert.Contains(events, e => e.Kind == InhabitantsSystem.AnswerExpired && e.Action == SleepAction && e.Detail == InhabitantsSystem.NeedMet);
        Assert.False(host.Inhabitants.IsAsleep(rested));
    }

    [Theory]
    [InlineData(1UL)]
    [InlineData(7UL)]
    public void ThreeDaysNoSleeperBelowThePressingThresholdsAndNoSleepWhenRested(ulong seed)
    {
        // The TL's check (#22587): over three days nobody sleeps on with a pressing need below its threshold (one
        // tick of decay as tolerance), and no sleep starts while the sleep need is above the point where the
        // routine stops offering it.
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, seed, new MockDecisionPort(), "de", "start_island");
        var pressing = Content.InhabitantModel.Needs.Where(n => n.NeglectBelow > 0 && n.Id != "sleep").ToList();
        var perTick = pressing.ToDictionary(n => n.Id, n => n.DecayPerHour / host.World.Calendar.Settings.TicksPerHour);
        var sleepStarts = new List<double>();
        host.Inhabitants.Reported += e =>
        {
            // B2680: at bedtime the rested lie down too - that is no 'sleep when rested' of the needs.
            if (e.Kind == InhabitantsSystem.ActionStarted && e.Action == SleepAction && e.Detail != InhabitantsSystem.Bedtime)
            {
                sleepStarts.Add(host.Inhabitants.All.Single(i => i.Id == e.InhabitantId).Needs["sleep"]);
            }
        };

        var violations = new List<string>();
        for (var t = 0; t < host.World.Calendar.TicksPerDay * 3; t++)
        {
            host.World.Step();
            // One exhausted itself (sleep below its own threshold) sleeps until it is not; then, after the data's
            // least minutes of sleep (wake_after_minutes), it is woken.
            var timing = host.Content.Actions.Timing(SleepAction);
            foreach (var sleeper in host.Inhabitants.All.Where(i => host.Inhabitants.IsAsleep(i) && i.Needs["sleep"] >= SleepNeglect
                && timing.DurationTicks - i.Activity!.RemainingTicks!.Value > timing.WakeAfterTicks))
            {
                violations.AddRange(pressing.Where(n => sleeper.Needs[n.Id] < n.NeglectBelow - perTick[n.Id] - 1e-9).Select(n => $"{sleeper.Id} asleep with {n.Id} {sleeper.Needs[n.Id]:0.000} at tick {host.World.Tick}"));
            }
        }

        Assert.Empty(violations.Take(5));
        Assert.NotEmpty(sleepStarts);
        Assert.All(sleepStarts, s => Assert.True(s <= 0.5, $"a sleep started at sleep {s:0.000}"));
    }

    [Fact]
    public void NobodyLiesDownInTheWaterOneOnAWetCellGoesToDryGroundFirst()
    {
        // A1498 (B2828, Marcel 15a: one lay in the stream).
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 23, new MockDecisionPort(), "de", "start_island");
        TestData.AcquaintStartPairs(host.Inhabitants.All); // B2937: sleeping near someone familiar needs a pair that has found each other
        var map = host.Map!;
        var within = Content.InhabitantModel.Togetherness!.DryGroundWithinM!.Value;
        var sleeper = host.Inhabitants.All.First();
        Position? wet = null;
        for (var z = 0; z < map.Map.DepthCells && wet is null; z++)
        {
            for (var x = 0; x < map.Map.WidthCells && wet is null; x++)
            {
                var cell = map.Map.Cell(x, z);
                if (cell.Water == Map.WaterKind.Fresh && cell.WalkCost != Map.MapCell.Blocked && map.DryGroundNear(map.CentreOf(x, z), within) is { } dry && dry != map.CentreOf(x, z))
                {
                    wet = map.CentreOf(x, z);
                }
            }
        }

        Assert.NotNull(wet);
        sleeper.Position = wet!.Value;
        foreach (var need in sleeper.Needs.Keys.ToList())
        {
            sleeper.Needs[need] = 1.0;
        }

        sleeper.Needs["sleep"] = 0.3;
        sleeper.Activity = new Activity(SleepAction, null, sleeper.Position, null);
        sleeper.Planned = null;
        Position? where = null;
        host.Inhabitants.Reported += e =>
        {
            if (e.InhabitantId == sleeper.Id && e.Kind == InhabitantsSystem.ActionStarted && e.Action == SleepAction)
            {
                where ??= sleeper.Position;
            }
        };
        host.World.Run(host.World.Calendar.Settings.TicksPerHour);

        Assert.NotNull(where);
        var at = map.CellOf(where!.Value)!.Value;
        Assert.Equal(Map.WaterKind.None, map.Map.Cell(at.X, at.Z).Water);

        // Review GW3 #507: the dry ground lies in the walker's own area (reachable, not across deep water) ...
        var start = map.CellOf(wet!.Value)!.Value;
        Assert.Equal(map.AreaOf(start.X, start.Z), map.AreaOf(at.X, at.Z));

        // ... and on ground nobody can walk there is none: it sleeps where it stands instead of trying a walk again and again.
        for (var z = 0; z < map.Map.DepthCells; z++)
        {
            for (var x = 0; x < map.Map.WidthCells; x++)
            {
                if (map.Map.Cell(x, z).Water != Map.WaterKind.None && map.AreaOf(x, z) == 0)
                {
                    Assert.Null(map.DryGroundNear(map.CentreOf(x, z), within));
                    return;
                }
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // somebody sleeps close to the dry spot
    public void ATiredBabyOnAWetCellHalfAStepBesideDryGroundFallsAsleep(bool somebodyLiesThere)
    {
        // A3293 (L12622, world 11): a baby stood on a wet cell 0.75 m from the dry ground it was sent to. That is within the reach
        // of sleeping, so it counted as arrived, was sent there again, and lay awake for 32 hours.
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 23, new MockDecisionPort(), "de", "start_island");
        TestData.AcquaintStartPairs(host.Inhabitants.All);
        var map = host.Map!;
        var within = Content.InhabitantModel.Togetherness!.DryGroundWithinM!.Value;
        var reach = Content.Actions.Timing(SleepAction).ReachM;
        var spot = (
            from z in Enumerable.Range(0, map.Map.DepthCells)
            from x in Enumerable.Range(0, map.Map.WidthCells)
            let cell = map.Map.Cell(x, z)
            where cell.Water == Map.WaterKind.Fresh && cell.WalkCost != Map.MapCell.Blocked
            let centre = map.CentreOf(x, z)
            let dry = map.DryGroundNear(centre, within)
            where dry is not null && dry != centre && Math.Abs(dry.Value.X - centre.X) + Math.Abs(dry.Value.Z - centre.Z) < 1.01
            select new Position(centre.X + (0.3 * (dry.Value.X - centre.X)), centre.Z + (0.3 * (dry.Value.Z - centre.Z)))).First();
        var target = map.DryGroundNear(spot, within)!.Value;
        Assert.True(Math.Sqrt(Math.Pow(target.X - spot.X, 2) + Math.Pow(target.Z - spot.Z, 2)) <= reach, "the dry ground lies within the reach");
        var sleeper = host.Inhabitants.All.First();
        (sleeper.Position, sleeper.BornTick, sleeper.LifeStage) = (spot, host.World.Tick, "baby");
        foreach (var need in sleeper.Needs.Keys.ToList())
        {
            sleeper.Needs[need] = 1.0;
        }

        sleeper.Needs["sleep"] = 0.3;
        sleeper.Activity = new Activity(SleepAction, null, spot, null);
        sleeper.Planned = null;
        if (somebodyLiesThere)
        {
            var other = host.Inhabitants.All.Skip(1).First();
            other.Position = new Position(target.X + (0.3 * (target.X - spot.X)), target.Z + (0.3 * (target.Z - spot.Z)));
            other.Activity = new Activity(SleepAction, null, other.Position, 10_000);
        }

        for (var tick = 0; tick < 40 && !host.Inhabitants.IsAsleep(sleeper); tick++)
        {
            host.World.Step();
        }

        Assert.True(host.Inhabitants.IsAsleep(sleeper), $"still awake at {sleeper.Position}, dry ground at {target}");
        if (!somebodyLiesThere)
        {
            var at = map.CellOf(sleeper.Position)!.Value;
            Assert.Equal(Map.WaterKind.None, map.Map.Cell(at.X, at.Z).Water);
        }
    }

    private static (SimulationHost Host, Inhabitant Sleeper) Alone()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 3, new MockDecisionPort(), "de");
        var model = Content.InhabitantModel;
        var sleeper = new Inhabitant(
            "inh-000001",
            "female",
            1,
            new Position(0, 0),
            model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal),
            model.WillToLive.Start);
        host.Inhabitants.Add(sleeper);
        return (host, sleeper);
    }

    /// <summary>Puts the inhabitant to sleep as the routine would start it (the countdown begins on the next step).</summary>
    private static void Start(SimulationHost host, Inhabitant sleeper)
    {
        sleeper.Activity = new Activity(SleepAction, null, sleeper.Position, null);
        host.World.Step();
        Assert.True(host.Inhabitants.IsAsleep(sleeper));
    }
}
