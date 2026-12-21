namespace GlassWorld.Presentation.World;

/// <summary>
/// A1394 part 4 (B9 R28, A3159, B2466): the soft light under one who is fading and lies asleep - the core says who is fading
/// (InhabitantSnapshot.Fading) and how strong its will to live still is; the light grows weaker as the will sinks, never to
/// nothing while it lives. After the death (it died asleep, A3159) the light fades out over the data's seconds while the
/// figure stays lying. Presentation only: it changes nothing in the world.
/// </summary>
public static class RestLight
{
    /// <summary>
    /// The share of the light's strength now, 0..1: 0 unless <paramref name="fading"/> and <paramref name="lies"/>; else the
    /// will to live over the fading threshold (<paramref name="will"/> / <paramref name="fadingBelow"/>), at least
    /// <paramref name="minShare"/>.
    /// </summary>
    public static double Share(bool fading, bool lies, double will, double fadingBelow, double minShare)
    {
        if (!fading || !lies)
        {
            return 0;
        }

        var share = fadingBelow > 0 ? will / fadingBelow : 0;
        return Math.Clamp(share, Math.Clamp(minShare, 0, 1), 1);
    }

    /// <summary>
    /// After the death: the share <paramref name="atDeath"/> it had, faded over <paramref name="fadeOutS"/> real seconds
    /// (<paramref name="sinceS"/> since the death); 0 once over.
    /// </summary>
    public static double AfterDeath(double atDeath, double sinceS, double fadeOutS)
    {
        if (fadeOutS <= 0 || sinceS >= fadeOutS)
        {
            return 0;
        }

        var t = Math.Clamp(sinceS / fadeOutS, 0, 1);
        return atDeath * (1 - (t * t * (3 - (2 * t))));
    }
}
