using System.Globalization;
using GlassWorld.Contracts;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Inhabitants;

/// <summary>
/// Meeting, relationships and imprinting (B4a R6–R8): who has met whom, how shared experiences change
/// affection, trust and respect, and the counters of repeated experiences. Every value comes from the
/// knowledge data; the code only counts and applies, it decides no behaviour (B2460).
/// </summary>
public sealed partial class InhabitantsSystem
{
    /// <summary>Event: two inhabitants who did not know each other see each other for the first time (B4a R8); target = the other.</summary>
    public const string FirstMeeting = "first_meeting";

    /// <summary>Subject kind of an imprinting counter about an object type.</summary>
    public const string AboutType = "type";

    /// <summary>Subject kind of an imprinting counter about another inhabitant.</summary>
    public const string AboutInhabitant = "inhabitant";

    /// <summary>
    /// Whether an inhabitant-targeted meeting action (knowledge data: meeting) is offered towards
    /// <paramref name="other"/>: all conditions of its option hold (distance, the asker's trust and affection,
    /// one of the asker's needs). Frame, not outcome: whether it is taken is the decider's choice.
    /// </summary>
    public static bool Offered(KnowledgeSettings knowledge, KnowledgeMeetingOption option, Inhabitant asker, Inhabitant other)
    {
        ArgumentNullException.ThrowIfNull(knowledge);
        ArgumentNullException.ThrowIfNull(option);
        ArgumentNullException.ThrowIfNull(asker);
        ArgumentNullException.ThrowIfNull(other);
        var relation = asker.Relationships.Get(other.Id, Start(knowledge));
        return (option.MinDistanceM is not { } min || DistanceSquared(asker.Position, other.Position) > min * min)
            && (option.MaxTrust is not { } trust || relation.Trust < trust)
            && (option.MaxAffection is not { } affection || relation.Affection < affection)
            && (option.Need is not { } need || option.NeedBelow is not { } below || asker.Needs.GetValueOrDefault(need, 1.0) < below);
    }

    /// <summary>
    /// The start inhabitants: B2937 (F5385 = A) - the two of a start pair wake up close together but do not know each other;
    /// nobody has met anybody yet, they find each other through what they do. The relationships start from the knowledge
    /// data (start_relationships: partners for the same start group, strangers for the others; without it they stay unset).
    /// </summary>
    private void MeetStartGroups()
    {
        var starts = Knowledge?.StartRelationships;
        foreach (var a in _ordered)
        {
            foreach (var b in _ordered.Where(b => b != a))
            {
                var partners = a.Group == b.Group;
                if (starts is not null)
                {
                    var r = partners ? starts.Partners : starts.Strangers;
                    a.Relationships.Set(b.Id, new Relation(r.Affection, r.Trust, r.Respect));
                }
            }
        }
    }

    /// <summary>
    /// A1393 PR3 (B9 R21/R24, population.json strangers): the relationship two of a different origin start with when they first
    /// meet - low trust; null = none. The start island's people share one origin (none), so nothing changes among them.
    /// </summary>
    public Relation? StrangerStart { get; set; }

    private void Strangers(Inhabitant a, Inhabitant b)
    {
        if (StrangerStart is not { } start || string.Equals(a.Origin, b.Origin, StringComparison.Ordinal))
        {
            return;
        }

        if (!a.Relationships.Knows(b.Id))
        {
            a.Relationships.Set(b.Id, start);
        }

        if (!b.Relationships.Knows(a.Id))
        {
            b.Relationships.Set(a.Id, start);
        }
    }

    /// <summary>
    /// A1393 PR2a: a neighbour island's small group, when the island is first reached - like a start group (see MeetStartGroups):
    /// its members have not met as the world counts it, but stand to each other as the data's partners of one start group; to
    /// everybody else they are strangers (their relationships stay unset). Without start_relationships nothing is set.
    /// </summary>
    public void BondNewGroup(IReadOnlyList<Inhabitant> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        if (Knowledge?.StartRelationships is not { } starts)
        {
            return;
        }

        var r = starts.Partners;
        foreach (var a in members)
        {
            foreach (var b in members.Where(b => b != a))
            {
                a.Relationships.Set(b.Id, new Relation(r.Affection, r.Trust, r.Respect));
            }
        }
    }

