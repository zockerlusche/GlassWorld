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
    public void ABirthLaysTheCradleOfTheDataBesideTheNewborn()
    {
        // A3099: the shipped data name the cradle (start catalog type 'cradle'); it lies where the child is born.
        Assert.Equal("cradle", ContentSet.Load(ContentDirectory).Family!.Child!.CradleType);
        var (host, a, b) = Partners();
        Assert.DoesNotContain(host.Objects.All, o => o.TypeId == "cradle");
        Expect(host, a, b, dueInTicks: host.World.Calendar.Settings.TicksPerHour);

        var child = BornWithin(host, days: 2);
        var cradle = Assert.Single(host.Objects.All, o => o.TypeId == "cradle");
        Assert.True(Distance(cradle.Position, child.Position) < 1, "the cradle lies beside the newborn");
    }

    [Fact]
    public void TheBirthNamesItsCradleAndTheViewSaysTheBabyLiesInItOnlyWhileItDoes()
    {
        // A3157 (B9 R28, GWTL #52962): born names the cradle (Detail), the view says a baby within reach of its cradle lies in it.
        var (host, a, b) = Partners();
        var born = new List<WorldEvent>();
        host.Inhabitants.Reported += e => born.AddRange(e.Kind == FamilySystem.Born ? [e] : []);
        Expect(host, a, b, dueInTicks: host.World.Calendar.Settings.TicksPerHour);
        var child = BornWithin(host, days: 2);
        host.World.Step();
        var cradle = Assert.Single(host.Objects.All, o => o.TypeId == "cradle");
        Assert.Equal(cradle.Id, Assert.Single(born).Detail);
        Assert.Equal(cradle.Id, Assert.Single(host.Family!.Births).Cradle);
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
    public void TheCradleLiesBesideTheParentNotOnItsSpotAndTheNewbornInIt()
    {
        // A3173 (GWTL #53175, GW3 picture D4606): the cradle lay on the parent's spot - in the picture it stood in it.
        var beside = ContentSet.Load(ContentDirectory).Family!.Child!.CradleBesideM!.Value;
        var (host, a, b) = Partners();
        Assert.NotNull(host.Family!.CanStep); // the host gives the inhabitants' step rule
        var (cradle, parent, child) = Birth(host, a, b);
        Assert.Equal(beside, Distance(cradle, parent), 9);
        Assert.Equal(new Position(parent.X + beside, parent.Z), cradle); // the first direction: east
        Assert.Equal(cradle, child); // the newborn lies in its cradle
        host.World.Step(); // the aging gives the newborn its stage (baby), so the view says it lies in the cradle
        var born = host.Family.Births[^1];
        Assert.Equal(born.Cradle, host.Snapshot().Inhabitants.Single(i => i.Id == born.Child).Cradle);
    }

    [Fact]
    public void ADirectionAStepMayNotReachIsPassedOverAndWithoutAnyTheCradleLiesOnTheParentsSpot()
    {
        var beside = ContentSet.Load(ContentDirectory).Family!.Child!.CradleBesideM!.Value;
        var (host, a, b) = Partners();
        host.Family!.CanStep = (from, to) => to.X <= from.X; // east blocked (a rock, say): the next direction, north
        var (cradle, parent, child) = Birth(host, a, b);
        Assert.Equal(new Position(parent.X, parent.Z + beside), cradle);
        Assert.Equal(cradle, child);

        var (host2, a2, b2) = Partners();
        host2.Family!.CanStep = (_, _) => false; // a narrow niche: nowhere beside
        var (cradle2, parent2, child2) = Birth(host2, a2, b2);
        Assert.Equal(parent2, cradle2);
        Assert.Equal(parent2, child2);
    }

    // A birth: where the cradle, the parent beside it (at the birth) and the newborn lie.
    private static (Position Cradle, Position Parent, Position Child) Birth(SimulationHost host, Inhabitant a, Inhabitant b)
    {
        Position? parent = null;
        host.Inhabitants.Reported += e => parent ??= e.Kind == FamilySystem.Born ? host.Inhabitants.Get(e.TargetId!).Position : null;
        Expect(host, a, b, dueInTicks: host.World.Calendar.Settings.TicksPerHour);
        var child = BornWithin(host, days: 2);
        var births = host.Family!.Births;
        var cradle = host.Objects.All.Single(o => o.Id == births[^1].Cradle);
        return (cradle.Position, parent!.Value, child.Position);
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
        Assert.NotNull(Assert.Single(loaded.Family.Births).Cradle); // A3157
        Assert.Equal(child.BornTick, loaded.Inhabitants.Get(child.Id).BornTick);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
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
