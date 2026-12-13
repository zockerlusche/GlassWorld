using GlassWorld.Simulation.Inhabitants;

namespace GlassWorld.Presentation.World;

/// <summary>One line of the statistics tab: its text key, its values per kept day (oldest first) and the last day.</summary>
/// <param name="Key">Text key of the line's name.</param>
/// <param name="Values">One value per census day, oldest first.</param>
/// <param name="LatestDay">The game day of the last value (0 = the first day).</param>
/// <param name="Permille">True when the values are thousandths (shown as percent).</param>
public sealed record StatisticsLine(string Key, IReadOnlyList<double> Values, long LatestDay, bool Permille = false)
{
    /// <summary>The last value, or 0 without days.</summary>
    public double Latest => Values.Count == 0 ? 0 : Values[^1];
}

/// <summary>
/// A1343 8c (B6-11 R17, D957 section 8): what the statistics tab draws - the core's daily census as calm lines over time.
/// Read only, without Godot; no ranking, no judgement.
/// </summary>
public static class Statistics
{
    /// <summary>The lines in the tab's order: inhabitants, mean will to live, knowledge, inventions. None without days.</summary>
    public static IReadOnlyList<StatisticsLine> Lines(IReadOnlyList<CensusDay> days)
    {
        ArgumentNullException.ThrowIfNull(days);
        if (days.Count == 0)
        {
            return [];
        }

        var last = days[^1].Day;
        return
        [
            new("ui.statistics.inhabitants", [.. days.Select(d => (double)d.Inhabitants)], last),
            new("ui.statistics.will_to_live", [.. days.Select(d => (double)d.WillToLiveMean)], last, Permille: true),
            new("ui.statistics.knowledge", [.. days.Select(d => (double)d.Knowledge)], last),
            new("ui.statistics.inventions", [.. days.Select(d => (double)d.Inventions)], last),
        ];
    }
}