    /// <summary>
    /// First meetings (B4a R8): two inhabitants that see each other (within the sight of this tick) and have
    /// not met before now have; one first_meeting event per pair (actor = lower id). Only with knowledge data.
    /// </summary>
    private void Meet(World world)
    {
        if (Knowledge is null)
        {
            return;
        }

        // Every pair once, lower id first (the list is in id order). Who has met whom is read from a row per
        // inhabitant (MetRowOf): once everybody in sight has met, a pair costs two look-ups in two arrays.
        var sight = SightRadiusM * SightRadiusM;
        var (xs, zs) = (_xs, _zs);
        for (var i = 0; i < _ordered.Count; i++)
        {
            var a = _ordered[i];
            for (var j = i + 1; j < _ordered.Count; j++)
            {
                var b = _ordered[j];
                var (aMetB, bMetA) = (MetRowOf(a)[j], MetRowOf(b)[i]);
                var dx = xs[i] - xs[j];
                var dz = zs[i] - zs[j];
                if ((aMetB && bMetA) || (dx * dx) + (dz * dz) > sight)
                {
                    continue;
                }

                var first = !aMetB && !bMetA;
                a.Met.Add(b.Id);
                b.Met.Add(a.Id);
                if (first)
                {
                    Strangers(a, b);
                    Report(new WorldEvent(FirstMeeting, world.Tick, a.Id, null, b.Id));
                }
            }
        }
    }

    /// <summary>
    /// Whom an inhabitant has met as a row over the places of the others in the id order: the same answers
    /// as its <see cref="Inhabitant.Met"/> gives id by id, worked out again whenever that set or the
    /// population has changed since (the set says so with its version).
    /// </summary>
    private bool[] MetRowOf(Inhabitant inhabitant)
    {
        var valid = (inhabitant.Met.Version, _population);
        if (inhabitant.MetRowFor != valid)
        {
            var row = inhabitant.MetRow.Length == _ordered.Count ? inhabitant.MetRow : new bool[_ordered.Count];
            Array.Clear(row);
            foreach (var id in inhabitant.Met)
            {
                if (_inhabitants.TryGetValue(id, out var other))
                {
                    row[other.Ordinal] = true;
                }
            }

            inhabitant.MetRow = row;
            inhabitant.MetRowFor = valid;
        }

        return inhabitant.MetRow;
    }

    /// <summary>
    /// Time together and fading (B4a R7, data: relationship_changes): every pair within the data's distance at
    /// the start of the tick changes by the per-hour values; afterwards each value towards another inhabitant
    /// that lies above fade_to sinks by fade_per_hour, never below it. Id order, no random draw.
    /// </summary>
    private void Bond()
    {
        if (Knowledge is not { RelationshipChanges: { } changes } knowledge)
        {
            return;
        }

        var start = Start(knowledge);
        var reach = changes.TogetherDistanceM * changes.TogetherDistanceM;
        var perTick = 1.0 / _ticksPerHour;
        var (xs, zs) = (_xs, _zs);
        for (var i = 0; i < _ordered.Count; i++)
        {
            var a = _ordered[i];
            for (var j = 0; j < _ordered.Count; j++)
            {
                var dx = xs[i] - xs[j];
                var dz = zs[i] - zs[j];
                if (j != i && (dx * dx) + (dz * dz) <= reach)
                {
                    Change(a, _ordered[j].Id, changes.TogetherPerHour, perTick, start);
                }
            }

            a.Relationships.Fade(new Relation(changes.FadeTo.Affection, changes.FadeTo.Trust, changes.FadeTo.Respect), PerTick(changes.FadePerHour), _isInhabitant);
        }
    }

    /// <summary>An action towards another inhabitant has ended: both see each other as the data says (B4a R7).</summary>
    private void BondByAction(Inhabitant actor, Inhabitant listener, string action)
    {
        if (Knowledge is not { RelationshipChanges: { } changes } knowledge
            || changes.Actions.FirstOrDefault(a => string.Equals(a.Action, action, StringComparison.Ordinal)) is not { } rule)
        {
            return;
        }

        var start = Start(knowledge);
        Change(actor, listener.Id, rule.Actor, 1.0, start);
        Change(listener, actor.Id, rule.Listener, 1.0, start);
    }

