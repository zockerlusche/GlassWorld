using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Family;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1391 PR3 (B9-5 R11): parents name their children by a choice of their own. name_person is offered only to a parent
/// towards its own child without a name; the decider's answer carries the name (name_text), and the core's final check
/// takes it only as a proper name, past the guard, and not the name of a living inhabitant - else the answer is dropped
/// (name_refused) and the child stays unnamed. A given name is known to both parents and is the event named, with causes.
/// </summary>
public sealed class ChildNamingTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void OnlyAParentMayNameItsOwnChildAndOnlyWhileItHasNoName()
    {
        var (host, _, a, b, child) = Family();
        var family = host.Family!;
        Assert.True(family.Offers(a, FamilySystem.NamePerson, child));
        Assert.True(family.Offers(b, FamilySystem.NamePerson, child));
        Assert.False(family.Offers(child, FamilySystem.NamePerson, a));
        Assert.False(family.Offers(a, FamilySystem.NamePerson, b));

        child.Name = "Tavi";
        Assert.False(family.Offers(a, FamilySystem.NamePerson, child));
    }

    [Fact]
    public void AProperNameIsGivenBothParentsKnowItAndTheEventNamesItsCause()
    {
        var (host, _, a, b, child) = Family();
        var named = new List<WorldEvent>();
        host.Inhabitants.Reported += e => named.AddRange(e.Kind == FamilySystem.Named ? [e] : []);

        Assert.Equal("Tavi", host.Family!.NameChild(host.World, a, child, "Tavi", "r-1", _ => true));
        Assert.Equal("Tavi", child.Name);
        Assert.Contains(child.Id, a.KnownNames);
        Assert.Contains(child.Id, b.KnownNames);
        var e = Assert.Single(named);
        Assert.Equal((a.Id, child.Id, "Tavi"), (e.InhabitantId, e.TargetId, e.Detail));
        Assert.Equal(["r-1"], e.Causes!.RequestIds);
        Assert.Equal("proper_name", e.Causes.Check);
    }

    [Fact]
    public void WhatALivingOneCallsThePlayerIsNoChildsName()
    {
        var (host, _, a, b, child) = Family();
        b.PlayerCalled = "Stimme";

        Assert.Null(host.Family!.NameChild(host.World, a, child, "Stimme", "r-1", _ => true));
        Assert.Null(child.Name);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("tavi")]
    [InlineData("Ta vi")]
    [InlineData("Taviotaviotaviotavi")]
    [InlineData("Ana")] // a living inhabitant's name
    [InlineData("Blocked")] // the guard refuses it
    public void AnythingButAFreeProperNameIsRefusedAndTheChildStaysUnnamed(string? proposed)
    {
        var (host, _, a, _, child) = Family();
        a.Name = "Ana";
        Assert.Null(host.Family!.NameChild(host.World, a, child, proposed, "r-1", text => text != "Blocked"));
        Assert.Null(child.Name);
    }

    [Fact]
    public void ADecidersAnswerWithAFreeNameNamesTheChildAndOneWithABadNameIsDropped()
    {
        var port = new HoldingPort();
        var (host, _, a, _, child) = Family(port);
        child.Activity = new Activity("idle", null, child.Position, 100_000); // awake, so a parent may turn to it
        a.Name = "Ana";

        var request = AskedWithNaming(host, port, a, child);
        port.Answer(request, request.Options.First(o => o.Action == FamilySystem.NamePerson && o.Target == child.Id), "Ana"); // a living one's name
        host.World.Step();
        Assert.Null(child.Name);
        Assert.Contains(host.Decisions.Log.Entries, e => e.RequestId == request.RequestId && e.Note == ReplayNotes.NameRefused);

        var again = AskedWithNaming(host, port, a, child);
        port.Answer(again, again.Options.First(o => o.Action == FamilySystem.NamePerson && o.Target == child.Id), "Mira");
        host.World.Step();

        // Review GWTL #51983-1: the name waits until the parent has carried out the naming by the child.
        Assert.Null(child.Name);
        Assert.Equal("Mira", host.Family!.PendingName(a.Id, child.Id));
        for (var tick = 0; tick < 2 * host.World.Calendar.Settings.TicksPerHour && child.Name is null; tick++)
        {
            host.World.Step();
        }

        Assert.Equal("Mira", child.Name);
        Assert.Null(host.Family.PendingName(a.Id, child.Id));
    }

    [Fact]
    public void AChosenNameWaitsSavedAndHashedAndLapsesIfTheChildWasNamedMeanwhile()
    {
        var (host, _, a, b, child) = Family();
        var before = host.World.StateHash();
        Assert.Equal("Tavi", host.Family!.ChooseName(host.World, a, child, "Tavi", "r-1", _ => true));
        Assert.Null(child.Name);
        Assert.NotEqual(before, host.World.StateHash());
        var state = host.Family.Capture();
        Assert.Equal([new SavedPendingName(a.Id, child.Id, "Tavi", "r-1")], state.PendingNames);

        host.Family.Restore(state with { PendingNames = null });
        Assert.Null(host.Family.PendingName(a.Id, child.Id));
        host.Family.Restore(state);
        Assert.Equal("Tavi", host.Family.PendingName(a.Id, child.Id));

        // The other parent named the child first: the waiting name lapses when the naming is done.
        Assert.Equal("Mira", host.Family.NameChild(host.World, b, child, "Mira", "r-2", _ => true));
        a.Activity = new Activity(FamilySystem.NamePerson, child.Id, child.Position, 1);
        for (var tick = 0; tick < host.World.Calendar.Settings.TicksPerHour && host.Family.PendingName(a.Id, child.Id) is not null; tick++)
        {
            host.World.Step();
        }

        Assert.Null(host.Family.PendingName(a.Id, child.Id));
        Assert.Equal("Mira", child.Name);
    }

    // The first request not yet answered that offers the parent to name its child; every other open one is answered with its
    // first option so the inhabitants are free to be asked again (a request already sent counts, however early it came).
    private static DecisionRequest AskedWithNaming(SimulationHost host, HoldingPort port, Inhabitant parent, Inhabitant child)
    {
        for (var tick = 0; tick < 600; tick++)
        {
            if (port.Open.FirstOrDefault(r => r.Inhabitant.Id == parent.Id && r.Options.Any(o => o.Action == FamilySystem.NamePerson && o.Target == child.Id)) is { } request)
            {
                return request;
            }

            foreach (var held in port.Open.ToList())
            {
                port.Answer(held, held.Options.First(), null);
            }

            if (tick % 30 == 0)
            {
                host.Decisions.Submit(new PlayerCommand(DecisionsSystem.InhabitantClicked, parent.Id));
            }

            host.World.Step();
        }

        // What was asked instead says why (the kind of request, who, the actions offered).
        var lastAsked = string.Join(" | ", port.Held.Skip(Math.Max(0, port.Held.Count - 6)).Select(r => $"{r.Inhabitant.Id} {r.Occasion ?? "-"} [{string.Join(",", r.Options.Select(o => o.Action + ":" + o.Target))}]"));
        throw new InvalidOperationException($"no naming option was offered (child name {child.Name ?? "none"}, requests {port.Held.Count}: {lastAsked})");
    }

    // Two adult partners and their newborn.
    private static (SimulationHost Host, HoldingPort Port, Inhabitant A, Inhabitant B, Inhabitant Child) Family(HoldingPort? port = null)
    {
        port ??= new HoldingPort();
        var host = SimulationHost.CreateEmpty(ContentDirectory, 5, port, "de");
        var model = host.Content.InhabitantModel;
        for (var i = 1; i <= 2; i++)
        {
            host.Inhabitants.Add(new Inhabitant($"inh-00000{i}", i == 1 ? "female" : "male", 25, new Position(i * 2, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
                model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
                model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0));
        }

        var a = host.Inhabitants.All.First();
        var b = host.Inhabitants.All.Last();
        a.LifeStage = b.LifeStage = "adult";
        TestData.Acquaint(a, b);
        a.Partners.Add(b.Id);
        b.Partners.Add(a.Id);
        var state = host.Family!.Capture();
        host.Family.Restore(state with { Expecting = [new SavedExpecting(a.Id, b.Id, host.World.Tick, host.World.Tick + 1)] });
        for (var t = 0; t < 2 * host.World.Calendar.TicksPerDay; t++)
        {
            host.World.Step();
            if (host.Inhabitants.All.Count() == 3)
            {
                return (host, port, a, b, host.Inhabitants.All.Last());
            }
        }

        throw new InvalidOperationException("no child was born");
    }

    /// <summary>Holds every request unanswered until the test answers one of them (with a proposed name).</summary>
    private sealed class HoldingPort : IDecisionPort
    {
        private readonly Queue<PortMessage> _ready = new();

        public List<DecisionRequest> Held { get; } = [];

        private readonly HashSet<string> _answered = new(StringComparer.Ordinal);

        /// <summary>The requests sent and not yet answered by the test.</summary>
        public IEnumerable<DecisionRequest> Open => Held.Where(r => !_answered.Contains(r.RequestId));

        public void Answer(DecisionRequest request, Option option, string? name)
        {
            _answered.Add(request.RequestId);
            _ready.Enqueue(new PortMessage(request.RequestId, ContractSerializer.Serialize(new DecisionResponse
            {
                ContractVersion = ContractInfo.Version,
                RequestId = request.RequestId,
                Tick = request.Tick,
                OptionId = option.OptionId,
                Rationale = "x",
                NameText = name,
                Meta = new ResponseMeta { Source = ResponseMetaSource.Mock, Model = "mock", LatencyMs = 0, Attempts = 1 },
            }), false));
        }

        public void Send(string requestId, string requestJson) => Held.Add(ContractSerializer.Deserialize<DecisionRequest>(requestJson));

        public IReadOnlyList<PortMessage> Receive(long tick)
        {
            var messages = _ready.ToList();
            _ready.Clear();
            return messages;
        }
    }
}
