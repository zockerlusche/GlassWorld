using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Decisions;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3276 (GWTL #56354): the AI never chooses blind - every target and partner of an option (a thing, an inhabitant, an
/// animal) is described in the same request. On the island 64 things lie within 15 to 18 m while sight reaches 42 m, so
/// "the 64 nearest" left half the requests with a target nobody described; the placeholder world never showed it.
/// </summary>
public sealed class OptionTargetsTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void OnTheIslandOverTwoDaysNoOptionAimsAtSomethingItsRequestDoesNotDescribe()
    {
        var port = new RecordingPort(new MockDecisionPort());
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 1, port, "de", "start_island");
        var end = 2 * host.World.Calendar.TicksPerDay;
        while (host.World.Tick < end)
        {
            host.World.Step();
        }

        var requests = port.Requests.Select(json => ContractSerializer.Deserialize<DecisionRequest>(json)).ToList();
        Assert.True(requests.Count >= 20, $"only {requests.Count} requests in two days");
        Assert.Contains(requests, r => r.Perception.Objects.Count == DecisionsSystem.MaxPerceivedObjects); // the crowded case is there

        var blind = new List<string>();
        foreach (var request in requests)
        {
            var told = new HashSet<string>(StringComparer.Ordinal);
            told.UnionWith(request.Perception.Objects.Select(o => o.Id).OfType<string>());
            told.UnionWith(request.Perception.Inhabitants.Select(i => i.Id).OfType<string>());
            told.UnionWith(request.Perception.RememberedInhabitants?.Select(i => i.Id).OfType<string>() ?? []);
            told.UnionWith(request.Perception.Animals?.Select(a => a.Id).OfType<string>() ?? []);
            told.UnionWith(request.Inhabitant.Family?.Select(t => t.Other).OfType<string>() ?? []); // a missed child out of sight
            foreach (var option in request.Options)
            {
                foreach (var id in new[] { option.Target }.Concat(option.Partners))
                {
                    if (id is not null && (id.StartsWith("obj-", StringComparison.Ordinal) || id.StartsWith("inh-", StringComparison.Ordinal) || id.StartsWith("cre-", StringComparison.Ordinal)) && !told.Contains(id))
                    {
                        blind.Add($"{request.RequestId} {option.OptionId} {option.Action} -> {id}");
                    }
                }
            }
        }

        Assert.True(blind.Count == 0, $"{blind.Count} option targets not described, e.g.\n{string.Join('\n', blind.Take(8))}");

        // GWTL #56368: leaving options out must not be how the guard turns green - at most one request in a hundred leaves any out.
        // Counted by request, not by option (GWTL #56481): one question about a thing another has just picked up loses all its
        // options at that thing at once (4 on the island with A3272: eat, inspect, put_on, wash at the same dry wood).
        var leaving = host.Decisions.Log.Entries.Count(e => e.Kind == DecisionLogKind.Request && e.Note?.StartsWith("undescribed_options:", StringComparison.Ordinal) == true);
        Assert.True(leaving * 100 <= requests.Count, $"{leaving} requests left options out ({host.Decisions.UndescribedOptions} options) in {requests.Count} requests");
    }

    private sealed class RecordingPort(IDecisionPort inner) : IDecisionPort
    {
        public List<string> Requests { get; } = [];

        public void Send(string requestId, string requestJson)
        {
            Requests.Add(requestJson);
            inner.Send(requestId, requestJson);
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => inner.Receive(tick);
    }
}
