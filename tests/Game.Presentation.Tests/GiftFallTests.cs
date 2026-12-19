using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;

namespace GlassWorld.Presentation.Tests;

/// <summary>A3114 (B2502, TH145): a laid gift sinks gently from the sky; with "reduce motion" it simply appears.</summary>
public sealed class GiftFallTests
{
    private static readonly LookGiftFall Fall = new() { HeightM = 6, Seconds = 2.5 };

    [Fact]
    public void ItStartsAtTheDataHeightAndComesToRestAtItsPlace()
    {
        Assert.Equal(6, GiftFall.Lift(Fall, 0, reduceMotion: false), 6);
        Assert.Equal(0, GiftFall.Lift(Fall, 2.5, reduceMotion: false));
        Assert.Equal(0, GiftFall.Lift(Fall, 60, reduceMotion: false));
        Assert.False(GiftFall.Done(Fall, 1, reduceMotion: false));
        Assert.True(GiftFall.Done(Fall, 2.5, reduceMotion: false));
    }

    [Fact]
    public void ItOnlyGoesDownAndSlowsToRestWithoutABounce()
    {
        var last = double.MaxValue;
        var lastStep = double.MaxValue;
        for (var i = 0; i <= 100; i++)
        {
            var lift = GiftFall.Lift(Fall, 2.5 * i / 100, reduceMotion: false);
            Assert.InRange(lift, 0, 6);
            Assert.True(lift <= last, $"step {i}: it rose again");
            var step = last == double.MaxValue ? double.MaxValue : last - lift;
            Assert.True(step <= lastStep + 1e-9, $"step {i}: it got faster - it should settle, not hit");
            (last, lastStep) = (lift, step);
        }
    }

    [Fact]
    public void WithReduceMotionOrWithoutDataTheGiftSimplyAppears()
    {
        Assert.Equal(0, GiftFall.Lift(Fall, 0, reduceMotion: true));
        Assert.True(GiftFall.Done(Fall, 0, reduceMotion: true));
        Assert.Equal(0, GiftFall.Lift(null, 0, reduceMotion: false));
        Assert.True(GiftFall.Done(null, 0, reduceMotion: false));
    }

    [Fact]
    public void TheShippedLookLetsGiftsFallCalmly()
    {
        var looks = ContractSerializer.Deserialize<LookObjects>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "look", "objects.json")));
        Assert.NotNull(looks.GiftFall);
        Assert.InRange(looks.GiftFall!.Seconds, 1, 6); // slow enough to see, short enough to stay calm
        Assert.InRange(looks.GiftFall.HeightM, 1, 20);
    }
}
