using GlassWorld.Contracts;

namespace GlassWorld.Presentation.World;

/// <summary>
/// A3114 (B2502, TH145): how high above its place a gift the player laid is drawn while it sinks down from the sky.
/// The core has the gift at its place at once; this is the picture only. Calm (B2472): it slows to rest and lands
/// without a bounce. With "reduce motion", or without the data, it simply appears (lift 0).
/// </summary>
public static class GiftFall
{
    /// <summary>Metres above its resting place, <paramref name="elapsedS"/> real seconds after it was laid.</summary>
    /// <param name="look">The data's fall (content/look/objects.json gift_fall); null = no fall.</param>
    /// <param name="elapsedS">Real seconds since the gift was laid.</param>
    /// <param name="reduceMotion">The player's "reduce motion" setting.</param>
    public static double Lift(LookGiftFall? look, double elapsedS, bool reduceMotion)
    {
        if (look is null || reduceMotion || look.Seconds <= 0 || elapsedS >= look.Seconds)
        {
            return 0;
        }

        // (1 - t)^2: fastest at the start, its speed falls to zero at the place - it settles, it does not hit.
        var rest = 1 - (Math.Max(0, elapsedS) / look.Seconds);
        return look.HeightM * rest * rest;
    }

    /// <summary>Whether the fall is over (or never ran), so the gift is drawn at its place for good.</summary>
    public static bool Done(LookGiftFall? look, double elapsedS, bool reduceMotion) =>
        look is null || reduceMotion || elapsedS >= look.Seconds;
}
