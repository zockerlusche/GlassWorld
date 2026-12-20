namespace GlassWorld.Presentation.Ui;

/// <summary>
/// A3144 (B6 R18): when the game screen fills its lists, clock, card and marks again - only when there is something new
/// (a new core state, i.e. another tick, or new events), and then at most once per <c>window.list_refresh_ms</c>, so
/// fast-forward does not refill every frame. A change the player makes on the screen itself (language, filter, card)
/// forces the next frame to refill at once. Without a change the screen does no list work at all.
/// </summary>
public sealed class RefreshGate
{
    private readonly double _minIntervalMs;
    private long _shownTick = long.MinValue;
    private bool _eventsPending;
    private bool _forced = true;
    private double _sinceMs = double.PositiveInfinity;

    /// <summary>Creates a gate.</summary>
    /// <param name="minIntervalMs">The shortest time between two refills for new core states (window.list_refresh_ms).</param>
    public RefreshGate(double minIntervalMs)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minIntervalMs);
        _minIntervalMs = minIntervalMs;
    }

    /// <summary>The next frame refills, however short ago the last refill was.</summary>
    public void Force() => _forced = true;

    /// <summary>
    /// One frame: whether the screen refills now. New events wait for the interval like a new tick; nothing new, no refill.
    /// </summary>
    /// <param name="deltaMs">The frame's time.</param>
    /// <param name="tick">The core's tick now.</param>
    /// <param name="newEvents">Whether the frame brought new events.</param>
    /// <returns>True when the screen refills in this frame.</returns>
    public bool Due(double deltaMs, long tick, bool newEvents)
    {
        _sinceMs += deltaMs;
        _eventsPending |= newEvents;
        var changed = tick != _shownTick || _eventsPending;
        if (!_forced && !(changed && _sinceMs >= _minIntervalMs))
        {
            return false;
        }

        _forced = false;
        _eventsPending = false;
        _shownTick = tick;
        _sinceMs = 0;
        return true;
    }
}
