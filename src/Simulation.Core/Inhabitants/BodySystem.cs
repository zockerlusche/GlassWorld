using GlassWorld.Contracts;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Inhabitants;

/// <summary>How wet an inhabitant is, as saved: permille of fully wet.</summary>
/// <param name="Id">Inhabitant id.</param>
/// <param name="Permille">Wetness, 1..1000.</param>
public sealed record WetInhabitant(string Id, int Permille);

/// <summary>
/// B5-11 (spec Bogen 30 R29/R30, D1084; data <c>content/body/settings.json</c>): what the weather does to an
/// inhabitant's body beyond the air. Rain wets an inhabitant out in the open (not near a thing with the shelter
/// property); it dries by a table over the air temperature, faster in wind; being wet feels colder. The sun warms
/// under a clear sky where no tree's shade falls (shade_height_cm and crown_radius_cm toward the direction of the
/// sun table, without angle functions; derived, not state). No fear of water and no behaviour in the code: what an
/// inhabitant does about rain or sun stays with the decider (B2584). Deterministic: inhabitants in id order,
/// whole permille, rates spread over the hour without remainders.
/// </summary>
public sealed partial class BodySystem : IWorldSystem, IOptionalWorldState
{
    private readonly BodySettings _data;
    private readonly InhabitantsSystem _inhabitants;
    private readonly WorldObjects _objects;
    private readonly ObjectCatalog _content;
    private readonly int _ticksPerHour;
    private readonly SortedDictionary<string, int> _wet = new(StringComparer.Ordinal);
    private readonly long _tallestCm;
    private readonly long _widestCm;

    // Reused for the nearby things of one query (review GW1 #409: no list per tick).
    private readonly List<WorldObject> _near = [];

    /// <summary>Creates the system.</summary>
    public BodySystem(BodySettings data, InhabitantsSystem inhabitants, WorldObjects objects, ObjectCatalog content, int ticksPerHour)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(inhabitants);
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(content);
        _data = data;
        _inhabitants = inhabitants;
        _objects = objects;
        _content = content;
        _ticksPerHour = ticksPerHour;

        // D1105 H3b: a finished climb takes the climber up in the next body step.
        _inhabitants.Reported += OnReported;

        // What shelters where is remembered within a tick; a thing that comes, goes or changes makes it ask anew.
        _objects.Spawned += _ => _shelteredAt.Clear();
        _objects.Removed += _ => _shelteredAt.Clear();
        _objects.TypeChanged += (_, _) => _shelteredAt.Clear();

        // The tallest shade caster and the widest crown bound how far a shade can fall.
        var tallest = 0L;
        var widest = 0L;
        foreach (var typeId in content.TypeIds)
        {
            if (content.Params(typeId) is { ShadeHeightCm: { } height, CrownRadiusCm: { } crown })
            {
                tallest = Math.Max(tallest, height);
                widest = Math.Max(widest, crown);
            }
        }

