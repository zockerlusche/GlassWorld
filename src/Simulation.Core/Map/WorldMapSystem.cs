using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Map;

/// <summary>
/// One placed instance of a regrowing spawn rule (minimal regrowth before B5): the object now standing
/// there (or the one used up), its cell and since when it is gone.
/// </summary>
/// <param name="ObjectId">Object currently at this place, or the last one that was used up.</param>
/// <param name="TypeId">Catalogue type that grows back.</param>
/// <param name="X">Cell x.</param>
/// <param name="Z">Cell z.</param>
/// <param name="GoneSinceTick">Tick at which the object was first missed; null while it exists.</param>
public sealed record Occurrence(string ObjectId, string TypeId, int X, int Z, long? GoneSinceTick);

/// <summary>A time a field cell was bare from overuse (A1380 N2): from Start to End, or still (End null).</summary>
/// <param name="Start">The tick it went bare.</param>
/// <param name="End">The tick it was green again, or null while bare.</param>
public sealed record BareSpan(long Start, long? End);

/// <summary>The overuse of one field cell (A1380 N2) as saved: its harvests within the window and its bare times.</summary>
/// <param name="X">Field cell, east.</param>
/// <param name="Z">Field cell, south.</param>
/// <param name="Harvests">Ticks of the harvests still within the window.</param>
/// <param name="Bare">Its bare times still needed (open, or overlapping a place still regrowing).</param>
public sealed record OveruseCell(int X, int Z, IReadOnlyList<long> Harvests, IReadOnlyList<BareSpan> Bare);

/// <summary>
/// The generated start island as a world system (B2 R1): the base grid never changes after generation,
/// so the system does nothing per tick and writes the island data into the state hash. It is rebuilt
/// from seed and preset when a save game is loaded (the generator is deterministic).
/// The tides (B2-5 R15) lie over it as a run-time layer: they change the walk costs of the shallow sea
/// with the tick, never the walkable areas (<see cref="Connected"/> reads the base grid).
/// </summary>
public sealed class WorldMapSystem : IWorldSystem, IRouteFinder
{
    private readonly List<Occurrence> _occurrences = [];
    private readonly HashSet<string> _growing = new(StringComparer.Ordinal);
    private readonly IReadOnlyDictionary<string, long> _regrowTicks;
    private readonly WorldObjects? _objects;

    /// <summary>Creates the system around a generated island (no regrowth).</summary>
    public WorldMapSystem(GeneratedIsland island, int cellSizeCm)
        : this(island, cellSizeCm, null, new Dictionary<string, long>(StringComparer.Ordinal))
    {
    }

    /// <summary>
    /// Creates the system around a generated island; objects of the types in
    /// <paramref name="regrowTicks"/> grow back at their place that many ticks after they were used up.
    /// </summary>
    public WorldMapSystem(GeneratedIsland island, int cellSizeCm, WorldObjects? objects, IReadOnlyDictionary<string, long> regrowTicks)
    {
        ArgumentNullException.ThrowIfNull(island);
        ArgumentNullException.ThrowIfNull(regrowTicks);
        ArgumentOutOfRangeException.ThrowIfLessThan(cellSizeCm, 1);
        Island = island;
        CellSizeCm = cellSizeCm;
        IslandHash = island.Hash();
        _objects = objects;
        _regrowTicks = regrowTicks;
        if (objects is not null)
        {
            objects.Spawned += ObstacleTouched;
            objects.Removed += ObstacleTouched;
            objects.Spawned += PlantTouched; // A3184: the plants' cells follow the objects
            objects.Removed += PlantTouched;
            objects.TypeChanged += (before, after) =>
            {
                PlantTouched(before);
                PlantTouched(after);
            };

            // Review GW1 #515: a change between two obstacle types with other radii keeps the count.
            objects.TypeChanged += (before, after) =>
            {
                ObstacleTouched(before);
                ObstacleTouched(after);
            };
        }
    }

    /// <summary>
    /// Whether a used-up place has grown back (type, biome of its cell, gone since, now, regrow ticks): the nature takt with
    /// seasons and drought (A1380) and the animals in that biome (A2968); null = by the clock, as before.
    /// </summary>
    public Func<string, string?, long, long, long, bool>? Grown { get; set; }

    /// <summary>Places that grow back, in the order they were placed.</summary>
    public IReadOnlyList<Occurrence> Occurrences => _occurrences;

    /// <summary>A1380 N2: the overuse data (nature settings); null = no overuse.</summary>
    public Contracts.NatureOveruse? Overuse { get; set; }

    /// <summary>A1380 N2: the growth of a type in a biome between two ticks in permille-ticks (the nature takt); null = by the clock.</summary>
    public Func<string, string?, long, long, long>? GrowthBetween { get; set; }

    private readonly SortedDictionary<(int X, int Z), List<long>> _harvests = [];
    private readonly SortedDictionary<(int X, int Z), List<BareSpan>> _bare = [];

    /// <summary>A1380 N2: the field cells bare now (for the look, A1385), in order.</summary>
    public IEnumerable<(int X, int Z)> BareCells => _bare.Where(b => b.Value.Count > 0 && b.Value[^1].End is null).Select(b => b.Key);

    /// <summary>A1380 N2: whether the field cell of a position is bare now.</summary>
    public bool BareAt(Position at) =>
        Overuse is { } o && _bare.TryGetValue(FieldOf(at, o), out var spans) && spans.Count > 0 && spans[^1].End is null;

    /// <summary>
    /// A1380 N2 (wish GW3 #533, A1385): grows by one whenever a field cell turns bare or green again, or a save game's
    /// overuse is restored - the look rebuilds its bare ground only when it changed. Derived; never saved or hashed.
    /// </summary>
    public long BareVersion { get; private set; }

    /// <summary>A1380 N2: the overuse for a save game, in cell order (only cells with anything).</summary>
    public IReadOnlyList<OveruseCell> CaptureOveruse()
    {
        var cells = new SortedSet<(int X, int Z)>(_harvests.Keys.Concat(_bare.Keys));
        return [.. cells.Select(c => new OveruseCell(c.X, c.Z, _harvests.TryGetValue(c, out var h) ? [.. h] : [], _bare.TryGetValue(c, out var b) ? [.. b] : []))];
    }

    /// <summary>A1380 N2: restores the overuse of a save game.</summary>
    public void RestoreOveruse(IReadOnlyList<OveruseCell>? cells)
    {
        _harvests.Clear();
        _bare.Clear();
        foreach (var cell in cells ?? [])
        {
            if (cell.Harvests.Count > 0)
            {
                _harvests[(cell.X, cell.Z)] = [.. cell.Harvests];
            }

            if (cell.Bare.Count > 0)
            {
                _bare[(cell.X, cell.Z)] = [.. cell.Bare];
            }
        }

        BareVersion++;
    }

    private static (int X, int Z) FieldOf(Position at, Contracts.NatureOveruse o) =>
        ((int)Math.Floor(at.X / o.CellM), (int)Math.Floor(at.Z / o.CellM));

    private (int X, int Z) FieldOf(Occurrence place, Contracts.NatureOveruse o) => FieldOf(CentreOf(place.X, place.Z), o);

    /// <summary>A harvest in a field cell: counted within the window; too many make it bare (A1380 N2).</summary>
    private void Harvested(Occurrence place, long tick, int ticksPerHour)
    {
        if (Overuse is not { } o)
        {
            return;
        }

        var cell = FieldOf(place, o);
        if (!_harvests.TryGetValue(cell, out var ticks))
        {
            _harvests[cell] = ticks = [];
        }

        ticks.Add(tick);
        ticks.RemoveAll(t => t <= tick - ((long)o.WindowHours * ticksPerHour));
        var bare = _bare.TryGetValue(cell, out var spans) && spans.Count > 0 && spans[^1].End is null;
        if (!bare && ticks.Count >= o.BareAfter)
        {
            if (spans is null)
            {
                _bare[cell] = spans = [];
            }

            spans.Add(new BareSpan(tick, null));
            BareVersion++;
            ticks.Clear();
        }

        if (ticks.Count == 0)
        {
            _harvests.Remove(cell);
        }
    }

    /// <summary>
    /// Once an hour (A1380 N2): a bare cell all of whose places have grown back is green again (at the earliest after the
    /// data's hours); bare times no place still regrowing reaches back to are dropped, and old harvests leave the window.
    /// </summary>
    private void Recover(long tick, int ticksPerHour)
    {
        if (Overuse is not { } o || (_bare.Count == 0 && _harvests.Count == 0))
        {
            return;
        }

        var oldestGone = new Dictionary<(int X, int Z), long>();
        foreach (var place in _occurrences)
        {
            if (place.GoneSinceTick is { } gone)
            {
                var cell = FieldOf(place, o);
                oldestGone[cell] = oldestGone.TryGetValue(cell, out var was) ? Math.Min(was, gone) : gone;
            }
        }

        foreach (var cell in _bare.Keys.ToList())
        {
            var spans = _bare[cell];
            if (spans[^1] is { End: null } open && !oldestGone.ContainsKey(cell) && tick - open.Start >= (long)o.BareMinHours * ticksPerHour)
            {
                spans[^1] = open with { End = tick };
                BareVersion++;
            }

            spans.RemoveAll(s => s.End is { } end && (!oldestGone.TryGetValue(cell, out var since) || end <= since));
            if (spans.Count == 0)
            {
                _bare.Remove(cell);
            }
        }

        foreach (var cell in _harvests.Keys.ToList())
        {
            _harvests[cell].RemoveAll(t => t <= tick - ((long)o.WindowHours * ticksPerHour));
            if (_harvests[cell].Count == 0)
            {
                _harvests.Remove(cell);
            }
        }
    }

