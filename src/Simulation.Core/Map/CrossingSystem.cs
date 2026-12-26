using GlassWorld.Contracts;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Map;

/// <summary>A1393 PR2b: the leg of a voyage over the water.</summary>
public enum VoyageLeg
{
    /// <summary>Out towards an island's map (its edge is where its land comes into sight).</summary>
    Out = 0,

    /// <summary>Out into nothing (no island within the cone and the reach); it turns back at the end.</summary>
    Empty = 1,

    /// <summary>From an island's map edge to the dry shore nearest to it.</summary>
    Landing = 2,

    /// <summary>Back to the shore it set out from.</summary>
    Back = 3,

    /// <summary>A1393 PR2c (GWTL #52367): waiting at the shore a little, so others near can come along.</summary>
    Boarding = 4,
}

/// <summary>
/// A1393 PR2b (B9 R23): one inhabitant on the water - who, on which craft, the shore it set out from (home, metres), the leg it is on
/// (from, to, from tick, to tick: it moves evenly between them), the island it heads for (-1 = the start island, a region index, or
/// null) and the direction it set out into (a sector of the compass, for remembering where it found nothing); A1393 PR2c: who came
/// along (passengers, in the order they boarded; null = alone).
/// </summary>
public sealed record Voyage(
    string InhabitantId,
    string CraftId,
    double HomeX,
    double HomeZ,
    double FromX,
    double FromZ,
    double ToX,
    double ToZ,
    long FromTick,
    long ToTick,
    VoyageLeg Leg,
    int? Island,
    int Sector,
    IReadOnlyList<string>? Passengers = null);

/// <summary>
/// A1393 PR2b (B9 R23, ADR-0010, GWTL #52317/#52318): crossing the water. There is no blueprint for a craft in code - a thing is one
/// when it has all of the data's craft properties, which only an invention's base function grants (B4b). The core offers the action
/// only where it may be done (<see cref="Refusal"/>: at the shore beside such a thing, in a life stage of the data, in calm weather,
/// with strength). When the action ends, the voyage sets out along the coast's normal at that place: the nearest island whose map lies
/// within the cone and the reach is its goal; otherwise it goes out into nothing for the data's time. Reaching an island's map edge
/// reaches the island (a region comes into being only now, under the population's new land, <c>SimulationHost.ReachRegion</c>), then
/// it lands on the nearest dry shore. No land (nothing there, or no new land for so few) ends calmly and honestly: no_land_found, back
/// to the shore it set out from, and the inhabitant remembers that direction for a while (GWTL #52318). On the way out, weather or
/// strength turning makes it turn back - never harm (R15). While on the water the inhabitant does nothing else; its needs go on.
/// Hashed and saved only while someone is on the water.
/// </summary>
public sealed class CrossingSystem : IWorldSystem, IOptionalWorldState
{
    /// <summary>Event: set out across the water (vocabulary voyage, B9 R29) - target = the craft.</summary>
    public const string SetOut = "voyage";

    /// <summary>Event: came ashore on another island - target = the craft, detail = the island (start or region index).</summary>
    public const string Landed = "landed";

    /// <summary>Event: no land it could reach - target = the craft; it goes back.</summary>
    public const string NoLandFound = "no_land_found";

    /// <summary>Event: weather or strength turned on the way out - target = the craft, detail = why; it goes back.</summary>
    public const string TurnedBack = "turned_back";

    /// <summary>Event: back ashore where it set out from - target = the craft.</summary>
    public const string CameBack = "came_back";

    /// <summary>Refusal: the target has not all craft properties.</summary>
    public const string NotACraft = "not_a_craft";

    /// <summary>Refusal: the life stage does not set out alone (GWTL #52318).</summary>
    public const string LifeStageRefused = "life_stage";

    /// <summary>Refusal: no open water near (or no coast to set out from).</summary>
    public const string NotAtShore = "not_at_shore";

    /// <summary>Refusal and reason for turning back: the weather.</summary>
    public const string WeatherRefused = "weather";

    /// <summary>Refusal and reason for turning back: a need too low.</summary>
    public const string NeedsRefused = "needs";

    /// <summary>Refusal: already on the water.</summary>
    public const string OnTheWater = "on_the_water";

    /// <summary>A1393 PR2c: refusal - the craft is away on the water.</summary>
    public const string CraftAway = "craft_away";

