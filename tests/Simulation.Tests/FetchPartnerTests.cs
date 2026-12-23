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
/// A3273 (GWTL #56198/#56202): fetch and bring together. In L12269 18 pairs of known kinds never came within 2 m of each other
/// (flint and pyrite among them). A partner beyond the partner reach that the inhabitant sees or remembers is offered too, while
/// its hand is free and it does not itself believe the partner cannot be carried; chosen, it picks it up where it knows it and
/// then tries - only existing steps (pick up, walk, combine), each with the core's checks. Not found where it knew it: the place
/// is forgotten and the try dropped.
/// </summary>
public sealed class FetchPartnerTests
{
    private const string Combine = "combine";
    private const string PickUp = "pick_up";
    private const string Actor = "inh-000001";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));
    private static readonly string[] Kinds = ["apple", "flint", "pyrite", "dry_grass", "dry_wood"];

    [Fact]
    public void ThePartnerIsFetchedWithTheHoldingActionTheDataName()
    {
        var timing = Content.Value.Actions.Timing(Combine);
        Assert.Equal(PickUp, timing.FetchWith);
        Assert.True(Content.Value.Actions.Timing(timing.FetchWith!).Holds);
        Assert.Contains("portable", Content.Value.Actions.RequiredProperties(PickUp));
    }

    [Fact]
    public void WithAFreeHandAKindOutOfReachIsOfferedWithItsNearestPieceAndNearKindsStay()
    {
        var (host, _) = World();
        var wood = host.Objects.Spawn("dry_wood", new Position(3, 0));
        var nearFlint = host.Objects.Spawn("flint", new Position(3.5, 0));
        host.Objects.Spawn("pyrite", new Position(14, 0));
        var nearestPyrite = host.Objects.Spawn("pyrite", new Position(9, 0));
        var asker = host.Inhabitants.Get(Actor);

        var partners = host.Decisions.PairsFor(Combine, asker, wood, 1, host.World.Tick).Select(p => p.Partner).ToList();
        Assert.Contains(nearFlint.Id, partners);
        Assert.Contains(nearestPyrite.Id, partners);
        Assert.Equal(partners.Count, partners.Select(TypeOf(host)).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void NearAndFarAreMixedFromTheSeedNotFarBehindNear()
    {
        // Two near kinds and two far ones, four places: over many questions a far kind comes first in some of them.
        var (host, _) = World();
        var wood = host.Objects.Spawn("dry_wood", new Position(3, 0));
        host.Objects.Spawn("flint", new Position(3.5, 0));
        host.Objects.Spawn("apple", new Position(3, 0.5));
        var farPyrite = host.Objects.Spawn("pyrite", new Position(10, 0));
        var farGrass = host.Objects.Spawn("dry_grass", new Position(3, 9));
        var asker = host.Inhabitants.Get(Actor);

        var firsts = Enumerable.Range(1, 40).Select(seed => host.Decisions.PairsFor(Combine, asker, wood, seed, host.World.Tick)[0].Partner).ToList();
        Assert.Contains(firsts, p => p == farPyrite.Id || p == farGrass.Id);
        Assert.Contains(firsts, p => p != farPyrite.Id && p != farGrass.Id);
    }

    [Fact]
    public void WithAFullHandNothingIsFetched()
    {
        var (host, _) = World();
        var wood = host.Objects.Spawn("dry_wood", new Position(3, 0));
        var farPyrite = host.Objects.Spawn("pyrite", new Position(10, 0));
        var asker = host.Inhabitants.Get(Actor);
        var apple = host.Objects.Spawn("apple", asker.Position);
        asker.Held = apple.Id;
        host.Objects.SetHeld(apple.Id, asker.Id);

        var partners = host.Decisions.PairsFor(Combine, asker, wood, 1, host.World.Tick).Select(p => p.Partner).ToList();
        Assert.DoesNotContain(farPyrite.Id, partners);
        Assert.Contains(apple.Id, partners); // what it holds comes along (A3272)
    }

    [Fact]
    public void AThingItBelievesCannotBeCarriedIsNotFetchedOneItKnowsNothingAboutIs()
    {
        var (host, _) = World();
        var wood = host.Objects.Spawn("dry_wood", new Position(3, 0));
        var farPyrite = host.Objects.Spawn("pyrite", new Position(10, 0));
        var farGrass = host.Objects.Spawn("dry_grass", new Position(3, 9));
        var asker = host.Inhabitants.Get(Actor);
        asker.Beliefs.Set("pyrite", "portable", false, 0.9);

        var partners = host.Decisions.PairsFor(Combine, asker, wood, 1, host.World.Tick).Select(p => p.Partner).ToList();
        Assert.DoesNotContain(farPyrite.Id, partners);
        Assert.Contains(farGrass.Id, partners);
    }

    [Fact]
    public void AChosenFarPartnerIsFetchedFirstAndThenTriedWithIt()
    {
        // Pyrite near the inhabitant, flint 10 m beyond it: pyrite on flint gives a spark (the data's rule).
        var port = new ChoosingPort();
        var (host, events) = World(port);
        var pyrite = host.Objects.Spawn("pyrite", new Position(2, 0));
        var flint = host.Objects.Spawn("flint", new Position(12, 0));
        port.Wants = (pyrite.Id, flint.Id);
        var asker = host.Inhabitants.Get(Actor);

        for (var i = 0; i < 600 && port.Chosen is null; i++)
        {
            host.World.Run(1);
        }

        var (target, partner) = port.Chosen ?? throw new InvalidOperationException("no question offered the far pair");

        // The answer comes in with the next tick - as the activity, or planned behind one that runs (idle).
        Activity? fetching = null;
        for (var i = 0; i < 5 && fetching is null; i++)
        {
            host.World.Run(1);
            fetching = new[] { asker.Activity, asker.Planned }.FirstOrDefault(a => a?.Then is not null);
        }

        Assert.NotNull(fetching);
        Assert.Equal(PickUp, fetching.Action);
        Assert.Equal(partner, fetching.TargetId);
        Assert.Equal(Combine, fetching.Then?.Action);
        Assert.Equal(target, fetching.Then?.TargetId);
        Assert.Equal(new[] { partner }, fetching.Then?.Partners);

        for (var i = 0; i < 2000 && !events.Exists(e => e.Kind == InhabitantsSystem.ActionFinished && e.Action == Combine); i++)
        {
            host.World.Run(1);
        }

        Assert.Contains(events, e => e.Kind == InhabitantsSystem.ActionFinished && e.Action == PickUp && e.TargetId == partner);
        Assert.Contains(events, e => e.Kind == InhabitantsSystem.ActionFinished && e.Action == Combine && e.TargetId == target);
        Assert.DoesNotContain(events, e => e.Kind == InhabitantsSystem.ActionCancelled && e.Action == Combine);
        Assert.Contains(host.Objects.All, o => o.TypeId == "spark");
    }

    [Fact]
    public void WhatDoesNotEndUpInTheHandDropsTheTryWithoutConsequences()
    {
        // The hand filled up meanwhile: the pick-up ends without the partner in the hand, the try is dropped (no walk, no start)
        // and nothing is remembered as tried in vain.
        var (host, events) = World();
        var asker = host.Inhabitants.Get(Actor);
        var pyrite = host.Objects.Spawn("pyrite", new Position(2, 0));
        var flint = host.Objects.Spawn("flint", new Position(1, 0));
        host.World.Run(2); // the question of the first free moment is answered first
        var apple = host.Objects.Spawn("apple", asker.Position);
        asker.Held = apple.Id;
        host.Objects.SetHeld(apple.Id, asker.Id);
        asker.Activity = Fetch(pyrite, flint);

        Finish(host, asker);
        Assert.Equal(apple.Id, asker.Held);
        Assert.Contains(events, e => e.Kind == InhabitantsSystem.ActionCancelled && e.Action == Combine && e.Detail == InhabitantsSystem.NotFetched);
        Assert.DoesNotContain(events, e => e.Kind == InhabitantsSystem.ActionStarted && e.Action == Combine);
        Assert.Empty(asker.TriedInVain);
    }

    [Fact]
    public void ARememberedPlaceFoundEmptyIsForgottenAndTheTryDropped()
    {
        var (host, events) = World();
        var asker = host.Inhabitants.Get(Actor);
        var pyrite = host.Objects.Spawn("pyrite", new Position(2, 0));
        var flint = host.Objects.Spawn("flint", new Position(12, 0));
        asker.RememberPlace(flint.Id, new PlaceMemory("flint", flint.Position, 0), 10);
        host.World.Run(2);
        asker.Activity = Fetch(pyrite, flint);

        // Meanwhile it is somewhere else (someone moved it): the inhabitant goes where it knew it.
        host.Objects.Move(flint.Id, new Position(-12, 0));

        Finish(host, asker);
        Assert.Contains(events, e => e.Kind == InhabitantsSystem.ActionCancelled && e.Action == PickUp && e.Detail == InhabitantsSystem.NotWhereKnown);
        Assert.False(asker.Places.ContainsKey(flint.Id));
        Assert.DoesNotContain(events, e => e.Kind == InhabitantsSystem.ActionStarted && e.Action == Combine);
        Assert.True(asker.Position.X > 6, "it went to where it knew the flint");
        Assert.Null(asker.Held);
    }

    [Fact]
    public void AFetchWithItsTrySurvivesSavingAndLoadingAndOnlyThenChangesTheHash()
    {
        var (host, _) = World();
        var asker = host.Inhabitants.Get(Actor);
        var pyrite = host.Objects.Spawn("pyrite", new Position(2, 0));
        var flint = host.Objects.Spawn("flint", new Position(12, 0));
        var plain = new Activity(PickUp, flint.Id, flint.Position, null, DecidedTick: 3);
        asker.Activity = plain;
        var withoutThen = host.World.StateHash();
        asker.Activity = plain with { Then = new Activity(Combine, pyrite.Id, pyrite.Position, null, DecidedTick: 3, Partners: [flint.Id]) };
        Assert.NotEqual(withoutThen, host.World.StateHash());

        var hash = host.World.StateHash();
        var path = Path.Combine(Path.GetTempPath(), $"gw-a3273-{Guid.NewGuid():N}.sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var loaded = StateCodec.Restore(Factory(), SaveGameStore.Load(path));
            Assert.Equal(hash, loaded.World.StateHash());
            var then = loaded.Inhabitants.Get(Actor).Activity?.Then;
            Assert.Equal(Combine, then?.Action);
            Assert.Equal(new[] { flint.Id }, then?.Partners);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static Activity Fetch(WorldObject target, WorldObject partner) =>
        new(PickUp, partner.Id, partner.Position, null, Then: new Activity(Combine, target.Id, target.Position, null, Partners: [partner.Id]));

    private static void Finish(SimulationHost host, Inhabitant asker)
    {
        for (var i = 0; i < 2000 && asker.Activity is { Action: PickUp or Combine }; i++)
        {
            host.World.Run(1);
        }

        Assert.False(asker.Activity is { Action: PickUp or Combine }, "the fetch did not end");
    }

    private static Func<string, string> TypeOf(SimulationHost host) => id => host.Objects.All.Single(o => o.Id == id).TypeId;

    private static (SimulationHost Host, List<WorldEvent> Events) World(IDecisionPort? port = null)
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 11, port ?? new MockDecisionPort(), "de");
        var model = Content.Value.InhabitantModel;
        var needs = model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal);
        var moods = model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal);
        var traits = model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal);
        var asker = new Inhabitant(Actor, "female", 1, new Position(0, 0), needs, moods, traits, model.WillToLive.Start);
        host.Inhabitants.Add(asker);

        // known_only (R39): it believes something about every kind used here - nothing about whether it can be carried.
        foreach (var kind in Kinds)
        {
            asker.Beliefs.Set(kind, "hard", true, 0.8);
        }

        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        return (host, events);
    }

    private static SimulationHostFactory Factory()
    {
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        return new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, new MockDecisionPort(), "de");
    }

    /// <summary>Answers the first question that offers the wanted pair (either way round) with it; all others stay unanswered.</summary>
    private sealed class ChoosingPort : IDecisionPort
    {
        private readonly Queue<PortMessage> _ready = new();

        public (string A, string B)? Wants { get; set; }

        public (string Target, string Partner)? Chosen { get; private set; }

        public void Send(string requestId, string requestJson)
        {
            var request = ContractSerializer.Deserialize<DecisionRequest>(requestJson);
            if (Chosen is not null || Wants is not { } wants)
            {
                return;
            }

            var option = request.Options.FirstOrDefault(o => o.Action == Combine && o.Partners is { Count: 1 } p
                && ((o.Target == wants.A && p.Single() == wants.B) || (o.Target == wants.B && p.Single() == wants.A)));
            if (option is null)
            {
                return;
            }

            Chosen = (option.Target!, option.Partners.Single());
            _ready.Enqueue(new PortMessage(requestId, ContractSerializer.Serialize(new DecisionResponse
            {
                ContractVersion = ContractInfo.Version,
                RequestId = request.RequestId,
                Tick = request.Tick,
                OptionId = option.OptionId,
                Rationale = "x",
                Meta = new ResponseMeta { Source = ResponseMetaSource.Mock, Model = "mock", LatencyMs = 0, Attempts = 1 },
            }), false));
        }

        public IReadOnlyList<PortMessage> Receive(long tick)
        {
            var messages = _ready.ToList();
            _ready.Clear();
            return messages;
        }
    }
}
