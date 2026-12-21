namespace GlassWorld.Presentation.World;

/// <summary>One stone at a grave: its place and how it is turned (radians about the up axis).</summary>
/// <param name="X">World x.</param>
/// <param name="Z">World z.</param>
/// <param name="Yaw">Turn about the up axis, radians.</param>
public sealed record GraveStone(double X, double Z, double Yaw);

/// <summary>
/// A1394 part 6a (B9 R28, A3160): where the stones set at a grave lie. The core only counts them (WorldSnapshot.Remains
/// Stones, no stone thing); they are laid one after another in a ring around the grave's middle, the first towards +x, so a
/// growing count closes the ring step by step and the same count always gives the same stones. Without Godot.
/// </summary>
public static class GraveStones
{
    // Each stone turned a little differently (the golden angle), the same every time.
    private const double TurnStep = 2.399963229728653;

    /// <summary>The stones to draw for a count (at most <paramref name="most"/>, the places in the ring).</summary>
    public static IReadOnlyList<GraveStone> Places(int count, int most, double ringM, double x, double z)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(most, 1);
        var shown = Math.Clamp(count, 0, most);
        var stones = new List<GraveStone>(shown);
        for (var n = 0; n < shown; n++)
        {
            var angle = 2 * Math.PI * n / most;
            stones.Add(new GraveStone(x + (ringM * Math.Cos(angle)), z + (ringM * Math.Sin(angle)), n * TurnStep % (2 * Math.PI)));
        }

        return stones;
    }
}
