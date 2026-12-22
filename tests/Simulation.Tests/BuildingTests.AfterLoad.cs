using GlassWorld.Contracts;
using GlassWorld.Simulation.Decisions;

namespace GlassWorld.Simulation.Tests;

/// <summary>A3222 (A3102 acceptance L11681): a job out with the AI when the game was saved goes on after loading.</summary>
public sealed partial class BuildingTests
{
    [Fact]
    public void AnOpenPlanGoesOutAgainAfterLoadingWithTheSameIdAndLineAndTheInventionIsBuilt()
    {
        var (host, port, typeId) = Invented(24);
        var planJob = Assert.Single(port.Submitted, j => j.Kind == JobKind.Build_plan);
        var line = port.Json[planJob.RequestId];
        var logged = host.Inventions.Log.Entries.Count;

        host.ResendPendingAfterLoad();

        Assert.Equal(2, port.SubmittedIds.Count(id => id == planJob.RequestId));
        Assert.Equal(line, port.Json[planJob.RequestId]);
        Assert.Equal(logged, host.Inventions.Log.Entries.Count);
        Assert.Equal(planJob.RequestId, host.Inventions.Builds.Single().RequestId);

        AnswerPlan(port, Plan());
        RunUntil(host, () => host.Inventions.Builds.Single().BuiltObjectId is not null, 3000);
        Assert.True(host.Objects.TryGet(host.Inventions.Builds.Single().BuiltObjectId!, out var built));
        Assert.Equal(typeId, built.TypeId);
    }

    [Fact]
    public void AnOpenPlanWhoseLineTheLogNoLongerKeepsIsAskedAnewInsteadOfHanging()
    {
        // A request older than the log's window (or a save from before) is kept only as its fingerprint: it cannot go
        // out as it was, so the plan is asked anew with a new id - never left waiting for an answer that cannot come.
        var (host, port, _) = Invented(25);
        var lost = Assert.Single(port.Submitted, j => j.Kind == JobKind.Build_plan);
        // The log's own window: with no whole ticks kept, the next entry leaves every older request as its fingerprint.
        host.Inventions.Log.FullRequestTicks = 0;
        host.Inventions.Log.Add(new DecisionLogEntry(DecisionLogKind.JobDiscarded, "window", host.World.Tick + 1, "{}", null));
        Assert.DoesNotContain(lost.RequestId, host.Inventions.Log.WholeRequests().Keys);

        host.ResendPendingAfterLoad();
        Assert.Equal(1, port.SubmittedIds.Count(id => id == lost.RequestId));
        host.World.Step();

        var anew = port.Submitted.Last(j => j.Kind == JobKind.Build_plan);
        Assert.NotEqual(lost.RequestId, anew.RequestId);
        Assert.Equal(anew.RequestId, host.Inventions.Builds.Single().RequestId);
    }
}
