using GlassWorld.Contracts;

namespace GlassWorld.Presentation.World;

/// <summary>
/// A1394 part 5 (B9 R28, GWTL #52962, B2466): at a birth (the core's event <c>born</c>) the light fades softly towards the
/// night, stays there a moment and comes back - calm and suggestive, like a night passing; the world goes on as the core
/// says. Values from <c>content/look/daylight.json</c> <c>birth_night</c>. Real seconds, so a pause (0 seconds) holds it.
/// Presentation only: it changes nothing in the world.
/// </summary>
public sealed class BirthNight(LookBirthNight data)
{
    private readonly LookBirthNight _data = data ?? throw new ArgumentNullException(nameof(data));
    private double? _since;

    /// <summary>How far the light is turned towards the night now, 0..<c>weight</c>.</summary>
    public double Weight { get; private set; }

    /// <summary>
    /// True while the light darkens or stays dark: what was behind a closed door stays so until the light comes back,
    /// so the door is never seen opening in full light.
    /// </summary>
    public bool Holds => _since is { } s && s < _data.FadeInS + _data.HoldS;

    /// <summary>Whether the fade runs.</summary>
    public bool Running => _since is not null;

    /// <summary>A birth: the fade begins (a second birth while it runs does not start it again).</summary>
    public void Start() => _since ??= 0;

    /// <summary>One frame of <paramref name="realSeconds"/> (0 while paused).</summary>
    public void Update(double realSeconds)
    {
        if (_since is not { } since)
        {
            Weight = 0;
            return;
        }

        since += Math.Max(0, realSeconds);
        var (fadeIn, hold, fadeOut) = (_data.FadeInS, _data.HoldS, _data.FadeOutS);
        double share;
        if (since < fadeIn)
        {
            share = Smooth(since / fadeIn);
        }
        else if (since < fadeIn + hold)
        {
            share = 1;
        }
        else if (since < fadeIn + hold + fadeOut)
        {
            share = 1 - Smooth((since - fadeIn - hold) / fadeOut);
        }
        else
        {
            _since = null;
            Weight = 0;
            return;
        }

        _since = since;
        Weight = share * _data.Weight;
    }

    private static double Smooth(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - (2 * t));
    }
}
