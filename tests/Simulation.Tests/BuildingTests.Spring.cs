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
    private static readonly string[] StepAsks = ["portable", "building_material"];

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

        // By trying it learned that the spring is neither portable nor building material (only then does the step take
        // nothing), and so no longer thinks of it as a material.
        var builder = host.Inhabitants.Get("inh-000001");
        var asks = host.Inhabitants.AskedBy(Content.Value.Inventions.Build.Settings.StepAction)!;
        Assert.Equal(StepAsks, asks);
        Assert.True(builder.Beliefs.TryGet("spring_water", "portable", out var portable) && !portable.Value);
        Assert.True(builder.Beliefs.TryGet("spring_water", "building_material", out var material) && !material.Value);
        Assert.True(InventionSystem.BelievedNeverBuilt(builder, "spring_water", asks));

        // The flint it did build with: it learned what made that possible (it can carry it), never 'no building material'.
        Assert.True(builder.Beliefs.TryGet(NearbyTypes[0], "portable", out var carried) && carried.Value);
        Assert.False(builder.Beliefs.TryGet(NearbyTypes[0], "building_material", out _), "building with it never teaches it is no material");
        Assert.False(InventionSystem.BelievedNeverBuilt(builder, "dry_grass", asks), "what it holds no belief about stays a material");
        // A felled trunk it once wanted to pick up (believed not portable) stays: what it does not know never leaves it out.
        builder.Beliefs.Set("felled_trunk", "portable", false, 0.9, KnowledgeSources.Experienced, null, host.World.Tick);
        Assert.False(InventionSystem.BelievedNeverBuilt(builder, "felled_trunk", asks), "unknown building material never leaves it out");
        builder.Beliefs.Set("felled_trunk", "building_material", true, 0.9, KnowledgeSources.Heard, null, host.World.Tick);
        Assert.False(InventionSystem.BelievedNeverBuilt(builder, "felled_trunk", asks));
        builder.Beliefs.Set("felled_trunk", "building_material", false, 0.9, KnowledgeSources.Heard, null, host.World.Tick);
        Assert.True(InventionSystem.BelievedNeverBuilt(builder, "felled_trunk", asks), "only all believed missing leaves it out");

        // One rule: a step with what is portable and building material (wood) does what one with grass does - not twice.
        var stepAction = Content.Value.Inventions.Build.Settings.StepAction;
        Assert.Single(Content.Value.Actions.WithTruth(host.Types).Applying(stepAction, "dry_wood"));
        Assert.Single(Content.Value.Actions.WithTruth(host.Types).Applying(stepAction, "dry_grass"));
        Assert.Single(Content.Value.Actions.WithTruth(host.Types).Applying(stepAction, "felled_trunk"));
        Assert.Empty(Content.Value.Actions.WithTruth(host.Types).Applying(stepAction, "spring_water"));

        // Water scooped into a vessel is carried, and stays a material.
        Assert.True(host.Inhabitants.Fits(Content.Value.Inventions.Build.Settings.StepAction, "scooped_water"));
        Assert.False(host.Inhabitants.Fits(Content.Value.Inventions.Build.Settings.StepAction, "sea_water"));
        Assert.False(host.Inhabitants.Fits(Content.Value.Inventions.Build.Settings.StepAction, "waterhole"));
    }
}
