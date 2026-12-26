using GlassWorld.Contracts;
using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Player;

/// <summary>An open call for help: an inhabitant tried in vain and the needed thing is really missing.</summary>
/// <param name="InhabitantId">Who.</param>
/// <param name="Need">Which need (vocabulary id).</param>
/// <param name="Tick">When the call opened (it expires after the data's suggestion time).</param>
public sealed record HelpCall(string InhabitantId, string Need, long Tick);

/// <summary>The player part of the world state, as saved.</summary>
/// <param name="Favor">Current favour.</param>
/// <param name="Attempts">Futile attempts per "inhabitant|need".</param>
/// <param name="Open">Open calls for help.</param>
/// <param name="Given">B3057: gifts and things the hand moved that have not helped anyone yet (id, type), or null.</param>
/// <param name="Helps">B3057: the player's helps within the window, oldest first, or null.</param>
/// <param name="Noticeable"></param>
public sealed record PlayerState(double Favor, IReadOnlyList<KeyValuePair<string, int>> Attempts, IReadOnlyList<HelpCall> Open,
    IReadOnlyList<KeyValuePair<string, string>>? Given = null, IReadOnlyList<PlayerHelp>? Helps = null,
    IReadOnlyList<KeyValuePair<string, IReadOnlyList<string>>>? Noticeable = null);

/// <summary>A help of the player that reached an inhabitant (B3057): a gift or a moved thing used for a need.</summary>
/// <param name="InhabitantId">Who was helped.</param>
/// <param name="Need">With which need (vocabulary id).</param>
/// <param name="Tick">When.</param>
public sealed record PlayerHelp(string InhabitantId, string Need, long Tick);

/// <summary>
/// The player's part of the world (B6 R8/R9, F5238, a world system):
/// <list type="bullet">
/// <item>Favour grows back slowly up to its maximum; interventions cost favour (all values from
/// content/player/favor.json).</item>
/// <item>Futile effort: when a search action (data) ends while a need is pressing and nothing in
/// sight seems to help (by the inhabitant's own beliefs), that is a futile attempt. After enough attempts the core
/// checks against the truth whether a helping thing is really missing nearby; only then a call for
/// help opens (event <see cref="HelpNeeded"/>). Otherwise the inhabitant is to search on.</item>
/// <item>Gifts: the player places an object (command <see cref="PlaceGift"/>); it belongs to nobody,
/// so any inhabitant may perceive and take it.</item>
/// <item>B3057 (A2812): a gift or a thing the hand moved helps when an inhabitant's action on it for a need the
/// routine searches for ends with an effect - counted once per thing (event <see cref="PlayerHelped"/>). Its trust
/// and respect towards the player grow by the data's curve over that inhabitant's helps in the window (rare help
/// works strongly, frequent help hardly), and frequent help with a need weakens the own search for it
/// (<see cref="SearchFactor"/>, never 0). No faith value of its own; gift_rules.json <c>help</c>, left out = none.</item>
/// </list>
/// Rules and thresholds come from content/player/gift_rules.json; the code names no need or object.
/// </summary>
public sealed class PlayerSystem : IWorldSystem
{
    /// <summary>Event: a call for help opened (InhabitantId = who, Detail = need).</summary>
    public const string HelpNeeded = "help_needed";

    /// <summary>Event: a gift or a moved thing helped an inhabitant (TargetId = the thing, Detail = the need; B3057).</summary>
    public const string PlayerHelped = "player_helped";

    /// <summary>Event: the player placed a gift (TargetId = the new object, Detail = its type).</summary>
    public const string GiftPlaced = "gift_placed";

    /// <summary>
    /// Event (A3133, B6 R8, GWTL #52548): a thing the player placed or moved came into an inhabitant's sight for the first time -
    /// once per inhabitant and thing (target = the thing, detail = its type). A perception only: nothing reacts to it.
    /// </summary>
    public const string Noticed = "noticed";

