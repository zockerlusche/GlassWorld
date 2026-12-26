using System.Globalization;
using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Family;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3219 step 2 (D4885): small children in the daily routine. A child that shows a need or lies alone may be taken up - behind
/// caring for it -, one carried for hours or settled with somebody near may be set down, not at once taken up again; on their own
/// feet the small ones are slow and go only a short way to sleep. Offers with weights of the data, nothing is prescribed (B2460).
/// </summary>
public sealed class CarryDailyTests
{
    private const string TakeUp = "take_up";
    private const string SetDown = "set_down";
    private const string Care = "care";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Theory]
    [InlineData(4.0, false, false)] // somebody else beside it
    [InlineData(25.0, false, true)] // the other one is far from it
    [InlineData(25.0, true, true)] // a sleeper does not wake from it
    public void AChildThatLiesAloneMayBeTakenUpAsFarAsOneSees(double otherM, bool asleep, bool offered)
    {
        var (host, one, child, other) = World();
        other.Position = new Position(child.Position.X + otherM, child.Position.Z);
        if (asleep)
        {
            child.Activity = new Activity(host.Content.InhabitantModel.Togetherness!.SleepAction, null, child.Position, 600);
            Assert.True(host.Inhabitants.IsAsleep(child));
        }

        Assert.Equal(offered, Options(host, one).Any(o => o.Action == TakeUp && o.TargetId == child.Id));
    }

    [Theory]
    [InlineData("toddler")]
    [InlineData("child")] // a sibling that is a child itself (GWTL #57679)
    public void WhoIsSmallItselfIsNoCompanyForOneThatLiesAlone(string stage)
    {
        var (host, one, child, other) = World();
        other.LifeStage = stage;
        other.Position = new Position(child.Position.X + 4, child.Position.Z);
        Assert.Contains(Options(host, one), o => o.Action == TakeUp && o.TargetId == child.Id);
    }

    [Fact]
    public void AStrangersChildIsNotTakenUpByTheRoutine()
    {
        var (host, one, child, other) = World(acquainted: false);
        other.Position = new Position(child.Position.X + 25, child.Position.Z);
        child.Needs["company"] = 0.1;
        Assert.DoesNotContain(Options(host, one), o => o.Action == TakeUp);
    }

    [Theory]
    [InlineData("company")]
    [InlineData("warmth")]
    public void AChildThatShowsANeedIsCaredForFirstAndMayBeTakenUp(string need)
    {
        var (host, one, child, _) = World(); // the other one stands beside: it does not lie alone
        Assert.DoesNotContain(Options(host, one), o => o.Action == TakeUp);

        child.Needs[need] = 0.1;
        var options = Options(host, one);
        var care = options.Where(o => o.Action == Care && o.TargetId == child.Id).Max(o => o.Score);
        var take = options.Where(o => o.Action == TakeUp && o.TargetId == child.Id).Max(o => o.Score);
        Assert.True(take > 0 && take < care, $"take up {take}, care {care}");
    }

    [Fact]
    public void ASleepingChildThatShowsANeedMayBeTakenUpWithoutWakingIt()
    {
        var (host, one, child, _) = World(); // the other one stands beside: it does not lie alone
        child.Activity = new Activity(host.Content.InhabitantModel.Togetherness!.SleepAction, null, child.Position, 600);
        child.Needs["warmth"] = 0.3;
        Assert.Contains(Options(host, one), o => o.Action == TakeUp && o.TargetId == child.Id);
    }

    [Fact]
    public void WhatIsCarriedForHoursIsSetDownWhateverElse()
    {
        var (host, one, child, other) = World();
        other.Position = new Position(child.Position.X + 25, child.Position.Z);
        child.Needs["company"] = 0.1; // it shows a need, nobody is near: only the time counts
        var before = SetDownScore(host, one, child, 0);
        var half = SetDownScore(host, one, child, 2);
        var full = SetDownScore(host, one, child, 4);
        Assert.Equal(0, before);
        Assert.True(half > 0 && half < 0.2, half.ToString(CultureInfo.InvariantCulture));
        Assert.True(full > 0.8, full.ToString(CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(3.0, "adult", null, false, true)] // quiet, somebody familiar near
    [InlineData(25.0, "adult", null, false, false)] // quiet, but it would lie alone again
    [InlineData(25.0, "adult", null, true, true)] // quiet, under a shelter
    [InlineData(3.0, "adult", "warmth", false, false)] // it shows a need
    [InlineData(3.0, "toddler", null, false, false)] // another small one looks after nobody
    [InlineData(3.0, "child", null, false, false)] // nor does a sibling that is a child itself (GWTL #57679)
    [InlineData(3.0, "youth", null, false, true)]
    public void ASettledChildIsSetDownWhereItIsNotLeftAlone(double otherM, string stage, string? need, bool sheltered, bool offered)
    {
        var (host, one, child, other) = World();
        (other.Position, other.LifeStage) = (new Position(child.Position.X + otherM, child.Position.Z), stage);
        if (need is not null)
        {
            child.Needs[need] = 0.1;
        }

        host.Inhabitants.ShelteredAt = _ => sheltered;
        Assert.Equal(offered, SetDownScore(host, one, child, 0) > 0);
    }

    [Fact]
    public void WhoCarriesAChildItselfIsNobodyToLeaveAnotherWith()
    {
        var (host, one, child, other) = World();
        var second = host.Inhabitants.All.First(i => i != one && i != child && i != other);
        (second.LifeStage, second.BornTick, second.Position) = ("baby", host.World.Tick, other.Position);
        host.Carry!.Restore([new CarriedChild(one.Id, child.Id, host.World.Tick), new CarriedChild(other.Id, second.Id, host.World.Tick)]);
        Assert.DoesNotContain(Options(host, one), o => o.Action == SetDown);
    }

    [Fact]
    public void AfterSettingDownTheChildRestsFromBeingTakenUpButNotFromCare()
    {
        var (host, one, child, other) = World();
        other.Position = new Position(child.Position.X + 25, child.Position.Z);
        child.Needs["company"] = 0.5; // restless already when it is set down
        SetsDown(host, one, child);

        var options = Options(host, one);
        Assert.DoesNotContain(options, o => o.Action == TakeUp && o.TargetId == child.Id); // an old sign ends no rest
        Assert.Contains(options, o => o.Action == Care && o.TargetId == child.Id);

        child.Needs["warmth"] = 0.1; // a new sign does
        Options(host, one);
        Assert.Contains(Options(host, one), o => o.Action == TakeUp && o.TargetId == child.Id);
    }

    [Fact]
    public void TheRestAfterSettingDownEnds()
    {
        var (host, one, child, other) = World();
        other.Position = new Position(child.Position.X + 25, child.Position.Z);
        SetsDown(host, one, child);
        var rest = Assert.Single(one.Resting, r => r.Action == TakeUp && r.TargetId == child.Id);
        Assert.Equal((long)host.Content.Carry!.RestAfterSetDownMinutes!.Value, (rest.Until - host.World.Tick + 1) * 60 / host.World.Calendar.Settings.TicksPerHour);
        one.Resting[one.Resting.IndexOf(rest)] = rest with { Until = host.World.Tick };
        Assert.Contains(Options(host, one), o => o.Action == TakeUp && o.TargetId == child.Id);
    }

    [Theory]
    [InlineData("baby", 0.2)]
    [InlineData("toddler", 0.5)]
    [InlineData("child", 1.0)]
    public void TheSmallOnesAreSlowOnTheirOwnFeet(string stage, double pace)
    {
        var usual = Walked("adult");
        Assert.True(usual > 0);
        Assert.Equal(pace, Walked(stage) / usual, 2);
    }

    [Theory]
    [InlineData("baby", 2.0, true)]
    [InlineData("baby", 6.0, false)]
    [InlineData("toddler", 12.0, true)]
    [InlineData("toddler", 20.0, false)]
    [InlineData("adult", 20.0, true)]
    public void APlaceToSleepIsOnlyAsFarAsTheSmallOnesWalk(string stage, double metres, bool reached)
    {
        var (host, _, child, _) = World();
        child.LifeStage = stage;
        host.Inhabitants.DryGroundNear = null;
        var bed = new Position(child.Position.X + metres, child.Position.Z);
        Assert.Equal(reached, host.Inhabitants.SleepSpot(host.World, child, bed, 0.1, null, leaveAhead: false) is not null);
    }

    [Fact]
    public void TheWayCountsNotTheAirLineButToDryGroundItIsFree()
    {
        // On the island: a place near by the air line whose way round (a rock, a cliff, water) is longer than a toddler walks.
        var host = SimulationHost.CreateGeneratedWorld(CarryTests.Carrying.Value, 7, new MockDecisionPort(), "de", "start_island", inhabitants: 2);
        host.World.Run(1);
        var child = host.Inhabitants.All.Last();
        var routes = host.Inhabitants.Routes!;
        var farthest = host.Content.Carry!.OwnWalk!["toddler"].FarthestM;
        host.Inhabitants.DryGroundNear = null;
        Position? bed = null;
        foreach (var from in host.Objects.All.Select(o => o.Position).Where(routes.Standable))
        {
            foreach (var (x, z) in new[] { (10.0, 0.0), (0.0, 10.0), (-10.0, 0.0), (0.0, -10.0) })
            {
                var to = new Position(from.X + x, from.Z + z);
                if (routes.Standable(to) && routes.Connected(from, to) && WayOf(routes, from, to) > farthest + 1)
                {
                    (child.Position, bed) = (from, to);
                    break;
                }
            }

            if (bed is not null)
            {
                break;
            }
        }

        Assert.NotNull(bed);
        child.LifeStage = "adult";
        Assert.NotNull(host.Inhabitants.SleepSpot(host.World, child, bed.Value, 0.1, null, leaveAhead: false));
        child.LifeStage = "toddler";
        Assert.Null(host.Inhabitants.SleepSpot(host.World, child, bed.Value, 0.1, null, leaveAhead: false));
        host.Inhabitants.DryGroundNear = (_, _) => bed;
        Assert.Equal(bed, host.Inhabitants.SleepSpot(host.World, child, child.Position, 0.1, null, leaveAhead: false));
    }

    private static double WayOf(Map.IRouteFinder routes, Position from, Position to)
    {
        if (routes.Find(from, to) is not { Status: Map.PathStatus.Found } route)
        {
            return 0;
        }

        var (length, at) = (0.0, from);
        foreach (var point in route.Waypoints)
        {
            length += Math.Sqrt(((point.X - at.X) * (point.X - at.X)) + ((point.Z - at.Z) * (point.Z - at.Z)));
            at = point;
        }

        return length;
    }

    [Fact]
    public void ToDryGroundASmallOneMayGoFarther()
    {
        var (host, _, child, _) = World();
        var dry = new Position(child.Position.X + 8, child.Position.Z);
        host.Inhabitants.DryGroundNear = (_, _) => dry;
        Assert.Equal(dry, host.Inhabitants.SleepSpot(host.World, child, child.Position, 0.5, null, leaveAhead: false));
    }

    [Fact]
    public void SwitchedOffTheRoutineOffersNothingOfItAndTheSmallOnesWalkAsBefore()
    {
        var (host, one, child, other) = World(ContentDirectory);
        other.Position = new Position(child.Position.X + 25, child.Position.Z);
        child.Needs["company"] = 0.1;
        Assert.DoesNotContain(Options(host, one), o => o.Action is TakeUp or SetDown);
        Assert.Null(host.Inhabitants.OwnWalkOf);
        Assert.NotNull(host.Inhabitants.SleepSpot(host.World, child, new Position(child.Position.X + 20, child.Position.Z), 0.1, null, leaveAhead: false));
    }

    [Theory]
    [InlineData("\"in_own_arms\": true, \"carried_full_hours\": 4", "\"in_own_arms\": true")]
    [InlineData("\"in_own_arms\": true, \"carried_full_hours\": 4", "\"in_own_arms\": true, \"carried_full_hours\": 4, \"settled_within_m\": 5")]
    [InlineData("\"in_own_arms\": true, \"carried_full_hours\": 4", "\"carried_full_hours\": 4")]
    [InlineData("\"alone_within_m\": 10", "\"alone_within_m\": 10, \"need_of_target\": \"company\"")]
    [InlineData("\"carried_full_hours\": 4", "\"carried_full_hours\": 4, \"minded_by_stages\": [\"adult\"]")]
    [InlineData("\"settled_within_m\": 5, \"minded_by_stages\": [\"youth\", \"adult\", \"elder\"]", "\"settled_within_m\": 5")]
    [InlineData("\"alone_within_m\": 10", "\"alone_within_m\": 10, \"in_own_arms\": true, \"settled_within_m\": 5")]
    public void AMixedShapeIsRefusedAtLoading(string from, string to)
    {
        var copy = Copy();
        try
        {
            var file = Path.Combine(copy, "behaviour", "utility.json");
            var text = File.ReadAllText(file);
            Assert.Contains(from, text, StringComparison.Ordinal);
            File.WriteAllText(file, text.Replace(from, to, StringComparison.Ordinal));
            Assert.Contains("in_own_arms", Assert.Throws<InvalidDataException>(() => ContentSet.Load(copy)).Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(copy, true);
        }
    }

    private static (SimulationHost Host, Inhabitant One, Inhabitant Child, Inhabitant Other) World(string? content = null, bool acquainted = true)
    {
        var host = SimulationHost.CreatePlaceholderWorld(content ?? CarryTests.Carrying.Value, 7, new MockDecisionPort(), "de");
        var all = host.Inhabitants.All.ToList();
        var (one, child, other) = (all[0], all[1], all[2]);
        var at = one.Position;
        (child.Position, child.BornTick, child.LifeStage) = (new Position(at.X + 0.9, at.Z), host.World.Tick, "baby");
        other.Position = new Position(at.X + 1.8, at.Z);
        if (acquainted)
        {
            TestData.Acquaint(one, child);
            TestData.Acquaint(one, other);
        }

        foreach (var who in all)
        {
            foreach (var need in who.Needs.Keys.ToList())
            {
                who.Needs[need] = 1.0;
            }

            (who.Activity, who.Planned, who.Held) = (new Activity("idle", null, who.Position, 10_000), null, null);
        }

        (one.LifeStage, other.LifeStage) = ("adult", "adult");
        return (host, one, child, other);
    }

    // What the routine may choose for one inhabitant as soon as it chooses (an answer of the decider may come first): the options as
    // weighed without what the core refuses or what rests. Everybody else goes on with what it does.
    private static List<Candidate> Options(SimulationHost host, Inhabitant who)
    {
        List<Candidate>? seen = null;
        host.Inhabitants.ChoiceSeen = (inhabitant, all, _) =>
        {
            if (ReferenceEquals(inhabitant, who))
            {
                seen ??= [.. all.Where(o => host.Inhabitants.CarryRefusal?.Invoke(who, o.Action, o.TargetId) is null
                    && !who.Rests(o.Action, o.TargetId, who.Position, host.World.Tick, 3))];
            }
        };
        for (var tick = 0; tick < 5 && seen is null; tick++)
        {
            (who.Activity, who.Planned) = (null, null);
            host.World.Step();
        }

        host.Inhabitants.ChoiceSeen = null;
        Assert.NotNull(seen);
        (who.Activity, who.Planned) = (new Activity("idle", null, who.Position, 10_000), null);
        return seen;
    }

    private static double SetDownScore(SimulationHost host, Inhabitant one, Inhabitant child, int hours)
    {
        host.Carry!.Restore([new CarriedChild(one.Id, child.Id, host.World.Tick - (hours * host.World.Calendar.Settings.TicksPerHour))]);
        return Options(host, one).Where(o => o.Action == SetDown && o.TargetId == child.Id).Select(o => o.Score).DefaultIfEmpty(0).Max();
    }

    private static void SetsDown(SimulationHost host, Inhabitant one, Inhabitant child)
    {
        host.Carry!.Restore([new CarriedChild(one.Id, child.Id, host.World.Tick)]);
        one.Activity = new Activity(SetDown, child.Id, one.Position, null);
        for (var tick = 0; tick < 5 && host.Carry.CarrierOf(child.Id) is not null; tick++)
        {
            host.World.Step();
        }

        Assert.Null(host.Carry.CarrierOf(child.Id));
        one.Activity = new Activity("idle", null, one.Position, 10_000);
    }

    // How far one of a life stage gets in the first tick of a stroll.
    private static double Walked(string stage)
    {
        var (host, _, child, other) = World();
        host.Inhabitants.PhaseAllows = (_, _) => true;
        child.LifeStage = stage;
        child.Position = new Position(child.Position.X + 12, child.Position.Z); // nobody near keeps a distance from it
        other.Position = new Position(child.Position.X + 25, child.Position.Z);
        var from = child.Position;
        child.Activity = new Activity("wander", null, new Position(from.X, from.Z + 2000), null);
        host.World.Step();
        return Math.Sqrt(((child.Position.X - from.X) * (child.Position.X - from.X)) + ((child.Position.Z - from.Z) * (child.Position.Z - from.Z)));
    }

    private static string Copy()
    {
        var copy = Path.Combine(Path.GetTempPath(), "gw-carry-daily-" + Guid.NewGuid().ToString("N"));
        foreach (var file in Directory.GetFiles(ContentDirectory, "*.json", SearchOption.AllDirectories))
        {
            var target = Path.Combine(copy, Path.GetRelativePath(ContentDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        return copy;
    }
}
