using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3146 (D4561, GWTL #52605): what a held container can do, all from content/world/containers.json and no new action - the holding
/// action puts small things into it while it has room, scoops a portion at a water source with a waterproof one; drinking a portion
/// uses it up (milk too); putting the container down puts down everything in it, putting down a thing in it takes that one out.
/// A3232 (D4718, GWTL #54711): with a known hollow it holds by room, water has an amount and a small vessel gives a small drink;
/// the tests before use a container without one, which counts by number.
/// </summary>
public sealed class ContainerTests
{
    private const string Container = "shell";
    private const string Small = "apple";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));

    [Fact]
    public void AHeldContainerCarriesSmallThingsUntilItIsFullAndTheyGoAlong()
    {
        var (host, a) = World();
        var events = Events(host);
        var shell = Take(host, a, Container);
        var capacity = Content.Value.Containers!.CapacityItems;
        var apples = Enumerable.Range(0, capacity + 1).Select(i => host.Objects.Spawn(Small, new Position(0.5, 0.1 * i))).ToList();
        foreach (var apple in apples)
        {
            Do(host, a, "pick_up", apple.Id);
        }

        Assert.Equal(shell.Id, a.Held);
        Assert.Equal(apples.Take(capacity).Select(o => o.Id), a.Carried);
        Assert.Null(host.Objects.HeldBy(apples[^1].Id)); // full: the last one stays where it lies
        Assert.Equal(capacity, events.Count(e => e.Kind == InhabitantsSystem.PickedUp && e.Detail == shell.Id));

        // Too heavy for it (more than max_item_kg) does not go in, even with room.
        Do(host, a, "drop", apples[0].Id);
        var heavy = host.Objects.Spawn("earth", new Position(0.5, 0));
        Do(host, a, "pick_up", heavy.Id);
        Assert.DoesNotContain(heavy.Id, a.Carried);

        // They go along and lie in no one's sight.
        a.Position = new Position(6, 2);
        host.World.Step();
        Assert.True(host.Objects.TryGet(a.Carried[0], out var inside));
        Assert.Equal(a.Position, inside.Position);
        var near = new List<WorldObject>();
        host.Objects.Within(a.Position, 1, near);
        Assert.DoesNotContain(near, o => a.Carried.Contains(o.Id));
    }

    [Fact]
    public void PuttingTheContainerDownPutsDownEverythingAndAThingInItComesOutAlone()
    {
        var (host, a) = World();
        var shell = Take(host, a, Container);
        var first = host.Objects.Spawn(Small, new Position(0.5, 0));
        var second = host.Objects.Spawn(Small, new Position(0.5, 0.2));
        var third = host.Objects.Spawn(Small, new Position(0.5, 0.4));
        Do(host, a, "pick_up", first.Id);
        Do(host, a, "pick_up", second.Id);
        Do(host, a, "pick_up", third.Id);

        Do(host, a, "drop", second.Id);
        Assert.Equal([first.Id, third.Id], a.Carried);
        Assert.Null(host.Objects.HeldBy(second.Id));
        Assert.Equal(shell.Id, a.Held);

        var events = Events(host);
        Do(host, a, "drop", shell.Id);
        Assert.Null(a.Held);
        Assert.Empty(a.Carried);
        Assert.All([shell.Id, first.Id, third.Id], id => Assert.Null(host.Objects.HeldBy(id)));
        Assert.Equal([shell.Id, first.Id, third.Id], events.Where(e => e.Kind == InhabitantsSystem.Dropped).Select(e => e.TargetId));
    }

    [Fact]
    public void AContainerThatIsGoneLeavesWhatWasInItWhereItWas()
    {
        var (host, a) = World();
        var shell = Take(host, a, Container);
        var apple = host.Objects.Spawn(Small, new Position(0.5, 0));
        Do(host, a, "pick_up", apple.Id);

        Assert.True(host.Objects.Remove(shell.Id));
        Assert.Null(a.Held);
        Assert.Empty(a.Carried);
        Assert.Null(host.Objects.HeldBy(apple.Id));
        Assert.True(host.Objects.TryGet(apple.Id, out var lying));
        Assert.Equal(a.Position, lying.Position);
    }

    [Fact]
    public void AWaterproofContainerScoopsAPortionAndDrinkingItUsesItUp()
    {
        var (host, a) = World();
        var events = Events(host);
        Take(host, a, Container);
        var spring = host.Objects.Spawn("spring_water", new Position(0.8, 0));
        var sea = host.Objects.Spawn("sea_water", new Position(-0.8, 0));
        Do(host, a, "pick_up", spring.Id);
        Do(host, a, "pick_up", sea.Id);

        Assert.True(host.Objects.TryGet(spring.Id, out _)); // the source stays where it is
        var scooped = events.Where(e => e.Kind == InhabitantsSystem.Scooped).ToList();
        Assert.Equal([("scooped_water", spring.Id), ("scooped_sea_water", sea.Id)], scooped.Select(e => (e.TargetType!, e.Detail!)));
        Assert.Equal(scooped.Select(e => e.TargetId!), a.Carried);

        // Drinking the water in it quenches thirst once and uses it up.
        a.Needs["thirst"] = 0.2;
        var water = a.Carried[0];
        Do(host, a, "drink", water);
        Assert.True(a.Needs["thirst"] > 0.6);
        Assert.False(host.Objects.TryGet(water, out _));
        Assert.Equal([scooped[1].TargetId!], a.Carried);

        // Milk is a portion too: once drunk it is gone (before A3146 it never ran out).
        var milk = host.Objects.Spawn("milk", new Position(0.5, 0.5));
        Do(host, a, "drink", milk.Id);
        Assert.False(host.Objects.TryGet(milk.Id, out _));
    }

    [Fact]
    public void TheHandRulesTheDeciderAsksAreTheContainersRules()
    {
        var (host, a) = World();
        var apple = host.Objects.Spawn(Small, new Position(0.5, 0));
        var spring = host.Objects.Spawn("spring_water", new Position(0.8, 0));
        var heavy = host.Objects.Spawn("earth", new Position(0.5, 0.5));
        Assert.True(host.Inhabitants.MayTake(a, heavy)); // a free hand takes anything (the effect rules decide what comes of it)

        var shell = Take(host, a, Container);
        Assert.True(host.Inhabitants.MayTake(a, apple));
        Assert.True(host.Inhabitants.MayTake(a, spring));
        Assert.False(host.Inhabitants.MayTake(a, heavy));
        Do(host, a, "pick_up", apple.Id);
        Assert.False(host.Inhabitants.MayTake(a, apple)); // already in it
        Assert.True(InhabitantsSystem.MayPutDown(a, apple.Id));
        Assert.True(InhabitantsSystem.MayPutDown(a, shell.Id));
        Assert.False(InhabitantsSystem.MayPutDown(a, spring.Id));

        // A container without the scoop property scoops nothing; an apple in the hand is no container.
        var data = Content.Value.Containers!;
        var plain = new ContainerRules(new ContainerSettings { ContractVersion = data.ContractVersion, Property = data.Property, CapacityItems = data.CapacityItems, MaxItemKg = data.MaxItemKg, Scoop = new() { NeedsProperty = "hot", Portions = data.Scoop.Portions } }, host.Objects.Catalog, _ => null);
        Assert.Null(plain.PortionFrom("spring_water", Container));
        Assert.False(plain.IsContainer(Small));
    }

    [Fact]
    public void WhatIsInTheContainerSurvivesSavingAndLoadingWithTheSameHash()
    {
        var (host, a) = World();
        Take(host, a, Container);
        var before = host.World.StateHash();
        var apple = host.Objects.Spawn(Small, new Position(0.5, 0));
        Do(host, a, "pick_up", apple.Id);
        Assert.NotEqual(before, host.World.StateHash());

        var path = Path.Combine(Path.GetTempPath(), "gw-container-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
            var loaded = StateCodec.Restore(new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
            Assert.Equal([apple.Id], loaded.Inhabitants.Get(a.Id).Carried);
            Assert.Equal(a.Id, loaded.Objects.HeldBy(apple.Id));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".sha256");
        }
    }

    [Fact]
    public void AJugGivesSeveralFullDrinksAndASmallCupOneSmallOne()
    {
        var full = Content.Value.Actions.Applying("drink", "scooped_water").SelectMany(r => r.Effects).Single(e => e.Id == "thirst").Delta;
        double Drink(SimulationHost host, Inhabitant a, string water)
        {
            a.Needs["thirst"] = 0.1;
            Do(host, a, "drink", water);
            return a.Needs["thirst"] - 0.1;
        }

        var (jugWorld, jugOwner) = World(1500); // 0.8 of it is filled: 1.2 l, four drinks of 0.3 l
        var (water, _) = Scoop(jugWorld, jugOwner);
        Assert.Equal(1200, Amount(jugWorld, water));
        for (var left = 900; left >= 0; left -= 300)
        {
            Assert.InRange(Drink(jugWorld, jugOwner, water), full - 0.02, full + 0.001);
            Assert.Equal(left == 0 ? null : left, Amount(jugWorld, water));
        }

        Assert.Empty(jugOwner.Carried);

        var (cupWorld, cupOwner) = World(150);
        var (little, _) = Scoop(cupWorld, cupOwner);
        Assert.Equal(120, Amount(cupWorld, little));
        Assert.InRange(Drink(cupWorld, cupOwner, little), (full * 0.4) - 0.02, (full * 0.4) + 0.001);
        Assert.Null(Amount(cupWorld, little));
    }

    [Fact]
    public void FillingUpAddsToTheSameWaterAndNeverMixesTwoKinds()
    {
        var (host, a) = World(1000);
        var (water, spring) = Scoop(host, a);
        Assert.Equal(800, Amount(host, water));
        Assert.False(host.Inhabitants.MayTake(a, spring)); // full
        Do(host, a, "drink", water);
        Assert.Equal(500, Amount(host, water));

        var sea = host.Objects.Spawn("sea_water", new Position(-0.8, 0));
        Assert.False(host.Inhabitants.MayTake(a, sea));
        Do(host, a, "pick_up", sea.Id);
        Assert.Equal([water], a.Carried);
        Assert.Equal(500, Amount(host, water));

        Do(host, a, "pick_up", spring.Id);
        Assert.Equal([water], a.Carried);
        Assert.Equal(800, Amount(host, water));
    }

    [Fact]
    public void ThingsAndWaterShareTheHollow()
    {
        var (host, a) = World(1000); // things up to 0.6 l, water up to 0.8 l; an apple takes 0.222 l
        var apples = Enumerable.Range(0, 3).Select(i => host.Objects.Spawn(Small, new Position(0.5, 0.1 * i))).ToList();
        foreach (var apple in apples)
        {
            Do(host, a, "pick_up", apple.Id);
        }

        Assert.Equal(apples.Take(2).Select(o => o.Id), a.Carried);
        var (water, _) = Scoop(host, a);
        Assert.Equal(800 - (2 * 222), Amount(host, water));

        Do(host, a, "drop", apples[0].Id);
        Assert.False(host.Inhabitants.MayTake(a, apples[2])); // the water took the room
    }

    [Fact]
    public void NobodyScoopsMoreThanItCanCarry()
    {
        var (host, a) = World(60_000);
        Assert.Null(host.Stores); // the limit does not hang on the switch of the body's stores
        var body = new CarryStrength(Content.Value.Body!.Stores!, host.Objects, Content.Value.Objects) { ShareOf = host.Inhabitants.Containers!.ShareOf };
        var strength = body.CarryKg(a);
        var (water, spring) = Scoop(host, a);
        Assert.InRange(Amount(host, water)!.Value, (int)(strength * 1000) - 200, (int)(strength * 1000)); // 1 l = 1 kg, the shell weighs 0.1 kg
        Assert.InRange(body.LoadKg(a), strength - 0.01, strength + 1e-6);
        Assert.False(host.Inhabitants.MayTake(a, spring));
    }

    [Fact]
    public void HandedOnTheWaterKeepsItsAmountAndTheOtherDrinksTheSame()
    {
        var (host, a) = World(750);
        var (water, _) = Scoop(host, a);
        var b = Person("inh-000002", new Position(0.6, 0));
        host.Inhabitants.Add(b);
        Busy(b);
        Assert.Null(host.Inhabitants.GiveRefusal("give", a, b, a.Held!));
        a.Activity = new Activity("give", b.Id, b.Position, null, Partners: [a.Held!]);
        for (var i = 0; i < 2000 && a.Activity is { Action: "give" }; i++)
        {
            host.World.Step();
        }

        Busy(a);
        Assert.Equal([water], b.Carried);
        Assert.Equal(600, Amount(host, water));
        var full = Content.Value.Actions.Applying("drink", "scooped_water").SelectMany(r => r.Effects).Single(e => e.Id == "thirst").Delta;
        b.Needs["thirst"] = 0.1;
        Do(host, b, "drink", water);
        Assert.InRange(b.Needs["thirst"], 0.1 + full - 0.02, 0.101 + full);
        Assert.Equal(300, Amount(host, water));

        // Into a container that is too small it does not go, whatever it weighs.
        a.Held = null;
        Take(host, a, Container);
        host.Inhabitants.Containers = Rules(host, 200);
        Assert.Equal(InhabitantsSystem.HandsFull, host.Inhabitants.GiveRefusal("give", b, a, water));
    }

    [Fact]
    public void TheAmountSurvivesSavingAndLoadingWithTheSameHashAndAPortionFromBeforeIsAWholeOne()
    {
        var (host, a) = World(1500);
        var (water, _) = Scoop(host, a);
        Do(host, a, "drink", water);
        var whole = host.Objects.Spawn("scooped_water", new Position(3, 3)); // as in a save from before: no amount written on it
        Assert.Null(whole.Ml);
        Assert.Equal(300, host.Inhabitants.Containers!.AmountMl(whole));

        var hash = host.World.StateHash();
        host.Objects.SetAmount(water, 899);
        Assert.NotEqual(hash, host.World.StateHash());
        host.Objects.SetAmount(water, 900);
        Assert.Equal(hash, host.World.StateHash());

        var path = Path.Combine(Path.GetTempPath(), "gw-amount-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
            var loaded = StateCodec.Restore(new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
            Assert.Equal(hash, loaded.World.StateHash());
            Assert.Equal(900, Amount(loaded, water));
            Assert.True(loaded.Objects.TryGet(whole.Id, out var again));
            Assert.Null(again.Ml);
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".sha256");
        }
    }

    [Fact]
    public void TheShellOfTheCatalogHoldsASipAndNoApple()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 41, new MockDecisionPort(), "de");
        var a = Person("inh-000001", new Position(0, 0));
        host.Inhabitants.Add(a);
        Busy(a);
        Take(host, a, Container);
        Assert.False(host.Inhabitants.MayTake(a, host.Objects.Spawn(Small, new Position(0.5, 0))));
        var (water, _) = Scoop(host, a);
        Assert.Equal(80, Amount(host, water));

        // Every portable thing of the catalog has a known room, so the fallback is only for what is not in it.
        var unknown = Content.Value.Objects.TypeIds.Where(t => Content.Value.Objects.HasProperty(t, "portable"))
            .Where(t => host.Inhabitants.Containers!.VolumeMlOf!(t) is null && host.Inhabitants.Containers.PortionMlOf!(t) is null);
        Assert.Empty(unknown);
    }

    [Fact]
    public void SeaWaterIsPouredOutTheJugFilledAgainPutDownAndSomebodyElseDrinksFromIt()
    {
        // A3315 (GWTL #58384): the whole way.
        var (host, a) = Standing(1500);
        var events = Events(host);
        var sea = host.Objects.Spawn("sea_water", new Position(-0.8, 0));
        Do(host, a, "pick_up", sea.Id);
        var salty = Assert.Single(a.Carried);
        var spring = host.Objects.Spawn("spring_water", new Position(0.8, 0));
        Do(host, a, "pick_up", spring.Id);
        Assert.Equal([salty], a.Carried); // two kinds never mix

        Do(host, a, "drop", salty); // the water, not the jug
        Assert.Empty(a.Carried);
        Assert.False(host.Objects.TryGet(salty, out _));
        Assert.Equal((salty, a.Id), events.Where(e => e.Kind == InhabitantsSystem.Seeped).Select(e => (e.TargetId!, e.InhabitantId)).Single());
        Assert.DoesNotContain(events, e => e.Kind == InhabitantsSystem.Dropped);

        Do(host, a, "pick_up", spring.Id);
        var water = Assert.Single(a.Carried);
        Assert.Equal(1200, Amount(host, water));
        var jug = a.Held!;
        Do(host, a, "drop", jug);
        Assert.Null(a.Held);
        Assert.Empty(a.Carried);
        Assert.Equal([water], host.Objects.InsideOf(jug));
        Assert.Null(host.Objects.HeldBy(water));

        var b = Person("inh-000002", new Position(0.4, 0.4));
        host.Inhabitants.Add(b);
        Busy(b);
        Assert.False(host.Inhabitants.MayTake(b, Thing(host, water))); // not into the bare hand
        Do(host, b, "pick_up", water);
        Assert.Null(b.Held);
        foreach (var left in new[] { 900, 600 })
        {
            b.Needs["thirst"] = 0.2;
            Do(host, b, "drink", water);
            Assert.True(b.Needs["thirst"] > 0.6);
            Assert.Equal(left, Amount(host, water));
        }

        // Whoever lifts the jug has the water.
        Do(host, b, "pick_up", jug);
        Assert.Equal(jug, b.Held);
        Assert.Equal([water], b.Carried);
        Assert.Equal(b.Id, host.Objects.HeldBy(water));
        Assert.Empty(host.Objects.InsideOf(jug));
        Assert.Null(Thing(host, water).In);
    }

    [Fact]
    public void WithoutTheSwitchTheContentsLieBesideAndWaterStays()
    {
        var (host, a) = World(1500);
        Assert.False(host.Inhabitants.Containers!.ContentsStay);
        var (water, _) = Scoop(host, a);
        var jug = a.Held!;
        Do(host, a, "drop", jug);
        Assert.Empty(host.Objects.InsideOf(jug));
        Assert.Null(Thing(host, water).In);
        host.World.Step();
        Assert.Equal(1200, Amount(host, water));
    }

    [Fact]
    public void AStandingContainerThatIsGoneLeavesItsThingsAndItsWaterSeepsAway()
    {
        var (host, a) = Standing(3000);
        var events = Events(host);
        var apple = host.Objects.Spawn(Small, new Position(0.5, 0));
        Do(host, a, "pick_up", apple.Id);
        var (water, _) = Scoop(host, a);
        var jug = a.Held!;
        Do(host, a, "drop", jug);
        Assert.Equal(new[] { apple.Id, water }.Order(StringComparer.Ordinal), host.Objects.InsideOf(jug));

        Assert.True(host.Objects.Move(jug, new Position(4, 1))); // a raft, the player's hand: what is in it goes along
        Assert.All(new[] { apple.Id, water }, id => Assert.Equal(new Position(4, 1), Thing(host, id).Position));

        Assert.True(host.Objects.Remove(jug));
        host.World.Step();
        Assert.False(host.Objects.TryGet(water, out _));
        Assert.Equal((water, string.Empty), events.Where(e => e.Kind == InhabitantsSystem.Seeped).Select(e => (e.TargetId!, e.InhabitantId)).Single());
        Assert.Null(Thing(host, apple.Id).In);
        Assert.Equal(new Position(4, 1), Thing(host, apple.Id).Position);
        Assert.Empty(host.Objects.OutOfPlace);
    }

    [Fact]
    public void AFullContainerTooHeavyForSomebodyStaysWhereItIs()
    {
        var (host, a) = Standing(12_000);
        var (water, _) = Scoop(host, a);
        var jug = a.Held!;
        Do(host, a, "drop", jug);
        var events = Events(host);
        host.Objects.SetAmount(water, 500_000); // half a ton: nobody lifts it
        Do(host, a, "pick_up", jug);
        Assert.Null(a.Held);
        Assert.Equal([water], host.Objects.InsideOf(jug));
        Assert.Contains(events, e => e.Kind == InhabitantsSystem.CannotLift && e.TargetId == jug && e.Detail == StoresSystem.TooHeavy);

        // Emptier it can be lifted. For the one who tried in vain the action rests on it for a while, as after every vain try; another lifts it.
        host.Objects.SetAmount(water, 500);
        Assert.Contains(a.Resting, r => r.Action == "pick_up" && r.TargetId == jug);
        var b = Person("inh-000002", new Position(0.4, 0.4));
        host.Inhabitants.Add(b);
        Busy(b);
        Do(host, b, "pick_up", jug);
        Assert.Equal(jug, b.Held);
        Assert.Equal([water], b.Carried);
    }

    [Fact]
    public void AContainerWithThingsInItGoesIntoNoOtherContainer()
    {
        var (host, a) = Standing(3000);
        var apple = host.Objects.Spawn(Small, new Position(0.5, 0));
        Do(host, a, "pick_up", apple.Id);
        var full = a.Held!;
        Do(host, a, "drop", full);
        Take(host, a, Container);
        Assert.False(host.Inhabitants.MayTake(a, Thing(host, full)));
        Assert.True(host.Inhabitants.MayTake(a, Thing(host, apple.Id))); // the thing in it, alone
        Do(host, a, "pick_up", apple.Id);
        Assert.Equal([apple.Id], a.Carried);
        Assert.Empty(host.Objects.InsideOf(full));
    }

    [Fact]
    public void WhatStandsInAContainerSurvivesSavingAndLoadingWithTheSameHash()
    {
        var (host, a) = Standing(3000);
        var apple = host.Objects.Spawn(Small, new Position(0.5, 0));
        Do(host, a, "pick_up", apple.Id);
        var (water, _) = Scoop(host, a);
        var jug = a.Held!;
        Do(host, a, "drop", jug);
        var path = Path.Combine(Path.GetTempPath(), "gw-standing-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
            var loaded = StateCodec.Restore(new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
            Assert.Equal(2, loaded.Objects.InsideOf(jug).Count);
            Assert.Equal(host.Objects.InsideOf(jug), loaded.Objects.InsideOf(jug));
            Assert.Empty(loaded.Objects.OutOfPlace);
            Assert.Equal(jug, Thing(loaded, water).In);
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".sha256");
        }
    }

    private static WorldObject Thing(SimulationHost host, string id)
    {
        Assert.True(host.Objects.TryGet(id, out var thing));
        return thing;
    }

    /// <summary>A world whose containers keep what is in them when they are put down (A3315), and somebody with one in the hand.</summary>
    private static (SimulationHost Host, Inhabitant A) Standing(int holdMl)
    {
        var (host, a) = World(holdMl);
        host.Inhabitants.Containers = Rules(host, holdMl, contentsStay: true);
        return (host, a);
    }

    /// <summary>Scoops at a new spring with the container in the hand; the water in it and the spring.</summary>
    private static (string Water, WorldObject Spring) Scoop(SimulationHost host, Inhabitant who)
    {
        var spring = host.Objects.Spawn("spring_water", new Position(who.Position.X + 0.8, who.Position.Z));
        Do(host, who, "pick_up", spring.Id);
        return (who.Carried[^1], spring);
    }

    private static int? Amount(SimulationHost host, string id) => host.Objects.TryGet(id, out var thing) ? host.Inhabitants.Containers!.AmountMl(thing) : null;

    /// <summary>The world's container rules with a shell that holds this much; null = its hollow is not known, it counts by number.</summary>
    internal static ContainerRules Rules(SimulationHost host, int? holdMl, bool contentsStay = false)
    {
        var rules = host.Inhabitants.Containers!;
        return new ContainerRules(Content.Value.Containers!, host.Objects.Catalog, t => Content.Value.Objects.Contains(t) ? Content.Value.Objects.Params(t).WeightKg : null)
        {
            HoldMlOf = t => t == Container ? holdMl : rules.HoldMlOf!(t),
            PortionMlOf = rules.PortionMlOf,
            VolumeMlOf = rules.VolumeMlOf,
            ContentsStay = contentsStay,
        };
    }

    private static List<WorldEvent> Events(SimulationHost host)
    {
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        return events;
    }

    private static WorldObject Take(SimulationHost host, Inhabitant who, string typeId)
    {
        var thing = host.Objects.Spawn(typeId, new Position(who.Position.X + 0.3, who.Position.Z));
        Do(host, who, "pick_up", thing.Id);
        Assert.Equal(thing.Id, who.Held);
        return thing;
    }

    /// <summary>Gives the inhabitant the action and steps until it has finished (or a bound is reached).</summary>
    private static void Do(SimulationHost host, Inhabitant who, string action, string targetId)
    {
        Assert.True(host.Objects.TryGet(targetId, out var target));
        who.Activity = new Activity(action, targetId, target.Position, null);
        for (var i = 0; i < 2000 && who.Activity is { } doing && doing.Action == action; i++)
        {
            host.World.Step();
        }

        Busy(who);
    }

    private static void Busy(Inhabitant who) => who.Activity = new Activity("idle", null, who.Position, 100_000_000);

    private static (SimulationHost Host, Inhabitant A) World(int? holdMl = null)
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 41, new MockDecisionPort(), "de");
        host.Inhabitants.Containers = Rules(host, holdMl);
        var who = Person("inh-000001", new Position(0, 0));
        host.Inhabitants.Add(who);
        Busy(who);
        if (holdMl is not null)
        {
            Take(host, who, Container);
        }

        return (host, who);
    }

    private static Inhabitant Person(string id, Position at)
    {
        var model = Content.Value.InhabitantModel;
        return new Inhabitant(
            id,
            "female",
            1,
            at,
            model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal),
            model.WillToLive.Start);
    }
}
