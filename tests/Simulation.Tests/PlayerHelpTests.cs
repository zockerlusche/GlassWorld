using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.Player;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// B3057 (A2812): the player's help wears off - a gift that helps counts once; its effect on trust and respect towards
/// the player falls with the number of recent helps (curve), and frequent help with a need weakens the own search for
/// it (search curve, never 0). All values come from content/player/gift_rules.json (help).
/// </summary>
public sealed class PlayerHelpTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-player-help-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void AGiftThatHelpsCountsOnceAndTheSecondHelpWorksWeakerOnTrustAndRespect()
    {
        var host = WorldWithThirsty(out var inhabitant);
        var help = host.Content.GiftRules.Help!;
        var curve = help.Curve.ToList();
        Assert.True(curve[1] < curve[0], "the data's curve falls");
        var start = Relation(host, inhabitant);
        var helped = 0;
        host.Inhabitants.Reported += e => helped += e.Kind == PlayerSystem.PlayerHelped ? 1 : 0;

        var first = GiveAndWait(host, inhabitant, x: 3);
        Assert.Equal("thirst", first.Detail);
        var once = Relation(host, inhabitant);
        Assert.Equal(start.Trust + (help.Trust * curve[0]), once.Trust, 9);
        Assert.Equal(start.Respect + (help.Respect * curve[0]), once.Respect, 9);
        Assert.Equal(start.Affection, once.Affection, 9);

        var second = GiveAndWait(host, inhabitant, x: -3);
        Assert.NotEqual(first.TargetId, second.TargetId);
        var twice = Relation(host, inhabitant);
        Assert.Equal(once.Trust + (help.Trust * curve[1]), twice.Trust, 9);
        Assert.Equal(once.Respect + (help.Respect * curve[1]), twice.Respect, 9);

        // Each thing helps once: two gifts, two helps - drinking again from the second one counts no more.
        inhabitant.Needs["thirst"] = 0.05;
        host.World.Run(host.World.Calendar.Settings.TicksPerHour * 6);
        Assert.Equal(2, host.Player.Helps.Count);
        Assert.Equal(2, helped);
    }

    [Fact]
    public void FrequentHelpWeakensTheOwnSearchForTheSameNeedButNeverToNothingAndTheWindowForgets()
    {
        var host = WorldWithThirsty(out var inhabitant);
        var help = host.Content.GiftRules.Help!;
        var search = help.SearchCurve.ToList();
        Assert.Equal(search[0], host.Player.SearchFactor(inhabitant.Id, "thirst"));

        GiveAndWait(host, inhabitant, x: 3);
        GiveAndWait(host, inhabitant, x: -3);
        Assert.Equal(search[Math.Min(2, search.Count - 1)], host.Player.SearchFactor(inhabitant.Id, "thirst"));
        Assert.True(host.Player.SearchFactor(inhabitant.Id, "thirst") > 0);
        Assert.Equal(search[0], host.Player.SearchFactor(inhabitant.Id, "hunger"));
        Assert.Equal(search[0], host.Player.SearchFactor("inh-000099", "thirst"));

        // After the window the helps are forgotten and the search is whole again.
        host.World.Run((long)Math.Ceiling(help.WindowHours * host.World.Calendar.Settings.TicksPerHour) + 1);
        Assert.Empty(host.Player.Helps);
        Assert.Equal(search[0], host.Player.SearchFactor(inhabitant.Id, "thirst"));
    }

    [Fact]
    public void TheRoutineSearchesLessForANeedTheWorldSaysWasHelpedOften()
    {
        // The hook sits on the scratch (the brain is shared by all worlds), like Feels.
        var host = WorldWithThirsty(out var inhabitant);
        inhabitant.Needs["thirst"] = 0.3;
        inhabitant.Beliefs.Set("spring_water", "drinkable", true, 1.0);
        var brain = host.Content.Brain;
        var plain = new UtilityBrain.Scratch();
        var helped = new UtilityBrain.Scratch { SearchFactor = (_, need) => need == "thirst" ? 0.5 : 1.0 };
        var empty = new HashSet<string>(StringComparer.Ordinal);

        var whole = Assert.Single(brain.Candidates(inhabitant, [], empty, null, null, plain), c => c.SearchFor == "thirst");
        var weaker = Assert.Single(brain.Candidates(inhabitant, [], empty, null, null, helped), c => c.SearchFor == "thirst");

        Assert.True(whole.Score > 0);
        Assert.Equal(whole.Score * 0.5, weaker.Score, 9);
        Assert.Equal(whole.Action, weaker.Action);
    }

    [Fact]
    public void AWorldWithoutGiftsKeepsItsHashAndHelpsSurviveSavingAndLoading()
    {
        var host = WorldWithThirsty(out var inhabitant);
        Assert.Null(host.Player.Capture().Helps);
        Assert.Null(host.Player.Capture().Given);

        GiveAndWait(host, inhabitant, x: 3);
        Assert.True(host.Decisions.Submit(new PlayerCommand(PlayerSystem.PlaceGift, null) { TypeId = "apple", X = 0, Z = 4 }).Accepted);
        host.World.Step();
        Assert.NotNull(host.Player.Capture().Given);

        var path = Path.Combine(_directory, "world.sqlite");
        Directory.CreateDirectory(_directory);
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = Contracts.Validation.ContractSerializer.Deserialize<Contracts.DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, new ReplayDecisionPort(host.Decisions.Log), "de"), SaveGameStore.Load(path));

        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        Assert.Equal(host.Player.Helps, loaded.Player.Helps);
        Assert.Equal(host.Player.SearchFactor(inhabitant.Id, "thirst"), loaded.Player.SearchFactor(inhabitant.Id, "thirst"));
    }

    [Fact]
    public void SavedInTheMiddleOfTheWindowLoadedAndRunOnIsTheSameAsRunningThrough()
    {
        // Review GW1/GWTL #663: the search factor reads the world's tick, so the first tick after loading counts the
        // helps in the window as the running world does.
        var host = WorldWithThirsty(out var inhabitant);
        GiveAndWait(host, inhabitant, x: 3);
        GiveAndWait(host, inhabitant, x: -3);

        // The gifts go away, so the thirsty inhabitant searches (with the weakened factor) instead of drinking from a
        // gift: drinking from a loaded spring diverges on main already (reported apart, not this change).
        foreach (var id in Given(host))
        {
            host.Objects.Remove(id);
        }

        inhabitant.Needs["thirst"] = 0.2;
        var path = Path.Combine(_directory, "middle.sqlite");
        Directory.CreateDirectory(_directory);
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = Contracts.Validation.ContractSerializer.Deserialize<Contracts.DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, new ReplayDecisionPort(host.Decisions.Log), "de"), SaveGameStore.Load(path));
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        Assert.NotEmpty(loaded.Player.Helps);
        Assert.True(loaded.Player.SearchFactor(inhabitant.Id, "thirst") < 1.0);

        for (var t = 0; t < 2 * host.World.Calendar.Settings.TicksPerHour; t++)
        {
            host.World.Step();
            loaded.World.Step();
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        }

        Assert.Equal(host.Player.SearchFactor(inhabitant.Id, "thirst"), loaded.Player.SearchFactor(inhabitant.Id, "thirst"));
    }

    private static Relation Relation(SimulationHost host, Inhabitant inhabitant) =>
        inhabitant.Relationships.Get(ConversationSystem.PlayerId, host.Player.RelationStart);

    /// <summary>
    /// Places spring water next to the thirsty inhabitant and runs until a help is counted; earlier gifts are taken away
    /// first, so the new one is the water at hand.
    /// </summary>
    private static WorldEvent GiveAndWait(SimulationHost host, Inhabitant inhabitant, double x)
    {
        foreach (var id in Given(host))
        {
            host.Objects.Remove(id);
        }

        inhabitant.Needs["thirst"] = 0.05;
        var placed = host.Decisions.Submit(new PlayerCommand(PlayerSystem.PlaceGift, null) { TypeId = "spring_water", X = inhabitant.Position.X + x, Z = inhabitant.Position.Z });
        Assert.True(placed.Accepted, placed.ReasonKey);
        var seq = host.Inhabitants.LastEventSeq;
        for (long t = 0; t < host.World.Calendar.TicksPerDay; t++)
        {
            host.World.Step();
            if (host.Inhabitants.EventsSince(seq).Select(e => e.Event).FirstOrDefault(e => e.Kind == PlayerSystem.PlayerHelped) is { } helped)
            {
                Assert.Equal(inhabitant.Id, helped.InhabitantId);
                return helped;
            }

            seq = host.Inhabitants.LastEventSeq;
        }

        throw new Xunit.Sdk.XunitException("no help counted within a day");
    }

    /// <summary>The spring water in the world - in this empty world only the gifts.</summary>
    private static List<string> Given(SimulationHost host) =>
        [.. host.Objects.All.Where(o => o.TypeId == "spring_water").Select(o => o.Id)];

    private static SimulationHost WorldWithThirsty(out Inhabitant inhabitant)
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 1, new MockDecisionPort(), "de");
        var needs = host.Content.InhabitantModel.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal);
        needs["thirst"] = 0.05;
        inhabitant = new Inhabitant("inh-000001", "female", 1, new Position(0, 0), needs, new Dictionary<string, double>(StringComparer.Ordinal), new Dictionary<string, double>(StringComparer.Ordinal), 0.8);
        host.Inhabitants.Add(inhabitant);
        return host;
    }
}
