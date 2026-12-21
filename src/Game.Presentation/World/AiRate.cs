using GlassWorld.Contracts;
using GlassWorld.Simulation.Decisions;

namespace GlassWorld.Presentation.World;

/// <summary>
/// A3183 (follow-up to A2820, A1587 S1): the AI service measures how long one AI job takes on this PC (GET /benchmark,
/// B7 S7); the game hands that time to the core as the logged command <c>set_ai_rate</c>, so the day budget counts
/// with this PC's speed instead of the data's fallback. Pure, so the game only asks and sends.
/// </summary>
public static class AiRate
{
    /// <summary>
    /// The measured milliseconds of one language job, or null while there is no usable measurement (none yet, still
    /// running, failed, no language model measured) - then the core keeps its fallback. Never above what the core takes.
    /// </summary>
    public static int? JobMsOf(BenchmarkStatus? status)
    {
        if (status is not { State: BenchmarkStatusState.Done, Result.Language: { SecondsPerJob: > 0 } language })
        {
            return null;
        }

        return (int)Math.Clamp(Math.Round(language.SecondsPerJob * 1000, MidpointRounding.AwayFromZero), 1, AiPace.MaxJobMs);
    }

    /// <summary>
    /// The command to send, or null when there is nothing new: no measurement, or the core already counts with it
    /// (a loaded world has its last logged value) - so the log gets no repeats.
    /// </summary>
    public static PlayerCommand? CommandFor(int? measuredMs, int? coreMs) =>
        measuredMs is { } ms && ms != coreMs ? new PlayerCommand(AiPace.SetAiRate, null) { Amount = ms } : null;

    /// <summary>
    /// Whether to ask again after an answer without a usable measurement: not after a failed run, and only while the
    /// data's questions are not used up (<c>throughput.benchmark_poll_max</c>, with a pause of <c>benchmark_poll_s</c>).
    /// </summary>
    public static bool AskAgain(BenchmarkStatus? status, int asked, ThroughputSettings? throughput) =>
        status?.State != BenchmarkStatusState.Failed && throughput?.BenchmarkPollS is not null && asked <= (throughput.BenchmarkPollMax ?? 0);
}
