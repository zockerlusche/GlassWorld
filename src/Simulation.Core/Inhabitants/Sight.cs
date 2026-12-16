using GlassWorld.Contracts;
using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.Time;
using GlassWorld.Simulation.Weather;

namespace GlassWorld.Simulation.Inhabitants;

/// <summary>
/// How far the inhabitants see right now (B2594): the one place where a sight range of the data becomes
/// the range in use. Both ranges go through it: the exploration range in cells (the preset's
/// <c>exploration</c> section) and the perception radius in metres (content/behaviour/utility.json).
/// <para>
/// Today the weather alone lowers the sight: <c>sight_permille</c> of the climate's weather states, the
/// core's current weather (island-wide; no blending during a transition). The light (day and night, moon,
/// fire; B5, D634 R33) joins here as a further factor of <see cref="Permille"/>, and every range follows.
/// </para>
/// Not state: the factor follows from the weather, which is hashed and saved.
/// </summary>
public sealed class Sight
{
    /// <summary>Full sight in permille.</summary>
    public const int Full = 1000;

    private readonly WeatherSystem? _weather;
    private readonly LightSettings? _light;
    private readonly World? _world;
    private readonly Curve? _sightByLight;

    /// <summary>Creates the sight of a world; <paramref name="weather"/> is null while the world has no weather (full sight).</summary>
    public Sight(WeatherSystem? weather)
        : this(weather, null, null)
    {
    }

    /// <summary>
    /// A1689 (B5 R33): the sight of a world with its light - daylight and moonlight by the clock of <paramref name="world"/>,
    /// light sources by <see cref="SourcesAt"/>; without <paramref name="light"/> the weather alone decides.
    /// </summary>
    public Sight(WeatherSystem? weather, LightSettings? light, World? world)
    {
        _weather = weather;
        _light = world is null ? null : light;
        _world = world;
        _sightByLight = _light is { } data ? new Curve(data.SightByLight) : null;
    }

    /// <summary>Full sight whatever happens: worlds without weather, and systems built on their own.</summary>
    public static Sight Clear { get; } = new(null);

    /// <summary>A1689 (R44): the light the things near a place give there, in permille (set by the host from the fire system); null = none.</summary>
    public Func<Position, int>? SourcesAt { get; set; }

    /// <summary>
    /// The share of a sight range that is left right now, 1..1000 - the weather times the light of the sky (daylight and
    /// moonlight, the same everywhere on the island).
    /// </summary>
    public int Permille => Of(AmbientPermille);

    /// <summary>A1689 (R33): the share of a sight range left at a place - as <see cref="Permille"/>, with the light sources near it.</summary>
    public int PermilleAt(Position at) => Of(LightAt(at));

    /// <summary>A1689 (R33): daylight by the phase of the day plus moonlight at dusk and night, in permille (1000 without light data).</summary>
    public int AmbientPermille
    {
        get
        {
            if (_light is not { } data || _world is null)
            {
                return Full;
            }

            var now = _world.Now;
            var phase = DayPhases.IdOf(now.Phase);
            var sky = data.PhasePermille.FirstOrDefault(p => string.Equals(p.Phase.ToString(), phase, StringComparison.OrdinalIgnoreCase))?.Permille ?? Full;
            if (data.Moon is { } moon && now.Phase is DayPhase.Dusk or DayPhase.Night)
            {
                // The moon waxes and wanes over its cycle: 0 at new moon (day 0 of the cycle), full in the middle.
                var inCycle = (int)(now.Day % moon.CycleDays);
                var half = moon.CycleDays / 2.0;
                sky += (int)Math.Round(moon.FullPermille * (1.0 - (Math.Abs(inCycle - half) / half)), MidpointRounding.AwayFromZero);
            }

            return Math.Clamp(sky, 0, Full);
        }
    }

    /// <summary>A1689 (R33, R44): the light at a place - the sky's and the sources' near it, at most 1000.</summary>
    public int LightAt(Position at) => Math.Min(Full, AmbientPermille + (_light is null ? 0 : Math.Max(0, SourcesAt?.Invoke(at) ?? 0)));

    /// <summary>
    /// A1689 (R33): the light level the decider is told at a place (vocabulary light_level): day, dusk or night by the sky, lit
    /// when it is not day and the sources near give enough; null without light data.
    /// </summary>
    public string? LevelAt(Position at)
    {
        if (_light is not { } data)
        {
            return null;
        }

        var sky = AmbientPermille;
        var levels = data.Levels;
        if (sky >= levels.DayFromPermille)
        {
            return "day";
        }

        if ((SourcesAt?.Invoke(at) ?? 0) >= levels.LitFromPermille)
        {
            return "lit";
        }

        return sky >= levels.DuskFromPermille ? "dusk" : "night";
    }

    /// <summary>A1689 (R36): whether it is dark at a place (its light below the data's dark_below_permille).</summary>
    public bool DarkAt(Position at) => _light?.DarkBelowPermille is { } below && LightAt(at) < below;

    /// <summary>A range in cells as it is right now: whole cells (integer maths, rounded down), never less than one.</summary>
    public int Cells(int baseCells) => Math.Max(1, (int)((long)baseCells * Permille / Full));

    /// <summary>A range in metres as it is right now; with full sight exactly the range given.</summary>
    public double Metres(double baseMetres) => Scale(baseMetres, Permille);

    /// <summary>A1689: a range in metres as it is right now at a place (the light near it counts).</summary>
    public double MetresAt(double baseMetres, Position at) => Scale(baseMetres, PermilleAt(at));

    private static double Scale(double baseMetres, int permille) => permille == Full ? baseMetres : baseMetres * permille / Full;

    /// <summary>The weather's share times the light's.</summary>
    private int Of(int light)
    {
        var weather = Math.Clamp(_weather?.SightPermille ?? Full, 1, Full);
        if (_sightByLight is not { } curve)
        {
            return weather;
        }

        var byLight = (int)Math.Round(Math.Clamp(curve.At(light), 1, Full), MidpointRounding.AwayFromZero);
        return Math.Clamp((int)((long)weather * byLight / Full), 1, Full);
    }
}