    /// <summary>Command kind: place a gift (TypeId, X, Z).</summary>
    public const string PlaceGift = "place_gift";

    /// <summary>Command kind: the player's hand moves a thing (ObjectId, X, Z; B6 R22, A1539).</summary>
    public const string MoveObject = "move_object";

    /// <summary>Event: the hand moved a thing (TargetId = the thing, Detail = its type).</summary>
    public const string ObjectMoved = "object_moved";

    /// <summary>Reason: the thing cannot be moved by the hand (not movable, held, worn, not there - or an inhabitant).</summary>
    public const string ReasonNotMovable = "msg.command.not_movable";

    /// <summary>Reason: the target lies farther than the hand reaches.</summary>
    public const string ReasonTooFar = "msg.command.too_far";

    /// <summary>Reason: another thing lies at the target.</summary>
    public const string ReasonPlaceTaken = "msg.command.place_taken";

    /// <summary>Reason: nobody can walk to the target (the sea, a cliff top) - review GW3 #577.</summary>
    public const string ReasonUnreachable = "msg.command.unreachable";

    /// <summary>
    /// Whether some inhabitant can walk to a place (the map's walkable areas, set by the host); null = no map, every place.
    /// A gift or a moved thing never lands where nobody can reach it (review GW3 #577).
    /// </summary>
    public Func<Position, bool>? Reachable { get; set; }

    /// <summary>
    /// Command kind: the start favour of a new world (Amount), allowed only before the first tick. As a
    /// command it is in the log, so a replay from seed and log starts with the same favour (GW1 #67 N1).
    /// </summary>
    public const string StartFavorCommand = "start_favor";

    /// <summary>Reason: the start favour can only be set before the world runs.</summary>
    public const string ReasonAlreadyStarted = "msg.command.already_started";

    /// <summary>Reason: not enough favour.</summary>
    public const string ReasonNoFavor = "msg.command.no_favor";

    /// <summary>Reason: the type is not in the object catalog.</summary>
    public const string ReasonUnknownType = "msg.command.unknown_type";

    /// <summary>Reason: too close to an inhabitant.</summary>
    public const string ReasonTooClose = "msg.command.too_close";

    /// <summary>Reason: no position given.</summary>
    public const string ReasonNoPosition = "msg.command.no_position";

    private const string GiftIntervention = "gift";
    /// <summary>The favour intervention of the hand (its cost in favor.json; the controls show it).</summary>
    public const string MoveIntervention = "move";

    private readonly GiftRules _rules;
    private readonly FavorSettings _favor;
    private readonly UtilityWeights _weights;
    private readonly UtilityBrain _brain;
    private readonly InhabitantsSystem _inhabitants;
    private readonly WorldObjects _objects;
    private readonly int _ticksPerHour;
    private readonly SortedDictionary<string, int> _attempts = new(StringComparer.Ordinal);
    private readonly List<HelpCall> _open = [];
    private readonly SortedDictionary<string, string> _given = new(StringComparer.Ordinal);
    private readonly List<PlayerHelp> _helps = [];

    // A3133: the things the player placed or moved while they last, each with who has noticed it (id order).
    private readonly SortedDictionary<string, SortedSet<string>> _noticeable = new(StringComparer.Ordinal);
    private bool _started;

    /// <summary>Creates the system; favour starts at the middle start option until the world sets it.</summary>
    public PlayerSystem(GiftRules rules, FavorSettings favor, UtilityWeights weights, UtilityBrain brain, InhabitantsSystem inhabitants, WorldObjects objects, int ticksPerHour)
    {
        _rules = rules ?? throw new ArgumentNullException(nameof(rules));
        _favor = favor ?? throw new ArgumentNullException(nameof(favor));
        _weights = weights ?? throw new ArgumentNullException(nameof(weights));
        _brain = brain ?? throw new ArgumentNullException(nameof(brain));
        _inhabitants = inhabitants ?? throw new ArgumentNullException(nameof(inhabitants));
        _objects = objects ?? throw new ArgumentNullException(nameof(objects));
        _ticksPerHour = ticksPerHour;
        var options = favor.StartOptions.ToList();
        Favor = options.Count == 0 ? favor.Maximum : options[options.Count / 2];
    }

