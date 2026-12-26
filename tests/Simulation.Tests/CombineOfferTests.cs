using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3272 (GWTL #56186, D4787): what the core offers to put together. Under a fruit tree the nearest partner of an apple was an
/// apple (53 % of the offers in the probe L12269 were fruit with fruit): now one partner per kind, the kinds the inhabitant
/// itself tried in vain behind the untried, the rest mixed from the question's seed - never by distance between kinds,
/// never by whether a rule fits (R39), never by use. What it carries comes along, so it is a partner wherever the subject lies.
/// </summary>
public sealed class CombineOfferTests
{
    private const string Combine = "combine";
    private const string Actor = "inh-000001";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));
    private static readonly string[] Kinds = ["apple", "blue_berry", "red_berry", "flint", "pyrite", "dry_grass", "dry_wood"];

    [Fact]
    public void EachKindIsOfferedOnceWithItsNearestPieceAndTheSubjectsOwnKindToo()
    {
        var (host, _) = World();
        var pyrite = host.Objects.Spawn("pyrite", new Position(1, 0));
        var nearApple = host.Objects.Spawn("apple", new Position(1.3, 0));
        host.Objects.Spawn("apple", new Position(1.5, 0));
        host.Objects.Spawn("apple", new Position(1.7, 0));
        var flint = host.Objects.Spawn("flint", new Position(2, 0));
        var otherPyrite = host.Objects.Spawn("pyrite", new Position(1.8, 0));

        var pairs = host.Decisions.PairsFor(Combine, host.Inhabitants.Get(Actor), pyrite, 1, host.World.Tick);
        Assert.All(pairs, p => Assert.Equal(pyrite.Id, p.Subject));
        string[] expected = [flint.Id, nearApple.Id, otherPyrite.Id];
        Assert.Equal(expected.Order(StringComparer.Ordinal), pairs.Select(p => p.Partner).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void MoreKindsThanPlacesAreChosenByTheSeedNotByDistance()
    {
        var (host, _) = World();
        var subject = host.Objects.Spawn("dry_wood", new Position(1, 0));
        var kinds = Kinds.Where(k => k != "dry_wood").ToList();
        for (var i = 0; i < kinds.Count; i++)
        {
            host.Objects.Spawn(kinds[i], new Position(1 + (0.25 * (i + 1)), 0));
        }

        var asker = host.Inhabitants.Get(Actor);
        var places = Content.Value.Actions.Timing(Combine).PartnerOptions;
        var chosen = Enumerable.Range(1, 30).Select(seed => KindsOf(host, host.Decisions.PairsFor(Combine, asker, subject, seed, host.World.Tick))).ToList();
        Assert.All(chosen, c => Assert.Equal(places, c.Count));
        Assert.True(chosen.Select(c => string.Join(",", c)).Distinct().Count() > 1, "always the same kinds");

        // The farthest kind comes up too: no cut by distance.
        Assert.Contains(chosen, c => c.Contains(kinds[^1]));

        // The same seed, the same choice.
        Assert.Equal(KindsOf(host, host.Decisions.PairsFor(Combine, asker, subject, 7, host.World.Tick)), KindsOf(host, host.Decisions.PairsFor(Combine, asker, subject, 7, host.World.Tick)));
    }

    [Fact]
    public void KindsTriedInVainComeBehindTheUntriedButAreNotTakenAway()
    {
        var (host, _) = World();
        var subject = host.Objects.Spawn("dry_wood", new Position(1, 0));
        var kinds = new[] { "apple", "flint", "pyrite", "dry_grass", "blue_berry" };
        for (var i = 0; i < kinds.Length; i++)
        {
            host.Objects.Spawn(kinds[i], new Position(1 + (0.3 * (i + 1)), 0));
        }

        // It tried everything but the berry with the wood, and nothing came of it.
        var asker = host.Inhabitants.Get(Actor);
        var tick = host.World.Tick;
        foreach (var kind in kinds.Where(k => k != "blue_berry"))
        {
            asker.TriedInVain.Add(new TriedInVain(Combine, TriedInVain.KindsOf(["dry_wood", kind]), tick + 100));
        }

        for (var seed = 1; seed <= 20; seed++)
        {
            var chosen = KindsOf(host, host.Decisions.PairsFor(Combine, asker, subject, seed, tick), ordered: false);
            Assert.Equal("blue_berry", chosen[0]);
            Assert.Equal(Content.Value.Actions.Timing(Combine).PartnerOptions, chosen.Count);
        }

        // Forgotten (data: repetition.fruitless.forget_hours), a tried kind is untried again.
        Assert.False(TriedInVain.Remembers(asker, Combine, TriedInVain.KindsOf(["dry_wood", "apple"]), tick + 100));
        Assert.Contains(Enumerable.Range(1, 20), seed => KindsOf(host, host.Decisions.PairsFor(Combine, asker, subject, seed, tick + 100), ordered: false)[0] != "blue_berry");
    }

    [Fact]
    public void WhatItCarriesIsAPartnerWhereverTheSubjectLies()
    {
        // B2578: it can bring the flint to the wood. The flint in its hand is 5 m from the wood, far beyond the partner reach.
        var (host, _) = World();
        var asker = host.Inhabitants.Get(Actor);
        var flint = host.Objects.Spawn("flint", asker.Position);
        asker.Held = flint.Id;
        host.Objects.SetHeld(flint.Id, asker.Id);
        var wood = host.Objects.Spawn("dry_wood", new Position(5, 0));
        var farFlint = host.Objects.Spawn("flint", new Position(12, 0));

        var pairs = host.Decisions.PairsFor(Combine, asker, wood, 1, host.World.Tick);
        Assert.Contains((wood.Id, flint.Id), pairs);
        Assert.DoesNotContain(pairs, p => p.Partner == farFlint.Id);
    }

    [Fact]
    public void WhatItHoldsArrivesWithItAndTheTryIsCarriedOut()
    {
        // L12310 (EffectsTests): the flint in the hand was offered with wood 20 m away, but on arrival the flint still lay where
        // the inhabitant had been a minute before (the hand follows only after the walk step) - the try was cancelled, no
        // process was ever asked. What it holds comes along: the try is carried out.
        var (host, events) = World();
        var asker = host.Inhabitants.Get(Actor);
        host.World.Run(2); // the question of the first free moment is answered first, so it does not replace the try
        var flint = host.Objects.Spawn("flint", asker.Position);
        asker.Held = flint.Id;
        host.Objects.SetHeld(flint.Id, asker.Id);
        var wood = host.Objects.Spawn("dry_wood", new Position(asker.Position.X + 20, asker.Position.Z));
        Run(host, wood, flint);
        Assert.DoesNotContain(events, e => e.Kind == InhabitantsSystem.ActionCancelled && e.Action == Combine);
        Assert.Contains(events, e => e.Kind == InhabitantsSystem.ActionFinished && e.Action == Combine);
    }

    [Fact]
    public void WhatItPutsDownOnTheWayStaysBehindAndTheTryIsCancelled()
    {
        // GWTL #56341, the other way round: it lets go of the flint after setting off; the flint stays where it fell, 20 m from
        // the wood, and the try ends as before - the partner gone, nothing remembered as tried in vain.
        var (host, events) = World();
        var asker = host.Inhabitants.Get(Actor);
        host.World.Run(2); // the question of the first free moment is answered first, so it does not replace the try
        var flint = host.Objects.Spawn("flint", asker.Position);
        asker.Held = flint.Id;
        host.Objects.SetHeld(flint.Id, asker.Id);
        var wood = host.Objects.Spawn("dry_wood", new Position(asker.Position.X + 20, asker.Position.Z));
        Start(host, wood, flint);
        host.World.Run(1);
        asker.Held = null;
        host.Objects.SetHeld(flint.Id, null);
        for (var i = 0; i < 2000 && asker.Activity is { Action: Combine }; i++)
        {
            host.World.Run(1);
        }

        Assert.Contains(events, e => e.Kind == InhabitantsSystem.ActionCancelled && e.Action == Combine);
        Assert.DoesNotContain(events, e => e.Kind == InhabitantsSystem.ActionFinished && e.Action == Combine);
        Assert.Empty(asker.TriedInVain);
    }

    [Fact]
    public void AFreeMomentOffersEachPairOfKindsOnce()
    {
        // Under the tree: many apples around the asker, one flint and one piece of wood among them.
        var (host, _) = World();
        for (var i = 0; i < 12; i++)
        {
            host.Objects.Spawn("apple", new Position(0.5 + (0.1 * i), 0.3));
        }

        host.Objects.Spawn("flint", new Position(1.2, 0));
        host.Objects.Spawn("dry_wood", new Position(1.4, 0.2));
        var asker = host.Inhabitants.Get(Actor);
        for (var seed = 1; seed <= 10; seed++)
        {
            var pairs = host.Decisions.PairsFor(Combine, asker, null, seed, host.World.Tick);
            var keys = pairs.Select(p => TriedInVain.KindsOf([TypeOf(host, p.Subject), TypeOf(host, p.Partner)])).ToList();
            Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
            Assert.True(keys.Count(k => k == "apple+apple") <= 1);
            Assert.All(pairs, p => Assert.NotEqual(p.Subject, p.Partner));
        }

        // Of the six pairs of kinds there (apple, flint, wood with each other and themselves, but one flint and one wood), the
        // four offered are not all with an apple.
        Assert.Contains(Enumerable.Range(1, 10), seed => host.Decisions.PairsFor(Combine, asker, null, seed, host.World.Tick)
            .Any(p => TypeOf(host, p.Subject) != "apple" && TypeOf(host, p.Partner) != "apple"));
    }

    [Fact]
    public void OverTwoThousandQuestionsInARowEachKindIsOfferedItsEvenShare()
    {
        // GWTL #56386: following questions have similar seeds (OrderSeed from the question number, then *31+3272). A subject
        // with 12 partner kinds within reach (11 others and its own), the seeds of 2000 questions in a row as in a run: each
        // kind must come within +-25 % of its even share (places / 12 of the questions).
        var (host, _) = World();
        string[] others = ["apple", "blue_berry", "red_berry", "flint", "pyrite", "dry_grass", "hazelnut", "resin", "bark", "fieldstone", "slate"];
        var asker = host.Inhabitants.Get(Actor);
        Believe(asker, others);
        var subject = host.Objects.Spawn("dry_wood", new Position(3, 0));
        string[] partners = [.. others, "dry_wood"];
        for (var i = 0; i < partners.Length; i++)
        {
            var angle = 2 * Math.PI * i / partners.Length;
            host.Objects.Spawn(partners[i], new Position(3 + Math.Cos(angle), Math.Sin(angle)));
        }

        var counts = partners.ToDictionary(k => k, _ => 0, StringComparer.Ordinal);
        foreach (var seed in RunSeeds(host, 2000))
        {
            foreach (var kind in KindsOf(host, host.Decisions.PairsFor(Combine, asker, subject, seed, host.World.Tick)))
            {
                counts[kind]++;
            }
        }

        var places = Content.Value.Actions.Timing(Combine).PartnerOptions;
        AssertEven(counts, 2000.0 * places / partners.Length);
    }

    [Fact]
    public void OverTwoThousandFreeMomentsInARowEachPairOfKindsIsOfferedItsEvenShare()
    {
        // The same for a free moment: one piece each of 8 kinds within reach of each other, 28 pairs of kinds, 4 places. With
        // 12 kinds (66 pairs) the +-25 % band would be under 3 standard deviations of a fair draw for 2000 questions, so one
        // pair in a fair mix could fall out of it; with 28 pairs it is over 4.
        var (host, _) = World();
        string[] kinds = ["apple", "blue_berry", "flint", "pyrite", "dry_grass", "dry_wood", "hazelnut", "slate"];
        var asker = host.Inhabitants.Get(Actor);
        Believe(asker, kinds);
        for (var i = 0; i < kinds.Length; i++)
        {
            var angle = 2 * Math.PI * i / kinds.Length;
            host.Objects.Spawn(kinds[i], new Position(3 + (0.9 * Math.Cos(angle)), 0.9 * Math.Sin(angle)));
        }

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var a = 0; a < kinds.Length; a++)
        {
            for (var b = a + 1; b < kinds.Length; b++)
            {
                counts[TriedInVain.KindsOf([kinds[a], kinds[b]])] = 0;
            }
        }

        foreach (var seed in RunSeeds(host, 2000))
        {
            foreach (var (subjectId, partnerId) in host.Decisions.PairsFor(Combine, asker, null, seed, host.World.Tick))
            {
                counts[TriedInVain.KindsOf([TypeOf(host, subjectId), TypeOf(host, partnerId)])]++;
            }
        }

        var places = Content.Value.Actions.Timing(Combine).PartnerOptions;
        AssertEven(counts, 2000.0 * places / counts.Count);
    }

    /// <summary>The option-order seeds of questions in a row, made as the core makes them (q-000001, q-000002, ...).</summary>
    private static IEnumerable<int> RunSeeds(SimulationHost host, int count) =>
        Enumerable.Range(1, count).Select(n => DecisionsSystem.OrderSeed(host.World.Seed, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"q-{n:000000}")));

    private static void AssertEven(Dictionary<string, int> counts, double even)
    {
        var off = counts.Where(c => Math.Abs(c.Value - even) > 0.25 * even).Select(c => $"{c.Key} {c.Value}").ToList();
        Assert.True(off.Count == 0, $"even share {even:0.0}, outside +-25 %: {string.Join(", ", off)}");
    }

    private static void Believe(Inhabitant asker, IEnumerable<string> kinds)
    {
        foreach (var kind in kinds)
        {
            asker.Beliefs.Set(kind, "hard", true, 0.8);
        }
    }

    [Fact]
    public void InAFreeMomentAPieceThatRestsLeavesTheNextPieceOfItsKindAsSubject()
    {
        // GWTL #56409: the nearest piece of a kind rests after repeats without effect - the next piece of that kind is the subject,
        // the kind is not shut out (as before A3272, when the loop went on to the next thing).
        var (host, _) = World();
        var restingFlint = host.Objects.Spawn("flint", new Position(1, 0));
        var otherFlint = host.Objects.Spawn("flint", new Position(4, 0));
        host.Objects.Spawn("pyrite", new Position(4.5, 0));
        var asker = host.Inhabitants.Get(Actor);
        asker.Resting.Add(new RestingAction(Combine, restingFlint.Id, restingFlint.Position, host.World.Tick + 1000));

        var pairs = host.Decisions.PairsFor(Combine, asker, null, 1, host.World.Tick);
        Assert.DoesNotContain(pairs, p => p.Subject == restingFlint.Id);
        Assert.Contains(pairs, p => p.Subject == otherFlint.Id || p.Partner == otherFlint.Id);
        Assert.Contains(pairs, p => TriedInVain.KindsOf([TypeOf(host, p.Subject), TypeOf(host, p.Partner)]) == "flint+pyrite");
    }

    [Fact]
    public void ATryCarriedOutInVainIsRememberedACancelledOneIsNot()
    {
        var (host, _) = World();
        var flint = host.Objects.Spawn("flint", new Position(1, 0));
        var grass = host.Objects.Spawn("dry_grass", new Position(1.5, 0));
        Run(host, flint, grass);
        var tried = Assert.Single(host.Inhabitants.Get(Actor).TriedInVain);
        Assert.Equal((Combine, "dry_grass+flint"), (tried.Action, tried.Kinds));
        Assert.True(tried.Until > host.World.Tick);

        // Cancelled on the way (the partner gone): nothing is kept.
        var (other, otherEvents) = World();
        var apple = other.Objects.Spawn("apple", new Position(1, 0));
        var berry = other.Objects.Spawn("blue_berry", new Position(1.5, 0));
        Start(other, apple, berry);
        for (var i = 0; i < 200 && !otherEvents.Any(e => e.Kind == InhabitantsSystem.ActionStarted && e.Action == Combine); i++)
        {
            other.World.Run(1);
        }

        other.Objects.Remove(berry.Id);
        for (var i = 0; i < 2000 && other.Inhabitants.Get(Actor).Activity is { Action: Combine }; i++)
        {
            other.World.Run(1);
        }

        Assert.Contains(otherEvents, e => e.Kind == InhabitantsSystem.ActionCancelled && e.Action == Combine);
        Assert.Empty(other.Inhabitants.Get(Actor).TriedInVain);
    }

    [Fact]
    public void ATryThatBringsSomethingForgetsThatTheKindsWereTriedInVain()
    {
        var (host, events) = World();
        var asker = host.Inhabitants.Get(Actor);
        asker.TriedInVain.Add(new TriedInVain(Combine, "flint+pyrite", host.World.Tick + 10_000));
        var pyrite = host.Objects.Spawn("pyrite", new Position(1, 0));
        var flint = host.Objects.Spawn("flint", new Position(1.5, 0));
        Run(host, pyrite, flint);
        Assert.Contains(events, e => e.Kind == InhabitantsSystem.Combined);
        Assert.Empty(asker.TriedInVain);
    }

    [Fact]
    public void KindsTriedInVainSurviveSavingAndLoadingAndOnlyThenChangeTheHash()
    {
        var (host, _) = World();
        var before = host.World.StateHash();
        host.Inhabitants.Get(Actor).TriedInVain.Add(new TriedInVain(Combine, "apple+apple", 500));
        Assert.NotEqual(before, host.World.StateHash());

        var path = Path.Combine(Path.GetTempPath(), "gw-tried-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var loaded = StateCodec.Restore(Factory(), SaveGameStore.Load(path));
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
            Assert.Equal(new TriedInVain(Combine, "apple+apple", 500), Assert.Single(loaded.Inhabitants.Get(Actor).TriedInVain));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static List<string> KindsOf(SimulationHost host, List<(string Subject, string Partner)> pairs, bool ordered = true)
    {
        var kinds = pairs.Select(p => TypeOf(host, p.Partner)).ToList();
        return ordered ? [.. kinds.Order(StringComparer.Ordinal)] : kinds;
    }

    private static string TypeOf(SimulationHost host, string id) => host.Objects.All.Single(o => o.Id == id).TypeId;

    private static (SimulationHost Host, List<WorldEvent> Events) World()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 11, new MockDecisionPort(), "de");
        var model = Content.Value.InhabitantModel;
        var needs = model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal);
        var moods = model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal);
        var traits = model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal);
        var asker = new Inhabitant(Actor, "female", 1, new Position(0, 0), needs, moods, traits, model.WillToLive.Start);
        host.Inhabitants.Add(asker);

        // known_only (R39, GW2 D979): it believes something about every kind used here.
        foreach (var kind in Kinds)
        {
            asker.Beliefs.Set(kind, "hard", true, 0.8);
        }

        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        return (host, events);
    }

    private static void Start(SimulationHost host, WorldObject target, WorldObject partner) =>
        host.Inhabitants.Get(Actor).Activity = new Activity(Combine, target.Id, target.Position, null, Partners: [partner.Id]);

    private static void Run(SimulationHost host, WorldObject target, WorldObject partner)
    {
        Start(host, target, partner);
        var inhabitant = host.Inhabitants.Get(Actor);
        for (var i = 0; i < 2000 && inhabitant.Activity is { Action: Combine }; i++)
        {
            host.World.Run(1);
        }

        Assert.False(inhabitant.Activity is { Action: Combine }, "the try did not end");
    }

    private static SimulationHostFactory Factory()
    {
        var settings = Contracts.Validation.ContractSerializer.Deserialize<Contracts.DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        return new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, new MockDecisionPort(), "de");
    }
}
