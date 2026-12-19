using GlassWorld.Contracts;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Inhabitants;

/// <summary>A1392 PR4: a pain as saved - who, where (body part), how strong, what caused it (or null) and since when.</summary>
public sealed record HeldPain(string Who, string Place, double Strength, string? Cause, long SinceTick);

/// <summary>A1392 PR4: a while of care - who is careful with which action until when (from a remembered pain).</summary>
public sealed record HeldCare(string Who, string Action, long UntilTick);

/// <summary>A1392 PR4: the pain system's saved state.</summary>
public sealed record PainState(IReadOnlyList<HeldPain> Pains, IReadOnlyList<HeldCare>? Care = null, IReadOnlyList<HeldWonder>? Wonders = null);

/// <summary>A3118: a first, unknown feeling an inhabitant has not yet asked about - the felt condition and where.</summary>
public sealed record HeldWonder(string Who, string Condition, string? Place);

/// <summary>A1392 PR4: a pain for the presentation (R14, B2501: stars, an ouch bubble, limping - never blood).</summary>
public sealed record FeltPain(string Place, double Strength);

/// <summary>
/// A1392 PR4 (B9 R14, TH171): pain, comic and gentle. A pain is a value of its own - strength, cause and place - that begins
/// with an event of the data and eases at the data's rate. Which events hurt, how much, where and what follows (moods, the
/// relation to another who caused it) is data: the code fixes no reaction (frame, not outcome). The first pain is unknown -
/// the core gives it no meaning (the decider sees how it feels, the inhabitant learns by asking, the consequence and
/// remembering, B4a); one who already remembers a pain is careful for a while with what it did when it hurt. Never deadly:
/// pain touches no health itself, and health lost through others keeps the data's floor (the stores, B2472). Deterministic:
/// events in the order they come, inhabitants and places in ordinal order, hourly easing spread over the ticks.
/// </summary>
public sealed class PainSystem : IWorldSystem, IOptionalWorldState
{
    /// <summary>Event: it hurts (inhabitant = who, target = the cause or none, detail = the place).</summary>
    public const string PainFelt = "pain_felt";

    /// <summary>Event: a pain eased away (inhabitant = who, detail = the place).</summary>
    public const string PainEased = "pain_eased";

    private const double DefaultEndsBelow = 0.01;
    private static readonly Objects.Relation NoRelation = new(-1, -1, -1);
    private readonly LifePain _data;
    private readonly InhabitantsSystem _inhabitants;
    private readonly long _ticksPerHour;
    private readonly SortedDictionary<(string Who, string Place), HeldPain> _pains = new(Ordinal);
    private readonly SortedDictionary<(string Who, string Action), long> _care = new(Ordinal);
    private readonly SortedDictionary<string, HeldWonder> _wonders = new(StringComparer.Ordinal);

