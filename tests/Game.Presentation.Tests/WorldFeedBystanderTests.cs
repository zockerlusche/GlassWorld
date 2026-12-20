using System.Text.Json;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.View;

namespace GlassWorld.Presentation.Tests;

/// <summary>
/// A3134 (B6 R18, GWTL #52304): the benchmark's drawn crowd appears in the game screen's feed as if it were inhabitants -
/// without it the feed is exactly what it was, and with it nothing is written into the core.
/// </summary>
public sealed class WorldFeedBystanderTests
{
    private static SimulationHost NewWorld() =>
        SimulationHost.CreatePlaceholderWorld(Path.Combine(TestPaths.Root, "content"), 1, new MockDecisionPort(), "de");

    private static List<InhabitantSnapshot> Crowd(SimulationHost host, int count)
    {
        var template = host.Snapshot().Inhabitants[0];
        return [.. Enumerable.Range(0, count).Select(n => template with
        {
            Id = $"bench_{n:000}",
            OpenQuestionIds = [$"bench_{n:000}_q"],
            PuzzlingQuestionIds = [$"bench_{n:000}_q"],
        })];
    }

    [Fact]
    public void WithoutBystandersTheSnapshotIsByteForByteTheCoresOne()
    {
        var host = NewWorld();
        for (var tick = 0; tick < 30; tick++)
        {
            host.World.Step();
        }

        var fed = JsonSerializer.Serialize(new WorldFeed(host).Snapshot);
        var core = JsonSerializer.Serialize(host.Snapshot());

        Assert.Equal(core, fed);
    }

    [Fact]
    public void BystandersAreListedAfterTheInhabitantsWithTheirQuestionsAndTheCoreStaysUntouched()
    {
        var host = NewWorld();
        for (var tick = 0; tick < 30; tick++)
        {
            host.World.Step();
        }
        var hash = host.World.StateHash();
        var inhabitants = host.Inhabitants.All.Count();
        var crowd = Crowd(host, 100);

        var feed = new WorldFeed(host, () => crowd);
        var rows = feed.Inhabitants();

        Assert.Equal(inhabitants + 100, rows.Count);
        Assert.Equal([.. crowd.Select(c => c.Id)], rows.Skip(inhabitants).Select(r => r.Id));
        Assert.All(rows.Skip(inhabitants), r => Assert.Equal(1, r.PuzzlingQuestions));
        Assert.Equal(100, feed.OpenQuestions().Count(q => q.InhabitantId.StartsWith("bench_", StringComparison.Ordinal)));
        Assert.NotNull(feed.Card("bench_042"));
        Assert.DoesNotContain(feed.Questions(), q => q.InhabitantId.StartsWith("bench_", StringComparison.Ordinal)); // the core asks nothing
        Assert.Equal(hash, host.World.StateHash());
        Assert.Equal(inhabitants, host.Inhabitants.All.Count());
    }

    [Fact]
    public void TheBystandersAreReadAgainWhenTheTickMoves()
    {
        var host = NewWorld();
        var calls = 0;
        var feed = new WorldFeed(host, () =>
        {
            calls++;
            return Crowd(host, 3);
        });

        _ = feed.Snapshot;
        _ = feed.Snapshot;
        host.World.Step();
        _ = feed.Snapshot;

        Assert.Equal(2, calls);
    }
}
