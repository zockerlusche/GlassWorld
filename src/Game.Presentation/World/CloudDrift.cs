namespace GlassWorld.Presentation.World;

/// <summary>
/// The clouds drift with the wind (A1505, B2594): how far the cloud pattern of the sky and of the cloud shadows on the
/// land has moved, in cells of the pattern (<c>shadow_scale_m</c> metres on the ground), summed up in real time - a
/// pause and "reduce motion" hold it, fast forward does not speed it up (calm world, B2472). The speed is
/// <c>drift_per_wind</c> metres per second per tenth of the shown wind strength, at most <c>drift_max_m_per_s</c>.
/// The shift wraps at <see cref="PeriodCells"/>, after which the shaders' pattern repeats, so it never jumps.
/// Also how strong the cloud shadows are now. Without Godot; presentation only.
/// </summary>
public sealed class CloudDrift
{
    /// <summary>Cells after which the cloud pattern repeats (<c>CLOUD_PERIOD</c> in <c>clouds.gdshaderinc</c>).</summary>
    public const int PeriodCells = 256;

    /// <summary>Above this cover the shadows fade out: under a full cover all is grey, there is no edge to cast.</summary>
    public const double FullCoverFadeFrom = 0.75;

    private readonly double _perWind;
    private readonly double _maxMPerS;
    private readonly double _cellM;

    /// <summary>Creates the drift at 0 from the cloud data.</summary>
    /// <param name="perWind">Metres per second per tenth of the wind strength (at least 0).</param>
    /// <param name="maxMPerS">The fastest drift in metres per second (at least 0).</param>
    /// <param name="cellM">Metres per cell of the pattern on the ground (above 0).</param>
    public CloudDrift(double perWind, double maxMPerS, double cellM)
    {
        if (!(cellM > 0) || double.IsInfinity(cellM))
        {
            throw new ArgumentOutOfRangeException(nameof(cellM), $"A cloud cell needs a size above 0 m (got {cellM}).");
        }

        (_perWind, _maxMPerS, _cellM) = (Math.Max(perWind, 0), Math.Max(maxMPerS, 0), cellM);
    }

    /// <summary>Cells the pattern has moved along x, in [0, <see cref="PeriodCells"/>).</summary>
    public double X { get; private set; }

    /// <summary>Cells the pattern has moved along z, in [0, <see cref="PeriodCells"/>).</summary>
    public double Z { get; private set; }

    /// <summary>One cell of the pattern on the ground in metres.</summary>
    public double CellM => _cellM;

    /// <summary>Metres per second the clouds drift at a wind strength (0..1).</summary>
    public double SpeedMPerS(double wind) =>
        double.IsFinite(wind) ? Math.Min(_perWind * 10 * Math.Clamp(wind, 0, 1), _maxMPerS) : 0;

    /// <summary>
    /// One frame: the direction the wind blows to on the ground (any length; none = no drift), its shown strength
    /// (0..1) and the real seconds since the last frame (0 in a pause or with "reduce motion").
    /// </summary>
    public void Update(double windX, double windZ, double wind, double realSeconds)
    {
        var length = Math.Sqrt((windX * windX) + (windZ * windZ));
        if (!(realSeconds > 0) || !double.IsFinite(realSeconds) || !(length > 1e-9) || !double.IsFinite(length))
        {
            return;
        }

        var cells = SpeedMPerS(wind) * realSeconds / _cellM;
        X = Wrap(X + (windX / length * cells));
        Z = Wrap(Z + (windZ / length * cells));
    }

    /// <summary>
    /// How much the cloud shadows darken the sun light now: the strength of the data, as far as the sky is covered
    /// (cover 0..1 decides where the pattern casts, so a clear sky casts none), fading out above
    /// <see cref="FullCoverFadeFrom"/> towards a full cover and with the day share (1 = day, 0 = night).
    /// </summary>
    public static double ShadowStrength(double strength, double cover, double dayShare)
    {
        if (!double.IsFinite(strength) || !double.IsFinite(cover) || !double.IsFinite(dayShare))
        {
            return 0;
        }

        var c = Math.Clamp(cover, 0, 1);
        var full = Math.Clamp((1 - c) / (1 - FullCoverFadeFrom), 0, 1);
        return c <= 0 ? 0 : Math.Clamp(strength, 0, 1) * full * Math.Clamp(dayShare, 0, 1);
    }

    private static double Wrap(double cells)
    {
        var w = cells % PeriodCells;
        return w < 0 ? w + PeriodCells : w;
    }
}
