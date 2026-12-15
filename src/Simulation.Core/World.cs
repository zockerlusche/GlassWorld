using GlassWorld.Simulation.Random;
using GlassWorld.Simulation.State;
using GlassWorld.Simulation.Time;

namespace GlassWorld.Simulation;

/// <summary>Kind of world-time boundary reached by a tick.</summary>
public enum TimeBoundary
{
    /// <summary>A new game hour started.</summary>
    Hour,

    /// <summary>A new game day started (autosave and night work hook on).</summary>
    Day,

    /// <summary>A new season started.</summary>
    Season,

    /// <summary>A new world year started.</summary>
    Year,
}

/// <summary>A system that advances part of the world by one tick.</summary>
public interface IWorldSystem
{
    /// <summary>Stable name; also the prefix of the system's random streams.</summary>
    string Name { get; }

    /// <summary>Advances the system by exactly one tick.</summary>
    void Advance(World world);

    /// <summary>Writes the system's state into the hash in a canonical order.</summary>
    void WriteState(StateHasher hasher);
}

/// <summary>
/// A system whose state may be empty. While <see cref="HasState"/> is false the world hash leaves the
/// system out, so adding a system does not change the hash of worlds that never use it (golden hashes).
/// </summary>
public interface IOptionalWorldState
{
    /// <summary>True once the system holds any state.</summary>
    bool HasState { get; }
}

/// <summary>
/// Watches the parts of a step from outside (measurement only, e.g. the perf command of the headless
/// runner): the world says when a part begins and ends. The parts of a step are its systems, by
/// <see cref="IWorldSystem.Name"/>, and <see cref="World.BoundariesPart"/>; a system may name parts of its
/// own work as <c>system/part</c>, which begin and end inside the system's part (and inside each other).
/// The core itself reads no clock (ADR-0002); a probe must not change the world.
/// </summary>
public interface IStepProbe
{
    /// <summary>A part of the step begins.</summary>
    void Enter(string part);

    /// <summary>The part that began last ends.</summary>
    void Leave(string part);
}

/// <summary>
/// The simulation world: fixed tick, world time, seeded random streams and a state hash. Systems run in
/// the order they were registered (an explicit list, no reflection). No Godot, no wall clock (ADR-0002).
/// </summary>
public sealed class World
{
    private readonly List<IWorldSystem> _systems = [];

    /// <summary>Creates a new world at tick 0.</summary>
    public World(ulong seed, WorldCalendar calendar)
        : this(seed, calendar, 0, new RandomStreams(seed))
    {
    }

    private World(ulong seed, WorldCalendar calendar, long tick, RandomStreams streams)
    {
        Seed = seed;
        Calendar = calendar;
        Tick = tick;
        Random = streams;
    }

    /// <summary>World seed.</summary>
    public ulong Seed { get; }

    /// <summary>Ticks since the founding of the world.</summary>
    public long Tick { get; private set; }

    /// <summary>World calendar.</summary>
    public WorldCalendar Calendar { get; }

    /// <summary>Current world time.</summary>
    public WorldTime Now => Calendar.At(Tick);

    /// <summary>Named random streams.</summary>
    public RandomStreams Random { get; }

    /// <summary>Raised after a tick when it crossed world-time boundaries (in order hour, day, season, year).</summary>
    public event Action<World, TimeBoundary>? BoundaryReached;

    /// <summary>Part name a probe hears for the listeners of <see cref="BoundaryReached"/> (autosave, night work).</summary>
    public const string BoundariesPart = "boundaries";

    /// <summary>Watches the parts of every step (measurement); null = nobody. Not part of the world state.</summary>
    public IStepProbe? Probe { get; set; }

    /// <summary>The names of the systems in the order they run.</summary>
    public IReadOnlyList<string> SystemNames => [.. _systems.Select(s => s.Name)];

    /// <summary>Registers a system; systems run in registration order.</summary>
    public World Add(IWorldSystem system)
    {
        ArgumentNullException.ThrowIfNull(system);
        if (_systems.Any(s => s.Name == system.Name))
        {
            throw new InvalidOperationException($"System '{system.Name}' is already registered.");
        }

        _systems.Add(system);
        return this;
    }

