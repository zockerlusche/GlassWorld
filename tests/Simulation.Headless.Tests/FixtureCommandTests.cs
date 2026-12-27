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
    // A3220 PR 1: a baby takes no knowledge from words (learns_from_words) - new hash (L12123, head bd3c142e with #892).
    // A3265: a building step teaches portable/building material by what the thing has, the materials follow belief - new
    // hash (CI of #896 after merging main with #894).
    // A3206: every build task keeps why the inventor made it (occasion) in the saved builds - new hash (L12224, head a96332d5).
    // A3251: who knows of the grandmother's death is saved (and hashed), and grief begins only for one awake who sees it -
    // the family asleep at her death learns of it when it wakes, so its grief begins later: a new hash, also a changed
    // world (L12303, head ca2d5be1).
    // A3231 PR 1: places to sleep - the routine's walk when it is time to set off, the choice WHERE whenever sleep wins, the
    // grandmother's bed kept each minute in the evening - new hash (CI of #895 after merging main with #910, head e02effce).
    // A3276: an option is offered only when its request can describe the target - the fixture's questions about a thing
    // another holds in its hand (eat, inspect, pick_up, put_on, wash; 29 options in 6 requests before #895, diagnosis
    // L12318) are no longer offered, so the mock no longer picks them: a new hash and a changed world (CI of #911 after
    // merging main with #895, head e41f3363).
    // A3279: what is rooted is no building part - the hazel bush is rooted, a building step takes no tree or bush: a new hash
    // and a changed world (CI of #917 on main with A3273, head 6f518180).
    // A3220 PR 2: a baby or toddler shows signs and others go by them - the family cares at other times: a new hash and a
    // changed world, ready two hours later (CI of #919, head 2e0a777a).
    // A3277: a free moment also offers to put down what one has with it - the inhabitants choose otherwise: a new hash and a
    // changed world (L12666, head df60bde6).
    // A3293: nobody is shut in behind somebody in a narrow place, and nobody is sent to sleep where a tree stands - walks differ: a
    // new hash and a changed world (CI of #923 on main with A3277, head df3b3740).
    // A3297: a talk ended because the other fell asleep neither rests nor asks a question - new hash (CI of #926, head 75276281).
    // A3232: the measured hollow of an invented thing is part of the state - new hash, the same world: without that one value the
    // hash is main's 77abb75d (L12813).
    // A3318: what hangs too high or has no way to it is remembered and weighs little afterwards - new hash (CI of #938 on main with A3232).
    // A3295: decide v38 with its switches - need_options offers more to choose from, so the mock picks differently - new hash (CI of #963).
    // A3324: the baby wakes earlier for its thirst and its crying can wake the others - new hash and a changed world (CI of #967, head b10f3b82).
    private const string Golden = "8ccf8e7806b264b14b1bfbfaae159d84357062eeef4ef635bf67478437e1778f";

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
        Assert.True(saved.Contains(Golden, StringComparison.Ordinal), saved); // GWTL #55720: the whole line with the hash, not cut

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
    public void UntilTheBodyLiesThereNobodyWasSentToDigOrBury()
    {
        // A3221: the world for measuring whether the dead are buried without the fixture's direction.
        var path = Path.Combine(_folder, "body.sqlite");
        var output = new StringWriter();
        Assert.Equal(ExitCodes.Ok, FixtureCommand.Run(["--out", path, "--until-body"], output));

        var saved = SaveGameStore.Load(path);
        var line = Assert.Single(output.ToString().Split('\n'), l => l.StartsWith("FIXTURE_BODY ", StringComparison.Ordinal));
        Assert.Matches("by_hand_here=(yes|no) by_hand_in_reach=(yes|no) pits_in_reach=[0-9]+", line);
        Assert.Contains(saved.Objects, o => o.TypeId == "departed");
        Assert.DoesNotContain(saved.Objects, o => o.TypeId == "grave");
        Assert.DoesNotContain(saved.Inhabitants, i => i.Activity?.Action == "bury");
    }

    [Fact]
    public void WithoutAnOutputFileTheCommandSaysWhatItNeeds()
    {
        Assert.Throws<ArgumentException>(() => FixtureCommand.Run([], new StringWriter()));
        Assert.Throws<ArgumentException>(() => FixtureCommand.Run(["--out"], new StringWriter()));
    }
}
