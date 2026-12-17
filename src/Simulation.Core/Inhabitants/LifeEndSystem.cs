using GlassWorld.Contracts;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Inhabitants;

/// <summary>A1392 PR1: an inhabitant that died - its id, name, when and why (neglect or age). Ids are never given again.</summary>
public sealed record SavedDeath(string Id, string? Name, long Tick, string Cause);

/// <summary>A1392 PR1: the life end system's saved state - since when each one has been fading without a break, and the dead.</summary>
public sealed record LifeEndState(IReadOnlyDictionary<string, long> FadingSince, IReadOnlyList<SavedDeath> Dead)
{
    /// <summary>The resting bodies (thing id) and the tick each fades away; null without any.</summary>
    public IReadOnlyDictionary<string, long>? Bodies { get; init; }
}

/// <summary>
/// A1392 PR1 (B9 R15, Leitbild): the ONE place in the core where a life ends - nowhere else. Exactly two ways, both gentle and
/// rare: an inhabitant fading (will to live below the model's fading_below) without a break for the data's days dies asleep;
/// old age lowers the will to live from the data's years on, into the same way. Never in the data's never_stages (baby,
/// toddler until F5765), never by an accident, a quarrel, drowning or a single event - there is no other path. The dead one
/// leaves the world (its id is never given again), a resting body of the data's type stays where it lay and fades gently
/// after the data's days; the event died names its cause chain.
/// </summary>
public sealed class LifeEndSystem : IWorldSystem, IOptionalWorldState
{
    /// <summary>Event: an inhabitant died (inhabitant = the one who died, detail = the cause).</summary>
    public const string Died = "died";

    /// <summary>Cause: long neglect.</summary>
    public const string Neglect = "neglect";

    /// <summary>Cause: old age.</summary>
    public const string Age = "age";

    private readonly LifeDeath _data;
    private readonly InhabitantsSystem _inhabitants;
    private readonly AgingSystem? _aging;
    private readonly long _ticksPerHour;
    private readonly long _ticksPerDay;
    private readonly SortedDictionary<string, long> _fadingSince = new(StringComparer.Ordinal);
    private readonly List<SavedDeath> _dead = [];

    // The resting bodies and the tick each fades away.
    private readonly SortedDictionary<string, long> _bodies = new(StringComparer.Ordinal);

    /// <summary>Creates the system from the death data.</summary>
    public LifeEndSystem(LifeDeath data, InhabitantsSystem inhabitants, AgingSystem? aging, long ticksPerHour, long ticksPerDay)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _inhabitants = inhabitants ?? throw new ArgumentNullException(nameof(inhabitants));
        _aging = aging;
        _ticksPerHour = Math.Max(1, ticksPerHour);
        _ticksPerDay = Math.Max(1, ticksPerDay);
    }

    /// <inheritdoc/>
    public string Name => "life_end";

    /// <inheritdoc/>
    public bool HasState => _fadingSince.Count > 0 || _dead.Count > 0 || _bodies.Count > 0;

    /// <summary>Called when someone died, after the event and before the inhabitant leaves the world (the host drops its questions, partners ...).</summary>
    public Action<World, Inhabitant>? Leaving { get; set; }

    /// <summary>Lays the body down (type, place); set by the host.</summary>
    public Func<string, Position, WorldObject>? LayDown { get; set; }

    /// <summary>Takes a thing away (a body that faded); set by the host.</summary>
    public Action<string>? TakeAway { get; set; }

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
            if (world.Tick - _fadingSince[inhabitant.Id] >= (long)_data.FadingDaysUntilDeath * _ticksPerDay)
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

        hasher.Write(_bodies.Count);
        foreach (var (thing, until) in _bodies)
        {
            hasher.Write(thing).Write(until);
        }
    }

    /// <summary>The state to save.</summary>
    public LifeEndState Capture() => new(new SortedDictionary<string, long>(_fadingSince, StringComparer.Ordinal), [.. _dead]) { Bodies = _bodies.Count > 0 ? new SortedDictionary<string, long>(_bodies, StringComparer.Ordinal) : null };

    /// <summary>Restores a saved state (null: none).</summary>
    public void Restore(LifeEndState? state)
    {
        _fadingSince.Clear();
        _dead.Clear();
        _bodies.Clear();
        foreach (var (id, since) in state?.FadingSince ?? new Dictionary<string, long>())
        {
            _fadingSince[id] = since;
        }

        _dead.AddRange(state?.Dead ?? []);
        foreach (var (thing, until) in state?.Bodies ?? new Dictionary<string, long>())
        {
            _bodies[thing] = until;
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
            _bodies[laid.Id] = world.Tick + ((long)_data.BodyFadesAfterDays * _ticksPerDay);
        }

        Leaving?.Invoke(world, who);
        _inhabitants.RemoveDeceased(who.Id);
    }

    private void FadeBodies(World world)
    {
        foreach (var (thing, until) in _bodies.Where(b => world.Tick >= b.Value).ToList())
        {
            _bodies.Remove(thing);
            TakeAway?.Invoke(thing);
        }
    }
}
