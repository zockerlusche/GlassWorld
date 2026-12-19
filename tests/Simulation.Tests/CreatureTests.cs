using GlassWorld.Contracts;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Map;
using GlassWorld.Simulation.Nature;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3091 (TH138, B2536, concept D4421, GWTL #51071): single animals in the core as the visible representatives of the
/// stock near the inhabitants - they appear and go only where nobody sees them, never more than the stock gives, move
/// away from a near inhabitant and stay in their biomes, without any birth or death event; saved and hashed, and the
/// same seed gives the same animals. A test species only (A2805 brings the real ones).
/// </summary>
public sealed class CreatureTests
{
    private const int CellCm = 200;
    private const int Size = 60;
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));

    /// <summary>A 60 x 60 meadow (2 m cells) with a pond in the north-west corner and a strip of forest in the east.</summary>
    private static readonly WorldMap Map = BuildMap();

    private static WorldMap BuildMap()
    {
        var builder = new WorldMapBuilder(1, Size, Size, ["meadow", "forest"]);
        for (var z = 0; z < Size; z++)
        {
            for (var x = 0; x < Size; x++)
            {
                var pond = x < 6 && z < 6;
                var forest = x >= Size - 5;
                builder.Set(x, z, new MapCell(30, pond ? WaterKind.Fresh : WaterKind.None, pond ? 2 : 0, -1, 400, 150, (byte)(forest ? 1 : 0), 1000));
            }
        }

        return builder.Build();
    }

    private static NatureCreatures Data(int shyCm = 1200, int stay = 500, int maxTotal = 60, int perAnimal = 1000, int maxNear = 3) => new()
    {
        ContractVersion = "0.2",
        MaxTotal = maxTotal,
        SpawnEveryTicks = 10,
        Species =
        [
            new CreatureSpecies
            {
                Id = "deer_test",
                RepresentativesPerAnimalPermille = perAnimal,
                MaxNearInhabitant = maxNear,
                AppearWithinCm = 6000,
                AgeDays = new CreatureDays { Min = 1, Max = 3 },
                LifespanDays = new CreatureDays { Min = 5, Max = 5 },
                ShyCm = shyCm,
                FleeCellsPerStep = 2,
                WanderEveryTicks = 3,
                StayPermille = stay,
                Group = new CreatureCount { Min = 1, Max = 2 },
                Felt = [new CreatureFelt { Sensation = "near_fire", RadiusCm = 500 }],
            },
        ],
    };

    private sealed class Island
    {
        public required World World { get; init; }

        public required CreatureSystem Creatures { get; init; }

        public List<Watcher> Watchers { get; } = [];

        public long Stock { get; set; } = 10;

        public void Run(long ticks)
        {
            for (var i = 0; i < ticks; i++)
            {
                World.Step();
            }
        }
    }

    private static Island Make(NatureCreatures? data = null, ulong seed = 7, double sightM = 20)
    {
        var world = new World(seed, Content.Value.Calendar);
        Island? island = null;
        var creatures = new CreatureSystem(
            data ?? Data(),
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal) { ["deer_test"] = ["meadow"] },
            (species, biome) => species == "deer_test" && biome == "meadow" ? island!.Stock : 0,
            Map,
            CellCm,
            world.Calendar.TicksPerDay,
            () => island!.Watchers);
        island = new Island { World = world, Creatures = creatures };
        island.Watchers.Add(new Watcher(new Position(60, 60), sightM));
        world.Add(creatures);
        return island;
    }

    private static double Distance(Position a, Position b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));

    [Fact]
    public void AnimalsAppearOnlyOutOfSightInTheirBiomeOnDryLandAndNeverMoreThanTheLimits()
    {
        var island = Make();
        var watcher = island.Watchers[0];
        island.Run(1);
        var first = island.Creatures.All;
        Assert.NotEmpty(first);
        Assert.All(first, c => Assert.True(Distance(island.Creatures.PositionOf(c), watcher.At) > watcher.SightM, "appeared in sight"));

        island.Run(400);
        var all = island.Creatures.All;
        Assert.InRange(all.Count, 1, 3); // max_near_inhabitant 3 around the only inhabitant (stock 10 would allow 10)
        Assert.All(all, c =>
        {
            Assert.Equal("meadow", Map.BiomeAt(c.X, c.Z));
            Assert.Equal(WaterKind.None, Map.Cell(c.X, c.Z).Water);
        });
        Assert.Equal(all.Select(c => c.Id).Order(StringComparer.Ordinal), all.Select(c => c.Id));
    }

    [Fact]
    public void NoMemberOfAGroupAppearsInSightNotEvenAtTheEdgeOfIt()
    {
        // Review GW1 #51085: groups of five, not shy and grazing (nobody moves after appearing); the sight reaches to just
        // inside the ring where animals may appear, so neighbour cells and places within a cell lie at its edge.
        var data = Data(shyCm: 0, stay: 1000, perAnimal: 1000, maxNear: 20);
        var species = data.Species.First();
        species.Group = new CreatureCount { Min = 5, Max = 5 };
        for (ulong seed = 1; seed <= 30; seed++)
        {
            var island = Make(data, seed, sightM: 21.5);
            island.Stock = 40;
            island.Run(41);
            var watcher = island.Watchers[0];
            Assert.All(island.Creatures.All, c => Assert.True(
                Distance(island.Creatures.PositionOf(c), watcher.At) > watcher.SightM,
                $"seed {seed}: {c.Id} appeared in sight at {Distance(island.Creatures.PositionOf(c), watcher.At):0.00} m"));
        }
    }

    [Fact]
    public void TheStockLimitsThemAndWhenItFallsTheExtraGoOnlyUnseen()
    {
        var island = Make(Data(maxNear: 10));
        island.Stock = 2;
        island.Run(300);
        Assert.InRange(island.Creatures.All.Count, 1, 2);

        // The stock falls to nothing while the inhabitant stands right among the animals: they stay until it looks away.
        var among = island.Creatures.PositionOf(island.Creatures.All[0]);
        island.Watchers[0] = new Watcher(among, 200);
        island.Stock = 0;
        island.Run(30);
        Assert.NotEmpty(island.Creatures.All);

        island.Watchers[0] = new Watcher(among, 0.01);
        island.Run(30);
        Assert.Empty(island.Creatures.All);
    }

    [Fact]
    public void AnOldAnimalGoesUnseenAndNothingReportsABirthOrADeath()
    {
        var island = Make(sightM: 1); // it may graze anywhere: nobody sees it go
        island.Run(5);
        var first = island.Creatures.All[0];
        var day = island.World.Calendar.TicksPerDay;
        Assert.InRange(CreatureSystem.AgeTicks(first, island.World.Tick), 1 * day, (3 * day) + 5);

        island.Run(6 * day);
        Assert.DoesNotContain(island.Creatures.All, c => c.Id == first.Id); // lifespan 5 days: gone
        Assert.All(island.Creatures.All, c => Assert.True(CreatureSystem.AgeTicks(c, island.World.Tick) < c.LifespanTicks));
    }

    [Fact]
    public void AShyAnimalMovesAwayFromTheNearInhabitantAndOneThatIsNotStays()
    {
        foreach (var (shy, expectAway) in new[] { (1200, true), (0, false) })
        {
            var island = Make(Data(shyCm: shy, stay: 1000));
            island.Run(1);
            var deer = island.Creatures.All[0];
            var at = island.Creatures.PositionOf(deer);

            // The inhabitant walks up to two metres beside it (it would see it now; the animal does not go).
            var near = new Position(at.X + 2, at.Z);
            island.Watchers[0] = new Watcher(near, 30);
            island.Run(12);
            var after = island.Creatures.All.Single(c => c.Id == deer.Id);
            var moved = Distance(island.Creatures.PositionOf(after), near) - Distance(at, near);
            if (expectAway)
            {
                Assert.True(moved > 2, $"a shy animal moves away ({moved:0.0} m)");
                Assert.Equal("meadow", Map.BiomeAt(after.X, after.Z));
            }
            else
            {
                Assert.Equal((deer.X, deer.Z), (after.X, after.Z)); // stay 1000, not shy: it grazes
            }
        }
    }

    [Fact]
    public void TheSameSeedGivesTheSameAnimalsAndTheSavedStateComesBackWithTheSameHash()
    {
        var a = Make(seed: 11);
        var b = Make(seed: 11);
        a.Run(500);
        b.Run(500);
        Assert.Equal(a.Creatures.All, b.Creatures.All);
        Assert.Equal(a.World.StateHash(), b.World.StateHash());

        var copy = Make(seed: 11);
        copy.Creatures.Restore(a.Creatures.Capture());
        Assert.Equal(a.Creatures.All, copy.Creatures.All);
        Assert.Equal(a.Creatures.NextNumber, copy.Creatures.NextNumber);

        var other = Make(seed: 12);
        other.Run(500);
        Assert.NotEqual(a.Creatures.All, other.Creatures.All);
    }

    [Fact]
    public void WithoutSpeciesNothingHappensAndNothingEntersTheHash()
    {
        var island = Make(new NatureCreatures { ContractVersion = "0.2", MaxTotal = 60, SpawnEveryTicks = 10, Species = [] });
        island.Run(100);
        Assert.Empty(island.Creatures.All);
        Assert.False(island.Creatures.HasState);
    }

    [Fact]
    public void AnInhabitantFeelsAnAnimalNearByTheData()
    {
        var island = Make();
        island.Run(1);
        var at = island.Creatures.PositionOf(island.Creatures.All[0]);
        Assert.True(island.Creatures.Feels(new Position(at.X + 3, at.Z), "near_fire"));
        Assert.False(island.Creatures.Feels(island.Watchers[0].At, "near_fire")); // they appeared beyond its sight
        Assert.False(island.Creatures.Feels(at, "dark")); // a sensation the data do not name
    }

    [Fact]
    public void ARoughAnimalPushesWhoComesCloseAndItIsFeltForAWhileAndSaved()
    {
        // A2805: a boar-like test animal that neither flees nor moves pushes an inhabitant standing right beside it - the
        // event goes to the inhabitants' stream (the body's complaints may take it up; in the shipped game they are off and
        // only the sensation takes effect), the sensation lasts felt_minutes and is part of the saved state.
        var data = Data(shyCm: 0, stay: 1000);
        var species = data.Species.First();
        species.Contact = new CreatureContact { WithinCm = 150, ChancePerHourPermille = 1000, Event = "bumped_by_animal", Sensation = "bumped_by_animal", FeltMinutes = 30 };
        var island = Make(data);
        island.Run(1);
        var animal = island.Creatures.All[0];
        var events = new List<Inhabitants.WorldEvent>();
        island.Creatures.Pushed = events.Add;
        island.Watchers[0] = new Watcher(island.Creatures.PositionOf(animal), 0.01, "inh-000001");

        var hour = island.Creatures.TicksPerHour;
        for (var i = 0; i < 6 * hour && events.Count == 0; i++)
        {
            island.Run(1);
        }

        var push = Assert.Single(events);
        Assert.Equal(("bumped_by_animal", "inh-000001", "deer_test"), (push.Kind, push.InhabitantId, push.TargetType));
        Assert.True(island.Creatures.FeelsAfterContact("inh-000001", "bumped_by_animal", island.World.Tick));
        Assert.False(island.Creatures.FeelsAfterContact("inh-000002", "bumped_by_animal", island.World.Tick));

        // It walks off (far from every animal): the sensation lasts its 30 minutes, then it is gone.
        island.Watchers[0] = new Watcher(new Position(1000, 1000), 0.01, "inh-000001");
        var saved = island.Creatures.Capture();
        island.Run((30 * hour / 60) - 2);
        Assert.True(island.Creatures.FeelsAfterContact("inh-000001", "bumped_by_animal", island.World.Tick));
        island.Run(3);
        Assert.False(island.Creatures.FeelsAfterContact("inh-000001", "bumped_by_animal", island.World.Tick));
        Assert.NotNull(saved.Felt);

        var copy = Make(data);
        copy.Creatures.Restore(saved);
        Assert.True(copy.Creatures.FeelsAfterContact("inh-000001", "bumped_by_animal", push.Tick + 1));
        Assert.True(copy.Creatures.HasState);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ASleeperIsLeftAloneUnlessTheDataSayOtherwise(bool? skips, bool pushed)
    {
        // GWTL #51128: a calm world - by default (and with true) an animal does not push a sleeper; with false it does.
        var data = Data(shyCm: 0, stay: 1000);
        data.Species.First().Contact = new CreatureContact
        {
            WithinCm = 150,
            ChancePerHourPermille = 1000,
            Event = "bumped_by_animal",
            Sensation = "bumped_by_animal",
            FeltMinutes = 30,
            SkipsSleepers = skips,
        };
        var island = Make(data);
        island.Run(1);
        var events = new List<Inhabitants.WorldEvent>();
        island.Creatures.Pushed = events.Add;
        island.Watchers[0] = new Watcher(island.Creatures.PositionOf(island.Creatures.All[0]), 0.01, "inh-000001", Asleep: true);

        island.Run(6 * island.Creatures.TicksPerHour);
        Assert.Equal(pushed, events.Count > 0);
    }

    [Fact]
    public void AComplaintAfterAPushThatCouldHurtMuchIsRefused()
    {
        var data = Data();
        data.Species.First().Contact = new CreatureContact { WithinCm = 100, ChancePerHourPermille = 100, Event = "bumped_by_animal", Sensation = "near_fire", FeltMinutes = 10 };
        var harsh = new BodyCondition { Id = "broken", Hours = 100, HealthPerHour = -10, Severity = 1, OnEvents = [new On_events { Event = "bumped_by_animal", ChancePermille = 1000 }] };
        var problems = ContentSet.CreatureProblems(data, new HashSet<string>(["deer_test"], StringComparer.Ordinal), new HashSet<string>(["near_fire"], StringComparer.Ordinal), new HashSet<string>(["walked"], StringComparer.Ordinal), [harsh]);
        Assert.Contains($"complaint 'broken' after a push costs more than {ContentSet.PushHealthLimitPermille} permille health", problems);
        Assert.Contains("species 'deer_test' pushes with unknown event 'bumped_by_animal'", problems);
        Assert.Empty(ContentSet.CreatureProblems(Content.Value.Creatures!, Content.Value.Animals!.Species.Select(s => s.Id).ToHashSet(StringComparer.Ordinal), new HashSet<string>(["wild_animal_near", "rough_animal_near", "bumped_by_animal"], StringComparer.Ordinal), null, [.. Content.Value.Body!.Stores!.Conditions!]));
    }

    [Fact]
    public void TheDeciderNamesTheAnimalsAnInhabitantSeesNearestFirstAndOnlyThen()
    {
        // A2805 PR3 (GW2 #51147): species as data, a rounded distance (perception round_to_m 5), a direction and the state
        // of the vocabulary animal_state; absent when it sees none, so requests without animals stay as they were.
        var host = SimulationHost.CreatePlaceholderWorld(ContentDirectory, 5, new Decisions.MockDecisionPort(), "de");
        var asker = host.Inhabitants.All.First();
        var at = asker.Position;
        Assert.Null(host.Decisions.Animals(asker)); // the placeholder world has no single animals

        host.Decisions.AnimalsWithin = (_, _) => [("cre-000002", "boar", new Position(at.X + 9, at.Z), true), ("cre-000001", "deer", new Position(at.X, at.Z - 3), false)];
        var seen = host.Decisions.Animals(asker)!;
        Assert.Equal(["deer", "boar"], seen.Select(a => a.Species));
        Assert.Equal(("calm", "moving_away"), (seen[0].State, seen[1].State));
        Assert.Equal((5.0, 10.0), (seen[0].DistanceM, seen[1].DistanceM));
        Assert.NotEqual(seen[0].Direction, seen[1].Direction);
        Assert.All(seen, a => Assert.Null(a.Label)); // no word of its own for an animal yet

        host.Decisions.AnimalsWithin = (_, _) => [];
        Assert.Null(host.Decisions.Animals(asker));
    }

    [Fact]
    public void OnTheIslandAnInhabitantIsToldOnlyOfTheAnimalsWithinItsSight()
    {
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 7, new Decisions.MockDecisionPort(), "de", "start_island");
        host.World.Run(2 * host.World.Calendar.TicksPerDay);
        foreach (var inhabitant in host.Inhabitants.All)
        {
            var sight = host.Inhabitants.SightRadiusMAt(inhabitant.Position);
            var seen = host.Decisions.Animals(inhabitant) ?? [];
            var inSight = host.Creatures!.All.Count(c => Math.Sqrt(Math.Pow(host.Creatures.PositionOf(c).X - inhabitant.Position.X, 2) + Math.Pow(host.Creatures.PositionOf(c).Z - inhabitant.Position.Z, 2)) <= sight);
            Assert.Equal(Math.Min(inSight, 8), seen.Count);
        }
    }

    [Fact]
    public void BrokenCreatureDataAreRefusedAtLoad()
    {
        var data = Data();
        var species = data.Species.First();
        species.LifespanDays = new CreatureDays { Min = 9, Max = 2 };
        species.Felt = [new CreatureFelt { Sensation = "no_such_feeling", RadiusCm = 100 }];
        data.Species.Add(new CreatureSpecies
        {
            Id = "unicorn",
            RepresentativesPerAnimalPermille = 1,
            MaxNearInhabitant = 1,
            AppearWithinCm = 1000,
            AgeDays = new CreatureDays { Min = 1, Max = 1 },
            LifespanDays = new CreatureDays { Min = 2, Max = 2 },
            ShyCm = 0,
            FleeCellsPerStep = 0,
            WanderEveryTicks = 1,
            StayPermille = 0,
            Group = new CreatureCount { Min = 1, Max = 1 },
        });

        var problems = ContentSet.CreatureProblems(data, new HashSet<string>(["deer_test"], StringComparer.Ordinal), new HashSet<string>(["near_fire"], StringComparer.Ordinal));
        Assert.Contains("species 'deer_test' lifespan_days min above max", problems);
        Assert.Contains("species 'deer_test' is felt as unknown sensation 'no_such_feeling'", problems);
        Assert.Contains("species 'unicorn' has no stock in nature/animals.json", problems);
    }

    [Fact]
    public void TheShippedDataBringDeerBoarFoxAndHareAndTheIslandHasThem()
    {
        // A2805 (B2536, GWTL #51105): the four wild animals of stage 2, each a stock of its own; deer and hare are a joy to
        // watch, the boar is rough - the fox is felt as nothing.
        var data = Content.Value.Creatures!;
        Assert.Equal(["boar", "chicken", "cow", "deer", "fox", "goat", "hare", "horse", "pig", "sheep"], data.Species.Select(s => s.Id).Order(StringComparer.Ordinal));
        Assert.All(data.Species, s => Assert.Contains(Content.Value.Animals!.Species, a => a.Id == s.Id));
        Assert.Equal("rough_animal_near", data.Species.Single(s => s.Id == "boar").Felt!.Single().Sensation);
        Assert.Null(data.Species.Single(s => s.Id == "fox").Felt);
        Assert.All(data.Species.Where(s => s.Id is "boar" or "deer" or "fox" or "hare"), s => Assert.Null(s.Tameable)); // the wild stay wild

        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 7, new Decisions.MockDecisionPort(), "de", "start_island");
        Assert.NotNull(host.Creatures);
    }

    [Fact]
    public void TheSnapshotTellsWhoKeepsAnAnimalForItsBand()
    {
        // A2806 PR4: the presentation draws a kept animal's band from kept_by - read only, a copy in the snapshot.
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 7, new Decisions.MockDecisionPort(), "de", "start_island");
        var tameable = host.Content.Creatures!.Species.Where(s => s.Tameable == true).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        for (var day = 0; day < 10 && !host.Creatures!.All.Any(c => tameable.Contains(c.Species)); day++)
        {
            host.World.Run(host.World.Calendar.TicksPerDay);
        }

        var animal = host.Creatures!.All.First(c => tameable.Contains(c.Species));
        Assert.All(host.Snapshot().Creatures, c => Assert.Null(c.KeptBy));
        var friend = host.Inhabitants.All.First().Id;
        for (var i = 0; i < 10 && host.Creatures.Find(animal.Id)!.KeptBy is null; i++)
        {
            host.Creatures.Fed(friend, animal.Id);
        }

        Assert.Equal(friend, host.Snapshot().Creatures.Single(c => c.Id == animal.Id).KeptBy);
    }

    // ------------------------------------------------------------------ A2806 PR2: trust from feeding

    private const string Friend = "inh-000001";

    private static NatureCreatures Tameable(bool tameable = true, int shyCm = 1200)
    {
        var data = Data(shyCm: shyCm, stay: 1000);
        data.Taming = new CreatureTaming { ByAction = "feed", KeptMax = 3, PerFeedPermille = 100, DecayPerDayPermille = 10, TameAtPermille = 600, FollowsAtPermille = 800, FollowWithinCm = 300 };
        data.Species.First().Tameable = tameable ? true : null;
        return data;
    }

    private static (Island Island, Creature Animal) OneAnimal(NatureCreatures data)
    {
        var island = Make(data);
        island.Run(1);
        return (island, island.Creatures.All[0]);
    }

    [Fact]
    public void FeedingMakesATameableSpeciesTrustingAndTheAnimalFedLastIsKept()
    {
        var (island, deer) = OneAnimal(Tameable());
        for (var i = 1; i <= 5; i++)
        {
            island.Creatures.Fed(Friend, deer.Id);
            Assert.Equal(i * 100, island.Creatures.TrustOf(Friend, "deer_test"));
            Assert.False(island.Creatures.TameFor(Friend, "deer_test"));
            Assert.Null(island.Creatures.Find(deer.Id)!.KeptBy);
        }

        island.Creatures.Fed(Friend, deer.Id);
        Assert.True(island.Creatures.TameFor(Friend, "deer_test"));
        Assert.Equal(Friend, island.Creatures.Find(deer.Id)!.KeptBy);
        for (var i = 0; i < 10; i++)
        {
            island.Creatures.Fed(Friend, deer.Id);
        }

        Assert.Equal(1000, island.Creatures.TrustOf(Friend, "deer_test")); // never more than all
    }

    [Fact]
    public void AWildSpeciesStaysWildWhateverItIsFed()
    {
        var (island, deer) = OneAnimal(Tameable(tameable: false));
        for (var i = 0; i < 20; i++)
        {
            island.Creatures.Fed(Friend, deer.Id);
        }

        Assert.Equal(0, island.Creatures.TrustOf(Friend, "deer_test"));
        Assert.Null(island.Creatures.Find(deer.Id)!.KeptBy);
        Assert.False(island.Creatures.HasState && island.Creatures.Capture().Trust is not null);
    }

    [Fact]
    public void ATameAnimalDoesNotMoveAwayFromItsFriendButStillFromSomeoneElse()
    {
        foreach (var (who, expectAway) in new[] { (Friend, false), ("inh-000002", true) })
        {
            var (island, deer) = OneAnimal(Tameable());
            for (var i = 0; i < 6; i++)
            {
                island.Creatures.Fed(Friend, deer.Id);
            }

            var at = island.Creatures.PositionOf(deer);
            var near = new Position(at.X + 2, at.Z);
            island.Watchers[0] = new Watcher(near, 30, who);
            island.Run(12);
            var after = island.Creatures.Find(deer.Id)!;
            var moved = Distance(island.Creatures.PositionOf(after), near) - Distance(at, near);
            Assert.True(expectAway ? moved > 2 : moved <= 0.01, $"{who}: moved {moved:0.0} m");
        }
    }

    [Fact]
    public void AKeptAnimalNoLongerGoesForTheStockOnlyAtTheEndOfItsLife()
    {
        var (island, deer) = OneAnimal(Tameable(shyCm: 0));
        for (var i = 0; i < 6; i++)
        {
            island.Creatures.Fed(Friend, deer.Id);
        }

        // The stock falls to nothing and the friend walks far away: a representative would go, a kept animal stays.
        island.Stock = 0;
        island.Watchers[0] = new Watcher(new Position(5, 5), 1, Friend);
        island.Run(40);
        Assert.NotNull(island.Creatures.Find(deer.Id));

        // At the end of its life it goes - unseen, like every animal, and without an event.
        var lived = deer.LifespanTicks - CreatureSystem.AgeTicks(deer, island.World.Tick);
        island.Run(lived + 20);
        Assert.Null(island.Creatures.Find(deer.Id));
    }

    [Fact]
    public void TrustFadesDayByDayAndUnderTheThresholdTheAnimalIsFreeAgain()
    {
        var (island, deer) = OneAnimal(Tameable(shyCm: 0));
        for (var i = 0; i < 6; i++)
        {
            island.Creatures.Fed(Friend, deer.Id);
        }

        island.Watchers[0] = new Watcher(island.Creatures.PositionOf(deer), 30, Friend); // seen, so it does not go
        island.Run(island.World.Calendar.TicksPerDay + 1);
        Assert.Equal(590, island.Creatures.TrustOf(Friend, "deer_test"));
        Assert.False(island.Creatures.TameFor(Friend, "deer_test"));
        Assert.Null(island.Creatures.Find(deer.Id)?.KeptBy);
    }

    [Fact]
    public void AnAnimalThatTrustsEnoughFollowsItsFriendInSmallSteps()
    {
        var (island, deer) = OneAnimal(Tameable(shyCm: 0));
        for (var i = 0; i < 8; i++)
        {
            island.Creatures.Fed(Friend, deer.Id);
        }

        var at = island.Creatures.PositionOf(deer);
        var away = new Position(at.X + 12, at.Z);
        island.Watchers[0] = new Watcher(away, 40, Friend);
        island.Run(30);
        var now = island.Creatures.PositionOf(island.Creatures.Find(deer.Id)!);
        Assert.True(Distance(now, away) < Distance(at, away) - 3, $"it came closer ({Distance(at, away):0.0} -> {Distance(now, away):0.0} m)");
    }

    [Fact]
    public void TrustAndKeptAnimalsAreSavedAndHashedAndAWorldWithoutThemKeepsItsHash()
    {
        var (island, deer) = OneAnimal(Tameable(shyCm: 0));
        var plain = island.World.StateHash();
        for (var i = 0; i < 6; i++)
        {
            island.Creatures.Fed(Friend, deer.Id);
        }

        Assert.NotEqual(plain, island.World.StateHash());
        var copy = Make(Tameable(shyCm: 0));
        copy.Run(1);
        copy.Creatures.Restore(island.Creatures.Capture());
        Assert.Equal(island.Creatures.All, copy.Creatures.All);
        Assert.Equal(600, copy.Creatures.TrustOf(Friend, "deer_test"));
        Assert.Equal(Friend, copy.Creatures.Find(deer.Id)!.KeptBy);

        var json = System.Text.Json.JsonSerializer.Serialize(island.Creatures.Capture());
        var back = System.Text.Json.JsonSerializer.Deserialize<CreatureState>(json)!;
        Assert.Equal(Friend, back.Creatures.Single(c => c.Id == deer.Id).KeptBy);
        Assert.Single(back.Trust!);
    }

    // ------------------------------------------------------------------ A2806 PR3: kept_max and products

    private static Creature Deer(int number, int x, int z) => new($"cre-{number:000000}", "deer_test", x, z, 0, 0, 0, 100_000_000, false);

    [Fact]
    public void AnInhabitantKeepsAtMostKeptMaxAnimalsOfASpeciesTheTrustStillGrows()
    {
        var island = Make(Tameable(shyCm: 0));
        island.Creatures.Restore(new CreatureState([.. Enumerable.Range(1, 5).Select(n => Deer(n, 28 + n, 30))], 6));
        for (var i = 0; i < 6; i++)
        {
            island.Creatures.Fed(Friend, "cre-000001");
        }

        foreach (var other in new[] { "cre-000002", "cre-000003", "cre-000004", "cre-000005" })
        {
            island.Creatures.Fed(Friend, other);
        }

        Assert.Equal(["cre-000001", "cre-000002", "cre-000003"], island.Creatures.All.Where(c => c.KeptBy == Friend).Select(c => c.Id));
        Assert.Equal(1000, island.Creatures.TrustOf(Friend, "deer_test"));
        for (var i = 0; i < 6; i++)
        {
            island.Creatures.Fed("inh-000002", "cre-000004"); // someone else may still keep the free ones
        }

        Assert.Equal("inh-000002", island.Creatures.Find("cre-000004")!.KeptBy);
    }

    private static NatureCreatures Producing(params CreatureProduct[] products)
    {
        var data = Tameable(shyCm: 0);
        data.Species.First().Produces = [.. products];
        data.ProductNearCm = 1000;
        return data;
    }

    private static (Island Island, List<(string Type, Position At)> Laid) WithProducts(NatureCreatures data, Func<string, Position, double, bool>? near = null)
    {
        var island = Make(data);
        island.Creatures.Restore(new CreatureState([Deer(1, 30, 30)], 2));
        island.Stock = 0; // no other animal appears; this one stays, it is seen
        island.Watchers[0] = new Watcher(island.Creatures.PositionOf(island.Creatures.All[0]), 30, Friend);
        var laid = new List<(string Type, Position At)>();
        island.Creatures.LayProduct = (type, at) =>
        {
            laid.Add((type, at));
            return $"obj-{laid.Count:000000}";
        };
        island.Creatures.ProductNear = near ?? ((type, at, radius) => laid.Any(l => l.Type == type && Distance(l.At, at) <= radius));
        return (island, laid);
    }

    [Fact]
    public void AnAnimalLaysItsProductBesideItselfEveryIntervalButNotOnTopOfAnother()
    {
        var egg = new CreatureProduct { Type = "egg", EveryHours = 1, Via = CreatureSystem.SelfVia };
        var (island, laid) = WithProducts(Producing(egg), near: (_, _, _) => false);
        island.Run(9); // the first batch starts the clock - nothing at once
        Assert.Empty(laid);
        island.Run(60 * 3 + 10);
        Assert.InRange(laid.Count, 2, 3);
        Assert.All(laid, l => Assert.True(Distance(l.At, island.Creatures.PositionOf(island.Creatures.All[0])) < 3));

        // With one lying near, it lays no second (calm world: no pile of dung).
        var (calm, calmLaid) = WithProducts(Producing(egg));
        calm.Run(60 * 5);
        Assert.Single(calmLaid);
    }

    [Fact]
    public void MilkComesOnlyByCollectFromAnAnimalTameForTheOneWithAContainerInTheHand()
    {
        var milk = new CreatureProduct { Type = "milk", EveryHours = 24, Via = "collect", TameOnly = true, NeedsHeld = "container" };
        var (island, laid) = WithProducts(Producing(milk));
        static bool Container(string p) => p == "container";
        static bool Empty(string p) => false;
        island.Run(10);
        island.Run(24 * 60 + 10);
        Assert.Empty(laid); // never by itself
        Assert.False(island.Creatures.Accepts("collect", Friend, "cre-000001", Container)); // ready, but not tame for the friend
        for (var i = 0; i < 6; i++)
        {
            island.Creatures.Fed(Friend, "cre-000001");
        }

        Assert.False(island.Creatures.Accepts("collect", Friend, "cre-000001", Empty)); // nothing to take it into
        Assert.False(island.Creatures.Accepts("collect", "inh-000002", "cre-000001", Container)); // not tame for another
        Assert.True(island.Creatures.Accepts("collect", Friend, "cre-000001", Container));
        Assert.True(island.Creatures.Accepts("feed", "inh-000002", "cre-000001", Empty)); // feeding is always taken
        Assert.Null(island.Creatures.Acted("collect", Friend, "cre-000001", Empty));
        Assert.Equal("milk", island.Creatures.Acted("collect", Friend, "cre-000001", Container));
        Assert.False(island.Creatures.Accepts("collect", Friend, "cre-000001", Container)); // the next only after the interval
        Assert.Null(island.Creatures.Acted("collect", Friend, "cre-000001", Container));
    }

    [Fact]
    public void ProductClocksAreSavedAndHashedAndGoWithTheAnimal()
    {
        var milk = new CreatureProduct { Type = "milk", EveryHours = 24, Via = "collect" };
        var (island, _) = WithProducts(Producing(milk));
        var before = island.World.StateHash();
        island.Run(10);
        Assert.NotEqual(before, island.World.StateHash());
        var saved = island.Creatures.Capture();
        Assert.Equal(("cre-000001", "milk"), saved.Products!.Select(p => (p.CreatureId, p.Type)).Single());
        var copy = Make(Producing(milk));
        copy.Creatures.Restore(saved);
        Assert.Equal(saved.Products, copy.Creatures.Capture().Products);
        var json = System.Text.Json.JsonSerializer.Deserialize<CreatureState>(System.Text.Json.JsonSerializer.Serialize(saved))!;
        Assert.Equal(saved.Products, json.Products);
    }

    [Fact]
    public void ProductsNameKnownTypesActionsAimedAtAnimalsAndProperties()
    {
        var data = Producing(
            new CreatureProduct { Type = "pebble_of_gold", EveryHours = 1, Via = CreatureSystem.SelfVia },
            new CreatureProduct { Type = "milk", EveryHours = 1, Via = "eat" },
            new CreatureProduct { Type = "egg", EveryHours = 1, Via = CreatureSystem.SelfVia, NeedsHeld = "container" });
        data.Taming!.ByAction = "pick_up";
        var words = new ContentSet.CreatureWords(
            new HashSet<string>(["milk", "egg"], StringComparer.Ordinal), new HashSet<string>(["feed", "collect"], StringComparer.Ordinal), new HashSet<string>(["container"], StringComparer.Ordinal));
        var problems = ContentSet.ProductProblems(data, words).ToList();
        Assert.Contains("taming by 'pick_up', which is no action aimed at an animal", problems);
        Assert.Contains("species 'deer_test' produces unknown object type 'pebble_of_gold'", problems);
        Assert.Contains("species 'deer_test' gives 'milk' via 'eat', which is neither 'self' nor an action aimed at an animal", problems);
        Assert.Contains("species 'deer_test' gives 'egg' needing held 'container' (unknown property, or laid by itself)", problems);
        Assert.Empty(ContentSet.ProductProblems(Content.Value.Creatures!, new ContentSet.CreatureWords(
            Content.Value.Objects.TypeIds.ToHashSet(StringComparer.Ordinal), new HashSet<string>(["feed", "collect"], StringComparer.Ordinal), Content.Value.Objects.PropertyVocabulary)));
    }

    [Fact]
    public void TheFarmAnimalsAreTameableGiveWithoutHarmAndMilkOnlyByCollectIntoAContainer()
    {
        // A2806 PR3b (B2536, GWTL #51775): hen, goat, sheep, pig, cow and horse - each tameable; eggs, wool and dung they lay
        // themselves, milk only to someone they are tame for, with a container in the hand. Nothing that harms an animal.
        var farm = Content.Value.Creatures!.Species.Where(s => s.Tameable == true).ToList();
        Assert.Equal(["chicken", "cow", "goat", "horse", "pig", "sheep"], farm.Select(s => s.Id).Order(StringComparer.Ordinal));
        var products = farm.SelectMany(s => (s.Produces ?? []).Select(p => (s.Id, p))).ToList();
        Assert.Equal(["dung", "egg", "milk", "wool"], products.Select(p => p.p.Type).Distinct().Order(StringComparer.Ordinal));
        Assert.All(products.Where(p => p.p.Type == "milk"), p => Assert.Equal(("collect", true, "container"), (p.p.Via, p.p.TameOnly, p.p.NeedsHeld)));
        Assert.All(products.Where(p => p.p.Type != "milk"), p => Assert.Equal(CreatureSystem.SelfVia, p.p.Via));
        Assert.All(products.Where(p => p.p.Via == CreatureSystem.SelfVia), p => Assert.True(p.p.LiesHours > p.p.EveryHours)); // laid things have an end
        Assert.Equal(["cow", "goat"], products.Where(p => p.p.Type == "milk").Select(p => p.Id).Order(StringComparer.Ordinal));
    }

    // ------------------------------------------------------------------ A2806 PR3b review GWTL #51932: laid things end

    [Fact]
    public void ALaidProductNobodyTookGoesQuietlyAfterItsTimeAndNothingIsLaidOutOfSeason()
    {
        var egg = new CreatureProduct { Type = "egg", EveryHours = 1, Via = CreatureSystem.SelfVia, LiesHours = 2 };
        var (island, laid) = WithProducts(Producing(egg), near: (_, _, _) => false);
        var cleared = new List<string>();
        island.Creatures.ClearProduct = (id, at) =>
        {
            cleared.Add(id);
            return true;
        };
        island.Run(10 + (60 * 4));
        Assert.True(laid.Count >= 3);
        Assert.Contains("obj-000001", cleared); // two hours after it was laid
        Assert.DoesNotContain($"obj-{laid.Count:000000}", cleared); // the newest still lies
        Assert.Equal(laid.Count - cleared.Count, island.Creatures.Capture().Laid!.Count);

        var (winter, winterLaid) = WithProducts(Producing(egg), near: (_, _, _) => false);
        winter.Creatures.InSeason = (type, season) => false; // its growth group is 0 now: no eggs
        winter.Run(60 * 5);
        Assert.Empty(winterLaid);
    }

    [Fact]
    public void InThirtyDaysWithAnimalsNearTheInhabitantTheirLaidThingsStayUnderABound()
    {
        // Several animals lay dung every 12 h beside themselves; untaken it goes after 120 h. Whatever they do in 30 days, the
        // number lying stays under animals x (120 / 12 + 1) and does not grow from the tenth day on (GWTL #51932, B2472).
        var dung = new CreatureProduct { Type = "dung", EveryHours = 12, Via = CreatureSystem.SelfVia, LiesHours = 120 };
        var data = Producing(dung);
        data.ProductNearCm = 0; // no help from the near limit - only the end counts here
        var island = Make(data);
        var lying = new Dictionary<string, Position>(StringComparer.Ordinal);
        var number = 0;
        island.Creatures.LayProduct = (type, at) =>
        {
            var id = $"obj-{++number:000000}";
            lying[id] = at;
            return id;
        };
        island.Creatures.ClearProduct = (id, at) => lying.Remove(id);
        var day = island.World.Calendar.TicksPerDay;
        island.Run(10 * day);
        var atTen = lying.Count;
        var most = atTen;
        for (var d = 10; d < 30; d++)
        {
            island.Run(day);
            most = Math.Max(most, lying.Count);
        }

        var animals = Math.Max(1, island.Creatures.All.Count);
        Assert.True(number > lying.Count, "some were laid and went");
        Assert.InRange(most, 0, data.MaxTotal * ((120 / 12) + 1));
        Assert.InRange(lying.Count, 0, Math.Max(atTen * 2, animals * ((120 / 12) + 1)));
    }
}
