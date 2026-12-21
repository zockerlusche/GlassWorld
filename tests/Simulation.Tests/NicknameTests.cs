using System.Text.Json;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;
using Microsoft.Data.Sqlite;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3176 (B2572, B9 R11.3, GWTL #53274): at first sight of someone whose name it does not know, an inhabitant names them by
/// the first feature of the data list it sees and keeps it; the request carries it until the name is known; a nickname can
/// be heard (the place gossip R6 will call). R11.2 acceptance: two strangers, introduce is offered, after it both know each
/// other and it is no longer offered.
/// </summary>
public sealed class NicknameTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly ContentSet Content = ContentSet.Load(ContentDirectory);
    private static readonly NicknameSettings Rules = Content.Family!.Nicknames!;
    private static readonly DeciderSettings Settings = ContractSerializer.Deserialize<DeciderSettings>(
        File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-nickname-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void AStrangerGetsAFeatureNicknameAtFirstSightAndKeepsIt()
    {
        var (world, inhabitants, _) = Meeting();
        var asker = inhabitants.Get("inh-000001");
        var other = inhabitants.Get("inh-000002");
        other.Appearance = Looks(175, "#517a88");

        world.Step();
        var nickname = asker.Nicknames[other.Id];
        Assert.Equal(("top_blue", false), (nickname.Feature, nickname.Heard));

        // It stays, even when what it fitted changes (no new name every minute).
        other.Appearance = Looks(175, "#9a5a4a");
        for (var i = 0; i < 30; i++)
        {
            world.Step();
        }

        Assert.Equal(nickname, asker.Nicknames[other.Id]);

        // The far ones are not seen, so they have no nickname.
        Assert.DoesNotContain("inh-000003", asker.Nicknames.Keys);
    }

    [Theory]
    [InlineData(0.5, null, 175, "#517a88", "limping")]
    [InlineData(0.1, null, 175, "#517a88", "top_blue")]
    [InlineData(0.0, "child", 190, "#517a88", "child")]
    [InlineData(0.0, "elder", 190, "#517a88", "elder")]
    [InlineData(0.0, "adult", 190, "#517a88", "tall")]
    [InlineData(0.0, "adult", 170, "#9a5a4a", "top_red")]
    [InlineData(0.0, "adult", 170, "#f27a24", "top_orange")]
    [InlineData(0.0, "adult", 170, "#c9b38a", "top_light")]
    public void TheFirstFittingFeatureOfTheDataWins(double legPain, string? stage, int heightCm, string top, string expected)
    {
        var (_, inhabitants, _) = Meeting();
        var other = inhabitants.Get("inh-000002");
        other.Appearance = Looks(heightCm, top);
        other.LifeStage = stage;
        inhabitants.PainsOf = id => id == other.Id && legPain > 0 ? [new HeldPain(id, "leg", legPain, null, 0)] : [];

        Assert.Equal(expected, inhabitants.FeatureOf(other));
    }

    [Fact]
    public void WithoutTheDataNobodyGetsANickname()
    {
        var (world, inhabitants, _) = Meeting(rules: false);
        inhabitants.Get("inh-000002").Appearance = Looks(175, "#517a88");
        world.Step();
        Assert.All(inhabitants.All, i => Assert.Empty(i.Nicknames));
    }

    [Fact]
    public void ANicknameCanBeHeardOnlyWithoutANameOrANicknameOfOnesOwn()
    {
        var (world, inhabitants, _) = Meeting();
        var hearer = inhabitants.Get("inh-000003");
        var about = inhabitants.Get("inh-000002");

        Assert.False(inhabitants.HearNickname(world, hearer.Id, about.Id, "not_a_feature"));
        Assert.True(inhabitants.HearNickname(world, hearer.Id, about.Id, "limping"));
        Assert.Equal(("limping", true), (hearer.Nicknames[about.Id].Feature, hearer.Nicknames[about.Id].Heard));
        Assert.False(inhabitants.HearNickname(world, hearer.Id, about.Id, "tall"));
        Assert.Equal("limping", hearer.Nicknames[about.Id].Feature);

        var knower = inhabitants.Get("inh-000004");
        knower.KnownNames.Add(about.Id);
        Assert.False(inhabitants.HearNickname(world, knower.Id, about.Id, "limping"));
        Assert.False(inhabitants.HearNickname(world, about.Id, about.Id, "limping"));
    }

    [Fact]
    public void TheRequestCarriesTheNicknameWithTheSexUntilTheNameIsKnown()
    {
        var unknown = AskOnce(knows: false);
        Assert.Empty(ContractValidator.Validate("decision-request", ContractSerializer.Serialize(unknown.Request)));
        var seen = Assert.Single(unknown.Request.Perception.Inhabitants, i => i.Id == unknown.Other.Id);
        Assert.Null(seen.Called!.Name);
        Assert.Equal("top_blue", seen.Called.Label);
        Assert.Equal(unknown.Other.Sex, seen.Called.Sex);

        // Once the name is known the name counts; the nickname stays as a memory.
        var known = AskOnce(knows: true);
        seen = Assert.Single(known.Request.Perception.Inhabitants, i => i.Id == known.Other.Id);
        Assert.Equal(known.Other.Name, seen.Called!.Name);
        Assert.Null(seen.Called.Label);
        Assert.Null(seen.Called.Sex);
        Assert.Contains(known.Other.Id, known.Asker.Nicknames.Keys);
    }

    [Fact]
    public void TwoStrangersAreOfferedIntroduceKnowEachOtherAfterItAndAreNotOfferedItAgain()
    {
        // R11.2 acceptance: the meeting itself is NamingTests; here the whole way in one world with nicknames on.
        var naming = Content.Knowledge.Naming!;
        var (world, inhabitants, _) = Meeting();
        var a = inhabitants.Get("inh-000001");
        var b = inhabitants.Get("inh-000002");
        b.Appearance = Looks(175, "#517a88"); // a feature to be named by (a placeholder world draws no appearance)
        world.Step();
        Assert.True(InhabitantsSystem.HasPurpose(Content.Knowledge, a, b, naming.Action));
        Assert.Contains(b.Id, a.Nicknames.Keys);

        a.Activity = new Activity(naming.Action, b.Id, b.Position, null);
        for (var i = 0; i < 1_000 && a.Activity is not null; i++)
        {
            world.Step();
        }

        Assert.Contains(b.Id, a.KnownNames);
        Assert.Contains(a.Id, b.KnownNames);
        Assert.False(InhabitantsSystem.HasPurpose(Content.Knowledge, a, b, naming.Action));
        Assert.False(InhabitantsSystem.HasPurpose(Content.Knowledge, b, a, naming.Action));
    }

    [Fact]
    public void NicknamesAreSavedHashedAndComeBackFromTheSaveGame()
    {
        var host = SimulationHost.CreatePlaceholderWorld(ContentDirectory, 7, new MockDecisionPort(), "de");
        for (var i = 0; i < 5; i++)
        {
            host.World.Step();
        }

        var before = host.Inhabitants.All.ToDictionary(i => i.Id, i => i.Nicknames.ToDictionary(n => n.Key, n => n.Value));
        Assert.Contains(before.Values, n => n.Count > 0);

        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "world.sqlite");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, Settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));

        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        foreach (var inhabitant in loaded.Inhabitants.All)
        {
            Assert.Equal(before[inhabitant.Id], inhabitant.Nicknames.ToDictionary(n => n.Key, n => n.Value));
        }

        // A changed nickname changes the hash.
        var someone = loaded.Inhabitants.All.First(i => i.Nicknames.Count > 0);
        var (other, held) = someone.Nicknames.First();
        someone.Nicknames[other] = held with { Heard = !held.Heard };
        Assert.NotEqual(host.World.StateHash(), loaded.World.StateHash());
    }

    [Fact]
    public void TheDataNamesOnlyKnownFeaturesBodyPartsAndStagesAndEveryFeatureHasItsWords()
    {
        bool Known(VocabularyKind kind, string id) => Content.Vocabularies[kind].Entries.Any(e => e.Id == id);
        Assert.All(Rules.Features, r => Assert.True(Known(VocabularyKind.Feature, r.Feature), $"unknown feature {r.Feature}"));
        Assert.All(Rules.Features.SelectMany(r => r.PainPlaces ?? []), p => Assert.True(Known(VocabularyKind.Body_part, p), p));
        Assert.All(Rules.Features.SelectMany(r => r.LifeStages ?? []), s => Assert.True(Known(VocabularyKind.Life_stage, s), s));

        // Exactly one kind of condition per rule; never weight, build, skin, hair or eye colour (GWTL #53274).
        Assert.All(Rules.Features, r => Assert.Equal(1, new object?[] { r.PainPlaces, r.LifeStages, r.HeightFromCm, r.TopColor }.Count(c => c is not null)));
        Assert.DoesNotContain(Rules.Features, r => r.Feature is "short" or "fat" or "thin");

        foreach (var locale in new[] { "de", "en" })
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(ContentDirectory, "i18n", locale + ".json")));
            var keys = doc.RootElement.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("key").GetString()).ToHashSet(StringComparer.Ordinal);
            foreach (var rule in Rules.Features)
            {
                Assert.Contains($"msg.nickname.{rule.Feature}.female", keys);
                Assert.Contains($"msg.nickname.{rule.Feature}.male", keys);
            }
        }
    }

    private static Appearance Looks(int heightCm, string top) =>
        new(heightCm, 500, "#c08a6a", "short", "#3a2a1a", "plain", top, "#4a4552", "adult", new Dictionary<string, double>(StringComparer.Ordinal), 1.0);

    private static (DecisionRequest Request, Inhabitant Asker, Inhabitant Other) AskOnce(bool knows)
    {
        var port = new SilentPort();
        var world = new World(3, Content.Calendar);
        var objects = new WorldObjects(Content.Objects);
        var inhabitants = new InhabitantsSystem(Content.InhabitantModel, Content.Actions, Content.Brain, Content.Gaits, objects, world.Calendar.Settings.TicksPerHour)
        {
            Knowledge = Content.Knowledge,
            Names = Content.InhabitantNames,
            NicknameRules = Rules,
        };
        var decisions = new DecisionsSystem(Settings, inhabitants, objects, Content.Actions, Content.Brain, Content.Vocabularies[VocabularyKind.Action], port, Content.Inventions.Guard, "de")
        {
            Knowledge = Content.Knowledge,
        };
        world.Add(objects).Add(decisions).Add(inhabitants);
        inhabitants.SpawnStartInhabitants(world, [new Position(0, 0), new Position(3, 0), new Position(500, 500), new Position(1000, 0)]);
        var asker = inhabitants.Get("inh-000001");
        var other = inhabitants.Get("inh-000002");
        asker.Nicknames[other.Id] = new HeldNickname("top_blue", false, 0);
        if (knows)
        {
            asker.KnownNames.Add(other.Id);
        }

        objects.Spawn("blue_berry", new Position(2, 0));
        world.Step();
        return (port.Requests.First(r => r.Inhabitant.Id == asker.Id), asker, other);
    }

    /// <summary>A and b near each other (idle), the other two far away; nicknames from the data unless switched off.</summary>
    private static (World World, InhabitantsSystem Inhabitants, List<WorldEvent> Events) Meeting(bool rules = true)
    {
        var world = new World(3, Content.Calendar);
        var objects = new WorldObjects(Content.Objects);
        var inhabitants = new InhabitantsSystem(Content.InhabitantModel, Content.Actions, Content.Brain, Content.Gaits, objects, world.Calendar.Settings.TicksPerHour)
        {
            Knowledge = Content.Knowledge,
            Names = Content.InhabitantNames,
            NicknameRules = rules ? Rules : null,
        };
        world.Add(objects).Add(inhabitants);
        inhabitants.SpawnStartInhabitants(world, [new(0, 0), new(1.5, 0), new(60, 60), new(-60, -60)]);
        foreach (var inhabitant in inhabitants.All)
        {
            inhabitant.Activity = new Activity("idle", null, inhabitant.Position, 1_000);
        }

        var events = new List<WorldEvent>();
        inhabitants.Reported += events.Add;
        return (world, inhabitants, events);
    }

    /// <summary>Keeps every request, never answers.</summary>
    private sealed class SilentPort : IDecisionPort
    {
        public List<DecisionRequest> Requests { get; } = [];

        public void Send(string requestId, string requestJson) => Requests.Add(ContractSerializer.Deserialize<DecisionRequest>(requestJson));

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
