using GlassWorld.Contracts;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3121 PR2 (GWTL #52073): the core never sends a decision request without an option - a request without one breaks the
/// contract (options minItems) and asks nothing. Found with feed and collect as decider options: after a failed action
/// aimed at an animal (the target is no thing), the failure question had no option left and the run stopped.
/// </summary>
public sealed class NoOptionNoRequestTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void AFailedAnimalActionWithNoOptionLeftAsksNothingAndTheWorldGoesOn()
    {
        var port = new CountingPort();
        var host = SimulationHost.CreateEmpty(ContentDirectory, 5, port, "de");
        var model = host.Content.InhabitantModel;
        var one = new Inhabitant("inh-000001", "female", 25, new Position(3, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0)
        {
            LifeStage = "adult",
        };
        host.Inhabitants.Add(one);

        // Nothing is left to offer: every action without a target rests, and there is nothing and nobody around.
        var until = host.World.Tick + (10 * host.World.Calendar.TicksPerDay);
        foreach (var action in host.Content.Vocabularies[VocabularyKind.Action].Entries.Where(e => e.Target == VocabularyEntryTarget.None))
        {
            one.Resting.Add(new RestingAction(action.Id, null, one.Position, until));
        }

        var opened = new List<WorldEvent>();
        host.Inhabitants.Reported += e => opened.AddRange(e.Kind == "question_opened" && e.InhabitantId == one.Id ? [e] : []);

        // Feeding an animal failed - the target is an animal (an id that is no thing in the world).
        host.Inhabitants.Report(new WorldEvent("action_cancelled", host.World.Tick, one.Id, "feed", "cre-000001") { Detail = "out_of_reach" });
        var hour = host.World.Calendar.Settings.TicksPerHour;
        for (var t = 0; t < hour; t++)
        {
            host.World.Step(); // before A3121: ContractViolationException TooFewItems at #/options
        }

        Assert.Equal(0, port.Sent);
        Assert.Empty(opened);
    }

    private sealed class CountingPort : IDecisionPort
    {
        public int Sent { get; private set; }

        public void Send(string requestId, string requestJson) => Sent++;

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
