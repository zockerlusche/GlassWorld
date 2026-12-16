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
/// A1390 PR1 (B9-4, R7, R25): the family frame - who may court and become partners, the protection rules for children,
/// youths and close kin (never offered; an answer with one anyway is refused and logged youth_protection or close_kin), the population
/// cap, and the partners kept in the save and the hash.
/// </summary>
public sealed class FamilyRulesTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-family-" + Guid.NewGuid().ToString("N"));

    public FamilyRulesTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void RomanticActionsAreOfferedOnlyToThoseWhoMayCourtAndAWishForAChildNotAtTheCap()
    {
        var (host, _) = World(new HoldingPort());
        var rules = Rules(host);
        var (a, b) = Pair(host);
        a.LifeStage = "adult";
        Assert.True(rules.MayOffer(a, "court", 2));
        foreach (var stage in new[] { "baby", "toddler", "child", "youth" })
        {
            a.LifeStage = stage;
            Assert.False(rules.MayOffer(a, "court", 2), stage);
            Assert.False(rules.MayOffer(a, "propose_partnership", 2), stage);
            Assert.True(rules.MayOffer(a, "talk_to", 2), stage);
        }

        // The cap (R25): at it a wish for a child is not offered at all - so no wish is ever refused.
        a.LifeStage = "adult";
        var cap = host.Content.Population!.Cap!.Value;
        Assert.True(rules.MayOffer(a, "wish_child", cap - 1));
        Assert.False(rules.MayOffer(a, "wish_child", cap));
        Assert.True(rules.MayOffer(a, "talk_to", cap));

        // And through the host: the decisions' offer filter says the same.
        a.LifeStage = "youth";
        Assert.False(host.Decisions.ActionAllowed!(a, "court"));
        Assert.Null(host.Decisions.Refusal!(b, "talk_to", a));
        Assert.Equal(ReplayNotes.YouthProtection, host.Decisions.Refusal!(b, "court", a));
    }

    [Fact]
    public void TwoMayBecomePartnersOnlyWhenBothAreFondOfEachOtherNotKinAndFree()
    {
        var (host, _) = World(new HoldingPort());
        var (a, b) = Pair(host);
        a.LifeStage = b.LifeStage = "adult";
        var rule = host.Content.Family!.Partnership!;
        var fond = new Relation(rule.MinAffection, rule.MinTrust, 0.5);
        var rules = Rules(host);

        Assert.False(rules.MayPartner(a, b));
        a.Relationships.Set(b.Id, fond);
        Assert.False(rules.MayPartner(a, b));
        b.Relationships.Set(a.Id, fond with { Trust = rule.MinTrust - 0.01 });
        Assert.False(rules.MayPartner(a, b));
        b.Relationships.Set(a.Id, fond);
        Assert.True(rules.MayPartner(a, b));

        // Not with a youth, not between siblings, not beyond the most partners each.
        b.LifeStage = "youth";
        Assert.False(rules.MayPartner(a, b));
        b.LifeStage = "adult";
        Assert.False(Rules(host, new KinView(a.Id, b.Id, "sibling")).MayPartner(a, b));
        a.Partners.Add("inh-000099");
        Assert.False(rules.MayPartner(a, b));
    }

    [Fact]
    public void AnAnswerWithARomanticOptionTowardsAYouthIsRefusedAndLogged()
    {
        // The decider answers an offered option towards the other (whatever the needs: a meeting option for a stranger).
        // Between offer and answer that option counts as romantic and the other as a youth: the core refuses the answer.
        var port = new HoldingPort();
        var (host, _) = World(port);
        var (a, b) = Pair(host);
        var (request, option) = Offered(host, port, a, b);

        var family = Romantic(host, option.Action);
        host.Decisions.Refusal = new FamilyRules(family, host.Content.Population, new KinView()).RefusalOf;
        b.LifeStage = "youth";
        port.Answer(request, option);
        host.World.Step();

        Assert.Contains(host.Decisions.Log.Entries, e => e.Kind == DecisionLogKind.Discarded && e.RequestId == request.RequestId && e.Note == ReplayNotes.YouthProtection);
        Assert.DoesNotContain(host.Decisions.Log.Entries, e => e.Kind == DecisionLogKind.Response && e.RequestId == request.RequestId);
    }

    [Fact]
    public void AnAnswerWithARomanticOptionTowardsCloseKinIsRefusedAndLogged()
    {
        var port = new HoldingPort();
        var (host, _) = World(port);
        var (a, b) = Pair(host);
        var (request, option) = Offered(host, port, a, b);

        // Both adults, but siblings by the family view: refused all the same.
        a.LifeStage = b.LifeStage = "adult";
        var family = Romantic(host, option.Action);
        host.Decisions.Refusal = new FamilyRules(family, host.Content.Population, new KinView(a.Id, b.Id, "sibling")).RefusalOf;
        port.Answer(request, option);
        host.World.Step();

        Assert.Contains(host.Decisions.Log.Entries, e => e.Kind == DecisionLogKind.Discarded && e.RequestId == request.RequestId && e.Note == ReplayNotes.CloseKin);
        Assert.DoesNotContain(host.Decisions.Log.Entries, e => e.Kind == DecisionLogKind.Response && e.RequestId == request.RequestId);
    }

    [Fact]
    public void PartnersAreHashedAndTheSaveKeepsThem()
    {
        var (host, _) = World(new HoldingPort());
        var (a, b) = Pair(host);
        host.World.Run(2);
        var before = host.World.StateHash();
        a.Partners.Add(b.Id);
        b.Partners.Add(a.Id);
        Assert.NotEqual(before, host.World.StateHash());

        var path = Path.Combine(_directory, "partners.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
        Assert.Equal([b.Id], loaded.Inhabitants.Get(a.Id).Partners);
        Assert.Equal([a.Id], loaded.Inhabitants.Get(b.Id).Partners);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
    }

    private static FamilyRules Rules(SimulationHost host, IFamilyView? view = null) =>
        new(host.Content.Family!, host.Content.Population, view ?? new KinView());

    // The data's family settings with only this action counting as romantic.
    private static FamilySettings Romantic(SimulationHost host, string action) =>
        new() { ContractVersion = host.Content.Family!.ContractVersion, RomanticActions = [action], Partnership = host.Content.Family.Partnership };

    private static (Inhabitant A, Inhabitant B) Pair(SimulationHost host) => (host.Inhabitants.All.First(), host.Inhabitants.All.Last());

    private static (DecisionRequest Request, Option Option) Offered(SimulationHost host, HoldingPort port, Inhabitant asker, Inhabitant other)
    {
        var answered = new HashSet<string>(StringComparer.Ordinal);
        for (var tick = 0; tick < 400; tick++)
        {
            if (port.Held.FirstOrDefault(r => r.Inhabitant.Id == asker.Id && r.Options.Any(o => o.Target == other.Id)) is { } request)
            {
                return (request, request.Options.First(o => o.Target == other.Id));
            }

            // Any other question is answered with its first option, so time goes on and the next one comes.
            foreach (var held in port.Held.Where(r => answered.Add(r.RequestId)))
            {
                port.Answer(held, held.Options.FirstOrDefault(o => o.Action == "idle") ?? held.Options.First());
            }

            if (tick % 20 == 0)
            {
                host.Decisions.Submit(new PlayerCommand(DecisionsSystem.InhabitantClicked, asker.Id));
            }

            host.World.Step();
        }

        throw new InvalidOperationException("no option towards the other was offered: " + string.Join(" | ", port.Held.Select(r => r.Inhabitant.Id + "@" + r.Tick + ": " + string.Join(",", r.Options.Select(o => o.Action + ">" + o.Target)))));
    }

    // Two strangers 8 m apart, both wanting company (the meeting options' conditions): an option towards the other comes up.
    private static (SimulationHost Host, HoldingPort Port) World(HoldingPort port)
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 5, port, "de");
        var model = host.Content.InhabitantModel;
        for (var i = 1; i <= 2; i++)
        {
            host.Inhabitants.Add(new Inhabitant($"inh-00000{i}", i == 1 ? "female" : "male", 25, new Position(i * 8, 0), model.Needs.ToDictionary(n => n.Id, n => n.Id == "company" ? 0.3 : 1.0, StringComparer.Ordinal),
                model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
                model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), model.WillToLive.Start));
        }

        return (host, port);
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

    /// <summary>A family view with one kin tie (both directions), or none.</summary>
    private sealed class KinView(string? a = null, string? b = null, string relation = "sibling") : IFamilyView
    {
        public IReadOnlyList<FamilyTie> FamilyOf(string inhabitantId) =>
            inhabitantId == a && b is not null ? [new FamilyTie { Other = b, Relation = relation, Deceased = false }]
            : inhabitantId == b && a is not null ? [new FamilyTie { Other = a, Relation = relation, Deceased = false }]
            : [];

        public IReadOnlyList<FamilyNode> Tree(string inhabitantId, int generations) => [];

        public double? ReputationOf(string inhabitantId) => null;

        public string? SettlementOf(string inhabitantId) => null;

        public IReadOnlyList<CultureEntry> CultureKnownBy(string inhabitantId) => [];
    }
}
