using GlassWorld.Contracts;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Inhabitants;

/// <summary>A1392 PR1: an inhabitant that died - its id, name, when and why (neglect or age). Ids are never given again.</summary>
public sealed record SavedDeath(string Id, string? Name, long Tick, string Cause);

/// <summary>A1392 PR1: the life end system's saved state - since when each one has been fading without a break, and the dead.</summary>
public sealed record LifeEndState(IReadOnlyDictionary<string, long> FadingSince, IReadOnlyList<SavedDeath> Dead)
{
    /// <summary>A1392 PR2: the bodies and graves in the world; null without any.</summary>
    public IReadOnlyList<SavedRemains>? Remains { get; init; }
}

/// <summary>
/// A1392 PR2: a body or a grave - the thing, who it was, when an untended body fades (null: a grave, it stays), whether it is
/// covered and how many stones mark it.
/// </summary>
public sealed record SavedRemains(string Thing, string Who, string? Name, long? FadesAt, bool Covered, int Stones);

/// <summary>
/// A1392 PR1 (B9 R15, Leitbild): the ONE place in the core where a life ends - nowhere else. Exactly two ways, both gentle and
/// rare: an inhabitant fading (will to live below the model's fading_below) without a break for the data's days dies asleep;
/// old age lowers the will to live from the data's years on, into the same way. Never in the data's never_stages (baby,
/// toddler until F5765), never by an accident, a quarrel, drowning or a single event - there is no other path. The dead one
/// leaves the world (its id is never given again), a resting body of the data's type stays where it lay and fades gently
/// after the data's days; the event died names its cause chain. F5767 = B (Marcel 19.12.): with the data's neglect_ends_life
/// false only the age way ends a life - the fading count runs on and is saved, until A1816 brings health as the measure.
/// </summary>
public sealed class LifeEndSystem : IWorldSystem, IOptionalWorldState
{
    /// <summary>Event: an inhabitant died (inhabitant = the one who died, detail = the cause).</summary>
    public const string Died = "died";

    /// <summary>Cause: long neglect.</summary>
    public const string Neglect = "neglect";

    /// <summary>Cause: old age.</summary>
    public const string Age = "age";

    /// <summary>A1392 PR2: event - someone tried to wake a body; the world does not answer (inhabitant, target = the body, detail = who).</summary>
    public const string WokeNone = "woke_none";

    /// <summary>A1392 PR2: event - a body was covered (target = the body, detail = who).</summary>
    public const string Covered = "covered";

    /// <summary>A1392 PR2: event - a body was buried and is a grave now (target = the grave, detail = who).</summary>
    public const string Buried = "buried";

    /// <summary>A1392 PR2: event - a stone was set at a grave (target = the grave, detail = who).</summary>
    public const string StoneSet = "stone_set";

    /// <summary>A1392 PR2: event - an untended body faded away gently (target = the body that was, detail = who).</summary>
    public const string Faded = "body_faded";

    /// <summary>A1392 PR2: detail of a cancelled or refused action - its target is a body or a grave, which only the remains actions may touch.</summary>
    public const string RemainsProtected = "remains_protected";

    /// <summary>A1392 PR2: the action whose doing the world does not answer (waking a body).</summary>
    public const string Wake = "wake";

    /// <summary>A1392 PR2: the action that covers a body.</summary>
    public const string Cover = "cover";

    /// <summary>A1392 PR2: the action that makes a body a grave.</summary>
    public const string Bury = "bury";

    /// <summary>A1392 PR2: the action that marks a grave with a stone.</summary>
    public const string SetStone = "set_stone";

    /// <summary>A1392 PR2: detail of a cancelled bury - no pit near the body.</summary>
    public const string NoPit = "no_pit";

    private readonly LifeDeath _data;
    private readonly InhabitantsSystem _inhabitants;
    private readonly AgingSystem? _aging;
    private readonly long _ticksPerHour;
    private readonly long _ticksPerDay;
    private readonly Behaviour.Curve? _sensitivity;
    private readonly SortedDictionary<string, long> _fadingSince = new(StringComparer.Ordinal);
    private readonly List<SavedDeath> _dead = [];

    // A1392 PR2: the bodies and graves, by thing id.
    private readonly SortedDictionary<string, SavedRemains> _remains = new(StringComparer.Ordinal);

