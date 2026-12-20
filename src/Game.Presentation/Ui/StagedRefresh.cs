namespace GlassWorld.Presentation.Ui;

/// <summary>
/// A3144 (B6 R18): the game screen's refill spread over a few frames - one stage per frame (list, panels and clock,
/// question marks, card) - so a new core state does not put all of it into the one frame that already runs the tick.
/// A new start before the last stage is done begins again from the first.
/// </summary>
public sealed class StagedRefresh
{
    private readonly int _stages;
    private int _next;

    /// <summary>Creates the stages.</summary>
    /// <param name="stages">How many stages one refill has.</param>
    public StagedRefresh(int stages)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(stages, 1);
        _stages = stages;
        _next = stages;
    }

    /// <summary>Gets a value indicating whether a refill is under way.</summary>
    public bool Running => _next < _stages;

    /// <summary>A refill starts: the next frame runs the first stage.</summary>
    public void Start() => _next = 0;

    /// <summary>The stage this frame runs, or null when no refill is under way.</summary>
    /// <returns>The stage index.</returns>
    public int? Next() => _next < _stages ? _next++ : null;
}
