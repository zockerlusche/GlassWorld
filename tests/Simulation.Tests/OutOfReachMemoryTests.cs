using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3318 (GWTL #57772): whoever could not get at a thing - too high, or no way there - remembers it for that thing: it weighs little
/// for the routine until the inhabitant sees it hang or lie otherwise, reaches higher itself, looks for a way from elsewhere, gets at
/// it or forgets. Found in L12826: grown-ups hungry for up to 101 h went back to the same high apples and eggs 223 times.
/// </summary>
public sealed class OutOfReachMemoryTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<string> SwitchedOff = new(CopyWithoutMemory);

    [Fact]
    public void AfterOneVainTryTheHighAppleWeighsLittleAndEverythingElseAsBefore()
    {
        var (host, who, high) = Island();
        var before = Options(host, who).Where(o => o.Action == "eat").ToList();
        Try(host, who, "eat", high);
        var vain = Assert.Single(who.Unreached);
        Assert.Equal((high.Id, high.Position, (int?)host.Map!.AboveCm(high.Id), null), (vain.TargetId, vain.At, vain.AboveCm, vain.From));

        var memory = host.Content.Brain.Weights.Repetition!.OutOfReach!;
        var after = Options(host, who).Where(o => o.Action == "eat").ToList();
        Assert.Equal(before.Where(o => o.TargetId == high.Id).Max(o => o.Score) * memory.Weight, after.Where(o => o.TargetId == high.Id).Max(o => o.Score), 6);
        var other = before.First(o => o.TargetId != high.Id && o.Score > 0);
        Assert.Contains(after, o => o.TargetId == other.TargetId && Math.Abs(o.Score - other.Score) < 1e-6);
    }

    [Fact]
    public void ItStaysToBeSeenAndClimbingToItWeighsAsBefore()
    {
        var (host, who, high) = Island();
        Remember(host, who, high);
        Assert.Contains(Options(host, who), o => o.Action == "eat" && o.TargetId == high.Id && o.Score > 0);
        Assert.Equal(1.0, host.Inhabitants.UnreachedWeight(who, "climb", high.Id));
        Assert.True(host.Inhabitants.UnreachedWeight(who, "pick_up", high.Id) < 1, "what hangs too high to eat is too high to pick");
    }

    [Theory]
    [InlineData(100, 0.0)] // it hung higher then
    [InlineData(0, 3.0)] // it lay elsewhere
    public void SeeingThatItHangsOrLiesOtherwiseEndsTheMemory(int higherCm, double awayM)
    {
        var (host, who, high) = Island();
        Remember(host, who, high);
        Options(host, who);
        Assert.Single(who.Unreached);

        who.Unreached[0] = who.Unreached[0] with { AboveCm = who.Unreached[0].AboveCm + higherCm, At = new Position(high.Position.X + awayM, high.Position.Z) };
        Options(host, who);
        Assert.Empty(who.Unreached);
    }

    [Fact]
    public void OutOfSightItDoesNotKnowThatTheThingFell()
    {
        var (host, who, high) = Island();
        Remember(host, who, high);
        who.Unreached[0] = who.Unreached[0] with { At = new Position(high.Position.X + 3, high.Position.Z) };
        var far = host.Objects.All.Select(o => o.Position).First(p => Distance(p, high.Position) > 100 && host.Inhabitants.Routes!.Standable(p));
        who.Position = far;
        Options(host, who);
        Assert.Single(who.Unreached);
    }

    [Fact]
    public void UpInTheCrownItReachesHigherAndTheMemoryDoesNotCount()
    {
        var (host, who, high) = Island();
        Remember(host, who, high);
        Assert.True(host.Inhabitants.UnreachedWeight(who, "eat", high.Id) < 1);
        host.Inhabitants.UpCm = (_, _) => 1000;
        Assert.Equal(1.0, host.Inhabitants.UnreachedWeight(who, "eat", high.Id));
        host.Inhabitants.UpCm = null;
        Assert.True(host.Inhabitants.UnreachedWeight(who, "eat", high.Id) < 1, "down again it is as high as before");
    }

    [Fact]
    public void WhereNoWayLeadsItRemembersAndLooksAgainOnlyFromElsewhere()
    {
        var (host, who, _) = Island();
        var map = host.Map!;
        var target = host.Objects.Spawn("apple", map.CentreOf(0, 0)); // the deep sea at the corner
        who.Activity = new Activity("inspect", target.Id, target.Position, null);
        host.World.Step();
        var vain = Assert.Single(who.Unreached);
        Assert.Equal((target.Id, null, true), (vain.TargetId, vain.AboveCm, vain.From is not null));

        var memory = host.Content.Brain.Weights.Repetition!.OutOfReach!;
        Assert.Equal(memory.Weight, host.Inhabitants.UnreachedWeight(who, "eat", target.Id));
        Assert.Equal(memory.Weight, host.Inhabitants.UnreachedWeight(who, "climb", target.Id));
        who.Position = new Position(vain.From!.Value.X + memory.ElsewhereM + 1, vain.From.Value.Z);
        Assert.Equal(1.0, host.Inhabitants.UnreachedWeight(who, "eat", target.Id));
    }

    [Fact]
    public void GettingAtItEndsTheMemory()
    {
        var (host, who, high) = Island();
        Remember(host, who, high);
        host.Inhabitants.UpCm = (_, _) => 1000;
        who.Resting.Clear(); // the try rests for some hours by itself (W1696); here it tries again at once
        var told = new List<WorldEvent>();
        host.Inhabitants.Reported += e =>
        {
            if (e.InhabitantId == who.Id)
            {
                told.Add(e);
            }
        };
        Try(host, who, "eat", high);
        Assert.True(who.Unreached.TrueForAll(u => u.TargetId != high.Id), $"{high.Id} still remembered: {string.Join("; ", who.Unreached)} after {string.Join(" | ", told.Select(e => $"{e.Tick} {e.Kind} {e.Action} {e.TargetId} {e.Detail}"))}");
    }

    [Fact]
    public void ItIsForgottenAfterTheDataHours()
    {
        var (host, who, high) = Island();
        Remember(host, who, high);
        var hours = host.Content.Brain.Weights.Repetition!.OutOfReach!.ForgetHours;
        Assert.True(who.Unreached[0].Until - host.World.Tick > (hours - 1) * host.World.Calendar.Settings.TicksPerHour);
        who.Unreached[0] = who.Unreached[0] with { Until = host.World.Tick };
        Options(host, who);
        Assert.Empty(who.Unreached);
    }

    [Fact]
    public void LookingForFoodItGoesToTheRememberedPlaceOfWhatItCanGetAt()
    {
        // Two apples it remembers and does not see: the near one hung too high.
        var (host, who, high) = Island();
        var spots = host.Objects.All.Where(o => o.TypeId == "apple" && o.Id != high.Id && Distance(o.Position, who.Position) > 80
            && host.Inhabitants.Routes!.Connected(who.Position, o.Position)).OrderBy(o => Distance(o.Position, who.Position)).ToList();
        var (near, far) = (spots.First(), spots.Last());
        Assert.True(Distance(far.Position, who.Position) > Distance(near.Position, who.Position) + 20);
        who.LifeStage = "adult";
        who.Beliefs.Set("apple", "edible", true, 1.0);
        who.Places.Clear();
        foreach (var o in new[] { near, far })
        {
            who.RememberPlace(o.Id, new PlaceMemory(o.TypeId, o.Position, host.World.Tick), 50);
        }

        Assert.Equal(near.Position, Search(host, who));
        who.Unreached.Add(new UnreachedThing(near.Id, host.World.Tick + 10_000, near.Position, 400, null));
        Assert.Equal(far.Position, Search(host, who));
    }

    [Fact]
    public void OfTwoFruitsInSightTheOneItFoundNoWayToIsOfferedLastButStaysOffered()
    {
        // GWTL #57922: what helps against a pressing need, for the decider (A3327).
        var host = SimulationHost.CreateEmpty(ContentDirectory, 5, new SilentPort(), "de");
        var model = host.Content.InhabitantModel;
        var who = new Inhabitant("inh-000001", "female", 25, new Position(0, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0)
        { LifeStage = "adult" };
        host.Inhabitants.Add(who);
        who.Beliefs.Set("apple", "edible", true, 0.9);
        who.Needs["hunger"] = 0.2;
        var near = host.Objects.Spawn("apple", new Position(3, 0));
        var far = host.Objects.Spawn("apple", new Position(9, 0));
        (string, string) Offered(params WorldObject[] things) => Assert.Single(host.Inhabitants.HelpInSight(host.World, who, things, ["hunger"], 0.5, (_, _) => true));
        Assert.Equal(("eat", near.Id), Offered(near, far));

        who.Unreached.Add(new UnreachedThing(near.Id, host.World.Tick + 10_000, near.Position, null, who.Position));
        Assert.Equal(("eat", far.Id), Offered(near, far));
        Assert.Equal(("eat", near.Id), Offered(near)); // nothing else: no ban

        who.Unreached[0] = who.Unreached[0] with { From = new Position(200, 0) };
        Assert.Equal(("eat", near.Id), Offered(near, far)); // from elsewhere it may look for a way again
    }

    [Fact]
    public void SwitchedOffInTheDataNothingIsRemembered()
    {
        var (host, who, high) = Island(SwitchedOff.Value);
        Assert.False(host.Content.Brain.Weights.Repetition!.OutOfReach!.Enabled);
        Try(host, who, "eat", high);
        Assert.Empty(who.Unreached);
    }

    [Fact]
    public void ItIsHashedOnlyWhileThereIsSomethingAndSurvivesSaveAndLoad()
    {
        var host = SimulationHost.CreatePlaceholderWorld(ContentDirectory, 3, new SilentPort(), "de");
        var who = host.Inhabitants.Get("inh-000001");
        var before = host.World.StateHash();
        who.Unreached.Add(new UnreachedThing("obj-000002", 9000, new Position(3, 4), 330, null));
        who.Unreached.Add(new UnreachedThing("obj-000001", 9001, new Position(1, 2), null, who.Position));
        Assert.NotEqual(before, host.World.StateHash());

        var path = Path.Combine(Path.GetTempPath(), "gw-unreached-" + Guid.NewGuid().ToString("N") + ".db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, host.DeciderSettings, new SilentPort(), "de"), SaveGameStore.Load(path));
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        Assert.Equal(who.Unreached, loaded.Inhabitants.Get(who.Id).Unreached);
        who.Unreached.Clear();
        Assert.Equal(before, host.World.StateHash());
    }

    // The start island: a hungry one 5 m from an apple above its reach that it sees; patient, so that one vain try rests nothing yet.
    private static (SimulationHost Host, Inhabitant Who, WorldObject High) Island(string? content = null)
    {
        var host = SimulationHost.CreateGeneratedWorld(content ?? ContentDirectory, 23, new SilentPort(), "de", "start_island");
        host.World.Run(1);
        var reach = host.Content.InhabitantModel.Reach!.HeightCm;
        var routes = host.Inhabitants.Routes!;
        var who = host.Inhabitants.All.First();
        who.Traits["patience"] = 1.0;
        foreach (var high in host.Objects.All.Where(o => o.TypeId == "apple" && host.Map!.AboveCm(o.Id) > reach))
        {
            var spot = new Position(high.Position.X + 5, high.Position.Z);
            if (routes.Standable(spot) && routes.Connected(spot, high.Position))
            {
                who.Position = spot;
                who.Needs["hunger"] = 0.2;
                (who.Activity, who.Planned) = (new Activity("idle", null, who.Position, 10_000), null);
                return (host, who, high);
            }
        }

        throw new InvalidOperationException("no high apple to stand by");
    }

    private static void Remember(SimulationHost host, Inhabitant who, WorldObject high)
    {
        Try(host, who, "eat", high);
        Assert.Single(who.Unreached);
    }

    private static void Try(SimulationHost host, Inhabitant who, string action, WorldObject target)
    {
        var (at, unmet) = (who.Position, who.Needs["hunger"]);
        (who.Activity, who.Planned) = (new Activity(action, target.Id, target.Position, null), null);
        for (var i = 0; i < 200 && who.Activity is { } a && a.TargetId == target.Id; i++)
        {
            host.World.Step();
        }

        Assert.False(who.Activity is { } still && still.TargetId == target.Id, "the try did not end");
        (who.Position, who.Needs["hunger"]) = (at, unmet);
        (who.Activity, who.Planned) = (new Activity("idle", null, who.Position, 10_000), null);
    }

    // What the routine weighs for one as soon as it chooses, before what rests is left out.
    private static List<Candidate> Options(SimulationHost host, Inhabitant who)
    {
        List<Candidate>? seen = null;
        host.Inhabitants.ChoiceSeen = (one, all, _) =>
        {
            if (ReferenceEquals(one, who))
            {
                seen ??= [.. all];
            }
        };
        var at = who.Position;
        who.Needs["hunger"] = 0.2;
        for (var tick = 0; tick < 5 && seen is null; tick++)
        {
            (who.Activity, who.Planned) = (null, null);
            host.World.Step();
        }

        host.Inhabitants.ChoiceSeen = null;
        Assert.NotNull(seen);
        (who.Position, who.Activity, who.Planned) = (at, new Activity("idle", null, at, 10_000), null);
        return seen;
    }

    private static Position? Search(SimulationHost host, Inhabitant who) =>
        Options(host, who).Where(o => o.SearchFor is not null && o.Destination is not null).OrderByDescending(o => o.Score).Select(o => o.Destination).FirstOrDefault();

    private static double Distance(Position a, Position b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));

    private static string CopyWithoutMemory()
    {
        var copy = Path.Combine(Path.GetTempPath(), "gw-unreached-content-" + Guid.NewGuid().ToString("N"));
        foreach (var file in Directory.GetFiles(ContentDirectory, "*.json", SearchOption.AllDirectories))
        {
            var target = Path.Combine(copy, Path.GetRelativePath(ContentDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        var utility = Path.Combine(copy, "behaviour", "utility.json");
        var text = File.ReadAllText(utility);
        const string On = "\"out_of_reach\": { \"enabled\": true";
        Assert.Contains(On, text, StringComparison.Ordinal);
        File.WriteAllText(utility, text.Replace(On, "\"out_of_reach\": { \"enabled\": false", StringComparison.Ordinal));
        return copy;
    }

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