    /// <summary>Creates the system from the death data.</summary>
    public LifeEndSystem(LifeDeath data, InhabitantsSystem inhabitants, AgingSystem? aging, long ticksPerHour, long ticksPerDay)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _inhabitants = inhabitants ?? throw new ArgumentNullException(nameof(inhabitants));
        _aging = aging;
        _ticksPerHour = Math.Max(1, ticksPerHour);
        _ticksPerDay = Math.Max(1, ticksPerDay);
        _sensitivity = data.SensitivityByAge is { } points ? new Behaviour.Curve(points) : null;
    }

    /// <inheritdoc/>
    public string Name => "life_end";

    /// <inheritdoc/>
    public bool HasState => _fadingSince.Count > 0 || _dead.Count > 0 || _remains.Count > 0;

    /// <summary>Called when someone died, after the event and before the inhabitant leaves the world (the host drops its questions, partners ...).</summary>
    public Action<World, Inhabitant>? Leaving { get; set; }

    /// <summary>Lays the body down (type, place); set by the host.</summary>
    public Func<string, Position, WorldObject>? LayDown { get; set; }

    /// <summary>Takes a thing away (a body that faded); set by the host.</summary>
    public Action<string>? TakeAway { get; set; }

    /// <summary>A1392 PR2: the things near a place within a distance; set by the host.</summary>
    public Func<Position, double, IEnumerable<WorldObject>>? Near { get; set; }

    /// <summary>A1392 PR2: the bodies and graves in the world.</summary>
    public IReadOnlyCollection<SavedRemains> Remains => _remains.Values;

    /// <summary>A1392 PR2 (B2472): whether a thing is a body or a grave - by its type (the data's body_type and grave_type).</summary>
    public bool IsRemains(WorldObject? thing) =>
        thing is not null && ((_data.BodyType is { } body && thing.TypeId == body) || (_data.GraveType is { } grave && thing.TypeId == grave));

    /// <summary>
    /// A1392 PR2 (B2472): whether an action may take a thing as target as far as the dead are concerned - on a body or a grave
    /// only the data's remains actions, and those only there (the core's rule, at the offer, the answer and the doing).
    /// </summary>
    public bool Allows(string action, WorldObject? thing)
    {
        if (!IsRemains(thing))
        {
            return thing is null || !IsRemainsAction(action);
        }

        var atGrave = _data.GraveType is { } grave && thing!.TypeId == grave;
        return (atGrave ? _data.RemainsActions?.Grave : _data.RemainsActions?.Body)?.Contains(action) == true;
    }

    /// <summary>A1392 PR2: whether an action is one of the remains actions (offered at a body or grave without a need of its own).</summary>
    public bool IsRemainsAction(string action) => _data.RemainsActions is { } r && (r.Body.Contains(action) || r.Grave.Contains(action));

    /// <summary>The ones who died, in order.</summary>
    public IReadOnlyList<SavedDeath> Dead => _dead;

    /// <summary>Whether an id is one of the dead.</summary>
    public bool IsDead(string id) => _dead.Exists(d => d.Id == id);

    /// <summary>Since when an inhabitant has been fading without a break, or null.</summary>
    public long? FadingSince(string id) => _fadingSince.TryGetValue(id, out var since) ? since : null;

    /// <inheritdoc/>
    public void Advance(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (world.Tick % _ticksPerHour != 0)
        {
            return;
        }

        var dying = new List<(Inhabitant Who, string Cause)>();
        foreach (var inhabitant in _inhabitants.All)
        {
            var never = inhabitant.LifeStage is { } stage && _data.NeverStages.Contains(stage);
            var old = !never && _data.Age is { } age && _aging is not null && inhabitant.BornTick is { } born && _aging.AgeAt(born, world.Tick) >= age.FromYears;
            if (old)
            {
                // Old age (T4): the will to live sinks slowly, into the one way below.
                inhabitant.WillToLive = Math.Max(0.0, inhabitant.WillToLive - (_data.Age!.WillPerDay / 24.0));
            }

            if (never || !_inhabitants.IsFading(inhabitant))
            {
                _fadingSince.Remove(inhabitant.Id);
                continue;
            }

            _fadingSince.TryAdd(inhabitant.Id, world.Tick);
            // F5767 = B: with neglect_ends_life false only old age ends a life; the count runs on (saved), nobody dies of it.
            if ((old || NeglectEndsLife) && world.Tick - _fadingSince[inhabitant.Id] >= DaysUntilDeath(inhabitant, world.Tick) * _ticksPerDay)
            {
                dying.Add((inhabitant, old ? Age : Neglect));
            }
        }

        foreach (var (who, cause) in dying)
        {
            End(world, who, cause);
        }

        FadeBodies(world);
    }

    /// <summary>F5767 = B (Marcel 19.12.): whether long fading ends a life that is not old - the data's neglect_ends_life (omitted: true).</summary>
    public bool NeglectEndsLife => _data.NeglectEndsLife != false;

    /// <summary>
    /// B3098 (Marcel: 'the older, the more sensitive'): the days of fading without a break that end this inhabitant's life -
    /// the data's days times the sensitivity curve at its age (without an age or a curve: the data's days).
    /// </summary>
    public double DaysUntilDeath(Inhabitant inhabitant, long tick)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        var factor = _sensitivity is { } curve && _aging is not null && inhabitant.BornTick is { } born ? curve.At(_aging.AgeAt(born, tick)) : 1.0;
        return _data.FadingDaysUntilDeath * factor;
    }

    /// <inheritdoc/>
    public void WriteState(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        if (!HasState)
        {
            return;
        }

        hasher.Write("life_end").Write(_fadingSince.Count);
        foreach (var (id, since) in _fadingSince)
        {
            hasher.Write(id).Write(since);
        }

        hasher.Write(_dead.Count);
        foreach (var d in _dead)
        {
            hasher.Write(d.Id).Write(d.Name ?? string.Empty).Write(d.Tick).Write(d.Cause);
        }

        hasher.Write(_remains.Count);
        foreach (var r in _remains.Values)
        {
            hasher.Write(r.Thing).Write(r.Who).Write(r.Name ?? string.Empty).Write(r.FadesAt ?? -1).Write(r.Covered).Write(r.Stones);
        }
    }

    /// <summary>The state to save.</summary>
    public LifeEndState Capture() => new(new SortedDictionary<string, long>(_fadingSince, StringComparer.Ordinal), [.. _dead]) { Remains = _remains.Count > 0 ? [.. _remains.Values] : null };

    /// <summary>Restores a saved state (null: none).</summary>
    public void Restore(LifeEndState? state)
    {
        _fadingSince.Clear();
        _dead.Clear();
        _remains.Clear();
        foreach (var (id, since) in state?.FadingSince ?? new Dictionary<string, long>())
        {
            _fadingSince[id] = since;
        }

        _dead.AddRange(state?.Dead ?? []);
        foreach (var r in state?.Remains ?? [])
        {
            _remains[r.Thing] = r;
        }
    }

    private void End(World world, Inhabitant who, string cause)
    {
        var since = _fadingSince[who.Id];
        _inhabitants.Report(new WorldEvent(Died, world.Tick, who.Id, null, null)
        {
            Detail = cause,
            Causes = new EventCauses([], cause == Age ? "age_fading_days" : "fading_days", FromEvent: $"fading:{who.Id}@{since}"),
        });
        _dead.Add(new SavedDeath(who.Id, who.Name, world.Tick, cause));
        _fadingSince.Remove(who.Id);
        if (_data.BodyType is { } body && LayDown?.Invoke(body, who.Position) is { } laid)
        {
            _remains[laid.Id] = new SavedRemains(laid.Id, who.Id, who.Name, world.Tick + FadeTicks, Covered: false, Stones: 0);
        }

        Leaving?.Invoke(world, who);
        _inhabitants.RemoveDeceased(who.Id);
    }

    private long FadeTicks => (long)_data.BodyFadesAfterDays * _ticksPerDay;

    /// <summary>
    /// A1392 PR2: a remains action was carried out - the world answers only as the data say: waking brings no answer (it is
    /// noticed), covering covers (and the body counts as tended: its fading starts anew), burying needs a pit near and makes
    /// the body a grave (which stays), a stone marks a grave. Visiting changes nothing here (grief: PR3).
    /// </summary>
    public void Done(World world, string inhabitantId, string action, WorldObject thing)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(thing);
        if (!_remains.TryGetValue(thing.Id, out var r))
        {
            return;
        }

        switch (action)
        {
            case Wake:
                _inhabitants.Report(new WorldEvent(WokeNone, world.Tick, inhabitantId, action, thing.Id) { Detail = r.Who, TargetType = thing.TypeId });
                break;
            case Cover:
                _remains[thing.Id] = r with { Covered = true, FadesAt = world.Tick + FadeTicks };
                _inhabitants.Report(new WorldEvent(Covered, world.Tick, inhabitantId, action, thing.Id) { Detail = r.Who, TargetType = thing.TypeId });
                break;
            case Bury when _data.GraveType is { } graveType:
                var pit = _data.BuryNeeds is { } needs
                    ? Near?.Invoke(thing.Position, _data.BuryReachM ?? 0).FirstOrDefault(o => o.TypeId == needs)
                    : null;
                if (_data.BuryNeeds is not null && pit is null)
                {
                    _inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionCancelled, world.Tick, inhabitantId, action, thing.Id) { Detail = NoPit });
                    break;
                }

                if (pit is not null)
                {
                    TakeAway?.Invoke(pit.Id);
                }

                _remains.Remove(thing.Id);
                TakeAway?.Invoke(thing.Id);
                if (LayDown?.Invoke(graveType, thing.Position) is { } grave)
                {
                    _remains[grave.Id] = r with { Thing = grave.Id, FadesAt = null };
                    _inhabitants.Report(new WorldEvent(Buried, world.Tick, inhabitantId, action, grave.Id) { Detail = r.Who, TargetType = graveType });
                }

                break;
            case SetStone:
                _remains[thing.Id] = r with { Stones = r.Stones + 1 };
                _inhabitants.Report(new WorldEvent(StoneSet, world.Tick, inhabitantId, action, thing.Id) { Detail = r.Who, TargetType = thing.TypeId });
                break;
        }
    }

    private void FadeBodies(World world)
    {
        foreach (var r in _remains.Values.Where(b => b.FadesAt is { } at && world.Tick >= at).ToList())
        {
            _remains.Remove(r.Thing);
            TakeAway?.Invoke(r.Thing);
            _inhabitants.Report(new WorldEvent(Faded, world.Tick, r.Who, null, r.Thing) { Detail = r.Who });
        }
    }
}
