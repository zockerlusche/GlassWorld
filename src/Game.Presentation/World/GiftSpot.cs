using GlassWorld.Simulation.Player;

namespace GlassWorld.Presentation.World;

/// <summary>
/// Where a click puts a gift on the island (GW3 review #113), without Godot: the click ray meets the ground or the sea
/// surface, whichever is higher. Whether a gift may lie there is the core's answer (A2841, D3723 B8:
/// <see cref="PlayerSystem.GroundRefusal"/>, with the tide) - the screen asks it before sending, so a refusal costs no favour.
/// </summary>
public static class GiftSpot
{
    /// <summary>Reason key: the spot is water (the core's).</summary>
    public const string OnWater = PlayerSystem.ReasonOnWater;

    /// <summary>Reason key: the spot lies outside the island map (the core's).</summary>
    public const string OffIsland = PlayerSystem.ReasonOffIsland;

    /// <summary>The surface a click ray meets: the drawn ground, or the sea surface where that lies higher.</summary>
    public static Func<double, double, double> Surface(Func<double, double, double> ground, double seaLevelM)
    {
        ArgumentNullException.ThrowIfNull(ground);
        return (x, z) => Math.Max(ground(x, z), seaLevelM);
    }
}
