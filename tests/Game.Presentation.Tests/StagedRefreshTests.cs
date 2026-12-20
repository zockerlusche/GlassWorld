using GlassWorld.Presentation.Ui;

namespace GlassWorld.Presentation.Tests;

/// <summary>A3144 (B6 R18): one refill of the game screen runs one stage per frame, never all in the tick's frame.</summary>
public sealed class StagedRefreshTests
{
    [Fact]
    public void NothingRunsBeforeAStart()
    {
        var stages = new StagedRefresh(4);
        Assert.False(stages.Running);
        Assert.Null(stages.Next());
    }

    [Fact]
    public void AStartRunsEveryStageOnceInOrderOnePerFrame()
    {
        var stages = new StagedRefresh(4);
        stages.Start();
        var seen = new List<int>();
        while (stages.Next() is { } stage)
        {
            seen.Add(stage);
        }

        Assert.Equal([0, 1, 2, 3], seen);
        Assert.False(stages.Running);
        Assert.Null(stages.Next());
    }

    [Fact]
    public void ANewStartBeforeTheEndBeginsAgainFromTheFirstStage()
    {
        var stages = new StagedRefresh(4);
        stages.Start();
        Assert.Equal(0, stages.Next());
        Assert.Equal(1, stages.Next());
        stages.Start(); // a new core state while the last refill is half done: the list is taken anew first
        Assert.Equal(0, stages.Next());
        Assert.True(stages.Running);
    }

    [Fact]
    public void AtLeastOneStage() => Assert.Throws<ArgumentOutOfRangeException>(() => new StagedRefresh(0));
}
