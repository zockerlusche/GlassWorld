using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A2396 (B2540, follow-up of A2049): an orderly inhabitant carries what it holds to its own place and lays it down there;
/// an untidy one rather leaves it - how readily follows orderliness (factor 0.7-1.3), never what.
/// </summary>
public sealed class PutAwayTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));

    [Fact]
    public void AnOrderlyInhabitantPutsAwayAtItsOwnPlaceMeasurablyMoreOftenThanAnUntidyOne()
    {
        var (world, objects, inhabitants) = Bare();
        var tidy = inhabitants.Get("inh-000001");
        var untidy = inhabitants.Get("inh-000002");
        tidy.Traits["orderliness"] = 0.9;
        untidy.Traits["orderliness"] = 0.1;
        var portable = Content.Value.Objects.TypeIds.First(t => Content.Value.Objects.HasProperty(t, "portable"));
        foreach (var who in new[] { tidy, untidy })
        {
            foreach (var need in who.Needs.Keys.ToList())
            {
                who.Needs[need] = 1.0;
            }

            who.Held = objects.Spawn(portable, who.Position).Id;
            objects.SetHeld(who.Held, who.Id);
            who.OwnPlace = new Position(who.Position.X + 15, who.Position.Z);
        }

        // The routine's choice: the orderly one's put-away beats doing nothing, the untidy one's does not.
        var drop = Content.Value.Brain.Weights.Considerations.Single(c => c.ToOwnPlace == true);
        var idle = Content.Value.Brain.Weights.Considerations.First(c => c.Action == "idle").Weight;
        var tidyScore = Content.Value.Brain.Score(tidy, []).Where(o => o.Action == drop.Action && o.TargetId == tidy.Held).Select(o => o.Score).DefaultIfEmpty(0).Max();
        var untidyScore = Content.Value.Brain.Score(untidy, []).Where(o => o.Action == drop.Action && o.TargetId == untidy.Held).Select(o => o.Score).DefaultIfEmpty(0).Max();
        Assert.True(tidyScore > idle && untidyScore < idle, $"tidy {tidyScore:0.000}, untidy {untidyScore:0.000}, idle {idle:0.000}");

        // Running without any AI: the orderly one walks to its own place and lays the thing down there.
        var held = tidy.Held!;
        world.Run(world.Calendar.Settings.TicksPerHour / 2);
        Assert.Null(tidy.Held);
        Assert.True(objects.TryGet(held, out var laid));
        Assert.True(Distance(laid.Position, tidy.OwnPlace!.Value) <= drop.OwnPlaceRadiusM!.Value + 0.5, $"laid {Distance(laid.Position, tidy.OwnPlace.Value):0.00} m from its place");
        Assert.NotNull(untidy.Held);
    }

    [Fact]
    public void TheFirstPutAwayMakesItsSpotTheOwnPlaceAndTheOwnPlaceSurvivesSavingAndLoading()
    {
        var content = Content.Value;
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var host = SimulationHost.Assemble(content, settings, new World(5, content.Calendar), new SilentPort(), "de");
        host.Inhabitants.SpawnStartInhabitants(host.World, [new(0, 0), new(30, 0), new(60, 60), new(-60, -60)]);
        var who = host.Inhabitants.All.First();
        who.Traits["orderliness"] = 1.0;
        foreach (var need in who.Needs.Keys.ToList())
        {
            who.Needs[need] = 1.0;
        }

        var portable = content.Objects.TypeIds.First(t => content.Objects.HasProperty(t, "portable"));
        who.Held = host.Objects.Spawn(portable, who.Position).Id;
        host.Objects.SetHeld(who.Held, who.Id);
        var start = who.Position;
        host.World.Run(3);
        Assert.Equal(start, who.OwnPlace);

        var path = Path.Combine(Path.GetTempPath(), "gw-putaway-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var loaded = StateCodec.Restore(new SimulationHostFactory(content, settings, new SilentPort(), "de"), SaveGameStore.Load(path));
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
            Assert.Equal(start, loaded.Inhabitants.Get(who.Id).OwnPlace);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static double Distance(Position a, Position b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));

    /// <summary>Four inhabitants, no AI: only the routine decides.</summary>
    private static (World World, WorldObjects Objects, InhabitantsSystem Inhabitants) Bare()
    {
        var content = Content.Value;
        var world = new World(3, content.Calendar);
        var objects = new WorldObjects(content.Objects);
        var inhabitants = new InhabitantsSystem(content.InhabitantModel, content.Actions, content.Brain, content.Gaits, objects, world.Calendar.Settings.TicksPerHour)
        {
            Knowledge = content.Knowledge,
        };
        world.Add(objects).Add(inhabitants);
        inhabitants.SpawnStartInhabitants(world, [new(0, 0), new(1, 0), new(60, 60), new(-60, -60)]);
        return (world, objects, inhabitants);
    }

    /// <summary>A decider that never answers: nothing is in flight when the world is saved.</summary>
    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
