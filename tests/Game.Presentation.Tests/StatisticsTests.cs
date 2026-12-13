using GlassWorld.Presentation.World;
using GlassWorld.Simulation.Inhabitants;

namespace GlassWorld.Presentation.Tests;

/// <summary>A1343 8c (D957 section 8): the statistics tab draws the core's census as lines - from the data, nothing judged.</summary>
public sealed class StatisticsTests
{
    [Fact]
    public void TheLinesAreTheCensusDaysInTheTabsOrder()
    {
        var days = new[] { new CensusDay(0, 2, 800, 700, 10, 0), new CensusDay(1, 2, 760, 650, 14, 1), new CensusDay(2, 3, 740, 600, 15, 1) };
        var lines = Statistics.Lines(days);
        Assert.Equal(["ui.statistics.inhabitants", "ui.statistics.will_to_live", "ui.statistics.knowledge", "ui.statistics.inventions"], lines.Select(l => l.Key));
        Assert.Equal([2.0, 2, 3], lines[0].Values);
        Assert.Equal(740, lines[1].Latest);
        Assert.True(lines[1].Permille);
        Assert.Equal(2, lines[3].LatestDay);
        Assert.Empty(Statistics.Lines([]));
    }

    [Fact]
    public void EveryTextOfTheTabIsThereInBothLanguages()
    {
        foreach (var language in new[] { "de", "en" })
        {
            var catalog = File.ReadAllText(Path.Combine(TestPaths.Root, "content", "i18n", language + ".json"));
            foreach (var key in new[] { "ui.statistics.title", "ui.zone.tab.statistics", "ui.statistics.empty", "ui.statistics.line", "ui.statistics.percent", "ui.statistics.inhabitants", "ui.statistics.will_to_live", "ui.statistics.knowledge", "ui.statistics.inventions" })
            {
                Assert.Contains($"\"{key}\"", catalog, StringComparison.Ordinal);
            }
        }
    }
}