    /// <summary>Heard knowledge proved right or wrong by one's own experience: the data's change towards the teller (B4a R7).</summary>
    private void BondByProof(Inhabitant learner, string teller, bool proved)
    {
        if (Knowledge is { RelationshipChanges: { } changes } knowledge)
        {
            Change(learner, teller, proved ? changes.HeardTrue : changes.HeardFalse, 1.0, Start(knowledge));
        }
    }

    private static void Change(Inhabitant inhabitant, string other, KnowledgeRelationChange change, double factor, Relation start)
    {
        if (change.Affection == 0 && change.Trust == 0 && change.Respect == 0)
        {
            return;
        }

        var r = inhabitant.Relationships.Get(other, start);
        inhabitant.Relationships.Set(other, new Relation(r.Affection + (change.Affection * factor), r.Trust + (change.Trust * factor), r.Respect + (change.Respect * factor)));
    }

    /// <summary>
    /// Imprinting (B4a R6): a started action counts once for (action, what it is about, time of day), up to the
    /// data's full_at; beyond max_counters the weakest other counter is forgotten (ties by key).
    /// </summary>
    private void Imprint(World world, Inhabitant inhabitant, Activity activity, WorldObject? target, Inhabitant? listener)
    {
        if (Knowledge?.Imprinting is not { } data || data.MaxCounters <= 0 || data.LeftOutActions.Contains(activity.Action))
        {
            return;
        }

        var (kind, id) = target is not null ? (AboutType, target.TypeId) : listener is not null ? (AboutInhabitant, listener.Id) : (string.Empty, string.Empty);
        var key = new ImprintKey(activity.Action, kind, id, world.Now.Phase.ToString().ToLower(CultureInfo.InvariantCulture));
        inhabitant.Imprints[key] = Math.Min(data.FullAt, inhabitant.Imprints.GetValueOrDefault(key) + 1.0);
        inhabitant.HabitStarted[key] = world.Tick; // A1391 PR4: whether a habit was kept in its time of day
        while (inhabitant.Imprints.Count > data.MaxCounters)
        {
            var weakest = inhabitant.Imprints.Where(p => p.Key != key).MinBy(p => p.Value).Key;
            inhabitant.Imprints.Remove(weakest);
            inhabitant.HabitStarted.Remove(weakest);
        }
    }

    /// <summary>Once per hour every counter fades by the data's value; what falls below forget_below is forgotten.</summary>
    private void FadeImprints(World world, Inhabitant inhabitant)
    {
        if (Knowledge?.Imprinting is not { } data || inhabitant.Imprints.Count == 0 || world.Tick % _ticksPerHour != 0)
        {
            return;
        }

        foreach (var key in inhabitant.Imprints.Keys.ToList())
        {
            var value = inhabitant.Imprints[key] - data.FadePerHour;
            if (value < data.ForgetBelow)
            {
                inhabitant.Imprints.Remove(key);
                inhabitant.HabitStarted.Remove(key);
            }
            else
            {
                inhabitant.Imprints[key] = value;
            }
        }
    }

    /// <summary>Event: the time of day of a habit passed without it (A1391 PR4, B9 R12).</summary>
    public const string HabitMissed = "habit_missed";

