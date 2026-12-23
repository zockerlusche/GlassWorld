using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Headless.Tests;

/// <summary>
/// A3175 (A1394 part 8, A13; GWTL #53271): the smoke fixture - made in the test (never checked in), every part reached the core's
/// own way, the save passes the load check with the same hash, and its golden hash makes a change of the core visible.
/// </summary>
public sealed class FixtureCommandTests : IDisposable
{
    // The fixture's state hash: a change of the core that changes the fixture shows here (then GW3's smoke numbers too).
    // A3223 PR A2: the fixture's death now hashes its sex (SavedDeath.Sex); the world is the same - without the two hash
    // lines the fixture gives the old 3e478d97cd1a0859... exactly (counter-check L11973, GWTL #55268).
    private const string Golden = "11fcf851da0cb593251ada1c9b7b87b86f2699fdbe27d3ca8f33d37e1fd79254";

    private static readonly string Content = ContentFolder.Find();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "gw-fixture-" + Guid.NewGuid().ToString("N"));

    public FixtureCommandTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void TheFixtureShowsThreeGenerationsAGraveABabyABoatAndTwoSettlements()
    {
        var path = Path.Combine(_folder, "fixture.sqlite");
        var output = new StringWriter();
        var code = FixtureCommand.Run(["--out", path], output);
        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.True(code == ExitCodes.Ok, string.Join('\n', lines.TakeLast(12)));
        var saved = Assert.Single(lines, l => l.StartsWith("FIXTURE_SAVE ", StringComparison.Ordinal));
        // The hash alone, so a changed world shows the new one in full (A3265: the long path cut it off).
        var hash = saved.Split(' ').Single(w => w.StartsWith("hash=", StringComparison.Ordinal))["hash=".Length..];
        Assert.Equal(Golden, hash);

        // The save is a world like any other: the load check takes it, and it holds what the smoke draws.
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(Content, "decider", "settings.json")));
        var host = StateCodec.Restore(new SimulationHostFactory(GlassWorld.Simulation.Content.ContentSet.Load(Content), settings, new GlassWorld.Simulation.Decisions.MockDecisionPort(), "de"), SaveGameStore.Load(path));
        var snapshot = host.Snapshot();
        var baby = Assert.Single(snapshot.Inhabitants, i => i.LifeStage == "baby"); // A3213: it lies beside a parent, no cradle
        Assert.Null(baby.Cradle);
        Assert.DoesNotContain(host.Objects.All, o => o.TypeId == "cradle");
        var parents = host.FamilyView.Tree(baby.Id, 3).Single(n => n.Id == baby.Id).Parents;
        Assert.Equal(2, parents.Count);
        Assert.Contains(host.Family!.Births, b => b.Tick < 0); // the second generation, born before the world (the load path)
        Assert.Contains(host.Family.Births, b => b.Tick >= 0 && b.Child == baby.Id); // the third, born in it

        var grave = Assert.Single(snapshot.Remains);
        Assert.True(grave.Stones >= 2, $"stones {grave.Stones}"); // the fixture asks for two; mourners may set more (A1506: 4)
        Assert.Contains(host.LifeEnd!.Dead, d => d.Id == grave.Who);

        // At least one boat (the smoke asks boats >= 1); A1506: on this world a second one is built in the ten days.
        var boats = host.Inventions.Builds.Where(b => b.BuiltObjectId is not null && host.Objects.TryGet(b.BuiltObjectId, out var t) && host.Crossing!.IsCraft(t.TypeId)).ToList();
        Assert.NotEmpty(boats);
        Assert.All(boats, boat =>
        {
            Assert.Equal(FixtureCommand.BoatFunction, host.Inventions.Invention(host.Objects.All.Single(o => o.Id == boat.BuiltObjectId).TypeId)!.BaseFunction);
            Assert.False(string.IsNullOrEmpty(boat.PlanJson));
        });

        // At least two settlements, each founded by another (seed 7 gives three: the founders' adventure is their own trait).
        Assert.True(host.Settlements!.Settlements.Count >= 2);
        Assert.Equal(host.Settlements.Settlements.Count, host.Settlements.Settlements.Select(s => s.Founder).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void WithoutAnOutputFileTheCommandSaysWhatItNeeds()
    {
        Assert.Throws<ArgumentException>(() => FixtureCommand.Run([], new StringWriter()));
        Assert.Throws<ArgumentException>(() => FixtureCommand.Run(["--out"], new StringWriter()));
    }
}
