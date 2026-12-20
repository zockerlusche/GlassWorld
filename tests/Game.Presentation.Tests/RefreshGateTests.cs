using GlassWorld.Presentation.Ui;

namespace GlassWorld.Presentation.Tests;

/// <summary>A3144 (B6 R18): the game screen refills its lists only for something new, at most once per interval.</summary>
public sealed class RefreshGateTests
{
    private const double FrameMs = 16;

    [Fact]
    public void TheFirstFrameFillsThenNothingNewMeansNoRefill()
    {
        var gate = new RefreshGate(250);
        Assert.True(gate.Due(FrameMs, 10, newEvents: false));
        for (var frame = 0; frame < 600; frame++)
        {
            Assert.False(gate.Due(FrameMs, 10, newEvents: false)); // ten seconds paused or between ticks: no list work
        }
    }

    [Fact]
    public void ANewTickRefillsOnceTheIntervalHasPassed()
    {
        var gate = new RefreshGate(250);
        Assert.True(gate.Due(FrameMs, 10, false));
        Assert.False(gate.Due(100, 11, false)); // a tick 100 ms after the last refill waits
        Assert.True(gate.Due(160, 11, false)); // 260 ms: now
        Assert.False(gate.Due(300, 11, false)); // the same tick again: nothing
    }

    [Fact]
    public void NewEventsRefillEvenWithoutATickAndAreNotLostWhileWaiting()
    {
        var gate = new RefreshGate(250);
        Assert.True(gate.Due(FrameMs, 10, false));
        Assert.False(gate.Due(50, 10, newEvents: true)); // too soon: kept for later
        Assert.False(gate.Due(50, 10, false));
        Assert.True(gate.Due(200, 10, false)); // the waiting events refill
        Assert.False(gate.Due(300, 10, false));
    }

    [Fact]
    public void FastForwardRefillsAtMostOncePerInterval()
    {
        var gate = new RefreshGate(250);
        var refills = 0;
        for (var frame = 0; frame < 600; frame++)
        {
            refills += gate.Due(FrameMs, frame * 10, false) ? 1 : 0; // ten ticks every frame
        }

        Assert.InRange(refills, 30, 39); // 9.6 s at one refill per 250 ms (plus the first), never every frame
    }

    [Fact]
    public void AChangeOnTheScreenRefillsAtOnce()
    {
        var gate = new RefreshGate(250);
        Assert.True(gate.Due(FrameMs, 10, false));
        gate.Force();
        Assert.True(gate.Due(FrameMs, 10, false)); // e.g. the language changed: no waiting
        Assert.False(gate.Due(FrameMs, 10, false));
    }
}