    /// <summary>A1393 PR2c: refusal - no seat left for oneself and one's own small children within reach.</summary>
    public const string NoRoom = "no_room";

    /// <summary>A1393 PR2c (GWTL #52367): refusal - one's own small child is out of reach and nobody near looks after it.</summary>
    public const string ChildUnattended = "child_unattended";

    /// <summary>The island detail of the start island.</summary>
    public const string StartIsland = "start";

    // The sixteen directions of the compass as unit vectors (east first, then turning towards +z) - a fixed table, no trigonometry
    // (platform-dependent results are banned in the core).
    private static readonly (double X, double Z)[] SectorDirections =
    [
        (1.0, 0.0), (0.9238795325112867, 0.3826834323650898), (0.7071067811865476, 0.7071067811865476), (0.3826834323650898, 0.9238795325112867),
        (0.0, 1.0), (-0.3826834323650898, 0.9238795325112867), (-0.7071067811865476, 0.7071067811865476), (-0.9238795325112867, 0.3826834323650898),
        (-1.0, 0.0), (-0.9238795325112867, -0.3826834323650898), (-0.7071067811865476, -0.7071067811865476), (-0.3826834323650898, -0.9238795325112867),
        (0.0, -1.0), (0.3826834323650898, -0.9238795325112867), (0.7071067811865476, -0.7071067811865476), (0.9238795325112867, -0.3826834323650898),
    ];

    private readonly CrossingSettings _data;
    private readonly WorldObjects _objects;
    private readonly Func<string, string, bool> _hasProperty;
    private readonly WorldMapSystem _map;
    private readonly InhabitantsSystem _inhabitants;
    private readonly Func<string?> _weather;
    private readonly int? _regionSize;
    private readonly int _ticksPerHour;
    private readonly double _metresPerHour;
    private readonly SortedDictionary<string, Voyage> _voyages = new(StringComparer.Ordinal);
    private readonly List<(string Who, string Craft)> _pending = [];

