using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Family;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;
using GlassWorld.Simulation.View;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1390 PR3b (B9-4 R8): an expectation ends with a birth on its last day at the data's hour - a new inhabitant, newborn,
/// beside a parent; the event born; the parents' last birth; parents, children and siblings in the family view, so the close
/// kin rule holds for the children. The cap does not hold a birth back, only new wishes. Saved and hashed.
/// </summary>
public sealed class BirthTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-birth-" + Guid.NewGuid().ToString("N"));

    public BirthTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void OnTheLastDayAtTheBirthHourANewInhabitantIsBornBesideAParent()
    {
        var (host, a, b) = Partners();
        var born = new List<WorldEvent>();
        host.Inhabitants.Reported += e => born.AddRange(e.Kind == FamilySystem.Born ? [e] : []);
        Expect(host, a, b, dueInTicks: host.World.Calendar.Settings.TicksPerHour);

        var child = BornWithin(host, days: 2);
        Assert.Equal("inh-000003", child.Id);
        Assert.Equal(host.Content.Family!.Child!.BirthHour, host.World.Calendar.At(child.BornTick!.Value).Hour);
        Assert.Empty(host.Family!.Expecting);
        var e = Assert.Single(born);
        Assert.Equal(child.Id, e.InhabitantId);
        Assert.Contains(e.TargetId, new[] { a.Id, b.Id });
        Assert.True(Distance(child.Position, host.Inhabitants.Get(e.TargetId!).Position) < 1, "born beside a parent");

        // The aging gives it the data's first stage (from 0 years; baby and toddler come with PR4); the family view knows its
        // parents, and they it.
        host.World.Step();
        Assert.Equal(host.Content.Aging!.Phases.Single(st => st.FromYears == 0).Id, child.LifeStage);
        var view = host.FamilyView;
        Assert.Equal([a.Id, b.Id], view.FamilyOf(child.Id).Where(t => t.Relation == FamilyTreeView.Parent).Select(t => t.Other).Order(StringComparer.Ordinal));
        Assert.Contains(view.FamilyOf(a.Id), t => t.Relation == FamilyTreeView.Child && t.Other == child.Id);
        Assert.Equal([a.Id, b.Id], view.Tree(child.Id, 1).Single().Parents.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ABirthLaysNoCradleTheNewbornLiesOnTheGroundBesideTheParent()
    {
        // A3213 (F5829 = A, D4694 Nr. 1): nobody made or invented a cradle (B2741) - none is laid at a birth; the start catalog
        // keeps the type only as an old entry for old saves.
        var content = ContentSet.Load(ContentDirectory);
        var catalog = ContractSerializer.Deserialize<ObjectTypes>(File.ReadAllText(Path.Combine(ContentDirectory, "objects", "start-catalog.json")));
        Assert.NotNull(catalog.Types.Single(t => t.Id == "cradle").Legacy);
        var (host, a, b) = Partners();
        var born = new List<WorldEvent>();
        host.Inhabitants.Reported += e => born.AddRange(e.Kind == FamilySystem.Born ? [e] : []);
        Expect(host, a, b, dueInTicks: host.World.Calendar.Settings.TicksPerHour);

        var child = BornWithin(host, days: 2);
        host.World.Step();
        Assert.DoesNotContain(host.Objects.All, o => o.TypeId == "cradle");
        Assert.Null(Assert.Single(born).Detail);
        Assert.Null(Assert.Single(host.Family!.Births).Cradle);
        var shown = host.Snapshot().Inhabitants.Single(i => i.Id == child.Id);
        Assert.Equal("baby", shown.LifeStage);
        Assert.Null(shown.Cradle);
        Assert.True(Distance(child.Position, a.Position) <= content.Family!.Child!.NewbornSearchM!.Value + 1e-6 || Distance(child.Position, b.Position) <= content.Family.Child.NewbornSearchM.Value + 1e-6, "the newborn lies beside a parent");
    }

    [Fact]
    public void AnOldSaveWithACradleStillShowsTheBabyInItOnlyWhileItLiesThere()
    {
        // A3157 (B9 R28, GWTL #52962), A3213: a save from before A3213 names the birth's cradle - the view still says a baby within
        // reach of it lies in it, so old saves show their cradles as before.
        var (host, a, b) = Partners();
        Expect(host, a, b, dueInTicks: host.World.Calendar.Settings.TicksPerHour);
        var child = BornWithin(host, days: 2);
        host.World.Step();
        var cradle = host.Objects.Spawn("cradle", child.Position);
        var family = host.Family!;
        var state = family.Capture();
        family.Restore(state with { Births = [.. state.Births!.Select(x => x.Child == child.Id ? x with { Cradle = cradle.Id } : x)] });
        Assert.Equal("baby", child.LifeStage);

        InhabitantSnapshot Shown() => host.Snapshot().Inhabitants.Single(i => i.Id == child.Id);
        Assert.Equal(cradle.Id, Shown().Cradle);
        Assert.Null(Shown().CarriedBy);
        Assert.All(host.Snapshot().Inhabitants.Where(i => i.Id != child.Id), i => Assert.Null(i.Cradle)); // the parents lie in none

        // Away from it, grown out of the cradle stage, or the cradle gone: in no cradle - the child lies where it is.
        var at = child.Position;
        child.Position = new Position(at.X + 3, at.Z);
        Assert.Null(Shown().Cradle);
        child.Position = at;
        child.LifeStage = "toddler";
        Assert.Null(Shown().Cradle);
        child.LifeStage = "baby";
        Assert.True(host.Objects.Remove(cradle.Id));
        Assert.Null(Shown().Cradle);
        Assert.Null(Shown().CarriedBy);
    }

    [Fact]
    public void TheNewbornLiesBesideTheParentNotOnItsSpot()
    {
        // A3173 (GWTL #53175, GW3 picture D4606): the newborn lay on the parent's spot - in the picture it lay in it. A3213: still
        // beside it without a cradle.
        var beside = ContentSet.Load(ContentDirectory).Family!.Child!.NewbornBesideM!.Value;
        var (host, a, b) = Partners();
        Assert.NotNull(host.Family!.FreeToLie); // the host gives the inhabitants' rule for a free spot
        Assert.NotNull(host.Family.BiomeAt); // and the biome at a spot (no map here: none is known, no spot is preferred)
        var (parent, child) = Birth(host, a, b);
        Assert.Equal(beside, Distance(child, parent), 9);
        Assert.Equal(new Position(parent.X + beside, parent.Z), child); // the first direction: east
    }

    [Fact]
    public void ADirectionAStepMayNotReachIsPassedOverAndWithoutAnyTheNewbornLiesOnTheParentsSpot()
    {
        var beside = ContentSet.Load(ContentDirectory).Family!.Child!.NewbornBesideM!.Value;
        var (host, a, b) = Partners();
        host.Family!.FreeToLie = (from, to) => to.X <= from.X; // east blocked (a rock, say): the next direction, north
        var (parent, child) = Birth(host, a, b);
        Assert.Equal(new Position(parent.X, parent.Z + beside), child);

        var (host2, a2, b2) = Partners();
        host2.Family!.FreeToLie = (_, _) => false; // a raft: nowhere beside
        var (parent2, child2) = Birth(host2, a2, b2);
        Assert.Equal(parent2, child2);
    }

    [Fact]
    public void TheNewbornsSpotIsLookedForInRingsUpToTheSearchDistanceAndKeepsTheParentsShelter()
    {
        // A3185 (GWTL #53705): rings of newborn_beside_m up to newborn_search_m, the eight fixed directions each - no draw.
        var child = ContentSet.Load(ContentDirectory).Family!.Child!;
        var (m, search) = (child.NewbornBesideM!.Value, child.NewbornSearchM!.Value);
        Assert.True(search >= 2 * m, "the data search further than the first ring");
        var (host, _, _) = Partners();
        var family = host.Family!;
        var parent = new Position(5, 5);

        // The first ring is taken (rock all round): the second ring, east.
        family.FreeToLie = (from, to) => Distance(from, to) > m + 1e-6;
        Assert.Equal(new Position(5 + (2 * m), 5), family.NewbornSpot(parent, m, search));

        // GWTL #54248: the parent's own spot only when nothing is free within the whole search - the third ring (still within
        // newborn_search_m) is taken before it.
        Assert.True(3 * m <= search + 1e-9, "three rings lie within the search");
        family.FreeToLie = (from, to) => Distance(from, to) > (2 * m) + 1e-6;
        Assert.Equal(new Position(5 + (3 * m), 5), family.NewbornSpot(parent, m, search));

        // A sheltered parent: the first free spot that is sheltered too (north), not the first free one (east).
        family.FreeToLie = (_, _) => true;
        family.Sheltered = p => p.X <= 5 + 1e-9;
        Assert.Equal(new Position(5, 5 + m), family.NewbornSpot(parent, m, search));

        // Free spots, none of them sheltered: the first free one; nothing free within the search: the parent's spot.
        family.Sheltered = p => p == parent;
        Assert.Equal(new Position(5 + m, 5), family.NewbornSpot(parent, m, search));
        family.FreeToLie = (from, to) => Distance(from, to) > search + 1e-6;
        Assert.Equal(parent, family.NewbornSpot(parent, m, search));

        // Without a search distance only the first ring (as A3173).
        family.FreeToLie = (from, to) => Distance(from, to) > m + 1e-6;
        Assert.Equal(parent, family.NewbornSpot(parent, m, null));
    }

    [Fact]
    public void TheNewbornNeverLiesInWaterAndAParentInTheWaterLooksFurtherForADrySpot()
    {
        // A3213 (GWTL #54822): in L11831 a newborn lay in the shallow sea - free to lie on is not dry.
        var data = ContentSet.Load(ContentDirectory).Family!.Child!;
        var (m, search, far) = (data.NewbornBesideM!.Value, data.NewbornSearchM!.Value, data.NewbornDrySearchM!.Value);
        Assert.True(far > search, "the data look further for a dry spot than for a spot beside the parent");
        var (host, _, _) = Partners();
        var family = host.Family!;
        var parent = new Position(5, 5);
        family.FreeToLie = (_, _) => true;

        // Water to the east of x = 5.5: the first dry direction (north), not the first free one (east).
        family.Dry = p => p.X <= 5.5;
        Assert.Equal(new Position(5, 5 + m), family.NewbornSpot(parent, m, search, null, far));

        // The parent stands in the sea, the beach begins 10 m to the west: past the search, the first dry ring there.
        family.Dry = p => p.X <= -5 + 1e-9;
        var spot = family.NewbornSpot(parent, m, search, null, far);
        Assert.True(family.Dry(spot), $"dry: {spot}");
        Assert.True(Distance(spot, parent) > search, "found beyond the search");
        Assert.Equal(new Position(5 - (Math.Ceiling(10 / m - 1e-9) * m), 5), spot);

        // No dry ground within the dry search (a raft out at sea): the parent's spot, as before.
        family.Dry = p => p.X < -100;
        Assert.Equal(parent, family.NewbornSpot(parent, m, search, null, far));
    }

    [Fact]
    public void TheNewbornLiesOnSoftGroundWhenThereIsSomeButTheShelterComesFirst()
    {
        // A3213 (F5829 = A): no cradle - the newborn lies on the ground; grass is preferred (data newborn_prefer_biomes).
        var data = ContentSet.Load(ContentDirectory).Family!.Child!;
        var (m, search, prefer) = (data.NewbornBesideM!.Value, data.NewbornSearchM!.Value, data.NewbornPreferBiomes!);
        Assert.Contains("meadow", prefer);
        var (host, _, _) = Partners();
        var family = host.Family!;
        var parent = new Position(5, 5);
        family.FreeToLie = (_, _) => true;

        // Grass only to the north: north, not the first direction (east).
        family.BiomeAt = p => p.Z > 5 + 1e-9 ? "meadow" : "rocks_hills";
        Assert.Equal(new Position(5, 5 + m), family.NewbornSpot(parent, m, search, prefer));

        // Grass only in the second ring: the first ring is passed over for it.
        family.BiomeAt = p => Distance(p, parent) > m + 1e-6 ? "meadow" : "beach_sea";
        Assert.Equal(new Position(5 + (2 * m), 5), family.NewbornSpot(parent, m, search, prefer));

        // No grass anywhere: the first free spot, as without a preference.
        family.BiomeAt = _ => "rocks_hills";
        Assert.Equal(new Position(5 + m, 5), family.NewbornSpot(parent, m, search, prefer));

        // A sheltered parent: a sheltered spot beats grass outside (west sheltered, grass to the north).
        family.Sheltered = p => p.X <= 5 + 1e-9 && p.Z <= 5 + 1e-9;
        family.BiomeAt = p => p.Z > 5 + 1e-9 ? "meadow" : "rocks_hills";
        Assert.Equal(new Position(5 - m, 5), family.NewbornSpot(parent, m, search, prefer));
    }

    [Fact]
    public void AtARockNicheTheCradleLiesInFrontOfItOutOfTheRockAndStillSheltered()
    {
        // A3185 (GW3 #53656): a parent in a narrow rock niche (within its clearance) - the cradle lay in the rock. Every niche of
        // the island, the parent on each standable spot within its clearance: the cradle lies free, reachable and sheltered.
        var child = ContentSet.Load(ContentDirectory).Family!.Child!;
        var (m, search) = (child.NewbornBesideM!.Value, child.NewbornSearchM!.Value);
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 7, new SilentPort(), "de", "start_island");
        var map = host.Map!;
        var body = host.Body!;
        var family = host.Family!;
        var niches = host.Objects.All.Where(o => o.TypeId == "rock_niche").ToList();
        Assert.NotEmpty(niches);

        var cases = 0;
        var oldInRock = 0;
        foreach (var niche in niches)
        {
            for (var dx = -1.5; dx <= 1.5; dx += 0.25)
            {
                for (var dz = -1.5; dz <= 1.5; dz += 0.25)
                {
                    var parent = new Position(niche.Position.X + dx, niche.Position.Z + dz);
                    if (map.Clear(parent) || !map.Standable(parent) || !body.Sheltered(parent))
                    {
                        continue; // only a parent within a clearance, on ground one can stand on, under the shelter
                    }

                    cases++;
                    var spot = family.NewbornSpot(parent, m, search, child.NewbornPreferBiomes);
                    Assert.True(spot != parent && map.Clear(spot) && map.Standable(spot) && map.Connected(parent, spot), $"niche {niche.Id}, parent {parent}: cradle {spot}");
                    Assert.True(body.Sheltered(spot), $"niche {niche.Id}, parent {parent}: cradle {spot} not sheltered");

                    // The rule before (A3173): the first of eight a step may reach, else the parent's spot - in the rock.
                    var before = Around(m).Select(d => new Position(parent.X + d.X, parent.Z + d.Z)).FirstOrDefault(s => host.Inhabitants.CanStep(parent, s), parent);
                    oldInRock += map.Clear(before) ? 0 : 1;
                }
            }
        }

        Assert.True(cases > 0, "a parent within a niche's clearance");
        Assert.True(oldInRock > 0, "the rule before laid the cradle in the rock somewhere");
    }

    private static IEnumerable<(double X, double Z)> Around(double m)
    {
        var d = Math.Sqrt(0.5) * m;
        return [(m, 0), (0, m), (-m, 0), (0, -m), (d, d), (-d, d), (-d, -d), (d, -d)];
    }

    // A birth: where the cradle, the parent beside it (at the birth) and the newborn lie.
    private static (Position Parent, Position Child) Birth(SimulationHost host, Inhabitant a, Inhabitant b)
    {
        Position? parent = null;
        Position? child = null;
        host.Inhabitants.Reported += e =>
        {
            if (e.Kind == FamilySystem.Born && parent is null)
            {
                parent = host.Inhabitants.Get(e.TargetId!).Position;
                child = host.Inhabitants.Get(e.InhabitantId).Position; // where it was born (before it is ever moved)
            }
        };
        Expect(host, a, b, dueInTicks: host.World.Calendar.Settings.TicksPerHour);
        BornWithin(host, days: 2);
        return (parent!.Value, child!.Value);
    }

    [Fact]
    public void AfterABirthNoNewWishBeforeTheDaysBetweenBirthsAndTheChildIsCloseKin()
    {
        var (host, a, b) = Partners();
        Expect(host, a, b, dueInTicks: host.World.Calendar.Settings.TicksPerHour);
        var child = BornWithin(host, days: 2);
        Assert.False(host.Family!.MayWishChild(a, b, host.World.Tick));
        Assert.True(host.Family.MayWishChild(a, b, host.World.Tick + ((long)host.Content.Family!.Child!.MinDaysBetweenBirths * host.World.Calendar.TicksPerDay)));

        // Grown up one day, the child is still close kin of its parents: no romantic action between them, ever.
        child.LifeStage = "adult";
        Assert.Equal(ReplayNotes.CloseKin, host.Decisions.Refusal!(child, FamilySystem.Propose, a));
    }

    [Fact]
    public void TwoChildrenOfThePairAreSiblings()
    {
        var (host, a, b) = Partners();
        Expect(host, a, b, dueInTicks: host.World.Calendar.Settings.TicksPerHour);
        var first = BornWithin(host, days: 2);
        Expect(host, a, b, dueInTicks: host.World.Calendar.Settings.TicksPerHour);
        var second = BornWithin(host, days: 2);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Contains(host.FamilyView.FamilyOf(first.Id), t => t.Relation == FamilyTreeView.Sibling && t.Other == second.Id);
        Assert.Contains(host.FamilyView.FamilyOf(second.Id), t => t.Relation == FamilyTreeView.Sibling && t.Other == first.Id);
    }

    [Fact]
    public void TheCapReachedDuringAnExpectationHoldsBackNoBirthOnlyNewWishes()
    {
        var (host, a, b) = Partners();
        var population = host.Content.Population!;
        population.Cap = host.Inhabitants.All.Count();
        Expect(host, a, b, dueInTicks: host.World.Calendar.Settings.TicksPerHour);

        var child = BornWithin(host, days: 2);
        Assert.Equal(3, host.Inhabitants.All.Count());
        Assert.NotNull(child.BornTick);
        Assert.False(host.Family!.MayWishChild(a, b, host.World.Tick + ((long)host.Content.Family!.Child!.MinDaysBetweenBirths * host.World.Calendar.TicksPerDay)));
        Assert.False(host.Decisions.ActionAllowed!(a, FamilySystem.Wish));
    }

    [Fact]
    public void ABirthIsSavedAndHashed()
    {
        var (host, a, b) = Partners();
        Expect(host, a, b, dueInTicks: host.World.Calendar.Settings.TicksPerHour);
        var child = BornWithin(host, days: 2);
        host.World.Step();

        var path = Path.Combine(_directory, "birth.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
        Assert.Equal(host.Family!.Births, loaded.Family!.Births);
        Assert.Null(Assert.Single(loaded.Family.Births).Cradle); // A3213: no cradle at a birth
        Assert.Equal(child.BornTick, loaded.Inhabitants.Get(child.Id).BornTick);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());

        // A3157/A3213: an old save names the birth's cradle - it is kept through saving and loading, and hashed.
        var cradle = host.Objects.Spawn("cradle", child.Position);
        var state = host.Family.Capture();
        host.Family.Restore(state with { Births = [.. state.Births!.Select(x => x with { Cradle = cradle.Id })] });
        var hashed = host.World.StateHash();
        Assert.NotEqual(loaded.World.StateHash(), hashed);
        var oldPath = Path.Combine(_directory, "birth-old.db");
        SaveGameStore.Save(oldPath, StateCodec.Capture(host));
        var old = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new MockDecisionPort(), "de"), SaveGameStore.Load(oldPath));
        Assert.Equal(cradle.Id, Assert.Single(old.Family!.Births).Cradle);
        Assert.Equal(hashed, old.World.StateHash());
    }

    [Fact]
    public void WhenTheHighestIdIsGoneTheNextChildStillGetsANewId()
    {
        // Review GWTL #51284: an inhabitant that goes (death comes with A1392) takes its id along - never given again.
        var (host, a, b) = Partners();
        Expect(host, a, b, dueInTicks: host.World.Calendar.Settings.TicksPerHour);
        var first = BornWithin(host, days: 2);
        Assert.Equal("inh-000003", first.Id);

        // A world where the first child is no more (a save without it): the family still knows it was born.
        host.World.Step();
        var state = StateCodec.Capture(host);
        state = state with { Inhabitants = [.. state.Inhabitants.Where(i => i.Id != first.Id)] };
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new SilentPort(), "de"), state);
        Assert.False(loaded.Inhabitants.TryGet(first.Id, out _));

        var (la, lb) = (loaded.Inhabitants.Get(a.Id), loaded.Inhabitants.Get(b.Id));
        Expect(loaded, la, lb, dueInTicks: loaded.World.Calendar.Settings.TicksPerHour);
        var second = BornWithin(loaded, days: 2);
        Assert.Equal("inh-000004", second.Id);
    }

    private static void Expect(SimulationHost host, Inhabitant a, Inhabitant b, long dueInTicks)
    {
        var state = host.Family!.Capture();
        var (x, y) = string.CompareOrdinal(a.Id, b.Id) <= 0 ? (a.Id, b.Id) : (b.Id, a.Id);
        host.Family.Restore(state with { Expecting = [.. state.Expecting ?? [], new SavedExpecting(x, y, host.World.Tick, host.World.Tick + dueInTicks)] });
    }

    private static Inhabitant BornWithin(SimulationHost host, int days)
    {
        var before = host.Inhabitants.All.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        for (var t = 0; t < days * host.World.Calendar.TicksPerDay; t++)
        {
            host.World.Step();
            if (host.Inhabitants.All.FirstOrDefault(i => !before.Contains(i.Id)) is { } child)
            {
                return child;
            }
        }

        throw new InvalidOperationException("no child was born");
    }

    // Two adult partners 3 m apart, with a decider that never answers.
    private static (SimulationHost Host, Inhabitant A, Inhabitant B) Partners()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 5, new SilentPort(), "de");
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
        TestData.Acquaint(a, b);
        a.Partners.Add(b.Id);
        b.Partners.Add(a.Id);
        return (host, a, b);
    }

    private static double Distance(Position p, Position q) => Math.Sqrt(((p.X - q.X) * (p.X - q.X)) + ((p.Z - q.Z) * (p.Z - q.Z)));

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
