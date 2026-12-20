using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1392 PR1 (B9 R15, Leitbild): the one death rule of the core. A life ends only after the data's days of fading without a
/// break (old age leads into the same way), never in the data's never_stages, and never anywhere else in the code. The one
/// who died leaves the world, its id is never given again, the event died names its cause, and the world goes on.
/// </summary>
public sealed class DeathRuleTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-death-" + Guid.NewGuid().ToString("N"));

    public DeathRuleTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void AfterTheDataDaysOfFadingWithoutABreakALifeEndsGentlyAndTheWorldGoesOn()
    {
        var (host, a, b) = Two(neglect: true);
        var died = new List<WorldEvent>();
        host.Inhabitants.Reported += e => died.AddRange(e.Kind == LifeEndSystem.Died ? [e] : []);
        var days = host.Content.Death!.FadingDaysUntilDeath;

        // One day short: still alive.
        Fade(host, a, (days * host.World.Calendar.TicksPerDay) - host.World.Calendar.Settings.TicksPerHour);
        Assert.True(host.Inhabitants.TryGet(a.Id, out _));
        Assert.Empty(died);

        Fade(host, a, 2 * host.World.Calendar.Settings.TicksPerHour);
        Assert.False(host.Inhabitants.TryGet(a.Id, out _));
        var e = Assert.Single(died);
        Assert.Equal((a.Id, LifeEndSystem.Neglect), (e.InhabitantId, e.Detail));
        Assert.Equal("fading_days", e.Causes!.Check);
        Assert.True(host.LifeEnd!.IsDead(a.Id));
        Assert.DoesNotContain(a.Id, b.Partners);

        // The world goes on with the one left.
        host.World.Run(host.World.Calendar.TicksPerDay);
        Assert.True(host.Inhabitants.TryGet(b.Id, out _));
    }

    [Fact]
    public void FadingThatEndsStartsTheCountAnew()
    {
        var (host, a, _) = Two();
        var days = host.Content.Death!.FadingDaysUntilDeath;
        Fade(host, a, (days * host.World.Calendar.TicksPerDay) - (2 * host.World.Calendar.Settings.TicksPerHour));
        a.WillToLive = 1.0;
        host.World.Run(2 * host.World.Calendar.Settings.TicksPerHour);
        Assert.Null(host.LifeEnd!.FadingSince(a.Id));

        Fade(host, a, (days * host.World.Calendar.TicksPerDay) - (2 * host.World.Calendar.Settings.TicksPerHour));
        Assert.True(host.Inhabitants.TryGet(a.Id, out _), "the count began again");
    }

    [Fact]
    public void NobodyInTheNeverStagesDiesButAChildCanAfterLongNeglect()
    {
        var (host, a, b) = Two(neglect: true);
        var never = host.Content.Death!.NeverStages.First();
        a.LifeStage = never;
        a.BornTick = host.World.Tick; // a newborn by its age, so the aging keeps the stage
        b.LifeStage = "child";
        b.BornTick = host.World.Tick - (long)Math.Round(7 * host.Aging!.TicksPerYear);
        var days = (int)Math.Ceiling(host.LifeEnd!.DaysUntilDeath(b, host.World.Tick));
        for (var t = 0; t < (days + 2) * host.World.Calendar.TicksPerDay; t++)
        {
            a.WillToLive = b.WillToLive = 0.05;
            host.World.Step();
        }

        Assert.True(host.Inhabitants.TryGet(a.Id, out _), $"nobody dies as a {never}");
        Assert.False(host.Inhabitants.TryGet(b.Id, out _), "a child is under the same rule as everyone (B2484)");
    }

    [Fact]
    public void TheOlderTheMoreSensitiveTheSameFadingEndsAnOlderLifeSooner()
    {
        // B3098 (Marcel F5765 = A): babies and toddlers never; from then on the days of fading shrink with age (data curve).
        var (host, a, b) = Two(neglect: true);
        var year = host.Aging!.TicksPerYear;
        a.BornTick = host.World.Tick - (long)Math.Round(60.5 * year);
        b.BornTick = host.World.Tick - (long)Math.Round(20.5 * year);
        a.LifeStage = b.LifeStage = "adult";
        Assert.True(host.LifeEnd!.DaysUntilDeath(a, host.World.Tick) < host.LifeEnd.DaysUntilDeath(b, host.World.Tick));

        var died = new List<string>();
        host.Inhabitants.Reported += e => died.AddRange(e.Kind == LifeEndSystem.Died ? [e.InhabitantId] : []);
        var limit = (long)Math.Ceiling((host.LifeEnd.DaysUntilDeath(b, host.World.Tick) + 1) * host.World.Calendar.TicksPerDay);
        for (var t = 0; t < limit && died.Count < 2; t++)
        {
            foreach (var who in host.Inhabitants.All)
            {
                who.WillToLive = 0.05;
            }

            host.World.Step();
        }

        Assert.Equal([a.Id, b.Id], died);
    }

    [Fact]
    public void WithNeglectSwitchedOffLongFadingEndsNoLifeButTheCountRunsOn()
    {
        // F5767 = B (Marcel 19.12.): no death of neglect until A1816 brings health - the shipped data switch it off.
        var (host, a, b) = Two();
        Assert.False(host.Content.Death!.NeglectEndsLife, "the shipped data switch neglect off (F5767 = B)");
        Assert.False(host.LifeEnd!.NeglectEndsLife);
        var died = new List<WorldEvent>();
        host.Inhabitants.Reported += e => died.AddRange(e.Kind == LifeEndSystem.Died ? [e] : []);
        var days = (long)Math.Ceiling(host.LifeEnd.DaysUntilDeath(a, host.World.Tick)) * 3;
        b.LifeStage = "child";
        for (var t = 0; t < days * host.World.Calendar.TicksPerDay; t++)
        {
            a.WillToLive = b.WillToLive = 0.05; // below fading_below
            host.World.Step();
        }

        Assert.Empty(died);
        Assert.True(host.Inhabitants.TryGet(a.Id, out _));
        Assert.True(host.Inhabitants.TryGet(b.Id, out _));
        Assert.NotNull(host.LifeEnd.FadingSince(a.Id));
    }

    [Fact]
    public void WithNeglectSwitchedOffOldAgeStillEndsALife()
    {
        // F5767 = B: only old age - an old one fading dies of age, a young one fading beside it lives on.
        var (host, a, b) = Two();
        a.BornTick = host.World.Tick - (long)Math.Round(((host.Content.Death!.Age!.FromYears) + 5.5) * host.Aging!.TicksPerYear);
        b.BornTick = host.World.Tick - (long)Math.Round(25.5 * host.Aging.TicksPerYear);
        var died = new List<WorldEvent>();
        host.Inhabitants.Reported += e => died.AddRange(e.Kind == LifeEndSystem.Died ? [e] : []);
        // A3159: plus the wait for its sleep (at most the data's hours).
        var limit = (long)Math.Ceiling((host.LifeEnd!.DaysUntilDeath(a, host.World.Tick) + 1 + (host.Content.Death.Age.AsleepWithinHours!.Value / 24.0)) * host.World.Calendar.TicksPerDay);
        for (var t = 0; t < limit && died.Count == 0; t++)
        {
            a.WillToLive = b.WillToLive = 0.05;
            host.World.Step();
        }

        var e = Assert.Single(died);
        Assert.Equal((a.Id, LifeEndSystem.Age), (e.InhabitantId, e.Detail));
        Assert.Equal("age_fading_days", e.Causes!.Check);
        Assert.True(host.Inhabitants.TryGet(b.Id, out _), "the young one does not die of neglect");
    }

    [Fact]
    public void OnTheAgeWayALifeEndsAsleepItsTimeComeWhileAwakeItWaitsForTheSleep()
    {
        // A3159 (B9 R28, GWTL #53076): died comes at a sleeping, lying figure - the presentation's gentle light.
        var (host, a, _) = Two();
        var (died, due) = Due(host, a);
        Assert.Empty(died);

        // Awake when its time has come: nothing yet, for hours.
        var tph = host.World.Calendar.Settings.TicksPerHour;
        for (var t = 0L; t < 10 * tph && died.Count == 0; t++)
        {
            Awake(host, a);
        }

        Assert.Empty(died);
        Assert.True(host.World.Tick >= due + (10 * tph) - 1);

        // It falls asleep: at the next hour it ends, asleep.
        for (var t = 0L; t < 2 * tph && died.Count == 0; t++)
        {
            a.Activity = new Activity("sleep", null, a.Position, 10_000);
            a.WillToLive = 0.05;
            host.World.Step();
        }

        var e = Assert.Single(died);
        Assert.Equal((a.Id, LifeEndSystem.Age), (e.InhabitantId, e.Detail));
        Assert.Equal("sleep", a.Activity?.Action);
    }

    [Fact]
    public void KeptAwakeTheAgeWayEndsAfterTheDataHoursAllTheSame()
    {
        // A3159: never put off without end - kept awake (a pressing need), it ends after the data's hours.
        var (host, a, _) = Two();
        var (died, due) = Due(host, a);
        var hours = host.Content.Death!.Age!.AsleepWithinHours!.Value;
        var tph = host.World.Calendar.Settings.TicksPerHour;
        for (var t = 0L; t < (hours + 2) * tph && died.Count == 0; t++)
        {
            Awake(host, a);
        }

        var e = Assert.Single(died);
        Assert.Equal(LifeEndSystem.Age, e.Detail);
        Assert.InRange(e.Tick - due, (hours * tph) - tph, (hours + 1) * tph);
    }

    // An old one fading until its time has come (kept awake): the died events, and the tick its time came.
    private static (List<WorldEvent> Died, long Due) Due(SimulationHost host, Inhabitant who)
    {
        who.BornTick = host.World.Tick - (long)Math.Round((host.Content.Death!.Age!.FromYears + 5.5) * host.Aging!.TicksPerYear);
        var died = new List<WorldEvent>();
        host.Inhabitants.Reported += e => died.AddRange(e.Kind == LifeEndSystem.Died ? [e] : []);
        Awake(host, who);
        var since = host.LifeEnd!.FadingSince(who.Id);
        for (var t = 0; since is null && t < host.World.Calendar.Settings.TicksPerHour * 2; t++)
        {
            Awake(host, who);
            since = host.LifeEnd.FadingSince(who.Id);
        }

        Assert.NotNull(since);
        var due = since.Value + (long)Math.Ceiling(host.LifeEnd.DaysUntilDeath(who, host.World.Tick) * host.World.Calendar.TicksPerDay);
        while (host.World.Tick < due && died.Count == 0)
        {
            Awake(host, who);
        }

        return (died, due);
    }

    // One step with the inhabitant fading and awake (busy with something that is no sleep).
    private static void Awake(SimulationHost host, Inhabitant who)
    {
        if (host.Inhabitants.TryGet(who.Id, out _))
        {
            who.WillToLive = 0.05;
            who.Activity = new Activity("idle", null, who.Position, 100_000_000);
        }

        host.World.Step();
    }

    [Fact]
    public void OldAgeLowersTheWillToLiveIntoTheSameWay()
    {
        var (host, a, _) = Two();
        var age = host.Content.Death!.Age!;
        a.BornTick = host.World.Tick - (long)Math.Round((age.FromYears + 1) * host.Aging!.TicksPerYear);
        var before = a.WillToLive;
        host.World.Run(host.World.Calendar.TicksPerDay);
        Assert.True(a.WillToLive < before, "old age lowers the will to live");
    }

    [Fact]
    public void OnlyTheLifeEndSystemTakesAnInhabitantOutOfTheWorld()
    {
        // The one place (R15): no other code may end a life - no accident, quarrel or drowning has a path.
        var src = Path.Combine(TestData.Root, "src");
        var callers = Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f).Contains(".RemoveDeceased(", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();
        Assert.Equal(["LifeEndSystem.cs"], callers);
    }

    [Fact]
    public void TheFadingCountAndTheDeadAreSavedAndHashed()
    {
        var (host, a, _) = Two();
        Fade(host, a, 3 * host.World.Calendar.Settings.TicksPerHour);
        Assert.NotNull(host.LifeEnd!.FadingSince(a.Id));

        var path = Path.Combine(_directory, "death.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
        Assert.Equal(host.LifeEnd.FadingSince(a.Id), loaded.LifeEnd!.FadingSince(a.Id));
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
    }

    private static void Fade(SimulationHost host, Inhabitant who, long ticks)
    {
        for (var t = 0; t < ticks; t++)
        {
            if (host.Inhabitants.TryGet(who.Id, out _))
            {
                who.WillToLive = 0.05; // below fading_below
            }

            host.World.Step();
        }
    }

    // Two adult partners in an empty world with a decider that never answers; neglect: switch the neglect way on (F5767 = B: off in the data).
    private static (SimulationHost Host, Inhabitant A, Inhabitant B) Two(bool neglect = false)
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 5, new SilentPort(), "de");
        if (neglect)
        {
            host.Content.Death!.NeglectEndsLife = true;
        }

        var model = host.Content.InhabitantModel;
        for (var i = 1; i <= 2; i++)
        {
            host.Inhabitants.Add(new Inhabitant($"inh-00000{i}", i == 1 ? "female" : "male", 25, new Position(i * 3, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
                model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
                model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0));
        }

        var a = host.Inhabitants.All.First();
        var b = host.Inhabitants.All.Last();
        a.LifeStage = b.LifeStage = "adult";
        a.Partners.Add(b.Id);
        b.Partners.Add(a.Id);
        return (host, a, b);
    }

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
