using GlassWorld.Contracts;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Inventions;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3279 (GWTL #56516/#56523): a living tree is building material (wood) but rooted - a building step took it whole. What is
/// rooted is no building part (excludes_any in the data): the tree stays, the builder learns it is rooted, and the building
/// ends with the reason. The trunk of a felled tree stays a material.
/// </summary>
public sealed partial class BuildingTests
{
    [Fact]
    public void ARootedTreeIsNoBuildingPartTheBuilderLearnsItByTryingAndTheBuildingEnds()
    {
        var port = new ScriptedJobPort();
        var host = SimulationHost.CreateEmpty(EagerContent.Value, 31, new MockDecisionPort(), "de", port);
        var model = Content.Value.InhabitantModel;
        var needs = model.Needs.ToDictionary(n => n.Id, n => n.Id == "hunger" ? 0.0 : 1.0, StringComparer.Ordinal);
        host.Inhabitants.Add(new Inhabitant("inh-000001", "female", 1, new Position(0, 0), needs, model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), model.WillToLive.Start));
        host.Objects.Spawn(NearbyTypes[0], new Position(1, 0));
        var tree = host.Objects.Spawn("deciduous_tree", new Position(2, 0));
        var limit = (Content.Value.Inventions.Settings.Trigger.HoursBelow + 2) * host.World.Calendar.Settings.TicksPerHour;
        for (var i = 0; i < limit && !port.Submitted.Any(j => j.Kind == JobKind.Invention); i++)
        {
            host.World.Step();
        }

        var job = Assert.Single(port.Submitted, j => j.Kind == JobKind.Invention);
        Assert.Contains(job.Payload.Invention!.Materials, m => m.Type == "deciduous_tree");
        var approved = Approved(job);
        foreach (var step in approved.Result!.Invention!.Invention!.Steps)
        {
            step.Materials = ["deciduous_tree"];
        }

        port.Answer(job, approved);
        host.World.Step();
        var typeId = InventionSystem.TypeIdFor(job.RequestId);
        var events = Record(host);
        var plan = Plan();
        plan.Parts.Last().Material = "deciduous_tree";
        AnswerPlan(port, plan);
        RunUntil(host, () => host.Inventions.Builds.Single().GaveUp || host.Inventions.Builds.Single().BuiltObjectId is not null, 3000);

        // The tree still stands, nothing was built, and the building ended with the reason.
        var task = host.Inventions.Builds.Single();
        Assert.True(task.GaveUp);
        Assert.Null(task.BuiltObjectId);
        Assert.True(host.Objects.TryGet(tree.Id, out _), "the tree stays where it grows");
        Assert.Single(events, e => e.Kind == InventionSystem.BuildFailed && e.Detail == InventionSystem.NotTaken && e.TargetId == typeId);
        Assert.Single(events, e => e.Kind == InhabitantsSystem.ActionFinished && e.Action == Content.Value.Inventions.Build.Settings.StepAction && e.TargetId == tree.Id);

        // By trying it learned that the tree is rooted, and so no longer thinks of it as a building part.
        var builder = host.Inhabitants.Get("inh-000001");
        var stepAction = Content.Value.Inventions.Build.Settings.StepAction;
        var asks = host.Inhabitants.AskedBy(stepAction)!;
        var excluded = host.Inhabitants.ExcludedBy(stepAction);
        Assert.Equal(["rooted"], excluded);
        Assert.True(builder.Beliefs.TryGet("deciduous_tree", "rooted", out var rooted) && rooted.Value);
        Assert.True(InventionSystem.BelievedNeverBuilt(builder, "deciduous_tree", asks, excluded));
        Assert.False(InventionSystem.BelievedNeverBuilt(builder, "felled_trunk", asks, excluded), "what it holds no belief about stays a material");

        // One rule, by the truth: the felled trunk and wood are parts, no tree or bush that grows there.
        var rules = Content.Value.Actions.WithTruth(host.Types);
        Assert.Single(rules.Applying(stepAction, "felled_trunk"));
        Assert.Single(rules.Applying(stepAction, "dry_wood"));
        foreach (var grows in new[] { "deciduous_tree", "conifer_tree", "birch_tree", "fruit_tree", "palm_tree", "young_tree", "tree_stump", "hazel_bush" })
        {
            Assert.Empty(rules.Applying(stepAction, grows));
        }
    }
}
