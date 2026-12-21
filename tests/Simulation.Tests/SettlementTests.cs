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
/// A1393 PR4 (B9 R21, GWTL #52465): nothing settles by itself. Founding is offered only at a dry place far from every settlement and
/// from one's own centre, and only to one who feels crowded there (by the sources one knows) or is adventurous; who comes along
/// decides oneself while the settlement is young. A child or youth joins only where its family lives, a small child goes with its
/// parent, and no parent leaves a small child unattended. One settlement each; saved and hashed once there is one.
/// </summary>
public sealed class SettlementTests(ITestOutputHelper output) : IDisposable
{
    private const string Found = "found_settlement";
    private const string JoinAction = "join_settlement";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-settlement-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void NothingSettlesByItselfNotEvenTheIslandGroup()
    {
        var host = World(7);
        Assert.NotNull(host.Settlements);
        Assert.False(host.Settlements!.HasState);
        for (var i = 0; i < host.Map!.Island.Neighbours.Count && !host.ReachRegion(host.Inhabitants.All.First().Id, i); i++)
        {
        }

        Assert.Empty(host.Settlements.Settlements);
        Assert.All(host.Inhabitants.All, who => Assert.Null(host.Settlements.SettlementOf(who.Id)));
    }

    [Fact]
    public void FoundingIsOfferedOnlyFarFromHomeOnDryLandWhenAdventurousOrCrowded()
    {
        var host = World(7);
        var settlements = host.Settlements!;
        var data = host.Content.Settlements!;
        var who = host.Inhabitants.All.First();
        Calm(who, data);
        var home = HomeOf(host, who);

        // Near home: no.
        who.Position = home;
        Assert.Equal(SettlementSystem.NearHome, settlements.Refusal(who, Found, null));

        // At sea: no.
        who.Position = new Position(-500, -500);
        Assert.Equal(SettlementSystem.NotOnLand, settlements.Refusal(who, Found, null));

        // Far away but neither adventurous nor crowded (it knows plenty to eat and drink near home): content.
        who.Position = FarLand(host, data.MinDistanceM, home);
        KnowAllAround(host, who, home, data);
        Assert.Equal(SettlementSystem.Content, settlements.Refusal(who, Found, null));

        // Adventurous: yes.
        Adventurous(who, data);
        Assert.Null(settlements.Refusal(who, Found, null));

        // Crowded instead (knows nothing to eat or drink near home - a feeling from its own knowledge): yes.
        var other = host.Inhabitants.All.First(o => o.Group != who.Group);
        Calm(other, data);
        other.Position = FarLand(host, data.MinDistanceM, HomeOf(host, other));
        Assert.Null(settlements.Refusal(other, Found, null));

        // A child does not found.
        other.LifeStage = "child";
        Assert.Equal(SettlementSystem.StageRefused, settlements.Refusal(other, Found, null));
    }

    [Fact]
    public void FoundingMakesASettlementWhereOneStoodOnceInALifeAndNoneBeside()
    {
        var host = World(7);
        var settlements = host.Settlements!;
        var data = host.Content.Settlements!;
        var events = Record(host);
        var founder = host.Inhabitants.All.First();
        var place = FarLand(host, data.MinDistanceM, HomeOf(host, founder));
        Do(founder, Found, null, place);
        Adventurous(founder, data);
        host.World.Run(2);

        var settlement = Assert.Single(settlements.Settlements);
        Assert.Equal(place, settlement.Centre);
        Assert.Equal(founder.Id, settlement.Founder);
        Assert.Equal([founder.Id], settlement.Members);
        Assert.Equal(settlement.Id, settlements.SettlementOf(founder.Id));
        Assert.Equal(settlement.Id, host.FamilyView.SettlementOf(founder.Id));
        Assert.Equal(place, founder.OwnPlace);
        Assert.Contains(events, e => e.Kind == SettlementSystem.Founded && e.InhabitantId == founder.Id && e.TargetId == settlement.Id);
        Assert.Contains(events, e => e.Kind == SettlementSystem.Migrated && e.InhabitantId == founder.Id && e.Detail == settlement.Id);

        // Once in a life; and nobody founds beside it.
        founder.Position = FarLand(host, data.MinDistanceM, place);
        Assert.Equal(SettlementSystem.FoundedBefore, settlements.Refusal(founder, Found, null));
        var other = host.Inhabitants.All.Skip(1).First();
        Adventurous(other, data);
        other.Position = new Position(place.X + 1, place.Z);
        Assert.Equal(SettlementSystem.NearSettlement, settlements.Refusal(other, Found, null));
    }

