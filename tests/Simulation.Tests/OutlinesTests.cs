using GlassWorld.Contracts;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1691 (B5-15, R34/R35; acceptance 15): beyond its sight an inhabitant makes out only outlines of big things and of
/// others - size, direction, a rounded distance, never a type - and it remembers where it last saw each other one.
/// </summary>
public sealed class OutlinesTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-outlines-" + Guid.NewGuid().ToString("N"));

    public OutlinesTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void BeyondSightABigThingAndAnotherShowOnlyAsOutlinesWithSizeDirectionAndRoundedDistance()
    {
        var (host, port) = World();
        var asker = host.Inhabitants.All.First();
        var other = host.Inhabitants.All.Last();
        var sight = host.Inhabitants.SightRadiusMAt(asker.Position);
        var data = host.Content.Perception!;
        var far = new Behaviour.Curve(data.FarBySight).At(sight);
        Assert.True(far > sight + 4, $"far {far} beyond sight {sight}");

        // A tree east beyond sight, the other inhabitant north beyond sight, a pebble (no size) beyond sight too.
        var between = (sight + far) / 2;
        host.Objects.Spawn("birch_tree", new Position(asker.Position.X + between, asker.Position.Z));
        host.Objects.Spawn("flint", new Position(asker.Position.X + between, asker.Position.Z + 1));
        other.Position = new Position(asker.Position.X, asker.Position.Z - between);

        var request = Ask(host, port, asker);
        var outlines = request.Perception.Outlines!;
        Assert.Contains(outlines, o => o.Direction == "east" && o.Size is "large" or "medium" && o.DistanceM % data.RoundToM == 0);
        Assert.Contains(outlines, o => o.Direction == "north" && o.Size == data.InhabitantSize);
        Assert.Equal(2, outlines.Count);
        Assert.DoesNotContain(request.Perception.Inhabitants!, i => i.Id == other.Id);
    }

    [Fact]
    public void AnInhabitantRemembersWhereItLastSawAnotherAndTheSaveKeepsIt()
    {
        var (host, port) = World();
        var asker = host.Inhabitants.All.First();
        var other = host.Inhabitants.All.Last();
        other.Position = new Position(asker.Position.X + 3, asker.Position.Z);
        host.World.Run(2);
        Assert.True(asker.LastSeen.ContainsKey(other.Id));
        var seenAt = asker.LastSeen[other.Id];

        // The other goes far away, out of sight and beyond the far range: the asker still knows where it saw it, and when.
        other.Activity = null;
        other.Position = new Position(asker.Position.X - 400, asker.Position.Z);
        host.World.Run(host.World.Calendar.Settings.TicksPerHour * 2);
        Assert.Equal(seenAt.Tick, asker.LastSeen[other.Id].Tick);
        var remembered = Assert.Single(Ask(host, port, asker).Perception.RememberedInhabitants!, r => r.Id == other.Id);
        Assert.True(remembered.HoursAgo >= 2);

        // Saved and loaded: the same last-seen places, the same hash.
        var path = Path.Combine(_directory, "seen.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = Contracts.Validation.ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
        Assert.Equal(asker.LastSeen[other.Id], loaded.Inhabitants.Get(asker.Id).LastSeen[other.Id]);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
    }

    [Theory]
    [InlineData("name")]
    [InlineData("nickname")]
    [InlineData("none")]
    public void ARememberedOneIsCalledAsTheAskerKnowsItLikeOneInSight(string known)
    {
        // A3223: before, a remembered inhabitant had only an id - the AI read 'someone' even when the asker knew its name.
        var (host, port) = World();
        var asker = host.Inhabitants.All.First();
        var other = host.Inhabitants.All.Last();
        other.Name = "Mara";
        if (known == "name")
        {
            asker.KnownNames.Add(other.Id);
        }
        else if (known == "nickname")
        {
            asker.Nicknames[other.Id] = new HeldNickname("top_blue", false, 0);
        }

        other.Position = new Position(asker.Position.X + 3, asker.Position.Z);
        host.World.Run(2);
        other.Activity = null;
        other.Position = new Position(asker.Position.X - 400, asker.Position.Z);
        host.World.Run(host.World.Calendar.Settings.TicksPerHour);

        var remembered = Assert.Single(Ask(host, port, asker).Perception.RememberedInhabitants!, r => r.Id == other.Id);
        switch (known)
        {
            case "name":
                Assert.Equal("Mara", remembered.Called?.Name);
                Assert.Null(remembered.Called?.Label);
                break;
            case "nickname":
                Assert.Null(remembered.Called?.Name);
                Assert.Equal("top_blue", remembered.Called?.Label);
                break;
            default:
                Assert.Null(remembered.Called); // never a name it does not know (B2462)
                break;
        }
    }

    [Fact]
    public void AVoiceBeyondSightIsHeardFromItsDirectionAndAQuietOneIsNot()
    {
        // A content copy without the far range (far = sight): only what is heard shows beyond sight.
        var copy = Path.Combine(_directory, "content");
        foreach (var file in Directory.GetFiles(ContentDirectory, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(copy, Path.GetRelativePath(ContentDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        var settings = Path.Combine(copy, "perception", "settings.json");
        File.WriteAllText(settings, File.ReadAllText(settings).Replace("\"far_by_sight\": [[0, 0], [10, 40], [60, 150]]", "\"far_by_sight\": [[0, 0], [1000, 0]]", StringComparison.Ordinal));
        var (host, _) = World(copy);
        var asker = host.Inhabitants.All.First();
        var other = host.Inhabitants.All.Last();
        var hearing = host.Content.Perception!.Hearing!;
        var talk = hearing.Actions.Single(a => a.Id == "warn");
        var sight = host.Inhabitants.SightRadiusMAt(asker.Position);
        Assert.True(talk.RangeM > sight + 2, $"a warning is heard ({talk.RangeM} m) beyond sight ({sight:0.0} m) at this hour");

        // Quiet, beyond sight: nothing. Warning there: heard, from the west.
        var at = new Position(asker.Position.X - ((sight + talk.RangeM) / 2), asker.Position.Z);
        other.Position = at;
        // (Asked of the decisions directly: the silent port answers no request, so a second question would not go out.)
        Assert.Empty(host.Decisions.Outlines(host.World, asker) ?? []);
        other.Activity = new Activity("warn", null, at, null) with { RemainingTicks = 100 };
        var outlines = host.Decisions.Outlines(host.World, asker)!;
        var heard = Assert.Single(outlines);
        Assert.Equal(hearing.Size, heard.Size);
        Assert.Equal("west", heard.Direction);
    }

    private static (SimulationHost Host, RecordingPort Port) World(string? content = null)
    {
        var port = new RecordingPort();
        var host = SimulationHost.CreateEmpty(content ?? ContentDirectory, 5, port, "de");
        var model = host.Content.InhabitantModel;
        for (var i = 1; i <= 2; i++)
        {
            host.Inhabitants.Add(new Inhabitant($"inh-00000{i}", i == 1 ? "female" : "male", 1, new Position(0, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
                model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
                model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), model.WillToLive.Start));
        }

        return (host, port);
    }

    private static DecisionRequest Ask(SimulationHost host, RecordingPort port, Inhabitant asker)
    {
        // The player's click asks the decider at once (as in WeatherSightTests); the request is what it perceives now.
        var before = port.Requests.Count;
        Assert.True(host.Decisions.Submit(new PlayerCommand(DecisionsSystem.InhabitantClicked, asker.Id)).Accepted);
        for (var tick = 0; tick < 5 && !port.Requests.Skip(before).Any(r => r.Inhabitant.Id == asker.Id); tick++)
        {
            host.World.Step();
        }

        return port.Requests.Skip(before).First(r => r.Inhabitant.Id == asker.Id);
    }

    private sealed class RecordingPort : IDecisionPort
    {
        public List<DecisionRequest> Requests { get; } = [];

        public void Send(string requestId, string requestJson) => Requests.Add(Contracts.Validation.ContractSerializer.Deserialize<DecisionRequest>(requestJson));

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
