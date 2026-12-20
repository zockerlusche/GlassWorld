using System.Diagnostics;

namespace GlassWorld.Game.World;

/// <summary>
/// A3144 (B6 R18): stopwatch sections of one frame for the benchmark's profile (<c>--bench-profile</c>) only. Off - in
/// the game and in every other run - a section costs one test of <see cref="On"/>; on, <see cref="GameBenchmark"/> takes
/// the sums once per frame. Measures, never changes what a frame does.
/// </summary>
public static class FrameProbe
{
    /// <summary>The timed parts of a frame.</summary>
    public enum Section
    {
        /// <summary>The core's ticks of the frame (WorldPresenter, RunGuarded).</summary>
        Core,

        /// <summary>The island's view after the ticks: snapshot, figures, objects (WorldPresenter.ProcessIsland).</summary>
        Island,

        /// <summary>Nature: weather, wind, water, particles, cloud cover (WorldPresenter.FollowNature).</summary>
        Nature,

        /// <summary>Day light and sky after the clock (WorldPresenter.FollowTheClock).</summary>
        Clock,

        /// <summary>Thought bubbles, camera and keeping figures visible (WorldPresenter).</summary>
        Presenter,

        /// <summary>The game screen's whole frame, its refresh included (GameScreen._Process).</summary>
        Screen,

        /// <summary>The game screen's refresh of lists, clock, card and marks (GameScreen.Refresh from its frame).</summary>
        ScreenRefresh,

        /// <summary>All figure views (FigureView._Process).</summary>
        Figures,

        /// <summary>Head symbols and feeling symbols.</summary>
        Symbols,

        /// <summary>The speech bubble overlay.</summary>
        Bubbles,

        /// <summary>The objects view (falling gifts, flickering lights).</summary>
        Objects,

        /// <summary>The kept and wild animals.</summary>
        Creatures,

        /// <summary>The small ambient animals.</summary>
        Fauna,
    }

    private static readonly long[] Sums = new long[Enum.GetValues<Section>().Length];

    /// <summary>Gets or sets a value indicating whether the sections are timed (the benchmark's profile only).</summary>
    public static bool On { get; set; }

    /// <summary>Gets the core ticks run since the last <see cref="Take"/>.</summary>
    public static long Ticks { get; private set; }

    /// <summary>The names of the sections, in the order <see cref="Take"/> writes them.</summary>
    public static IReadOnlyList<string> Names { get; } = [.. Enum.GetNames<Section>().Select(n => n.ToLowerInvariant())];

    /// <summary>The start of a section (0 when off).</summary>
    /// <returns>The stopwatch timestamp.</returns>
    public static long Begin() => On ? Stopwatch.GetTimestamp() : 0;

    /// <summary>Adds the time since <paramref name="begun"/> to a section.</summary>
    /// <param name="section">The section.</param>
    /// <param name="begun">What <see cref="Begin"/> returned.</param>
    public static void End(Section section, long begun)
    {
        if (On)
        {
            Sums[(int)section] += Stopwatch.GetTimestamp() - begun;
        }
    }

    /// <summary>Counts the core ticks a frame ran.</summary>
    /// <param name="ticks">The ticks.</param>
    public static void Count(long ticks)
    {
        if (On)
        {
            Ticks += ticks;
        }
    }

    /// <summary>The sums in milliseconds since the last call, then starts again from zero.</summary>
    /// <param name="ms">One place per section.</param>
    /// <returns>The core ticks in that time.</returns>
    public static long Take(Span<double> ms)
    {
        for (var i = 0; i < Sums.Length; i++)
        {
            ms[i] = Sums[i] * 1000.0 / Stopwatch.Frequency;
            Sums[i] = 0;
        }

        var ticks = Ticks;
        Ticks = 0;
        return ticks;
    }
}
