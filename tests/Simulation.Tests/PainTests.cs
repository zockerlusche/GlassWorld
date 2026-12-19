using System.Text.Json.Nodes;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1392 PR4 (B9 R14, TH171): pain is a value of its own - strength, cause and place - from the data's events; it eases at the
/// data's rate, the first one is unknown and a later one makes an inhabitant careful with what hurt; what follows (moods, the
/// relation to another who caused it) is data. Harm through others never takes health below the data's floor (B2472).
/// </summary>
public sealed class PainTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<string> StoresContent = new(() => CopyContent(enableStores: true));
    private static readonly Lazy<string> NoPainContent = new(() => CopyContent(enableStores: false, withoutPain: true));
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-pain-" + Guid.NewGuid().ToString("N"));

    public PainTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void AnEventOfTheDataHurtsAtItsPlaceAndEasesAtTheDataRate()
    {
        var (host, a, _) = Two(ContentDirectory);
        var data = host.Content.Pain!;
        var bump = data.ByEvent.Single(h => h.Event == "bumped_by_animal");
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += e => events.AddRange(e.Kind is PainSystem.PainFelt or PainSystem.PainEased ? [e] : []);
        var anger = a.Moods["anger"];

        host.Inhabitants.Report(new WorldEvent("bumped_by_animal", host.World.Tick, a.Id, null, "cre-000001") { TargetType = "boar" });
        var pain = Assert.Single(host.Pain!.Of(a.Id));
        Assert.Equal((bump.Place, bump.Strength, "cre-000001"), (pain.Place, pain.Strength, pain.Cause));
        Assert.Equal(anger + bump.Moods!["anger"], a.Moods["anger"], 6);
        var felt = Assert.Single(host.Pain.Felt(a.Id));
        Assert.Equal((data.FeltCondition, bump.Place), (felt.Condition, felt.BodyPart));
        Assert.Contains(events, e => e.Kind == PainSystem.PainFelt && e.Detail == bump.Place && e.TargetId == "cre-000001");

        host.World.Run(host.World.Calendar.Settings.TicksPerHour);
        Assert.Equal(bump.Strength - data.DecayPerHour, Assert.Single(host.Pain.Of(a.Id)).Strength, 6);

        host.World.Run((long)Math.Ceiling(bump.Strength / data.DecayPerHour) * host.World.Calendar.Settings.TicksPerHour);
        Assert.Empty(host.Pain.Of(a.Id));
        Assert.Contains(events, e => e.Kind == PainSystem.PainEased && e.InhabitantId == a.Id && e.Detail == bump.Place);
        Assert.True(host.Inhabitants.TryGet(a.Id, out _), "pain is never deadly");
    }

    [Fact]
    public void TheFirstPainIsUnknownAndOnlyALaterOneMakesItCarefulWithWhatHurt()
    {
        var (host, a, _) = Two(ContentDirectory);
        var care = host.Content.Pain!.Careful;
        host.Inhabitants.Report(new WorldEvent("slipped", host.World.Tick, a.Id, "climb", "obj-000001"));
        Assert.Equal(1.0, host.Pain!.CarefulFactor(a.Id, "climb", host.World.Tick));
        Assert.Contains(a.Memory.Firsts, f => f.StartsWith(PainSystem.PainFelt + "|", StringComparison.Ordinal));

        host.World.Run(host.World.Calendar.Settings.TicksPerHour);
        host.Inhabitants.Report(new WorldEvent("slipped", host.World.Tick, a.Id, "climb", "obj-000001"));
        Assert.Equal(care.Factor, host.Pain.CarefulFactor(a.Id, "climb", host.World.Tick));
        Assert.Equal(1.0, host.Pain.CarefulFactor(a.Id, "eat", host.World.Tick));

        host.World.Run((care.Hours * host.World.Calendar.Settings.TicksPerHour) + 1);
        Assert.Equal(1.0, host.Pain.CarefulFactor(a.Id, "climb", host.World.Tick));
    }

    [Fact]
    public void PainThroughAnotherChangesTheRelationOnlyAsTheDataSay()
    {
        var (host, a, b) = Two(ContentDirectory);
        a.Relationships.Set(b.Id, new Relation(0.6, 0.6, 0.5));
        var push = new PainByEvent { Event = "test_push", Strength = 0.2, Place = "arm", ByOther = true, Relation = new PainRelation { Trust = -0.2, Affection = -0.1 } };
        host.Pain!.Hurt(host.World, a, push, b.Id, null);
        var r = a.Relationships.Get(b.Id, default);
        Assert.Equal((0.5, 0.4), (Math.Round(r.Affection, 6), Math.Round(r.Trust, 6)));

        // Without a relation change in the data nothing about the other changes.
        host.Pain.Hurt(host.World, a, new PainByEvent { Event = "test_push", Strength = 0.2, Place = "arm", ByOther = true }, b.Id, null);
        Assert.Equal(r, a.Relationships.Get(b.Id, default));
    }

    [Fact]
    public void HealthLostThroughOthersNeverSinksBelowTheFloorButAnOwnFallStillCounts()
    {
        var (host, a, _) = Two(StoresContent.Value);
        var floor = host.Content.Pain!.OthersHealthFloorPermille / 1000.0;
        for (var i = 0; i < 5; i++)
        {
            host.Inhabitants.Report(new WorldEvent("bumped_by_animal", host.World.Tick, a.Id, null, "cre-000001") { TargetType = "boar" });
        }

        Assert.Equal(floor, host.Stores!.Health(a.Id), 3);

        // A complaint only harm through others begins (the bruise) keeps the floor too.
        host.World.Run(6 * host.World.Calendar.Settings.TicksPerHour);
        Assert.True(host.Stores.Health(a.Id) >= floor - 1e-9, $"health {host.Stores.Health(a.Id)} below {floor}");

        // An own slip is no harm through others: it may go lower.
        for (var i = 0; i < 3; i++)
        {
            host.Inhabitants.Report(new WorldEvent("slipped", host.World.Tick, a.Id, "climb", "obj-000001"));
        }

        Assert.True(host.Stores.Health(a.Id) < floor);
    }

    [Fact]
    public void PainsAndCareAreSavedAndHashed()
    {
        var (host, a, _) = Two(ContentDirectory);
        host.Inhabitants.Report(new WorldEvent("slipped", host.World.Tick, a.Id, "climb", "obj-000001"));
        host.Inhabitants.Report(new WorldEvent("bumped_by_animal", host.World.Tick, a.Id, "climb", "cre-000001") { TargetType = "boar" });
        Assert.Equal(2, host.Pain!.Of(a.Id).Count);

        var path = Path.Combine(_directory, "pain.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
        Assert.Equal(host.Pain.Of(a.Id), loaded.Pain!.Of(a.Id));
        Assert.NotNull(host.Pain.WonderOf(a.Id));
        Assert.Equal(host.Pain.WonderOf(a.Id), loaded.Pain.WonderOf(a.Id));
        Assert.Equal(host.Pain.CarefulFactor(a.Id, "climb", host.World.Tick), loaded.Pain.CarefulFactor(a.Id, "climb", loaded.World.Tick));
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        Assert.Equal(host.Pain.ForView(a.Id), loaded.Snapshot().Inhabitants.Single(i => i.Id == a.Id).Pains);
    }

    [Fact]
    public void WithoutThePainDataNothingHurts()
    {
        var (host, a, _) = Two(NoPainContent.Value);
        Assert.Null(host.Pain);
        host.Inhabitants.Report(new WorldEvent("bumped_by_animal", host.World.Tick, a.Id, null, "cre-000001") { TargetType = "boar" });
        Assert.Empty(host.Snapshot().Inhabitants.Single(i => i.Id == a.Id).Pains);
    }

    // Two adults in an empty world with a decider that never answers.
    private static (SimulationHost Host, Inhabitant A, Inhabitant B) Two(string content)
    {
        var host = SimulationHost.CreateEmpty(content, 5, new SilentPort(), "de");
        var model = host.Content.InhabitantModel;
        for (var i = 1; i <= 2; i++)
        {
            host.Inhabitants.Add(new Inhabitant($"inh-00000{i}", i == 1 ? "female" : "male", 25, new Position(i * 3, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
                model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
                model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0));
        }

        var a = host.Inhabitants.All.First();
        var b = host.Inhabitants.All.Last();
        a.LifeStage = b.LifeStage = "adult";
        return (host, a, b);
    }

    // The shipped content, with the body stores on and a hard bump (to test the floor), or without the pain data.
    private static string CopyContent(bool enableStores, bool withoutPain = false)
    {
        var source = Path.Combine(TestData.Root, "content");
        var target = Path.Combine(Path.GetTempPath(), "glassworld-pain-content-" + Path.GetRandomFileName());
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        if (withoutPain)
        {
            File.Delete(Path.Combine(target, "life", "pain.json"));
        }

        if (enableStores)
        {
            var bodyPath = Path.Combine(target, "body", "settings.json");
            var body = JsonNode.Parse(File.ReadAllText(bodyPath))!.AsObject();
            body["stores"]!["enabled"] = true;
            body["stores"]!["health"]!["events"]!["bumped_by_animal"] = -300;
            File.WriteAllText(bodyPath, body.ToJsonString());
        }

        return target;
    }

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
