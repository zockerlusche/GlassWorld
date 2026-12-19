using GlassWorld.Contracts;
using GlassWorld.Simulation.Map;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.Random;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Nature;

/// <summary>One single animal: its cell, a small place within it (thousandths of a cell from the centre), when it was born and how long it lives.</summary>
/// <param name="Id">Id (cre-000001, in order of appearing).</param>
/// <param name="Species">Species of the stock it represents.</param>
/// <param name="X">Cell, east.</param>
/// <param name="Z">Cell, south.</param>
/// <param name="OffsetX">Place within the cell, thousandths of a cell from its centre (east).</param>
/// <param name="OffsetZ">Place within the cell, thousandths of a cell from its centre (south).</param>
/// <param name="BornTick">Tick of its birth (before it appeared: it appears grown up).</param>
/// <param name="LifespanTicks">Age in ticks at which it goes again.</param>
/// <param name="Fleeing">Whether it moved away from an inhabitant on its last step.</param>
public sealed record Creature(string Id, string Species, int X, int Z, int OffsetX, int OffsetZ, long BornTick, long LifespanTicks, bool Fleeing);

/// <summary>A2805: an inhabitant feels a sensation after an animal pushed it, until a tick.</summary>
/// <param name="InhabitantId">Who was pushed.</param>
/// <param name="Sensation">What it feels.</param>
/// <param name="UntilTick">Until this tick (exclusive).</param>
public sealed record CreatureContactFelt(string InhabitantId, string Sensation, long UntilTick);

/// <summary>The single animals as saved (A3091).</summary>
/// <param name="Creatures">The animals in id order.</param>
/// <param name="NextNumber">Number of the next animal to appear.</param>
/// <param name="Felt">A2805: what the pushed inhabitants still feel (null in saves from before).</param>
public sealed record CreatureState(IReadOnlyList<Creature> Creatures, long NextNumber, IReadOnlyList<CreatureContactFelt>? Felt = null);

/// <summary>Someone who sees: an inhabitant's place and how far it sees there.</summary>
/// <param name="At">Where it stands.</param>
/// <param name="SightM">How far it sees, in metres.</param>
/// <param name="Id">Its id (for what it feels after a push; empty in tests that only watch).</param>
/// <param name="Asleep">Whether it sleeps (an animal may leave a sleeper alone, contact.skips_sleepers).</param>
public readonly record struct Watcher(Position At, double SightM, string Id = "", bool Asleep = false);

/// <summary>
/// A3091 (TH138, B2536, concept D4421): single animals in the core as the visible representatives of the stock
/// (<see cref="AnimalStockSystem"/>) near the inhabitants. The stock stays the truth - an animal neither adds to nor takes
/// from it. Every <c>spawn_every_ticks</c> the animals that are too old, too many for the stock or too far from every
/// inhabitant go - only while no inhabitant sees them - and new ones appear up to floor(stock x representatives / 1000)
/// per species and biome, max_near_inhabitant per inhabitant and max_total, in a cell of the species' biomes beyond
/// every inhabitant's sight. There is no birth or death event and nothing is left behind (B2536). Between, each animal
/// takes a step every wander_every_ticks (staggered by its number): away from the nearest inhabitant when it is closer
/// than shy_cm, otherwise it stays (stay_permille) or moves to a neighbour cell of its biomes - cell steps, no path
/// search. Behaviour comes from these data properties only, not from a script per animal. Animals are no things: only an
/// action whose vocabulary entry has target creature (feed, A2806) may aim at one - never eating, picking up, combining
/// or using (no hunting, B2481). One random stream (the system's name), animals in id order:
/// the same seed and log give the same animals.
/// </summary>
public sealed class CreatureSystem : IWorldSystem, IOptionalWorldState
{
    private const int OffsetRange = 300;
    private const int SpawnTries = 12;

