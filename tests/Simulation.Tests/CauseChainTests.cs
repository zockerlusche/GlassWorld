using System.Text.Json;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Family;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1390 PR5 (Bogen 34 R29, acceptance A2): every family event names its causes - the decider's requests (both consents),
/// the core's check, the stream and the value drawn, the event it follows from - and the run trace carries them, so
/// tools/trace_events/check_chain.py can find an event without a complete chain. A decider's choice keeps its request.
/// </summary>
public sealed class CauseChainTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "gw-causes-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void ADecidersChoiceKeepsItsRequestUntilItIsFinished()
    {
        var port = new HoldingPort();
        var (host, a, _) = Partners(port);
        host.Decisions.Submit(new PlayerCommand(DecisionsSystem.InhabitantClicked, a.Id));
        var request = Asked(host, port, a, r => true);
        var finished = new List<WorldEvent>();
        host.Inhabitants.Reported += e => finished.AddRange(e.Kind == InhabitantsSystem.ActionFinished && e.InhabitantId == a.Id ? [e] : []);

        var option = request.Options.First();
        a.Activity = null;
        port.Answer(request, option);
        host.World.Step();
        Assert.Equal(request.RequestId, (a.Activity ?? a.Planned)!.RequestId);

        // The choice runs to its end and its action_finished names the request (other finished actions of the routine do not).
        for (var t = 0; t < 1200 && !finished.Exists(e => e.RequestId == request.RequestId); t++)
        {
            host.World.Step();
        }

        Assert.Contains(finished, e => e.Action == option.Action && e.RequestId == request.RequestId);
        Assert.DoesNotContain(finished, e => e.RequestId is { } id && id != request.RequestId);
    }

    [Fact]
    public void PartnershipExpectationAndBirthNameTheirWholeChainAndTheTraceCarriesIt()
    {
        var port = new HoldingPort();
        var (host, a, b) = Partners(port);
        host.Content.Family!.Child!.ConceptionPermille = 1000;
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += e => events.AddRange(e.Causes is not null ? [e] : []);
        var trace = RunTraceWriter.Start(host, _folder, ContentDirectory, force: true);

        // The wish to stay together came from a decider's answer ("r-propose"); the partner answers it.
        a.Partners.Clear();
        b.Partners.Clear();
        host.Inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionFinished, host.World.Tick, a.Id, FamilySystem.Propose, b.Id) { RequestId = "r-propose" });
        var proposal = Asked(host, port, b, r => r.Occasion == DecisionsSystem.PartnershipProposed);
        port.Answer(proposal, proposal.Options.Single(o => o.Action == FamilySystem.Accept));
        host.World.Step();
        var partnered = Assert.Single(events, e => e.Kind == FamilySystem.Partnered).Causes!;
        Assert.Equal(["r-propose", proposal.RequestId], partnered.RequestIds);
        Assert.Equal("may_partner", partnered.Check);

        // The wish for a child came from the routine; the partner's yes and one draw make the expectation.
        host.Inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionFinished, host.World.Tick, a.Id, FamilySystem.Wish, b.Id));
        var wish = Asked(host, port, b, r => r.Occasion == DecisionsSystem.ChildWished);
        port.Answer(wish, wish.Options.Single(o => o.Action == FamilySystem.AcceptChild));
        host.World.Step();
        var expected = Assert.Single(events, e => e.Kind == FamilySystem.ChildExpected);
        Assert.Equal([EventCauses.Routine, wish.RequestId], expected.Causes!.RequestIds);
        Assert.Equal(("may_wish_child", $"family/conception/{a.Id}|{b.Id}"), (expected.Causes.Check, expected.Causes.Stream));
        Assert.NotNull(expected.Causes.Drawn);

        // The birth follows from that expectation (pair and tick) and the births' stream.
        var expecting = Assert.Single(host.Family!.Expecting);
        var state = host.Family.Capture();
        host.Family.Restore(state with { Expecting = [expecting with { DueTick = host.World.Tick + 1 }] });
        for (var t = 0; t < 2 * host.World.Calendar.TicksPerDay && !events.Exists(e => e.Kind == FamilySystem.Born); t++)
        {
            host.World.Step();
        }

        var born = Assert.Single(events, e => e.Kind == FamilySystem.Born).Causes!;
        Assert.Equal($"{FamilySystem.ChildExpected}:{expecting.A}|{expecting.B}@{expecting.SinceTick}", born.FromEvent);
        Assert.Equal(("expecting_due", "family/birth"), (born.Check, born.Stream));
        trace!.Dispose(); // closes the day file before it is read

        // The trace has the causes on the event lines and the answers as ai lines.
        var lines = Directory.GetFiles(Path.Combine(_folder, "trace"), "day-*.jsonl").SelectMany(File.ReadLines).Select(l => JsonDocument.Parse(l).RootElement).ToList();
        var partneredLine = Assert.Single(lines, l => l.GetProperty("t").GetString() == "event" && l.GetProperty("kind").GetString() == FamilySystem.Partnered);
        Assert.Equal(["r-propose", proposal.RequestId], partneredLine.GetProperty("causes").GetProperty("request_ids").EnumerateArray().Select(x => x.GetString()));
        Assert.Contains(lines, l => l.GetProperty("t").GetString() == "ai" && l.GetProperty("kind").GetString() == "Response" && l.GetProperty("request_id").GetString() == proposal.RequestId);
        Assert.Contains(lines, l => l.GetProperty("t").GetString() == "event" && l.GetProperty("kind").GetString() == FamilySystem.Born && l.GetProperty("causes").TryGetProperty("from_event", out _));
    }

    private static DecisionRequest Asked(SimulationHost host, HoldingPort port, Inhabitant asked, Func<DecisionRequest, bool> which)
    {
        var before = port.Held.Count;
        for (var tick = 0; tick < 200; tick++)
        {
            if (port.Held.Skip(before).FirstOrDefault(r => r.Inhabitant.Id == asked.Id && which(r)) is { } request)
            {
                return request;
            }

            host.World.Step();
        }

        throw new InvalidOperationException("not asked");
    }

    // Two adult partners 3 m apart, fond of each other.
    private static (SimulationHost Host, Inhabitant A, Inhabitant B) Partners(HoldingPort port)
    {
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
        var fond = new Relation(0.9, 0.9, 0.5);
        a.Relationships.Set(b.Id, fond);
        b.Relationships.Set(a.Id, fond);
        a.Met.Add(b.Id);
        b.Met.Add(a.Id);
        a.Partners.Add(b.Id);
        b.Partners.Add(a.Id);
        return (host, a, b);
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
