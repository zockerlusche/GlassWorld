using GlassWorld.Contracts;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Inventions;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3265 (GWTL #55629 E, from A3261): a building took the camp's springs as material (seed 1, day 7) and left everyone
/// without water. What nobody can carry off into a building stays where it is: the builder learns it by trying, and the
/// building ends with that reason instead of waiting for days.
/// </summary>
public sealed partial class BuildingTests
{
    [Fact]
    public void ASpringIsNoBuildingMaterialTheBuilderLearnsItByTryingAndTheBuildingEnds()
    {
        var port = new ScriptedJobPort();
        var host = SimulationHost.CreateEmpty(EagerContent.Value, 31, new MockDecisionPort(), "de", port);
        var model = Content.Value.InhabitantModel;
        // Hungry, not thirsty: the spring beside it is nothing it needs now, so the wish is the hunger's.
        var needs = model.Needs.ToDictionary(n => n.Id, n => n.Id == "hunger" ? 0.0 : 1.0, StringComparer.Ordinal);
        host.Inhabitants.Add(new Inhabitant("inh-000001", "female", 1, new Position(0, 0), needs, model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), model.WillToLive.Start));
        host.Objects.Spawn(NearbyTypes[0], new Position(1, 0));
        var spring = host.Objects.Spawn("spring_water", new Position(2, 0));
        var limit = (Content.Value.Inventions.Settings.Trigger.HoursBelow + 2) * host.World.Calendar.Settings.TicksPerHour;
        for (var i = 0; i < limit && !port.Submitted.Any(j => j.Kind == JobKind.Invention); i++)
        {
            host.World.Step();
        }

        var job = Assert.Single(port.Submitted, j => j.Kind == JobKind.Invention);
        Assert.Contains(job.Payload.Invention!.Materials, m => m.Type == "spring_water");
        var approved = Approved(job);
        foreach (var step in approved.Result!.Invention!.Invention!.Steps)
        {
            step.Materials = ["spring_water"];
        }

        port.Answer(job, approved);
        host.World.Step();
        var typeId = InventionSystem.TypeIdFor(job.RequestId);
        Assert.True(host.Types.Contains(typeId));
        var events = Record(host);
        var plan = Plan();
        plan.Parts.Last().Material = "spring_water";
        AnswerPlan(port, plan);
        RunUntil(host, () => host.Inventions.Builds.Single().GaveUp || host.Inventions.Builds.Single().BuiltObjectId is not null, 3000);

        // The spring is still there, nothing stands, and the building ended with the reason - not after the give-up hours.
        var task = host.Inventions.Builds.Single();
        Assert.True(task.GaveUp);
        Assert.Null(task.BuiltObjectId);
        Assert.True(host.Objects.TryGet(spring.Id, out _), "the spring stays where it is");
        Assert.Single(events, e => e.Kind == InventionSystem.BuildFailed && e.Detail == InventionSystem.NotTaken && e.TargetId == typeId);
        Assert.DoesNotContain(events, e => e.Kind == InventionSystem.Built);
        var tried = Assert.Single(events, e => e.Kind == InhabitantsSystem.ActionFinished && e.Action == Content.Value.Inventions.Build.Settings.StepAction && e.TargetId == spring.Id);
        var planned = Assert.Single(events, e => e.Kind == InventionSystem.BuildPlanned).Tick;
        Assert.True(tried.Tick - planned < (Content.Value.Inventions.Build.Settings.HelpAfterHours ?? 1) * host.World.Calendar.Settings.TicksPerHour);

        // By trying it learned what the step asks and the spring lacks; so it no longer thinks of it as a material.
        var builder = host.Inhabitants.Get("inh-000001");
        foreach (var asked in host.Inhabitants.AskedBy(Content.Value.Inventions.Build.Settings.StepAction)!)
        {
            Assert.True(builder.Beliefs.TryGet("spring_water", asked, out var belief) && !belief.Value, asked);
        }

        var asks = host.Inhabitants.AskedBy(Content.Value.Inventions.Build.Settings.StepAction);
        Assert.True(InventionSystem.BelievedNeverBuilt(builder, "spring_water", asks));
        Assert.False(InventionSystem.BelievedNeverBuilt(builder, "dry_grass", asks), "what it holds no such belief about stays a material");
        builder.Beliefs.Set("dry_grass", "portable", false, 0.9, KnowledgeSources.Heard, null, host.World.Tick);
        Assert.False(InventionSystem.BelievedNeverBuilt(builder, "dry_grass", asks), "one property believed missing is not all");

        // Water scooped into a vessel is carried, and stays a material.
        Assert.True(host.Inhabitants.Fits(Content.Value.Inventions.Build.Settings.StepAction, "scooped_water"));
        Assert.False(host.Inhabitants.Fits(Content.Value.Inventions.Build.Settings.StepAction, "sea_water"));
        Assert.False(host.Inhabitants.Fits(Content.Value.Inventions.Build.Settings.StepAction, "waterhole"));
    }
}
