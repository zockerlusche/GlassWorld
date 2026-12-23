using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inventions;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3267 (GWTL #55676): the plan check measures parts as they are drawn - for new plans only. A building whose plan an
/// older world accepted under the old rule is neither checked again after loading nor refused; it is built to the end.
/// </summary>
public sealed partial class BuildingTests
{
    [Fact]
    public void APlanTheOldRuleAcceptedIsNotRefusedAfterLoadingAndTheBuildingIsFinished()
    {
        var port = new ScriptedJobPort();
        var host = World(port, 33);
        var limit = (Content.Value.Inventions.Settings.Trigger.HoursBelow + 2) * host.World.Calendar.Settings.TicksPerHour;
        for (var i = 0; i < limit && !port.Submitted.Any(j => j.Kind == JobKind.Invention); i++)
        {
            host.World.Step();
        }

        // A flat invention, like L12085's protective wall: 0.3 m deep.
        var job = Assert.Single(port.Submitted, j => j.Kind == JobKind.Invention);
        var approved = Approved(job);
        var invention = approved.Result!.Invention!.Invention!;
        invention.SizeM.Z = 0.3;
        port.Answer(job, approved);
        host.World.Step();
        var typeId = InventionSystem.TypeIdFor(job.RequestId);
        var events = Record(host);
        AnswerPlan(port, Plan());
        RunUntil(host, () => events.Any(e => e.Kind == InventionSystem.BuildPlanned), 200);

        // A cylinder 0.6 m wide in x and 0.3 m in z: the old rule measured x/2 and z/2 and took it; it is drawn round,
        // 0.6 m across in z as well, and the exact check refuses it as a new plan.
        var old = Plan();
        old.Parts.First().Shape = "cylinder";
        old.Parts.First().SizeM = new SizeM2 { X = 0.6, Y = 0.2, Z = 0.3 };
        var rules = Content.Value.Inventions;
        Assert.Contains(BuildPlanCheck.OutOfBounds, BuildPlanCheck.Check(old, invention, rules.Build.Kit, rules.Build.Settings, rules.Settings.Limits.MaxParts));

        // As if saved by an older version that had accepted it: its building carries that plan in the save game.
        var state = StateCodec.Capture(host);
        var json = System.Text.Json.JsonSerializer.Serialize(old);
        var inventions = state.Inventions!;
        var older = state with { Inventions = inventions with { Builds = [.. inventions.Builds!.Select(b => b.TypeId == typeId ? b with { PlanJson = json } : b)] } };
        var path = Path.Combine(_directory, "old-plan.db");
        SaveGameStore.Save(path, older);
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(EagerContent.Value, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(ContentSet.Load(EagerContent.Value), settings, new MockDecisionPort(), "de", new ScriptedJobPort()), SaveGameStore.Load(path));
        var after = Record(loaded);
        Assert.Equal("cylinder", InventionSystem.PlanOf(loaded.Inventions.Builds.Single().PlanJson!).Parts.First().Shape);
        RunUntil(loaded, () => loaded.Inventions.Builds.Single().BuiltObjectId is not null, 3000);
        Assert.DoesNotContain(after, e => e.Kind == InventionSystem.BuildPlanRejected);
        Assert.False(loaded.Inventions.Builds.Single().GaveUp);
    }
}
