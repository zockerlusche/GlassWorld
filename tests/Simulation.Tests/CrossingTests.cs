using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Map;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1393 PR2b (B9 R23, ADR-0010, GWTL #52317/#52318): crossing the water on a thing that floats and carries - no blueprint, the core
/// checks craft, life stage, weather, strength and shore; out along the coast's normal to the island in the cone, or into nothing;
/// no land and a turning sky end calmly back at the shore set out from, and a fruitless direction is remembered for a while.
/// </summary>
public sealed class CrossingTests : IDisposable
{
    private const string Craft = "test_raft";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-crossing-" + Guid.NewGuid().ToString("N"));

    public CrossingTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void OneCrossesToTheNeighbourIslandAndBackToTheStartIsland()
    {
        var host = World(7);
        var crossing = host.Crossing!;
        var events = Record(host);
        var (who, raft) = AtShore(host, Shores(host, -1).First(s => crossing.Heading(s) >= 0));
        var island = crossing.Heading(raft.Position)!.Value;

        Run(host, until: () => events.Exists(e => e.Kind == CrossingSystem.Landed));
        Assert.Contains(events, e => e.Kind == CrossingSystem.SetOut && e.InhabitantId == who.Id && e.TargetId == raft.Id);
        Assert.Contains(events, e => e.Kind == SimulationHost.LandRevealed);
        var landed = Assert.Single(events, e => e.Kind == CrossingSystem.Landed);
        Assert.Equal(island.ToString(System.Globalization.CultureInfo.InvariantCulture), landed.Detail);
        Assert.True(host.Map!.Reached(island));
        Assert.Equal(island, host.Map.GridAt(who.Position)!.Value.Region);
        Assert.Equal(who.Position, host.Objects.All.Single(o => o.Id == raft.Id).Position);
        Assert.False(crossing.Aboard(who.Id));
        Assert.Null(who.Activity);
        Assert.DoesNotContain(events, e => e.Kind is CrossingSystem.NoLandFound or CrossingSystem.TurnedBack);

        // From the region's shore towards the start island, the same way back.
        events.Clear();
        var home = Shores(host, island).First(s => crossing.Heading(s) == -1);
        Start(host, who, raft, home);
        Run(host, until: () => events.Exists(e => e.Kind == CrossingSystem.Landed));
        Assert.Equal(CrossingSystem.StartIsland, Assert.Single(events, e => e.Kind == CrossingSystem.Landed).Detail);
        Assert.Equal(-1, host.Map.GridAt(who.Position)!.Value.Region);
    }

    [Fact]
    public void NoNewLandForSoFewIsNoLandFoundTheWayHomeAndAMemory()
    {
        // Four people do not reach so much new land (review GWTL #52275): honest and calm, back where it set out (GWTL #52318 b).
        var host = World(7, inhabitants: 4);
        var crossing = host.Crossing!;
        var events = Record(host);
        var shore = Shores(host, -1).First(s => crossing.Heading(s) >= 0);
        var (who, raft) = AtShore(host, shore);
        var home = who.Position;

        Run(host, until: () => events.Exists(e => e.Kind == CrossingSystem.CameBack));
        Assert.Single(events, e => e.Kind == CrossingSystem.NoLandFound && e.InhabitantId == who.Id);
        Assert.DoesNotContain(events, e => e.Kind is CrossingSystem.Landed or SimulationHost.LandRevealed);
        Assert.Empty(host.Map!.Regions);
        Assert.Equal(home, who.Position);
        Assert.Equal(home, host.Objects.All.Single(o => o.Id == raft.Id).Position);

        // It remembers that direction - the routine weighs a voyage from there behind (repetition.fruitless.weight).
        var key = crossing.FruitlessKey(who, host.Content.Crossing!.Action, raft.Id);
        Assert.NotNull(key);
        Assert.Contains(who.Fruitless, f => f.Action == host.Content.Crossing.Action && f.TargetId == key && f.Until > host.World.Tick);
    }

    [Fact]
    public void AVoyageIntoNothingComesBackAndAStormOnTheWayTurnsOneBack()
    {
        var host = World(7);
        var crossing = host.Crossing!;
        var events = Record(host);
        var (who, raft) = AtShore(host, Shores(host, -1).First(s => crossing.Heading(s) is null));
        var home = who.Position;
        Run(host, until: () => events.Exists(e => e.Kind == CrossingSystem.CameBack));
        Assert.Single(events, e => e.Kind == CrossingSystem.NoLandFound);
        Assert.Equal(home, who.Position);

        // A storm on the way out: back calmly (R15), never harmed.
        events.Clear();
        Start(host, who, raft, home);
        Run(host, until: () => crossing.Voyages.Any(v => v.Leg == VoyageLeg.Empty && host.World.Tick > v.FromTick + 1));
        host.WeatherSystem!.Force("storm", host.World.Tick);
        Run(host, until: () => events.Exists(e => e.Kind == CrossingSystem.CameBack), keepCalm: false);
        Assert.Equal(CrossingSystem.WeatherRefused, Assert.Single(events, e => e.Kind == CrossingSystem.TurnedBack).Detail);
        Assert.Equal(home, who.Position);
        Assert.DoesNotContain(events, e => e.Kind == CrossingSystem.NoLandFound);
    }

    [Fact]
    public void TheCoreRefusesACrossingAwayFromTheShoreWithoutACraftInAStormTooWeakOrAsAChild()
    {
        var host = World(7);
        var crossing = host.Crossing!;
        var data = host.Content.Crossing!;
        var events = Record(host);
        var shore = Shores(host, -1).First(s => crossing.Heading(s) >= 0);
        var (who, raft) = AtShore(host, shore);
        who.Activity = null;
        Assert.Null(crossing.Refusal(who, data.Action, raft, shore));
        Assert.Null(crossing.Refusal(who, "eat", null, shore));

        var stone = host.Objects.All.First(o => !crossing.IsCraft(o.TypeId));
        Assert.Equal(CrossingSystem.NotACraft, crossing.Refusal(who, data.Action, stone, shore));
        Assert.Equal(CrossingSystem.NotACraft, crossing.Refusal(who, data.Action, null, shore));

        var inland = host.Map!.CentreOf(host.Map.Map.WidthCells / 2, host.Map.Map.DepthCells / 2);
        var dryInland = Cells(host.Map, -1).Select(c => host.Map.CentreOf(c.X, c.Z)).OrderBy(p => Math.Abs(p.X - inland.X) + Math.Abs(p.Z - inland.Z)).First();
        Assert.Equal(CrossingSystem.NotAtShore, crossing.Refusal(who, data.Action, raft, dryInland));

        host.WeatherSystem!.Force("storm", host.World.Tick);
        Assert.Equal(CrossingSystem.WeatherRefused, crossing.Refusal(who, data.Action, raft, shore));
        host.WeatherSystem.Force("clear", host.World.Tick);

        who.Needs[data.Needs.First()] = data.SetOutAbove / 2;
        Assert.Equal(CrossingSystem.NeedsRefused, crossing.Refusal(who, data.Action, raft, shore));
        Strong(who, data);

        who.LifeStage = "child";
        Assert.Equal(CrossingSystem.LifeStageRefused, crossing.Refusal(who, data.Action, raft, shore));
        who.LifeStage = null;

        // At the doing: one who set off for the raft but stands inland does not set out - the action is cancelled, nobody is aboard.
        raft = host.Objects.Spawn(Craft, dryInland);
        Start(host, who, raft, dryInland);
        host.World.Run(3);
        Assert.Contains(events, e => e.Kind == InhabitantsSystem.ActionCancelled && e.Detail == CrossingSystem.NotAtShore);
        Assert.Empty(crossing.Voyages);
    }

    [Fact]
    public void OneOnTheWaterIsSavedAndBothGoOnAlike()
    {
        var host = World(7);
        var crossing = host.Crossing!;
        var (who, _) = AtShore(host, Shores(host, -1).First(s => crossing.Heading(s) >= 0));
        Run(host, until: () => crossing.Voyages.Any(v => v.Leg == VoyageLeg.Out && host.World.Tick > v.FromTick + 1));
        Assert.True(crossing.HasState);

        var path = Path.Combine(_directory, "crossing.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = ContractSerializer.Deserialize<Contracts.DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        Assert.True(loaded.Crossing!.Aboard(who.Id));

        // Both go on alike - to the same shore (the same calm sky for both).
        var data = host.Content.Crossing!;
        for (var i = 0; i < host.World.Calendar.Settings.TicksPerHour; i++)
        {
            foreach (var h in new[] { host, loaded })
            {
                if (!data.Weather.Contains(h.WeatherSystem!.Current))
                {
                    h.WeatherSystem.Force(data.Weather.First(), h.World.Tick);
                }

                h.World.Step();
            }
        }

        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        Assert.False(crossing.Aboard(who.Id));
    }

    // Eight inhabitants: a population grown beyond its start island's land reaches new land (review GWTL #52275).
    private static SimulationHost World(ulong seed, int inhabitants = 8)
    {
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, seed, new MockDecisionPort(), "de", "start_island", inhabitants: inhabitants);
        host.Types.Register(Craft, [.. host.Content.Crossing!.CraftProperties, "crafted", "portable"]);
        host.World.Run(1);
        return host;
    }

    // An inhabitant and a raft at a shore place, strong, in calm weather, about to set out (the action's last tick).
    private static (Inhabitant Who, WorldObject Raft) AtShore(SimulationHost host, Position shore)
    {
        var who = host.Inhabitants.All.First();
        var raft = host.Objects.Spawn(Craft, shore);
        Start(host, who, raft, shore);
        return (who, raft);
    }

    private static void Start(SimulationHost host, Inhabitant who, WorldObject raft, Position at)
    {
        who.Position = at;
        who.Planned = null;
        host.Objects.Move(raft.Id, at);
        Strong(who, host.Content.Crossing!);
        host.WeatherSystem!.Force(host.Content.Crossing!.Weather.First(), host.World.Tick);
        who.Activity = new Activity(host.Content.Crossing.Action, raft.Id, at, 1);
    }

    private static void Strong(Inhabitant who, Contracts.CrossingSettings data)
    {
        foreach (var need in data.Needs)
        {
            who.Needs[need] = 1.0;
        }
    }

    // Steps until the condition holds (at most a game day); keeps the weather calm unless told otherwise.
    private static void Run(SimulationHost host, Func<bool> until, bool keepCalm = true)
    {
        var data = host.Content.Crossing!;
        for (var i = 0; i < host.World.Calendar.Settings.TicksPerHour * 24 && !until(); i++)
        {
            if (keepCalm && !data.Weather.Contains(host.WeatherSystem!.Current))
            {
                host.WeatherSystem.Force(data.Weather.First(), host.World.Tick);
            }

            host.World.Step();
        }

        Assert.True(until(), "the condition did not come within a game day");
    }

    // Dry, walkable places of a grid (-1 = the start island, a region index) with salt water within two cells, in cell order.
    private static IEnumerable<Position> Shores(SimulationHost host, int region)
    {
        var map = host.Map!;
        foreach (var (x, z) in Cells(map, region))
        {
            var (wx, wz) = Offset(map, region, x, z);
            var near = false;
            for (var dz = -2; dz <= 2 && !near; dz++)
            {
                for (var dx = -2; dx <= 2 && !near; dx++)
                {
                    near = map.GridCell(wx + dx, wz + dz) is not { Water: not WaterKind.Salt };
                }
            }

            if (near)
            {
                yield return map.CentreOf(wx, wz);
            }
        }
    }

    private static IEnumerable<(int X, int Z)> Cells(WorldMapSystem map, int region)
    {
        var grid = region < 0 ? map.Map : map.Regions.Single(r => r.Region.Index == region).Region.Island.Map;
        return Enumerable.Range(0, grid.WidthCells * grid.DepthCells)
            .Select(i => (X: i % grid.WidthCells, Z: i / grid.WidthCells))
            .Where(c => grid.Cell(c.X, c.Z).Water == WaterKind.None && grid.Cell(c.X, c.Z).WalkCost != MapCell.Blocked
                && (region < 0 || map.RegionArea(region, c.X, c.Z) != 0));
    }

    private static (int X, int Z) Offset(WorldMapSystem map, int region, int x, int z)
    {
        if (region < 0)
        {
            return (x, z);
        }

        var r = map.Regions.Single(r => r.Region.Index == region).Region;
        return (r.OffsetX + x, r.OffsetZ + z);
    }

    private static List<WorldEvent> Record(SimulationHost host)
    {
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        return events;
    }
}
