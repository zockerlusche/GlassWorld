using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json.Nodes;
using GlassWorld.Presentation.Audio;

// Builds the game's music files from the chosen pieces (A1517, Marcel F5576 'ok: 1-6', B3049/B3050):
//   dotnet run --project tools/MusicPieces -- <selection.json> <source-dir> <out-dir>
// The selection names each piece (id, source file) and the target: sample rate, loudness (LUFS, BS.1770 as every
// sound, measured on the mono mix like the base library), peak limit. Each source (IEEE float or 16-bit PCM WAV,
// stereo) is resampled with a windowed-sinc low-pass (Kaiser), its gain set so the loudness meets the target (lowered
// further only if the peak limit asks for it), and written as stereo 16-bit WAV with triangular dither.
// Prints one line per piece: id, seconds, loudness before/after, peak, gain.
if (args.Length != 3)
{
    Console.Error.WriteLine("usage: MusicPieces <selection.json> <source-dir> <out-dir>");
    return 2;
}

var selection = JsonNode.Parse(File.ReadAllText(args[0]))!.AsObject();
var target = selection["target"]!;
var rate = target["sample_rate"]!.GetValue<int>();
var loudness = target["loudness_lufs"]!.GetValue<double>();
var peakMax = target["peak_max_dbfs"]!.GetValue<double>();
var gate = target["gate_dbfs"]!.GetValue<double>();
Directory.CreateDirectory(args[2]);
foreach (var piece in selection["pieces"]!.AsArray())
{
    var id = piece!["id"]!.GetValue<string>();
    var bytes = File.ReadAllBytes(Path.Combine(args[1], piece["source"]!.GetValue<string>()));
    var (channels, sourceRate) = Stereo.Read(bytes);
    var before = Pcm.Loudness(Pcm.ReadWav(bytes), gate);
    var resampled = channels.Select(c => Stereo.Resample(c, sourceRate, rate)).ToArray();
    var mono = new float[resampled[0].Length];
    for (var i = 0; i < mono.Length; i++)
    {
        mono[i] = (float)resampled.Average(c => c[i]);
    }

    var gainDb = loudness - Pcm.Loudness(new MonoSound(mono, rate), gate);
    var peak = resampled.Max(c => c.Max(Math.Abs));
    var peakDb = 20 * Math.Log10(Math.Max(1e-9, peak)) + gainDb;
    if (peakDb > peakMax)
    {
        gainDb -= peakDb - peakMax; // the peak limit wins: the piece stays quieter than the target
    }

    var gain = (float)Math.Pow(10, gainDb / 20);
    var name = id + ".wav";
    var output = Stereo.Write16(resampled, rate, gain, seed: (uint)id.GetHashCode(StringComparison.Ordinal));
    File.WriteAllBytes(Path.Combine(args[2], name), output);
    var after = Pcm.Loudness(Pcm.ReadWav(output), gate);
    var outPeak = Pcm.PeakDbfs(Pcm.ReadWav(output));
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"MUSIC_PIECE {id} seconds={resampled[0].Length / (double)rate:0.0} before={before:0.0} after={after:0.0} peak_mono={outPeak:0.0} gain_db={gainDb:0.0} file={name}"));
}

return 0;