        _tallestCm = tallest;
        _widestCm = widest;
    }

    /// <summary>The air at a place (precipitation wets, the temperature dries); null = no weather, nobody gets wet.</summary>
    public Func<World, Position, Air?>? AirAt { get; init; }

    /// <summary>Cloud cover 0..1000 now (less sun with clouds); null = clear sky.</summary>
    public Func<World, int>? CloudPermille { get; init; }

    /// <summary>Wind 0..1 at a tick (dries faster); null = calm.</summary>
    public Func<long, double>? WindAt { get; init; }

    /// <summary>A1793: whether a position stands in water (a map cell with water); null = nothing wets but rain.</summary>
    public Func<Position, bool>? InWater { get; init; }

    /// <summary>A1731: whether one can step from a place to another on foot (the map's walkable areas); null = always.</summary>
    public Func<Position, Position, bool>? Walkable { get; init; }

    /// <summary>A1731 (B2716 1): event - an inhabitant came too close to something hot and stepped back (target = the thing).</summary>
    public const string Flinched = "flinched";

    /// <summary>
    /// A1731 (B2716 1): the reflex of the data - closer than its radius to something that gives off heat, the inhabitant
    /// steps back at once to the data's distance (away from it, else the first walkable of eight directions), reports
    /// flinched, feels the data's fear and knows the thing is hot without waiting for the experience step. A walk on
    /// its way searches its route anew (the fire may be new on it). No AI, no injury shown.
    /// </summary>
    private void Reflex(World world, Inhabitant inhabitant)
    {
        // Review GW3 #573: a sleeper does not flinch in its sleep (a sleeping place by the fire keeps it warm).
        if (_data.Reflex is not { } reflex || HeatFrom is not { } heatFrom || _inhabitants.IsAsleep(inhabitant))
        {
            return;
        }

        var radius = reflex.RadiusCm / 100.0;
        foreach (var (thing, _) in heatFrom(inhabitant.Position))
        {
            // Review GW3 #573: the thing its own action is on (tending the fire, warming at it) is no surprise - it walked
            // there on purpose, and would flinch at every arrival and walk back again.
            if (string.Equals(inhabitant.Activity?.TargetId, thing.Id, StringComparison.Ordinal))
            {
                continue;
            }

            var (dx, dz) = (inhabitant.Position.X - thing.Position.X, inhabitant.Position.Z - thing.Position.Z);
            var distance = Math.Sqrt((dx * dx) + (dz * dz));
            if (distance >= radius)
            {
                continue;
            }

            var back = reflex.StepBackCm / 100.0;
            // Away from the thing as a unit vector, turned by an eighth each try (only + * and sqrt: the same on every platform).
            var (ux, uz) = distance < 1e-6 ? (1.0, 0.0) : (dx / distance, dz / distance);
            var eighth = Math.Sqrt(0.5);
            var stepped = false;
            for (var k = 0; k < 8 && !stepped; k++)
            {
                var to = new Position(thing.Position.X + (ux * back), thing.Position.Z + (uz * back));
                (ux, uz) = ((ux * eighth) - (uz * eighth), (ux * eighth) + (uz * eighth));
                if (Walkable?.Invoke(inhabitant.Position, to) ?? true)
                {
                    inhabitant.Position = to;
                    if (inhabitant.Activity is { Route: not null } walking)
                    {
                        inhabitant.Activity = walking with { Route = null };
                    }

                    stepped = true;
                }
            }

            // Review GW3 #573: with no way back there is no reflex at all - else it would flinch (and fear) every tick.
            if (!stepped)
            {
                return;
            }

            if (reflex.Fear is > 0 and var fear && inhabitant.Moods.TryGetValue("fear", out var now))
            {
                inhabitant.Moods["fear"] = Math.Min(1.0, now + fear);
            }

            _inhabitants.Experience(world.Tick, inhabitant, inhabitant.Activity?.Action, thing.TypeId, [reflex.Property ?? "hot"]);
            _inhabitants.Report(new WorldEvent(Flinched, world.Tick, inhabitant.Id, inhabitant.Activity?.Action, thing.Id) { TargetType = thing.TypeId, Detail = "heat" });
            return;
        }
    }

    /// <summary>B5 R37: the things that warm a place and by how much (the fire); null = none.</summary>
    public Func<Position, IEnumerable<(WorldObject Thing, int TenthC)>>? HeatFrom { get; init; }

    /// <inheritdoc/>
    public string Name => "body";

    /// <inheritdoc/>
    public bool HasState => _wet.Count > 0 || _up.Count > 0;

    /// <summary>How wet an inhabitant is, in permille of fully wet.</summary>
    public int WetPermille(string inhabitantId) => _wet.GetValueOrDefault(inhabitantId);

    /// <summary>
    /// What the body adds to the air an inhabitant feels, in tenths of a degree: the sun's warmth where no shade
    /// falls (less with clouds), minus the cooling of being wet, plus what a worn thing keeps warm when it truly has the
    /// data's property (K4, B2752: through the material, never through the function) - only while it is not warm already
    /// (the data's up_to, review GW1 #436).
    /// </summary>
    public int FeltTenthC(World world, Inhabitant inhabitant)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(inhabitant);
        // B5 R4: sun, wetness, wind (with shelter) and the warmth of others near; A1793: the still air under a shelter.
        var cool = (int)((long)_data.Wetness.CoolTenthC * WetPermille(inhabitant.Id) / 1000);
        var bare = SunTenthC(world, inhabitant.Position) - cool - WindTenthC(world, inhabitant.Position) + OthersWarmthTenthC(inhabitant)
            + StillAirTenthC(inhabitant.Position);
        var worn = _data.Worn is { } keeps && inhabitant.Worn is { } id && _objects.TryGet(id, out var thing) && _objects.Catalog.HasProperty(thing.TypeId, keeps.Property)
            && (keeps.UpToTenthC is not { } upTo || (AirAt?.Invoke(world, inhabitant.Position)?.TemperatureTenthC ?? 0) + bare < upTo)
            ? keeps.WarmTenthC
            : 0;
        return bare + worn;
    }

    /// <summary>A1793 (B2840): how much warmer it feels under a shelter, where the air stands still (tenths of a degree; 0 in the open).</summary>
    public int StillAirTenthC(Position at) => _data.Wetness.ShelterStillAirTenthC is > 0 and var still && Sheltered(at) ? still : 0;

    /// <summary>
    /// B5 R4: how much colder the wind makes it at a place, in tenths of a degree - its strength times the data's
    /// cooling, less by the best wind shelter near (things with wind_block_permille).
    /// </summary>
    public int WindTenthC(World world, Position at)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (_data.Wind is not { } wind || WindAt is null)
        {
            return 0;
        }

        var strength = (long)Math.Round(Math.Clamp(WindAt(world.Tick), 0, 1) * 1000);
        var block = 0;
        if (strength > 0 && wind.BlockRadiusCm > 0)
        {
            _near.Clear();
            _objects.Within(at, wind.BlockRadiusCm / 100.0, _near);
            foreach (var thing in _near)
            {
                if (_content.Contains(thing.TypeId) && _content.Params(thing.TypeId).WindBlockPermille is { } blocks)
                {
                    block = Math.Max(block, blocks);
                }
            }
        }

        return (int)((long)wind.CoolTenthC * strength / 1000 * (1000 - block) / 1000);
    }

    /// <summary>B5 R4: the body warmth of the other inhabitants near, in tenths of a degree (linear to nothing at the radius).</summary>
    public int OthersWarmthTenthC(Inhabitant inhabitant)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        if (_data.OthersWarmth is not { RadiusCm: > 0 } others)
        {
            return 0;
        }

        var radius = others.RadiusCm / 100.0;
        var total = 0.0;
        foreach (var other in _inhabitants.All)
        {
            if (ReferenceEquals(other, inhabitant))
            {
                continue;
            }

            var dx = other.Position.X - inhabitant.Position.X;
            var dz = other.Position.Z - inhabitant.Position.Z;
            var distance = Math.Sqrt((dx * dx) + (dz * dz));
            if (distance < radius)
            {
                total += others.TenthC * (1.0 - (distance / radius));
            }
        }

        return (int)Math.Round(total, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// The sun's warmth at a place now, in tenths of a degree: none at night, less with clouds and in shade by
    /// how much the caster covers in this season (TL #25357).
    /// </summary>
    public int SunTenthC(World world, Position at)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (SunNow(world) is not { } sun)
        {
            return 0;
        }

        var cloud = Math.Clamp(CloudPermille?.Invoke(world) ?? 0, 0, 1000);
        var shade = ShadePermille(at, sun, world.Now.SeasonId);
        return (int)((long)_data.Sun.WarmTenthC * (1000 - cloud) * (1000 - shade) / 1_000_000);
    }

    /// <summary>Whether a tree's shade falls on a place now (R29); at night nothing is in the sun anyway.</summary>
    public bool InShade(World world, Position at)
    {
        ArgumentNullException.ThrowIfNull(world);
        return SunNow(world) is not { } sun || ShadePermille(at, sun, world.Now.SeasonId) > 0;
    }

    /// <summary>How much a shade caster of a type covers in a season (data cover; not listed = fully).</summary>
    public int CoverOf(string typeId, string season)
    {
        ArgumentNullException.ThrowIfNull(typeId);
        var cover = _data.Cover?.FirstOrDefault(c => string.Equals(c.Type, typeId, StringComparison.Ordinal));
        return cover?.Seasons.FirstOrDefault(s => string.Equals(s.Season, season, StringComparison.Ordinal))?.Permille ?? 1000;
    }

    /// <inheritdoc/>
    public void Advance(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        _shelteredAt.Clear();
        if (AirAt is null)
        {
            return;
        }

        foreach (var inhabitant in _inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal))
        {
            Reflex(world, inhabitant);
            if (AirAt(world, inhabitant.Position) is not { } air)
            {
                continue;
            }

            var wet = _wet.GetValueOrDefault(inhabitant.Id);
            if (_data.Wetness.InWaterPerHour is > 0 && InWater?.Invoke(inhabitant.Position) == true)
            {
                // A1793 (Marcel 15a): wading through a stream or standing in the sea wets - no roof keeps that off.
                wet = Math.Min(1000, wet + Step(world.Tick, _data.Wetness.InWaterPerHour.Value));
            }
            else if (air.Precipitation && !Sheltered(inhabitant.Position))
            {
                // Under a crown less rain comes through, by how much the tree covers now (GW1 #409, TL #25357).
                var crown = CrownPermille(inhabitant.Position, world.Now.SeasonId);
                wet = Math.Min(1000, wet + Step(world.Tick, (long)_data.Wetness.RainPerHour * (1000 - crown) / 1000));
            }
            else if (wet > 0)
            {
                var band = _data.Wetness.Drying.FirstOrDefault(b => b.BelowTenthC is not { } below || air.TemperatureTenthC < below);
                var perHour = (long)(band?.PerHour ?? 0);
                var wind = (long)Math.Round(Math.Clamp(WindAt?.Invoke(world.Tick) ?? 0, 0, 1) * 1000);
                perHour += perHour * wind * _data.Wetness.WindDryingPermille / 1_000_000;
                wet = Math.Max(0, wet - Step(world.Tick, perHour));
            }

            if (wet > 0)
            {
                _wet[inhabitant.Id] = wet;
            }
            else
            {
                _wet.Remove(inhabitant.Id);
            }
        }

        TakeIn(world);
        Climb(world);
    }

    /// <summary>
    /// B5 R37: every few minutes each inhabitant takes in what it feels near things - a thing that warms it
    /// enough, a thing that keeps it dry in the rain - as a belief about the thing's true property (source
    /// experienced, the same path as finding out by eating). Only what was felt near what; no rule what to do.
    /// </summary>
    private void TakeIn(World world)
    {
        var every = Math.Max(1L, (long)(_data.ExperienceEveryMinutes ?? 10) * _ticksPerHour / 60);
        if (world.Tick % every != 0)
        {
            return;
        }

        var experiences = _data.Experiences ?? [];
        foreach (var inhabitant in _inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal))
        {
            RememberHowItFelt(world, inhabitant);
            var action = inhabitant.Activity?.Action;
            foreach (var experience in experiences)
            {
                if (experience.Felt == BodyExperienceFelt.Warmth && HeatFrom is { } heatFrom)
                {
                    foreach (var (thing, tenth) in heatFrom(inhabitant.Position))
                    {
                        if (tenth >= (experience.MinTenthC ?? 0))
                        {
                            _inhabitants.Experience(world.Tick, inhabitant, action, thing.TypeId, [experience.Property]);
                        }
                    }
                }
                else if (experience.Felt == BodyExperienceFelt.Kept_dry && AirAt?.Invoke(world, inhabitant.Position) is { Precipitation: true }
                    && ShelterOf(inhabitant.Position) is { } shelter)
                {
                    _inhabitants.Experience(world.Tick, inhabitant, action, shelter.TypeId, [experience.Property]);
                }
            }
        }
    }

    /// <inheritdoc/>
    public void WriteState(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        hasher.Write(_wet.Count);
        foreach (var (id, permille) in _wet)
        {
            hasher.Write(id).Write(permille);
        }

        // D1105 H3b: who is up in a crown - only while somebody is (golden hashes of worlds nobody climbs stay).
        if (_up.Count > 0)
        {
            hasher.Write(_up.Count);
            foreach (var (id, up) in _up)
            {
                hasher.Write(id).Write(up.CarrierId).Write(up.HeightCm).Write(up.UntilTick);
            }
        }
    }

    /// <summary>The wet inhabitants for a save game.</summary>
    public IReadOnlyList<WetInhabitant> Capture() => [.. _wet.Select(w => new WetInhabitant(w.Key, w.Value))];

    /// <summary>Restores the wet inhabitants of a save game.</summary>
    public void Restore(IReadOnlyList<WetInhabitant>? wet)
    {
        _wet.Clear();
        foreach (var inhabitant in wet ?? [])
        {
            if (inhabitant.Permille > 0)
            {
                _wet[inhabitant.Id] = Math.Min(1000, inhabitant.Permille);
            }
        }
    }

    /// <summary>The part of a rate per hour that falls on this tick, so a whole hour adds up to it exactly.</summary>
    private int Step(long tick, long perHour)
    {
        var inHour = tick % _ticksPerHour;
        return (int)((perHour * (inHour + 1) / _ticksPerHour) - (perHour * inHour / _ticksPerHour));
    }

    /// <summary>
    /// B5 R32 (D1099): the inhabitant remembers how its place feels now - kept dry in the rain by a thing there, else
    /// wet, else its comfort level, each mapped to a feeling by the data - when the feeling changed since the last
    /// one it remembered. Only what it felt there; no rule what to do.
    /// </summary>
    private void RememberHowItFelt(World world, Inhabitant inhabitant)
    {
        if (_data.FeltPlaces is not { } places)
        {
            return;
        }

        string? felt = null;
        var rain = AirAt?.Invoke(world, inhabitant.Position) is { Precipitation: true };
        if (places.RestedWell is { } well && _inhabitants.RestPlace is { } rest && _inhabitants.RestsWell(world, inhabitant, rest.SensationWell))
        {
            // A3083 (B5 R48, R37): where it rests well, that stays with the place - its own experience, no rule.
            felt = well;
        }
        else if (rain && places.KeptDry is { } dry && ShelterOf(inhabitant.Position) is not null)
        {
            felt = dry;
        }
        else if (places.Wet is { } wet && WetPermille(inhabitant.Id) >= (_data.Wetness.WetFromPermille ?? 1))
        {
            felt = wet;
        }
        else if (_inhabitants.ComfortLevelOf(world, inhabitant) is { } level)
        {
            felt = places.FromComfort.FirstOrDefault(f => string.Equals(f.Level, level, StringComparison.Ordinal))?.Felt;
        }

        // Only a change of feeling is remembered (review GW1 #427): walking on in the same feeling does not push
        // the older, telling places out of the bounded memory.
        if (felt is null || (inhabitant.FeltPlaces.Count > 0 && string.Equals(inhabitant.FeltPlaces.Values.MaxBy(f => f.Tick).Felt, felt, StringComparison.Ordinal)))
        {
            return;
        }

        var x = (long)Math.Floor(inhabitant.Position.X / places.CellM);
        var z = (long)Math.Floor(inhabitant.Position.Z / places.CellM);
        var place = x.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" + z.ToString(System.Globalization.CultureInfo.InvariantCulture);
        inhabitant.RememberFelt(place, new FeltPlace(felt, world.Tick), places.Max, (long)places.ForgetHours * _ticksPerHour);
    }

    /// <summary>
    /// A2839 (D3723 B14, B5 R32): the reader of the place memory. About to start <paramref name="action"/> with no target,
    /// where does the inhabitant go first? The first entry of the data's return_to for this action (when_raining only in
    /// the rain where it stands) whose feeling it remembers at a place within within_m that is not the cell it stands in:
    /// the centre of the nearest such cell (ties by the place key), on dry ground only (<paramref name="dry"/>). Null:
    /// it starts where it is.
    /// </summary>
    public Position? ReturnPlaceFor(World world, Inhabitant inhabitant, string action, Func<Position, bool>? dry = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(inhabitant);
        if (_data.FeltPlaces is not { ReturnTo: { Count: > 0 } returns } places || inhabitant.FeltPlaces.Count == 0)
        {
            return null;
        }

        var cell = places.CellM;
        var hereX = (long)Math.Floor(inhabitant.Position.X / cell);
        var hereZ = (long)Math.Floor(inhabitant.Position.Z / cell);
        bool? raining = null;
        foreach (var entry in returns)
        {
            if (!string.Equals(entry.Action, action, StringComparison.Ordinal)
                || (entry.WhenRaining == true && !(raining ??= AirAt?.Invoke(world, inhabitant.Position) is { Precipitation: true })))
            {
                continue;
            }

            Position? best = null;
            var bestDistance = double.MaxValue;
            foreach (var (place, felt) in inhabitant.FeltPlaces)
            {
                if (!string.Equals(felt.Felt, entry.Felt, StringComparison.Ordinal) || place.Split('/') is not [var xs, var zs]
                    || !long.TryParse(xs, System.Globalization.CultureInfo.InvariantCulture, out var x)
                    || !long.TryParse(zs, System.Globalization.CultureInfo.InvariantCulture, out var z) || (x == hereX && z == hereZ))
                {
                    continue;
                }

                var centre = new Position((x + 0.5) * cell, (z + 0.5) * cell);
                var dx = centre.X - inhabitant.Position.X;
                var dz = centre.Z - inhabitant.Position.Z;
                var distance = Math.Sqrt((dx * dx) + (dz * dz));
                if (distance <= entry.WithinM && distance < bestDistance && dry?.Invoke(centre) != false)
                {
                    (best, bestDistance) = (centre, distance);
                }
            }

            if (best is not null)
            {
                return best;
            }
        }

        return null;
    }

    /// <summary>Whether a thing with the shelter property is near (it keeps the rain off; B2773: and makes one feel safe).</summary>
    public bool Sheltered(Position at)
    {
        // Core speed (TL #27936): asked by the felt temperature, the stay and the wetness for every inhabitant every tick -
        // once per place and tick, and without sorting (only whether one is near). Derived, never state.
        if (_shelteredAt.TryGetValue(at, out var known))
        {
            return known;
        }

        _near.Clear();
        _objects.Within(at, _data.Wetness.ShelterRadiusCm / 100.0, _near);
        var any = false;
        foreach (var thing in _near)
        {
            if (_objects.Catalog.Contains(thing.TypeId) && _objects.Catalog.HasProperty(thing.TypeId, _data.Wetness.ShelterProperty))
            {
                any = true;
                break;
            }
        }

        if (_shelteredAt.Count >= MostRememberedPlaces)
        {
            _shelteredAt.Clear();
        }

        _shelteredAt[at] = any;
        return any;
    }

    /// <summary>
    /// A1690: as <see cref="Sheltered"/>, but asked of the things as they are now, without the per-tick memory - for other
    /// systems that ask before this one's step (a remembered answer from the step before would part a loaded world from
    /// the running one, whose memory is not saved).
    /// </summary>
    public bool ShelteredNow(Position at)
    {
        var near = new List<WorldObject>();
        _objects.Within(at, _data.Wetness.ShelterRadiusCm / 100.0, near);
        return near.Exists(thing => _objects.Catalog.Contains(thing.TypeId) && _objects.Catalog.HasProperty(thing.TypeId, _data.Wetness.ShelterProperty));
    }

    private const int MostRememberedPlaces = 4096;
    private readonly Dictionary<Position, bool> _shelteredAt = [];

    /// <summary>The nearest thing with the shelter property within the shelter radius (ties by id), or null.</summary>
    private WorldObject? ShelterOf(Position at)
    {
        _near.Clear();
        _objects.Within(at, _data.Wetness.ShelterRadiusCm / 100.0, _near);
        return _near
            .Where(o => _objects.Catalog.Contains(o.TypeId) && _objects.Catalog.TrueProperties(o.TypeId).Contains(_data.Wetness.ShelterProperty))
            .OrderBy(o => ((o.Position.X - at.X) * (o.Position.X - at.X)) + ((o.Position.Z - at.Z) * (o.Position.Z - at.Z)))
            .ThenBy(o => o.Id, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    /// <summary>How much the crowns over a place cover it now (the most covering one), 0 = open sky.</summary>
    private int CrownPermille(Position at, string season)
    {
        if (_widestCm <= 0)
        {
            return 0;
        }

        _near.Clear();
        _objects.Within(at, _widestCm / 100.0, _near);
        var most = 0;
        foreach (var thing in _near)
        {
            if (_content.Contains(thing.TypeId) && _content.Params(thing.TypeId) is { ShadeHeightCm: not null, CrownRadiusCm: { } crown })
            {
                var dx = thing.Position.X - at.X;
                var dz = thing.Position.Z - at.Z;
                if ((dx * dx) + (dz * dz) <= crown / 100.0 * (crown / 100.0))
                {
                    most = Math.Max(most, CoverOf(thing.TypeId, season));
                }
            }
        }

        return most;
    }

    /// <summary>The sun position of the season at the hour (the latest entry at or before it), or null while the sun is down.</summary>
    private SunPosition? SunNow(World world)
    {
        var now = world.Now;
        SunPosition? found = null;
        foreach (var position in _data.Sun.Positions)
        {
            if (string.Equals(position.Season, now.SeasonId, StringComparison.Ordinal) && position.Hour <= now.Hour
                && (found is null || position.Hour >= found.Hour))
            {
                found = position;
            }
        }

        return found is { TowardXPermille: not null, TowardZPermille: not null } ? found : null;
    }

    /// <summary>
    /// How deep the shade at a place is (the most covering caster, by its cover in the season): a place lies in a
    /// caster's shade under its crown or along its shadow, which reaches its height times the shadow length
    /// toward the shadow direction, as wide as its crown. 0 = in the sun.
    /// </summary>
    private int ShadePermille(Position at, SunPosition sun, string season)
    {
        // The farthest a shade falls now: the tallest caster at this sun's shadow length, plus the widest crown.
        var reachM = ((_tallestCm * sun.ShadowPermille / 1000) + _widestCm) / 100.0;
        if (reachM <= 0)
        {
            return 0;
        }

        _near.Clear();
        _objects.Within(at, reachM, _near);
        var most = 0;
        foreach (var thing in _near)
        {
            if (!_content.Contains(thing.TypeId) || _content.Params(thing.TypeId) is not { ShadeHeightCm: { } height, CrownRadiusCm: { } crown })
            {
                continue;
            }

            // The shadow runs from the thing to its far end; a place within the crown of that line is in shade.
            var lengthM = (long)height * sun.ShadowPermille / 1000 / 100.0;
            var endX = thing.Position.X + (lengthM * sun.TowardXPermille!.Value / 1000.0);
            var endZ = thing.Position.Z + (lengthM * sun.TowardZPermille!.Value / 1000.0);
            if (DistanceToSegment(at, thing.Position, new Position(endX, endZ)) <= crown / 100.0)
            {
                most = Math.Max(most, CoverOf(thing.TypeId, season));
            }
        }

        return most;
    }

    private static double DistanceToSegment(Position p, Position a, Position b)
    {
        var dx = b.X - a.X;
        var dz = b.Z - a.Z;
        var length = (dx * dx) + (dz * dz);
        var t = length <= 0 ? 0 : Math.Clamp((((p.X - a.X) * dx) + ((p.Z - a.Z) * dz)) / length, 0, 1);
        var x = a.X + (t * dx) - p.X;
        var z = a.Z + (t * dz) - p.Z;
        return Math.Sqrt((x * x) + (z * z));
    }
}