    /// <summary>
    /// Whether a place gone since <paramref name="since"/> has grown back (A1380 N2, review GW1 #27201): the growth of its
    /// group since then, less what it lacked while its cell was bare (bare_growth_permille, only within the bare times).
    /// </summary>
    private bool GrownWithBare(Occurrence place, long since, long now, long regrowTicks, List<BareSpan> spans, Contracts.NatureOveruse o)
    {
        var biome = BiomeOfPlace(place);
        long Growth(long from, long to) => GrowthBetween?.Invoke(place.TypeId, biome, from, to) ?? (Math.Max(0, to - from) * 1000);
        var full = Growth(since, now) * 1000;
        var lacking = 0L;
        foreach (var span in spans)
        {
            var from = Math.Max(span.Start, since);
            var to = Math.Min(span.End ?? now, now);
            if (to > from)
            {
                lacking += Growth(from, to) * (1000 - o.BareGrowthPermille);
            }
        }

        return full - lacking >= regrowTicks * 1_000_000;
    }

    /// <summary>Remembers a placed object if its type grows back.</summary>
    public void Track(WorldObject obj, int x, int z)
    {
        ArgumentNullException.ThrowIfNull(obj);
        if (_regrowTicks.ContainsKey(obj.TypeId))
        {
            _occurrences.Add(new Occurrence(obj.Id, obj.TypeId, x, z, null));
            _growing.Add(obj.Id);
        }
    }

    /// <summary>Whether an object stands at a regrowth place of the island now (a berry on its bush: it does not spoil there).</summary>
    public bool GrowsInPlace(string objectId) => _growing.Contains(objectId);

    /// <summary>
    /// D1105 H2: what hangs in a plant's crown, by type - height between min and max permille of the plant's height
    /// (centimetres), and the chance per day that it falls. Set by the host from the spawn data; empty = nothing hangs.
    /// </summary>
    public IReadOnlyDictionary<string, (int MinPermille, int MaxPermille, int FallsPerDayPermille, IReadOnlyDictionary<string, int> PlantHeightsCm)> Hangs { get; init; } =
        new Dictionary<string, (int, int, int, IReadOnlyDictionary<string, int>)>(StringComparer.Ordinal);

    /// <summary>
    /// A1380 N2b (R15): the types that spread, set by the host from the nature data (a group's spread) and the spawn
    /// table (the biomes, by index into the map's biome ids, that list the type; never a fruit on a plant): the chance
    /// per day a grown place sows into a neighbouring field cell and how many places of the type one field cell holds
    /// at most. Empty = nothing spreads. Field cells are the overuse ones (cell_m); without overuse data nothing spreads.
    /// </summary>
    public IReadOnlyDictionary<string, (int ChancePerDayPermille, int MaxPerCell, IReadOnlySet<int> Biomes)> Spreads { get; init; } =
        new Dictionary<string, (int, int, IReadOnlySet<int>)>(StringComparer.Ordinal);

    /// <summary>D1105 H3b: the plants a hanging type grows on (A2804: one type or all with a flag) and how far from them (cells, each axis).</summary>
    public IReadOnlyDictionary<string, (IReadOnlySet<string> Plants, int WithinCells)> GrowsOn { get; init; } =
        new Dictionary<string, (IReadOnlySet<string>, int)>(StringComparer.Ordinal);

    /// <summary>
    /// A3184 (follow-up to A1503): every plant a thing grows on, by type - all its grows_on rules of the spawn data (a
    /// feather under conifers and under broad-leaved trees), each with its reach in cells (each axis). A growing thing
    /// none of whose plants stands in reach any more (picked up, felled, used up) falls from its place and lies loose;
    /// its place grows again only once a plant stands there. Empty = no thing is bound to a plant.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<(IReadOnlySet<string> Plants, int WithinCells)>> PlantRules { get; init; } =
        new Dictionary<string, IReadOnlyList<(IReadOnlySet<string>, int)>>(StringComparer.Ordinal);

    private readonly List<WorldObject> _plants = [];

    /// <summary>
    /// A3184: whether a plant of the thing's kind stands - there and held by nobody - within its reach of the cell, by
    /// the cells as the island was made; true for a thing bound to no plant.
    /// </summary>
    public bool HasPlant(string typeId, int x, int z)
    {
        ArgumentNullException.ThrowIfNull(typeId);
        if (_objects is null || !PlantRules.TryGetValue(typeId, out var rules))
        {
            return true;
        }

        var cells = PlantCells();
        foreach (var (plants, within) in rules)
        {
            for (var cz = z - within; cz <= z + within; cz++)
            {
                for (var cx = x - within; cx <= x + within; cx++)
                {
                    var key = CellKey(cx, cz);
                    foreach (var plant in plants)
                    {
                        if (cells.TryGetValue(plant, out var at) && at.Contains(key))
                        {
                            return true;
                        }
                    }
                }
            }
        }

        return false;
    }

    // A3184 (CI speed): the cells the plants stand on, by plant type (held ones not), built at most once per tick when asked and
    // at once after a plant came or went - derived, never state; a loaded world builds them at its first question as one that ran on.
    // The cells of the one grid all islands share (a reached neighbour island's places lie beyond the start island's cells, A1393).
    private readonly Dictionary<string, HashSet<long>> _plantCells = new(StringComparer.Ordinal);

    private static long CellKey(int x, int z) => ((long)x << 32) | (uint)z;
    private HashSet<string>? _plantTypes;
    private long? _plantCellsTick;
    private bool _plantCellsDirty = true;

    private HashSet<string> PlantTypes() =>
        _plantTypes ??= PlantRules.Values.SelectMany(rules => rules).SelectMany(rule => rule.Plants).ToHashSet(StringComparer.Ordinal);

    private void PlantTouched(WorldObject thing)
    {
        if (PlantTypes().Contains(thing.TypeId))
        {
            _plantCellsDirty = true;
        }
    }

    private Dictionary<string, HashSet<long>> PlantCells()
    {
        var tick = Clock?.Invoke();
        if (!_plantCellsDirty && tick is not null && tick == _plantCellsTick)
        {
            return _plantCells;
        }

        _plantCellsTick = tick;
        _plantCellsDirty = false;
        foreach (var set in _plantCells.Values)
        {
            set.Clear();
        }

        var types = PlantTypes();
        foreach (var ofType in _objects!.ByType)
        {
            if (!types.Contains(ofType.TypeId))
            {
                continue;
            }

            if (!_plantCells.TryGetValue(ofType.TypeId, out var at))
            {
                _plantCells[ofType.TypeId] = at = [];
            }

            foreach (var plant in ofType.Objects)
            {
                if (_objects.HeldBy(plant.Id) is null)
                {
                    at.Add(CellKey((int)Math.Floor(plant.Position.X * 100 / CellSizeCm), (int)Math.Floor(plant.Position.Z * 100 / CellSizeCm)));
                }
            }
        }

        return _plantCells;
    }

    /// <summary>D1105 H3b: the nearest plant of the kind a hanging thing grows on, within its spawn distance; null = none.</summary>
    public WorldObject? PlantOf(WorldObject thing)
    {
        ArgumentNullException.ThrowIfNull(thing);
        if (_objects is null || !GrowsOn.TryGetValue(thing.TypeId, out var grows))
        {
            return null;
        }

        _objects.Within(thing.Position, (grows.WithinCells + 1) * CellSizeCm / 100.0 * 1.5, _plants);
        WorldObject? best = null;
        var bestDistance = double.MaxValue;
        foreach (var plant in _plants)
        {
            if (!grows.Plants.Contains(plant.TypeId))
            {
                continue;
            }

            var d = ((plant.Position.X - thing.Position.X) * (plant.Position.X - thing.Position.X)) + ((plant.Position.Z - thing.Position.Z) * (plant.Position.Z - thing.Position.Z));
            if (d < bestDistance || (d == bestDistance && string.CompareOrdinal(plant.Id, best!.Id) < 0))
            {
                best = plant;
                bestDistance = d;
            }
        }

        _plants.Clear();
        return best;
    }

    /// <summary>
    /// D1105 H2: how high a thing hangs above the ground, in centimetres - only while it grows in a plant's crown;
    /// each at its own height, a pure function of its id (no state). 0 = on the ground.
    /// </summary>
    public int AboveCm(string objectId)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        if (!_growing.Contains(objectId) || _objects is null || !_objects.TryGet(objectId, out var thing) || !Hangs.TryGetValue(thing.TypeId, out var hang))
        {
            return 0;
        }

