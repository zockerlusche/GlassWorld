using GlassWorld.Contracts;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Inhabitants;

/// <summary>A1392 PR1: an inhabitant that died - its id, name, when and why (neglect or age). Ids are never given again.</summary>
public sealed record SavedDeath(string Id, string? Name, long Tick, string Cause)
{
    /// <summary>
    /// A3223 PR A2 (GWTL #55133): its sex at the end - the grammatical form of a nickname others gave it (the German article),
    /// and what those who saw it still know of it (A3367). Saves from before have none: then both are left out, never guessed.
    /// </summary>
    public string? Sex { get; init; }

    /// <summary>
    /// A3251 (GWTL #56240): its partners at the end - the partnership ends in the world at once (a new one may begin), but
    /// what the one left behind hears keeps the partner until it knows of the death. Saves from before have none.
    /// </summary>
    public IReadOnlyList<string>? Partners { get; init; }
}

/// <summary>A1392 PR1: the life end system's saved state - since when each one has been fading without a break, and the dead.</summary>
public sealed record LifeEndState(IReadOnlyDictionary<string, long> FadingSince, IReadOnlyList<SavedDeath> Dead)
{
    /// <summary>A1392 PR2: the bodies and graves in the world; null without any.</summary>
    public IReadOnlyList<SavedRemains>? Remains { get; init; }

    /// <summary>A1392 PR3: the grief of those left behind (begun or still to begin); null without any.</summary>
    public IReadOnlyList<SavedGrief>? Grief { get; init; }

    /// <summary>A1392 PR3: the first farewell as it happened (the raw sequence; a culture entry only in A3103); null before.</summary>
    public IReadOnlyList<SavedFarewellStep>? FirstFarewell { get; init; }

    /// <summary>
    /// A3251 (GWTL #56240): who knows of which death, when and how. Null only in saves from before A3251 - there every death
    /// counts as known (the request said so before), see <see cref="KnownBefore"/>; with deaths it is saved, empty or not.
    /// </summary>
    public IReadOnlyList<SavedKnownDeath>? Known { get; init; }

    /// <summary>A3251: the deaths before this tick count as known to all who knew the dead (loaded from a save before A3251); null otherwise.</summary>
    public long? KnownBefore { get; init; }
}

/// <summary>
/// A3251 (GWTL #56240, D4791): one knows that another died - since when and how (one of LifeEndSystem's ways: saw it die, saw
/// the body or grave, handled the remains). The way stays in the core; the AI only hears that someone died (youth protection).
/// </summary>
public sealed record SavedKnownDeath(string Who, string For, long Tick, string How);

/// <summary>
/// A1392 PR3 (R17): one left behind grieving for one who died - strength, and since when (null: it has not learned of the death yet).
/// </summary>
public sealed record SavedGrief(string Who, string For, double Strength, long? Since);

/// <summary>A1392 PR3: one step of the first farewell - who did which remains action when.</summary>
public sealed record SavedFarewellStep(string Actor, string Action, long Tick);

/// <summary>
/// A1392 PR2: a body or a grave - the thing, who it was, when an untended body fades (null: a grave, it stays), whether it is
/// covered and how many stones mark it.
/// </summary>
public sealed record SavedRemains(string Thing, string Who, string? Name, long? FadesAt, bool Covered, int Stones);