    /// <summary>Restores a world at a tick with given stream states (save games).</summary>
    public static World Restore(ulong seed, WorldCalendar calendar, long tick, IEnumerable<KeyValuePair<string, PcgState>> streams)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tick);
        return new World(seed, calendar, tick, RandomStreams.Restore(seed, streams));
    }

    /// <summary>Advances the world by exactly one tick.</summary>
    public void Step()
    {
        var probe = Probe;
        foreach (var system in _systems)
        {
            probe?.Enter(system.Name);
            system.Advance(this);
            probe?.Leave(system.Name);
        }

        var before = Now;
        Tick++;
        var after = Now;
        probe?.Enter(BoundariesPart);
        if (after.Hour != before.Hour || after.Day != before.Day)
        {
            BoundaryReached?.Invoke(this, TimeBoundary.Hour);
        }

        if (after.Day != before.Day)
        {
            BoundaryReached?.Invoke(this, TimeBoundary.Day);
        }

        if (after.SeasonIndex != before.SeasonIndex || after.Year != before.Year)
        {
            BoundaryReached?.Invoke(this, TimeBoundary.Season);
        }

        if (after.Year != before.Year)
        {
            BoundaryReached?.Invoke(this, TimeBoundary.Year);
        }

        probe?.Leave(BoundariesPart);
    }

    /// <summary>Advances the world by <paramref name="ticks"/> ticks.</summary>
    public void Run(long ticks)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ticks);
        for (var i = 0L; i < ticks; i++)
        {
            Step();
        }
    }

    /// <summary>Part name of the seed and tick in <see cref="StateHashes"/>.</summary>
    public const string WorldPart = "world";

    /// <summary>Part name of the random streams in <see cref="StateHashes"/>.</summary>
    public const string RandomPart = "random";

    /// <summary>SHA-256 over the complete world state (tick, seed, streams, systems).</summary>
    public string StateHash()
    {
        using var hasher = new StateHasher();
        WriteWorld(hasher);
        WriteRandom(hasher);
        foreach (var system in StatefulSystems())
        {
            WriteSystem(hasher, system);
        }

        return hasher.Finish();
    }

    /// <summary>
    /// A2843 (D3723 B10/B17): one hash per part of the state, in the order <see cref="StateHash"/> writes them - seed and
    /// tick (<see cref="WorldPart"/>), the random streams (<see cref="RandomPart"/>), then every system that has state,
    /// by its name. Each part is hashed with the same section and values as in <see cref="StateHash"/>, so when two
    /// worlds differ, the parts that differ name the system that broke.
    /// </summary>
    public IReadOnlyList<(string Part, string Hash)> StateHashes()
    {
        var parts = new List<(string Part, string Hash)> { (WorldPart, Hash(WriteWorld)), (RandomPart, Hash(WriteRandom)) };
        foreach (var system in StatefulSystems())
        {
            parts.Add((system.Name, Hash(h => WriteSystem(h, system))));
        }

        return parts;

        static string Hash(Action<StateHasher> write)
        {
            using var hasher = new StateHasher();
            write(hasher);
            return hasher.Finish();
        }
    }

    /// <summary>
    /// The parts whose hashes differ between two lists of <see cref="StateHashes"/> (also a part only one list has), in
    /// the order of <paramref name="expected"/>, then those only <paramref name="actual"/> has.
    /// </summary>
    public static IReadOnlyList<string> DifferentParts(IReadOnlyList<(string Part, string Hash)> expected, IReadOnlyList<(string Part, string Hash)> actual)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(actual);
        var theirs = actual.ToDictionary(p => p.Part, p => p.Hash, StringComparer.Ordinal);
        var ours = expected.Select(p => p.Part).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. expected.Where(p => !theirs.TryGetValue(p.Part, out var hash) || hash != p.Hash).Select(p => p.Part),
            .. actual.Where(p => !ours.Contains(p.Part)).Select(p => p.Part),
        ];
    }

    private IEnumerable<IWorldSystem> StatefulSystems() => _systems.Where(s => s is not IOptionalWorldState { HasState: false });

    private void WriteWorld(StateHasher hasher) => hasher.Section(WorldPart).Write(Seed).Write(Tick);

    private void WriteRandom(StateHasher hasher)
    {
        hasher.Section(RandomPart);
        var streams = Random.Snapshot();
        hasher.Write(streams.Count);
        foreach (var (name, state) in streams)
        {
            hasher.Write(name).Write(state.State).Write(state.Increment);
        }
    }

    private static void WriteSystem(StateHasher hasher, IWorldSystem system)
    {
        hasher.Section("system:" + system.Name);
        system.WriteState(hasher);
    }
}