    /// <summary>Creates the system; it listens to the inhabitants' events for the data's hurts.</summary>
    public PainSystem(LifePain data, InhabitantsSystem inhabitants, long ticksPerHour)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _inhabitants = inhabitants ?? throw new ArgumentNullException(nameof(inhabitants));
        _ticksPerHour = Math.Max(1, ticksPerHour);
        _inhabitants.Reported += Observe;
    }

    private static Comparer<(string, string)> Ordinal { get; } = Comparer<(string, string)>.Create(
        static (x, y) => string.CompareOrdinal(x.Item1, y.Item1) is var first and not 0 ? first : string.CompareOrdinal(x.Item2, y.Item2));

    /// <inheritdoc/>
    public string Name => "pain";

    /// <inheritdoc/>
    public bool HasState => _pains.Count > 0 || _care.Count > 0 || _wonders.Count > 0;

    /// <summary>The event kinds the data mark as caused by another (for the stores' health floor).</summary>
    public IReadOnlySet<string> ByOtherEvents => _data.ByEvent.Where(h => h.ByOther == true).Select(h => h.Event).ToHashSet(StringComparer.Ordinal);

    /// <summary>The data's floor for health lost through others (permille).</summary>
    public int OthersHealthFloor => _data.OthersHealthFloorPermille;

    /// <summary>The pains of an inhabitant now, by place (ordinal).</summary>
    public IReadOnlyList<HeldPain> Of(string inhabitantId) => [.. _pains.Values.Where(p => p.Who == inhabitantId)];

    /// <summary>The pains of an inhabitant for the presentation.</summary>
    public IReadOnlyList<FeltPain> ForView(string inhabitantId) => [.. Of(inhabitantId).Select(p => new FeltPain(p.Place, p.Strength))];

    /// <summary>How it feels (contract FeltCondition): the data's felt condition at each place, the strength as severity - never the cause.</summary>
    public IReadOnlyList<FeltCondition> Felt(string inhabitantId) =>
        [.. Of(inhabitantId).Select(p => new FeltCondition { Condition = _data.FeltCondition, Severity = Math.Clamp(p.Strength, 0, 1), SinceTick = p.SinceTick, BodyPart = p.Place })];

    /// <summary>
    /// The routine's factor for an action of an inhabitant: the data's careful factor while it is careful with it (after a pain
    /// it already knew), else 1.
    /// </summary>
    public double CarefulFactor(string inhabitantId, string action, long tick) =>
        _care.TryGetValue((inhabitantId, action), out var until) && tick < until ? _data.Careful.Factor : 1.0;

    /// <summary>
    /// Whether an inhabitant remembers a pain: its memory holds a first pain_felt (B4a: remembering is how it learns). Set by the
    /// host; null = nobody does.
    /// </summary>
    public Func<Inhabitant, bool>? Remembers { get; set; }

    /// <summary>
    /// A3118 (TH171): the first, unknown pain of the inhabitant it has not yet been asked about (the felt condition and the
    /// place), or null. It stays until <see cref="Asked"/>, even when the pain itself has eased: the first pain stays the occasion.
    /// </summary>
    public HeldWonder? WonderOf(string inhabitantId) => _wonders.GetValueOrDefault(inhabitantId);

    /// <summary>A3118: the question about the first pain is made - it is not asked again.</summary>
    public void Asked(string inhabitantId) => _wonders.Remove(inhabitantId);

    /// <summary>Lets an inhabitant feel a hurt of the data now (also for tests): the stronger pain at the place counts.</summary>
    public void Hurt(World world, Inhabitant who, PainByEvent hurt, string? cause, string? doing)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(who);
        ArgumentNullException.ThrowIfNull(hurt);
        Feel(world.Tick, who, hurt, cause, doing);
    }

    /// <inheritdoc/>
    public void Advance(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        foreach (var key in _care.Where(c => world.Tick >= c.Value).Select(c => c.Key).ToList())
        {
            _care.Remove(key);
        }

        // A3118 (review GWTL #51962): a wonder of one who has died or gone is not asked any more.
        foreach (var who in _wonders.Keys.Where(w => !_inhabitants.TryGet(w, out _)).ToList())
        {
            _wonders.Remove(who);
        }

        if (_pains.Count == 0)
        {
            return;
        }

        var ends = _data.EndsBelow ?? DefaultEndsBelow;
        var step = _data.DecayPerHour / _ticksPerHour;
        foreach (var (key, pain) in _pains.ToList())
        {
            if (!_inhabitants.TryGet(pain.Who, out _))
            {
                _pains.Remove(key);
                continue;
            }

            var strength = pain.Strength - step;
            if (strength < ends)
            {
                _pains.Remove(key);
                _inhabitants.Report(new WorldEvent(PainEased, world.Tick, pain.Who, null, null) { Detail = pain.Place });
                continue;
            }

            _pains[key] = pain with { Strength = strength };
        }
    }

    /// <inheritdoc/>
    public void WriteState(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        if (!HasState)
        {
            return;
        }

        hasher.Write("pain").Write(_pains.Count);
        foreach (var p in _pains.Values)
        {
            hasher.Write(p.Who).Write(p.Place).Write(p.Strength).Write(p.Cause ?? string.Empty).Write(p.SinceTick);
        }

        hasher.Write(_care.Count);
        foreach (var ((who, action), until) in _care)
        {
            hasher.Write(who).Write(action).Write(until);
        }

        if (_wonders.Count > 0)
        {
            hasher.Write("wonders").Write(_wonders.Count);
            foreach (var w in _wonders.Values)
            {
                hasher.Write(w.Who).Write(w.Condition).Write(w.Place ?? string.Empty);
            }
        }
    }

    /// <summary>The state to save.</summary>
    public PainState Capture() => new(
        [.. _pains.Values],
        _care.Count > 0 ? [.. _care.Select(c => new HeldCare(c.Key.Who, c.Key.Action, c.Value))] : null,
        _wonders.Count > 0 ? [.. _wonders.Values] : null);

    /// <summary>Restores a saved state (null: none).</summary>
    public void Restore(PainState? state)
    {
        _pains.Clear();
        _care.Clear();
        _wonders.Clear();
        foreach (var p in state?.Pains ?? [])
        {
            _pains[(p.Who, p.Place)] = p;
        }

        foreach (var c in state?.Care ?? [])
        {
            _care[(c.Who, c.Action)] = c.UntilTick;
        }

        foreach (var w in state?.Wonders ?? [])
        {
            _wonders[w.Who] = w;
        }
    }

    private void Observe(WorldEvent e)
    {
        if (e.Kind is PainFelt or PainEased || e.InhabitantId.Length == 0 || !_inhabitants.TryGet(e.InhabitantId, out var who))
        {
            return;
        }

        foreach (var hurt in _data.ByEvent)
        {
            if (hurt.Event != e.Kind || (hurt.Action is { } action && e.Action != action))
            {
                continue;
            }

            Feel(e.Tick, who, hurt, hurt.ByOther == true ? e.TargetId : null, e.Action ?? who.Activity?.Action);
        }
    }

    private void Feel(long tick, Inhabitant who, PainByEvent hurt, string? cause, string? doing)
    {
        // Remembering comes before this pain: the first one is unknown, a later one makes it careful (B4a).
        var known = Remembers?.Invoke(who) == true;
        var key = (who.Id, hurt.Place);
        var strength = Math.Clamp(hurt.Strength, 0, 1);
        if (!_pains.TryGetValue(key, out var had) || had.Strength < strength)
        {
            _pains[key] = new HeldPain(who.Id, hurt.Place, strength, cause, had?.SinceTick ?? tick);
        }

        foreach (var (mood, delta) in hurt.Moods ?? new Dictionary<string, double>())
        {
            if (who.Moods.TryGetValue(mood, out var value))
            {
                who.Moods[mood] = Math.Clamp(value + delta, 0, 1);
            }
        }

        // R5: one who caused it is trusted and liked less - only another inhabitant it already has a relation to (an animal or
        // a thing has none); the relationship set clamps to 0..1.
        if (hurt.Relation is { } change && cause is not null && cause != who.Id && who.Relationships.Get(cause, NoRelation) is var r && r != NoRelation)
        {
            who.Relationships.Set(cause, r with { Trust = r.Trust + (change.Trust ?? 0), Affection = r.Affection + (change.Affection ?? 0) });
        }

        if (known && doing is not null && _data.Careful.Hours > 0)
        {
            _care[(who.Id, doing)] = tick + ((long)_data.Careful.Hours * _ticksPerHour);
        }

        // A3118: the first pain is unknown - it becomes a question (if the decider data ask it), never a meaning of the core.
        if (!known)
        {
            _wonders.TryAdd(who.Id, new HeldWonder(who.Id, _data.FeltCondition, hurt.Place));
        }

        _inhabitants.Report(new WorldEvent(PainFelt, tick, who.Id, doing, cause) { Detail = hurt.Place });
    }
}
