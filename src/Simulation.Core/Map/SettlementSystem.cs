using GlassWorld.Contracts;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Map;

/// <summary>A1393 PR4 (B9 R21): a settlement - where its founder stood, who founded it when, who lives there now (id order).</summary>
public sealed record Settlement(string Id, double X, double Z, string Founder, long Tick, IReadOnlyList<string> Members)
{
    /// <summary>Its centre: where it was founded.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Position Centre => new(X, Z);
}

/// <summary>
/// A1393 PR4 (B9 R21, GWTL #52465): settlements as a frame (content/world/settlements.json). Nothing settles by itself: one founds a
/// settlement where one stands (found_settlement), and the core offers that only at a dry place one can walk on, on the start
/// island or one the inhabitants reached, far from every settlement and from one's own centre, and only when one feels crowded there
/// (the inhabitants near one's own centre per food or water source one knows near it - a feeling from one's own knowledge, so a
/// newcomer who does not know the food here feels it sooner) or is adventurous (the traits of the data). Who comes along decides
/// oneself (join_settlement on a member, while the settlement is young); a child or youth only where its family lives, a small child
/// goes with its parent, and no parent leaves a small child unattended. One belongs to one settlement: joining another leaves the
/// old. The core holds the rule for the routine, the decider's options and the doing alike; when and whether is the inhabitants'.
/// State only once a settlement exists, so worlds without one keep their hash.
/// </summary>
public sealed class SettlementSystem : IWorldSystem, IOptionalWorldState
{
    /// <summary>Event: a settlement was founded (vocabulary settlement_founded) - target = its id.</summary>
    public const string Founded = "settlement_founded";

    /// <summary>Event: an inhabitant moved to live in a settlement it founded or joined (vocabulary migrated) - detail = the settlement.</summary>
    public const string Migrated = "migrated";

    /// <summary>The prefix of a settlement id: settlement-&lt;n&gt;, counted from 1 in founding order.</summary>
    public const string IdPrefix = "settlement-";

    /// <summary>Refusal: not of a stage that founds or joins (on its own).</summary>
    public const string StageRefused = "life_stage";

    /// <summary>Refusal: one founds one settlement in a life.</summary>
    public const string FoundedBefore = "founded_before";

    /// <summary>Refusal: not on dry land one can walk on, of the start island or a reached one.</summary>
    public const string NotOnLand = "not_on_land";

    /// <summary>Refusal: too near a settlement's centre.</summary>
    public const string NearSettlement = "near_a_settlement";

    /// <summary>Refusal: too near one's own centre.</summary>
    public const string NearHome = "near_home";

    /// <summary>Refusal: neither crowded nor adventurous.</summary>
    public const string Content = "content_here";

    /// <summary>Refusal: the other belongs to no settlement.</summary>
    public const string NoSettlement = "no_settlement";

    /// <summary>Refusal: the settlement is no longer young (open_days).</summary>
    public const string Closed = "settlement_closed";

    /// <summary>Refusal: one lives there already.</summary>
    public const string AlreadyThere = "already_there";

    /// <summary>Refusal: a stage of only_with_family where no parent or sibling of its own lives.</summary>
    public const string OnlyWithFamily = "only_with_family";

    /// <summary>Refusal: a small child of one's own would stay behind with nobody near.</summary>
    public const string ChildUnattended = "child_unattended";

    private readonly SettlementSettings _data;
    private readonly WorldMapSystem _map;
    private readonly InhabitantsSystem _inhabitants;
    private readonly WorldObjects _objects;
    private readonly World _world;
    private readonly long _ticksPerDay;
    private readonly List<Settlement> _settlements = [];
    private readonly List<(string Who, string Action, string? Target)> _pending = [];
    private readonly List<WorldObject> _near = [];

