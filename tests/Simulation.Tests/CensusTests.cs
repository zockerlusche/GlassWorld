using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>A1343 8c (D957 section 8): the daily census of the statistics tab - counted from the data, kept, saved, never hashed.</summary>
public sealed class CensusTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void EachDayIsCountedFromTheWorldAsItIsThen()
    {
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 7, new MockDecisionPort(), "de", "start_island");
        var census = host.Census!;
        var perDay = host.World.Calendar.TicksPerDay;
        // The systems see the tick before it counts up: a day closes in the step that starts at its last tick + 1.
        for (var t = 0L; t <= 2 * perDay; t++)
        {
            host.World.Step();
        }

        Assert.Equal([0L, 1L], census.Days.Select(d => d.Day));

        // Cross-check (Gegenprobe): the last day equals a count of the world now.
        var counted = CensusSystem.Count(1, host.Inhabitants.All, host.Inventions.Inventions.Count);
        Assert.Equal(counted, census.Days[^1]);
        Assert.Equal(host.Inhabitants.All.Count(), census.Days[^1].Inhabitants);
        Assert.InRange(census.Days[^1].WillToLiveLowest, 0, census.Days[^1].WillToLiveMean);
    }

    [Fact]
    public void TheCensusKeepsTheDataDaysAndStaysOutOfTheHash()
    {
        var empty = new List<Inhabitant>();
        var system = new CensusSystem(null!, () => 0, 10, 3);
        system.Restore([.. Enumerable.Range(0, 5).Select(d => new CensusDay(d, 0, 0, 0, 0, 0))]);
        Assert.Equal([2L, 3L, 4L], system.Days.Select(d => d.Day));
        Assert.False(system.HasState);
        Assert.Equal(new CensusDay(9, 0, 0, 0, 0, 2), CensusSystem.Count(9, empty, 2));
    }

    [Fact]
    public void TheCensusComesBackAfterSavingAndLoading()
    {
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 7, new MockDecisionPort(), "de", "start_island");
        for (var t = 0L; t <= host.World.Calendar.TicksPerDay; t++)
        {
            host.World.Step();
        }

        var path = Path.Combine(Path.GetTempPath(), $"gw-census-{Guid.NewGuid():N}.db");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var back = SaveGameStore.Load(path).Census;
            Assert.NotEmpty(host.Census!.Days);
            Assert.Equal(host.Census.Days, back);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + "*"))
            {
                File.Delete(file);
            }
        }
    }
}