    /// <inheritdoc/>
    public string Name => "player";

    /// <summary>Current favour (0..maximum).</summary>
    public double Favor { get; private set; }

    /// <summary>
    /// The relationship an inhabitant starts with towards the player before anything happened (the knowledge data's
    /// start, set by the host); the help adds to it like the voice does (ConversationSystem.PlayerId).
    /// </summary>
    public Relation RelationStart { get; set; } = new(0.5, 0.5, 0.5);

    /// <summary>The world's current tick, for the help window of <see cref="SearchFactor"/> (set by the host).</summary>
    public Func<long>? Clock { get; set; }

    /// <summary>The player's helps within the window, oldest first (B3057).</summary>
    public IReadOnlyList<PlayerHelp> Helps => _helps;

    /// <summary>
    /// B3057 (A2812): the factor on an inhabitant's own search for a need - the data's search curve over the helps with
    /// that need in the window; 1 without help data or help.
    /// </summary>
    public double SearchFactor(string inhabitantId, string need)
    {
        if (_rules.Help is not { } help || _helps.Count == 0)
        {
            return 1.0;
        }

        // Review GW1/GWTL #663: the world's own tick, the same in a running and in a loaded world (no state of its own).
        var now = Clock?.Invoke() ?? 0;
        var window = WindowTicks(help);
        var count = 0;
        foreach (var h in _helps)
        {
            if (h.InhabitantId == inhabitantId && h.Need == need && now - h.Tick < window)
            {
                count++;
            }
        }

        return At(help.SearchCurve, count);
    }

    /// <summary>Open calls for help, oldest first.</summary>
    public IReadOnlyList<HelpCall> Open => _open;

    /// <summary>Futile attempts of an inhabitant for a need so far (read only, e.g. for help suggestions).</summary>
    public int AttemptsOf(string inhabitantId, string need) => _attempts.GetValueOrDefault(inhabitantId + "|" + need);

    /// <summary>Whether the favour pays for an intervention now.</summary>
    public bool CanAfford(string intervention) => Favor + 1e-9 >= CostOf(intervention);

    /// <summary>Takes the cost of an intervention (checked before with <see cref="CanAfford"/>).</summary>
    public void Spend(string intervention) => Favor = Math.Max(0, Favor - CostOf(intervention));

    /// <summary>Gives the cost of an intervention back (e.g. a conversation without answer), up to the maximum.</summary>
    public void Refund(string intervention) => Favor = Math.Min(_favor.Maximum, Favor + CostOf(intervention));

    /// <summary>Favour cost of an intervention (0 if the data has none).</summary>
    public double CostOf(string intervention) => _favor.Costs.FirstOrDefault(c => c.Intervention == intervention)?.Cost1 ?? 0;

    /// <summary>Checks a start favour command (before the first tick, a start option of the data).</summary>
    public CommandResult CheckStartFavor(PlayerCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (_started)
        {
            return new CommandResult(false, ReasonAlreadyStarted);
        }

        return command.Amount is { } amount && _favor.StartOptions.Contains(amount) ? new CommandResult(true, null) : new CommandResult(false, ReasonUnknownType);
    }