    /// <summary>Creates the system for a world with a map.</summary>
    public SettlementSystem(SettlementSettings data, WorldMapSystem map, InhabitantsSystem inhabitants, WorldObjects objects, World world)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _map = map ?? throw new ArgumentNullException(nameof(map));
        _inhabitants = inhabitants ?? throw new ArgumentNullException(nameof(inhabitants));
        _objects = objects ?? throw new ArgumentNullException(nameof(objects));
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _ticksPerDay = Math.Max(1, world.Calendar.TicksPerDay);
    }

    /// <summary>An inhabitant's family ties (parent, child, sibling); set by the host, null: nobody has family.</summary>
    public Func<string, IReadOnlyList<FamilyTie>>? FamilyOf { get; set; }

    /// <summary>Whether an inhabitant is aboard a craft (it founds and joins nothing then); set by the host, null: nobody is.</summary>
    public Func<string, bool>? Aboard { get; set; }

    /// <inheritdoc />
    public string Name => "settlement";

    /// <inheritdoc />
    public bool HasState => _settlements.Count > 0;

    /// <summary>The settlements in founding order.</summary>
    public IReadOnlyList<Settlement> Settlements => _settlements;

    /// <summary>The settlement an inhabitant lives in, or null.</summary>
    public string? SettlementOf(string inhabitantId) => Of(inhabitantId)?.Id;

    /// <summary>
    /// The core's rule for founding and joining (other actions: null): a reason why the inhabitant may not do it here (founding) or
    /// with that other (joining), or null when it may. Checked by the routine, for the decider's options and at the doing.
    /// </summary>
    public string? Refusal(Inhabitant who, string action, string? targetId)
    {
        ArgumentNullException.ThrowIfNull(who);
        if (string.Equals(action, _data.FoundAction, StringComparison.Ordinal))
        {
            return FoundRefusal(who);
        }

        return string.Equals(action, _data.JoinAction, StringComparison.Ordinal) ? JoinRefusal(who, targetId) : null;
    }

    /// <summary>Notes who finished founding or joining; the settlement changes in this system's own step.</summary>
    public void Observe(WorldEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Kind == InhabitantsSystem.ActionFinished
            && (string.Equals(e.Action, _data.FoundAction, StringComparison.Ordinal) || string.Equals(e.Action, _data.JoinAction, StringComparison.Ordinal)))
        {
            _pending.Add((e.InhabitantId, e.Action!, e.TargetId));
        }
    }

    /// <inheritdoc />
    public void Advance(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        foreach (var (whoId, action, target) in _pending)
        {
            // The rule once more as it stands now: the world may have changed since the doing began.
            if (!_inhabitants.TryGet(whoId, out var who) || Refusal(who, action, target) is not null)
            {
                continue;
            }

            if (string.Equals(action, _data.FoundAction, StringComparison.Ordinal))
            {
                Found(world, who);
            }
            else if (target is not null && Of(target) is { } settlement)
            {
                Join(world, who, settlement);
            }
        }

        _pending.Clear();
    }

    /// <inheritdoc />
    public void WriteState(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        hasher.Write(_settlements.Count);
        foreach (var s in _settlements)
        {
            hasher.Write(s.Id).Write(s.X).Write(s.Z).Write(s.Founder).Write(s.Tick).Write(s.Members.Count);
            foreach (var member in s.Members)
            {
                hasher.Write(member);
            }
        }
    }

    /// <summary>The settlements, for a save game.</summary>
    public IReadOnlyList<Settlement> Capture() => [.. _settlements];

    /// <summary>Restores the settlements (after the inhabitants).</summary>
    public void Restore(IReadOnlyList<Settlement>? settlements)
    {
        _settlements.Clear();
        _pending.Clear();
        _settlements.AddRange(settlements ?? []);
    }

    private string? FoundRefusal(Inhabitant who)
    {
        if (!MayGoAlone(who))
        {
            return StageRefused;
        }

        if (_settlements.Any(s => string.Equals(s.Founder, who.Id, StringComparison.Ordinal)))
        {
            return FoundedBefore;
        }

        if (Aboard?.Invoke(who.Id) == true || !OnLand(who.Position))
        {
            return NotOnLand;
        }

        if (_settlements.Any(s => Distance(s.Centre, who.Position) < _data.MinDistanceM))
        {
            return NearSettlement;
        }

        var home = HomeOf(who);
        if (home is { } centre && Distance(centre, who.Position) < _data.MinDistanceM)
        {
            return NearHome;
        }

        if (!Adventurous(who) && !Crowded(who, home ?? who.Position))
        {
            return Content;
        }

        return SmallChildren(who).Unattended ? ChildUnattended : null;
    }

    private string? JoinRefusal(Inhabitant who, string? targetId)
    {
        if (targetId is null || Of(targetId) is not { } settlement)
        {
            return NoSettlement;
        }

        if (_world.Tick - settlement.Tick > _data.OpenDays * _ticksPerDay)
        {
            return Closed;
        }

        if (settlement.Members.Contains(who.Id, StringComparer.Ordinal))
        {
            return AlreadyThere;
        }

        if (Aboard?.Invoke(who.Id) == true)
        {
            return NotOnLand;
        }

        if (!MayGoAlone(who))
        {
            return who.LifeStage is { } stage && _data.OnlyWithFamily.Contains(stage, StringComparer.Ordinal)
                && !_data.CarriedStages.Contains(stage, StringComparer.Ordinal)
                ? (FamilyLivesIn(who, settlement) ? null : OnlyWithFamily)
                : StageRefused;
        }

        return SmallChildren(who, settlement).Unattended ? ChildUnattended : null;
    }

    private void Found(World world, Inhabitant who)
    {
        var id = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{IdPrefix}{_settlements.Count + 1}");
        var settlement = new Settlement(id, who.Position.X, who.Position.Z, who.Id, world.Tick, []);
        _settlements.Add(settlement);
        _inhabitants.Report(new WorldEvent(Founded, world.Tick, who.Id, null, id));
        Join(world, who, settlement);
    }

    // One moves in with one's small children within reach; whoever lived elsewhere leaves there (one settlement each).
    private void Join(World world, Inhabitant who, Settlement settlement)
    {
        var moving = SmallChildren(who, settlement).Carried.Prepend(who).ToList();
        var ids = moving.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        for (var n = 0; n < _settlements.Count; n++)
        {
            var s = _settlements[n];
            var members = s.Id == settlement.Id ? s.Members.Concat(ids) : s.Members.Where(m => !ids.Contains(m));
            _settlements[n] = s with { Members = [.. members.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)] };
        }

        foreach (var member in moving)
        {
            member.OwnPlace = settlement.Centre;
            _inhabitants.Report(new WorldEvent(Migrated, world.Tick, member.Id, null, null) { Detail = settlement.Id });
        }
    }

    private Settlement? Of(string inhabitantId) => _settlements.FirstOrDefault(s => s.Members.Contains(inhabitantId, StringComparer.Ordinal));

    private bool MayGoAlone(Inhabitant who) => who.LifeStage is not { } stage || _data.LifeStages.Contains(stage, StringComparer.Ordinal);

    // Dry ground one can walk on, of the start island or a reached one (at sea and on a never reached island there is no grid).
    private bool OnLand(Position at) =>
        _map.GridAt(at) is { } grid && grid.Grid.Cell(grid.X, grid.Z) is { Water: WaterKind.None } cell && cell.WalkCost != MapCell.Blocked;

    // One's own centre: one's settlement's, else where the others of one's group live (those in no settlement), else one's own place.
    private Position? HomeOf(Inhabitant who)
    {
        if (Of(who.Id) is { } own)
        {
            return own.Centre;
        }

        var others = _inhabitants.All.Where(o => o.Id != who.Id && o.Group == who.Group && Of(o.Id) is null).ToList();
        return others.Count > 0
            ? new Position(others.Average(o => o.Position.X), others.Average(o => o.Position.Z))
            : who.OwnPlace;
    }

    private bool Adventurous(Inhabitant who) =>
        _data.Adventure.All(a => who.Traits.GetValueOrDefault(a.Trait, 0.0) >= a.AtLeast);

    // Crowded: the inhabitants near one's centre per food or water source near it that one knows exceed the data's share; no known
    // source near counts as crowded. The inhabitants are seen (the world), the sources known (one's own beliefs).
    private bool Crowded(Inhabitant who, Position centre)
    {
        var crowding = _data.Crowding;
        var people = _inhabitants.All.Count(o => Distance(o.Position, centre) <= crowding.RadiusM);
        _near.Clear();
        _objects.Within(centre, crowding.RadiusM, _near);
        var sources = _near.Count(o => crowding.Properties.Any(p =>
            who.Beliefs.TryGet(o.TypeId, p, out var belief) && belief.Value && belief.Confidence >= crowding.MinConfidence));
        return people > crowding.PerSource * sources;
    }

    // A parent or a sibling of a stage that goes on its own lives there.
    private bool FamilyLivesIn(Inhabitant who, Settlement settlement) =>
        (FamilyOf?.Invoke(who.Id) ?? []).Any(tie => !tie.Deceased && tie.Relation is Family.FamilyTreeView.Parent or Family.FamilyTreeView.Sibling
            && settlement.Members.Contains(tie.Other, StringComparer.Ordinal) && _inhabitants.TryGet(tie.Other, out var kin) && MayGoAlone(kin));

    // One's own small children not living there yet: those within reach come along; one out of reach with nobody near who goes on
    // its own (and stays) would be left unattended.
    private (List<Inhabitant> Carried, bool Unattended) SmallChildren(Inhabitant who, Settlement? into = null)
    {
        var carried = new List<Inhabitant>();
        var unattended = false;
        foreach (var tie in FamilyOf?.Invoke(who.Id) ?? [])
        {
            if (tie.Deceased || tie.Relation != Family.FamilyTreeView.Child || !_inhabitants.TryGet(tie.Other, out var child)
                || child.LifeStage is not { } stage || !_data.CarriedStages.Contains(stage, StringComparer.Ordinal)
                || (into is not null && into.Members.Contains(child.Id, StringComparer.Ordinal)))
            {
                continue;
            }

            if (Distance(child.Position, who.Position) <= _data.CarryReachM)
            {
                carried.Add(child);
            }
            else if (!_inhabitants.All.Any(o => o.Id != who.Id && o.Id != child.Id && MayGoAlone(o) && Aboard?.Invoke(o.Id) != true
                && Distance(o.Position, child.Position) <= _data.MinderReachM))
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
}
