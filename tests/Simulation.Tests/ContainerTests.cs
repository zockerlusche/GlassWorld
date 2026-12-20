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

    private static (SimulationHost Host, Inhabitant A) World()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 41, new MockDecisionPort(), "de");
        var model = Content.Value.InhabitantModel;
        var who = new Inhabitant(
            "inh-000001",
            "female",
            1,
            new Position(0, 0),
            model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal),
            model.WillToLive.Start);
        host.Inhabitants.Add(who);
        Busy(who);
        return (host, who);
    }
}