    [Fact]
    public void JoiningIsOnesOwnChoiceWhileTheSettlementIsYoungAndOneLivesInOneSettlement()
    {
        var host = World(7);
        var settlements = host.Settlements!;
        var data = host.Content.Settlements!;
        var people = host.Inhabitants.All.ToList();
        var (first, second, joiner) = (people[0], people[1], people[2]);
        var one = Settle(host, first);
        Assert.Equal(SettlementSystem.NoSettlement, settlements.Refusal(joiner, JoinAction, second.Id));
        Assert.Null(settlements.Refusal(joiner, JoinAction, first.Id));

        // The decider's options and answers hold the same rule (on top of the family rules).
        Assert.Null(host.Decisions.Refusal?.Invoke(joiner, JoinAction, first));
        Assert.Equal(SettlementSystem.NoSettlement, host.Decisions.Refusal?.Invoke(joiner, JoinAction, second));

        Do(joiner, JoinAction, first.Id, new Position(one.X + 1, one.Z));
        host.World.Run(2);
        Assert.Equal("settlement-1", settlements.SettlementOf(joiner.Id));
        Assert.Equal(one, joiner.OwnPlace);
        Assert.Equal(SettlementSystem.AlreadyThere, settlements.Refusal(joiner, JoinAction, first.Id));

        // A second settlement far from both: joining it leaves the first.
        var two = Settle(host, second, one);
        Do(joiner, JoinAction, second.Id, new Position(two.X + 1, two.Z));
        host.World.Run(2);
        Assert.Equal("settlement-2", settlements.SettlementOf(joiner.Id));
        Assert.DoesNotContain(joiner.Id, settlements.Settlements[0].Members);

        // No longer young: nobody joins any more.
        data.OpenDays = 0;
        host.World.Run(2);
        Assert.Equal(SettlementSystem.Closed, settlements.Refusal(people[3], JoinAction, first.Id));
    }

    [Fact]
    public void AChildJoinsOnlyWhereItsFamilyLivesASmallChildGoesWithItsParentAndIsNeverLeftAlone()
    {
        var host = World(7);
        var settlements = host.Settlements!;
        var data = host.Content.Settlements!;
        var people = host.Inhabitants.All.ToList();
        var (founder, parent, child, toddler) = (people[0], people[1], people[2], people[3]);
        child.LifeStage = "child";
        toddler.LifeStage = "toddler";
        settlements.FamilyOf = Family(parent, child, toddler);
        var place = Settle(host, founder);

        // A child: only where its family lives; a small child never on its own.
        Assert.Equal(SettlementSystem.OnlyWithFamily, settlements.Refusal(child, JoinAction, founder.Id));
        Assert.Equal(SettlementSystem.StageRefused, settlements.Refusal(toddler, JoinAction, founder.Id));

        // The parent away from its toddler with nobody near it: it does not go.
        var far = new Position(-300, -300);
        toddler.Position = far;
        foreach (var other in people.Skip(4))
        {
            other.Position = place;
        }

        parent.Position = new Position(place.X + 1, place.Z);
        Assert.Equal(SettlementSystem.ChildUnattended, settlements.Refusal(parent, JoinAction, founder.Id));

        // The toddler beside it goes along; then the child may join its family.
        toddler.Position = new Position(place.X + 1, place.Z + 1);
        Do(parent, JoinAction, founder.Id, new Position(place.X + 1, place.Z));
        host.World.Run(2);
        Assert.Contains(toddler.Id, settlements.Settlements[0].Members);
        Assert.Equal(place, toddler.OwnPlace);
        Assert.Null(settlements.Refusal(child, JoinAction, founder.Id));
    }

    [Fact]
    public void SettlementsAreSavedAndGoOnAlike()
    {
        var host = World(7);
        var founder = host.Inhabitants.All.First();
        Settle(host, founder);
        host.World.Run(10);

        var path = Path.Combine(_directory, "settlement.db");
        Directory.CreateDirectory(_directory);
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
        loaded.ResendPendingAfterLoad(); // every loader does (GWTL #50680): a question out at the save goes out again (A1503: one is now)

        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        Assert.Equal(host.Settlements!.Settlements[0], loaded.Settlements!.Settlements[0] with { Members = host.Settlements.Settlements[0].Members });
        Assert.Equal(host.Settlements.Settlements[0].Members, loaded.Settlements.Settlements[0].Members);
        host.World.Run(20);
        loaded.World.Run(20);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
    }

    [Fact]
    public void TheRoutineMayFoundFarFromHomeWhenAdventurousAndAtEase()
    {
        // A fast guard that the weight lies above idle for one adventurous and at ease far from home (the count is below).
        var host = World(7);
        var data = host.Content.Settlements!;
        var events = Record(host);
        var who = host.Inhabitants.All.First();
        Adventurous(who, data);
        who.Position = FarLand(host, data.MinDistanceM * 1.5, HomeOf(host, who));
        who.Planned = null;
        who.Activity = null;
        for (var i = 0; i < host.World.Calendar.Settings.TicksPerHour * 3 && !events.Exists(e => e.Kind == SettlementSystem.Founded); i++)
        {
            foreach (var need in who.Needs.Keys.ToList())
            {
                who.Needs[need] = 1.0;
            }

            host.World.Step();
        }

        Assert.Contains(events, e => e.Kind == SettlementSystem.Founded && e.InhabitantId == who.Id);
    }