/// <summary>Stereo WAV in and out, and resampling.</summary>
internal static class Stereo
{
    /// <summary>Reads a PCM 16-bit or IEEE float 32-bit WAV: one array per channel (-1..1) and the rate.</summary>
    public static (float[][] Channels, int Rate) Read(byte[] data)
    {
        var span = data.AsSpan();
        int format = 0, count = 0, rate = 0, bits = 0, at = 12;
        while (at + 8 <= data.Length)
        {
            var id = System.Text.Encoding.ASCII.GetString(data, at, 4);
            var size = BinaryPrimitives.ReadInt32LittleEndian(span[(at + 4)..]);
            if (id == "fmt ")
            {
                format = BinaryPrimitives.ReadUInt16LittleEndian(span[(at + 8)..]);
                count = BinaryPrimitives.ReadUInt16LittleEndian(span[(at + 10)..]);
                rate = BinaryPrimitives.ReadInt32LittleEndian(span[(at + 12)..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(span[(at + 22)..]);
            }
            else if (id == "data")
            {
                var width = bits / 8;
                var frames = size / (width * count);
                var channels = Enumerable.Range(0, count).Select(_ => new float[frames]).ToArray();
                for (var f = 0; f < frames; f++)
                {
                    for (var c = 0; c < count; c++)
                    {
                        var o = at + 8 + (((f * count) + c) * width);
                        channels[c][f] = format == 3 && bits == 32
                            ? BinaryPrimitives.ReadSingleLittleEndian(span[o..])
                            : bits == 16 ? BinaryPrimitives.ReadInt16LittleEndian(span[o..]) / 32768f : throw new InvalidDataException($"unsupported WAV: format {format}, {bits} bit");
                    }
                }

                return (count == 1 ? [channels[0], channels[0]] : channels[..2], rate);
            }

            at += 8 + size + (size & 1);
        }

        throw new InvalidDataException("WAV without data chunk");
    }

    /// <summary>Rational resampling (up L, down M) through a Kaiser-windowed sinc low-pass at 0.45 of the lower rate.</summary>
    public static float[] Resample(float[] input, int from, int to)
    {
        if (from == to)
        {
            return input;
        }

        var g = Gcd(from, to);
        var up = to / g;
        var down = from / g;
        var cutoff = 0.45 * Math.Min(from, to) / (from * (double)up); // relative to the upsampled rate
        const int HalfTaps = 32; // per phase
        var taps = (2 * HalfTaps * up) + 1;
        var h = new double[taps];
        var beta = 8.6;
        var centre = (taps - 1) / 2.0;
        for (var n = 0; n < taps; n++)
        {
            var x = n - centre;
            var sinc = x == 0 ? 2 * cutoff : Math.Sin(2 * Math.PI * cutoff * x) / (Math.PI * x);
            var r = x / centre;
            h[n] = sinc * Bessel0(beta * Math.Sqrt(Math.Max(0, 1 - (r * r)))) / Bessel0(beta) * up;
        }

        var outLength = (int)((long)input.Length * up / down);
        var output = new float[outLength];
        Parallel.For(0, outLength, k =>
        {
            // output k sits at upsampled position k*down; sum the input samples whose taps reach it
            var pos = (long)k * down;
            var first = (long)Math.Ceiling((pos - centre) / up);
            double sum = 0;
            for (var i = first; i * up <= pos + centre; i++)
            {
                if (i < 0 || i >= input.Length)
                {
                    continue;
                }

                var n = (int)(pos - (i * up) + centre);
                if (n >= 0 && n < taps)
                {
                    sum += input[i] * h[n];
                }
            }

            output[k] = (float)sum;
        });
        return output;
    }

    /// <summary>Writes stereo 16-bit PCM: samples times <paramref name="gain"/>, triangular dither, clipped to the range.</summary>
    public static byte[] Write16(float[][] channels, int rate, float gain, uint seed)
    {
        var frames = channels[0].Length;
        var data = new byte[44 + (frames * 4)];
        var s = data.AsSpan();
        System.Text.Encoding.ASCII.GetBytes("RIFF").CopyTo(s);
        BinaryPrimitives.WriteInt32LittleEndian(s[4..], data.Length - 8);
        System.Text.Encoding.ASCII.GetBytes("WAVEfmt ").CopyTo(s[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(s[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(s[22..], 2);
        BinaryPrimitives.WriteInt32LittleEndian(s[24..], rate);
        BinaryPrimitives.WriteInt32LittleEndian(s[28..], rate * 4);
        BinaryPrimitives.WriteInt16LittleEndian(s[32..], 4);
        BinaryPrimitives.WriteInt16LittleEndian(s[34..], 16);
        System.Text.Encoding.ASCII.GetBytes("data").CopyTo(s[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[40..], frames * 4);
        var state = seed | 1;
        float Noise()
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return (state & 0xFFFF) / 65536f;
        }

        for (var f = 0; f < frames; f++)
        {
            for (var c = 0; c < 2; c++)
            {
                var v = (channels[c][f] * gain * 32767f) + (Noise() - Noise());
                BinaryPrimitives.WriteInt16LittleEndian(s[(44 + (f * 4) + (c * 2))..], (short)Math.Clamp(Math.Round(v), -32768, 32767));
            }
        }

        return data;
    }

    private static int Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b);

    private static double Bessel0(double x)
    {
        double sum = 1, term = 1;
        for (var k = 1; k < 50; k++)
        {
            term *= x / (2 * k) * (x / (2 * k));
            sum += term;
        }

        return sum;
    }
}
