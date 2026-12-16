using GlassWorld.Contracts;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Nature;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Objects;

/// <summary>A burning thing as saved: it goes out at <paramref name="Until"/> unless rain puts it out first.</summary>
/// <param name="Id">Object id.</param>
/// <param name="Until">Tick at which it has burnt down.</param>
/// <param name="Caught">Whether it took hold from a fire near it (B5 R46) rather than being made (review GW2 #398).</param>
/// <param name="Since">When it was lit or kindled again (B2736 course); null in older saves = fully kindled.</param>
public sealed record BurningThing(string Id, long Until, bool Caught = false, long? Since = null);

/// <summary>
/// B2687 K3 (spec Bogen 30 R7, A1379 part): fire as a thing of the world. Every thing whose type has
/// <c>params.burn_minutes</c> (fire, a spark) burns from the tick it is first seen in the world and is gone
/// when the time is up; precipitation where it lies puts it out at once. A type with
/// <c>params.heat_tenth_c</c>/<c>heat_radius_cm</c> warms the air around it, falling off linearly to nothing
/// at the radius (R4: what the inhabitants feel). All numbers come from the type data; the code knows no
/// fire by name. Deterministic: objects in id order, whole ticks.
/// B5-10 (R45-R47, D1084; data <c>content/fire/settings.json</c>): a thing stays wet for the drying hours of the
/// air temperature after the last rain on the island (a pure function of the nature takt, no state); wet things
/// neither catch fire nor feed one. A warm burning thing takes hold of dry things with the fuel property near it
/// by a chance that falls off with the distance and grows with the wind (stream <c>fire</c>), capped per check
/// and on the island; a fire that burnt down leaves its remains (ash). Nothing harms an inhabitant (B2472).
/// </summary>
public sealed class FireSystem : IWorldSystem, IOptionalWorldState
{
    private readonly ObjectCatalog _content;
    private readonly WorldObjects _objects;
    private readonly Func<string, string?> _rootOf;
    private readonly int _ticksPerHour;
    private readonly SortedDictionary<string, long> _until = new(StringComparer.Ordinal);

    // B2736: when each burning thing was lit or kindled again (its kindling rises from then).
    private readonly SortedDictionary<string, long> _since = new(StringComparer.Ordinal);
    private long _now;

    // Burning things that took hold from a fire near them (B5 R46) - only they make a big fire (review GW2 #398).
    private readonly SortedSet<string> _caught = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ObjectParams?> _params = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (int HeatTenthC, int RadiusCm)?> _heat = new(StringComparer.Ordinal);
    private FireSettings? _settings;