/// <summary>
/// A1392 PR1 (B9 R15, Leitbild): the ONE place in the core where a life ends - nowhere else. Exactly two ways, both gentle and
/// rare: an inhabitant fading (will to live below the model's fading_below) without a break for the data's days dies; old age
/// lowers the will to live from the data's years on, into the same way - and on the age way it dies asleep (A3159: its time
/// come while awake, the end waits for its sleep, at most the data's age.asleep_within_hours). Never in the data's never_stages (baby,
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

    /// <summary>A1392 PR3: the action of visiting a grave (eases grief).</summary>
    public const string VisitGrave = "visit_grave";

    /// <summary>A1392 PR2: the action that marks a grave with a stone.</summary>
    public const string SetStone = "set_stone";

    /// <summary>A1392 PR3: event - grief began (inhabitant = who grieves, detail = for whom).</summary>
    public const string GriefBegan = "grief_began";

    /// <summary>A1392 PR3: event - grief has eased (inhabitant = who grieved, detail = for whom).</summary>
    public const string GriefEased = "grief_eased";

    /// <summary>A1392 PR2: detail of a cancelled bury - no pit near the body.</summary>
    public const string NoPit = "no_pit";

    /// <summary>A3251: a way to learn of a death - it saw the one die.</summary>
    public const string SawDeath = "saw_death";

    /// <summary>A3251: a way to learn of a death - it saw the body or the grave of one it knew.</summary>
    public const string SawRemains = "saw_remains";

    /// <summary>A3251: a way to learn of a death - it did a remains action at the body or grave of one it knew.</summary>
    public const string HandledRemains = "handled_remains";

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

    // A1392 PR3: grief by (who, for whom), and the first farewell's steps.
    private readonly SortedDictionary<(string Who, string For), SavedGrief> _grief = new(Comparer<(string Who, string For)>.Create(
        static (x, y) => string.CompareOrdinal(x.Who, y.Who) is var who and not 0 ? who : string.CompareOrdinal(x.For, y.For)));
    private readonly List<SavedFarewellStep> _farewell = [];

    // A3251: who knows of which death, by (who, for whom); the deaths before _knownBefore count as known (old saves).
    private readonly SortedDictionary<(string Who, string For), SavedKnownDeath> _known = new(Comparer<(string Who, string For)>.Create(
        static (x, y) => string.CompareOrdinal(x.Who, y.Who) is var who and not 0 ? who : string.CompareOrdinal(x.For, y.For)));
    private long? _knownBefore;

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
    public bool HasState => _fadingSince.Count > 0 || _dead.Count > 0 || _remains.Count > 0 || _grief.Count > 0 || _farewell.Count > 0
        || _known.Count > 0 || _knownBefore is not null;

    /// <summary>Called when someone died, after the event and before the inhabitant leaves the world (the host drops its questions, partners ...).</summary>
    public Action<World, Inhabitant>? Leaving { get; set; }

    /// <summary>Lays the body down (type, place); set by the host.</summary>
    public Func<string, Position, WorldObject>? LayDown { get; set; }

    /// <summary>Takes a thing away (a body that faded); set by the host.</summary>
    public Action<string>? TakeAway { get; set; }

    /// <summary>A1392 PR2: the things near a place within a distance; set by the host.</summary>
    public Func<Position, double, IEnumerable<WorldObject>>? Near { get; set; }

    /// <summary>A1392 PR3: the family relation of one to another (family view: partner, parent, child, sibling), or null; set by the host.</summary>
    public Func<string, string, string?>? RelationOf { get; set; }

    /// <summary>A1392 PR3: the will to live below which one is fading (the inhabitant model); grief never lowers it there. Set by the host.</summary>
    public double FadingBelow { get; set; }

    /// <summary>A1392 PR3: the grief of those left behind.</summary>
    public IReadOnlyCollection<SavedGrief> Grief => _grief.Values;

    /// <summary>A1392 PR3: the first farewell's steps as they happened.</summary>
    public IReadOnlyList<SavedFarewellStep> FirstFarewell => _farewell;

    /// <summary>A1392 PR3: how strongly one grieves for another right now (0 when not, or not yet).</summary>
    public double GriefOf(string who, string forWhom) => _grief.TryGetValue((who, forWhom), out var g) && g.Since is not null ? g.Strength : 0;

    /// <summary>A1392 PR2: the bodies and graves in the world.</summary>
    public IReadOnlyCollection<SavedRemains> Remains => _remains.Values;

    /// <summary>A1392 PR2 (B2472): whether a thing is a body or a grave - by its type (the data's body_type and grave_type).</summary>
    public bool IsRemains(WorldObject? thing) =>
        thing is not null && ((_data.BodyType is { } body && thing.TypeId == body) || (_data.GraveType is { } grave && thing.TypeId == grave));

    /// <summary>A3319: the body of one who died that a thing is; null for every other thing, a grave as well.</summary>
    public SavedRemains? BodyAt(WorldObject thing)
    {
        ArgumentNullException.ThrowIfNull(thing);
        return thing.TypeId == _data.BodyType && _remains.TryGetValue(thing.Id, out var r) ? r : null;
    }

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

    /// <summary>A3223 PR A2: the record of a dead inhabitant, or null.</summary>
    public SavedDeath? DeathOf(string id) => _dead.Find(d => d.Id == id);

    /// <summary>A3251: who knows of which death.</summary>
    public IReadOnlyCollection<SavedKnownDeath> Known => _known.Values;

    /// <summary>
    /// A3251 (GWTL #56240, D4791): whether one knows that another died - only what it saw or did itself (being told comes with
    /// R6). The world's own rules ask <see cref="IsDead"/> instead; this is for what the AI hears. A death from a save before
    /// A3251 counts as known, unless its grief there had not begun yet (then it had not learned of it). GWTL #56312: a death
    /// before one's own birth counts as known - one grows up with it (no entry, no grief); else a child born after its
    /// father died would hear of him as living all its life.
    /// </summary>
    public bool KnowsDeath(string who, string dead) =>
        _known.ContainsKey((who, dead))
        || (DeathOf(dead) is { } d
            && ((_inhabitants.TryGet(who, out var asker) && asker.BornTick is { } born && d.Tick <= born)
                || (_knownBefore is { } before && d.Tick < before && !(_grief.TryGetValue((who, dead), out var g) && g.Since is null))));

    /// <summary>
    /// A3251 (GWTL #56240/#56244): the dead one was close to who are not its family (<paramref name="family"/>) and whose death
    /// it knows of - a bond (affection x the grief's by_affection, as the grief reckons it) of at least the grief's ends_below;
    /// the closest first, ties by id, at most the grief's departed_max. Empty without grief data or that value.
    /// </summary>
    public IReadOnlyList<string> Departed(Inhabitant who, IReadOnlySet<string> family)
    {
        ArgumentNullException.ThrowIfNull(who);
        ArgumentNullException.ThrowIfNull(family);
        if (_data.Grief is not { DepartedMax: { } max } grief || max <= 0)
        {
            return [];
        }

        return [.. _dead
            .Where(d => d.Id != who.Id && !family.Contains(d.Id) && Knew(who, d.Id) && KnowsDeath(who.Id, d.Id))
            .Select(d => (d.Id, Bond: who.Relationships.Get(d.Id, default).Affection * grief.ByAffection))
            .Where(x => x.Bond >= grief.EndsBelow)
            .OrderByDescending(x => x.Bond)
            .ThenBy(x => x.Id, StringComparer.Ordinal)
            .Take(max)
            .Select(x => x.Id)];
    }

    /// <summary>A3251: the dead whose partner one was when they died (in order of death).</summary>
    public IEnumerable<string> PartnersLost(string who) => _dead.Where(d => d.Partners?.Contains(who, StringComparer.Ordinal) == true).Select(d => d.Id);

    /// <summary>
    /// A3251 (GWTL #56240): one notices something at a place - awake and within its sight. The ONE check for grief and for
    /// knowing of a death, so the two never part: who slept learns it (and begins to grieve) when it sees the remains later.
    /// </summary>
    private bool Notices(Inhabitant who, Position at) =>
        !_inhabitants.IsAsleep(who) && Distance(who.Position, at) <= _inhabitants.SightRadiusMAt(who.Position);

    // A3251: who knew the dead may learn of the death and grieve - the same ones as before for the grief (a relationship).
    private static bool Knew(Inhabitant who, string dead) => who.Relationships.Knows(dead);

    // A3251: one learns of a death - remembered with the way, and a grief that waited for it begins now.
    private void Learn(World world, string who, string dead, string how)
    {
        if (!_known.TryAdd((who, dead), new SavedKnownDeath(who, dead, world.Tick, how)))
        {
            return;
        }

        if (_grief.TryGetValue((who, dead), out var g) && g.Since is null)
        {
            _grief[(who, dead)] = g with { Since = world.Tick };
            _inhabitants.Report(new WorldEvent(GriefBegan, world.Tick, who, null, null) { Detail = dead });
        }
    }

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
            var old = !never && IsOld(inhabitant, world.Tick);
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
            var over = world.Tick - _fadingSince[inhabitant.Id] - (DaysUntilDeath(inhabitant, world.Tick) * _ticksPerDay);
            if ((old || NeglectEndsLife) && over >= 0 && (!old || AsleepOrWaitedEnough(inhabitant, over)))
            {
                dying.Add((inhabitant, old ? Age : Neglect));
            }
        }

        foreach (var (who, cause) in dying)
        {
            End(world, who, cause);
        }

        FadeBodies(world);
        NoticeRemains(world);
        Grieve(world);
    }

    // A3159 (B9 R28, GWTL #53076): the age way ends a life asleep - its time come while awake, it waits for the sleep, at most the
    // data's hours (then it ends anyway). Nothing new is kept: the wait is counted from the fading start and the days.
    private bool AsleepOrWaitedEnough(Inhabitant inhabitant, double overTicks) =>
        _data.Age?.AsleepWithinHours is not { } hours || _inhabitants.IsAsleep(inhabitant) || overTicks >= hours * _ticksPerHour;

    /// <summary>Whether an inhabitant is on the age way - from the data's age.from_years on (without age data or aging: never).</summary>
    public bool IsOld(Inhabitant inhabitant, long tick)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        return _data.Age is { } age && _aging is not null && inhabitant.BornTick is { } born && _aging.AgeAt(born, tick) >= age.FromYears;
    }

    /// <summary>F5767 = B (Marcel 19.12.): whether long fading ends a life that is not old - the data's neglect_ends_life (omitted: true).</summary>
    public bool NeglectEndsLife => _data.NeglectEndsLife != false;

    /// <summary>
    /// B3098 (Marcel: 'the older, the more sensitive'): the days of fading without a break that end this inhabitant's life -
    /// the data's days times the sensitivity curve at its age (without an age or a curve: the data's days), never fewer than
    /// the data's youth-protection floor min_days_until_death (A2795, TH141/B2484: days, never suddenly).
    /// </summary>
    public double DaysUntilDeath(Inhabitant inhabitant, long tick)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        var factor = _sensitivity is { } curve && _aging is not null && inhabitant.BornTick is { } born ? curve.At(_aging.AgeAt(born, tick)) : 1.0;
        return Math.Max(_data.MinDaysUntilDeath, _data.FadingDaysUntilDeath * factor);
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
            if (d.Sex is { } sex)
            {
                hasher.Write("sex").Write(sex); // A3223 PR A2: only when known - saves from before hash as they did
            }

            if (d.Partners is { Count: > 0 } partners)
            {
                hasher.Write("partners").Write(partners.Count); // A3251: only with partners - saves from before hash as they did
                foreach (var partner in partners)
                {
                    hasher.Write(partner);
                }
            }
        }

        hasher.Write(_grief.Count);
        foreach (var g in _grief.Values)
        {
            hasher.Write(g.Who).Write(g.For).Write(g.Strength).Write(g.Since ?? -1);
        }

        hasher.Write(_farewell.Count);
        foreach (var f in _farewell)
        {
            hasher.Write(f.Actor).Write(f.Action).Write(f.Tick);
        }

        hasher.Write(_remains.Count);
        foreach (var r in _remains.Values)
        {
            hasher.Write(r.Thing).Write(r.Who).Write(r.Name ?? string.Empty).Write(r.FadesAt ?? -1).Write(r.Covered).Write(r.Stones);
        }

        if (_known.Count > 0 || _knownBefore is not null)
        {
            // A3251: only once someone knows of a death - a world without hashes as before.
            hasher.Write("known").Write(_known.Count);
            foreach (var k in _known.Values)
            {
                hasher.Write(k.Who).Write(k.For).Write(k.Tick).Write(k.How);
            }

            hasher.Write(_knownBefore ?? -1);
        }
    }

    /// <summary>The state to save.</summary>
    public LifeEndState Capture() => new(new SortedDictionary<string, long>(_fadingSince, StringComparer.Ordinal), [.. _dead]) { Remains = _remains.Count > 0 ? [.. _remains.Values] : null, Grief = _grief.Count > 0 ? [.. _grief.Values] : null, FirstFarewell = _farewell.Count > 0 ? [.. _farewell] : null, Known = _known.Count > 0 || _dead.Count > 0 ? [.. _known.Values] : null, KnownBefore = _knownBefore };

    /// <summary>Restores a saved state (null: none).</summary>
    public void Restore(LifeEndState? state)
    {
        _fadingSince.Clear();
        _dead.Clear();
        _remains.Clear();
        _grief.Clear();
        _farewell.Clear();
        _known.Clear();
        foreach (var k in state?.Known ?? [])
        {
            _known[(k.Who, k.For)] = k;
        }

        // A3251: a save from before (deaths, no list of who knows) - every death in it counts as known, as the request said.
        _knownBefore = state?.KnownBefore
            ?? (state is { Known: null, Dead.Count: > 0 } ? state.Dead.Max(d => d.Tick) + 1 : null);
        foreach (var g in state?.Grief ?? [])
        {
            _grief[(g.Who, g.For)] = g;
        }

        _farewell.AddRange(state?.FirstFarewell ?? []);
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
        _dead.Add(new SavedDeath(who.Id, who.Name, world.Tick, cause) { Sex = who.Sex, Partners = who.Partners.Count > 0 ? [.. who.Partners] : null });
        Bereave(world, who);
        foreach (var key in _known.Keys.Where(k => k.Who == who.Id).ToList())
        {
            _known.Remove(key); // what the dead one knew ends with it, like its grief
        }
        _fadingSince.Remove(who.Id);
        if (_data.BodyType is { } body && LayDown?.Invoke(body, who.Position) is { } laid)
        {
            _remains[laid.Id] = new SavedRemains(laid.Id, who.Id, who.Name, world.Tick + FadeTicks, Covered: false, Stones: 0);
        }

        Leaving?.Invoke(world, who);
        _inhabitants.RemoveDeceased(who.Id);
    }

    private long FadeTicks => (long)_data.BodyFadesAfterDays * _ticksPerDay;

    // A3221 (GWTL #57461): covering starts the fading anew, but at the data's latest day after the death the body is gone - it
    // never makes the time shorter.
    private long FadesAfterCovering(long now, SavedRemains r) =>
        _data.BodyFadesAtLatestAfterDays is { } latest && DeathOf(r.Who) is { } death
            ? Math.Max(r.FadesAt ?? 0, Math.Min(now + FadeTicks, death.Tick + ((long)latest * _ticksPerDay)))
            : now + FadeTicks;

    /// <summary>
    /// A1392 PR2: a remains action was carried out - the world answers only as the data say: waking brings no answer (it is
    /// noticed), covering covers (and the body counts as tended: its fading starts anew, up to the data's latest day), burying needs a pit near and makes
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

        // A3251: who tends the remains of one it knew knows of the death (and its grief begins, if it waited).
        if (_inhabitants.TryGet(inhabitantId, out var actor) && Knew(actor, r.Who))
        {
            Learn(world, inhabitantId, r.Who, HandledRemains);
        }

        // The first farewell: the steps around the first one who died, as they happened (A3103 makes a culture entry of it).
        if (_dead.Count > 0 && r.Who == _dead[0].Id)
        {
            _farewell.Add(new SavedFarewellStep(inhabitantId, action, world.Tick));
        }

        switch (action)
        {
            case Wake:
                _inhabitants.Report(new WorldEvent(WokeNone, world.Tick, inhabitantId, action, thing.Id) { Detail = r.Who, TargetType = thing.TypeId });
                break;
            case Cover:
                _remains[thing.Id] = r with { Covered = true, FadesAt = FadesAfterCovering(world.Tick, r) };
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
            case VisitGrave when _data.Grief is { } grief && _grief.TryGetValue((inhabitantId, r.Who), out var mourning) && mourning.Since is not null:
                // Visiting the grave eases the grief for the one who lies there (an action's effect, data).
                _grief[(inhabitantId, r.Who)] = mourning with { Strength = Math.Max(0, mourning.Strength - grief.VisitRelief) };
                break;
            case SetStone:
                _remains[thing.Id] = r with { Stones = r.Stones + 1 };
                _inhabitants.Report(new WorldEvent(StoneSet, world.Tick, inhabitantId, action, thing.Id) { Detail = r.Who, TargetType = thing.TypeId });
                break;
        }
    }

    // A1392 PR3: everyone who knew the one who died will grieve - those who see it happen at once, the others when they see
    // the body or the grave. The strength comes from the family relation and the affection, as they were at the death.
    // A3251 (GWTL #56240): seeing it happen is the one check Notices (awake, in sight) - for the grief and for knowing.
    private void Bereave(World world, Inhabitant dead)
    {
        foreach (var other in _inhabitants.All)
        {
            if (other.Id == dead.Id || !Knew(other, dead.Id))
            {
                continue;
            }

            if (_data.Grief is { } grief)
            {
                var affection = other.Relationships.Get(dead.Id, default).Affection;
                var relation = RelationOf?.Invoke(other.Id, dead.Id) ?? (other.Partners.Contains(dead.Id) ? "partner" : null);
                var strength = Math.Clamp(Math.Max(relation is not null && grief.ByRelation.TryGetValue(relation, out var r) ? r : 0, affection * grief.ByAffection), 0, 1);
                if (strength >= grief.EndsBelow)
                {
                    _grief[(other.Id, dead.Id)] = new SavedGrief(other.Id, dead.Id, strength, null); // begins when it learns
                }
            }

            if (Notices(other, dead.Position))
            {
                Learn(world, other.Id, dead.Id, SawDeath);
            }
        }
    }

    // A3251: who knew the dead and sees its body or grave learns of the death - once an hour, the one check Notices.
    private void NoticeRemains(World world)
    {
        foreach (var r in _remains.Values.ToList())
        {
            if (Find(r.Thing) is not { } thing)
            {
                continue;
            }

            foreach (var who in _inhabitants.All)
            {
                if (!_known.ContainsKey((who.Id, r.Who)) && Knew(who, r.Who) && Notices(who, thing.Position))
                {
                    Learn(world, who.Id, r.Who, SawRemains);
                }
            }
        }
    }

    // A1392 PR3: grief - begun when one learns of the death (A3251: Learn), eased by the day; it keeps the data's mood up and lowers the will
    // to live, never into the range that ends a life and never on the age way (no death from grief, B2472).
    private void Grieve(World world)
    {
        if (_data.Grief is not { } grief || _grief.Count == 0)
        {
            return;
        }

        foreach (var g in _grief.Values.ToList())
        {
            if (!_inhabitants.TryGet(g.Who, out var who))
            {
                _grief.Remove((g.Who, g.For));
                continue;
            }

            if (g.Since is null)
            {
                continue; // A3251: it begins when it learns of the death (Learn), never on its own
            }

            var strength = g.Strength - (grief.DecayPerDay / 24.0);
            if (strength < grief.EndsBelow)
            {
                _grief.Remove((g.Who, g.For));
                _inhabitants.Report(new WorldEvent(GriefEased, world.Tick, g.Who, null, null) { Detail = g.For });
                continue;
            }

            _grief[(g.Who, g.For)] = g with { Strength = strength };
            if (who.Moods.TryGetValue(grief.Mood, out var mood))
            {
                who.Moods[grief.Mood] = Math.Max(mood, strength * grief.SadnessFloor);
            }

            // On the age way grief lowers no will to live: old age already lowers it without a floor, and grief would
            // shorten that way - a death from grief through the back door (review GWTL #51852, B2472, F5767 = B).
            var floor = FadingBelow + grief.WillMargin;
            if (!IsOld(who, world.Tick) && who.WillToLive > floor)
            {
                who.WillToLive = Math.Max(floor, who.WillToLive - (strength * grief.WillPerDay / 24.0));
            }
        }
    }

    private WorldObject? Find(string id) => Lookup?.Invoke(id);

    /// <summary>A1392 PR3: finds a thing by id (a body or a grave); set by the host.</summary>
    public Func<string, WorldObject?>? Lookup { get; set; }

    private static double Distance(Position a, Position b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));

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