    /// <summary>Applies the start favour (from the command log at the first tick).</summary>
    public void ApplyStartFavor(World world, PlayerCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.Amount is { } amount && _favor.StartOptions.Contains(amount))
        {
            Favor = amount;
        }
    }

    /// <summary>Sets the start favour of a new world directly (tests); worlds use the command.</summary>
    public void SetStartFavor(int favor)
    {
        if (!_favor.StartOptions.Contains(favor))
        {
            throw new ArgumentOutOfRangeException(nameof(favor), favor, "not a start option of favor.json");
        }

        Favor = favor;
    }

    /// <summary>
    /// Checks a gift command without changing anything (the UI shows the reason). Walkable ground is not
    /// checked yet: the island terrain query comes with B2 (GW1 review #67 S3).
    /// </summary>
    public CommandResult Check(PlayerCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.X is not { } x || command.Z is not { } z)
        {
            return new CommandResult(false, ReasonNoPosition);
        }

        if (command.TypeId is null || !_objects.Catalog.Contains(command.TypeId))
        {
            return new CommandResult(false, ReasonUnknownType);
        }

        var min = _rules.MinDistanceToInhabitantM;
        if (_inhabitants.All.Any(i => DistanceSquared(i.Position, new Position(x, z)) < min * min))
        {
            return new CommandResult(false, ReasonTooClose);
        }

        if (Reachable?.Invoke(new Position(x, z)) == false)
        {
            return new CommandResult(false, ReasonUnreachable);
        }

        return Favor + 1e-9 < CostOf(GiftIntervention) ? new CommandResult(false, ReasonNoFavor) : new CommandResult(true, null);
    }

    /// <summary>
    /// Checks a move of the hand (B6 R22): a thing of the movable property, in nobody's hand or on nobody's body, at most
    /// the data's distance from where it lies, onto a place with no other thing near and no inhabitant too near, and
    /// enough favour. An inhabitant's id is no thing: inhabitants are never moved.
    /// </summary>
    public CommandResult CheckMove(PlayerCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.X is not { } x || command.Z is not { } z)
        {
            return new CommandResult(false, ReasonNoPosition);
        }

        if (_rules.Hand is not { } hand || command.ObjectId is not { } id || !_objects.TryGet(id, out var thing)
            || !_objects.Catalog.HasProperty(thing.TypeId, hand.MovableProperty) || _objects.HeldBy(id) is not null
            || _inhabitants.All.Any(i => i.Worn == id)
            || thing.In is not null)
        {
            // A3315: what stands in a container is moved with the container.
            return new CommandResult(false, ReasonNotMovable);
        }

        var to = new Position(x, z);
        if (DistanceSquared(thing.Position, to) > hand.MaxMoveM * hand.MaxMoveM)
        {
            return new CommandResult(false, ReasonTooFar);
        }

        if (Reachable?.Invoke(to) == false)
        {
            return new CommandResult(false, ReasonUnreachable);
        }

        var min = _rules.MinDistanceToInhabitantM;
        if (_inhabitants.All.Any(i => DistanceSquared(i.Position, to) < min * min))
        {
            return new CommandResult(false, ReasonTooClose);
        }

        var near = new List<WorldObject>();
        _objects.Within(to, hand.FreeRadiusM, near);
        if (near.Any(o => o.Id != id && o.In != id))
        {
            return new CommandResult(false, ReasonPlaceTaken);
        }

        return Favor + 1e-9 < CostOf(MoveIntervention) ? new CommandResult(false, ReasonNoFavor) : new CommandResult(true, null);
    }

    /// <summary>Applies a checked move of the hand at the tick it takes effect (checked again: things change).</summary>
    public void ApplyMove(World world, PlayerCommand command)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(command);
        if (!CheckMove(command).Accepted)
        {
            return;
        }

        Favor -= CostOf(MoveIntervention);
        var id = command.ObjectId!;
        _objects.Move(id, new Position(command.X!.Value, command.Z!.Value));
        _objects.TryGet(id, out var moved);
        if (moved is not null)
        {
            Give(id, moved.TypeId);
            _noticeable.TryAdd(id, new SortedSet<string>(StringComparer.Ordinal));
        }

        _inhabitants.Report(new WorldEvent(ObjectMoved, world.Tick, string.Empty, null, id) { Detail = moved?.TypeId });
    }

    /// <summary>Applies a checked gift command (called by the decisions system at the tick it takes effect).</summary>
    public void Apply(World world, PlayerCommand command)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(command);
        if (!Check(command).Accepted)
        {
            // Conditions can change between submitting and the tick (favour spent, inhabitant moved).
            return;
        }

        Favor -= CostOf(GiftIntervention);
        var gift = _objects.Spawn(command.TypeId!, new Position(command.X!.Value, command.Z!.Value));
        Give(gift.Id, gift.TypeId);
        _noticeable.TryAdd(gift.Id, new SortedSet<string>(StringComparer.Ordinal));
        _inhabitants.Report(new WorldEvent(GiftPlaced, world.Tick, string.Empty, null, gift.Id) { Detail = gift.TypeId });
    }

    /// <inheritdoc/>
    public void Advance(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        _started = true;
        Favor = Math.Min(_favor.Maximum, Favor + (_favor.RegrowPerHour / _ticksPerHour));
        var expiry = (long)(_rules.SuggestionExpiryHours * _ticksPerHour);
        _open.RemoveAll(c => world.Tick - c.Tick >= expiry);
        Notice(world);
        Helped(world);

        // Only searching counts as effort (search_actions of the data), not sleeping or resting.
        var finished = _inhabitants.Events
            .Where(e => e.Tick == world.Tick && e.Kind == InhabitantsSystem.ActionFinished && e.Action is not null && _rules.SearchActions.Contains(e.Action))
            .Select(e => e.InhabitantId)
            .ToHashSet(StringComparer.Ordinal);
        // The needs to look at are the same for everybody (data), so they are listed once per tick.
        var candidates = PressingCandidates().ToList();
        foreach (var inhabitant in _inhabitants.All)
        {
            foreach (var need in candidates)
            {
                var value = inhabitant.Needs.GetValueOrDefault(need, 1.0);
                if (value >= _rules.UrgentBelow)
                {
                    // Satisfied again: effort and the call are over (nothing to take away while nothing is kept).
                    if (_attempts.Count > 0)
                    {
                        _attempts.Remove(inhabitant.Id + "|" + need);
                    }

                    if (_open.Count > 0)
                    {
                        DropCalls(inhabitant.Id, need);
                    }

                    continue;
                }

                if (!finished.Contains(inhabitant.Id) || SeemsHelpful(inhabitant, need))
                {
                    continue;
                }

                var key = inhabitant.Id + "|" + need;
                var attempts = _attempts.GetValueOrDefault(key) + 1;
                _attempts[key] = attempts;
                if (attempts >= _rules.FutileAttemptsThreshold
                    && _open.Count < _rules.MaxOpenSuggestions
                    && !HasCall(inhabitant.Id, need)
                    && ReallyMissing(inhabitant, need))
                {
                    _open.Add(new HelpCall(inhabitant.Id, need, world.Tick));
                    _inhabitants.Report(new WorldEvent(HelpNeeded, world.Tick, inhabitant.Id, null, null) { Detail = need });
                }
            }
        }
    }

    /// <inheritdoc/>
    public void WriteState(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        hasher.Write(Favor).Write(_attempts.Count);
        foreach (var (key, count) in _attempts)
        {
            hasher.Write(key).Write(count);
        }

        hasher.Write(_open.Count);
        foreach (var call in _open)
        {
            hasher.Write(call.InhabitantId).Write(call.Need).Write(call.Tick);
        }

        // B3057: only once the player gave something, so worlds without keep their hashes.
        if (_given.Count > 0 || _helps.Count > 0)
        {
            hasher.Write("help").Write(_given.Count);
            foreach (var (id, type) in _given)
            {
                hasher.Write(id).Write(type);
            }

            hasher.Write(_helps.Count);
            foreach (var h in _helps)
            {
                hasher.Write(h.InhabitantId).Write(h.Need).Write(h.Tick);
            }
        }

        // A3133: only while a thing of the player lasts, so worlds without keep their hashes.
        if (_noticeable.Count > 0)
        {
            hasher.Write("noticed").Write(_noticeable.Count);
            foreach (var (id, by) in _noticeable)
            {
                hasher.Write(id).Write(by.Count);
                foreach (var who in by)
                {
                    hasher.Write(who);
                }
            }
        }
    }

    /// <summary>The state to save.</summary>
    public PlayerState Capture() => new(Favor, [.. _attempts], [.. _open], _given.Count == 0 ? null : [.. _given], _helps.Count == 0 ? null : [.. _helps],
        _noticeable.Count == 0 ? null : [.. _noticeable.Select(n => new KeyValuePair<string, IReadOnlyList<string>>(n.Key, [.. n.Value]))]);

    /// <summary>Restores a saved state (null = a save game from before the player system: defaults).</summary>
    public void Restore(PlayerState? state)
    {
        if (state is null)
        {
            return;
        }

        Favor = state.Favor;
        _started = true;
        _attempts.Clear();
        foreach (var (key, count) in state.Attempts)
        {
            _attempts[key] = count;
        }

        _open.Clear();
        _open.AddRange(state.Open);
        _given.Clear();
        foreach (var (id, type) in state.Given ?? [])
        {
            _given[id] = type;
        }

        _helps.Clear();
        _helps.AddRange(state.Helps ?? []);
        _noticeable.Clear();
        foreach (var (id, by) in state.Noticeable ?? [])
        {
            _noticeable[id] = new SortedSet<string>(by, StringComparer.Ordinal);
        }
    }

    /// <summary>
    /// A3133: who of the awake inhabitants sees a thing of the player for the first time now (within its sight from where it
    /// stands) - reported once per inhabitant and thing; a thing that is gone is forgotten here.
    /// </summary>
    private void Notice(World world)
    {
        if (_noticeable.Count == 0)
        {
            return;
        }

        foreach (var (id, by) in _noticeable.ToList())
        {
            if (!_objects.TryGet(id, out var thing))
            {
                _noticeable.Remove(id);
                continue;
            }

            foreach (var inhabitant in _inhabitants.All)
            {
                var sight = _inhabitants.SightRadiusMAt(inhabitant.Position);
                if (by.Contains(inhabitant.Id) || _inhabitants.IsAsleep(inhabitant) || DistanceSquared(inhabitant.Position, thing.Position) > sight * sight)
                {
                    continue;
                }

                by.Add(inhabitant.Id);
                _inhabitants.Report(new WorldEvent(Noticed, world.Tick, inhabitant.Id, null, id) { Detail = thing.TypeId, TargetType = thing.TypeId });
            }
        }
    }

    /// <summary>B3057: remembers a thing the player put there, until it helped someone (only with help data).</summary>
    private void Give(string id, string typeId)
    {
        if (_rules.Help is not null)
        {
            _given[id] = typeId;
        }
    }

    /// <summary>
    /// B3057 (A2812): the actions that ended this tick on a thing the player gave, with an effect, for a need the routine
    /// searches for (data). Each thing helps once; trust and respect towards the player grow by the curve over the
    /// inhabitant's helps before it in the window. Old helps leave the window.
    /// </summary>
    private void Helped(World world)
    {
        if (_rules.Help is not { } help)
        {
            return;
        }

        var window = WindowTicks(help);
        _helps.RemoveAll(h => world.Tick - h.Tick >= window);
        if (_given.Count == 0)
        {
            return;
        }

        // Collected first: the help is reported into the same list.
        var finished = _inhabitants.Events.Where(e => e.Tick == world.Tick && e.Kind == InhabitantsSystem.ActionFinished).ToList();
        foreach (var e in finished)
        {
            if (e.Action is not { } action
                || e.TargetId is not { } id || !_given.TryGetValue(id, out _)
                || e.Outcome is not { } outcome || ActionOutcomes.WithoutEffect(outcome)
                || NeedOf(action) is not { } need
                || _inhabitants.All.FirstOrDefault(i => i.Id == e.InhabitantId) is not { } inhabitant)
            {
                continue;
            }

            _given.Remove(id);
            var before = _helps.Count(h => h.InhabitantId == inhabitant.Id);
            _helps.Add(new PlayerHelp(inhabitant.Id, need, world.Tick));
            var strength = At(help.Curve, before);
            var r = inhabitant.Relationships.Get(ConversationSystem.PlayerId, RelationStart);
            inhabitant.Relationships.Set(ConversationSystem.PlayerId, new Relation(
                r.Affection,
                Math.Clamp(r.Trust + (help.Trust * strength), 0, 1),
                Math.Clamp(r.Respect + (help.Respect * strength), 0, 1)));
            _inhabitants.Report(new WorldEvent(PlayerHelped, world.Tick, inhabitant.Id, action, id) { Detail = need });
        }
    }

    /// <summary>The need an action serves where the routine searches for it (the first such consideration of the data), or null.</summary>
    private string? NeedOf(string action) =>
        _weights.Considerations.FirstOrDefault(c => c.Action == action && c.Need is not null && c.TargetProperty is not null && c.SearchAction is not null)?.Need;

    private long WindowTicks(GiftHelpSettings help) => Math.Max(1, (long)Math.Round(help.WindowHours * _ticksPerHour));

    /// <summary>The curve's value for a count; the last value holds beyond the end.</summary>
    private static double At(ICollection<double> curve, int count) =>
        curve.Count == 0 ? 1.0 : curve.ElementAt(Math.Min(count, curve.Count - 1));

    /// <summary>Whether a call for help of the inhabitant for the need is open.</summary>
    private bool HasCall(string inhabitantId, string need)
    {
        foreach (var call in _open)
        {
            if (call.InhabitantId == inhabitantId && call.Need == need)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Takes the inhabitant's open calls for help for the need away.</summary>
    private void DropCalls(string inhabitantId, string need) => _open.RemoveAll(c => c.InhabitantId == inhabitantId && c.Need == need);

    /// <summary>Needs that something in the world can satisfy (considerations with a target property).</summary>
    private IEnumerable<string> PressingCandidates() =>
        // Only a need the routine searches for (search_action): a call for help follows futile searching,
        // and without a search action nothing the inhabitant does is a search for the need (D9: a made
        // thing is used for purpose where it stands; no gift could help with it either).
        _weights.Considerations.Where(c => c.Need is not null && c.TargetProperty is not null && c.SearchAction is not null).Select(c => c.Need!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);

    /// <summary>
    /// By its own beliefs: can the inhabitant aim at anything that might help with the need? The same things
    /// the routine chooses among (<see cref="InhabitantsSystem.InAim"/>): what it sees and, while the
    /// weather shortens the sight, the places it remembers within the usual radius (B2594), so someone
    /// walking to the water it knows in the fog does not count as seeing nothing that helps.
    /// </summary>
    private bool SeemsHelpful(Inhabitant inhabitant, string need)
    {
        var seen = _inhabitants.InAim(inhabitant);
        return _weights.Considerations
            .Where(c => c.Need == need && c.TargetProperty is not null && c.SleepPlace is null)
            .Any(c => seen.Any(o => _brain.BeliefFactor(inhabitant, o.TypeId, c.TargetProperty!) > 0));
    }

    /// <summary>The truth: is no object that really helps (target property, none to avoid) within the search distance?</summary>
    private bool ReallyMissing(Inhabitant inhabitant, string need)
    {
        var radius = _rules.MissingRadiusM;
        return !_weights.Considerations
            .Where(c => c.Need == need && c.TargetProperty is not null && c.SleepPlace is null)
            .Any(c => _objects.All.Any(o =>
                DistanceSquared(inhabitant.Position, o.Position) <= radius * radius
                && _objects.Catalog.HasProperty(o.TypeId, c.TargetProperty!)
                && !c.AvoidProperties.Any(p => _objects.Catalog.HasProperty(o.TypeId, p))));
    }

    private static double DistanceSquared(Position a, Position b) => ((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z));
}
