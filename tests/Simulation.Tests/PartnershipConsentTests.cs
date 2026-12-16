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
/// A1390 PR2 (B9-4 R7): consent to a partnership - proposing is the first consent, the core asks the other one in its own
/// question (accept/decline towards who asked), both consents within the window and the rules still met make them partners;
/// a declined or lapsed proposal rests the pair, parting ends it. Saved and hashed.
/// </summary>
public sealed class PartnershipConsentTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-consent-" + Guid.NewGuid().ToString("N"));

    public PartnershipConsentTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void AProposalIsOfferedOnlyToTwoWhoMayBecomePartners()
    {
        var (host, _, a, b) = Fond();
        var family = host.Family!;
        Assert.True(family.Offers(a, FamilySystem.Propose, b));
        Assert.False(family.Offers(a, FamilySystem.End, b));

        b.Relationships.Set(a.Id, new Relation(0.1, 0.1, 0.5));
        Assert.False(family.Offers(a, FamilySystem.Propose, b));
    }

    [Fact]
    public void AProposalAsksTheOtherAndAYesMakesBothPartners()
    {
        var (host, port, a, b) = Fond();
        Propose(host, a, b);
        Assert.Single(host.Family!.Proposals);

        var request = AskedOf(host, port, b);
        Assert.Equal(DecisionsSystem.PartnershipProposed, request.Occasion);
        Assert.Equal(a.Id, request.Proposal!.Proposer);
        Assert.Null(request.Proposal.KnownName);
        Assert.Equal([FamilySystem.Accept, FamilySystem.Decline], request.Options.Select(o => o.Action).Order(StringComparer.Ordinal));
        Assert.All(request.Options, o => Assert.Equal(a.Id, o.Target));

        port.Answer(request, request.Options.Single(o => o.Action == FamilySystem.Accept));
        host.World.Step();

        Assert.Contains(b.Id, a.Partners);
        Assert.Contains(a.Id, b.Partners);
        Assert.Empty(host.Family.Proposals);
        Assert.True(host.Family.Offers(a, FamilySystem.End, b));
        Assert.False(host.Family.Offers(a, FamilySystem.Propose, b));
    }

    [Fact]
    public void ANoMakesNoPartnersAndThePairRests()
    {
        var (host, port, a, b) = Fond();
        Propose(host, a, b);
        var request = AskedOf(host, port, b);
        port.Answer(request, request.Options.Single(o => o.Action == FamilySystem.Decline));
        host.World.Step();

        Assert.Empty(a.Partners);
        Assert.Empty(b.Partners);
        Assert.Empty(host.Family!.Proposals);
        Assert.False(host.Family.Offers(a, FamilySystem.Propose, b));
        Assert.False(host.Family.Offers(b, FamilySystem.Propose, a));

        // After the rest the two may be offered it again.
        host.World.Run((host.Content.Family!.Partnership!.CooldownHours!.Value * host.World.Calendar.Settings.TicksPerHour) + 1);
        Assert.True(host.Family.Offers(a, FamilySystem.Propose, b));
    }

    [Fact]
    public void AYesAfterTheFondnessFadedMakesNoPartners()
    {
        var (host, port, a, b) = Fond();
        Propose(host, a, b);
        var request = AskedOf(host, port, b);

        // Between the question and the answer the rules no longer hold: the core checks once more.
        a.Relationships.Set(b.Id, new Relation(0.1, 0.1, 0.5));
        port.Answer(request, request.Options.Single(o => o.Action == FamilySystem.Accept));
        host.World.Step();

        Assert.Empty(a.Partners);
        Assert.Empty(b.Partners);
    }

    [Fact]
    public void AProposalNotAnsweredWithinTheWindowLapsesNeverASilentYes()
    {
        var (host, port, a, b) = Fond();
        Propose(host, a, b);
        _ = AskedOf(host, port, b);

        host.World.Run((host.Content.Family!.Partnership!.WindowHours * host.World.Calendar.Settings.TicksPerHour) + 2);

        Assert.Empty(host.Family!.Proposals);
        Assert.Empty(a.Partners);
        Assert.Empty(b.Partners);
        Assert.False(host.Family.Offers(a, FamilySystem.Propose, b));
    }

    [Fact]
    public void PartingEndsThePartnershipForBoth()
    {
        var (host, _, a, b) = Fond();
        a.Partners.Add(b.Id);
        b.Partners.Add(a.Id);
        var ended = new List<WorldEvent>();
        host.Inhabitants.Reported += e => ended.AddRange(e.Kind == FamilySystem.PartnershipEnded ? [e] : []);

        host.Inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionFinished, host.World.Tick, a.Id, FamilySystem.End, b.Id));

        Assert.Empty(a.Partners);
        Assert.Empty(b.Partners);
        var parted = Assert.Single(ended);
        Assert.Equal((a.Id, b.Id), (parted.InhabitantId, parted.TargetId));
    }

    [Fact]
    public void AnOpenProposalIsSavedAndHashed()
    {
        var (host, port, a, b) = Fond();
        host.World.Run(2);
        var before = host.World.StateHash();
        Propose(host, a, b);
        _ = AskedOf(host, port, b);
        Assert.NotEqual(before, host.World.StateHash());

        var path = Path.Combine(_directory, "proposal.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
        Assert.Equal(host.Family!.Proposals, loaded.Family!.Proposals);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
    }

    private static void Propose(SimulationHost host, Inhabitant a, Inhabitant b) =>
        host.Inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionFinished, host.World.Tick, a.Id, FamilySystem.Propose, b.Id));

    private static DecisionRequest AskedOf(SimulationHost host, HoldingPort port, Inhabitant asked)
    {
        for (var tick = 0; tick < 200; tick++)
        {
            if (port.Held.FirstOrDefault(r => r.Inhabitant.Id == asked.Id && r.Occasion == DecisionsSystem.PartnershipProposed) is { } request)
            {
                return request;
            }

            host.World.Step();
        }

        throw new InvalidOperationException("the one proposed to was not asked");
    }

    // Two adults 3 m apart, fond of each other beyond the data's thresholds.
    private static (SimulationHost Host, HoldingPort Port, Inhabitant A, Inhabitant B) Fond()
    {
        var port = new HoldingPort();
        var host = SimulationHost.CreateEmpty(ContentDirectory, 5, port, "de");
        var model = host.Content.InhabitantModel;
        for (var i = 1; i <= 2; i++)
        {
            host.Inhabitants.Add(new Inhabitant($"inh-00000{i}", i == 1 ? "female" : "male", 25, new Position(i * 3, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
                model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
                model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), model.WillToLive.Start));
        }

        var a = host.Inhabitants.All.First();
        var b = host.Inhabitants.All.Last();
        a.LifeStage = b.LifeStage = "adult";
        var fond = new Relation(0.9, 0.9, 0.5);
        a.Relationships.Set(b.Id, fond);
        b.Relationships.Set(a.Id, fond);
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
