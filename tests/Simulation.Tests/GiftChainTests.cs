using System.Text.Json;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.Player;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3133 (B6 acceptance 1, GWTL #52548): the gift's whole chain is read from the run trace - futile effort, the call for help
/// (the suggestion), the gift, its perception (event noticed, once per inhabitant and thing, nothing reacting to it), the decision
/// on it and its use. Both ways of deciding: the routine (no request id) and the decider (the request offering the gift, the answer
/// choosing it, the use naming the request). No reaction is fixed in code: the trace only shows what the inhabitants did.
/// </summary>
public sealed class GiftChainTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "gw-giftchain-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void TheRoutinesWayEffortCallGiftNoticedDecisionUseStandInTheTrace()
    {
        var host = Thirsty(new MockDecisionPort(), out var thirsty);
        var trace = RunTraceWriter.Start(host, _folder, ContentDirectory, force: true)!;
        Assert.NotNull(Until(host, PlayerSystem.HelpNeeded, days: 2));
        var gift = Give(host, thirsty);
        var used = Until(host, InhabitantsSystem.ActionFinished, days: 1, target: gift);
        Assert.NotNull(used);
        trace.Dispose(); // closes the day file before it is read

        var lines = Lines();
        var (use, _) = Chain(host, lines, thirsty.Id, gift, used!.InhabitantId);
        Assert.False(use.TryGetProperty("request_id", out _), "the routine decided (no decider's request)");
    }

    [Fact]
    public void TheDecidersWayTheRequestOffersTheNoticedGiftAndTheUseNamesTheAnswer()
    {
        var port = new HoldingPort();
        var host = Thirsty(port, out var thirsty);
        var trace = RunTraceWriter.Start(host, _folder, ContentDirectory, force: true)!;
        Assert.NotNull(Until(host, PlayerSystem.HelpNeeded, days: 2));
        // The water is new to it: what it now sees asks the decider about the thing (unknown object), offering the gift;
        // it chooses it (the answer of the test stands for the decider's).
        var before = port.Held.Count;
        var gift = Give(host, thirsty);
        var request = Asked(host, port, thirsty, before, r => r.Options.Any(o => o.Target == gift));
        var option = request.Options.First(o => o.Target == gift);
        thirsty.Activity = null;
        thirsty.Planned = null;
        port.Answer(request, option);
        var used = Until(host, InhabitantsSystem.ActionFinished, days: 1, target: gift, requestId: request.RequestId);
        Assert.NotNull(used);
        trace.Dispose();

        var lines = Lines();
        var (use, decided) = Chain(host, lines, thirsty.Id, gift, thirsty.Id, request.RequestId);
        Assert.Equal(request.RequestId, use.GetProperty("request_id").GetString()); // the use names the decider's answer
        var asked = Assert.Single(lines, l => Is(l, "ai", "Request") && l.GetProperty("request_id").GetString() == request.RequestId);
        Assert.Contains(asked.GetProperty("options").EnumerateArray(), o => o.GetProperty("option_id").GetString() == option.OptionId && o.GetProperty("target").GetString() == gift);
        var answered = Assert.Single(lines, l => Is(l, "ai", "Response") && l.GetProperty("request_id").GetString() == request.RequestId);
        Assert.Equal(option.OptionId, answered.GetProperty("option_id").GetString());
        Assert.True(Tick(asked) >= Tick(decided), "the request came after the gift was noticed");
    }

    [Fact]
    public void AThingOfThePlayerIsNoticedOnceByEachWhoSeesItAndSavedAlike()
    {
        var host = Thirsty(new MockDecisionPort(), out var thirsty);
        var needs = host.Content.InhabitantModel.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal);
        var far = new Inhabitant("inh-000002", "male", 1, new Position(500, 500), needs, new Dictionary<string, double>(StringComparer.Ordinal), new Dictionary<string, double>(StringComparer.Ordinal), 0.8);
        host.Inhabitants.Add(far);
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += e => events.AddRange(e.Kind == PlayerSystem.Noticed ? [e] : []);
        var gift = Give(host, thirsty, drink: false);
        host.World.Run(20);

        var noticed = Assert.Single(events);
        Assert.Equal((thirsty.Id, gift), (noticed.InhabitantId, noticed.TargetId));

        // Saved and loaded: nobody notices it again, the far one notices it once it comes near.
        var path = Path.Combine(_folder, "noticed.db");
        Directory.CreateDirectory(_folder);
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        var again = new List<WorldEvent>();
        loaded.Inhabitants.Reported += e => again.AddRange(e.Kind == PlayerSystem.Noticed ? [e] : []);
        loaded.Objects.TryGet(gift, out var thing);
        loaded.Inhabitants.Get(far.Id).Position = new Position(thing!.Position.X + 1, thing.Position.Z);
        loaded.World.Run(5);
        Assert.Equal([far.Id], again.Select(e => e.InhabitantId));
    }

    // The chain on the trace, in order: futile searches -> help_needed -> gift_placed -> noticed -> action_started -> finished.
    private static (JsonElement Use, JsonElement Noticed) Chain(SimulationHost host, List<JsonElement> lines, string caller, string gift, string user, string? requestId = null)
    {
        var search = host.Content.GiftRules.SearchActions.ToHashSet(StringComparer.Ordinal);
        var call = lines.First(l => Is(l, "event", PlayerSystem.HelpNeeded) && Who(l) == caller); // the first call (it may come again)
        var effort = lines.Where(l => Is(l, "event", InhabitantsSystem.ActionFinished) && Who(l) == caller
            && l.TryGetProperty("action", out var a) && search.Contains(a.GetString()!) && Tick(l) <= Tick(call)).ToList();
        Assert.True(effort.Count >= host.Content.GiftRules.FutileAttemptsThreshold, $"futile searches before the call: {effort.Count}");
        var placed = Assert.Single(lines, l => Is(l, "event", PlayerSystem.GiftPlaced) && Target(l) == gift);
        var noticed = Assert.Single(lines, l => Is(l, "event", PlayerSystem.Noticed) && Who(l) == user && Target(l) == gift);
        var use = lines.First(l => Is(l, "event", InhabitantsSystem.ActionFinished) && Who(l) == user && Target(l) == gift
            && (requestId is null || (l.TryGetProperty("request_id", out var r) && r.GetString() == requestId)));
        var start = lines.Last(l => Is(l, "event", InhabitantsSystem.ActionStarted) && Who(l) == user && Target(l) == gift && Tick(l) <= Tick(use));
        Assert.True(Tick(call) <= Tick(placed) && Tick(placed) <= Tick(noticed) && Tick(noticed) <= Tick(start) && Tick(start) <= Tick(use),
            $"order: call {Tick(call)}, gift {Tick(placed)}, noticed {Tick(noticed)}, decision {Tick(start)}, use {Tick(use)}");
        return (use, noticed);
    }

    private List<JsonElement> Lines() =>
        [.. Directory.GetFiles(Path.Combine(_folder, "trace"), "day-*.jsonl").Order(StringComparer.Ordinal).SelectMany(File.ReadLines).Select(l => JsonDocument.Parse(l).RootElement)];

    private static bool Is(JsonElement line, string type, string kind) =>
        line.GetProperty("t").GetString() == type && line.TryGetProperty("kind", out var k) && k.GetString() == kind;

    private static string? Who(JsonElement line) => line.TryGetProperty("who", out var w) ? w.GetString() : null;

    private static string? Target(JsonElement line) => line.TryGetProperty("target", out var t) ? t.GetString() : null;

    private static long Tick(JsonElement line) => line.GetProperty("tick").GetInt64();

    // Water placed 4 m from the thirsty one (or, without drinking in mind, a stone's throw away).
    private static string Give(SimulationHost host, Inhabitant near, bool drink = true)
    {
        var at = near.Position;
        var result = host.Decisions.Submit(new PlayerCommand(PlayerSystem.PlaceGift, null) { TypeId = drink ? "spring_water" : "flint", X = at.X, Z = at.Z + 4 });
        Assert.True(result.Accepted, result.ReasonKey);
        var placed = Until(host, PlayerSystem.GiftPlaced, days: 0.01);
        Assert.NotNull(placed);
        return placed!.TargetId!;
    }

    private static SimulationHost Thirsty(IDecisionPort port, out Inhabitant inhabitant)
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 1, port, "de");
        var needs = host.Content.InhabitantModel.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal);
        needs["thirst"] = 0.05;
        inhabitant = new Inhabitant("inh-000001", "female", 1, new Position(0, 0), needs, new Dictionary<string, double>(StringComparer.Ordinal), new Dictionary<string, double>(StringComparer.Ordinal), 0.8);
        host.Inhabitants.Add(inhabitant);
        return host;
    }

    private static WorldEvent? Until(SimulationHost host, string kind, double days, string? target = null, string? requestId = null)
    {
        var seq = host.Inhabitants.LastEventSeq;
        for (long t = 0; t < (long)(host.World.Calendar.TicksPerDay * days); t++)
        {
            host.World.Step();
            var found = host.Inhabitants.EventsSince(seq).Select(e => e.Event)
                .FirstOrDefault(e => e.Kind == kind && (target is null || e.TargetId == target) && (requestId is null || e.RequestId == requestId));
            if (found is not null)
            {
                return found;
            }

            seq = host.Inhabitants.LastEventSeq;
        }

        return null;
    }

    private static DecisionRequest Asked(SimulationHost host, HoldingPort port, Inhabitant asked, int before, Func<DecisionRequest, bool> which)
    {
        for (var tick = 0; tick < 200; tick++)
        {
            if (port.Held.Skip(before).FirstOrDefault(r => r.Inhabitant.Id == asked.Id && which(r)) is { } request)
            {
                return request;
            }

            host.World.Step();
        }

        throw new InvalidOperationException("not asked with the gift among the options: " + string.Join(" | ", port.Held.Skip(before).Select(r =>
            $"{r.Inhabitant.Id} {r.Occasion} [{string.Join(", ", r.Options.Select(o => o.Action + ":" + o.Target))}]")));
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
