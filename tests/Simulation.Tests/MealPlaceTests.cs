using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3312 (D4911, GWTL #57685/#57703): who ate something remembers the spot, and in need the way there goes before trying something
/// unknown. Found by GW2 (D4906): starving people who knew nuts tried stones - what is eaten is gone, so no place stayed.
/// </summary>
public sealed class MealPlaceTests
{
    private const string Nut = "hazelnut";
    private const string Stone = "fieldstone";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Shipped = new(() => ContentSet.Load(ContentDirectory));

    private static long RestTicks(SimulationHost host) =>
        (long)Shipped.Value.Knowledge!.Looking!.UsedUpRemembered!.RestHours * host.World.Calendar.Settings.TicksPerHour;

    [Fact]
    public void WhereItAteItRemembersTheSpotAndNotWhatItCarriedAlongOrTakesForPoison()
    {
        var (host, a) = World();
        var nut = host.Objects.Spawn(Nut, new Position(0.5, 0));
        Do(host, a, "eat", nut.Id);
        Assert.False(host.Objects.TryGet(nut.Id, out _));
        Assert.True(a.Places.TryGetValue(nut.Id, out var spot)); // still remembered, though it stands right there
        Assert.True(spot.UsedUp);
        Assert.Equal((Nut, new Position(0.5, 0)), (spot.TypeId, spot.Position));

        var carried = host.Objects.Spawn(Nut, new Position(0.4, 0.2));
        Do(host, a, "pick_up", carried.Id);
        a.Places.Clear();
        a.Position = new Position(40, 0);
        host.World.Step();
        Do(host, a, "eat", carried.Id);
        Assert.False(host.Objects.TryGet(carried.Id, out _));
        Assert.Empty(a.Places);

        var berry = host.Objects.Spawn("red_berry", new Position(40.5, 0));
        Do(host, a, "eat", berry.Id);
        Assert.False(host.Objects.TryGet(berry.Id, out _));
        Assert.DoesNotContain(berry.Id, a.Places.Keys);
    }

    [Fact]
    public void ManyMealsAtOneBushAreOnePlace()
    {
        var (host, a) = World();
        var first = host.Objects.Spawn(Nut, new Position(0.5, 0));
        var second = host.Objects.Spawn(Nut, new Position(5, 0));
        var far = host.Objects.Spawn(Nut, new Position(50, 0));
        Do(host, a, "eat", first.Id);
        Do(host, a, "eat", second.Id);
        Assert.Equal([second.Id], a.Places.Keys);
        Do(host, a, "eat", far.Id);
        Assert.Equal([second.Id, far.Id], a.Places.Keys);
    }

    [Fact]
    public void BackThereItForgetsTheSpotOnlyWhenNothingOfTheKindIsInSight()
    {
        foreach (var more in new[] { false, true })
        {
            var (host, a) = World();
            if (more)
            {
                host.Objects.Spawn(Nut, new Position(10, 0));
            }

            a.Places["obj-900000"] = new PlaceMemory(Nut, new Position(1, 0), host.World.Tick, UsedUp: true);
            a.Activity = null;
            host.World.Step();
            Assert.Contains("obj-900000", a.Places.Keys); // it was just there

            // It looks around whenever it chooses for itself; a step in which a decision's answer comes in is none, so give it a few.
            a.Places["obj-900000"] = new PlaceMemory(Nut, new Position(0, 0), host.World.Tick - RestTicks(host), UsedUp: true);
            var did = new List<string>();
            for (var i = 0; i < 20 && a.Places.ContainsKey("obj-900000"); i++)
            {
                a.Position = new Position(0, 0);
                a.Activity = null;
                host.World.Step();
                did.Add(a.Activity?.Action ?? "-");
            }

            Assert.True(more == a.Places.ContainsKey("obj-900000"), $"more in sight: {more}, did {string.Join(' ', did)}");
        }
    }

    [Fact]
    public void InNeedTheWayToWhereItAteGoesBeforeTryingAStoneOtherwiseItTriesAsBefore()
    {
        var spot = new Position(100, 0);
        Assert.Equal(("wander", spot), Chosen(0.05, spot, Shipped.Value));

        // Without a place it tries the unknown thing in front of it; moderately hungry it does so too (that is how it learns).
        Assert.Equal("eat", Chosen(0.05, null, Shipped.Value).Action);
        Assert.Equal("eat", Chosen(0.5, spot, Shipped.Value).Action);

        // Without the curve (the switch) the place alone changes nothing: what GWTL's finding was.
        Assert.Equal("eat", Chosen(0.05, spot, WithoutTheCurve()).Action);
    }

    [Fact]
    public void WithoutTheDataAMealLeavesNoPlace()
    {
        var (host, a) = World();
        host.Inhabitants.Knowledge!.Looking!.UsedUpRemembered = null;
        var nut = host.Objects.Spawn(Nut, new Position(0.5, 0));
        Do(host, a, "eat", nut.Id);
        Assert.Empty(a.Places);
    }

    [Fact]
    public void TheSpotSurvivesSavingAndLoadingAndTheWorldGoesOnTheSame()
    {
        var (host, a) = World();
        var nut = host.Objects.Spawn(Nut, new Position(0.5, 0));
        Do(host, a, "eat", nut.Id);
        var hash = host.World.StateHash();
        var spot = a.Places[nut.Id];
        a.Places[nut.Id] = spot with { UsedUp = false };
        Assert.NotEqual(hash, host.World.StateHash());
        a.Places[nut.Id] = spot;

        var path = Path.Combine(Path.GetTempPath(), "gw-meal-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
            var loaded = StateCodec.Restore(new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
            Assert.Equal(hash, loaded.World.StateHash());
            Assert.True(loaded.Inhabitants.Get(a.Id).Places[nut.Id].UsedUp);

            // The rest time comes from the data, not from the last meal: hungry again, both go on alike.
            foreach (var world in new[] { host, loaded })
            {
                var who = world.Inhabitants.Get(a.Id);
                who.Needs["hunger"] = 0.05;
                who.Activity = null;
                for (var i = 0; i < 200; i++)
                {
                    world.World.Step();
                }
            }

            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".sha256");
        }
    }

    [Fact]
    public void AFirstTrySaysWhatItKnewInsteadForTheTrace()
    {
        var (host, a) = World();
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        var stone = host.Objects.Spawn(Stone, new Position(0.5, 0));
        a.Beliefs.Set(Nut, "edible", true, 1.0);
        a.Places["obj-900000"] = new PlaceMemory(Nut, new Position(80, 0), host.World.Tick - RestTicks(host), UsedUp: true);
        Do(host, a, "eat", stone.Id);
        var tried = Assert.Single(events, e => e.Kind == InhabitantsSystem.ActionStarted && e.Detail == InhabitantsSystem.Try);
        Assert.InRange(tried.Known!.PlaceM!.Value, 78, 81);
        Assert.True(tried.Known.SightM > 0);
    }

    [Fact]
    public void ACurveWithoutARememberedSearchIsRefused()
    {
        var content = ContentSet.Load(ContentDirectory);
        var weights = content.Brain.Weights;
        var eat = weights.Considerations.Single(c => c.SearchRememberedCurve is not null);
        Assert.Equal("hunger", eat.Need); // the shipped data use it only for eating out of hunger
        eat.SearchRemembered = false;
        Assert.Throws<InvalidDataException>(() => new UtilityBrain(weights, content.Actions, new HashSet<string>(content.InhabitantModel.Needs.Select(n => n.Id)), content.Objects.PropertyVocabulary));
    }

    /// <summary>What an adult at (0,0) begins that knows nuts, sees an unknown stone close by and remembers a meal at <paramref name="spot"/>.</summary>
    /// <summary>The shipped content without search_remembered_curve - from files, the brain reads its curves when it is made.</summary>
    private static ContentSet WithoutTheCurve()
    {
        var copy = Path.Combine(Path.GetTempPath(), "gw-meal-place-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var file in Directory.EnumerateFiles(ContentDirectory, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(copy, Path.GetRelativePath(ContentDirectory, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }

            var path = Path.Combine(copy, "behaviour", "utility.json");
            var data = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
            var cut = data["considerations"]!.AsArray().Count(line => line!.AsObject().Remove("search_remembered_curve"));
            Assert.True(cut > 0);
            File.WriteAllText(path, data.ToJsonString());
            return ContentSet.Load(copy);
        }
        finally
        {
            Directory.Delete(copy, recursive: true);
        }
    }

    private static (string Action, Position? Aim) Chosen(double hunger, Position? spot, ContentSet content)
    {
        var world = new GlassWorld.Simulation.World(3, content.Calendar);
        var objects = new WorldObjects(content.Objects);
        var inhabitants = new InhabitantsSystem(content.InhabitantModel, content.Actions, content.Brain, content.Gaits, objects, world.Calendar.Settings.TicksPerHour) { Knowledge = content.Knowledge };
        world.Add(objects).Add(inhabitants);
        inhabitants.SpawnStartInhabitants(world, [new Position(0, 0)], 1);
        var who = inhabitants.Get("inh-000001");
        who.LifeStage ??= "adult";
        who.Beliefs.Set(Nut, "edible", true, 1.0);
        objects.Spawn(Stone, new Position(4, 0));
        if (spot is { } at)
        {
            who.Places["obj-900000"] = new PlaceMemory(Nut, at, -1000, UsedUp: true);
        }

        for (var t = 0; t < 5; t++)
        {
            foreach (var need in who.Needs.Keys.ToList())
            {
                who.Needs[need] = need == "hunger" ? hunger : 1.0;
            }

            world.Step();
            if (who.Activity is { } doing)
            {
                return (doing.Action, doing.Action == "wander" ? doing.Destination : null);
            }
        }

        throw new InvalidOperationException("nothing chosen");
    }

    /// <summary>Gives the inhabitant the action and steps until it has finished (or a bound is reached).</summary>
    private static void Do(SimulationHost host, Inhabitant who, string action, string targetId)
    {
        Assert.True(host.Objects.TryGet(targetId, out var target));
        who.Activity = new Activity(action, targetId, target.Position, null);
        for (var i = 0; i < 2000 && who.Activity is { } doing && doing.Action == action; i++)
        {
            host.World.Step();
        }

        who.Activity = new Activity("idle", null, who.Position, 100_000_000);
    }

    private static (SimulationHost Host, Inhabitant A) World()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 41, new MockDecisionPort(), "de");
        var model = Shipped.Value.InhabitantModel;
        var who = new Inhabitant("inh-000001", "female", 1, new Position(0, 0),
            model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal),
            model.WillToLive.Start)
        { LifeStage = "adult" };
        host.Inhabitants.Add(who);
        who.Activity = new Activity("idle", null, who.Position, 100_000_000);
        return (host, who);
    }
}