    private readonly NatureCreatures _data;
    private readonly WorldMap _map;
    private readonly double _cellM;
    private readonly long _ticksPerDay;
    private readonly Func<string, string, long> _stockOf;
    private readonly Func<IReadOnlyList<Watcher>> _watchers;
    private readonly Dictionary<string, CreatureSpecies> _species;
    private readonly Dictionary<string, string[]> _biomes;
    private readonly HashSet<string> _sensations;
    private readonly List<Creature> _creatures = [];
    private readonly SortedDictionary<string, CreatureContactFelt> _felt = new(StringComparer.Ordinal);
    private readonly double _bucketM;
    private readonly Dictionary<(int X, int Z), List<int>> _buckets = [];
    private bool _bucketsStale = true;
    private IReadOnlyList<Watcher>? _seenTick;
    private long _seenAt = -1;

    /// <summary>Sets up the single animals of the data.</summary>
    /// <param name="data">content/nature/creatures.json.</param>
    /// <param name="biomesOf">Biomes on this island per species of the stock (only these are used).</param>
    /// <param name="stockOf">Stock of a species in a biome in whole animals.</param>
    /// <param name="map">The island's cells.</param>
    /// <param name="cellSizeCm">Edge of a cell in centimetres.</param>
    /// <param name="ticksPerDay">Ticks per game day.</param>
    /// <param name="watchers">The inhabitants as they see now (asked at most once per tick).</param>
    public CreatureSystem(
        NatureCreatures data,
        IReadOnlyDictionary<string, IReadOnlyList<string>> biomesOf,
        Func<string, string, long> stockOf,
        WorldMap map,
        int cellSizeCm,
        long ticksPerDay,
        Func<IReadOnlyList<Watcher>> watchers)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(biomesOf);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(cellSizeCm);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ticksPerDay);
        _data = data;
        _map = map;
        _cellM = cellSizeCm / 100.0;
        _ticksPerDay = ticksPerDay;
        _stockOf = stockOf ?? throw new ArgumentNullException(nameof(stockOf));
        _watchers = watchers ?? throw new ArgumentNullException(nameof(watchers));
        _species = data.Species.ToDictionary(s => s.Id, StringComparer.Ordinal);
        _biomes = data.Species.ToDictionary(
            s => s.Id,
            s => biomesOf.TryGetValue(s.Id, out var list) ? list.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray() : [],
            StringComparer.Ordinal);
        _sensations = data.Species.SelectMany(s => s.Felt ?? []).Select(f => f.Sensation).ToHashSet(StringComparer.Ordinal);
        _bucketM = Math.Max(1.0, data.Species.SelectMany(s => s.Felt ?? []).Select(f => f.RadiusCm / 100.0).DefaultIfEmpty(1.0).Max());
    }

    /// <inheritdoc/>
    public string Name => "creatures";

    /// <inheritdoc/>
    public bool HasState => _creatures.Count > 0 || NextNumber > 1 || _felt.Count > 0;

    /// <summary>Ticks per game hour (for the contact chance per hour); 60 unless the host sets the calendar's.</summary>
    public int TicksPerHour { get; init; } = 60;

    /// <summary>A2805: reports an animal's push (the inhabitants' event stream; the body's complaints may take it up).</summary>
    public Action<Inhabitants.WorldEvent>? Pushed { get; set; }

    /// <summary>A2805: whether an inhabitant still feels a sensation after a push, at a tick.</summary>
    public bool FeelsAfterContact(string inhabitantId, string sensation, long tick) =>
        _felt.TryGetValue(inhabitantId, out var felt) && felt.UntilTick > tick && string.Equals(felt.Sensation, sensation, StringComparison.Ordinal);

    /// <summary>Number of the next animal to appear.</summary>
    public long NextNumber { get; private set; } = 1;

    /// <summary>The animals now, in id order.</summary>
    public IReadOnlyList<Creature> All => _creatures;

    /// <summary>A2806: the animal with this id, or null when it is gone (binary search: the list is in id order).</summary>
    public Creature? Find(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        int lo = 0, hi = _creatures.Count - 1;
        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) / 2);
            var order = string.CompareOrdinal(_creatures[mid].Id, id);
            if (order == 0)
            {
                return _creatures[mid];
            }

            if (order < 0)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return null;
    }

    /// <summary>Where an animal is, in metres.</summary>
    public Position PositionOf(Creature creature)
    {
        ArgumentNullException.ThrowIfNull(creature);
        return new Position(
            (creature.X + 0.5 + (creature.OffsetX / 1000.0)) * _cellM,
            (creature.Z + 0.5 + (creature.OffsetZ / 1000.0)) * _cellM);
    }

    /// <summary>How old an animal is at a tick, in ticks.</summary>
    public static long AgeTicks(Creature creature, long tick)
    {
        ArgumentNullException.ThrowIfNull(creature);
        return tick - creature.BornTick;
    }

    /// <summary>
    /// Whether a sensation of the data is felt at a place: an animal whose species names it is within its radius.
    /// Unknown sensations: false (fast, nothing is searched). Only the animals in the 3 x 3 squares (as wide as the largest
    /// felt radius) around the place are looked at (review GW1 #51085: 100 inhabitants ask every tick).
    /// </summary>
    public bool Feels(Position at, string sensation)
    {
        if (!_sensations.Contains(sensation) || _creatures.Count == 0)
        {
            return false;
        }

        if (_bucketsStale)
        {
            Bucket();
        }

        var (bx, bz) = BucketOf(at);
        for (var dz = -1; dz <= 1; dz++)
        {
            for (var dx = -1; dx <= 1; dx++)
            {
                if (!_buckets.TryGetValue((bx + dx, bz + dz), out var indices))
                {
                    continue;
                }

                foreach (var i in indices)
                {
                    var creature = _creatures[i];
                    foreach (var felt in _species[creature.Species].Felt ?? [])
                    {
                        if (string.Equals(felt.Sensation, sensation, StringComparison.Ordinal)
                            && Distance(PositionOf(creature), at) <= felt.RadiusCm / 100.0)
                        {
                            return true;
                        }
                    }
                }
            }
        }

        return false;
    }

    private (int X, int Z) BucketOf(Position at) => ((int)Math.Floor(at.X / _bucketM), (int)Math.Floor(at.Z / _bucketM));

    private void Bucket()
    {
        foreach (var list in _buckets.Values)
        {
            list.Clear();
        }

        for (var i = 0; i < _creatures.Count; i++)
        {
            var key = BucketOf(PositionOf(_creatures[i]));
            if (!_buckets.TryGetValue(key, out var list))
            {
                _buckets[key] = list = [];
            }

            list.Add(i);
        }

        _bucketsStale = false;
    }

    /// <inheritdoc/>
    public void Advance(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (_species.Count == 0)
        {
            return;
        }

        var random = world.Random.Get(Name);
        _bucketsStale = true;
        if (world.Tick % _data.SpawnEveryTicks == 0)
        {
            var watchers = Watchers(world.Tick);
            Leave(world.Tick, watchers);
            Appear(world.Tick, watchers, random);
        }

        for (var i = 0; i < _creatures.Count; i++)
        {
            var creature = _creatures[i];
            var species = _species[creature.Species];
            if ((world.Tick + Number(creature)) % species.WanderEveryTicks == 0)
            {
                _creatures[i] = Step(creature, species, Watchers(world.Tick), random);
            }
        }

        Contact(world.Tick, random);
    }

    /// <summary>
    /// A2805: an animal with contact data may push an inhabitant closer than within_cm - per tick the hourly chance spread
    /// over the hour's ticks, the same for everybody (youth protection: never stronger for a child). It reports the event
    /// and the inhabitant feels the sensation for felt_minutes. Animals in id order, inhabitants in the order given.
    /// </summary>
    private void Contact(long tick, Pcg32 random)
    {
        foreach (var gone in _felt.Where(f => f.Value.UntilTick <= tick).Select(f => f.Key).ToList())
        {
            _felt.Remove(gone);
        }

        foreach (var creature in _creatures)
        {
            if (_species[creature.Species].Contact is not { } contact || contact.ChancePerHourPermille <= 0)
            {
                continue;
            }

            var at = PositionOf(creature);
            foreach (var watcher in Watchers(tick))
            {
                // A sleeper is left alone unless the data say otherwise (GWTL #51128: neither pushed nor woken).
                if (watcher.Id.Length == 0 || (watcher.Asleep && contact.SkipsSleepers != false) || Distance(at, watcher.At) > contact.WithinCm / 100.0)
                {
                    continue;
                }

                if (random.NextInt(0, 1000 * Math.Max(1, TicksPerHour)) < contact.ChancePerHourPermille)
                {
                    _felt[watcher.Id] = new CreatureContactFelt(watcher.Id, contact.Sensation, tick + Math.Max(1, (long)contact.FeltMinutes * TicksPerHour / 60));
                    Pushed?.Invoke(new Inhabitants.WorldEvent(contact.Event, tick, watcher.Id, null, creature.Id) { TargetType = creature.Species });
                }
            }
        }
    }

    /// <inheritdoc/>
    public void WriteState(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        hasher.Write(NextNumber).Write(_creatures.Count);
        foreach (var c in _creatures)
        {
            hasher.Write(c.Id).Write(c.Species).Write(c.X).Write(c.Z).Write(c.OffsetX).Write(c.OffsetZ)
                .Write(c.BornTick).Write(c.LifespanTicks).Write(c.Fleeing);
        }

        // A2805: what the pushed still feel - only when anyone does (the hash of worlds without pushes stays).
        if (_felt.Count > 0)
        {
            hasher.Write(_felt.Count);
            foreach (var f in _felt.Values)
            {
                hasher.Write(f.InhabitantId).Write(f.Sensation).Write(f.UntilTick);
            }
        }
    }

    /// <summary>The state to save.</summary>
    public CreatureState Capture() => new([.. _creatures], NextNumber, _felt.Count > 0 ? [.. _felt.Values] : null);

    /// <summary>Takes a saved state; animals of species no longer in the data, or off the map, are left out.</summary>
    public void Restore(CreatureState? state)
    {
        if (state is null)
        {
            return;
        }

        _creatures.Clear();
        _creatures.AddRange(state.Creatures
            .Where(c => _species.ContainsKey(c.Species) && _map.Contains(c.X, c.Z))
            .OrderBy(c => c.Id, StringComparer.Ordinal));
        NextNumber = Math.Max(1, state.NextNumber);
        _felt.Clear();
        foreach (var f in state.Felt ?? [])
        {
            _felt[f.InhabitantId] = f;
        }

        _seenAt = -1;
        _bucketsStale = true;
    }

    private IReadOnlyList<Watcher> Watchers(long tick)
    {
        if (_seenAt != tick || _seenTick is null)
        {
            _seenTick = _watchers();
            _seenAt = tick;
        }

        return _seenTick;
    }

    /// <summary>Animals too old, too many for the stock or too far from everybody go - only while nobody sees them.</summary>
    private void Leave(long tick, IReadOnlyList<Watcher> watchers)
    {
        // Too many for the stock: the youngest ids go first (the newest representatives), per species and biome.
        var over = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in _creatures.GroupBy(c => (c.Species, Biome: _map.BiomeAt(c.X, c.Z))))
        {
            var allowed = Allowed(_species[group.Key.Species], group.Key.Biome);
            foreach (var extra in group.OrderByDescending(c => c.Id, StringComparer.Ordinal).Take(Math.Max(0, group.Count() - allowed)))
            {
                over.Add(extra.Id);
            }
        }

        _creatures.RemoveAll(c =>
        {
            var at = PositionOf(c);
            var species = _species[c.Species];
            var goes = AgeTicks(c, tick) >= c.LifespanTicks || over.Contains(c.Id) || Nearest(at, watchers) > species.AppearWithinCm / 100.0;
            return goes && !Seen(at, watchers);
        });
    }

    /// <summary>New animals up to the limits, beyond every inhabitant's sight - at most one group per species and biome.</summary>
    private void Appear(long tick, IReadOnlyList<Watcher> watchers, Pcg32 random)
    {
        if (watchers.Count == 0)
        {
            return;
        }

        foreach (var species in _data.Species)
        {
            foreach (var biome in _biomes[species.Id])
            {
                if (_creatures.Count >= _data.MaxTotal)
                {
                    return;
                }

                var room = Allowed(species, biome) - _creatures.Count(c => c.Species == species.Id && _map.BiomeAt(c.X, c.Z) == biome);
                if (room <= 0)
                {
                    continue;
                }

                var watcher = watchers[random.NextInt(0, watchers.Count)];
                var near = _creatures.Count(c => c.Species == species.Id && Distance(PositionOf(c), watcher.At) <= species.AppearWithinCm / 100.0);
                room = Math.Min(room, Math.Min(species.MaxNearInhabitant - near, _data.MaxTotal - _creatures.Count));
                if (room <= 0 || FindCell(species, biome, watcher, watchers, random) is not { } cell)
                {
                    continue;
                }

                // Every member is checked where it really stands (its cell and its place within it, review GW1 #51085):
                // one that someone would see is not added - its number and draws are spent all the same (deterministic).
                // The group stays in the biome of its first cell.
                var size = Math.Min(room, random.NextInt(species.Group.Min, Math.Max(species.Group.Min, species.Group.Max) + 1));
                for (var n = 0; n < size; n++)
                {
                    var at = n == 0 ? cell : Neighbour(species, cell, random, biome) ?? cell;
                    var born = Born(species, at, tick, random);
                    if (!Seen(PositionOf(born), watchers))
                    {
                        _creatures.Add(born);
                    }
                }
            }
        }
    }

    private Creature Born(CreatureSpecies species, (int X, int Z) cell, long tick, Pcg32 random)
    {
        var ageDays = random.NextInt(species.AgeDays.Min, Math.Max(species.AgeDays.Min, species.AgeDays.Max) + 1);
        var lifeDays = random.NextInt(species.LifespanDays.Min, Math.Max(species.LifespanDays.Min, species.LifespanDays.Max) + 1);
        var lifespan = Math.Max(lifeDays, ageDays + 1) * _ticksPerDay;
        var id = $"cre-{NextNumber++:000000}";
        return new Creature(id, species.Id, cell.X, cell.Z, Offset(random), Offset(random), tick - (ageDays * _ticksPerDay), lifespan, false);
    }

    /// <summary>A cell of the biome in the ring between sight and appear_within_cm around the watcher, seen by nobody.</summary>
    private (int X, int Z)? FindCell(CreatureSpecies species, string biome, Watcher watcher, IReadOnlyList<Watcher> watchers, Pcg32 random)
    {
        // Whole cells around the watcher's cell, a cell outside the ring drawn again (no sine or cosine in the core, ADR-0002).
        var outer = species.AppearWithinCm / 100.0;
        var reach = Math.Max(1, (int)(outer / _cellM));
        var cx = (int)Math.Floor(watcher.At.X / _cellM);
        var cz = (int)Math.Floor(watcher.At.Z / _cellM);
        for (var i = 0; i < SpawnTries; i++)
        {
            var x = cx + random.NextInt(-reach, reach + 1);
            var z = cz + random.NextInt(-reach, reach + 1);
            var centre = Centre(x, z);
            if (Distance(centre, watcher.At) <= outer && Fits(species, x, z) && _map.BiomeAt(x, z) == biome && !Seen(centre, watchers))
            {
                return (x, z);
            }
        }

        return null;
    }

    private Creature Step(Creature creature, CreatureSpecies species, IReadOnlyList<Watcher> watchers, Pcg32 random)
    {
        var at = PositionOf(creature);
        var nearest = NearestWatcher(at, watchers);
        if (species.ShyCm > 0 && nearest is { } from && Distance(at, from.At) < species.ShyCm / 100.0)
        {
            var cell = (creature.X, creature.Z);
            for (var s = 0; s < species.FleeCellsPerStep; s++)
            {
                if (Farthest(species, cell, from.At) is not { } next)
                {
                    break;
                }

                cell = next;
            }

            return creature with { X = cell.X, Z = cell.Z, OffsetX = Offset(random), OffsetZ = Offset(random), Fleeing = true };
        }

        if (random.NextInt(0, 1000) < species.StayPermille || Neighbour(species, (creature.X, creature.Z), random) is not { } to)
        {
            return creature.Fleeing ? creature with { Fleeing = false } : creature;
        }

        return creature with { X = to.X, Z = to.Z, OffsetX = Offset(random), OffsetZ = Offset(random), Fleeing = false };
    }

    /// <summary>The neighbour cell (of the species' biomes) farthest from a place, if it is farther than staying.</summary>
    private (int X, int Z)? Farthest(CreatureSpecies species, (int X, int Z) cell, Position from)
    {
        (int X, int Z)? best = null;
        var bestDistance = Distance(Centre(cell.X, cell.Z), from);
        foreach (var (dx, dz) in FlowDirections.All)
        {
            var (x, z) = (cell.X + dx, cell.Z + dz);
            if (FitsHere(species, x, z))
            {
                var d = Distance(Centre(x, z), from);
                if (d > bestDistance)
                {
                    (best, bestDistance) = ((x, z), d);
                }
            }
        }

        return best;
    }

    /// <summary>A random neighbour cell of the species' biomes (only of <paramref name="biome"/> when given), or null.</summary>
    private (int X, int Z)? Neighbour(CreatureSpecies species, (int X, int Z) cell, Pcg32 random, string? biome = null)
    {
        Span<int> fits = stackalloc int[8];
        var count = 0;
        for (var d = 0; d < FlowDirections.All.Count; d++)
        {
            var (dx, dz) = FlowDirections.All[d];
            if (FitsHere(species, cell.X + dx, cell.Z + dz) && (biome is null || _map.BiomeAt(cell.X + dx, cell.Z + dz) == biome))
            {
                fits[count++] = d;
            }
        }

        if (count == 0)
        {
            return null;
        }

        var (sx, sz) = FlowDirections.All[fits[random.NextInt(0, count)]];
        return (cell.X + sx, cell.Z + sz);
    }

    /// <summary>A cell the species can stand on: on the map, not blocked, dry unless it swims.</summary>
    private bool Fits(CreatureSpecies species, int x, int z)
    {
        if (!_map.Contains(x, z))
        {
            return false;
        }

        var cell = _map.Cell(x, z);
        return cell.WalkCost != MapCell.Blocked && (species.Swims == true || cell.Water == WaterKind.None);
    }

    /// <summary>A cell the species can stand on and that belongs to one of its biomes on this island.</summary>
    private bool FitsHere(CreatureSpecies species, int x, int z) =>
        Fits(species, x, z) && Array.IndexOf(_biomes[species.Id], _map.BiomeAt(x, z)) >= 0;

    private int Allowed(CreatureSpecies species, string biome) =>
        Array.IndexOf(_biomes[species.Id], biome) < 0 ? 0 : (int)Math.Min(int.MaxValue, _stockOf(species.Id, biome) * species.RepresentativesPerAnimalPermille / 1000);

    private Position Centre(int x, int z) => new((x + 0.5) * _cellM, (z + 0.5) * _cellM);

    private static int Offset(Pcg32 random) => random.NextInt(-OffsetRange, OffsetRange + 1);

    private static long Number(Creature creature) => long.Parse(creature.Id.AsSpan(4), System.Globalization.CultureInfo.InvariantCulture);

    private static bool Seen(Position at, IReadOnlyList<Watcher> watchers)
    {
        foreach (var w in watchers)
        {
            if (Distance(at, w.At) <= w.SightM)
            {
                return true;
            }
        }

        return false;
    }

    private static double Nearest(Position at, IReadOnlyList<Watcher> watchers) =>
        NearestWatcher(at, watchers) is { } w ? Distance(at, w.At) : double.PositiveInfinity;

    private static Watcher? NearestWatcher(Position at, IReadOnlyList<Watcher> watchers)
    {
        Watcher? best = null;
        var bestDistance = double.PositiveInfinity;
        foreach (var w in watchers)
        {
            var d = Distance(at, w.At);
            if (d < bestDistance)
            {
                (best, bestDistance) = (w, d);
            }
        }

        return best;
    }

    private static double Distance(Position a, Position b)
    {
        var dx = a.X - b.X;
        var dz = a.Z - b.Z;
        return Math.Sqrt((dx * dx) + (dz * dz));
    }
}
