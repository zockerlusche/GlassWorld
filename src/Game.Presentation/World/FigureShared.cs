using GlassWorld.Contracts;

namespace GlassWorld.Presentation.World;

/// <summary>
/// What all figures of a scene share (B2-4): one clip chooser, one buffer for the core values, the look
/// and library data, the tick times and the set of things already reported, so a tick allocates nothing
/// per figure and every missing clip or gait is logged once per run. Not thread-safe (main thread only).
/// </summary>
public sealed class FigureShared
{
    private readonly HashSet<string> _reported = new(StringComparer.Ordinal);
    private readonly HashSet<string> _reportedClips = new(StringComparer.Ordinal);
    private readonly WorldTimeSettings _time;

    /// <summary>Creates the shared state from the data and the world's calendar at a time factor.</summary>
    public FigureShared(AnimationLibrary library, LookFigures figures, WorldTimeSettings time, double speed)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(figures);
        ArgumentNullException.ThrowIfNull(time);
        _time = time;
        Library = library;
        Figures = figures;
        Chooser = new AnimationChooser(library);
        Gate = new PoseGate(figures.PoseCadence.StaggerS);
        GameSecondsPerTick = FigureMotion.GameSecondsPerTick(time);
        RealSecondsPerTick = FigureMotion.RealSecondsPerTick(time, speed);
    }

    /// <summary>The animation library.</summary>
    public AnimationLibrary Library { get; }

    /// <summary>A3120: how pains show (look/pain.json); null shows none.</summary>
    public PainLook? Pain { get; init; }

    /// <summary>A3120: the player's "reduce motion" (read every frame): the stars stand still, no limp.</summary>
    public Func<bool> ReduceMotion { get; init; } = () => false;

    /// <summary>The figure look data.</summary>
    public LookFigures Figures { get; }

    /// <summary>The one chooser of the scene.</summary>
    public AnimationChooser Chooser { get; }

    /// <summary>A1632: where a hand meets a thing of this type (look/objects visuals' reach), or null; set by the presenter.</summary>
    public Func<string, AnimationMappingReach?>? ReachOf { get; init; }

    /// <summary>A1577 (K4): the colour (#rrggbb) a worn thing gives the figure's top, by its object id; null = unchanged.</summary>
    public Func<string, string?>? WornColor { get; init; }

    /// <summary>A1732 (B2716): the expression layer's data (look expressions), or null = no expressions.</summary>
    public LookExpressions? Expressions { get; init; }

    /// <summary>A1785: how carried things sit in the hands (look/carried.json), or null.</summary>
    public LookCarried? Carried { get; init; }

    /// <summary>A1785: the TRUE properties of an object type, for the carried pose.</summary>
    public Func<string, IReadOnlySet<string>>? PropertiesOf { get; init; }

    /// <summary>A3117: whether there is water at (x, z) in metres (the island map's cells) - a lying body turns away from it.</summary>
    public Func<double, double, bool>? Wet { get; init; }

    /// <summary>
    /// A3128: the middles of the things standing upright on the ground within a radius (metres) of (x, z) whose look size
    /// is at least the given one (look/objects.json size_m) - a lying body turns away from them as from water.
    /// </summary>
    public Func<double, double, double, double, IReadOnlyList<(double X, double Z)>>? StandingNear { get; init; }

    /// <summary>Whether the figures get the ink outline of the quality level (<see cref="QualityPlan.HullOutline"/>; the figure look data can still switch it off).</summary>
    public bool HullOutline { get; init; } = true;

    /// <summary>The scene's pose gate: one figure changes its pose per frame (W1697).</summary>
    public PoseGate Gate { get; }

    /// <summary>Who sits where (A1570): one figure per seat.</summary>
    public SeatBook Seats { get; } = new();

    /// <summary>Reused buffer for the core values of the figure being updated.</summary>
    public Dictionary<string, double> Values { get; } = new(StringComparer.Ordinal);

    /// <summary>Game seconds per tick.</summary>
    public double GameSecondsPerTick { get; }

    /// <summary>Real seconds per tick at the scene's time factor.</summary>
    public double RealSecondsPerTick { get; private set; }

    /// <summary>
    /// The player changed the time factor (pause, normal, fast forward in the main game): the next ticks
    /// are walked over their new real time, so figures keep up instead of trailing behind.
    /// </summary>
    public void UseSpeed(double speed) => RealSecondsPerTick = FigureMotion.RealSecondsPerTick(_time, speed);

    /// <summary>True the first time <paramref name="key"/> is reported in this run, false after.</summary>
    public bool FirstReport(string key) => _reported.Add(key);

    /// <summary>True the first time the fallback of clip <paramref name="clipId"/> is reported in this run (no string building per tick).</summary>
    public bool FirstClipReport(string clipId) => _reportedClips.Add(clipId);
}
