using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;
using GlassWorld.Simulation.View;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3161 (B9 R28, GWTL #53116/#53118): carve and paint leave a mark on the thing (the effect rule's marks) - a small state beside
/// the thing's type, one of a kind per thing, gone with the thing, saved and hashed; the event marked; a copy in the snapshot.
/// </summary>
public sealed class ThingMarksTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-marks-" + Guid.NewGuid().ToString("N"));

    public ThingMarksTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void TheShippedRulesMarkWhatIsCarvedOrPainted()
    {
        var rules = ContentSet.Load(ContentDirectory).Actions;
        Assert.Equal("carved", Assert.Single(rules.Rules("carve")).Marks);
        Assert.Equal("painted", Assert.Single(rules.Rules("paint")).Marks);
    }

    [Fact]
    public void CarvingMarksTheThingOnceOfAKindPaintingAddsItsOwnAndTheMarksGoWithTheThing()
    {
        var (host, who) = One();
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += e => events.AddRange(e.Kind == ThingMarksSystem.Marked ? [e] : []);
        var stone = host.Objects.Spawn("sandstone", new Position(who.Position.X + 1, who.Position.Z));
        var other = host.Objects.Spawn("sandstone", new Position(who.Position.X, who.Position.Z + 1));
        Assert.Empty(host.Snapshot().Marks);

        Do(host, who, "carve", stone);
        var e = Assert.Single(events);
        Assert.Equal((who.Id, stone.Id, "carved"), (e.InhabitantId, e.TargetId, e.Detail));
        Assert.Equal(new MarkSnapshot(stone.Id, "carved", who.Id), Assert.Single(host.Snapshot().Marks));

        Do(host, who, "carve", stone); // once of a kind
        Assert.Single(events);
        Do(host, who, "paint", stone);
        Assert.Equal(["carved", "painted"], host.ThingMarks!.Marks.Where(m => m.Thing == stone.Id).Select(m => m.Mark));
        Assert.DoesNotContain(host.ThingMarks.Marks, m => m.Thing == other.Id); // the other stone stays as it is

        Assert.True(host.Objects.Remove(stone.Id));
        host.World.Step();
        Assert.Empty(host.ThingMarks.Marks);
        Assert.Empty(host.Snapshot().Marks);
    }

    [Fact]
    public void TheMarksAreSavedAndHashed()
    {
        var (host, who) = One();
        var stone = host.Objects.Spawn("sandstone", new Position(who.Position.X + 1, who.Position.Z));
        var plain = host.World.StateHash();
        Do(host, who, "carve", stone);
        Assert.NotEqual(plain, host.World.StateHash());

        var path = Path.Combine(_directory, "marks.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
        Assert.Equal(host.ThingMarks!.Marks, loaded.ThingMarks!.Marks);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
    }

    private static void Do(SimulationHost host, Inhabitant who, string action, WorldObject target)
    {
        who.Activity = new Activity(action, target.Id, target.Position, null);
        for (var i = 0; i < 400 && who.Activity is { } doing && doing.Action == action; i++)
        {
            host.World.Step();
        }

        who.Activity = new Activity("idle", null, who.Position, 100_000_000);
    }

    // One adult who knows sandstone is scratchable, in an empty world.
    private static (SimulationHost Host, Inhabitant Who) One()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 5, new MockDecisionPort(), "de");
        var model = host.Content.InhabitantModel;
        var who = new Inhabitant("inh-000001", "female", 25, new Position(3, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0)
        {
            LifeStage = "adult",
        };
        host.Inhabitants.Add(who);
        who.Beliefs.Set("sandstone", "scratchable", true, 0.9);
        return (host, who);
    }
}
