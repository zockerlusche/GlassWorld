using GlassWorld.Simulation.Player;

namespace GlassWorld.Presentation.World;

/// <summary>
/// Gift suggestions without the AI (F5238 fallback, B6 R16): for a need, the object types that truly help - as the core
/// judges it (A2841, D3723 B11: <see cref="PlayerSystem.Helps"/>, the world's catalog with inventions). The core still
/// checks every gift.
/// </summary>
public static class GiftFallback
{
    /// <summary>Up to <paramref name="max"/> type ids for a need, in catalog order.</summary>
    public static IReadOnlyList<string> For(string need, PlayerSystem player, int max)
    {
        ArgumentNullException.ThrowIfNull(player);
        return [.. player.HelpingTypes(need).Take(max)];
    }
}
