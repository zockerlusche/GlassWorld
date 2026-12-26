using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Map;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1393 PR2b (B9 R23, ADR-0010, GWTL #52317/#52318): crossing the water on a thing that floats and carries - no blueprint, the core
/// checks craft, life stage, weather, strength and shore; out along the coast's normal to the island in the cone, or into nothing;
/// no land and a turning sky end calmly back at the shore set out from, and a fruitless direction is remembered for a while.
/// </summary>
public sealed class CrossingTests : IDisposable
{
    private const string Craft = "test_raft";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-crossing-" + Guid.NewGuid().ToString("N"));
    private readonly ITestOutputHelper _output;

    public CrossingTests(ITestOutputHelper output)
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
    public void OneCrossesToTheNeighbourIslandAndBackToTheStartIsland()
    {
        var host = World(7);
        var crossing = host.Crossing!;
        var events = Record(host);
        var (who, raft) = AtShore(host, Shores(host, -1).First(s => crossing.Heading(s) >= 0));
        var island = crossing.Heading(raft.Position)!.Value;

        Run(host, until: () => events.Exists(e => e.Kind == CrossingSystem.Landed));
        Assert.Contains(events, e => e.Kind == CrossingSystem.SetOut && e.InhabitantId == who.Id && e.TargetId == raft.Id);
        Assert.Contains(events, e => e.Kind == SimulationHost.LandRevealed);
        var landed = Assert.Single(events, e => e.Kind == CrossingSystem.Landed);
        Assert.Equal(island.ToString(System.Globalization.CultureInfo.InvariantCulture), landed.Detail);
        Assert.True(host.Map!.Reached(island));
        Assert.Equal(island, host.Map.GridAt(who.Position)!.Value.Region);
        Assert.Equal(who.Position, host.Objects.All.Single(o => o.Id == raft.Id).Position);
        Assert.False(crossing.Aboard(who.Id));
        Assert.Null(who.Activity);
        Assert.DoesNotContain(events, e => e.Kind is CrossingSystem.NoLandFound or CrossingSystem.TurnedBack);

        // From the region's shore towards the start island, the same way back.
        events.Clear();
        var home = Shores(host, island).First(s => crossing.Heading(s) == -1);
        Start(host, who, raft, home);
        Run(host, until: () => events.Exists(e => e.Kind == CrossingSystem.Landed));
        Assert.Equal(CrossingSystem.StartIsland, Assert.Single(events, e => e.Kind == CrossingSystem.Landed).Detail);
        Assert.Equal(-1, host.Map.GridAt(who.Position)!.Value.Region);
    }

    [Fact]
    public void NoNewLandForSoFewIsNoLandFoundTheWayHomeAndAMemory()
    {
        // Four people do not reach so much new land (review GWTL #52275): honest and calm, back where it set out (GWTL #52318 b).
        var host = World(7, inhabitants: 4);
        var crossing = host.Crossing!;
        var events = Record(host);
        var shore = Shores(host, -1).First(s => crossing.Heading(s) >= 0);
        var (who, raft) = AtShore(host, shore);
        var home = who.Position;

        Run(host, until: () => events.Exists(e => e.Kind == CrossingSystem.CameBack));
        Assert.Single(events, e => e.Kind == CrossingSystem.NoLandFound && e.InhabitantId == who.Id);
        Assert.DoesNotContain(events, e => e.Kind is CrossingSystem.Landed or SimulationHost.LandRevealed);
        Assert.Empty(host.Map!.Regions);
        Assert.Equal(home, who.Position);
        Assert.Equal(home, host.Objects.All.Single(o => o.Id == raft.Id).Position);

        // It remembers that direction - the routine weighs a voyage from there behind (repetition.fruitless.weight).
        var key = crossing.FruitlessKey(who, host.Content.Crossing!.Action, raft.Id);
        Assert.NotNull(key);
        Assert.Contains(who.Fruitless, f => f.Action == host.Content.Crossing.Action && f.TargetId == key && f.Until > host.World.Tick);
    }

    [Fact]
    public void AVoyageIntoNothingComesBackAndAStormOnTheWayTurnsOneBack()
    {
        var host = World(7);
        var crossing = host.Crossing!;
        var events = Record(host);
        var (who, raft) = AtShore(host, Shores(host, -1).First(s => crossing.Heading(s) is null));
        var home = who.Position;
        Run(host, until: () => events.Exists(e => e.Kind == CrossingSystem.CameBack));
        Assert.Single(events, e => e.Kind == CrossingSystem.NoLandFound);
        Assert.Equal(home, who.Position);

        // A storm on the way out: back calmly (R15), never harmed.
        events.Clear();
        Start(host, who, raft, home);
        Run(host, until: () => crossing.Voyages.Any(v => v.Leg == VoyageLeg.Empty && host.World.Tick > v.FromTick + 1));
        host.WeatherSystem!.Force("storm", host.World.Tick);
        Run(host, until: () => events.Exists(e => e.Kind == CrossingSystem.CameBack), keepCalm: false);
        Assert.Equal(CrossingSystem.WeatherRefused, Assert.Single(events, e => e.Kind == CrossingSystem.TurnedBack).Detail);
        Assert.Equal(home, who.Position);
        Assert.DoesNotContain(events, e => e.Kind == CrossingSystem.NoLandFound);
    }

    [Fact]
    public void TheCoreRefusesACrossingAwayFromTheShoreWithoutACraftInAStormTooWeakOrAsAChild()
    {
        var host = World(7);
        var crossing = host.Crossing!;
        var data = host.Content.Crossing!;
        var events = Record(host);
        var shore = Shores(host, -1).First(s => crossing.Heading(s) >= 0);
        var (who, raft) = AtShore(host, shore);
        who.Activity = null;
        Assert.Null(crossing.Refusal(who, data.Action, raft, shore));
        Assert.Null(crossing.Refusal(who, "eat", null, shore));

        var stone = host.Objects.All.First(o => !crossing.IsCraft(o.TypeId));
        Assert.Equal(CrossingSystem.NotACraft, crossing.Refusal(who, data.Action, stone, shore));
        Assert.Equal(CrossingSystem.NotACraft, crossing.Refusal(who, data.Action, null, shore));

        var inland = host.Map!.CentreOf(host.Map.Map.WidthCells / 2, host.Map.Map.DepthCells / 2);
        var dryInland = Cells(host.Map, -1).Select(c => host.Map.CentreOf(c.X, c.Z)).OrderBy(p => Math.Abs(p.X - inland.X) + Math.Abs(p.Z - inland.Z)).First();
        Assert.Equal(CrossingSystem.NotAtShore, crossing.Refusal(who, data.Action, raft, dryInland));

        host.WeatherSystem!.Force("storm", host.World.Tick);
        Assert.Equal(CrossingSystem.WeatherRefused, crossing.Refusal(who, data.Action, raft, shore));
        host.WeatherSystem.Force("clear", host.World.Tick);

        who.Needs[data.Needs.First()] = data.SetOutAbove / 2;
        Assert.Equal(CrossingSystem.NeedsRefused, crossing.Refusal(who, data.Action, raft, shore));
        Strong(who, data);

        who.LifeStage = "child";
        Assert.Equal(CrossingSystem.LifeStageRefused, crossing.Refusal(who, data.Action, raft, shore));
        who.LifeStage = null;

        // At the doing: one who set off for the raft but stands inland does not set out - the action is cancelled, nobody is aboard.
        raft = host.Objects.Spawn(Craft, dryInland);
        Start(host, who, raft, dryInland);
        host.World.Run(3);
        Assert.Contains(events, e => e.Kind == InhabitantsSystem.ActionCancelled && e.Detail == CrossingSystem.NotAtShore);
        Assert.Empty(crossing.Voyages);
    }

    [Fact]
    public void OneOnTheWaterIsSavedAndBothGoOnAlike()
    {
        var host = World(7);
        var crossing = host.Crossing!;
        var (who, _) = AtShore(host, Shores(host, -1).First(s => crossing.Heading(s) >= 0));
        Run(host, until: () => crossing.Voyages.Any(v => v.Leg == VoyageLeg.Out && host.World.Tick > v.FromTick + 1));
        Assert.True(crossing.HasState);

        var path = Path.Combine(_directory, "crossing.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = ContractSerializer.Deserialize<Contracts.DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
        loaded.ResendPendingAfterLoad(); // every loader does (GWTL #50680): a question out at the save goes out again (A1503: one is now)
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        Assert.True(loaded.Crossing!.Aboard(who.Id));

        // Both go on alike - to the same shore (the same calm sky for both), however long the way at the data's pace (A3150).
        var data = host.Content.Crossing!;
        var longest = (int)Math.Ceiling((data.MaxHours + 1) * host.World.Calendar.Settings.TicksPerHour);
        for (var i = 0; i < longest && crossing.Aboard(who.Id); i++)
        {
            foreach (var h in new[] { host, loaded })
            {
                if (!data.Weather.Contains(h.WeatherSystem!.Current))
                {
                    h.WeatherSystem.Force(data.Weather.First(), h.World.Tick);
                }

                h.World.Step();
            }

            var differ = Simulation.World.DifferentParts(host.World.StateHashes(), loaded.World.StateHashes());
            Assert.True(differ.Count == 0, $"tick {host.World.Tick}: {string.Join(", ", differ)} (aboard {crossing.Aboard(who.Id)}, legs {string.Join("/", crossing.Voyages.Select(v => v.Leg))} vs {string.Join("/", loaded.Crossing.Voyages.Select(v => v.Leg))})");
        }

        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        Assert.False(crossing.Aboard(who.Id));
    }

    [Fact]
    public void WhoChoseTheSameCraftComesAlongAndTheyCrossTogether()
    {
        // A1393 PR2c (GWTL #52367): coming along is one's own choice of the crossing on the same craft, while it waits at the shore.
        var host = World(7);
        var crossing = host.Crossing!;
        var events = Record(host);
        var shore = Shores(host, -1).First(s => crossing.Heading(s) >= 0);
        var (driver, raft) = AtShore(host, shore);
        var other = host.Inhabitants.All.Skip(1).First();
        Join(host, other, raft, shore, finishesIn: 3);

        Run(host, until: () => events.Count(e => e.Kind == CrossingSystem.Landed) == 2);
        Assert.Contains(events, e => e.Kind == CrossingSystem.SetOut && e.InhabitantId == other.Id && e.Detail == driver.Id);
        Assert.Contains(events, e => e.Kind == CrossingSystem.SetOut && e.InhabitantId == driver.Id && e.Detail is null);
        Assert.Equal(driver.Position, other.Position);
        Assert.Empty(crossing.Voyages);
    }

    [Fact]
    public void AChildCrossesOnlyWithFamilyASmallChildIsTakenAlongAndAFullCraftTakesNoMore()
    {
        var host = World(7);
        var crossing = host.Crossing!;
        var events = Record(host);
        var data = host.Content.Crossing!;
        var shore = Shores(host, -1).First(s => crossing.Heading(s) >= 0);
        var people = host.Inhabitants.All.ToList();
        var (parent, child, toddler, stranger) = (people[0], people[1], people[2], people[3]);
        child.LifeStage = "child";
        toddler.LifeStage = "toddler";
        crossing.FamilyOf = Family(parent, child, toddler);
        var raft = host.Objects.Spawn(Craft, shore);
        Strong(child, data);
        Assert.Equal(CrossingSystem.LifeStageRefused, crossing.Refusal(child, data.Action, raft, shore));

        // The parent sets out with the toddler beside it: the toddler is taken along (a seat), the child may now come along.
        toddler.Position = new Position(shore.X + 1, shore.Z);
        Start(host, parent, raft, shore);
        host.World.Run(2);
        var boarding = Assert.Single(crossing.Voyages);
        Assert.Equal(VoyageLeg.Boarding, boarding.Leg);
        Assert.Contains(toddler.Id, boarding.Passengers!);
        Assert.True(crossing.Aboard(toddler.Id));
        // A3157 (B9 R28): the view says who carries the small child - its parent; the child of stage child walks on its own.
        Assert.Equal(parent.Id, host.Snapshot().Inhabitants.Single(i => i.Id == toddler.Id).CarriedBy);
        Assert.Null(crossing.CarrierOf(child));
        Assert.Null(crossing.Refusal(child, data.Action, raft, shore));
        Join(host, child, raft, shore, finishesIn: 1);
        host.World.Run(2);
        Assert.Contains(child.Id, Assert.Single(crossing.Voyages).Passengers!);

        // Three seats: no room for one more.
        Strong(stranger, data);
        Assert.Equal(CrossingSystem.NoRoom, crossing.Refusal(stranger, data.Action, raft, shore));

        Assert.Equal(parent.Id, crossing.CarrierOf(toddler));
        Run(host, until: () => events.Count(e => e.Kind == CrossingSystem.Landed) == 3);
        Assert.All(new[] { parent, child, toddler }, who => Assert.Equal(parent.Position, who.Position));
        Assert.Null(host.Snapshot().Inhabitants.Single(i => i.Id == toddler.Id).CarriedBy); // landed: set down
    }

    [Fact]
    public void AChildInTheArmsCrossesWithWhoCarriesItAndStaysInTheArms()
    {
        // A3219 (D4866): whoever carries it - here somebody who is not its parent; one answer to who carries it, all the way.
        var (host, carrier, toddler, raft, shore) = CarriedAtShore();
        var crossing = host.Crossing!;
        var events = Record(host);
        Start(host, carrier, raft, shore);
        host.World.Run(2);
        Assert.Equal([carrier.Id, toddler.Id], crossing.Voyages.SelectMany(v => (v.Passengers ?? []).Prepend(v.InhabitantId)).Order(StringComparer.Ordinal));
        Assert.Equal(carrier.Id, host.Snapshot().Inhabitants.Single(i => i.Id == toddler.Id).CarriedBy);

        Run(host, until: () => events.Count(e => e.Kind == CrossingSystem.Landed) == 2);
        Assert.Equal(carrier.Id, host.Carry!.CarrierOf(toddler.Id));
        Assert.Equal(carrier.Position, toddler.Position);
        Assert.Equal(carrier.Id, host.Snapshot().Inhabitants.Single(i => i.Id == toddler.Id).CarriedBy);
    }

    [Fact]
    public void AParentLeavesItsChildInTheArmsOfAnother()
    {
        // The child is minded there: the parent may go and does not take it out of the other's arms.
        var (host, carrier, toddler, raft, shore) = CarriedAtShore();
        var crossing = host.Crossing!;
        var parent = host.Inhabitants.All.First(i => i.Id != carrier.Id && i.Id != toddler.Id);
        crossing.FamilyOf = Family(parent, null, toddler);
        Start(host, parent, raft, shore);
        Assert.Null(crossing.Refusal(parent, host.Content.Crossing!.Action, raft, shore));
        host.World.Run(2);
        Assert.True(crossing.Aboard(parent.Id));
        Assert.False(crossing.Aboard(toddler.Id));
        Assert.Equal(carrier.Id, host.Carry!.CarrierOf(toddler.Id));
        Assert.Equal(carrier.Position, toddler.Position);
    }

    [Fact]
    public void AParentDoesNotSetOutLeavingASmallChildAloneOrWithoutRoom()
    {
        // GWTL #52367: never a small child left alone at the shore because a parent goes away.
        var host = World(7);
        var crossing = host.Crossing!;
        var data = host.Content.Crossing!;
        var shore = Shores(host, -1).First(s => crossing.Heading(s) >= 0);
        var people = host.Inhabitants.All.ToList();
        var (parent, toddler) = (people[0], people[1]);
        toddler.LifeStage = "toddler";
        crossing.FamilyOf = Family(parent, null, toddler);
        var raft = host.Objects.Spawn(Craft, shore);
        parent.Position = shore;
        Strong(parent, data);
        host.WeatherSystem!.Force(data.Weather.First(), host.World.Tick);

        // Far from everyone: unattended.
        var far = new Position(shore.X + (data.MinderReachM * 4), shore.Z + (data.MinderReachM * 4));
        toddler.Position = far;
        foreach (var other in people.Skip(2))
        {
            other.Position = shore;
        }

        Assert.Equal(CrossingSystem.ChildUnattended, crossing.Refusal(parent, data.Action, raft, shore));

        // Someone who may set out is near the toddler: it is looked after, the parent may go.
        people[2].Position = new Position(far.X + 1, far.Z);
        Assert.Null(crossing.Refusal(parent, data.Action, raft, shore));

        // The toddler beside the parent, but one seat left for the two of them: no room.
        toddler.Position = shore;
        foreach (var other in people.Skip(2).Take(data.Seats - 1))
        {
            Strong(other, data);
            other.Position = shore;
        }

        Start(host, people[2], raft, shore);
        host.World.Run(2);
        foreach (var other in people.Skip(3).Take(data.Seats - 2))
        {
            Join(host, other, raft, shore, finishesIn: 1);
        }

        host.World.Run(2);
        Assert.Equal(data.Seats - 1, Assert.Single(crossing.Voyages).Passengers!.Count + 1);
        Assert.Equal(CrossingSystem.NoRoom, crossing.Refusal(parent, data.Action, raft, shore));
    }

    [Fact]
    public void TheRoutineMayCrossWhenCuriousAndBraveAndHasHadItsFunAfter()
    {
        // GWTL #52394: the routine alone must be able to cross (else new land hangs on the AI alone - a lock by weights, not a
        // frame): beside a known raft, curious and brave, crossing can outweigh doing nothing; once it has had its fun it does not.
        var host = World(7);
        var crossing = host.Crossing!;
        var shore = Shores(host, -1).First(s => crossing.Heading(s) >= 0);
        var (who, raft) = AtShore(host, shore);
        who.Traits["curiosity"] = 0.9;
        who.Traits["courage"] = 0.9;
        foreach (var property in host.Content.Crossing!.CraftProperties)
        {
            who.Beliefs.Set(Craft, property, true, 1.0);
        }

        double Of(string action) => host.Content.Brain.Score(who, [raft]).Where(o => o.Action == action).Select(o => o.Score).DefaultIfEmpty(0).Max();
        who.Needs["fun"] = 0.5;
        Assert.True(Of(host.Content.Crossing!.Action) > Of("idle"), $"sail {Of(host.Content.Crossing!.Action):F3} idle {Of("idle"):F3}");
        who.Needs["fun"] = 1.0;
        Assert.True(Of(host.Content.Crossing!.Action) < Of("idle"), $"sail {Of(host.Content.Crossing!.Action):F3} idle {Of("idle"):F3}");
    }

    [Fact]
    public void HowOftenTheRoutineCrossesInTenDays()
    {
        // GWTL #52367/#52394: a measurement for the TL, not a target, and slow (minutes): run with GW_MEASURE_CROSSING=1. Who know a
        // raft at the shore, ten days, the routine alone - voyages per day, who came along, and whether a direction found empty
        // is set out into again while remembered (four: no new land for so few).
        if (Environment.GetEnvironmentVariable("GW_MEASURE_CROSSING") != "1")
        {
            return;
        }

        var total = Measure(7, 8) + Measure(7, 4) + Measure(8, 4) + Measure(9, 4);
        Assert.True(total >= 0);
    }

    private int Measure(ulong seed, int inhabitants)
    {
        var host = World(seed, inhabitants);
        var crossing = host.Crossing!;
        var data = host.Content.Crossing!;
        var events = Record(host);
        var shore = Shores(host, -1).First(s => crossing.Heading(s) >= 0);
        host.Objects.Spawn(Craft, shore);
        foreach (var who in host.Inhabitants.All)
        {
            foreach (var property in data.CraftProperties)
            {
                who.Beliefs.Set(Craft, property, true, 1.0);
            }

            who.Position = new Position(shore.X + 2, shore.Z);
            who.Activity = null;
            who.Planned = null;
        }

        var perDay = host.World.Calendar.TicksPerDay;
        var start = host.World.Tick;
        var sectors = new List<(long Tick, string Who, int Sector)>();
        var legs = new List<(VoyageLeg Leg, long Ticks)>();
        var seen = new HashSet<(string Who, long From)>();
        for (var tick = 0L; tick < perDay * 10; tick++)
        {
            host.World.Step();
            foreach (var v in crossing.Voyages.Where(v => v.Leg is VoyageLeg.Out or VoyageLeg.Empty && seen.Add((v.InhabitantId, v.FromTick))))
            {
                sectors.Add((v.FromTick, v.InhabitantId, v.Sector));
                legs.Add((v.Leg, v.ToTick - v.FromTick));
            }
        }

        var sets = events.Where(e => e.Kind == CrossingSystem.SetOut).ToList();
        var voyages = sets.Where(e => e.Detail is null).ToList();
        var days = string.Join(" ", Enumerable.Range(0, 10).Select(d => voyages.Count(e => (e.Tick - start) / perDay == d)));
        var sailors = string.Join(", ", voyages.GroupBy(e => e.InhabitantId).Select(g =>
            $"{g.Key} x{g.Count()} (curiosity {host.Inhabitants.Get(g.Key).Traits.GetValueOrDefault("curiosity"):F2}, courage {host.Inhabitants.Get(g.Key).Traits.GetValueOrDefault("courage"):F2})"));
        var empty = events.Where(e => e.Kind == CrossingSystem.NoLandFound).ToList();
        var window = data.EmptyForgetHours * host.World.Calendar.Settings.TicksPerHour;
        var sameWayAgain = empty.Count(e => sectors.Exists(s => s.Who == e.InhabitantId && s.Tick > e.Tick && s.Tick - e.Tick < window
            && sectors.Exists(o => o.Who == e.InhabitantId && o.Tick < e.Tick && o.Sector == s.Sector)));
        _output.WriteLine($"seed {seed}, {inhabitants} inhabitants, ten days: {voyages.Count} voyages (per day {days}), {sets.Count - voyages.Count} came along; landed {events.Count(e => e.Kind == CrossingSystem.Landed)}, no land {empty.Count} (the same way again while remembered: {sameWayAgain}), turned back {events.Count(e => e.Kind == CrossingSystem.TurnedBack)}, came back {events.Count(e => e.Kind == CrossingSystem.CameBack)}, refused at the doing {events.Count(e => e.Kind == InhabitantsSystem.ActionCancelled && e.Action == data.Action)}");
        _output.WriteLine($"  who set out: {sailors}");

        // A3150: how long the ways out took (game hours), and why the turned back did.
        var perHour = (double)host.World.Calendar.Settings.TicksPerHour;
        string Hours(VoyageLeg leg) => legs.Where(l => l.Leg == leg).Select(l => l.Ticks / perHour).ToList() is { Count: > 0 } h
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{h.Count}x, {h.Min():F1}-{h.Max():F1} h, mean {h.Average():F1} h")
            : "none";
        var reasons = string.Join(", ", events.Where(e => e.Kind == CrossingSystem.TurnedBack).GroupBy(e => e.Detail ?? "-").OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}"));
        _output.WriteLine($"  ways out to land: {Hours(VoyageLeg.Out)}; into nothing: {Hours(VoyageLeg.Empty)}; turned back by reason: [{reasons}]");
        return voyages.Count;
    }

    [Fact]
    public void WhichNeighbourIslandsAPaceAndMaxHoursReach()
    {
        // A3150 (GWTL, GW3 #52784): a measurement for the TL, slow, with GW_MEASURE_CROSSING=1. For ten seeds and some max_hours at
        // the data's pace: how many neighbour islands some shore of the start island heads for (of all neighbours), and from how many
        // shore places a way to land starts at all.
        if (Environment.GetEnvironmentVariable("GW_MEASURE_CROSSING") != "1")
        {
            return;
        }

        var data = ContractSerializer.Deserialize<CrossingSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "world", "crossing.json")));
        foreach (var hours in new[] { 1.0, 1.5, 2.0, 3.0, 4.0 })
        {
            var copy = Path.Combine(Path.GetTempPath(), "gw-crossing-" + Guid.NewGuid().ToString("N"));
            try
            {
                CopyTree(ContentDirectory, copy);
                var text = File.ReadAllText(Path.Combine(copy, "world", "crossing.json"));
                File.WriteAllText(Path.Combine(copy, "world", "crossing.json"), text.Replace(
                    string.Create(System.Globalization.CultureInfo.InvariantCulture, $"\"max_hours\": {data.MaxHours}"),
                    string.Create(System.Globalization.CultureInfo.InvariantCulture, $"\"max_hours\": {hours}"), StringComparison.Ordinal));
                var (reached, total, places, shores) = (0, 0, 0, 0);
                foreach (var seed in Enumerable.Range(1, 10).Select(s => (ulong)s))
                {
                    var host = SimulationHost.CreateGeneratedWorld(copy, seed, new MockDecisionPort(), "de", "start_island", inhabitants: 2);
                    var all = Shores(host, -1).ToList();
                    var heads = all.Select(s => host.Crossing!.Heading(s)).ToList();
                    total += host.Map!.Island.Neighbours.Count;
                    reached += heads.Where(h => h >= 0).Distinct().Count();
                    places += heads.Count(h => h is not null);
                    shores += all.Count;
                }

                _output.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"pace {data.PaceOfWalk} x walk, max_hours {hours}: neighbours headed for {reached} of {total}; shore places with a way to land {places} of {shores}"));
            }
            finally
            {
                Directory.Delete(copy, recursive: true);
            }
        }
    }

    private static void CopyTree(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    // A family for the tests: the parent's child (stage child) and small child (a carried stage); null leaves one out.
    private static Func<string, IReadOnlyList<FamilyTie>> Family(Inhabitant parent, Inhabitant? child, Inhabitant toddler)
    {
        var kids = new[] { child, toddler }.OfType<Inhabitant>().ToList();
        return id =>
        {
            if (id == parent.Id)
            {
                return [.. kids.Select(k => new FamilyTie { Other = k.Id, Relation = Simulation.Family.FamilyTreeView.Child, Deceased = false })];
            }

            if (kids.Exists(k => k.Id == id))
            {
                return [new FamilyTie { Other = parent.Id, Relation = Simulation.Family.FamilyTreeView.Parent, Deceased = false }];
            }

            return [];
        };
    }

    // Somebody at the shore with a toddler in the arms that is not its own, carrying switched on in the data.
    private static (SimulationHost Host, Inhabitant Carrier, Inhabitant Toddler, WorldObject Raft, Position Shore) CarriedAtShore()
    {
        var host = World(7, content: CarryTests.Carrying.Value);
        var shore = Shores(host, -1).First(s => host.Crossing!.Heading(s) >= 0);
        var people = host.Inhabitants.All.ToList();
        var (carrier, toddler) = (people[0], people[1]);
        toddler.LifeStage = "toddler";
        host.Crossing!.FamilyOf = _ => [];
        (carrier.Position, toddler.Position) = (shore, shore);
        host.Carry!.Restore([new Simulation.Family.CarriedChild(carrier.Id, toddler.Id, host.World.Tick)]);
        return (host, carrier, toddler, host.Objects.Spawn(Craft, shore), shore);
    }

    // Another one who chose the crossing on the same craft and finishes choosing in a few ticks, beside it.
    private static void Join(SimulationHost host, Inhabitant who, WorldObject raft, Position shore, int finishesIn)
    {
        who.Position = new Position(shore.X + 1, shore.Z + 1);
        who.Planned = null;
        Strong(who, host.Content.Crossing!);
        who.Activity = new Activity(host.Content.Crossing!.Action, raft.Id, who.Position, finishesIn);
    }

    // Eight inhabitants: a population grown beyond its start island's land reaches new land (review GWTL #52275).
    private static SimulationHost World(ulong seed, int inhabitants = 8, string? content = null)
    {
        var host = SimulationHost.CreateGeneratedWorld(content ?? ContentDirectory, seed, new MockDecisionPort(), "de", "start_island", inhabitants: inhabitants);
        host.Types.Register(Craft, [.. host.Content.Crossing!.CraftProperties, "crafted", "portable"]);
        host.World.Run(1);
        return host;
    }

    // An inhabitant and a raft at a shore place, strong, in calm weather, about to set out (the action's last tick).
    private static (Inhabitant Who, WorldObject Raft) AtShore(SimulationHost host, Position shore)
    {
        var who = host.Inhabitants.All.First();
        var raft = host.Objects.Spawn(Craft, shore);
        Start(host, who, raft, shore);
        return (who, raft);
    }

    private static void Start(SimulationHost host, Inhabitant who, WorldObject raft, Position at)
    {
        who.Position = at;
        who.Planned = null;
        host.Objects.Move(raft.Id, at);
        Strong(who, host.Content.Crossing!);
        host.WeatherSystem!.Force(host.Content.Crossing!.Weather.First(), host.World.Tick);
        who.Activity = new Activity(host.Content.Crossing.Action, raft.Id, at, 1);
    }

    private static void Strong(Inhabitant who, Contracts.CrossingSettings data)
    {
        foreach (var need in data.Needs)
        {
            who.Needs[need] = 1.0;
        }
    }

    // Steps until the condition holds (at most a game day); keeps the weather calm unless told otherwise.
    private static void Run(SimulationHost host, Func<bool> until, bool keepCalm = true)
    {
        var data = host.Content.Crossing!;
        for (var i = 0; i < host.World.Calendar.Settings.TicksPerHour * 24 && !until(); i++)
        {
            if (keepCalm && !data.Weather.Contains(host.WeatherSystem!.Current))
            {
                host.WeatherSystem.Force(data.Weather.First(), host.World.Tick);
            }

            host.World.Step();
        }

        Assert.True(until(), "the condition did not come within a game day");
    }

    // Dry, walkable places of a grid (-1 = the start island, a region index) with salt water within two cells, in cell order.
    private static IEnumerable<Position> Shores(SimulationHost host, int region)
    {
        var map = host.Map!;
        foreach (var (x, z) in Cells(map, region))
        {
            var (wx, wz) = Offset(map, region, x, z);
            var near = false;
            for (var dz = -2; dz <= 2 && !near; dz++)
            {
                for (var dx = -2; dx <= 2 && !near; dx++)
                {
                    near = map.GridCell(wx + dx, wz + dz) is not { Water: not WaterKind.Salt };
                }
            }

            if (near)
            {
                yield return map.CentreOf(wx, wz);
            }
        }
    }

    private static IEnumerable<(int X, int Z)> Cells(WorldMapSystem map, int region)
    {
        var grid = region < 0 ? map.Map : map.Regions.Single(r => r.Region.Index == region).Region.Island.Map;
        return Enumerable.Range(0, grid.WidthCells * grid.DepthCells)
            .Select(i => (X: i % grid.WidthCells, Z: i / grid.WidthCells))
            .Where(c => grid.Cell(c.X, c.Z).Water == WaterKind.None && grid.Cell(c.X, c.Z).WalkCost != MapCell.Blocked
                && (region < 0 || map.RegionArea(region, c.X, c.Z) != 0));
    }

    private static (int X, int Z) Offset(WorldMapSystem map, int region, int x, int z)
    {
        if (region < 0)
        {
            return (x, z);
        }

        var r = map.Regions.Single(r => r.Region.Index == region).Region;
        return (r.OffsetX + x, r.OffsetZ + z);
    }

    private static List<WorldEvent> Record(SimulationHost host)
    {
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        return events;
    }
}