    /// <summary>
    /// A1391 PR4 (B9 R12): a habit raises the routine's weight of its action at its time of day - its own imprinting, no
    /// habit is given (B4a R6): each option that fits one of the inhabitant's habits of the time of day now (the action and
    /// what it is about) weighs 1 + habit_weight x the habit's strength. Without habit_weight nothing changes.
    /// </summary>
    internal void WeighHabits(World world, Inhabitant inhabitant, List<Behaviour.Candidate> options)
    {
        if (Knowledge is not { Imprinting.HabitWeight: > 0 } knowledge || inhabitant.Imprints.Count == 0)
        {
            return;
        }

        var now = world.Now.Phase.ToString().ToLower(CultureInfo.InvariantCulture);
        var habits = Habits(knowledge, inhabitant).Where(h => h.Key.TimeOfDay == now).ToList();
        if (habits.Count == 0)
        {
            return;
        }

        // A habit draws to its action once in its time of day: kept already in this one, it weighs as usual (no loop).
        var start = PhaseStart(world);
        habits.RemoveAll(h => inhabitant.HabitStarted.GetValueOrDefault(h.Key, -1) >= start);
        if (habits.Count == 0)
        {
            return;
        }

        var weight = knowledge.Imprinting!.HabitWeight!.Value;
        for (var i = 0; i < options.Count; i++)
        {
            var o = options[i];
            foreach (var (key, strength) in habits)
            {
                if (key.Action == o.Action && Fits(key, o.TargetId))
                {
                    options[i] = o with { Score = o.Score * (1 + (weight * strength)) };
                    break;
                }
            }
        }

        bool Fits(ImprintKey key, string? targetId) => key.AboutKind switch
        {
            AboutType => targetId is not null && _objects.TryGet(targetId, out var thing) && thing.TypeId == key.AboutId,
            AboutInhabitant => targetId == key.AboutId,
            _ => targetId is null,
        };
    }

    /// <summary>
    /// A1391 PR4 (B9 R12): when a time of day ends, a habit of it that the inhabitant did not start in it is missed - an event
    /// (a deviation, R12). The time of day's start is read from the calendar, so a loaded world asks the same.
    /// </summary>
    private void HabitsMissed(World world)
    {
        if (Knowledge is not { Imprinting.HabitWeight: > 0 } knowledge || world.Tick == 0)
        {
            return;
        }

        var before = world.Calendar.At(world.Tick - 1).Phase;
        if (before == world.Now.Phase)
        {
            return;
        }

        var start = PhaseStart(world, world.Tick - 1);

        var ended = before.ToString().ToLower(CultureInfo.InvariantCulture);
        foreach (var inhabitant in _ordered)
        {
            foreach (var (key, _) in Habits(knowledge, inhabitant))
            {
                if (key.TimeOfDay == ended && inhabitant.HabitStarted.GetValueOrDefault(key, -1) < start)
                {
                    Report(new WorldEvent(HabitMissed, world.Tick, inhabitant.Id, key.Action, key.AboutId.Length > 0 ? key.AboutId : null) { Detail = ended });
                }
            }
        }
    }

    // The first tick of the time of day the given tick lies in, read from the calendar (so a loaded world finds the same);
    // the one of the current tick is kept for its tick (not state, found again from the clock).
    private long _phaseStartTick = -1;
    private long _phaseStart;

    private long PhaseStart(World world, long? at = null)
    {
        var tick = at ?? world.Tick;
        if (at is null && _phaseStartTick == tick)
        {
            return _phaseStart;
        }

        var phase = world.Calendar.At(tick).Phase;
        var start = tick;
        for (var steps = 0; start > 0 && steps < world.Calendar.TicksPerDay && world.Calendar.At(start - 1).Phase == phase; steps++)
        {
            start--;
        }

        if (at is null)
        {
            (_phaseStartTick, _phaseStart) = (tick, start);
        }

        return start;
    }

    /// <summary>
    /// The inhabitant's habits (B4a R6): counters from habit_from on, strongest first (ties by key), at most
    /// max_habits, each with its strength (counter over full_at, at most 1). Information for the decider only.
    /// </summary>
    public static IReadOnlyList<(ImprintKey Key, double Strength)> Habits(KnowledgeSettings knowledge, Inhabitant inhabitant)
    {
        ArgumentNullException.ThrowIfNull(knowledge);
        ArgumentNullException.ThrowIfNull(inhabitant);
        if (knowledge.Imprinting is not { } data)
        {
            return [];
        }

        return [.. inhabitant.Imprints
            .Where(p => p.Value >= data.HabitFrom)
            .OrderByDescending(p => p.Value)
            .ThenBy(p => p.Key, ImprintKey.Order)
            .Take(data.MaxHabits)
            .Select(p => (p.Key, Math.Min(1.0, p.Value / data.FullAt)))];
    }
}