        var span = Math.Max(0, hang.MaxPermille - hang.MinPermille);
        var share = hang.MinPermille + (span == 0 ? 0 : (int)(StableHash(objectId) % (uint)(span + 1)));
        return PlantHeightCm(thing, hang.PlantHeightsCm) * share / 1000;
    }

    /// <summary>
    /// A2804: the height of the plant a hanging thing grows on - the one plant type's height when the data name one (as
    /// before), else that of the nearest plant it grows on (an egg in an oak or in a pine); 0 without one.
    /// </summary>
    private int PlantHeightCm(WorldObject thing, IReadOnlyDictionary<string, int> heights)
    {
        if (heights.Count == 1)
        {
            return heights.Values.First();
        }

        return PlantOf(thing) is { } plant && heights.TryGetValue(plant.TypeId, out var height) ? height : 0;
    }

    /// <summary>A hash of a text that is the same on every machine and run (FNV-1a).</summary>
    private static uint StableHash(string text)
    {
        var hash = 2166136261u;
        foreach (var c in text)
        {
            hash = (hash ^ c) * 16777619u;
        }

        return hash;
    }

    /// <summary>
    /// A3321: a thing that hangs on its plant falls to the ground now, as one that falls by itself (D1105 H2): it lies there, ages, and
    /// the plant grows a new one. False when it hangs nowhere.
    /// </summary>
    public bool Fell(string objectId)
    {
        ArgumentNullException.ThrowIfNull(objectId);
        if (AboveCm(objectId) == 0 || Clock is not { } clock)
        {
            return false;
        }

        var at = _occurrences.FindIndex(o => o.GoneSinceTick is null && string.Equals(o.ObjectId, objectId, StringComparison.Ordinal));
        if (at < 0)
        {
            return false;
        }

        _occurrences[at] = _occurrences[at] with { GoneSinceTick = clock() };
        _growing.Remove(objectId);
        LeftPlace?.Invoke(objectId, clock());
        return true;
    }

    /// <summary>A thing that grew in its place was taken from it (picked, AK1a): its id and the tick. It ages from now on.</summary>
    public event Action<string, long>? LeftPlace;

    /// <summary>Restores the places that grow back (save games).</summary>
    public void Restore(IEnumerable<Occurrence> occurrences)
    {
        ArgumentNullException.ThrowIfNull(occurrences);
        _occurrences.Clear();
        _occurrences.AddRange(occurrences);
        _growing.Clear();
        // A place that is empty (eaten or picked, AK1a) has no thing growing there: a picked fruit ages after a load too.
        _growing.UnionWith(_occurrences.Where(o => o.GoneSinceTick is null).Select(o => o.ObjectId));
    }

    /// <summary>Hash of the generated data, computed once (the grid never changes).</summary>
    public string IslandHash { get; }

    /// <inheritdoc/>
    public string Name => "worldmap";

    /// <summary>The generated island (map, objects, starts, check).</summary>
    public GeneratedIsland Island { get; }

    /// <summary>The base grid.</summary>
    public WorldMap Map => Island.Map;

    /// <summary>Edge length of a cell in centimetres (from the preset).</summary>
    public int CellSizeCm { get; }

    /// <summary>Most nodes one path search may expand (preset pathfinding, B2 R10).</summary>
    public int NodeBudget { get; init; } = 20000;

    /// <summary>
    /// A1790: the radius (centimetres) of the solid part on the ground of each type nobody walks through - a trunk,
    /// a rock - from the catalogue (obstacle_radius_cm). The path search goes around every cell such a circle
    /// covers; empty = nothing blocks, routes as before.
    /// </summary>
    public IReadOnlyDictionary<string, int> ObstacleRadiusCm { get; init; } = new Dictionary<string, int>(StringComparer.Ordinal);

    /// <summary>A1830: per type, what it leaves behind when used up (catalog leaves_behind) - gone again when it grows back.</summary>
    public IReadOnlyDictionary<string, string> LeavesBehind { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// A1380 (R14, GWTL #47968 B): per type, the stage it grows back through (catalog grows_through) - the stage type and
    /// at which share of the regrow time (permille) it stands at the place; gone again when the thing is fully grown.
    /// </summary>
    public IReadOnlyDictionary<string, (string Stage, int AtPermille)> GrowsThrough { get; init; } = new Dictionary<string, (string, int)>(StringComparer.Ordinal);

    /// <summary>
    /// A1790: how far (metres) a walker's middle keeps from the edge of an obstacle where a walk to it ends - half
    /// the smallest distance between two inhabitants (gaits spacing), set by the host.
    /// </summary>
    public double BodyRadiusM { get; init; }

    /// <summary>
    /// The tides of the island (B2-5 R15), or null on islands built without them (tests). The level follows
    /// from the tick alone, so nothing of it is saved or hashed.
    /// </summary>
    public Tides? Tides { get; init; }

    /// <summary>
    /// Walk costs that follow the tide; null without tides (amplitude 0): then routes and speed read the base
    /// grid exactly as before.
    /// </summary>
    public TideWalkLayer? TideWalk { get; init; }

    /// <summary>The world tick the routes are asked at (set by the host); without it the tide layer is not used.</summary>
    public Func<long>? Clock { get; init; }

    /// <summary>The tide at a tick, or null without tides data.</summary>
    public TideReading? TideAt(long tick) => Tides?.Read(tick);

    /// <summary>
    /// Walk costs with the tide at the current tick, or null where the base grid counts. The array is the
    /// layer's shared one (<see cref="TideWalkLayer.CostsAt"/>): valid on the simulation thread only and
    /// until the tide level changes, so it is read right away and never kept (one-thread assumption).
    /// </summary>
    private int[]? TideCosts() => TideWalk is { } layer && Clock is { } clock ? layer.CostsAt(clock()) : null;

    /// <summary>Most searches kept at a time (<see cref="_paths"/>); beyond it all are forgotten.</summary>
    internal const int MostKeptPaths = 4096;

    private int? _minWalkCost;
    private PathFinder.Scratch? _scratch;

    // The searches of the tide level that holds now, by start and goal cell. A search is a pure function of
    // the map, the two cells, the budget and the walk costs; the costs change only when the tide level
    // changes by a whole unit (TideWalkLayer), so until then the same two cells give the same path - found,
    // unreachable or over budget - and it is taken from here instead of being searched again. Derived only:
    // never saved, never hashed, and a world that forgets it searches the same paths anew.
    private readonly Dictionary<(int From, int Goal, long Open), PathResult> _paths = [];
    private int _pathsLevel;

    /// <summary>Path searches really run so far (not taken from the kept ones); for tests and measurements.</summary>
    internal long Searches { get; private set; }

    /// <summary>Forgets the kept searches (tests: a world that keeps none walks the same ways).</summary>
    internal void ForgetPaths() => _paths.Clear();

    // A1790: the cells the obstacles cover and the circles by the cell of their centre - derived from the objects
    // alone (never saved, never hashed), built again when an obstacle comes or goes; then the kept searches go too.
    private bool[]? _obstacles;
    private readonly Dictionary<int, List<(Position Centre, double RadiusM)>> _circles = [];
    private bool _obstaclesDirty = true;
    private int _obstacleCount = -1;
    private long _obstacleSignature;
    private long? _obstaclesCheckedTick;
    private double _widestObstacleM;

    // A destination this close to an obstacle's centre is the obstacle itself (positions are the same doubles).
    private const double CentreToleranceM = 0.01;

    private static double Distance(Position a, Position b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));

    private void ObstacleTouched(WorldObject thing)
    {
        if (ObstacleRadiusCm.ContainsKey(thing.TypeId))
        {
            _obstaclesDirty = true;
        }
    }

    /// <summary>A1790: the cells nobody walks through because an obstacle stands in them (index z × width + x); null = none.</summary>
    internal bool[]? Obstacles()
    {
        if (_objects is null || ObstacleRadiusCm.Count == 0)
        {
            return null;
        }

        // A1813: Connected asks on every step of every walker - the signature below is taken at most once per tick
        // (an event marks a change at once). A world loaded at a tick boundary takes it at its first call, as one that
        // ran on does, so both see the same cells.
        var tick = Clock?.Invoke();
        if (!_obstaclesDirty && tick is not null && tick == _obstaclesCheckedTick)
        {
            return _obstacles;
        }

        _obstaclesCheckedTick = tick;

        // A signature over every obstacle as well - where it stands and whether someone holds it: a move fires no
        // event (a young tree picked up goes with its holder), so the cells must never lag behind the objects, or a
        // loaded world (which builds them fresh) would walk other ways than the one that ran on.
        var count = 0;
        var signature = 17L;
        foreach (var ofType in _objects.ByType)
        {
            if (!ObstacleRadiusCm.TryGetValue(ofType.TypeId, out var radius) || radius <= 0)
            {
                continue;
            }

            foreach (var thing in ofType.Objects)
            {
                count++;
                var held = _objects.HeldBy(thing.Id) is null ? 0L : 1L;
                signature = unchecked((signature * 1_000_003) + (BitConverter.DoubleToInt64Bits(thing.Position.X) * 31)
                    + BitConverter.DoubleToInt64Bits(thing.Position.Z) + held);
            }
        }

        if (!_obstaclesDirty && count == _obstacleCount && signature == _obstacleSignature)
        {
            return _obstacles;
        }

        _obstaclesDirty = false;
        _obstacleCount = count;
        _obstacleSignature = signature;
        _circles.Clear();
        _widestObstacleM = 0;
        _paths.Clear();
        var w = Map.WidthCells;
        var cells = new bool[w * Map.DepthCells];
        var cellM = CellSizeCm / 100.0;
        var any = false;
        foreach (var ofType in _objects.ByType)
        {
            if (!ObstacleRadiusCm.TryGetValue(ofType.TypeId, out var radiusCm) || radiusCm <= 0)
            {
                continue;
            }

            var r = radiusCm / 100.0;
            foreach (var thing in ofType.Objects)
            {
                // What someone holds blocks nothing (it goes where its holder goes).
                if (_objects.HeldBy(thing.Id) is not null || CellOf(thing.Position) is not { } at)
                {
                    continue;
                }

                any = true;
                var key = (at.Z * w) + at.X;
                if (!_circles.TryGetValue(key, out var here))
                {
                    _circles[key] = here = [];
                }

                here.Add((thing.Position, r));
                _widestObstacleM = Math.Max(_widestObstacleM, r);
                foreach (var i in Covered(thing.Position, r))
                {
                    cells[i] = true;
                }
            }
        }

        _obstacles = any ? cells : null;
        return _obstacles;
    }

    /// <summary>The cells (index z × width + x) a circle reaches into: the point of the cell nearest its centre lies inside.</summary>
    private List<int> Covered(Position centre, double radiusM)
    {
        var cells = new List<int>();
        if (CellOf(centre) is not { } at)
        {
            return cells;
        }

        var w = Map.WidthCells;
        var cellM = CellSizeCm / 100.0;
        var reach = (int)Math.Ceiling(radiusM / cellM);
        for (var z = at.Z - reach; z <= at.Z + reach; z++)
        {
            for (var x = at.X - reach; x <= at.X + reach; x++)
            {
                var nearX = Math.Clamp(centre.X, x * cellM, (x + 1) * cellM) - centre.X;
                var nearZ = Math.Clamp(centre.Z, z * cellM, (z + 1) * cellM) - centre.Z;
                if (Map.Contains(x, z) && (nearX * nearX) + (nearZ * nearZ) < radiusM * radiusM)
                {
                    cells.Add((z * w) + x);
                }
            }
        }

        return cells;
    }

    /// <summary>
    /// A1502 (B2611): the obstacle cells one search may pass - those of the thing the walk goes to, and of every thing whose
    /// cells cover the start (A2414) - with a key for the path cache; null and 0 when there are none.
    /// </summary>
    private (HashSet<int>? Open, long Key) OpenCells((int X, int Z) from, (Position Centre, double Clear)? target, bool[] obstacles)
    {
        var w = Map.WidthCells;
        var start = (from.Z * w) + from.X;
        HashSet<int>? open = null;
        if (target is { } goal)
        {
            open = [.. Covered(goal.Centre, goal.Clear - BodyRadiusM)];
        }

        if (obstacles[start])
        {
            var reach = 1 + (int)Math.Ceiling(_widestObstacleM * 100 / CellSizeCm);
            for (var z = from.Z - reach; z <= from.Z + reach; z++)
            {
                for (var x = from.X - reach; x <= from.X + reach; x++)
                {
                    if (!Map.Contains(x, z) || !_circles.TryGetValue((z * w) + x, out var here))
                    {
                        continue;
                    }

                    foreach (var (centre, radius) in here)
                    {
                        var cells = Covered(centre, radius);
                        if (cells.Contains(start))
                        {
                            open ??= [];
                            open.UnionWith(cells);
                        }
                    }
                }
            }
        }

        if (open is null || open.Count == 0)
        {
            return (null, 0);
        }

        // FNV-1a over the cells in order: the same cells, the same key.
        var key = unchecked((long)14695981039346656037UL);
        foreach (var i in open.Order())
        {
            key = unchecked((key ^ i) * 1099511628211L);
        }

        return (open, key);
    }

    /// <inheritdoc/>
    public bool Standable(Position at) => CellOf(at) is not { } cell || Areas()[(cell.Z * Map.WidthCells) + cell.X] != 0;

    /// <inheritdoc/>
    public bool KeepsOut(Position origin, Position target)
    {
        if (ObstacleAt(target) is not { } obstacle || Distance(target, obstacle.Centre) >= obstacle.Clear - ClearToleranceM)
        {
            return true;
        }

        // One who already stands within the clearance (an older save, a walk that ended there) may step out or aside, never in.
        var here = Distance(origin, obstacle.Centre);
        return here < obstacle.Clear && Distance(target, obstacle.Centre) >= here - ClearToleranceM;
    }

    /// <inheritdoc/>
    public bool Clear(Position at)
    {
        // The circles follow the objects (built at most once per tick, at once after a change) - asked alone, they must be current.
        Obstacles();
        return ObstacleAt(at) is not { } obstacle || Distance(at, obstacle.Centre) >= obstacle.Clear - ClearToleranceM;
    }

    // A1502: how far within a clearance a step may still end - the rounding of a walk that ends exactly on its edge.
    private const double ClearToleranceM = 1e-6;

    /// <summary>
    /// A1790: the obstacle a position lies within, counting the walker's body (its centre and that clearance), or null.
    /// Of several, the one whose centre lies nearest (then the first placed).
    /// </summary>
    private (Position Centre, double Clear)? ObstacleAt(Position destination)
    {
        if (_circles.Count == 0 || CellOf(destination) is not { } cell)
        {
            return null;
        }

        (Position Centre, double Clear)? best = null;
        var bestDistance = double.MaxValue;
        var w = Map.WidthCells;
        var cellM = CellSizeCm / 100.0;
        var reach = 1 + (int)Math.Ceiling((_widestObstacleM + BodyRadiusM) / cellM);
        for (var z = cell.Z - reach; z <= cell.Z + reach; z++)
        {
            for (var x = cell.X - reach; x <= cell.X + reach; x++)
            {
                if (!Map.Contains(x, z) || !_circles.TryGetValue((z * w) + x, out var here))
                {
                    continue;
                }

                foreach (var (centre, radius) in here)
                {
                    var clear = radius + BodyRadiusM;
                    var d = Distance(destination, centre);
                    if (d < clear && (d < bestDistance || (d == bestDistance && best is { } kept && (centre.Z, centre.X).CompareTo((kept.Centre.Z, kept.Centre.X)) < 0)))
                    {
                        best = (centre, clear);
                        bestDistance = d;
                    }
                }
            }
        }

        return best;
    }

    /// <summary>A1790: the point in front of an obstacle towards <paramref name="from"/> (on the centre: towards the destination, else east).</summary>
    private static Position InFront((Position Centre, double Clear) obstacle, Position from, Position destination)
    {
        var (dx, dz) = (from.X - obstacle.Centre.X, from.Z - obstacle.Centre.Z);
        var length = Math.Sqrt((dx * dx) + (dz * dz));
        if (length < 1e-6)
        {
            (dx, dz) = (destination.X - obstacle.Centre.X, destination.Z - obstacle.Centre.Z);
            length = Math.Sqrt((dx * dx) + (dz * dz));
            if (length < 1e-6)
            {
                (dx, dz, length) = (1, 0, 1);
            }
        }

        return new Position(obstacle.Centre.X + (dx / length * obstacle.Clear), obstacle.Centre.Z + (dz / length * obstacle.Clear));
    }

    private readonly SortedDictionary<int, ReachedRegion> _regions = [];

    /// <summary>
    /// A1393 (B9 R22, ADR-0010): a neighbour island's region map once an inhabitant reached it, with the tick it was reached and
    /// its island hash.
    /// </summary>
    public sealed record ReachedRegion(RegionIsland Region, long Tick, string Hash);

    /// <summary>A1393: the reached regions by index (empty until somebody reaches a neighbour island).</summary>
    public IReadOnlyCollection<ReachedRegion> Regions => _regions.Values;

    /// <summary>
    /// A1393 PR2a2 (GW3 #52278): what the presentation needs of the reached regions, by index in ascending order - where each grid
    /// lies (its cell (0, 0) is the world cell (OffsetX, OffsetZ)), its size and when it was reached. Immutable; between the grids is
    /// open sea (no grid, never covered).
    /// </summary>
    public IReadOnlyList<RegionView> RegionViews =>
        [.. _regions.Values.Select(r => new RegionView(r.Region.Index, r.Region.OffsetX, r.Region.OffsetZ, r.Region.Island.Map.WidthCells, r.Region.Island.Map.DepthCells, r.Tick))];

    /// <summary>A1393 PR2a2: a reached region as the presentation reads it (see <see cref="RegionViews"/>).</summary>
    public sealed record RegionView(int Index, int OffsetX, int OffsetZ, int Width, int Depth, long ReachedTick);

    /// <summary>A1393: whether the neighbour island <paramref name="index"/> was reached.</summary>
    public bool Reached(int index) => _regions.ContainsKey(index);

    /// <summary>A1393: the cells of all reached regions together (the new land, R22).</summary>
    public long RegionCells => _regions.Values.Sum(r => r.Region.Cells);

    /// <summary>
    /// A1393 (ADR-0010): adds a reached region (first reach or a loaded save); a region already there stays as it is. Its grid is
    /// its own: <see cref="CellOf"/> and the routes keep to the start island's map; <see cref="RegionAt"/> finds region cells.
    /// </summary>
    public bool Reach(RegionIsland region, long tick)
    {
        ArgumentNullException.ThrowIfNull(region);
        return _regions.TryAdd(region.Index, new ReachedRegion(region, tick, region.Island.Hash()));
    }

    /// <summary>
    /// A1393 (ADR-0010): the reached region whose map holds the world position and the region map's cell, or null - on the start
    /// island, at sea between the islands, or on a neighbour island nobody reached yet.
    /// </summary>
    public (RegionIsland Region, int X, int Z)? RegionAt(Position position)
    {
        if (_regions.Count == 0)
        {
            return null;
        }

        var x = (int)Math.Floor(position.X * 100 / CellSizeCm);
        var z = (int)Math.Floor(position.Z * 100 / CellSizeCm);
        foreach (var reached in _regions.Values)
        {
            if (reached.Region.Contains(x, z))
            {
                return (reached.Region, x - reached.Region.OffsetX, z - reached.Region.OffsetZ);
            }
        }

        return null;
    }

    /// <summary>
    /// A1393 PR2a (ADR-0010, review GWTL #52151): the grid a world position lies on and its cell there - the start island's map
    /// (region -1) or a reached region's map, or null at sea between the islands. The one place for questions about the ground
    /// (height, biome, water); <see cref="CellOf"/> stays for what only the start island has.
    /// </summary>
    public (WorldMap Grid, int X, int Z, int Region)? GridAt(Position position)
    {
        if (CellOf(position) is { } cell)
        {
            return (Map, cell.X, cell.Z, -1);
        }

        return RegionAt(position) is { } r ? (r.Region.Island.Map, r.X, r.Z, r.Region.Index) : null;
    }

    /// <summary>A1393 PR2a: the grid cell of a world cell - the start island's map or a reached region's (see <see cref="GridAt"/>).</summary>
    public MapCell? GridCell(int worldX, int worldZ)
    {
        if (Map.Contains(worldX, worldZ))
        {
            return Map.Cell(worldX, worldZ);
        }

        foreach (var reached in _regions.Values)
        {
            if (reached.Region.Contains(worldX, worldZ))
            {
                return reached.Region.Island.Map.Cell(worldX - reached.Region.OffsetX, worldZ - reached.Region.OffsetZ);
            }
        }

        return null;
    }

    /// <summary>A1393 PR2a: the world cell a position lies in (on any grid or at sea; the start island's cells are world cells).</summary>
    public (int X, int Z) WorldCellOf(Position position) =>
        ((int)Math.Floor(position.X * 100 / CellSizeCm), (int)Math.Floor(position.Z * 100 / CellSizeCm));

    /// <summary>A1393 PR2a: the biome of a world cell on the start island or a reached region; null at sea.</summary>
    public string? BiomeAtCell(int worldX, int worldZ) => GridBiome(worldX, worldZ);

    private string? GridBiome(int worldX, int worldZ)
    {
        if (Map.Contains(worldX, worldZ))
        {
            return Map.BiomeAt(worldX, worldZ);
        }

        foreach (var reached in _regions.Values)
        {
            if (reached.Region.Contains(worldX, worldZ))
            {
                return reached.Region.Island.Map.BiomeAt(worldX - reached.Region.OffsetX, worldZ - reached.Region.OffsetZ);
            }
        }

        return null;
    }

    private readonly Dictionary<int, int[]> _regionAreas = [];

    // A1393 PR2a: a reached region's walkable areas - its terrain only (its things are no obstacles yet), built once.
    private int[] RegionAreas(RegionIsland region)
    {
        if (!_regionAreas.TryGetValue(region.Index, out var areas))
        {
            _regionAreas[region.Index] = areas = PathFinder.WalkableAreas(region.Island.Map);
        }

        return areas;
    }

    /// <summary>A1393 PR2a2: the walkable area of the cell (x, z) of a reached region's grid; 0 = not walkable, outside or not reached.</summary>
    public int RegionArea(int index, int x, int z) =>
        _regions.TryGetValue(index, out var reached) && reached.Region.Island.Map.Contains(x, z)
            ? RegionAreas(reached.Region)[(z * reached.Region.Island.Map.WidthCells) + x]
            : 0;

    // A1393 PR2a: the area of a region cell, or of the nearest walkable cell within two rings (one who stands at a rock's edge).
    private int RegionAreaOf(RegionIsland region, int x, int z)
    {
        var map = region.Island.Map;
        var areas = RegionAreas(region);
        for (var ring = 0; ring <= 2; ring++)
        {
            for (var dz = -ring; dz <= ring; dz++)
            {
                for (var dx = -ring; dx <= ring; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dz)) == ring && map.Contains(x + dx, z + dz) && areas[((z + dz) * map.WidthCells) + x + dx] is var a and not 0)
                    {
                        return a;
                    }
                }
            }
        }

        return 0;
    }

    /// <summary>The cell that contains a world position, or null outside the map.</summary>
    public (int X, int Z)? CellOf(Position position)
    {
        var x = (int)Math.Floor(position.X * 100 / CellSizeCm);
        var z = (int)Math.Floor(position.Z * 100 / CellSizeCm);
        return Map.Contains(x, z) ? (x, z) : null;
    }

    /// <inheritdoc/>
    public Route Find(Position start, Position destination)
    {
        if (CellOf(start) is not { } from || CellOf(destination) is not { } goal)
        {
            // A1393 (ADR-0010): on a reached neighbour island a route keeps to its own grid; between the grids there is no route.
            return RegionAt(start) is { } a && RegionAt(destination) is { } b && a.Region.Index == b.Region.Index
                ? RegionRoute(a.Region, (a.X, a.Z), (b.X, b.Z), destination)
                : new Route(PathStatus.Unreachable, []);
        }

        _minWalkCost ??= Enumerable.Range(0, Map.WidthCells * Map.DepthCells)
            .Select(i => Map.Cell(i % Map.WidthCells, i / Map.WidthCells).WalkCost)
            .Where(c => c != MapCell.Blocked)
            .DefaultIfEmpty(1000)
            .Min();
        _scratch ??= new PathFinder.Scratch(Map.WidthCells * Map.DepthCells);
        var obstacles = Obstacles();

        // A1790: going to a trunk or a rock or to something right by it, its own cells are open (it may cover the cells
        // around). A2414 (D2861): one who stands in a cell an obstacle covers (in front of a rock niche, whose cells cover the
        // cells around it) may leave through that obstacle's cells - else it was caught there and died of thirst by a spring.
        // A1502 (B2611): only the cells of these things - another trunk beside them stays closed (a walk went through it).
        var target = ObstacleAt(destination);
        var (open, openKey) = obstacles is null ? (null, 0L) : OpenCells(from, target, obstacles);

        // With tides the shallow sea costs what the water level makes of it (never blocked, see TideWalkLayer).
        int[]? costs = null;
        var level = 0;
        if (TideWalk is { } layer && Clock is { } clock)
        {
            var tick = clock();
            costs = layer.CostsAt(tick);
            level = layer.Tides.LevelUnitsAt(tick);
        }

        if (level != _pathsLevel || _paths.Count >= MostKeptPaths)
        {
            _paths.Clear();
            _pathsLevel = level;
        }

        var w = Map.WidthCells;
        var key = ((from.Z * w) + from.X, (goal.Z * w) + goal.X, openKey);
        if (!_paths.TryGetValue(key, out var path))
        {
            Searches++;
            var least = costs is null ? _minWalkCost.Value : Math.Min(_minWalkCost.Value, TideWalk!.MinCost);
            path = PathFinder.Find(Map, from, goal, NodeBudget, least, _scratch, costs, obstacles, open);
            if (path.Status == PathStatus.Unreachable && obstacles is not null && OutOfPocket(from, goal))
            {
                // A3362: closed in all around - once more, with the few cells open that lie on the shortest way out.
                path = PathFinder.Find(Map, from, goal, NodeBudget, least, _scratch, costs, obstacles, WayOut(from, obstacles, open));
            }

            _paths.Add(key, path);
        }

        if (path.Status != PathStatus.Found)
        {
            return new Route(path.Status, []);
        }

        // Cell centres, the last one the exact destination. The kept cells are only read.
        var cells = path.Cells;
        var points = new List<Position>(Math.Max(1, cells.Count));
        for (var i = 0; i < cells.Count - 1; i++)
        {
            points.Add(CentreOf(cells[i].X, cells[i].Z));
        }

        // A1790: a walk to the trunk or the rock itself (its centre) ends in front of it, not inside: the cell centres
        // within its clearance go, and the walk ends that far from its centre on the side it comes from (a straight
        // line towards it). A walk to something lying by it goes to that thing, so it stays within the action's reach.
        if (target is { } obstacle && Distance(destination, obstacle.Centre) < CentreToleranceM)
        {
            while (points.Count > 0 && Distance(points[^1], obstacle.Centre) < obstacle.Clear)
            {
                points.RemoveAt(points.Count - 1);
            }

            points.Add(InFront(obstacle, points.Count > 0 ? points[^1] : start, destination));
            return new Route(PathStatus.Found, points);
        }

        points.Add(destination);
        return new Route(PathStatus.Found, points);
    }

    private readonly Dictionary<int, (int MinCost, PathFinder.Scratch Scratch)> _regionSearch = [];

    // A1393: a route on a region's own grid - its terrain only (its things are no obstacles yet), cell centres in world positions.
    private Route RegionRoute(RegionIsland region, (int X, int Z) from, (int X, int Z) goal, Position destination)
    {
        var map = region.Island.Map;
        if (!_regionSearch.TryGetValue(region.Index, out var search))
        {
            var min = Enumerable.Range(0, map.WidthCells * map.DepthCells).Select(i => map.Cell(i % map.WidthCells, i / map.WidthCells).WalkCost)
                .Where(c => c != MapCell.Blocked).DefaultIfEmpty(1000).Min();
            _regionSearch[region.Index] = search = (min, new PathFinder.Scratch(map.WidthCells * map.DepthCells));
        }

        Searches++;
        var path = PathFinder.Find(map, from, goal, NodeBudget, search.MinCost, search.Scratch, null, null, null);
        if (path.Status != PathStatus.Found)
        {
            return new Route(path.Status, []);
        }

        var points = new List<Position>(Math.Max(1, path.Cells.Count));
        for (var i = 0; i < path.Cells.Count - 1; i++)
        {
            points.Add(CentreOf(region.OffsetX + path.Cells[i].X, region.OffsetZ + path.Cells[i].Z));
        }

        points.Add(destination);
        return new Route(PathStatus.Found, points);
    }

    private int[]? _areas;
    private int[]? _obstacleAreas;
    private bool[]? _obstacleAreasFor;
    private int[] _groundOf = []; // A3362: by obstacle-aware area, the terrain's area it lies in
    private int[] _openGround = []; // A3362: by the terrain's area, the largest obstacle-aware area in it

    /// <summary>
    /// A1813 (review GW1 #515): the walkable areas as the path search sees them. Without obstacles the terrain's areas;
    /// with them a flood fill that does not pass an obstacle cell (nor cut its corner), so a pocket closed in by trunks
    /// is an area of its own and nobody starts a search into it that can only use up the budget. An obstacle cell itself
    /// joins the area of a neighbour (in fixed order), so the thing standing there stays a goal one can walk to.
    /// Derived from the objects like the obstacles; built again when they are.
    /// </summary>
    private int[] Areas()
    {
        _areas ??= PathFinder.WalkableAreas(Map);
        if (Obstacles() is not { } obstacles)
        {
            return _areas;
        }

        if (_obstacleAreas is not null && ReferenceEquals(_obstacleAreasFor, obstacles))
        {
            return _obstacleAreas;
        }

        int w = Map.WidthCells, d = Map.DepthCells;
        var areas = new int[w * d];
        bool Open(int x, int z) => Map.Contains(x, z) && _areas[(z * w) + x] != 0 && !obstacles[(z * w) + x];
        var next = 0;
        var grounds = new List<int> { 0 };
        var sizes = new List<int> { 0 };
        var queue = new Queue<int>();
        for (var i = 0; i < w * d; i++)
        {
            if (areas[i] != 0 || !Open(i % w, i / w))
            {
                continue;
            }

            areas[i] = ++next;
            grounds.Add(_areas[i]);
            sizes.Add(0);
            queue.Enqueue(i);
            while (queue.TryDequeue(out var c))
            {
                sizes[next]++;
                int cx = c % w, cz = c / w;
                for (var dz = -1; dz <= 1; dz++)
                {
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        int nx = cx + dx, nz = cz + dz;
                        if ((dx == 0 && dz == 0) || !Open(nx, nz) || areas[(nz * w) + nx] != 0
                            || (dx != 0 && dz != 0 && (!Open(cx + dx, cz) || !Open(cx, cz + dz))))
                        {
                            continue;
                        }

                        areas[(nz * w) + nx] = next;
                        queue.Enqueue((nz * w) + nx);
                    }
                }
            }
        }

        // A3362: the open ground of each of the terrain's areas - its largest part (of equal ones the first).
        var largest = new int[_areas.Max() + 1];
        for (var area = 1; area <= next; area++)
        {
            if (largest[grounds[area]] == 0 || sizes[area] > sizes[largest[grounds[area]]])
            {
                largest[grounds[area]] = area;
            }
        }

        (_groundOf, _openGround) = ([.. grounds], largest);

        // Obstacle cells on walkable ground join a neighbour's area - in rounds, so the middle of a wide rock joins too.
        for (var changed = true; changed;)
        {
            changed = false;
            for (var i = 0; i < w * d; i++)
            {
                if (areas[i] != 0 || !obstacles[i] || _areas[i] == 0)
                {
                    continue;
                }

                for (var k = 0; k < 8 && areas[i] == 0; k++)
                {
                    int nx = (i % w) + NeighbourX[k], nz = (i / w) + NeighbourZ[k];
                    if (Map.Contains(nx, nz) && areas[(nz * w) + nx] != 0)
                    {
                        areas[i] = areas[(nz * w) + nx];
                        changed = true;
                    }
                }
            }
        }

        _obstacleAreas = areas;
        _obstacleAreasFor = obstacles;
        return areas;
    }

    /// <inheritdoc/>
    public bool Connected(Position a, Position b)
    {
        if (CellOf(a) is not { } from || CellOf(b) is not { } to)
        {
            // A1393 PR2a: on a reached region by its own areas; between the grids nothing is connected.
            return RegionAt(a) is { } ra && RegionAt(b) is { } rb && ra.Region.Index == rb.Region.Index
                && RegionAreaOf(ra.Region, ra.X, ra.Z) is var regionArea and not 0 && regionArea == RegionAreaOf(rb.Region, rb.X, rb.Z);
        }

        var areas = Areas();
        var w = Map.WidthCells;
        var area = areas[(from.Z * w) + from.X];
        if (area == 0)
        {
            // A2414 (D2861): one who stands where nobody can stand (walked up to a rock niche onto a covered or rocky cell)
            // belongs to the nearest walkable area around it - else every way out was refused and it died of thirst there.
            area = NearestArea(areas, from);
            if (area == 0)
            {
                return false;
            }
        }

        // An obstacle cell borders on more than one area at times (a trunk between two pockets): it is connected to each.
        return area == areas[(to.Z * w) + to.X] || Borders(areas, from, areas[(to.Z * w) + to.X]) || Borders(areas, to, area)
            || LeavesPocket(areas, area, areas[(to.Z * w) + to.X]);
    }

    /// <summary>
    /// A3362 (GWTL #58886): from a pocket that only obstacles close, one gets out to the open ground around it - and by this never
    /// into one. A pocket is any part of the same terrain but its largest. Before, one who had come in over the cells of a rock
    /// niche (they are open to a walk to it) stood there for a week, hungry and thirsty: every way out was refused unsearched.
    /// </summary>
    private bool LeavesPocket(int[] areas, int from, int to) =>
        from != to && from != 0 && to != 0 && ReferenceEquals(areas, _obstacleAreas)
        && _groundOf[from] == _groundOf[to] && _openGround[_groundOf[from]] == to;

    // A3362: the same for two cells; the start may be one that nobody can stand on (A2414).
    private bool OutOfPocket((int X, int Z) from, (int X, int Z) goal)
    {
        var areas = Areas();
        var area = areas[(from.Z * Map.WidthCells) + from.X];
        return LeavesPocket(areas, area == 0 ? NearestArea(areas, from) : area, areas[(goal.Z * Map.WidthCells) + goal.X]);
    }

    /// <summary>
    /// A3362: the obstacle cells on the shortest way (fewest steps, fixed order) from a cell to the open ground of its terrain,
    /// with those already open. Only these: the rest of what stands there stays closed.
    /// </summary>
    private HashSet<int> WayOut((int X, int Z) from, bool[] obstacles, HashSet<int>? open)
    {
        var areas = Areas();
        var ground = _areas!;
        var w = Map.WidthCells;
        var start = (from.Z * w) + from.X;
        var cells = open is null ? [] : new HashSet<int>(open);
        var came = new Dictionary<int, int> { [start] = start };
        var queue = new Queue<int>([start]);
        while (queue.TryDequeue(out var c))
        {
            if (!obstacles[c] && areas[c] is var area and not 0 && _openGround[_groundOf[area]] == area)
            {
                for (var at = c; at != start; at = came[at])
                {
                    // A diagonal step passes the corners of the two cells beside it: they must be open too.
                    var before = came[at];
                    cells.UnionWith(new[] { at, (before / w * w) + (at % w), (at / w * w) + (before % w) }.Where(i => obstacles[i]));
                }

                return cells;
            }

            for (var k = 0; k < 8; k++)
            {
                int cx = c % w, cz = c / w, nx = cx + NeighbourX[k], nz = cz + NeighbourZ[k];
                var next = (nz * w) + nx;
                if (Map.Contains(nx, nz) && ground[next] != 0 && ground[(cz * w) + nx] != 0 && ground[(nz * w) + cx] != 0 && came.TryAdd(next, c))
                {
                    queue.Enqueue(next);
                }
            }
        }

        return cells;
    }

    /// <summary>A2414: the area of the nearest walkable cell within the widest obstacle's reach (rings outward, fixed order); 0 = none.</summary>
    private int NearestArea(int[] areas, (int X, int Z) cell)
    {
        var w = Map.WidthCells;
        var reach = 1 + (int)Math.Ceiling((_widestObstacleM + BodyRadiusM) * 100 / CellSizeCm);
        for (var ring = 1; ring <= reach; ring++)
        {
            for (var dz = -ring; dz <= ring; dz++)
            {
                for (var dx = -ring; dx <= ring; dx++)
                {
                    if (Math.Max(Math.Abs(dx), Math.Abs(dz)) != ring)
                    {
                        continue;
                    }

                    int x = cell.X + dx, z = cell.Z + dz;
                    if (Map.Contains(x, z) && areas[(z * w) + x] is var a and not 0)
                    {
                        return a;
                    }
                }
            }
        }

        return 0;
    }

    // Whether the cell is an obstacle cell and one of its neighbours lies in the area.
    private bool Borders(int[] areas, (int X, int Z) cell, int area)
    {
        var w = Map.WidthCells;
        if (area == 0 || _obstacleAreasFor is not { } obstacles || !ReferenceEquals(areas, _obstacleAreas) || !obstacles[(cell.Z * w) + cell.X])
        {
            return false;
        }

        for (var k = 0; k < 8; k++)
        {
            int nx = cell.X + NeighbourX[k], nz = cell.Z + NeighbourZ[k];
            if (Map.Contains(nx, nz) && areas[(nz * w) + nx] == area)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The walkable area the cell (x, z) belongs to; 0 = it cannot be walked on or lies outside the map.
    /// Cells of one area can be reached from each other on foot (cheap, no search); obstacles count (A1813).
    /// </summary>
    public int AreaOf(int x, int z) => Map.Contains(x, z) ? Areas()[(z * Map.WidthCells) + x] : 0;

    /// <inheritdoc/>
    public double SpeedFactor(Position at)
    {
        if (CellOf(at) is not { } cell)
        {
            // A1393 PR2a: on a region its terrain's cost (no tides there yet).
            return RegionAt(at) is { } r && r.Region.Island.Map.Cell(r.X, r.Z).WalkCost is var walk
                ? (walk == MapCell.Blocked ? 0.25 : Math.Min(1.0, 1000.0 / Math.Max(1, walk)))
                : 1.0;
        }

        var cost = TideCosts() is { } costs ? costs[(cell.Z * Map.WidthCells) + cell.X] : Map.Cell(cell.X, cell.Z).WalkCost;
        return cost == MapCell.Blocked ? 0.25 : Math.Min(1.0, 1000.0 / Math.Max(1, cost));
    }

    /// <summary>
    /// A1498 (B2828): the nearest dry ground to a position within a distance - the position itself when its cell is dry
    /// land, else the centre of the nearest dry cell that can be walked on in the same walkable area (ties by cell). Shallow
    /// water belongs to the area of its banks, so the dry cell is one the walker can reach - never across deep water (review
    /// GW3 #507). Null when there is none within the distance, the position lies outside the map, or it stands on ground
    /// nobody can walk (area 0): then it sleeps where it stands, and no walk can fail and be tried again tick after tick.
    /// </summary>
    public Position? DryGroundNear(Position at, double withinM)
    {
        if (CellOf(at) is not { } here)
        {
            return RegionAt(at) is { } r ? RegionDryGroundNear(r.Region, (r.X, r.Z), at, withinM) : null;
        }

        if (Map.Cell(here.X, here.Z).Water == WaterKind.None)
        {
            return at;
        }

        var area = AreaOf(here.X, here.Z);
        if (area == 0)
        {
            return null;
        }

        var cells = (int)Math.Ceiling(withinM * 100 / CellSizeCm);
        Position? best = null;
        var bestDistance = double.MaxValue;
        for (var z = here.Z - cells; z <= here.Z + cells; z++)
        {
            for (var x = here.X - cells; x <= here.X + cells; x++)
            {
                if (!Map.Contains(x, z) || Map.Cell(x, z).Water != WaterKind.None || Map.Cell(x, z).WalkCost == MapCell.Blocked
                    || AreaOf(x, z) != area)
                {
                    continue;
                }

                // A3293: not where a tree or a rock stands - one sent there gets no further than in front of it, still on its wet
                // cell, and was sent there again: a baby lay awake for 32 hours (L12622, world 11).
                var centre = CentreOf(x, z);
                var distance = Math.Sqrt(((centre.X - at.X) * (centre.X - at.X)) + ((centre.Z - at.Z) * (centre.Z - at.Z)));
                if (distance <= withinM && distance < bestDistance && Clear(centre))
                {
                    best = centre;
                    bestDistance = distance;
                }
            }
        }

        return best;
    }

    /// <summary>
    /// A1836 (TL #28434 A): whether something solid (an obstacle of the catalog, not the place's own remains, not in a
    /// hand) lies on a growing place - its circle and the grown thing's would overlap.
    /// </summary>
    private bool Blocked(Occurrence place)
    {
        if (_objects is null || ObstacleRadiusCm.Count == 0)
        {
            return false;
        }

        var centre = CentreOf(place.X, place.Z);
        var own = ObstacleRadiusCm.GetValueOrDefault(place.TypeId);
        var remains = LeavesBehind.GetValueOrDefault(place.TypeId);
        var stage = GrowsThrough.TryGetValue(place.TypeId, out var through) ? through.Stage : null;
        foreach (var thing in _objects.All)
        {
            if (thing.TypeId == remains || thing.TypeId == stage || !ObstacleRadiusCm.TryGetValue(thing.TypeId, out var radius) || _objects.HeldBy(thing.Id) is not null)
            {
                continue;
            }

            var reach = (radius + own) / 100.0;
            var dx = thing.Position.X - centre.X;
            var dz = thing.Position.Z - centre.Z;
            if ((dx * dx) + (dz * dz) < reach * reach)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a place that went has grown back by the given ticks of growth (the nature takt, overuse included).</summary>
    private bool GrownBy(Occurrence place, long now, long ticks) =>
        Overuse is { } overuse && _bare.TryGetValue(FieldOf(place, overuse), out var bareSpans)
            ? GrownWithBare(place, place.GoneSinceTick!.Value, now, ticks, bareSpans, overuse)
            : Grown?.Invoke(place.TypeId, BiomeOfPlace(place), place.GoneSinceTick!.Value, now, ticks) ?? now - place.GoneSinceTick!.Value >= ticks;

    /// <summary>A2968: the biome of a place's cell (the growth of what animals leave behind follows them), or null off the map.</summary>
    // A place's cell is a world cell: on the start island or (A1393 PR2a) a reached region.
    private string? BiomeOfPlace(Occurrence place) => GridBiome(place.X, place.Z);

    // A1393 PR2a: DryGroundNear on a region's own grid - the same rule by its terrain areas.
    private Position? RegionDryGroundNear(RegionIsland region, (int X, int Z) here, Position at, double withinM)
    {
        var map = region.Island.Map;
        if (map.Cell(here.X, here.Z).Water == WaterKind.None)
        {
            return at;
        }

        var area = RegionAreaOf(region, here.X, here.Z);
        if (area == 0)
        {
            return null;
        }

        var areas = RegionAreas(region);
        var cells = (int)Math.Ceiling(withinM * 100 / CellSizeCm);
        Position? best = null;
        var bestDistance = double.MaxValue;
        for (var z = here.Z - cells; z <= here.Z + cells; z++)
        {
            for (var x = here.X - cells; x <= here.X + cells; x++)
            {
                if (!map.Contains(x, z) || map.Cell(x, z) is var cell && (cell.Water != WaterKind.None || cell.WalkCost == MapCell.Blocked)
                    || areas[(z * map.WidthCells) + x] != area)
                {
                    continue;
                }

                var centre = CentreOf(region.OffsetX + x, region.OffsetZ + z);
                var distance = Math.Sqrt(((centre.X - at.X) * (centre.X - at.X)) + ((centre.Z - at.Z) * (centre.Z - at.Z)));
                if (distance <= withinM && distance < bestDistance)
                {
                    best = centre;
                    bestDistance = distance;
                }
            }
        }

        return best;
    }

    /// <summary>A1380 (R14): the stage thing standing in the place's cell (the first by id), or null.</summary>
    private WorldObject? StageAt(Occurrence place, string stage) =>
        _objects?.All
            .Where(o => o.TypeId == stage && CellOf(o.Position) == (place.X, place.Z) && _objects.HeldBy(o.Id) is null)
            .OrderBy(o => o.Id, StringComparer.Ordinal)
            .FirstOrDefault();

    /// <summary>
    /// A1830: a thing that grows back where it was used up takes the place of what it left behind there (a tree its
    /// stump): the remains of its type (catalog leaves_behind) in its cell go, the first by id.
    /// </summary>
    private void ClearRemains(Occurrence place)
    {
        if (_objects is null || !LeavesBehind.TryGetValue(place.TypeId, out var remains))
        {
            return;
        }

        var left = _objects.All
            .Where(o => o.TypeId == remains && CellOf(o.Position) == (place.X, place.Z))
            .OrderBy(o => o.Id, StringComparer.Ordinal)
            .FirstOrDefault();
        if (left is not null)
        {
            _objects.Remove(left.Id);
        }
    }

    /// <summary>
    /// A1373 (D827 R15): free places for a building near a position, nearest first (cell centres; ties by cell): dry
    /// land that can be walked on, in the same walkable area as the position (reachable on foot), with no thing within
    /// the data's clearance, and at least min_spacing_m apart. At most the data's number; empty without the objects.
    /// </summary>
    public IReadOnlyList<Position> FreeSites(Position around, Contracts.BuildSite site)
    {
        ArgumentNullException.ThrowIfNull(site);
        if (_objects is null || CellOf(around) is not { } centre)
        {
            return [];
        }

        var area = AreaOf(centre.X, centre.Z);
        if (area == 0)
        {
            return [];
        }

        var cells = (int)Math.Ceiling(site.RadiusM * 100 / CellSizeCm);
        var candidates = new List<(double Distance, int Z, int X, Position At)>();
        for (var z = centre.Z - cells; z <= centre.Z + cells; z++)
        {
            for (var x = centre.X - cells; x <= centre.X + cells; x++)
            {
                if (!Map.Contains(x, z) || AreaOf(x, z) != area)
                {
                    continue;
                }

                var cell = Map.Cell(x, z);
                var at = CentreOf(x, z);
                var distance = Math.Sqrt(((at.X - around.X) * (at.X - around.X)) + ((at.Z - around.Z) * (at.Z - around.Z)));
                if (cell.Water != WaterKind.None || cell.WalkCost == MapCell.Blocked || distance > site.RadiusM)
                {
                    continue;
                }

                candidates.Add((distance, z, x, at));
            }
        }

        var chosen = new List<Position>();
        var near = new List<WorldObject>();
        foreach (var (_, _, _, at) in candidates.OrderBy(c => c.Distance).ThenBy(c => c.Z).ThenBy(c => c.X))
        {
            if (chosen.Any(p => ((p.X - at.X) * (p.X - at.X)) + ((p.Z - at.Z) * (p.Z - at.Z)) < site.MinSpacingM * site.MinSpacingM))
            {
                continue;
            }

            near.Clear();
            _objects.Within(at, site.ClearanceM, near);
            if (near.Count > 0)
            {
                continue;
            }

            chosen.Add(at);
            if (chosen.Count >= site.Candidates)
            {
                break;
            }
        }

        return chosen;
    }

    /// <summary>World position (metres, origin at the map corner) of the centre of cell (x, z).</summary>
    public Position CentreOf(int x, int z) => new((x + 0.5) * CellSizeCm / 100.0, (z + 0.5) * CellSizeCm / 100.0);

    /// <inheritdoc/>
    public void Advance(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (_objects is null)
        {
            return;
        }

        if (world.Tick % world.Calendar.Settings.TicksPerHour == 0)
        {
            Recover(world.Tick, world.Calendar.Settings.TicksPerHour);
            Sow(world);
        }

        for (var i = 0; i < _occurrences.Count; i++)
        {
            var place = _occurrences[i];
            if (place.GoneSinceTick is null)
            {
                // Eaten, or picked (held, AK1a): the place is empty and grows again; a picked fruit ages like any thing.
                if (!_objects.TryGet(place.ObjectId, out _) || _objects.HeldBy(place.ObjectId) is not null)
                {
                    _occurrences[i] = place with { GoneSinceTick = world.Tick };
                    Harvested(place, world.Tick, world.Calendar.Settings.TicksPerHour);
                    if (_growing.Remove(place.ObjectId) && _objects.TryGet(place.ObjectId, out _))
                    {
                        LeftPlace?.Invoke(place.ObjectId, world.Tick);
                    }
                }

                // D1105 H2: what hangs in a crown falls with the data's chance per day (checked each hour, stream
                // nature/fall); it lies on the ground then, ages, and the plant grows a new one.
                if (Hangs.TryGetValue(place.TypeId, out var hang) && hang.FallsPerDayPermille > 0 && _growing.Contains(place.ObjectId)
                    && world.Tick % world.Calendar.Settings.TicksPerHour == 0
                    && world.Random.Get("nature/fall").NextInt(0, 24_000) < hang.FallsPerDayPermille)
                {
                    _occurrences[i] = place with { GoneSinceTick = world.Tick };
                    _growing.Remove(place.ObjectId);
                    LeftPlace?.Invoke(place.ObjectId, world.Tick);
                }

                // A3184 (GWTL #53674): once an hour, like recovering and sowing - a thing whose plant is gone (the reed
                // picked up, the tree felled, the bush used up) falls from its place like a fruit from the crown: it lies
                // loose, ages and can be found; nothing vanishes. No draw: the check reads only the objects.
                if (world.Tick % world.Calendar.Settings.TicksPerHour == 0 && _growing.Contains(place.ObjectId)
                    && PlantRules.ContainsKey(place.TypeId) && !HasPlant(place.TypeId, place.X, place.Z))
                {
                    _occurrences[i] = _occurrences[i] with { GoneSinceTick = world.Tick };
                    _growing.Remove(place.ObjectId);
                    LeftPlace?.Invoke(place.ObjectId, world.Tick);
                }

                continue;
            }

            var regrow = _regrowTicks[place.TypeId];
            if (!GrownBy(place, world.Tick, regrow))
            {
                // A1380 (R14): part of the way it stands as its stage (a young tree), the remains (a stump) beside it.
                if (GrowsThrough.TryGetValue(place.TypeId, out var through)
                    && GrownBy(place, world.Tick, Math.Max(1, regrow * through.AtPermille / 1000))
                    && StageAt(place, through.Stage) is null && !Blocked(place))
                {
                    _objects.Spawn(through.Stage, CentreOf(place.X, place.Z));
                }

                continue;
            }

            {
                // A1836 (TL #28434 A): it waits while something solid lies on its place (a felled trunk), and grows
                // in the first tick after that is gone.
                if (Blocked(place))
                {
                    continue;
                }

                // A3184: a fruit grows only at its plant - without one in reach its place waits, and grows in the first
                // tick a plant stands there again (the bush grown back).
                if (!HasPlant(place.TypeId, place.X, place.Z))
                {
                    continue;
                }

                ClearRemains(place);
                if (GrowsThrough.TryGetValue(place.TypeId, out var stage) && StageAt(place, stage.Stage) is { } young)
                {
                    _objects.Remove(young.Id);
                }

                var grown = _objects.Spawn(place.TypeId, CentreOf(place.X, place.Z));
                _occurrences[i] = place with { ObjectId = grown.Id, GoneSinceTick = null };
                _growing.Remove(place.ObjectId);
                _growing.Add(grown.Id);
            }
        }
    }

    // The sown places of an hour, added after the walk over the places.
    private readonly List<Occurrence> _sown = [];

    /// <summary>
    /// Once an hour (A1380 N2b, R15): every grown place of a spreading type sows with its chance per day (stream
    /// nature/sow) into one of the eight neighbouring field cells, at a cell drawn within it - if that cell's biome
    /// lists the type, nothing blocks it, no place lies there yet, the field cell is not bare and holds fewer than the
    /// data's places of the type. The new place starts empty and grows like any other (saved with the places).
    /// </summary>
    private void Sow(World world)
    {
        if (Spreads.Count == 0 || Overuse is not { } o)
        {
            return;
        }

        var fieldCells = Math.Max(1, (int)Math.Round(o.CellM * 100.0 / CellSizeCm));
        HashSet<(int X, int Z)>? taken = null;
        Dictionary<(string Type, int X, int Z), int>? perField = null;
        foreach (var place in _occurrences)
        {
            if (place.GoneSinceTick is not null || !Spreads.TryGetValue(place.TypeId, out var spread) || spread.ChancePerDayPermille <= 0
                || world.Random.Get("nature/sow").NextInt(0, 24_000) >= spread.ChancePerDayPermille)
            {
                continue;
            }

            var random = world.Random.Get("nature/sow");
            var (fx, fz) = FieldOf(place, o);
            var direction = random.NextInt(0, 8);
            (fx, fz) = (fx + NeighbourX[direction], fz + NeighbourZ[direction]);
            var (x, z) = ((fx * fieldCells) + random.NextInt(0, fieldCells), (fz * fieldCells) + random.NextInt(0, fieldCells));
            if (GridCell(x, z) is not { } cell || cell.WalkCost == MapCell.Blocked || !spread.Biomes.Contains(cell.Biome) || !SameGrid(place, x, z)
                || BareAt(CentreOf(x, z)))
            {
                continue;
            }

            // Built once per hour, only when a seed is about to land.
            if (taken is null || perField is null)
            {
                taken = [];
                perField = [];
                foreach (var p in _occurrences.Concat(_sown))
                {
                    taken.Add((p.X, p.Z));
                    var f = FieldOf(p, o);
                    perField[(p.TypeId, f.X, f.Z)] = perField.GetValueOrDefault((p.TypeId, f.X, f.Z)) + 1;
                }
            }

            if (taken.Contains((x, z)) || perField.GetValueOrDefault((place.TypeId, fx, fz)) >= spread.MaxPerCell)
            {
                continue;
            }

            var sown = new Occurrence(string.Empty, place.TypeId, x, z, world.Tick);
            _sown.Add(sown);
            taken.Add((x, z));
            perField[(place.TypeId, fx, fz)] = perField.GetValueOrDefault((place.TypeId, fx, fz)) + 1;
        }

        _occurrences.AddRange(_sown);
        _sown.Clear();
    }

    // A1393 PR2a: a seed lands on the grid of the place it comes from (a region's biome indices are its own map's).
    private bool SameGrid(Occurrence place, int x, int z) =>
        Map.Contains(place.X, place.Z) ? Map.Contains(x, z) : _regions.Values.Any(r => r.Region.Contains(place.X, place.Z) && r.Region.Contains(x, z));

    private static readonly int[] NeighbourX = [1, 1, 0, -1, -1, -1, 0, 1];
    private static readonly int[] NeighbourZ = [0, 1, 1, 1, 0, -1, -1, -1];

    /// <inheritdoc/>
    public void WriteState(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        hasher.Write(Island.PresetId).Write(IslandHash).Write(_occurrences.Count);
        foreach (var place in _occurrences)
        {
            hasher.Write(place.ObjectId).Write(place.TypeId).Write(place.X).Write(place.Z).Write(place.GoneSinceTick ?? -1);
        }

        // A1393 (ADR-0010): the reached regions only once there is one (worlds without a crossing keep their hashes).
        if (_regions.Count > 0)
        {
            hasher.Write("regions").Write(_regions.Count);
            foreach (var reached in _regions.Values)
            {
                hasher.Write(reached.Region.Index).Write(reached.Region.OffsetX).Write(reached.Region.OffsetZ).Write(reached.Tick).Write(reached.Hash);
            }
        }

        // A1380 N2: overuse only while there is any (worlds without it keep their hashes).
        if (_harvests.Count > 0 || _bare.Count > 0)
        {
            hasher.Write("overuse");
            foreach (var cell in CaptureOveruse())
            {
                hasher.Write(cell.X).Write(cell.Z).Write(cell.Harvests.Count);
                foreach (var t in cell.Harvests)
                {
                    hasher.Write(t);
                }

                hasher.Write(cell.Bare.Count);
                foreach (var span in cell.Bare)
                {
                    hasher.Write(span.Start).Write(span.End ?? -1);
                }
            }
        }
    }
}
