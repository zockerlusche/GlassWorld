using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Family;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1390 PR3a (B9-4 R8): a wish for a child - only between partners who may (stage, health, will to live, not expecting, the
/// last birth long enough ago, below the cap); the partner is asked in its own question (child_wished, accept/decline); a yes
/// with the rules still met is one draw of the pair's own stream: a hit is an expectation (event child_expected, private),
/// a miss or a no rests the pair. A state, saved and hashed - no text and no picture between.
/// </summary>
public sealed class ChildWishTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-childwish-" + Guid.NewGuid().ToString("N"));

    public ChildWishTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void AWishForAChildIsOfferedOnlyToPartnersWhoMay()
    {
        var (host, _, a, b) = Partners();
        var family = host.Family!;
        Assert.True(family.Offers(a, FamilySystem.Wish, b));

        // Not partners: no wish.
        a.Partners.Remove(b.Id);
        Assert.False(family.Offers(a, FamilySystem.Wish, b));
        a.Partners.Add(b.Id);

        // Will to live below the minimum, or health below it where measured: no wish.
        var rule = host.Content.Family!.Child!;
        a.WillToLive = rule.MinWillToLive - 0.01;
        Assert.False(family.Offers(a, FamilySystem.Wish, b));
        a.WillToLive = 1;
        family.HealthOf = id => id == b.Id ? rule.MinHealth - 0.01 : 1;
        Assert.False(family.Offers(a, FamilySystem.Wish, b));
        family.HealthOf = null;

        // A youth never (the stage rule; and the romantic actions' protection rule).
        b.LifeStage = "youth";
        Assert.False(family.Offers(a, FamilySystem.Wish, b));
        b.LifeStage = "adult";
        Assert.True(family.Offers(a, FamilySystem.Wish, b));
    }

    [Fact]
    public void AWishAsksThePartnerAndAYesWithAHitIsAnExpectation()
    {
        var (host, port, a, b) = Partners();
        host.Content.Family!.Child!.ConceptionPermille = 1000;
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += e => events.AddRange(e.Kind == FamilySystem.ChildExpected ? [e] : []);

        Wish(host, a, b);
        var request = AskedOf(host, port, b);
        Assert.Equal(DecisionsSystem.ChildWished, request.Occasion);
        Assert.Equal(a.Id, request.Proposal!.Proposer);
        Assert.Equal([FamilySystem.AcceptChild, FamilySystem.DeclineChild], request.Options.Select(o => o.Action).Order(StringComparer.Ordinal));

        port.Answer(request, request.Options.Single(o => o.Action == FamilySystem.AcceptChild));
        host.World.Step();

        var expecting = Assert.Single(host.Family!.Expecting);
        Assert.Equal(host.Content.Family.Child.ExpectingDays * host.World.Calendar.TicksPerDay, expecting.DueTick - expecting.SinceTick);
        var expected = Assert.Single(events);
        Assert.Equal((a.Id, b.Id), (expected.InhabitantId, expected.TargetId));
        Assert.True(host.Family.IsExpecting(a.Id) && host.Family.IsExpecting(b.Id));

        // Expecting, nobody of the two is offered another wish.
        Assert.False(host.Family.Offers(a, FamilySystem.Wish, b));
        Assert.False(host.Family.Offers(b, FamilySystem.Wish, a));
    }

    [Fact]
    public void AYesWithAMissOrANoIsNoExpectationAndThePairRests()
    {
        var (host, port, a, b) = Partners();
        host.Content.Family!.Child!.ConceptionPermille = 0;
        Wish(host, a, b);
        var request = AskedOf(host, port, b);
        port.Answer(request, request.Options.Single(o => o.Action == FamilySystem.AcceptChild));
        host.World.Step();
        Assert.Empty(host.Family!.Expecting);
        Assert.False(host.Family.Offers(a, FamilySystem.Wish, b));

        var (host2, port2, c, d) = Partners();
        Wish(host2, c, d);
        var request2 = AskedOf(host2, port2, d);
        port2.Answer(request2, request2.Options.Single(o => o.Action == FamilySystem.DeclineChild));
        host2.World.Step();
        Assert.Empty(host2.Family!.Expecting);
        Assert.False(host2.Family.Offers(c, FamilySystem.Wish, d));
    }

    [Fact]
    public void AtTheCapNoWishIsOfferedNotEvenToPartnersWhoMay()
    {
        var (host, _, a, b) = Partners();
        var population = host.Content.Population!;
        var cap = population.Cap;
        try
        {
            population.Cap = host.Inhabitants.All.Count();
            Assert.False(host.Family!.Offers(a, FamilySystem.Wish, b));
            Assert.False(host.Decisions.ActionAllowed!(a, FamilySystem.Wish));
        }
        finally
        {
            population.Cap = cap;
        }
    }

    [Fact]
    public void AnExpectationIsSavedAndHashed()
    {
        var (host, port, a, b) = Partners();
        host.Content.Family!.Child!.ConceptionPermille = 1000;
        host.World.Run(2);
        Wish(host, a, b);
        var request = AskedOf(host, port, b);
        port.Answer(request, request.Options.Single(o => o.Action == FamilySystem.AcceptChild));
        host.World.Step();
        Assert.Single(host.Family!.Expecting);

        var path = Path.Combine(_directory, "expecting.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
        Assert.Equal(host.Family.Expecting, loaded.Family!.Expecting);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
    }

    private static void Wish(SimulationHost host, Inhabitant a, Inhabitant b) =>
        host.Inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionFinished, host.World.Tick, a.Id, FamilySystem.Wish, b.Id));

    private static DecisionRequest AskedOf(SimulationHost host, HoldingPort port, Inhabitant asked)
    {
        for (var tick = 0; tick < 200; tick++)
        {
            if (port.Held.FirstOrDefault(r => r.Inhabitant.Id == asked.Id && r.Occasion == DecisionsSystem.ChildWished) is { } request)
            {
                return request;
            }

            host.World.Step();
        }

        throw new InvalidOperationException("the partner was not asked");
    }

    // Two adult partners 3 m apart, fond of each other.
    private static (SimulationHost Host, HoldingPort Port, Inhabitant A, Inhabitant B) Partners()
    {
        var port = new HoldingPort();
        var host = SimulationHost.CreateEmpty(ContentDirectory, 5, port, "de");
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
        return (host, port, a, b);
    }

    /// <summary>Holds every request unanswered until the test answers one of them.</summary>
    private sealed class HoldingPort : IDecisionPort
    {
        private readonly Queue<PortMessage> _ready = new();

        public List<DecisionRequest> Held { get; } = [];

        public void Answer(DecisionRequest request, Option option) =>
            _ready.Enqueue(new PortMessage(request.RequestId, ContractSerializer.Serialize(new DecisionResponse
            {
                ContractVersion = ContractInfo.Version,
                RequestId = request.RequestId,
                Tick = request.Tick,
                OptionId = option.OptionId,
                Rationale = "x",
                Meta = new ResponseMeta { Source = ResponseMetaSource.Mock, Model = "mock", LatencyMs = 0, Attempts = 1 },
            }), false));

        public void Send(string requestId, string requestJson) => Held.Add(ContractSerializer.Deserialize<DecisionRequest>(requestJson));

        public IReadOnlyList<PortMessage> Receive(long tick)
        {
            var messages = _ready.ToList();
            _ready.Clear();
            return messages;
        }
    }
}
