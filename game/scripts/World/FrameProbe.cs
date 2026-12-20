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

        /// <summary>All skeleton modifiers of all figures (wave, look at, arm rest, proportion, arm clearance, knee).</summary>
        Modifiers,

        /// <summary>The face drivers of all figures.</summary>
        Face,

        /// <summary>The camera rig.</summary>
        Camera,

        /// <summary>World sound and music.</summary>
        Audio,

        /// <summary>The portrait list's frame.</summary>
        Portraits,

        /// <summary>The hint box's frame.</summary>
        Toasts,

        /// <summary>Refresh: chronicle.</summary>
        RefreshChronicle,

        /// <summary>Refresh: statistics.</summary>
        RefreshStatistics,

        /// <summary>Refresh: help.</summary>
        RefreshHelp,

        /// <summary>Refresh: mailbox.</summary>
        RefreshMail,

        /// <summary>Refresh: family tree.</summary>
        RefreshFamily,

        /// <summary>Refresh: rows, activities and the inhabitant list.</summary>
        RefreshList,

        /// <summary>Refresh: questions.</summary>
        RefreshQuestions,

        /// <summary>Refresh: log.</summary>
        RefreshLog,

        /// <summary>Refresh: clock texts.</summary>
        RefreshClock,

        /// <summary>Refresh: corners (portraits, season, weather, favour, badges).</summary>
        RefreshCorners,

        /// <summary>Refresh: diary.</summary>
        RefreshDiary,

        /// <summary>Refresh: question marks.</summary>
        RefreshMarks,

        /// <summary>Refresh: the card.</summary>
        RefreshCard,
    }

    private static readonly long[] Sums = new long[Enum.GetValues<Section>().Length];
    private static readonly long[] Bytes = new long[Sums.Length];

    /// <summary>Gets or sets a value indicating whether the sections are timed (the benchmark's profile only).</summary>
    public static bool On { get; set; }

    /// <summary>Gets the core ticks run since the last <see cref="Take"/>.</summary>
    public static long Ticks { get; private set; }

    /// <summary>The names of the sections, in the order <see cref="Take"/> writes them.</summary>
    public static IReadOnlyList<string> Names { get; } = [.. Enum.GetNames<Section>().Select(n => n.ToLowerInvariant())];

    /// <summary>The start of a section (default when off).</summary>
    /// <returns>The stopwatch timestamp and the bytes the main thread had allocated.</returns>
    public static Mark Begin() => On ? new Mark(Stopwatch.GetTimestamp(), GC.GetAllocatedBytesForCurrentThread()) : default;

    /// <summary>Adds the time and the allocated bytes since <paramref name="begun"/> to a section.</summary>
    /// <param name="section">The section.</param>
    /// <param name="begun">What <see cref="Begin"/> returned.</param>
    public static void End(Section section, Mark begun)
    {
        if (On)
        {
            Sums[(int)section] += Stopwatch.GetTimestamp() - begun.Time;
            Bytes[(int)section] += GC.GetAllocatedBytesForCurrentThread() - begun.Bytes;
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

    /// <summary>The sums since the last call (milliseconds, then kilobytes allocated), then starts again from zero.</summary>
    /// <param name="values">Two places per section: all times first, then all kilobytes.</param>
    /// <returns>The core ticks in that time.</returns>
    public static long Take(Span<double> values)
    {
        for (var i = 0; i < Sums.Length; i++)
        {
            values[i] = Sums[i] * 1000.0 / Stopwatch.Frequency;
            values[Sums.Length + i] = Bytes[i] / 1024.0;
            Sums[i] = 0;
            Bytes[i] = 0;
        }

        var ticks = Ticks;
        Ticks = 0;
        return ticks;
    }

    /// <summary>Where a section began: stopwatch timestamp and bytes allocated on the main thread.</summary>
    /// <param name="Time">The stopwatch timestamp.</param>
    /// <param name="Bytes">The bytes allocated so far.</param>
    public readonly record struct Mark(long Time, long Bytes);
}
