namespace GlassWorld.Presentation.World;

/// <summary>
/// The cloud pattern as one tiling picture (A1505, R18: one texture read per pixel instead of computing noise): three
/// octaves of value noise over <see cref="CloudDrift.PeriodCells"/> cells, repeating seamlessly at the edges, so the
/// drift (wrapped at the same period) never jumps. Values 0..255 (mostly between 0.2 and 0.8 of the range), one row
/// after the other. The sky and the cloud shadows read the same picture. Without Godot; deterministic.
/// </summary>
public static class CloudPattern
{
    /// <summary>Width and height of the picture in texels for a number of texels per cell (look/weather.json).</summary>
    public static int Size(int texelsPerCell) => CloudDrift.PeriodCells * Math.Clamp(texelsPerCell, 1, 256);

    /// <summary>The picture, <see cref="Size"/> × <see cref="Size"/> bytes, row by row.</summary>
    public static byte[] Build(int texelsPerCell)
    {
        var (size, per) = (Size(texelsPerCell), Math.Clamp(texelsPerCell, 1, 256));
        var bytes = new byte[size * size];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var (u, v) = ((double)x / per, (double)y / per);
                bytes[(y * size) + x] = (byte)Math.Round(Math.Clamp(At(u, v), 0, 1) * 255);
            }
        }

        return bytes;
    }

    /// <summary>The pattern at a place in cells (0..1): the octaves are whole multiples of the period, so it repeats with it.</summary>
    public static double At(double u, double v) =>
        (0.6 * Noise(u, v)) + (0.3 * Noise((u * 2) + 13, (v * 2) + 7)) + (0.1 * Noise((u * 4) + 3, (v * 4) + 29));

    private static double Noise(double u, double v)
    {
        var (i, j) = (Math.Floor(u), Math.Floor(v));
        var (fu, fv) = (Smooth(u - i), Smooth(v - j));
        double H(double a, double b) => Hash((long)a, (long)b);
        var top = Lerp(H(i, j), H(i + 1, j), fu);
        var bottom = Lerp(H(i, j + 1), H(i + 1, j + 1), fu);
        return Lerp(top, bottom, fv);
    }

    // Exact integer hash of a lattice corner, taken modulo the period so the pattern tiles.
    private static double Hash(long x, long y)
    {
        var p = CloudDrift.PeriodCells;
        var (qx, qy) = ((uint)(((x % p) + p) % p), (uint)(((y % p) + p) % p));
        var h = (qx * 1664525u) + (qy * 22695477u) + 1013904223u;
        h ^= h >> 16;
        h *= 2246822519u;
        h ^= h >> 13;
        h *= 3266489917u;
        h ^= h >> 16;
        return (h >> 8) / 16777215.0;
    }

    private static double Smooth(double f) => f * f * (3 - (2 * f));

    private static double Lerp(double a, double b, double t) => a + ((b - a) * t);
}