    /// <summary>Creates the crossing.</summary>
    /// <param name="data">The crossing data.</param>
    /// <param name="objects">The world's things (the craft moves along).</param>
    /// <param name="hasProperty">Whether a type (also an invented one) has a property.</param>
    /// <param name="map">The map with its reached regions.</param>
    /// <param name="inhabitants">The inhabitants (positions, needs, events).</param>
    /// <param name="weather">The weather now (vocabulary id), or null without weather.</param>
    /// <param name="regionSize">The preset's region map size in cells (neighbours.region_grid_cells), or null: no islands to find.</param>
    /// <param name="ticksPerHour">Game ticks per hour.</param>
    /// <param name="walkMetresPerTick">How far one walks in a tick (gaits walk_m_per_tick): the pace over the water is a multiple of it (A3150).</param>
    public CrossingSystem(CrossingSettings data, WorldObjects objects, Func<string, string, bool> hasProperty, WorldMapSystem map, InhabitantsSystem inhabitants, Func<string?> weather, int? regionSize, int ticksPerHour, double walkMetresPerTick)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _objects = objects ?? throw new ArgumentNullException(nameof(objects));
        _hasProperty = hasProperty ?? throw new ArgumentNullException(nameof(hasProperty));
        _map = map ?? throw new ArgumentNullException(nameof(map));
        _inhabitants = inhabitants ?? throw new ArgumentNullException(nameof(inhabitants));
        _weather = weather ?? throw new ArgumentNullException(nameof(weather));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ticksPerHour);
        _regionSize = regionSize;
        _ticksPerHour = ticksPerHour;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(walkMetresPerTick);
        _metresPerHour = data.PaceOfWalk * walkMetresPerTick * ticksPerHour;
    }

    /// <inheritdoc/>
    public string Name => "crossing";

    /// <inheritdoc/>
    public bool HasState => _voyages.Count > 0;

    /// <summary>Reaches a neighbour island for an inhabitant (who, region index): true when its region came into being; set by the host.</summary>
    public Func<string, int, bool>? Reach { get; set; }

    /// <summary>A1393 PR2c: an inhabitant's family ties (partner, parent, child, sibling); set by the host, null: nobody has family.</summary>
    public Func<string, IReadOnlyList<FamilyTie>>? FamilyOf { get; set; }

    /// <summary>A3219: in whose arms a small child is (its id), or null; set by the host, null: nobody carries on land.</summary>
    public Func<string, string?>? InArmsOf { get; set; }

    /// <summary>Who is on the water now, in inhabitant id order (for the look and the tests).</summary>
    public IReadOnlyCollection<Voyage> Voyages => _voyages.Values;

    /// <summary>
    /// A3157 (B9 R28): who carries a small child (a carried stage) aboard a craft - a parent of it on the same craft, else the first
    /// other one on it; null when the child is not aboard or not of a carried stage.
    /// </summary>
    public string? CarrierOf(Inhabitant child)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (child.LifeStage is not { } stage || !_data.CarriedStages.Contains(stage, StringComparer.Ordinal) || VoyageOf(child.Id) is not { } voyage)
        {
            return null;
        }

        var crew = Crew(voyage).Where(id => id != child.Id).ToList();
        var parents = (FamilyOf?.Invoke(child.Id) ?? []).Where(t => !t.Deceased && t.Relation == Family.FamilyTreeView.Parent).Select(t => t.Other);
        return parents.FirstOrDefault(p => crew.Contains(p, StringComparer.Ordinal)) ?? crew.FirstOrDefault();
    }

    /// <summary>Whether an inhabitant is aboard a craft - on the water, or waiting at the shore to set out.</summary>
    public bool Aboard(string inhabitantId) => VoyageOf(inhabitantId) is not null;

    /// <summary>
    /// The core's rule for the crossing action (other actions: null): a reason why the inhabitant may not set out on that thing from
    /// that place, or null when it may. Checked by the routine at the thing's place, for the decider's options and at the doing.
    /// A1393 PR2c: one may come along on a craft waiting at the shore - a stage of only_with_family only with family aboard; never
    /// without a seat for oneself and one's own small children within reach, and never leaving a small child unattended.
    /// </summary>
    public string? Refusal(Inhabitant who, string action, WorldObject? craft, Position at)
    {
        ArgumentNullException.ThrowIfNull(who);
        if (!string.Equals(action, _data.Action, StringComparison.Ordinal))
        {
            return null;
        }

        if (Aboard(who.Id))
        {
            return OnTheWater;
        }

        if (craft is null || !IsCraft(craft.TypeId))
        {
            return NotACraft;
        }

        var boarding = _voyages.Values.FirstOrDefault(v => v.CraftId == craft.Id);
        if (boarding is { Leg: not VoyageLeg.Boarding })
        {
            return CraftAway;
        }

        if (!MaySetOut(who) && !(who.LifeStage is { } stage && _data.OnlyWithFamily.Contains(stage, StringComparer.Ordinal) && boarding is not null && FamilyAboard(who, boarding)))
        {
            return LifeStageRefused;
        }

        if (WeatherTurns())
        {
            return WeatherRefused;
        }

        if (_data.Needs.Any(n => who.Needs.GetValueOrDefault(n, 1.0) < _data.SetOutAbove))
        {
            return NeedsRefused;
        }

        if (Departure(at) is null)
        {
            return NotAtShore;
        }

        var (carried, unattended) = SmallChildren(who, at);
        if (unattended)
        {
            return ChildUnattended;
        }

        return (boarding is null ? 0 : Crew(boarding).Count()) + 1 + carried.Count > _data.Seats ? NoRoom : null;
    }

    /// <summary>
    /// A1393 PR2c (GW3 #52368, A3141): a check entry for the photo mode, never called by play - the core's rule at the craft's place
    /// (<see cref="Refusal"/>), and when it allows: the inhabitant stands at the craft and sets out as after the action (from the next
    /// step: the waiting at the shore, then the water). The reason when refused, else null.
    /// </summary>
    public string? TrySetOut(Inhabitant who, WorldObject craft)
    {
        ArgumentNullException.ThrowIfNull(who);
        ArgumentNullException.ThrowIfNull(craft);
        if (Refusal(who, _data.Action, craft, craft.Position) is { } refused)
        {
            return refused;
        }

        who.Position = craft.Position;
        who.Activity = null;
        who.Planned = null;
        _pending.Add((who.Id, craft.Id));
        return null;
    }

    /// <summary>Whether a type is a craft (all craft properties).</summary>
    public bool IsCraft(string typeId) => _data.CraftProperties.All(p => _hasProperty(typeId, p));

    /// <summary>
    /// GWTL #52318: what a fruitless voyage is remembered by - the direction it would set out into from the craft's place (a sector
    /// key), so the routine weighs a voyage into the same nothing behind; null for other actions or where no voyage starts.
    /// </summary>
    public string? FruitlessKey(Inhabitant who, string action, string targetId)
    {
        ArgumentNullException.ThrowIfNull(who);
        return string.Equals(action, _data.Action, StringComparison.Ordinal) && _objects.TryGet(targetId, out var craft) && Departure(craft.Position) is { } d
            ? SectorKey(SectorOf(d.Nx, d.Nz))
            : null;
    }

    /// <summary>The key of a direction sector (as a fruitless target).</summary>
    public static string SectorKey(int sector) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"sector/{sector}");

    /// <summary>
    /// Where a voyage from a place would set out: the grid it stands on (-1 = the start island, a region index) and the coast's
    /// normal (unit vector towards the open water within the data's coast cells); null away from the shore (no open water within
    /// shore cells: sea, or no map at all) or at sea.
    /// </summary>
    public (int Region, double Nx, double Nz)? Departure(Position at)
    {
        if (_map.GridAt(at) is not { } grid)
        {
            return null;
        }

        var (wx, wz) = _map.WorldCellOf(at);
        double sx = 0, sz = 0;
        var shore = false;
        var r = _data.CoastCells;
        for (var dz = -r; dz <= r; dz++)
        {
            for (var dx = -r; dx <= r; dx++)
            {
                if ((dx == 0 && dz == 0) || _map.GridCell(wx + dx, wz + dz) is { Water: not WaterKind.Salt })
                {
                    continue;
                }

                shore |= Math.Max(Math.Abs(dx), Math.Abs(dz)) <= _data.ShoreCells;
                var length = Math.Sqrt((dx * dx) + (dz * dz));
                sx += dx / length;
                sz += dz / length;
            }
        }

        var l = Math.Sqrt((sx * sx) + (sz * sz));
        return shore && l > 1e-9 ? (grid.Region, sx / l, sz / l) : null;
    }

    /// <summary>
    /// Where a voyage from a place would head: the island it would find (-1 = the start island, a region index), or null - into
    /// nothing, or no voyage from there at all (see <see cref="Departure"/>).
    /// </summary>
    public int? Heading(Position at) => Departure(at) is { } d && Goal(d.Region, at, d.Nx, d.Nz) is { } g ? g.Island : null;

    /// <summary>An inhabitant event: the end of the crossing action sets out in this tick's step of the system.</summary>
    public void Observe(WorldEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Kind == InhabitantsSystem.ActionFinished && string.Equals(e.Action, _data.Action, StringComparison.Ordinal) && e.TargetId is { } craft)
        {
            _pending.Add((e.InhabitantId, craft));
        }
    }

    /// <inheritdoc/>
    public void Advance(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        foreach (var (who, craft) in _pending)
        {
            Start(world, who, craft);
        }

        _pending.Clear();
        foreach (var voyage in _voyages.Values.ToList())
        {
            Step(world, voyage);
        }
    }

    /// <inheritdoc/>
    public void WriteState(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        hasher.Write(_voyages.Count);
        foreach (var v in _voyages.Values)
        {
            hasher.Write(v.InhabitantId).Write(v.CraftId).Write(v.HomeX).Write(v.HomeZ).Write(v.FromX).Write(v.FromZ).Write(v.ToX).Write(v.ToZ)
                .Write(v.FromTick).Write(v.ToTick).Write((int)v.Leg).Write(v.Island ?? int.MinValue).Write(v.Sector).Write(v.Passengers?.Count ?? 0);
            foreach (var passenger in v.Passengers ?? [])
            {
                hasher.Write(passenger);
            }
        }
    }

    /// <summary>Who is on the water, for a save game.</summary>
    public IReadOnlyList<Voyage> Capture() => [.. _voyages.Values];

    /// <summary>Restores who is on the water (after the inhabitants, things and regions).</summary>
    public void Restore(IReadOnlyList<Voyage>? voyages)
    {
        _voyages.Clear();
        _pending.Clear();
        foreach (var v in voyages ?? [])
        {
            _voyages[v.InhabitantId] = v;
        }
    }

    private void Start(World world, string whoId, string craftId)
    {
        if (!_inhabitants.TryGet(whoId, out var who) || !_objects.TryGet(craftId, out _) || Aboard(whoId))
        {
            return;
        }

        var carried = SmallChildren(who, who.Position).Carried.Select(c => c.Id).ToList();
        var existing = _voyages.Values.FirstOrDefault(v => v.CraftId == craftId);
        if (existing is not null)
        {
            // A1393 PR2c: coming along on a craft waiting at the shore - who chose the crossing on it (its own consent), with its
            // small children; nothing when the craft is away or full (the rule at the doing keeps that from happening).
            var crew = Crew(existing).Count();
            if (existing.Leg != VoyageLeg.Boarding || crew + 1 + carried.Count > _data.Seats
                || Distance(who.Position, Home(existing)) > _data.BoardReachM)
            {
                return;
            }

            var joined = existing with { Passengers = [.. existing.Passengers ?? [], whoId, .. carried] };
            Continue(joined, world.Tick);
            return;
        }

        if (Departure(who.Position) is null)
        {
            return;
        }

        var home = who.Position;
        var wait = Math.Max(0, (long)Math.Round(_data.BoardWaitMinutes * _ticksPerHour / 60.0));
        var voyage = new Voyage(whoId, craftId, home.X, home.Z, home.X, home.Z, home.X, home.Z, world.Tick, world.Tick + wait, VoyageLeg.Boarding, null, 0,
            carried.Count > 0 ? carried : null);
        Continue(voyage, world.Tick); // stepped in this tick's step right after (Advance), so no wait sets out at once
    }

    private void Step(World world, Voyage voyage)
    {
        // Who is still there (one may have left the world on the way): the first of them leads the voyage on.
        var crew = Crew(voyage).Select(id => _inhabitants.TryGet(id, out var i) ? i : null).OfType<Inhabitant>().ToList();
        if (crew.Count == 0)
        {
            _voyages.Remove(voyage.InhabitantId);
            return;
        }

        if (crew[0].Id != voyage.InhabitantId || crew.Count != Crew(voyage).Count())
        {
            _voyages.Remove(voyage.InhabitantId);
            voyage = voyage with { InhabitantId = crew[0].Id, Passengers = crew.Count > 1 ? [.. crew.Skip(1).Select(c => c.Id)] : null };
            _voyages[voyage.InhabitantId] = voyage;
        }

        var tick = world.Tick;
        var at = At(voyage, tick);
        Place(crew, voyage.CraftId, at);
        if (voyage.Leg == VoyageLeg.Boarding)
        {
            if (tick < voyage.ToTick)
            {
                Remaining(crew, voyage, tick);
            }
            else
            {
                SetOff(world, voyage, crew);
            }

            return;
        }

        if (voyage.Leg is VoyageLeg.Out or VoyageLeg.Empty && crew.Select(TurnReason).FirstOrDefault(r => r is not null) is { } reason)
        {
            // R15: weather or strength turned (for anyone aboard) - back calmly to the shore it set out from.
            Report(crew, TurnedBack, tick, voyage.CraftId, reason);
            Continue(Leg(voyage, at, Home(voyage), tick, VoyageLeg.Back, voyage.Island, voyage.Sector), tick);
            return;
        }

        if (tick < voyage.ToTick)
        {
            Remaining(crew, voyage, tick);
            return;
        }

        switch (voyage.Leg)
        {
            case VoyageLeg.Out when voyage.Island is { } island && Arrive(crew[0], island) && Landing(island, at) is { } shore:
                Continue(Leg(voyage, at, shore, tick, VoyageLeg.Landing, island, voyage.Sector), tick);
                break;
            case VoyageLeg.Out:
            case VoyageLeg.Empty:
                // No land it could reach: honest and calm (review GWTL #52275) - back, and the direction is remembered (GWTL #52318).
                Report(crew, NoLandFound, tick, voyage.CraftId, null);
                crew.ForEach(who => Remember(who, voyage.Sector, tick));
                Continue(Leg(voyage, at, Home(voyage), tick, VoyageLeg.Back, voyage.Island, voyage.Sector), tick);
                break;
            case VoyageLeg.Landing:
                End(crew, voyage);
                crew.ForEach(who => who.Fruitless.RemoveAll(f => f.Action == _data.Action && f.TargetId == SectorKey(voyage.Sector)));
                Report(crew, Landed, tick, voyage.CraftId, voyage.Island is { } i and >= 0 ? i.ToString(System.Globalization.CultureInfo.InvariantCulture) : StartIsland);
                break;
            default:
                End(crew, voyage);
                Report(crew, CameBack, tick, voyage.CraftId, null);
                break;
        }
    }

    // The waiting is over: out along the coast's normal - to the island in the cone, or into nothing. Each aboard sets out (the
    // passengers with the one they came along with as detail, A1393 PR2c: so a run can count how often someone comes along).
    private void SetOff(World world, Voyage voyage, List<Inhabitant> crew)
    {
        var home = Home(voyage);
        if (Departure(home) is not { } d)
        {
            End(crew, voyage);
            return;
        }

        var sector = SectorOf(d.Nx, d.Nz);
        var next = Goal(d.Region, home, d.Nx, d.Nz) is { } goal
            ? Leg(voyage, home, goal.Entry, world.Tick, VoyageLeg.Out, goal.Island, sector)
            : Leg(voyage, home, new Position(home.X + (d.Nx * _metresPerHour * _data.SearchHours), home.Z + (d.Nz * _metresPerHour * _data.SearchHours)), world.Tick, VoyageLeg.Empty, null, sector);
        Continue(next, world.Tick);
        foreach (var who in crew)
        {
            _inhabitants.Report(new WorldEvent(SetOut, world.Tick, who.Id, _data.Action, voyage.CraftId) { Detail = who.Id == next.InhabitantId ? null : next.InhabitantId });
        }
    }

    private void Report(List<Inhabitant> crew, string kind, long tick, string craftId, string? detail)
    {
        foreach (var who in crew)
        {
            _inhabitants.Report(new WorldEvent(kind, tick, who.Id, _data.Action, craftId) { Detail = detail });
        }
    }

    private void Continue(Voyage next, long tick)
    {
        _voyages[next.InhabitantId] = next;
        foreach (var id in Crew(next))
        {
            if (_inhabitants.TryGet(id, out var who))
            {
                who.Activity = new Activity(_data.Action, next.CraftId, new Position(next.ToX, next.ToZ), Math.Max(1, next.ToTick - tick));
                who.Planned = null;
            }
        }
    }

    private void Remaining(List<Inhabitant> crew, Voyage voyage, long tick)
    {
        foreach (var who in crew)
        {
            if (who.Activity is { } activity && activity.Action == _data.Action)
            {
                who.Activity = activity with { RemainingTicks = Math.Max(1, voyage.ToTick - tick) };
            }
        }
    }

    private void End(List<Inhabitant> crew, Voyage voyage)
    {
        Place(crew, voyage.CraftId, new Position(voyage.ToX, voyage.ToZ));
        foreach (var who in crew)
        {
            who.Activity = null;
        }

        _voyages.Remove(voyage.InhabitantId);
    }

    private void Place(List<Inhabitant> crew, string craftId, Position at)
    {
        foreach (var who in crew)
        {
            who.Position = at;
        }

        if (_objects.TryGet(craftId, out _))
        {
            _objects.Move(craftId, at);
        }
    }

    private bool Arrive(Inhabitant who, int island) =>
        island < 0 || _map.Reached(island) || Reach?.Invoke(who.Id, island) == true;

    private Voyage? VoyageOf(string id) =>
        _voyages.TryGetValue(id, out var own) ? own : _voyages.Values.FirstOrDefault(v => v.Passengers?.Contains(id, StringComparer.Ordinal) == true);

    private static IEnumerable<string> Crew(Voyage v) => v.Passengers is { } passengers ? passengers.Prepend(v.InhabitantId) : [v.InhabitantId];

    private bool MaySetOut(Inhabitant who) => who.LifeStage is not { } stage || _data.LifeStages.Contains(stage, StringComparer.Ordinal);

    // A parent or a sibling of a stage that may set out is aboard the craft waiting at the shore.
    private bool FamilyAboard(Inhabitant who, Voyage boarding)
    {
        var aboard = Crew(boarding).ToHashSet(StringComparer.Ordinal);
        return (FamilyOf?.Invoke(who.Id) ?? []).Any(tie => !tie.Deceased && tie.Relation is Family.FamilyTreeView.Parent or Family.FamilyTreeView.Sibling
            && aboard.Contains(tie.Other) && _inhabitants.TryGet(tie.Other, out var member) && MaySetOut(member));
    }

    // One's own small children (carried stages) not aboard elsewhere: those within reach of the place come along; one out of reach
    // with nobody near who may set out (and is not on the water) would be left unattended.
    private (List<Inhabitant> Carried, bool Unattended) SmallChildren(Inhabitant who, Position at)
    {
        var carried = new List<Inhabitant>();
        var unattended = false;

        // A3219: the child in one's own arms comes along, whosever it is; one in somebody else's arms stays there and is minded.
        if (InArmsOf is { } arms)
        {
            carried.AddRange(_inhabitants.All.Where(c => arms(c.Id) == who.Id));
        }

        foreach (var tie in FamilyOf?.Invoke(who.Id) ?? [])
        {
            if (tie.Deceased || tie.Relation != Family.FamilyTreeView.Child || !_inhabitants.TryGet(tie.Other, out var child)
                || child.LifeStage is not { } stage || !_data.CarriedStages.Contains(stage, StringComparer.Ordinal) || Aboard(child.Id)
                || InArmsOf?.Invoke(child.Id) is not null)
            {
                continue;
            }

            if (Distance(child.Position, at) <= _data.BoardReachM)
            {
                carried.Add(child);
            }
            else if (!_inhabitants.All.Any(o => o.Id != who.Id && o.Id != child.Id && MaySetOut(o) && !Aboard(o.Id) && Distance(o.Position, child.Position) <= _data.MinderReachM))
            {
                unattended = true;
            }
        }

        return (carried, unattended);
    }

    private static double Distance(Position a, Position b)
    {
        var dx = a.X - b.X;
        var dz = a.Z - b.Z;
        return Math.Sqrt((dx * dx) + (dz * dz));
    }

    private void Remember(Inhabitant who, int sector, long tick)
    {
        if (_data.EmptyForgetHours <= 0)
        {
            return;
        }

        var key = SectorKey(sector);
        who.Fruitless.RemoveAll(f => f.Action == _data.Action && f.TargetId == key);
        who.Fruitless.Add(new FruitlessTarget(_data.Action, key, tick + Math.Max(1, (long)Math.Round(_data.EmptyForgetHours * _ticksPerHour))));
    }

    private string? TurnReason(Inhabitant who) =>
        WeatherTurns() ? WeatherRefused
        : _data.Needs.Any(n => who.Needs.GetValueOrDefault(n, 1.0) < _data.TurnBackBelow) ? NeedsRefused
        : null;

    private bool WeatherTurns() => _weather() is { } now && !_data.Weather.Contains(now, StringComparer.Ordinal);

    private Voyage Leg(Voyage voyage, Position from, Position to, long tick, VoyageLeg leg, int? island, int sector)
    {
        var hours = Distance(from, to) / _metresPerHour;
        var ticks = Math.Max(1, (long)Math.Ceiling(hours * _ticksPerHour));
        return voyage with { FromX = from.X, FromZ = from.Z, ToX = to.X, ToZ = to.Z, FromTick = tick, ToTick = tick + ticks, Leg = leg, Island = island, Sector = sector };
    }

    private static Position Home(Voyage v) => new(v.HomeX, v.HomeZ);

    private static Position At(Voyage v, long tick)
    {
        var f = v.ToTick <= v.FromTick ? 1.0 : Math.Clamp((tick - v.FromTick) / (double)(v.ToTick - v.FromTick), 0.0, 1.0);
        return new Position(v.FromX + ((v.ToX - v.FromX) * f), v.FromZ + ((v.ToZ - v.FromZ) * f));
    }

    /// <summary>
    /// A1393 PR3: the compass sector (of 16, as <see cref="FruitlessKey"/> names them: sector/k) of the way from one place towards
    /// another - for a newcomer, the direction it came from over the water.
    /// </summary>
    public static int SectorTowards(Position from, Position to)
    {
        var dx = to.X - from.X;
        var dz = to.Z - from.Z;
        var length = Math.Sqrt((dx * dx) + (dz * dz));
        return length <= 0 ? 0 : SectorOf(dx / length, dz / length);
    }

    private static int SectorOf(double nx, double nz)
    {
        var best = 0;
        var bestDot = double.NegativeInfinity;
        for (var k = 0; k < SectorDirections.Length; k++)
        {
            var dot = (nx * SectorDirections[k].X) + (nz * SectorDirections[k].Z);
            if (dot > bestDot)
            {
                (best, bestDot) = (k, dot);
            }
        }

        return best;
    }

    // The nearest island (the start island or a neighbour, not the one set out from) whose map's centre lies within the cone around
    // the normal and whose map edge lies within the reach: its index and where the way enters its map (metres).
    private (int Island, Position Entry)? Goal(int from, Position at, double nx, double nz)
    {
        var cell = _map.CellSizeCm / 100.0;
        var reach = _metresPerHour * _data.MaxHours;
        (int Island, Position Entry, double Distance)? best = null;
        foreach (var (island, x0, z0, w, d) in Islands(from))
        {
            double minX = x0 * cell, minZ = z0 * cell, maxX = (x0 + w) * cell, maxZ = (z0 + d) * cell;
            double cx = (minX + maxX) / 2, cz = (minZ + maxZ) / 2;
            double vx = cx - at.X, vz = cz - at.Z;
            var length = Math.Sqrt((vx * vx) + (vz * vz));
            if (length < 1e-9 || ((nx * vx) + (nz * vz)) / length < _data.ConeCos || Enter(at, vx, vz, minX, minZ, maxX, maxZ) is not { } t)
            {
                continue;
            }

            var distance = length * t;
            if (distance <= reach && (best is null || distance < best.Value.Distance))
            {
                best = (island, new Position(at.X + (vx * t), at.Z + (vz * t)), distance);
            }
        }

        return best is { } b ? (b.Island, b.Entry) : null;
    }

    private IEnumerable<(int Island, int X0, int Z0, int Width, int Depth)> Islands(int from)
    {
        if (from != -1)
        {
            yield return (-1, 0, 0, _map.Map.WidthCells, _map.Map.DepthCells);
        }

        if (_regionSize is not { } size)
        {
            yield break;
        }

        for (var i = 0; i < _map.Island.Neighbours.Count; i++)
        {
            if (i != from)
            {
                var (x0, z0) = WorldGenerator.RegionOffset(_map.Island, size, i);
                yield return (i, x0, z0, size, size);
            }
        }
    }

    // Where the way from 'at' along (vx, vz) first enters the box, as a part of the way (0..1); null when it never does.
    private static double? Enter(Position at, double vx, double vz, double minX, double minZ, double maxX, double maxZ)
    {
        double low = 0, high = 1;
        foreach (var (p, v, min, max) in new[] { (at.X, vx, minX, maxX), (at.Z, vz, minZ, maxZ) })
        {
            if (Math.Abs(v) < 1e-12)
            {
                if (p < min || p > max)
                {
                    return null;
                }

                continue;
            }

            var t1 = (min - p) / v;
            var t2 = (max - p) / v;
            low = Math.Max(low, Math.Min(t1, t2));
            high = Math.Min(high, Math.Max(t1, t2));
        }

        return low <= high ? low : null;
    }

    // The dry, walkable cell of the island's map nearest to where the way entered it (its centre, metres); null when it has none.
    /// <summary>
    /// A1393 PR3: the dry, walkable place of an island (the start island: below 0, else a reached neighbour) nearest to a place -
    /// where one lands coming from there; null when the island is not reached or has no such place.
    /// </summary>
    public Position? LandingOn(int island, Position toward) => Landing(island, toward);

    private Position? Landing(int island, Position at)
    {
        WorldMap grid;
        int offsetX = 0, offsetZ = 0;
        if (island < 0)
        {
            grid = _map.Map;
        }
        else if (_map.Regions.FirstOrDefault(r => r.Region.Index == island) is { } reached)
        {
            (grid, offsetX, offsetZ) = (reached.Region.Island.Map, reached.Region.OffsetX, reached.Region.OffsetZ);
        }
        else
        {
            return null;
        }

        var (wx, wz) = _map.WorldCellOf(at);
        (int X, int Z)? best = null;
        var bestDistance = long.MaxValue;
        for (var z = 0; z < grid.DepthCells; z++)
        {
            for (var x = 0; x < grid.WidthCells; x++)
            {
                var c = grid.Cell(x, z);
                if (c.Water != WaterKind.None || c.WalkCost == MapCell.Blocked || (island >= 0 && _map.RegionArea(island, x, z) == 0))
                {
                    continue;
                }

                long ddx = offsetX + x - wx, ddz = offsetZ + z - wz;
                var distance = (ddx * ddx) + (ddz * ddz);
                if (distance < bestDistance)
                {
                    (best, bestDistance) = ((x, z), distance);
                }
            }
        }

        return best is { } b ? _map.CentreOf(offsetX + b.X, offsetZ + b.Z) : null;
    }
}
