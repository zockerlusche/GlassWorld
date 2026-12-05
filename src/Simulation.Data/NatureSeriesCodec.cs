using GlassWorld.Simulation.Nature;

namespace GlassWorld.Simulation.Data;

/// <summary>
/// A1508 (save growth): the nature takt's series (A1380) hold a running sum per takt since the world began, so they
/// grow by one value per hour for ever. In the save they are kept as runs of equal steps instead - the first value, then
/// (step, how often) pairs. Lossless: the same series come back, so the world, its hash and every answer stay the same;
/// on a real 32-day world 57.8 KB became 1.8 KB. Saves from before keep the plain form and still load.
/// </summary>
public static class NatureSeriesCodec
{
    /// <summary>A series as runs: <c>[count, first, step, times, step, times, ...]</c>; an empty series is <c>[0]</c>.</summary>
    public static long[] Pack(IReadOnlyList<long> series)
    {
        ArgumentNullException.ThrowIfNull(series);
        if (series.Count == 0)
        {
            return [0];
        }

        var packed = new List<long> { series.Count, series[0] };
        for (var i = 1; i < series.Count; i++)
        {
            var step = series[i] - series[i - 1];
            if (packed.Count > 2 && packed[^2] == step)
            {
                packed[^1]++;
            }
            else
            {
                packed.Add(step);
                packed.Add(1);
            }
        }

        return [.. packed];
    }

    /// <summary>The series of <see cref="Pack(IReadOnlyList{long})"/>.</summary>
    /// <exception cref="InvalidDataException">The runs do not add up to the stated count.</exception>
    public static List<long> Unpack(IReadOnlyList<long> packed)
    {
        ArgumentNullException.ThrowIfNull(packed);
        if (packed.Count == 0 || packed[0] == 0)
        {
            return [];
        }

        if (packed.Count < 2 || packed.Count % 2 != 0 || packed[0] < 1)
        {
            throw new InvalidDataException("Nature series: bad packed form.");
        }

        var series = new List<long>((int)Math.Min(packed[0], int.MaxValue)) { packed[1] };
        for (var i = 2; i < packed.Count; i += 2)
        {
            var (step, times) = (packed[i], packed[i + 1]);
            if (times < 1 || series.Count + times > packed[0])
            {
                throw new InvalidDataException("Nature series: bad packed form.");
            }

            for (var n = 0; n < times; n++)
            {
                series.Add(series[^1] + step);
            }
        }

        return series.Count == packed[0] ? series : throw new InvalidDataException("Nature series: bad packed form.");
    }

    /// <summary>The nature state with its series packed (saved as meta <c>nature_packed</c>).</summary>
    public static PackedNature Pack(NatureState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new PackedNature(
            state.BaseTakt,
            state.Growth.ToDictionary(g => g.Key, g => Pack(g.Value), StringComparer.Ordinal),
            new Dictionary<string, int>(state.Current, StringComparer.Ordinal),
            Pack(state.Wet),
            Pack(state.Frost),
            Pack(state.Heat),
            Pack(state.WetFrost),
            state.LastWetTakt,
            state.Flags,
            state.SnowMm);
    }

    /// <summary>The nature state of <see cref="Pack(NatureState)"/>.</summary>
    public static NatureState Unpack(PackedNature packed)
    {
        ArgumentNullException.ThrowIfNull(packed);
        return new NatureState(
            packed.BaseTakt,
            packed.Growth.ToDictionary(g => g.Key, g => Unpack(g.Value), StringComparer.Ordinal),
            new Dictionary<string, int>(packed.Current, StringComparer.Ordinal),
            Unpack(packed.Wet),
            Unpack(packed.Frost),
            Unpack(packed.Heat),
            Unpack(packed.WetFrost),
            packed.LastWetTakt,
            packed.Flags,
            packed.SnowMm);
    }
}

/// <summary>The nature state as saved since A1508: every series in the packed form of <see cref="NatureSeriesCodec.Pack(IReadOnlyList{long})"/>.</summary>
public sealed record PackedNature(
    long BaseTakt,
    IReadOnlyDictionary<string, long[]> Growth,
    IReadOnlyDictionary<string, int> Current,
    long[] Wet,
    long[] Frost,
    long[] Heat,
    long[] WetFrost,
    long LastWetTakt,
    int Flags,
    long SnowMm);
