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
    public void AnInventionOutWhenSavedGoesOutOnceAsBeforeAndTheLoadedWorldGoesOnLikeOneNeverSaved()
    {
        var port = new ScriptedJobPort();
        var host = World(port, 26);
        var limit = (Content.Value.Inventions.Settings.Trigger.HoursBelow + 2) * host.World.Calendar.Settings.TicksPerHour;
        for (var i = 0; i < limit && !port.Submitted.Any(j => j.Kind == JobKind.Invention); i++)
        {
            host.World.Step();
        }

        var job = Assert.Single(port.Submitted, j => j.Kind == JobKind.Invention);
        var again = new ScriptedJobPort();
        var loaded = JobsAfterLoad.Reload(host, EagerContent.Value, again, new MockDecisionPort());
        JobsAfterLoad.SentOnceAsBefore(port, again, job.RequestId);
        for (var t = 0; t < 120; t++)
        {
            host.World.Step();
            loaded.World.Step();
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        }
    }

    [Fact]
    public void APlanAndAPictureOutWhenSavedGoOutOnceAsBeforeAfterLoading()
    {
        var (host, port, _) = Invented(27);
        var plan = Assert.Single(port.Submitted, j => j.Kind == JobKind.Build_plan);
        var picture = Assert.Single(port.Submitted, j => j.Kind == JobKind.Image);
        var again = new ScriptedJobPort();
        JobsAfterLoad.Reload(host, EagerContent.Value, again, new MockDecisionPort());
        JobsAfterLoad.SentOnceAsBefore(port, again, plan.RequestId);
        JobsAfterLoad.SentOnceAsBefore(port, again, picture.RequestId);
    }

    [Fact]
    public void ASoundOutWhenSavedGoesOutOnceAsBeforeAfterLoading()
    {
        var (host, port, _) = Invented(28);
        AnswerPlan(port, Plan());
        RunUntil(host, () => port.Submitted.Any(j => j.Kind == JobKind.Sound), 3000);
        var sound = Assert.Single(port.Submitted, j => j.Kind == JobKind.Sound);
        var again = new ScriptedJobPort();
        JobsAfterLoad.Reload(host, EagerContent.Value, again, new MockDecisionPort());
        JobsAfterLoad.SentOnceAsBefore(port, again, sound.RequestId);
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
