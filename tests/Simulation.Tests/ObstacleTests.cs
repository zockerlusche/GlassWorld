using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Map;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1790 (Marcel, 15a): inhabitants walked through trees and rocks. Trunks and rocks are obstacles of the path search
/// (obstacle_radius_cm from the catalogue): a route passes them outside their circle, and a walk to one ends in front of
/// it, the walker's body (half the spacing) away from its edge.
/// </summary>
public sealed class ObstacleTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void TreesAndRockNichesAreObstaclesFromTheData()
    {
        var map = Island().Map!;
        Assert.True(map.ObstacleRadiusCm.GetValueOrDefault("deciduous_tree") > 0);
        Assert.True(map.ObstacleRadiusCm.GetValueOrDefault("rock_niche") > 0);
        Assert.False(map.ObstacleRadiusCm.ContainsKey("apple"));
        Assert.True(map.BodyRadiusM > 0);
        Assert.NotNull(map.Obstacles());
    }

    [Fact]
    public void ARouteAcrossATreeGoesAroundItsTrunk()
    {
        var host = Island();
        var map = host.Map!;
        var (tree, from, to) = CrossingOf(host, map);
        var route = map.Find(from, to);

        Assert.Equal(PathStatus.Found, route.Status);
        Assert.Equal(to, route.Waypoints[^1]);
        var points = new List<Position> { from };
        points.AddRange(route.Waypoints);
        var obstacles = Obstacles(host, map).ToList();
        for (var i = 1; i < points.Count; i++)
        {
            foreach (var (centre, radius) in obstacles)
            {
                Assert.True(
                    SegmentDistance(points[i - 1], points[i], centre) >= radius - 1e-9,
                    $"leg {i} from {points[i - 1]} to {points[i]} cuts the obstacle at {centre} (tree {tree.Id})");
            }
        }
    }

    [Fact]
    public void AWalkToATrunkOrARockEndsInFrontOfIt()
    {
        var host = Island();
        var map = host.Map!;
        foreach (var type in new[] { "deciduous_tree", "rock_niche" })
        {
            var thing = host.Objects.All.First(o => o.TypeId == type && Approach(map, o) is not null);
            var from = Approach(map, thing)!.Value;
            var route = map.Find(from, thing.Position);

            Assert.Equal(PathStatus.Found, route.Status);
            var end = route.Waypoints[^1];
            var clear = (map.ObstacleRadiusCm[type] / 100.0) + map.BodyRadiusM;
            Assert.Equal(clear, Distance(end, thing.Position), 6);

            // The end lies on the walker's side, not behind the thing.
            Assert.True(Distance(end, from) < Distance(thing.Position, from), type);
        }
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(0.0)]
    public void APickUpAtARockNicheStartsBesideItAndAtItsVeryCentre(double offset)
    {
        // Review GW1 #515: a rock niche clears 1.3 m (radius + body), pick_up reaches 1.0 m, and nothing at the start of an
        // action measures the distance again - the walk's arrival decides. A thing lying by the rock is walked to and
        // reached; a thing at the rock's very centre is reached from in front of it, at the rock's surface.
        // A silent decider: no answer to an open question takes the place of the pick-up set here.
        var host = Island(new SilentPort());
        var map = host.Map!;
        var niche = host.Objects.All.First(o => o.TypeId == "rock_niche" && Approach(map, o) is not null);
        var radius = map.ObstacleRadiusCm["rock_niche"] / 100.0;
        var reach = host.Content.Actions.Timing("pick_up").ReachM;
        var inhabitant = host.Inhabitants.All.First();
        var stone = host.Objects.Spawn("fieldstone", new Position(niche.Position.X - offset, niche.Position.Z));
        inhabitant.Position = Approach(map, niche)!.Value;
        foreach (var need in inhabitant.Needs.Keys.ToList())
        {
            inhabitant.Needs[need] = 1.0;
        }

        inhabitant.Activity = new Activity("pick_up", stone.Id, stone.Position, null);
        double? startedAt = null;
        var seen = new List<string>();
        host.Inhabitants.Reported += e =>
        {
            if (e.InhabitantId == inhabitant.Id && seen.Count < 12)
            {
                seen.Add($"{e.Kind} {e.Action} {e.TargetId} {e.Detail}");
            }

            if (e.Kind == InhabitantsSystem.ActionStarted && e.TargetId == stone.Id)
            {
                startedAt ??= Distance(inhabitant.Position, stone.Position);
            }
        };
        for (var i = 0; i < 2000 && startedAt is null; i++)
        {
            host.World.Run(1);
        }

        Assert.True(startedAt is not null, "never started: " + string.Join("; ", seen));
        var surface = offset < 0.01 ? radius : 0;
        Assert.True(startedAt!.Value - surface <= reach + 1e-6, $"offset {offset}: the pick-up started {startedAt:0.00} m from the stone");
        Assert.True(Distance(inhabitant.Position, niche.Position) >= radius, "and the walker stands outside the rock");
    }

    [Fact]
    public void OneWhoStandsInFrontOfARockNicheCanWalkAwayAgain()
    {
        // A2414 (D2861, since A1790/#515): a rock niche's cells cover the cells around it; one who walked up to it (inspect)
        // stood in a covered cell whose neighbours were covered too, found no way out and died of thirst by the spring.
        var host = Island(new SilentPort());
        var map = host.Map!;
        var obstacles = map.Obstacles()!;
        var niche = host.Objects.All.First(o => o.TypeId == "rock_niche" && Approach(map, o) is not null);
        var clear = (map.ObstacleRadiusCm["rock_niche"] / 100.0) + map.BodyRadiusM;
        var start = new Position(niche.Position.X - clear, niche.Position.Z);
        Assert.True(obstacles[CellIndex(map, start)], "in front of the rock stands in a covered cell");
        var away = Approach(map, niche)!.Value;
        var far = new Position(away.X - 2, away.Z);

        var route = map.Find(start, far);
        Assert.Equal(PathStatus.Found, route.Status);
        Assert.True(map.Connected(start, far), "and the way out is not refused before the search");

        // D2861: the very spot the inhabitants were caught on - a cell by a rock niche that belongs to no walkable area
        // (covered or rocky). From there, too, the way to the open ground is connected and found.
        var caught = host.Objects.All.Where(o => o.TypeId == "rock_niche").OrderBy(o => o.Id, StringComparer.Ordinal)
            .SelectMany(o => Around(map, o.Position)).FirstOrDefault(p => map.CellOf(p) is { } c && map.AreaOf(c.X, c.Z) == 0 && map.Map.Contains(c.X, c.Z));
        if (caught != default)
        {
            var open = host.Objects.All.First(o => o.TypeId == "rock_niche" && Approach(map, o) is not null);
            var target = Approach(map, open)!.Value;
            Assert.True(map.Connected(caught, target), $"caught at {caught.X:0.0},{caught.Z:0.0}");
        }
    }

    /// <summary>The cell centres within two cells around a position.</summary>
    private static IEnumerable<Position> Around(WorldMapSystem map, Position at)
    {
        if (map.CellOf(at) is not { } c)
        {
            yield break;
        }

        for (var dz = -2; dz <= 2; dz++)
        {
            for (var dx = -2; dx <= 2; dx++)
            {
                if (map.Map.Contains(c.X + dx, c.Z + dz))
                {
                    yield return map.CentreOf(c.X + dx, c.Z + dz);
                }
            }
        }
    }

    [Fact]
    public void AStepAsideOrToMakeRoomNeverEndsInsideARock()
    {
        // A1502 (B2611): two at a rock niche - making room put one 0.7 m from its centre, inside the rock (seed 7, 12 days:
        // 40 of 1152 hourly looks found someone in a rock). Short steps keep out of a thing's clearance; one already within
        // it may step out or aside, never deeper in.
        var host = Island(new SilentPort());
        var map = host.Map!;
        var niche = host.Objects.All.First(o => o.TypeId == "rock_niche" && Approach(map, o) is not null);
        var clear = (map.ObstacleRadiusCm["rock_niche"] / 100.0) + map.BodyRadiusM;
        var outside = new Position(niche.Position.X - clear - 0.6, niche.Position.Z);
        var edge = new Position(niche.Position.X - clear, niche.Position.Z);
        var inside = new Position(niche.Position.X - 0.7, niche.Position.Z);
        var deeper = new Position(niche.Position.X - 0.4, niche.Position.Z);

        Assert.True(map.KeepsOut(outside, edge), "up to the edge, where a walk to it ends");
        Assert.False(map.KeepsOut(outside, inside), "not into the rock");
        Assert.False(map.KeepsOut(edge, inside), "nor from its edge");
        Assert.False(map.KeepsOut(inside, deeper), "one inside goes no deeper");
        Assert.True(map.KeepsOut(inside, edge), "but may step out");
        Assert.True(map.KeepsOut(outside, new Position(outside.X - 1, outside.Z)), "and anywhere away from it");
    }

    [Fact]
    public void AWalkToATreeOpensOnlyThatTreeNotTheTrunkBesideIt()
    {
        // A1502 (B2611): a walk to a tree or a rock may pass that thing's own cells, and one standing on a rock niche's cells
        // may leave through them (A2414) - but before, every obstacle cell within some cells of the goal or the start was
        // open, and walks went through the trunk standing next to it (seed 7: a walk ended at a birch's very centre).
        var host = Island(new SilentPort());
        var map = host.Map!;
        var obstacles = map.Obstacles()!;
        var solids = host.Objects.All.Where(o => map.ObstacleRadiusCm.ContainsKey(o.TypeId)).ToList();
        var checkedWalks = 0;
        foreach (var tree in solids.Where(o => o.TypeId is "deciduous_tree" or "conifer_tree").OrderBy(o => o.Id, StringComparer.Ordinal))
        {
            // Another trunk within two cells: the walks that came through it.
            var neighbour = solids.FirstOrDefault(o => o.Id != tree.Id && Distance(o.Position, tree.Position) is > 0.9 and < 2.2);
            if (neighbour is null || map.CellOf(neighbour.Position) is not { } beside)
            {
                continue;
            }

            // From the far side of the neighbour, three cells beyond it on the line from the tree.
            var (dx, dz) = (neighbour.Position.X - tree.Position.X, neighbour.Position.Z - tree.Position.Z);
            var length = Math.Sqrt((dx * dx) + (dz * dz));
            var start = new Position(neighbour.Position.X + (dx / length * 3), neighbour.Position.Z + (dz / length * 3));
            if (map.CellOf(start) is not { } from || obstacles[CellIndex(map, from.X, from.Z)] || !map.Connected(start, tree.Position))
            {
                continue;
            }

            var route = map.Find(start, tree.Position);
            if (route.Status != PathStatus.Found)
            {
                continue;
            }

            checkedWalks++;
            var through = route.Waypoints.Where(p => Distance(p, neighbour.Position) < map.ObstacleRadiusCm[neighbour.TypeId] / 100.0).ToList();
            Assert.True(through.Count == 0, $"the walk to {tree.Id} passes the trunk of {neighbour.Id} at {beside}");
            Assert.DoesNotContain(route.Waypoints.SkipLast(1), p => map.CellOf(p) is { } c && c == beside);
        }

        Assert.True(checkedWalks >= 3, $"only {checkedWalks} walks past a neighbouring trunk on the island");
    }

    [Fact]
    public void ObstaclesComeAndGoWithTheirThings()
    {
        var host = Island();
        var map = host.Map!;
        var (tree, from, to) = CrossingOf(host, map);
        var around = map.Find(from, to);
        Assert.True(map.Obstacles()![CellIndex(map, tree.Position)]);

        host.Objects.Remove(tree.Id);
        Assert.False(map.Obstacles()![CellIndex(map, tree.Position)]);
        var straight = map.Find(from, to);
        Assert.True(Length(from, straight.Waypoints) < Length(from, around.Waypoints), "without the tree the way is shorter");
    }

    [Fact]
    public void AChangeOfTypeChangesTheObstacle()
    {
        // Review GW1 #515: a tree that becomes a rock keeps the number of obstacles - the type change alone rebuilds them.
        var host = Island();
        var map = host.Map!;
        var (tree, _, _) = CrossingOf(host, map);
        var before = map.Obstacles()!.Count(c => c);
        Assert.True(host.Objects.ChangeType(tree.Id, "rock_niche"));
        Assert.True(map.Obstacles()!.Count(c => c) > before, "a rock covers more cells than a trunk");
    }

    [Fact]
    public void AHeldTreeBlocksNothingAndAMovedOneBlocksWhereItStands()
    {
        // A move fires no event (a young tree picked up goes with its holder): the cells follow it anyway, or a loaded
        // world, which builds them fresh, would walk other ways than the one that ran on (ExplorationTests save/load).
        var host = Island();
        var map = host.Map!;
        var (tree, _, _) = CrossingOf(host, map);
        var cell = CellIndex(map, tree.Position);
        Assert.True(map.Obstacles()![cell]);

        // A move fires no event: the cells follow by the next tick (A1813: checked once per tick).
        host.Objects.SetHeld(tree.Id, host.Inhabitants.All.First().Id);
        host.World.Step();
        Assert.False(map.Obstacles()![cell]);

        host.Objects.SetHeld(tree.Id, null);
        Assert.True(host.Objects.Move(tree.Id, new Position(tree.Position.X + 2, tree.Position.Z)));
        host.World.Step();
        Assert.False(map.Obstacles()![cell]);
        Assert.True(map.Obstacles()![cell + 2]);
    }

    [Fact]
    public void APocketClosedInByTrunksIsAnAreaOfItsOwnAndTheTrunksStayReachable()
    {
        // A1813 (review GW1 #515): the walkable areas know the obstacles - nobody starts a search into a closed pocket.
        var host = Island();
        var map = host.Map!;
        var obstacles = map.Obstacles()!;
        var free = Enumerable.Range(0, map.Map.WidthCells * map.Map.DepthCells)
            .Select(i => (X: i % map.Map.WidthCells, Z: i / map.Map.WidthCells))
            .First(c => Enumerable.Range(-3, 7).All(dz => Enumerable.Range(-3, 7).All(dx =>
                map.Map.Contains(c.X + dx, c.Z + dz) && map.Map.Cell(c.X + dx, c.Z + dz) is { Water: WaterKind.None } cell
                && cell.WalkCost != MapCell.Blocked && !obstacles[CellIndex(map, c.X + dx, c.Z + dz)])));
        var inside = map.CentreOf(free.X, free.Z);
        var outside = map.CentreOf(free.X + 3, free.Z);
        Assert.True(map.Connected(inside, outside));

        var ring = new List<WorldObject>();
        foreach (var (dx, dz) in new[] { (1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1) })
        {
            ring.Add(host.Objects.Spawn("young_tree", map.CentreOf(free.X + dx, free.Z + dz)));
        }

        Assert.False(map.Connected(outside, inside), "the pocket is closed: nobody sets out for it");
        Assert.NotEqual(PathStatus.Found, map.Find(outside, inside).Status); // it looks over the whole island, up to the budget
        Assert.NotEqual(map.AreaOf(free.X, free.Z), map.AreaOf(free.X + 3, free.Z));
        Assert.All(ring, tree => Assert.True(map.Connected(outside, tree.Position) && map.Connected(inside, tree.Position), "a trunk borders both"));

        host.Objects.Remove(ring[0].Id);
        Assert.True(map.Connected(inside, outside) && map.Connected(outside, inside), "open again");
    }

    [Theory]
    [InlineData(197UL)] // three rock niches close together: one stood there for eight days, hunger and thirst at 0 (L13221)
    [InlineData(23UL)]
    public void FromEveryCellOfTheGroundOneGetsBackToTheOpenAndIntoNoPocket(ulong seed)
    {
        // A3362 (GWTL #58886): a cell covered by a niche took its area from a pocket of one cell beside it, so the whole island
        // counted as out of reach and no way was searched, though one was there.
        var host = Island(new SilentPort(), seed);
        var map = host.Map!;
        var obstacles = map.Obstacles()!;
        var ground = PathFinder.WalkableAreas(map.Map);
        var cells = Enumerable.Range(0, ground.Length).Where(i => ground[i] != 0).Select(i => (X: i % map.Map.WidthCells, Z: i / map.Map.WidthCells, Ground: ground[i], Closed: obstacles[i])).ToList();
        var openArea = cells.Where(c => !c.Closed).GroupBy(c => map.AreaOf(c.X, c.Z)).OrderByDescending(g => g.Count()).First();
        var home = openArea.First();
        var open = map.CentreOf(home.X, home.Z);
        var pockets = cells.Where(c => c.Ground == home.Ground && map.AreaOf(c.X, c.Z) != openArea.Key).ToList();

        if (seed == 197)
        {
            Assert.Contains(pockets, c => c.Closed); // else this world no longer holds the case it is here for
        }

        foreach (var c in pockets)
        {
            var at = map.CentreOf(c.X, c.Z);
            Assert.True(map.Connected(at, open), $"from {at.X},{at.Z}");
            var way = map.Find(at, open);
            Assert.True(way.Status == PathStatus.Found, $"no way from {at.X},{at.Z}");
            // Over obstacles only, never over what the terrain closes (GWTL #58901).
            Assert.All(way.Waypoints, p => Assert.Equal(home.Ground, ground[CellIndex(map, p)]));
            Assert.True(c.Closed || !map.Connected(open, at), $"into the pocket at {at.X},{at.Z}");
        }

        // Cut off by the terrain itself (deep water, a cliff, too steep) it stays cut off.
        Assert.All(cells.Where(c => c.Ground != home.Ground && !c.Closed), c =>
        {
            Assert.False(map.Connected(map.CentreOf(c.X, c.Z), open));
            Assert.Equal(PathStatus.Unreachable, map.Find(map.CentreOf(c.X, c.Z), open).Status);
        });
    }

    [Fact]
    public void TheWayOutOfAPocketIsForInhabitantsAnimalsDoNotAskForIt()
    {
        // GWTL #58901: an animal must not leave an enclosure (TH138) by the way out of A3362. Animals step by the terrain alone
        // and never see the route finder; whoever gives it to them has to decide about enclosures first.
        const System.Reflection.BindingFlags All = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        foreach (var type in new[] { typeof(GlassWorld.Simulation.Nature.CreatureSystem), typeof(GlassWorld.Simulation.Nature.AnimalStockSystem) })
        {
            Assert.DoesNotContain(type.GetFields(All), f => typeof(IRouteFinder).IsAssignableFrom(f.FieldType));
            Assert.DoesNotContain(type.GetConstructors(All).SelectMany(c => c.GetParameters()), p => typeof(IRouteFinder).IsAssignableFrom(p.ParameterType));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OneClosedInByTreesWalksOutAlsoAfterLoading(bool load)
    {
        var host = Island(new SilentPort());
        var map = host.Map!;
        var obstacles = map.Obstacles()!;
        var free = Enumerable.Range(0, map.Map.WidthCells * map.Map.DepthCells)
            .Select(i => (X: i % map.Map.WidthCells, Z: i / map.Map.WidthCells))
            .First(c => Enumerable.Range(-3, 7).All(dz => Enumerable.Range(-3, 7).All(dx =>
                map.Map.Contains(c.X + dx, c.Z + dz) && map.Map.Cell(c.X + dx, c.Z + dz) is { Water: WaterKind.None } cell
                && cell.WalkCost != MapCell.Blocked && !obstacles[CellIndex(map, c.X + dx, c.Z + dz)])));
        var inside = map.CentreOf(free.X, free.Z);
        for (var dz = -1; dz <= 1; dz++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                if (dx != 0 || dz != 0)
                {
                    host.Objects.Spawn("birch_tree", map.CentreOf(free.X + dx, free.Z + dz));
                }
            }
        }

        var who = host.Inhabitants.All.First();
        who.Position = inside;
        foreach (var need in who.Needs.Keys.ToList())
        {
            who.Needs[need] = 1.0;
        }

        who.Activity = null;
        who.Needs["thirst"] = 0.1;
        host.World.Run(1);
        if (load)
        {
            var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
            host = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new SilentPort(), "de"), StateCodec.Capture(host));
            who = host.Inhabitants.All.First(i => i.Id == who.Id);
        }

        var furthest = 0.0;
        for (var i = 0; i < 1440 && furthest < 3; i++)
        {
            host.World.Run(1);
            furthest = Math.Max(furthest, Distance(who.Position, inside));
        }

        Assert.True(furthest >= 3, $"still {furthest:0.0} m from the place it was closed in after a day");
    }

    private static SimulationHost Island(IDecisionPort? port = null, ulong seed = 23)
    {
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, seed, port ?? new MockDecisionPort(), "de", "start_island");
        host.World.Run(1);
        return host;
    }

    /// <summary>A tree with plain walkable ground 3 cells west and east of it and no other obstacle on that row.</summary>
    private static (WorldObject Tree, Position From, Position To) CrossingOf(SimulationHost host, WorldMapSystem map)
    {
        var obstacles = map.Obstacles()!;
        foreach (var tree in host.Objects.All.Where(o => o.TypeId == "deciduous_tree").OrderBy(o => o.Id, StringComparer.Ordinal))
        {
            if (map.CellOf(tree.Position) is not { } at)
            {
                continue;
            }

            var free = true;
            for (var dz = -1; dz <= 1 && free; dz++)
            {
                for (var dx = -3; dx <= 3 && free; dx++)
                {
                    var (x, z) = (at.X + dx, at.Z + dz);
                    // Plain walkable ground, and no obstacle but the tree's own cell.
                    free = map.Map.Contains(x, z) && map.Map.Cell(x, z) is { Water: WaterKind.None } cell && cell.WalkCost != MapCell.Blocked
                        && ((dx == 0 && dz == 0) || !obstacles[CellIndex(map, x, z)]);
                }
            }

            if (free && obstacles[CellIndex(map, at.X, at.Z)])
            {
                return (tree, map.CentreOf(at.X - 3, at.Z), map.CentreOf(at.X + 3, at.Z));
            }
        }

        throw new InvalidOperationException("no free-standing tree on the island");
    }

    /// <summary>
    /// The centre of the first cell west of a thing that no obstacle covers, with plain walkable ground all the way and
    /// at least the walker's clearance away from the thing; null if there is none within four cells.
    /// </summary>
    private static Position? Approach(WorldMapSystem map, WorldObject thing)
    {
        if (map.CellOf(thing.Position) is not { } at)
        {
            return null;
        }

        var obstacles = map.Obstacles()!;
        var clear = (map.ObstacleRadiusCm[thing.TypeId] / 100.0) + map.BodyRadiusM;
        for (var dx = 1; dx <= 4; dx++)
        {
            var (x, z) = (at.X - dx, at.Z);
            if (!map.Map.Contains(x, z) || map.Map.Cell(x, z) is not { Water: WaterKind.None } cell || cell.WalkCost == MapCell.Blocked)
            {
                return null;
            }

            if (!obstacles[CellIndex(map, x, z)] && Distance(map.CentreOf(x, z), thing.Position) > clear)
            {
                return map.CentreOf(x, z);
            }
        }

        return null;
    }

    private static IEnumerable<(Position Centre, double RadiusM)> Obstacles(SimulationHost host, WorldMapSystem map) =>
        host.Objects.All.Where(o => map.ObstacleRadiusCm.ContainsKey(o.TypeId)).Select(o => (o.Position, map.ObstacleRadiusCm[o.TypeId] / 100.0));

    private static int CellIndex(WorldMapSystem map, Position at) => map.CellOf(at) is { } c ? CellIndex(map, c.X, c.Z) : -1;

    private static int CellIndex(WorldMapSystem map, int x, int z) => (z * map.Map.WidthCells) + x;

    private static double Distance(Position a, Position b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));

    private static double Length(Position from, IReadOnlyList<Position> waypoints)
    {
        var total = 0.0;
        var at = from;
        foreach (var p in waypoints)
        {
            total += Distance(at, p);
            at = p;
        }

        return total;
    }

    private static double SegmentDistance(Position a, Position b, Position p)
    {
        var (dx, dz) = (b.X - a.X, b.Z - a.Z);
        var length = (dx * dx) + (dz * dz);
        var t = length == 0 ? 0 : Math.Clamp((((p.X - a.X) * dx) + ((p.Z - a.Z) * dz)) / length, 0, 1);
        return Distance(new Position(a.X + (t * dx), a.Z + (t * dz)), p);
    }

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
