using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation;
using GlassWorld.Simulation.Decisions;

namespace GlassWorld.Presentation.Tests;

/// <summary>
/// A3134 (B6 R18, GWTL #52316): the benchmark crowd as bystanders of the game scene - their own id range, one question
/// each when the data asks for it, and through the game screen's feed 100 rows with question marks, the core untouched.
/// </summary>
public sealed class BenchmarkBystanderTests
{
    private static LookBenchmark Data() =>
        ContractSerializer.Deserialize<LookBenchmark>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "look", "benchmark.json")));

    private static HashSet<string> Actions() =>
        [.. ContractSerializer.Deserialize<AnimationLibrary>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "animation", "library.json")))
            .Mappings.Where(m => m.Kind == AnimationMappingKind.Action).Select(m => m.Id)];

    private static (SimulationHost Host, BenchmarkBystanders Crowd) World(bool questions)
    {
        var data = Data();
        data.Crowd.OpenQuestions = questions;
        var host = SimulationHost.CreatePlaceholderWorld(Path.Combine(TestPaths.Root, "content"), (ulong)data.Seed, new MockDecisionPort(), "de");
        var templates = host.Snapshot().Inhabitants.OrderBy(i => i.Id, StringComparer.Ordinal).ToList();
        var plan = BenchmarkCrowdPlan.Build(data.Crowd, (ulong)data.Seed, (0, 0), templates.Count, (_, _) => true, Actions());
        return (host, new BenchmarkBystanders(plan, templates, data.Crowd));
    }

    [Fact]
    public void TheBenchmarkRunsTheGameScreenWithAQuestionOverEveryFigure()
    {
        var crowd = Data().Crowd;

        Assert.True(crowd.GameScreen);
        Assert.True(crowd.OpenQuestions);
        Assert.Equal(100, crowd.Count);
    }

    [Fact]
    public void BystandersHaveTheirOwnIdsAndOneQuestionEachAndMoveWithThePlan()
    {
        var (host, crowd) = World(questions: true);

        var now = crowd.At(0);
        var later = crowd.At(30);

        Assert.Equal(100, now.Count);
        Assert.All(now, b => Assert.StartsWith(BenchmarkCrowdPlan.IdPrefix, b.Id, StringComparison.Ordinal));
        Assert.DoesNotContain(host.Inhabitants.All, i => i.Id.StartsWith(BenchmarkCrowdPlan.IdPrefix, StringComparison.Ordinal));
        Assert.Equal(now.Count, now.Select(b => b.Id).Distinct().Count());
        Assert.All(now, b => Assert.Equal([b.Id + "_q"], b.PuzzlingQuestionIds));
        Assert.Contains(now.Zip(later), pair => pair.First.Position != pair.Second.Position); // the walkers walk
        Assert.Equal(now.Select(b => b.Id), later.Select(b => b.Id));
    }

    [Fact]
    public void WithoutTheSwitchTheBystandersHaveNoQuestion()
    {
        var (_, crowd) = World(questions: false);

        Assert.All(crowd.At(0), b => Assert.Empty(b.OpenQuestionIds));
    }

    [Fact]
    public void TheGameScreensFeedShowsAHundredMoreRowsWithMarksAndTheCoreStaysAsItWas()
    {
        var (host, crowd) = World(questions: true);
        var hash = host.World.StateHash();
        var inhabitants = host.Inhabitants.All.Count();

        var rows = new WorldFeed(host, () => crowd.At(0)).Inhabitants();

        Assert.Equal(inhabitants + 100, rows.Count);
        Assert.Equal(100, rows.Count(r => r.PuzzlingQuestions == 1 && r.Id.StartsWith(BenchmarkCrowdPlan.IdPrefix, StringComparison.Ordinal)));
        Assert.Equal(hash, host.World.StateHash());
    }

    [Fact]
    public void ATemplateInTheBystandersRangeIsRefused()
    {
        var data = Data();
        var host = SimulationHost.CreatePlaceholderWorld(Path.Combine(TestPaths.Root, "content"), (ulong)data.Seed, new MockDecisionPort(), "de");
        var template = host.Snapshot().Inhabitants[0] with { Id = BenchmarkCrowdPlan.IdPrefix + "x" };
        var plan = BenchmarkCrowdPlan.Build(data.Crowd, (ulong)data.Seed, (0, 0), 1, (_, _) => true, Actions());

        Assert.Throws<ArgumentException>(() => new BenchmarkBystanders(plan, [template], data.Crowd));
    }
}