    [Fact]
    public void HowOftenTheRoutineFoundsAndJoinsInTenDays()
    {
        // A measurement for the TL, not a target, and slow: run with GW_MEASURE_SETTLEMENT=1 (routine alone, no decider).
        if (Environment.GetEnvironmentVariable("GW_MEASURE_SETTLEMENT") != "1")
        {
            return;
        }

        foreach (var (seed, inhabitants) in new (ulong, int)[] { (7, 8), (7, 4), (8, 4), (9, 4) })
        {
            var host = World(seed, inhabitants);
            var events = Record(host);
            host.World.Run(host.World.Calendar.TicksPerDay * 10);
            var founded = events.Where(e => e.Kind == SettlementSystem.Founded).Select(e => $"day {(e.Tick / host.World.Calendar.TicksPerDay) + 1} {e.InhabitantId}").ToList();
            var moved = events.Count(e => e.Kind == SettlementSystem.Migrated);
            output.WriteLine($"seed {seed}, {inhabitants} inhabitants: {founded.Count} founded [{string.Join("; ", founded)}], {moved} moved in");
            foreach (var s in host.Settlements!.Settlements)
            {
                output.WriteLine($"  {s.Id}: {s.Members.Count} living there");
            }
        }
    }

    // Where the others of one's group live (in no settlement): the centre the core measures from.
    private static Position HomeOf(SimulationHost host, Inhabitant who)
    {
        var others = host.Inhabitants.All.Where(o => o.Id != who.Id && o.Group == who.Group && host.Settlements!.SettlementOf(o.Id) is null).ToList();
        return others.Count == 0 ? who.Position : new Position(others.Average(o => o.Position.X), others.Average(o => o.Position.Z));
    }

    // A dry cell of the start island one can walk on, at least so far from each of the places.
    private static Position FarLand(SimulationHost host, double distance, params Position[] from)
    {
        var map = host.Map!;
        for (var z = 0; z < map.Map.DepthCells; z++)
        {
            for (var x = 0; x < map.Map.WidthCells; x++)
            {
                var cell = map.Map.Cell(x, z);
                var at = map.CentreOf(x, z);
                if (cell.Water == WaterKind.None && cell.WalkCost != MapCell.Blocked && Array.TrueForAll(from, f => Distance(at, f) >= distance + 2))
                {
                    return at;
                }
            }
        }

        throw new InvalidOperationException("No dry land so far away.");
    }

    private static void KnowAllAround(SimulationHost host, Inhabitant who, Position centre, SettlementSettings data)
    {
        var near = new List<WorldObject>();
        host.Objects.Within(centre, data.Crowding.RadiusM, near);
        foreach (var type in near.Select(o => o.TypeId).Distinct(StringComparer.Ordinal))
        {
            who.Beliefs.Set(type, data.Crowding.Properties.First(), true, 1.0);
        }

        Assert.True(near.Count * data.Crowding.PerSource >= host.Inhabitants.All.Count(), "too few things near home for the test");
    }

    private static void Calm(Inhabitant who, SettlementSettings data)
    {
        foreach (var a in data.Adventure)
        {
            who.Traits[a.Trait] = 0.0;
        }
    }

    private static void Adventurous(Inhabitant who, SettlementSettings data)
    {
        foreach (var a in data.Adventure)
        {
            who.Traits[a.Trait] = 1.0;
        }
    }

    // The founder founds far from its home and from the other settlements; where it stood.
    private static Position Settle(SimulationHost host, Inhabitant founder, params Position[] besides)
    {
        var place = FarLand(host, host.Content.Settlements!.MinDistanceM, [HomeOf(host, founder), .. besides]);
        Adventurous(founder, host.Content.Settlements!);
        Do(founder, Found, null, place);
        host.World.Run(2);
        Assert.NotNull(host.Settlements!.SettlementOf(founder.Id));
        return place;
    }

    private static void Do(Inhabitant who, string action, string? target, Position at)
    {
        who.Position = at;
        who.Planned = null;
        who.Activity = new Activity(action, target, at, 1);
    }

    private static Func<string, IReadOnlyList<FamilyTie>> Family(Inhabitant parent, Inhabitant child, Inhabitant toddler) => id =>
        id == parent.Id
            ? [new FamilyTie { Other = child.Id, Relation = Simulation.Family.FamilyTreeView.Child, Deceased = false },
               new FamilyTie { Other = toddler.Id, Relation = Simulation.Family.FamilyTreeView.Child, Deceased = false }]
            : id == child.Id || id == toddler.Id
                ? [new FamilyTie { Other = parent.Id, Relation = Simulation.Family.FamilyTreeView.Parent, Deceased = false }]
                : [];

    private static double Distance(Position a, Position b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));

    private static SimulationHost World(ulong seed, int inhabitants = 8)
    {
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, seed, new MockDecisionPort(), "de", "start_island", inhabitants: inhabitants);
        host.World.Run(1);
        return host;
    }

    private static List<WorldEvent> Record(SimulationHost host)
    {
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        return events;
    }
}
