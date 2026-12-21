using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A2843 (D3723 B2, B10, B17): the order the systems run in is fixed by this test for every kind of world - the
/// placeholder start and the island, each with the data switches off and with the parameter core on
/// (<c>body.stores.enabled</c>). A change of the order is then a deliberate one: the list here is rewritten in the same
/// pull request, with the reason. And the state hash names its parts, so a broken save or replay names the system.
/// </summary>
public sealed class SystemOrderTests
{
    private const string Preset = "start_island";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    private static readonly string[] PlaceholderOff =
    [
        "objects", "ai_budget", "decisions", "inhabitants", "player", "invention", "night_jobs", "night_queue",
        "processes", "fire", "forgetting", "census", "activities", "aging", "family", "life_end", "pain", "thing_marks", "milestones", "chronicle",
        "chronicle_night", "writing", "skills", "needs", "skill_levels", "mailbox", "favourites", "conversation",
        "dialogue", "look_epoch", "material_ideas", "failure_questions"
    ];

    private static readonly string[] PlaceholderStores =
    [
        "objects", "ai_budget", "decisions", "inhabitants", "player", "invention", "night_jobs", "night_queue",
        "processes", "fire", "forgetting", "census", "activities", "aging", "family", "life_end", "stores", "conditions", "pain", "thing_marks", "milestones",
        "chronicle", "chronicle_night", "writing", "skills", "needs", "skill_levels", "mailbox", "favourites",
        "conversation", "dialogue", "look_epoch", "material_ideas", "failure_questions"
    ];

    private static readonly string[] IslandOff =
    [
        "worldmap", "weather", "nature", "animals", "creatures", "objects", "ai_budget", "decisions", "inhabitants", "exploration",
        "player", "invention", "night_jobs", "night_queue", "processes", "fire", "digging", "crossing", "arrival", "settlement", "body", "forgetting",
        "census", "activities", "aging", "family", "life_end", "pain", "durability", "thing_marks", "milestones", "chronicle", "chronicle_night", "writing",
        "skills", "needs", "skill_levels", "mailbox", "favourites", "conversation", "dialogue", "look_epoch",
        "material_ideas", "failure_questions"
    ];

    private static readonly string[] IslandStores =
    [
        "worldmap", "weather", "nature", "animals", "creatures", "objects", "ai_budget", "decisions", "inhabitants", "exploration",
        "player", "invention", "night_jobs", "night_queue", "processes", "fire", "digging", "crossing", "arrival", "settlement", "body", "forgetting",
        "census", "activities", "aging", "family", "life_end", "stores", "conditions", "pain", "durability", "thing_marks", "milestones", "chronicle",
        "chronicle_night", "writing", "skills", "needs", "skill_levels", "mailbox", "favourites", "conversation",
        "dialogue", "look_epoch", "material_ideas", "failure_questions"
    ];

    public static TheoryData<string, bool, bool> Worlds() => new()
    {
        { "placeholder", false, false },
        { "placeholder", false, true },
        { "island", true, false },
        { "island", true, true },
    };

    [Theory]
    [MemberData(nameof(Worlds))]
    public void TheSystemsRunInTheOrderThisTestHolds(string name, bool island, bool stores)
    {
        var expected = (island, stores) switch
        {
            (false, false) => PlaceholderOff,
            (false, true) => PlaceholderStores,
            (true, false) => IslandOff,
            _ => IslandStores,
        };

        var names = Host(island, stores).World.SystemNames;

        Assert.True(expected.SequenceEqual(names), $"{name}, stores {stores}: [{string.Join(", ", names.Select(n => $"\"{n}\""))}]");

        // D3723 B2: failures wait for the end of the tick (DecisionsSystem.Failures) - nothing may run after them.
        Assert.Equal("failure_questions", names[^1]);
    }

    [Fact]
    public void TheStateHashHasAPartPerSystemWithStateAndTheyNameWhatDiffers()
    {
        var a = SimulationHost.CreatePlaceholderWorld(ContentDirectory, 11, new MockDecisionPort(), "de");
        var b = SimulationHost.CreatePlaceholderWorld(ContentDirectory, 11, new MockDecisionPort(), "de");
        a.World.Run(30);
        b.World.Run(30);

        var parts = a.World.StateHashes();
        Assert.Equal([World.WorldPart, World.RandomPart], parts.Take(2).Select(p => p.Part));
        Assert.Equal(parts.Skip(2).Select(p => p.Part), a.World.SystemNames.Where(parts.Select(p => p.Part).Contains));
        Assert.Equal(parts.Select(p => p.Part).Distinct(StringComparer.Ordinal).Count(), parts.Count);
        Assert.Empty(World.DifferentParts(parts, b.World.StateHashes()));
        Assert.Equal(a.World.StateHash(), b.World.StateHash());

        // One more thing in one world: the objects differ, and only what holds that thing.
        b.Objects.Spawn("flint", new Position(1, 1));
        var differ = World.DifferentParts(parts, b.World.StateHashes());
        Assert.Contains("objects", differ);
        Assert.DoesNotContain(World.WorldPart, differ);
        Assert.DoesNotContain(World.RandomPart, differ);
        Assert.NotEqual(a.World.StateHash(), b.World.StateHash());
    }

    [Fact]
    public void APartOnlyOneSideHasCountsAsDifferent()
    {
        (string, string)[] expected = [("world", "1"), ("a", "2"), ("b", "3")];
        (string, string)[] actual = [("world", "1"), ("b", "4"), ("c", "5")];
        Assert.Equal(["a", "b", "c"], World.DifferentParts(expected, actual));
    }

    private static SimulationHost Host(bool island, bool stores)
    {
        var content = ContentSet.Load(ContentDirectory);
        content.Body!.Stores!.Enabled = stores;
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        return SimulationHost.Assemble(content, settings, new World(7, content.Calendar), new MockDecisionPort(), "de", island ? Preset : null, new ScriptedJobPort());
    }
}