    /// <summary>Creates the system.</summary>
    /// <param name="content">The content catalog (type params).</param>
    /// <param name="objects">The world's things.</param>
    /// <param name="rootOf">The type a changed thing was made from (K2 variants), or null; its params count.</param>
    /// <param name="ticksPerHour">Ticks per game hour.</param>
    public FireSystem(ObjectCatalog content, WorldObjects objects, Func<string, string?> rootOf, int ticksPerHour)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(rootOf);
        _content = content;
        _objects = objects;
        _rootOf = rootOf;
        _ticksPerHour = ticksPerHour;
    }

    /// <summary>Event: a fire burnt down (A1379; vocabulary event).</summary>
    public const string BurnedOut = "burned_out";

    /// <summary>Event: rain put a fire out (A1379; vocabulary event).</summary>
    public const string PutOut = "put_out";

    /// <summary>Told when a burning thing ends: the thing (already gone from the world) and how (burnt down / put out).</summary>
    public Action<World, WorldObject, string>? Ended { get; set; }

    /// <summary>The air at a place (precipitation puts fires out); null = no weather, fires only burn down.</summary>
    public Func<World, Position, Air?>? AirAt { get; init; }

    /// <summary>
    /// Drying, spreading and remains (B5-10); null = fires only burn down or go out (as before). Setting it forgets the heat
    /// known per type (review GWTL #678: the heat defaults by property come from here).
    /// </summary>
    public FireSettings? Settings
    {
        get => _settings;
        set
        {
            _settings = value;
            _heat.Clear();
        }
    }

    /// <summary>The nature takt: how long the island has been dry (R51); null = things are wet only while it rains.</summary>
    public NatureSystem? Nature { get; init; }

    /// <summary>Wind 0..1 at a tick (the weather); null = calm.</summary>
    public Func<long, double>? WindAt { get; init; }

    /// <summary>Told when a thing caught fire: the thing (already gone from the world) and the fire it became.</summary>
    public Action<World, WorldObject, WorldObject>? Caught { get; set; }

    /// <summary>Event: a thing caught fire from a fire near it (B5 R46; vocabulary event).</summary>
    public const string CaughtFire = "caught_fire";

    /// <inheritdoc/>
    public string Name => "fire";

    /// <inheritdoc/>
    public bool HasState => _until.Count > 0;

    /// <summary>The burning things in id order with the tick they burn down.</summary>
    public IEnumerable<KeyValuePair<string, long>> Burning => _until;

    /// <inheritdoc/>
    public void Advance(World world)
    {
        ArgumentNullException.ThrowIfNull(world);

        // New burning things start now (made by combining, or there from the start).
        foreach (var ofType in _objects.ByType)
        {
            if (ParamsOf(ofType.TypeId)?.BurnMinutes is not { } minutes || ofType.Objects.Count == 0)
            {
                continue;
            }

            var ticks = Math.Max(1L, (long)minutes * _ticksPerHour / 60);
            foreach (var thing in ofType.Objects)
            {
                if (_until.TryAdd(thing.Id, world.Tick + ticks))
                {
                    _since[thing.Id] = world.Tick;
                }
            }
        }

        _now = world.Tick;

        // A1382 (TL #28525): lightning in a dry thunderstorm - before the early end, it lights the first fire.
        if (Settings?.Lightning is { } lightning)
        {
            Lightning(world, lightning);
        }

        if (_until.Count == 0)
        {
            return;
        }

        List<string>? done = null;
        foreach (var (id, until) in _until)
        {
            if (!_objects.TryGet(id, out var thing))
            {
                (done ??= []).Add(id);
                continue;
            }

            // B2736: with a course, the embers glow on after the fuel is used up; then it has burnt down.
            var burnt = world.Tick >= until + Ticks(Settings?.Course?.EmbersMinutes ?? 0);
            if (burnt || AirAt?.Invoke(world, thing.Position) is { Precipitation: true })
            {
                _objects.Remove(id);
                (done ??= []).Add(id);
                if (burnt && Settings?.Remains?.FirstOrDefault(r => string.Equals(r.Burnt, thing.TypeId, StringComparison.Ordinal)) is { } remains)
                {
                    _objects.Spawn(remains.Left, thing.Position);
                }

                Ended?.Invoke(world, thing, burnt ? BurnedOut : PutOut);
            }
        }

        foreach (var id in done ?? [])
        {
            _until.Remove(id);
            _since.Remove(id);
            _caught.Remove(id);
        }

        if (Settings?.Spread is { } spread)
        {
            TakeHold(world, spread);
        }
    }

    /// <summary>
    /// Whether a thing at a place is wet (B5 R45): while it rains there, and for the drying hours of the air
    /// temperature after the last rain on the island. Without drying data or weather nothing is wet.
    /// </summary>
    public bool IsWet(World world, Position at)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (Settings is not { } data || AirAt?.Invoke(world, at) is not { } air)
        {
            return false;
        }

        if (air.Precipitation)
        {
            return true;
        }

        if (Nature?.InfluencesSince(world.Tick, world.Tick).DryTakts is not { } dryTakts)
        {
            return false;
        }

        var band = data.Drying.FirstOrDefault(b => b.BelowTenthC is not { } below || air.TemperatureTenthC < below);
        return band is not null && dryTakts * Nature.TaktTicks < (long)band.Hours * _ticksPerHour;
    }

    /// <summary>B5 R45: whether a thing lacks the fuel property right now because it is wet (it does not burn in a combination either).</summary>
    public bool Lacks(World world, WorldObject thing, string property)
    {
        ArgumentNullException.ThrowIfNull(thing);
        return Settings is { } data && string.Equals(property, data.FuelProperty, StringComparison.Ordinal) && IsWet(world, thing.Position);
    }

    /// <summary>
    /// B5 R47: whether a sensation of the fire data is felt at a place - at least min_burning burning things
    /// within its radius (a campfire alone is not a big fire). Unknown sensations: false.
    /// </summary>
    public bool Feels(Position at, string sensation)
    {
        if (Settings?.Felt is not { Count: > 0 } felt || felt.FirstOrDefault(f => string.Equals(f.Sensation, sensation, StringComparison.Ordinal)) is not { } rule)
        {
            return false;
        }

        var radius = rule.RadiusCm / 100.0;
        var count = 0;
        foreach (var id in rule.CaughtOnly == true ? _caught : (IEnumerable<string>)_until.Keys)
        {
            if (_objects.TryGet(id, out var burning))
            {
                var dx = burning.Position.X - at.X;
                var dz = burning.Position.Z - at.Z;
                if ((dx * dx) + (dz * dz) <= radius * radius && ++count >= rule.MinBurning)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>A1382: the main weather now (lightning comes in a dry thunderstorm); null = no weather.</summary>
    public Func<string?>? WeatherNow { get; init; }

    /// <summary>
    /// A1382 (R24, TL #28525 A): at each full hour of a weather of the data (a dry thunderstorm - no rain, so the fire
    /// can take hold) lightning strikes with the data's chance: one dry burnable thing at least the data's height
    /// (its shade height: a tree), not in a hand and not burning, chosen by the stream fire/lightning, becomes a fire
    /// as if the fire had spread to it (seen as caught_fire). Not while the most burning things burn already.
    /// </summary>
    private void Lightning(World world, FireLightning lightning)
    {
        if (world.Tick % _ticksPerHour != 0 || WeatherNow?.Invoke() is not { } now || !lightning.Weather.Contains(now)
            || (Settings?.Spread is { } spread && _until.Count >= spread.MaxBurning))
        {
            return;
        }

        var rng = world.Random.Get("fire/lightning");
        if (rng.NextInt(0, 1000) >= lightning.PerHourPermille)
        {
            return;
        }

        var tall = _objects.All
            .Where(o => IsFuel(o.TypeId) && (ParamsOf(o.TypeId)?.ShadeHeightCm ?? 0) >= lightning.MinHeightCm && !_until.ContainsKey(o.Id)
                && _objects.HeldBy(o.Id) is null && !Spared(o.TypeId) && !IsWet(world, o.Position))
            .OrderBy(o => o.Id, StringComparer.Ordinal)
            .ToList();
        if (tall.Count == 0)
        {
            return;
        }

        var thing = tall[rng.NextInt(0, tall.Count)];
        _objects.Remove(thing.Id);
        var fire = _objects.Spawn(lightning.Becomes, thing.Position);
        var minutes = ParamsOf(fire.TypeId)?.BurnMinutes ?? 0;
        _until[fire.Id] = world.Tick + Math.Max(1L, (long)minutes * _ticksPerHour / 60);
        _since[fire.Id] = world.Tick;
        _caught.Add(fire.Id);
        Caught?.Invoke(world, thing, fire);
    }

    /// <summary>A1382 (review GW1 #591): what the spreading fire spares (spread.spares, e.g. what was built) lightning spares too.</summary>
    private bool Spared(string typeId) =>
        Settings?.Spread?.Spares is { Count: > 0 } spares && _objects.Catalog.Contains(typeId) && spares.Any(p => _objects.Catalog.TrueProperties(typeId).Contains(p));

    /// <summary>Whether a thing feeds a fire and can catch one: its type has the fuel property (TRUE properties).</summary>
    private bool IsFuel(string typeId) =>
        Settings is { } data && _objects.Catalog.Contains(typeId) && _objects.Catalog.TrueProperties(typeId).Contains(data.FuelProperty);

    /// <summary>
    /// B5 R46: each warm burning thing (heat radius) may set dry fuel near it alight; the chance falls off
    /// linearly to nothing at the radius and grows with the wind; at most max_new per check, none while
    /// max_burning things burn. Candidates in id order, one draw each from the stream <c>fire</c>.
    /// </summary>
    private void TakeHold(World world, FireSpread spread)
    {
        var every = Math.Max(1L, (long)spread.EveryMinutes * _ticksPerHour / 60);
        if (world.Tick % every != 0 || _until.Count == 0 || _until.Count >= spread.MaxBurning || spread.MaxNew <= 0)
        {
            return;
        }

        var sources = new List<WorldObject>();
        foreach (var id in _until.Keys)
        {
            if (_objects.TryGet(id, out var burning) && ParamsOf(burning.TypeId) is { HeatRadiusCm: > 0 })
            {
                sources.Add(burning);
            }
        }

        if (sources.Count == 0)
        {
            return;
        }

        var radius = spread.RadiusCm / 100.0;
        var near = new List<WorldObject>();
        var closest = new SortedDictionary<string, (WorldObject Thing, long Potency)>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            near.Clear();
            _objects.Within(source.Position, radius, near);
            foreach (var thing in near)
            {
                if (_until.ContainsKey(thing.Id) || !IsFuel(thing.TypeId)
                    || (spread.Spares is { Count: > 0 } spares && _objects.Catalog.TrueProperties(thing.TypeId).Overlaps(spares)))
                {
                    // Built things wait for the damage by quality (review GW1 #396, A1382 S2).
                    continue;
                }

                var dx = thing.Position.X - source.Position.X;
                var dz = thing.Position.Z - source.Position.Z;
                var distance = Math.Sqrt((dx * dx) + (dz * dz));
                if (distance >= radius)
                {
                    continue;
                }

                // How strongly this fire reaches the thing: its strength (B2736) times what is left of the reach.
                var restCm = Math.Max(0L, spread.RadiusCm - (long)Math.Round(distance * 100));
                var potency = StrengthPermille(source.Id) * restCm / spread.RadiusCm;
                if (!closest.TryGetValue(thing.Id, out var known) || potency > known.Potency)
                {
                    closest[thing.Id] = (thing, potency);
                }
            }
        }

        if (closest.Count == 0)
        {
            return;
        }

        var windPermille = (long)Math.Round(Math.Clamp(WindAt?.Invoke(world.Tick) ?? 0, 0, 1) * 1000);
        var rng = world.Random.Get("fire");
        var lit = 0;
        foreach (var (thing, potency) in closest.Values)
        {
            if (lit >= spread.MaxNew || _until.Count >= spread.MaxBurning)
            {
                break;
            }

            if (IsWet(world, thing.Position))
            {
                continue;
            }

            var chance = (long)spread.ChancePermille * potency / 1000 * (1000 + (windPermille * spread.WindPermille / 1000)) / 1000;
            if (rng.NextInt(0, 1000) >= chance)
            {
                continue;
            }

            _objects.Remove(thing.Id);
            var fire = _objects.Spawn(spread.Becomes, thing.Position);
            var minutes = ParamsOf(fire.TypeId)?.BurnMinutes ?? 0;
            _until[fire.Id] = world.Tick + Math.Max(1L, (long)minutes * _ticksPerHour / 60);
            _since[fire.Id] = world.Tick;
            _caught.Add(fire.Id);
            lit++;
            Caught?.Invoke(world, thing, fire);
        }
    }

    /// <summary>
    /// B2736: how strong a burning thing is now, in permille: it rises from the embers' strength while it kindles,
    /// burns full, fades down to the embers' strength in the last minutes of its fuel and glows as embers after.
    /// Without a course (or a thing not yet burning) 1000. For the look (flame size) and the light (B5-13).
    /// </summary>
    public int StrengthPermille(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (Settings?.Course is not { } course || !_until.TryGetValue(id, out var until))
        {
            return 1000;
        }

        if (_now >= until)
        {
            return course.EmbersPermille;
        }

        var strength = 1000L;
        var kindle = Ticks(course.KindleMinutes);
        var age = _now - _since.GetValueOrDefault(id, long.MinValue / 2);
        if (kindle > 0 && age < kindle)
        {
            strength = Math.Min(strength, course.EmbersPermille + ((1000L - course.EmbersPermille) * Math.Max(0, age) / kindle));
        }

        var fade = Ticks(course.FadeMinutes);
        var rest = until - _now;
        if (fade > 0 && rest < fade)
        {
            strength = Math.Min(strength, course.EmbersPermille + ((1000L - course.EmbersPermille) * rest / fade));
        }

        return (int)strength;
    }

    /// <summary>B2736: whether a burning thing lies as embers now (its fuel used up, no flame).</summary>
    public bool IsEmbers(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return Settings?.Course is not null && _until.TryGetValue(id, out var until) && _now >= until;
    }

    /// <summary>
    /// The warmth the things around a place add to the air there, in tenths of a degree: each heat source
    /// gives its <c>heat_tenth_c</c> at its own place, falling off linearly to nothing at <c>heat_radius_cm</c>.
    /// </summary>
    public int HeatAt(Position at)
    {
        var total = 0.0;
        foreach (var ofType in _objects.ByType)
        {
            if (ofType.Objects.Count == 0 || HeatOf(ofType.TypeId) is not (var heat, var radiusCm) || radiusCm <= 0)
            {
                continue;
            }

            var radius = radiusCm / 100.0;
            foreach (var thing in ofType.Objects)
            {
                var dx = thing.Position.X - at.X;
                var dz = thing.Position.Z - at.Z;
                var distance = Math.Sqrt((dx * dx) + (dz * dz));
                if (distance < radius)
                {
                    total += heat * (1.0 - (distance / radius)) * StrengthPermille(thing.Id) / 1000.0;
                }
            }
        }

        return (int)Math.Round(total, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// A1689 (B5 R44): the light the things around a place give there, in permille - each type with light_radius_cm and
    /// light_permille gives its light at its own place, falling off linearly to nothing at its radius, by how strongly it burns.
    /// </summary>
    public int LightAt(Position at)
    {
        var total = 0.0;
        foreach (var ofType in _objects.ByType)
        {
            if (ofType.Objects.Count == 0 || ParamsOf(ofType.TypeId) is not { LightPermille: { } light, LightRadiusCm: { } radiusCm } || radiusCm <= 0)
            {
                continue;
            }

            var radius = radiusCm / 100.0;
            foreach (var thing in ofType.Objects)
            {
                var dx = thing.Position.X - at.X;
                var dz = thing.Position.Z - at.Z;
                var distance = Math.Sqrt((dx * dx) + (dz * dz));
                if (distance < radius)
                {
                    total += light * (1.0 - (distance / radius)) * StrengthPermille(thing.Id) / 1000.0;
                }
            }
        }

        return (int)Math.Round(total, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// B5 R37: each thing that warms a place and by how much, in tenths of a degree (the parts of
    /// <see cref="HeatAt"/>), in id order.
    /// </summary>
    public IEnumerable<(WorldObject Thing, int TenthC)> HeatFrom(Position at)
    {
        var parts = new List<(WorldObject, int)>();
        foreach (var ofType in _objects.ByType)
        {
            if (ofType.Objects.Count == 0 || HeatOf(ofType.TypeId) is not (var heat, var radiusCm) || radiusCm <= 0)
            {
                continue;
            }

            var radius = radiusCm / 100.0;
            foreach (var thing in ofType.Objects)
            {
                var dx = thing.Position.X - at.X;
                var dz = thing.Position.Z - at.Z;
                var distance = Math.Sqrt((dx * dx) + (dz * dz));
                if (distance < radius)
                {
                    parts.Add((thing, (int)Math.Round(heat * (1.0 - (distance / radius)) * StrengthPermille(thing.Id) / 1000.0, MidpointRounding.AwayFromZero)));
                }
            }
        }

        return parts.OrderBy(p => p.Item1.Id, StringComparer.Ordinal);
    }

    /// <summary>The heat level a burning thing gives for processing (B2700): position of its type's heat_level in <paramref name="levels"/>, or null.</summary>
    public int? HeatLevelOf(WorldObject thing, IReadOnlyList<string> levels)
    {
        ArgumentNullException.ThrowIfNull(thing);
        ArgumentNullException.ThrowIfNull(levels);
        if (!_until.ContainsKey(thing.Id) || ParamsOf(thing.TypeId)?.HeatLevel is not { } typeLevel)
        {
            return null;
        }

        // B2736: embers still give their heat level (cooking, kindling again), not the flame's.
        var embers = IsEmbers(thing.Id);
        var level = embers && Settings?.Course is { } course ? course.EmbersHeatLevel : typeLevel;
        var at = IndexOf(levels, level);
        if (!embers && HeatRaise is { Count: > 0 } raises)
        {
            // A1579 (B4b K6): an enclosing hollow near the fire makes it an oven, air drawn through it a furnace (data).
            foreach (var raise in raises)
            {
                if (IndexOf(levels, raise.RaisesTo) is { } raised && (at is null || raised > at) && HasNear(thing, raise))
                {
                    at = raised;
                }
            }
        }

        return at;
    }

    /// <summary>A1579: the heat raises of the process data (an oven, a furnace by properties); null = none.</summary>
    public IReadOnlyList<Contracts.HeatRaise>? HeatRaise { get; init; }

    private readonly List<WorldObject> _raiseNear = [];

    private static int? IndexOf(IReadOnlyList<string> levels, string level)
    {
        for (var i = 0; i < levels.Count; i++)
        {
            if (string.Equals(levels[i], level, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>Whether things within the raise's reach of a burning thing have all its properties together (the thing itself not counted).</summary>
    private bool HasNear(WorldObject fire, Contracts.HeatRaise raise)
    {
        _raiseNear.Clear();
        _objects.Within(fire.Position, raise.ReachM, _raiseNear);
        foreach (var property in raise.PropertiesNear)
        {
            var found = false;
            foreach (var near in _raiseNear)
            {
                if (near.Id != fire.Id && _objects.Catalog.Contains(near.TypeId) && _objects.Catalog.HasProperty(near.TypeId, property))
                {
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The highest heat level of burning things within <paramref name="reachM"/> of a place (B2700), or null.</summary>
    public int? HeatLevelNear(Position at, double reachM, IReadOnlyList<string> levels)
    {
        int? best = null;
        foreach (var id in _until.Keys)
        {
            if (_objects.TryGet(id, out var thing) && HeatLevelOf(thing, levels) is { } level)
            {
                var dx = thing.Position.X - at.X;
                var dz = thing.Position.Z - at.Z;
                if ((dx * dx) + (dz * dz) <= reachM * reachM)
                {
                    best = Math.Max(best ?? level, level);
                }
            }
        }

        return best;
    }

    /// <summary>Whether the thing is burning now and its type takes fuel (A1379).</summary>
    public bool TakesFuel(WorldObject thing)
    {
        ArgumentNullException.ThrowIfNull(thing);
        return _until.ContainsKey(thing.Id) && ParamsOf(thing.TypeId)?.TakesFuel == true;
    }

    /// <summary>
    /// Fuel put into a burning thing (A1379): when the fire takes fuel and the partner is fuel, the partner is
    /// used up and the fire burns its fuel_minutes longer, at most burn_max_minutes from now. Returns whether
    /// it burns longer now; anything else changes nothing (offered by reach, not by truth).
    /// </summary>
    public bool Feed(World world, string fireId, string fuelId)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (!_until.TryGetValue(fireId, out var until) || !_objects.TryGet(fireId, out var fire) || !_objects.TryGet(fuelId, out var fuel)
            || ParamsOf(fire.TypeId) is not { TakesFuel: true } fireParams || ParamsOf(fuel.TypeId)?.FuelMinutes is not { } minutes
            || IsWet(world, fuel.Position))
        {
            // B5 R45: wet fuel does not burn.
            return false;
        }

        // B2736: fuel on embers kindles the fire again - from now, rising through its kindling.
        var embers = Settings?.Course is not null && world.Tick >= until;
        var longer = (embers ? world.Tick : until) + ((long)minutes * _ticksPerHour / 60);
        if (fireParams.BurnMaxMinutes is { } most)
        {
            longer = Math.Min(longer, world.Tick + ((long)most * _ticksPerHour / 60));
        }

        if (longer <= until)
        {
            // Already at its most (review GW1 #355): the fuel stays where it is.
            return false;
        }

        _objects.Remove(fuelId);
        _until[fireId] = longer;
        if (embers)
        {
            _since[fireId] = world.Tick;
        }

        return true;
    }

    /// <inheritdoc/>
    public void WriteState(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        hasher.Write(_until.Count);
        foreach (var (id, until) in _until)
        {
            hasher.Write(id).Write(until);
        }

        // B2736: when each was lit counts only where fires have a course (other worlds' hashes stay as they were).
        if (Settings?.Course is not null)
        {
            foreach (var (id, since) in _since)
            {
                hasher.Write(id).Write(since);
            }
        }

        // Only worlds where fire took hold carry the mark (hashes of other worlds stay as they were).
        if (_caught.Count > 0)
        {
            hasher.Write("caught").Write(_caught.Count);
            foreach (var id in _caught)
            {
                hasher.Write(id);
            }
        }
    }

    /// <summary>The burning things for a save game.</summary>
    public IReadOnlyList<BurningThing> Capture() =>
        [.. _until.Select(b => new BurningThing(b.Key, b.Value, _caught.Contains(b.Key), _since.TryGetValue(b.Key, out var since) ? since : null))];

    /// <summary>
    /// Restores the burning things of a save game (review GW3 #423): the strength reads the tick of the last step at
    /// once - a world steps its systems at a tick and counts on after, so a save at <paramref name="tick"/> last
    /// stepped at the tick before.
    /// </summary>
    public void Restore(IReadOnlyList<BurningThing>? burning, long tick)
    {
        _now = Math.Max(0, tick - 1);
        foreach (var thing in burning ?? [])
        {
            _until[thing.Id] = thing.Until;
            if (thing.Since is { } since)
            {
                _since[thing.Id] = since;
            }

            if (thing.Caught)
            {
                _caught.Add(thing.Id);
            }
        }
    }

    /// <summary>Game minutes as ticks.</summary>
    private long Ticks(int minutes) => (long)minutes * _ticksPerHour / 60;

    /// <summary>
    /// A3045 (D898 R4): the heat of a type and its reach - its own (through the root of a changed thing), else the data's
    /// default for the first of its TRUE properties that has one (an invented hot thing, a heated stone); null = no heat.
    /// </summary>
    private (int HeatTenthC, int RadiusCm)? HeatOf(string typeId)
    {
        if (_heat.TryGetValue(typeId, out var known))
        {
            return known;
        }

        (int, int)? heat = ParamsOf(typeId) is { HeatTenthC: { } own, HeatRadiusCm: { } ownRadius }
            ? (own, ownRadius)
            : Settings?.HeatByProperty is { Count: > 0 } defaults && _objects.Catalog.Contains(typeId)
                && defaults.FirstOrDefault(d => _objects.Catalog.TrueProperties(typeId).Contains(d.Property)) is { } byProperty
                ? (byProperty.HeatTenthC, byProperty.HeatRadiusCm)
                : null;
        _heat[typeId] = heat;
        return heat;
    }

    /// <summary>The params of a type, through the root of a changed thing; null for types without any (inventions).</summary>
    private ObjectParams? ParamsOf(string typeId)
    {
        if (_params.TryGetValue(typeId, out var known))
        {
            return known;
        }

        var source = _content.Contains(typeId) ? typeId : _rootOf(typeId);
        var found = source is not null && _content.Contains(source) ? _content.Params(source) : null;
        _params[typeId] = found;
        return found;
    }
}
