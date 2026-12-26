using GlassWorld.Contracts;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Family;

/// <summary>
/// A1390 PR2/PR3: an open wish of two - who asked whom, when, when the one asked was last asked, and what about (the question
/// kind: a proposal, or a wish for a child; null in saves from before PR3 = a proposal).
/// </summary>
public sealed record SavedProposal(string From, string To, long Tick, long? AskedTick, string? Kind = null, string? FromRequest = null);

/// <summary>A1390 PR2/PR3: two who are not offered such a wish again before a tick (ordered pair a &lt; b; kind null = a proposal).</summary>
public sealed record SavedCooldown(string A, string B, long Until, string? Kind = null);

/// <summary>
/// A1390 PR3 (B9 R8): two who expect a child - since when, and the day it is due (ordered pair a &lt; b); A3158 who of them has
/// retreated to a shelter before the birth (null: nobody yet).
/// </summary>
public sealed record SavedExpecting(string A, string B, long SinceTick, long DueTick, IReadOnlyList<string>? Retreated = null);

/// <summary>A1390 PR3b (B9 R8): a child born to two (ordered pair a &lt; b), when - and A3157 its cradle (null: none; A3213: only old saves name one).</summary>
public sealed record SavedBirth(string Child, string A, string B, long Tick, string? Cradle = null);

/// <summary>A1391 PR5 (review GWTL #51983-1): a name a parent chose for its child that passed the check, until the naming is done.</summary>
public sealed record SavedPendingName(string Parent, string Child, string Name, string RequestId);

/// <summary>A1390 PR2/PR3: the family system's saved state (expectations, last births and births null in saves from before).</summary>
public sealed record FamilyState(
    IReadOnlyList<SavedProposal> Proposals,
    IReadOnlyList<SavedCooldown> Cooldowns,
    IReadOnlyList<SavedExpecting>? Expecting = null,
    IReadOnlyDictionary<string, long>? LastBirths = null,
    IReadOnlyList<SavedBirth>? Births = null,
    long? NextNumber = null,
    IReadOnlyDictionary<string, long>? CaredAt = null,
    IReadOnlyList<SavedPendingName>? PendingNames = null);

/// <summary>
/// A1390 PR2 (B9-4 R7) and PR3 (R8): consent of two. Proposing (or wishing for a child, between partners) is the first
/// consent - when it has been carried out, the core asks the other one in its own question (occasion partnership_proposed or
/// child_wished, accept or decline towards the one who asked). Both consents within the data's window and the rules still met:
/// both are partners (event partnered), or one draw from the stream family/conception/&lt;pair&gt; decides whether a child is
/// expected (event child_expected, private) - a state, no text and no picture between (Leitbild). A declined or lapsed wish,
/// no child from it, or a parting (end_partnership, event partnership_ended) rests the pair for the data's hours.
/// Frame, not outcome: who wishes and who says yes is the decider's choice; the core only keeps the rules and the time.
/// </summary>
public sealed class FamilySystem : IWorldSystem, IOptionalWorldState
{
    /// <summary>The action that proposes (the first consent).</summary>
    public const string Propose = "propose_partnership";

    /// <summary>The action that parts.</summary>
    public const string End = "end_partnership";

    /// <summary>The answer that says yes.</summary>
    public const string Accept = "accept_partnership";

    /// <summary>The answer that says no.</summary>
    public const string Decline = "decline_partnership";

    /// <summary>A1390 PR3: the action that wishes for a child (the first consent, between partners).</summary>
    public const string Wish = "wish_child";

    /// <summary>A1390 PR3: the answer that says yes to the wish for a child.</summary>
    public const string AcceptChild = "accept_child";

    /// <summary>A1390 PR3: the answer that says no to the wish for a child.</summary>
    public const string DeclineChild = "decline_child";

    /// <summary>Event: two became partners (target = the other).</summary>
    public const string Partnered = "partnered";

    /// <summary>Event: two partners parted (target = the other).</summary>
    public const string PartnershipEnded = "partnership_ended";

    /// <summary>A1390 PR3: event - a child is expected (private, not in the chronicle; target = the other parent).</summary>
    public const string ChildExpected = "child_expected";

    /// <summary>A3158 (B9 R28): one expecting a child ended an action at a shelter within retreat_hours before the birth (target = the shelter).</summary>
    public const string Retreated = "retreated";

    /// <summary>A1390 PR3b: event - an inhabitant is born (inhabitant = the child, target = the parent it lies beside).</summary>
    public const string Born = "born";

    /// <summary>A1390 PR4: the action that looks after a baby or a small child.</summary>
    public const string Care = "care";

    /// <summary>A1391 PR3 (B9 R11): the action that names one's own child.</summary>
    public const string NamePerson = "name_person";

    /// <summary>A1391 PR3: event - an inhabitant was given a name (inhabitant = who named, target = who was named, detail = the name).</summary>
    public const string Named = "named";

    private const string Proposal = DecisionsSystem.PartnershipProposed;
    private const string ChildWish = DecisionsSystem.ChildWished;

    private readonly FamilyRules _rules;
    private readonly InhabitantsSystem _inhabitants;
    private readonly DecisionsSystem _decisions;
    private readonly long _ticksPerHour;
    private readonly long _ticksPerDay;
    private readonly List<SavedProposal> _proposals = [];
    private readonly SortedDictionary<(string Kind, string A, string B), long> _cooldowns = [];
    private readonly List<SavedExpecting> _expecting = [];
    private readonly SortedDictionary<string, long> _lastBirths = new(StringComparer.Ordinal);
    private readonly List<SavedBirth> _births = [];
    private readonly SortedDictionary<(string Parent, string Child), SavedPendingName> _pendingNames = new(Comparer<(string Parent, string Child)>.Create(
        static (x, y) => string.CompareOrdinal(x.Parent, y.Parent) is var parent and not 0 ? parent : string.CompareOrdinal(x.Child, y.Child)));

    // Review GWTL #51284: the number of the next inhabitant born - never one that was ever given (0 = no birth yet).
    private long _nextNumber;

    // A1390 PR4: when each baby or small child was last looked after (from its birth on).
    private readonly SortedDictionary<string, long> _caredAt = new(StringComparer.Ordinal);

    // The tick of the last step (offers between steps are asked in it).
    private long _now;

    /// <summary>Creates the system; it listens to finished actions (proposing, wishing, parting) and answers the decisions' question.</summary>
    public FamilySystem(FamilyRules rules, InhabitantsSystem inhabitants, DecisionsSystem decisions, long ticksPerHour, long ticksPerDay = 1440)
    {
        _rules = rules ?? throw new ArgumentNullException(nameof(rules));
        _inhabitants = inhabitants ?? throw new ArgumentNullException(nameof(inhabitants));
        _decisions = decisions ?? throw new ArgumentNullException(nameof(decisions));
        _ticksPerHour = Math.Max(1, ticksPerHour);
        _ticksPerDay = Math.Max(1, ticksPerDay);
        _inhabitants.Reported += OnReported;
        _decisions.ProposalOptions = (kind, _, proposer) => kind == ChildWish ? [(AcceptChild, proposer), (DeclineChild, proposer)] : [(Accept, proposer), (Decline, proposer)];
        _decisions.ProposalAnswered = Answered;
        _decisions.FamilyOffers = Offers;
        _decisions.IsFamilyAction = action => action is Propose or End or Wish or Care or NamePerson;
        _decisions.ChildNamed = ChooseName;
        _inhabitants.SpokenDone += NamingDone;
    }

    /// <inheritdoc/>
    public string Name => "family";

    /// <inheritdoc/>
    public bool HasState => _proposals.Count > 0 || _cooldowns.Count > 0 || _expecting.Count > 0 || _lastBirths.Count > 0 || _births.Count > 0 || _caredAt.Count > 0 || _pendingNames.Count > 0;

    /// <summary>A1392 PR1: the ids of inhabitants who are no more (the dead) - never given to a newborn; set by the host.</summary>
    public Func<IEnumerable<string>>? FormerIds { get; set; }

    /// <summary>A3158: whether a thing is a shelter (its type has the body data's shelter property); set by the host, null: none is.</summary>
    public Func<string, bool>? IsShelter { get; set; }

    /// <summary>
    /// A3158 (B9 R28, GWTL #53047): whether the inhabitant expects a child itself (it was told: child_expected) that will be born
    /// within the data's retreat_hours from <paramref name="tick"/> - only its own expectation, never what others do not know.
    /// </summary>
    public bool ExpectsSoon(string inhabitantId, long tick)
    {
        if (_expecting.Count == 0 || _rules.Child is not { RetreatHours: { } hours })
        {
            return false;
        }

        foreach (var e in _expecting)
        {
            if ((e.A == inhabitantId || e.B == inhabitantId) && BirthTick(e) - tick is var left && left >= 0 && left <= hours * _ticksPerHour)
            {
                return true;
            }
        }

        return false;
    }

    // A3158: the birth comes at the first birth hour at or after the due tick (BirthsDue).
    private long BirthTick(SavedExpecting e)
    {
        var hour = _rules.Child?.BirthHour ?? 0;
        var at = e.DueTick - (e.DueTick % _ticksPerDay) + (hour * _ticksPerHour);
        return at < e.DueTick ? at + _ticksPerDay : at;
    }

    /// <summary>
    /// A3173/A3185: whether a newborn may lie at the second spot for a parent at the first (the inhabitants' rule: a cell one can
    /// stand on, reachable, out of every rock's and trunk's clearance); null = everywhere (worlds without a map).
    /// </summary>
    public Func<Position, Position, bool>? FreeToLie { get; set; }

    /// <summary>A3185 (GWTL #53705): whether a spot is sheltered (the body's rule); a sheltered parent's newborn keeps it. Null = no shelter.</summary>
    public Func<Position, bool>? Sheltered { get; set; }

    /// <summary>
    /// A3213 (GWTL #54822): whether a spot stays out of the water also at the highest tide (the beach line of world
    /// generation: mean sea level plus the highest tide; no fresh water) - a newborn is laid only there. Null = everywhere.
    /// </summary>
    public Func<Position, bool>? Dry { get; set; }

    /// <summary>A3213: the biome at a spot (world/biomes.json id), for the newborn's preferred ground; null = unknown (no map).</summary>
    public Func<Position, string?>? BiomeAt { get; set; }

    /// <summary>
    /// A3157 (B9 R28, GWTL #52962): the cradle a child lies in - its own cradle from its birth, while the child is of a cradle stage
    /// (data cradle_stages) and within cradle_reach_m of it; null otherwise (no cradle, the cradle gone, the child grown or away).
    /// </summary>
    public string? CradleOf(Inhabitant child, WorldObjects objects)
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(objects);
        if (_rules.Child is not { CradleStages: { Count: > 0 } stages } rule || child.LifeStage is not { } stage || !stages.Contains(stage, StringComparer.Ordinal)
            || _births.Find(b => b.Child == child.Id)?.Cradle is not { } cradle || !objects.TryGet(cradle, out var bed))
        {
            return null;
        }

        var (dx, dz) = (bed.Position.X - child.Position.X, bed.Position.Z - child.Position.Z);
        var reach = rule.CradleReachM ?? 1.0;
        return dx * dx + dz * dz <= reach * reach ? cradle : null;
    }

    /// <summary>A1390 PR3b: the children born, in order.</summary>
    public IReadOnlyList<SavedBirth> Births => _births;

    /// <summary>A1390 PR3: an inhabitant's health 0..1, or null where it is not measured (without the body's stores); set by the host.</summary>
    public Func<string, double>? HealthOf { get; set; }

    /// <summary>The open wishes of two, oldest first.</summary>
    public IReadOnlyList<SavedProposal> Proposals => _proposals;

    /// <summary>A1390 PR3: the pairs that expect a child.</summary>
    public IReadOnlyList<SavedExpecting> Expecting => _expecting;

    /// <summary>
    /// Whether the decider may be offered a family action towards another: proposing when the two may become partners,
    /// wishing for a child when two partners may (<see cref="MayWishChild"/>) - neither has asked the other yet and the pair
    /// does not rest; parting only from one's partner.
    /// </summary>
    public bool Offers(Inhabitant asker, string action, Inhabitant other) => action switch
    {
        Propose => _rules.MayPartner(asker, other) && !Pending(Proposal, asker.Id, other.Id) && !Rests(Proposal, asker.Id, other.Id, _now),
        Wish => MayWishChild(asker, other, _now) && !Pending(ChildWish, asker.Id, other.Id) && !Rests(ChildWish, asker.Id, other.Id, _now),
        End => asker.Partners.Contains(other.Id),
        Care => MayCare(asker, other),
        NamePerson => other.Name is null && _births.Exists(b => b.Child == other.Id && (b.A == asker.Id || b.B == asker.Id)),
        _ => false,
    };

    /// <summary>
    /// A1390 PR4 (B9 R9): whether one may look after another - the other in the data's care stages, the one caring not, and
    /// either its parent or someone whose trust in it is at least the data's min_trust.
    /// </summary>
    public bool MayCare(Inhabitant asker, Inhabitant other)
    {
        ArgumentNullException.ThrowIfNull(asker);
        ArgumentNullException.ThrowIfNull(other);
        if (_rules.Care is not { } rule || ReferenceEquals(asker, other) || other.LifeStage is not { } stage || !rule.Stages.Contains(stage)
            || (asker.LifeStage is { } own && rule.Stages.Contains(own)))
        {
            return false;
        }

        return _births.Exists(b => b.Child == other.Id && (b.A == asker.Id || b.B == asker.Id))
            || asker.Relationships.Get(other.Id, new Objects.Relation(-1, -1, -1)).Trust >= rule.MinTrust
            || OrphanKin(asker, other);
    }

    /// <summary>
    /// A3218 (GWTL #54382 point 4): a grandparent or an older sibling of a child whose parents both no longer live - its nearest
    /// kin may look after it (whether they want to is the inhabitant's: the utility data's kin_stages, the decider).
    /// </summary>
    private bool OrphanKin(Inhabitant asker, Inhabitant child)
    {
        if (_births.Find(b => b.Child == child.Id) is not { } own || _inhabitants.TryGet(own.A, out _) || _inhabitants.TryGet(own.B, out _))
        {
            return false;
        }

        bool ParentOfParent(SavedBirth b) => (b.Child == own.A || b.Child == own.B) && (b.A == asker.Id || b.B == asker.Id);
        bool SameParents(SavedBirth b) => b.Child == asker.Id && (b.A == own.A || b.A == own.B || b.B == own.A || b.B == own.B);
        return _births.Exists(ParentOfParent) || _births.Exists(SameParents);
    }

    /// <summary>
    /// A1390 PR3 (B9 R8): whether two may wish for a child now - partners, both in the data's stages, health (where measured)
    /// and will to live at least the minimums, the last birth of each at least min_days_between_births ago, nobody of them
    /// expecting, the population below the cap.
    /// </summary>
    public bool MayWishChild(Inhabitant a, Inhabitant b, long tick)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (_rules.Child is not { } rule || ReferenceEquals(a, b) || !a.Partners.Contains(b.Id) || _rules.AtCap(_inhabitants.All.Count()))
        {
            return false;
        }

        return Fit(a, rule, tick) && Fit(b, rule, tick);
    }

    /// <summary>A1390 PR3: whether an inhabitant expects a child (either parent).</summary>
    public bool IsExpecting(string inhabitantId) => _expecting.Exists(e => e.A == inhabitantId || e.B == inhabitantId);

    /// <inheritdoc/>
    public void Advance(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        _now = world.Tick;
        foreach (var key in _cooldowns.Where(c => c.Value <= world.Tick).Select(c => c.Key).ToList())
        {
            _cooldowns.Remove(key);
        }

        BirthsDue(world);
        if (world.Tick % _ticksPerHour == 0)
        {
            Neglect(world);
        }

        for (var i = 0; i < _proposals.Count; i++)
        {
            var proposal = _proposals[i];
            var kind = proposal.Kind ?? Proposal;
            var (windowHours, againHours) = kind == ChildWish
                ? (_rules.Child?.WindowHours ?? 0, _rules.Child?.AskAgainHours ?? 2)
                : (_rules.Partnership?.WindowHours ?? 0, _rules.Partnership?.AskAgainHours ?? 2);
            if (world.Tick - proposal.Tick > windowHours * _ticksPerHour)
            {
                // Not answered within the window: the wish lapses - never a silent yes.
                _proposals.RemoveAt(i--);
                Rest(kind, proposal.From, proposal.To, world.Tick);
                continue;
            }

            if (_decisions.IsAskingPair(kind, proposal.To, proposal.From)
                || (proposal.AskedTick is { } asked && world.Tick - asked < againHours * _ticksPerHour)
                || !_inhabitants.TryGet(proposal.To, out var askedOne) || _inhabitants.IsAsleep(askedOne))
            {
                continue;
            }

            if (_decisions.AskPair(world, kind, proposal.To, proposal.From))
            {
                _proposals[i] = proposal with { AskedTick = world.Tick };
            }
        }
    }

    /// <summary>
    /// The decider answered a question of two: a yes to a proposal with the rules still met - partners; a yes to a wish for a
    /// child with the rules still met - one draw decides whether a child is expected; otherwise the pair rests.
    /// </summary>
    public void Answered(World world, string kind, string askedId, string proposerId, string action, string requestId)
    {
        ArgumentNullException.ThrowIfNull(world);
        var at = _proposals.FindIndex(p => p.From == proposerId && p.To == askedId && (p.Kind ?? Proposal) == kind);
        if (at < 0)
        {
            return;
        }

        var wish = _proposals[at];
        _proposals.RemoveAt(at);
        // A1390 PR5 (A2): both consents - the wish's request (or the routine) and the answer's.
        IReadOnlyList<string> consents = [wish.FromRequest ?? EventCauses.Routine, requestId];
        if (!_inhabitants.TryGet(proposerId, out var proposer) || !_inhabitants.TryGet(askedId, out var asked))
        {
            return;
        }

        if (kind == Proposal && action == Accept && _rules.MayPartner(proposer, asked))
        {
            proposer.Partners.Add(asked.Id);
            asked.Partners.Add(proposer.Id);
            _inhabitants.Report(new WorldEvent(Partnered, world.Tick, proposer.Id, null, asked.Id) { Causes = new EventCauses(consents, "may_partner") });
            return;
        }

        if (kind == ChildWish && action == AcceptChild && MayWishChild(proposer, asked, world.Tick) && _rules.Child is { } rule)
        {
            // Both said yes: one draw from the pair's own stream - a hit is an expectation, a miss rests the pair.
            var (a, b) = Pair(proposer.Id, asked.Id);
            var stream = $"family/conception/{a}|{b}";
            var drawn = world.Random.Get(stream).NextInt(0, 1000);
            if (drawn < rule.ConceptionPermille)
            {
                _expecting.Add(new SavedExpecting(a, b, world.Tick, world.Tick + ((long)rule.ExpectingDays * _ticksPerDay)));
                _inhabitants.Report(new WorldEvent(ChildExpected, world.Tick, proposer.Id, null, asked.Id) { Causes = new EventCauses(consents, "may_wish_child", stream, drawn) });
                return;
            }
        }

        Rest(kind, proposerId, askedId, world.Tick);
    }

    /// <inheritdoc/>
    public void WriteState(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        if (!HasState)
        {
            return;
        }

        hasher.Write("family").Write(_proposals.Count);
        foreach (var p in _proposals)
        {
            hasher.Write(p.From).Write(p.To).Write(p.Tick).Write(p.AskedTick ?? -1);

            // A1390 PR3: a wish for a child says so (a proposal hashes as before PR3).
            if (p.Kind is { } kind && kind != Proposal)
            {
                hasher.Write(kind);
            }

            // A1390 PR5: the request the wish came from, where there is one.
            if (p.FromRequest is { } fromRequest)
            {
                hasher.Write("from_request").Write(fromRequest);
            }
        }

        hasher.Write(_cooldowns.Count);
        foreach (var ((kind, a, b), until) in _cooldowns)
        {
            hasher.Write(a).Write(b).Write(until);
            if (kind != Proposal)
            {
                hasher.Write(kind);
            }
        }

        if (_expecting.Count > 0 || _lastBirths.Count > 0 || _births.Count > 0 || _caredAt.Count > 0)
        {
            hasher.Write("expecting").Write(_expecting.Count);
            foreach (var e in _expecting)
            {
                hasher.Write(e.A).Write(e.B).Write(e.SinceTick).Write(e.DueTick);
                foreach (var who in e.Retreated ?? [])
                {
                    hasher.Write("retreated").Write(who); // A3158
                }
            }

            hasher.Write(_lastBirths.Count);
            foreach (var (who, tick) in _lastBirths)
            {
                hasher.Write(who).Write(tick);
            }

            // A1390 PR3b: the births, once there are any (the hash of an expectation without one stays as in PR3a).
            if (_births.Count > 0)
            {
                hasher.Write("births").Write(_births.Count).Write(_nextNumber);
                foreach (var b in _births)
                {
                    hasher.Write(b.Child).Write(b.A).Write(b.B).Write(b.Tick);
                    if (b.Cradle is { } cradle)
                    {
                        hasher.Write("cradle").Write(cradle); // A3157
                    }
                }
            }

            // A1390 PR4: when the little ones were last looked after.
            if (_caredAt.Count > 0)
            {
                hasher.Write("cared").Write(_caredAt.Count);
                foreach (var (child, tick) in _caredAt)
                {
                    hasher.Write(child).Write(tick);
                }
            }
        }

        // A1391 PR5: names chosen and not yet given (hashed only when there are some).
        if (_pendingNames.Count > 0)
        {
            hasher.Write("pending_names").Write(_pendingNames.Count);
            foreach (var n in _pendingNames.Values)
            {
                hasher.Write(n.Parent).Write(n.Child).Write(n.Name).Write(n.RequestId);
            }
        }

    }

    /// <summary>The state to save.</summary>
    public FamilyState Capture() => new(
        [.. _proposals],
        [.. _cooldowns.Select(c => new SavedCooldown(c.Key.A, c.Key.B, c.Value, c.Key.Kind == Proposal ? null : c.Key.Kind))],
        _expecting.Count > 0 ? [.. _expecting] : null,
        _lastBirths.Count > 0 ? new SortedDictionary<string, long>(_lastBirths, StringComparer.Ordinal) : null,
        _births.Count > 0 ? [.. _births] : null,
        _nextNumber > 0 ? _nextNumber : null,
        _caredAt.Count > 0 ? new SortedDictionary<string, long>(_caredAt, StringComparer.Ordinal) : null,
        _pendingNames.Count > 0 ? [.. _pendingNames.Values] : null);

    /// <summary>
    /// The next id after every inhabitant there ever was (review GWTL #51284): a saved counter, never below the highest id living
    /// now or ever born - so an id that goes (death, A1392) is never given again. For births and, A1393, for newcomers.
    /// </summary>
    public string NextInhabitantId()
    {
        var number = Math.Max(_nextNumber, Math.Max(
            _inhabitants.All.Select(i => NumberOf(i.Id)).DefaultIfEmpty(0).Max(),
            Math.Max(_births.Select(b => NumberOf(b.Child)).DefaultIfEmpty(0).Max(), (FormerIds?.Invoke() ?? []).Select(NumberOf).DefaultIfEmpty(0).Max())) + 1);
        _nextNumber = number + 1;
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"inh-{number:000000}");
    }

    /// <summary>Restores a saved state (null: none).</summary>
    public void Restore(FamilyState? state)
    {
        _proposals.Clear();
        _cooldowns.Clear();
        _expecting.Clear();
        _lastBirths.Clear();
        _births.Clear();
        _births.AddRange(state?.Births ?? []);
        _nextNumber = state?.NextNumber ?? 0;
        _caredAt.Clear();
        foreach (var (child, tick) in state?.CaredAt ?? new Dictionary<string, long>())
        {
            _caredAt[child] = tick;
        }

        _pendingNames.Clear();
        foreach (var pending in state?.PendingNames ?? [])
        {
            _pendingNames[(pending.Parent, pending.Child)] = pending;
        }
        foreach (var p in state?.Proposals ?? [])
        {
            _proposals.Add(p);
        }

        foreach (var c in state?.Cooldowns ?? [])
        {
            _cooldowns[(c.Kind ?? Proposal, c.A, c.B)] = c.Until;
        }

        foreach (var e in state?.Expecting ?? [])
        {
            _expecting.Add(e);
        }

        foreach (var (who, tick) in state?.LastBirths ?? new Dictionary<string, long>())
        {
            _lastBirths[who] = tick;
        }
    }

    /// <summary>
    /// A1390 PR3b (B9 R8): an expectation whose day has come ends with a birth at the data's birth hour - a new inhabitant
    /// beside the first parent still there (or the other), lying on the ground beside it (A3213: nothing made for it), the event born. The cap
    /// does not hold a birth back (only new wishes). Without either parent the expectation ends without a birth.
    /// </summary>
    // A3173: eight fixed directions, the axes first - no draw, so the random streams stay as they were.
    private static readonly double Diagonal = Math.Sqrt(0.5);
    private static readonly (double X, double Z)[] Around = [(1, 0), (0, 1), (-1, 0), (0, -1), (Diagonal, Diagonal), (-Diagonal, Diagonal), (-Diagonal, -Diagonal), (Diagonal, -Diagonal)];

    /// <summary>
    /// A3173 (B9 R28, GWTL #53175), A3185 (GWTL #53705), A3213 (F5829 = A): where a newborn lies - in rings of
    /// <paramref name="besideM"/> around the parent up to <paramref name="searchM"/>, each on the eight fixed directions (axes
    /// first, no draw), among the spots free to lie on: the first that keeps the shelter the parent has (in front of a rock niche,
    /// not in it) and lies on a preferred biome (<paramref name="prefer"/>, soft ground); else the first keeping the shelter, else
    /// the first on a preferred biome, else the first free one; none (a raft) or no distance in the data: the parent's spot.
    /// A3213 (GWTL #54822): never a spot in water, also not at high tide (<see cref="Dry"/>); when none dry is within
    /// <paramref name="searchM"/> (the parent stands in the water), the rings go on up to <paramref name="drySearchM"/> for the
    /// first dry one free to lie on.
    /// </summary>
    internal Position NewbornSpot(Position parent, double? besideM, double? searchM, ICollection<string>? prefer = null, double? drySearchM = null, Func<Position, bool>? room = null)
    {
        if (besideM is not { } m)
        {
            return parent;
        }

        var sheltered = Sheltered?.Invoke(parent) == true;
        var preferred = prefer is { Count: > 0 } && BiomeAt is not null;
        (Position Spot, int Rank)? best = null;
        var rings = Math.Max(1, (int)Math.Floor(((searchM ?? m) / m) + 1e-9));
        for (var ring = 1; ring <= rings; ring++)
        {
            foreach (var (dx, dz) in Around)
            {
                var spot = new Position(parent.X + (dx * m * ring), parent.Z + (dz * m * ring));
                if (FreeToLie?.Invoke(parent, spot) == false || Dry?.Invoke(spot) == false || room?.Invoke(spot) == false)
                {
                    continue;
                }

                // The shelter weighs more than the ground: 0 best, 1 sheltered on other ground, 2 preferred ground unsheltered, 3 free.
                var soft = !preferred || (BiomeAt!.Invoke(spot) is { } biome && prefer!.Contains(biome));
                var rank = (sheltered && !Sheltered!.Invoke(spot) ? 2 : 0) + (soft ? 0 : 1);
                if (rank == 0)
                {
                    return spot;
                }

                if (best is null || rank < best.Value.Rank)
                {
                    best = (spot, rank);
                }
            }
        }

        if (best is null && Dry?.Invoke(parent) == false)
        {
            var farRings = Math.Max(rings, (int)Math.Floor(((drySearchM ?? searchM ?? m) / m) + 1e-9));
            for (var ring = rings + 1; ring <= farRings; ring++)
            {
                foreach (var (dx, dz) in Around)
                {
                    var spot = new Position(parent.X + (dx * m * ring), parent.Z + (dz * m * ring));
                    if (FreeToLie?.Invoke(parent, spot) != false && Dry!.Invoke(spot) && room?.Invoke(spot) != false)
                    {
                        return spot;
                    }
                }
            }
        }

        return best?.Spot ?? parent;
    }

    /// <summary>
    /// A3219 (GWTL #57198): where one standing at <paramref name="at"/> lays a child down - the rule for a newborn, and never in
    /// somebody (<paramref name="room"/>); null when there is no such place near.
    /// </summary>
    public Position? SetDownSpot(Position at, Func<Position, bool> room)
    {
        if (_rules.Child is not { } rule)
        {
            return null;
        }

        var spot = NewbornSpot(at, rule.NewbornBesideM, rule.NewbornSearchM, rule.NewbornPreferBiomes, rule.NewbornDrySearchM, room);
        return spot == at ? null : spot;
    }

    private void BirthsDue(World world)
    {
        if (_expecting.Count == 0 || _rules.Child is not { } rule || world.Now.Hour != rule.BirthHour || world.Now.Minute != 0)
        {
            return;
        }

        foreach (var due in _expecting.Where(e => world.Tick >= e.DueTick).ToList())
        {
            _expecting.Remove(due);
            var beside = _inhabitants.TryGet(due.A, out var a) ? a : _inhabitants.TryGet(due.B, out var b) ? b : null;
            if (beside is null)
            {
                continue;
            }

            // The sex from the births' stream.
            var id = NextInhabitantId();
            var sexDrawn = world.Random.Get("family/birth").NextInt(0, 2);
            var sex = sexDrawn == 0 ? "female" : "male";
            // A3173/A3213 (F5829 = A): the newborn lies on the ground beside the parent (not on its spot) - nothing is made for
            // it; a cradle comes only when someone invents one (B2741).
            var bed = NewbornSpot(beside.Position, rule.NewbornBesideM, rule.NewbornSearchM, rule.NewbornPreferBiomes, rule.NewbornDrySearchM);
            var child = _inhabitants.AddChild(world, id, sex, beside.Group, bed);
            _births.Add(new SavedBirth(child.Id, due.A, due.B, world.Tick));
            _caredAt[child.Id] = world.Tick;

            // A1390 PR4 (B9 R9): parents and newborn are bound from the start (the data's start relationship).
            if (_rules.Care?.StartRelationship is { } bond)
            {
                var relation = new Objects.Relation(bond.Affection, bond.Trust, bond.Respect);
                foreach (var parentId in new[] { due.A, due.B })
                {
                    if (_inhabitants.TryGet(parentId, out var parent))
                    {
                        parent.Relationships.Set(child.Id, relation);
                        child.Relationships.Set(parent.Id, relation);
                        parent.Met.Add(child.Id);
                        child.Met.Add(parent.Id);
                    }
                }
            }
            _lastBirths[due.A] = world.Tick;
            _lastBirths[due.B] = world.Tick;
            // A1390 PR5 (A2): a birth follows from its expectation (pair and tick), the due day is the core's check.
            _inhabitants.Report(new WorldEvent(Born, world.Tick, child.Id, null, beside.Id)
            {
                Causes = new EventCauses([], "expecting_due", "family/birth", sexDrawn, $"{ChildExpected}:{due.A}|{due.B}@{due.SinceTick}"),
            });
        }
    }

    /// <summary>
    /// A1390 PR4 (B9 R9): a baby or small child not looked after for the data's hours loses some will to live (never below the
    /// data's floor - never deadly this way) and some trust in its parents, by the hour. Grown out of the stages, it is no
    /// longer watched.
    /// </summary>
    private void Neglect(World world)
    {
        if (_rules.Care is not { } rule || _caredAt.Count == 0)
        {
            return;
        }

        foreach (var (childId, cared) in _caredAt.ToList())
        {
            if (!_inhabitants.TryGet(childId, out var child) || child.LifeStage is not { } stage || !rule.Stages.Contains(stage))
            {
                if (child?.LifeStage is not null)
                {
                    _caredAt.Remove(childId);
                }

                continue;
            }

            if (world.Tick - cared <= (long)rule.NeglectAfterHours * _ticksPerHour)
            {
                continue;
            }

            child.WillToLive = Math.Max(Math.Min(child.WillToLive, rule.WillFloor), child.WillToLive - rule.WillPerHour);
            foreach (var birth in _births.Where(b => b.Child == childId))
            {
                foreach (var parentId in new[] { birth.A, birth.B })
                {
                    if (child.Relationships.Get(parentId, new Objects.Relation(-1, -1, -1)) is { Trust: >= 0 } toParent)
                    {
                        child.Relationships.Set(parentId, toParent with { Trust = Math.Max(0, toParent.Trust - rule.TrustPerHour) });
                    }
                }
            }
        }
    }

    /// <summary>
    /// A1391 PR5 (review GWTL #51983-1): the decider's answer to name_person - the name passes the core's final check now (else
    /// null: the answer is dropped) and waits until the parent has carried out the naming (2 min, by the child); only then
    /// does the child have it (<see cref="NamingDone"/>). A later answer replaces a name still waiting.
    /// </summary>
    public string? ChooseName(World world, Inhabitant parent, Inhabitant child, string? proposed, string requestId, Func<string, bool> guardAllows)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(guardAllows);
        if (Checked(proposed, guardAllows) is not { } name)
        {
            return null;
        }

        _pendingNames[(parent.Id, child.Id)] = new SavedPendingName(parent.Id, child.Id, name, requestId);
        return name;
    }

    /// <summary>
    /// A1391 PR5 (B9 R20): the generation of an inhabitant from the births - 0 for one not born in the world (the first ones and
    /// newcomers), else one more than the older of its parents' generations.
    /// </summary>
    public int GenerationOf(string inhabitantId)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return Of(inhabitantId);

        int Of(string who) =>
            seen.Add(who) && _births.Find(b => b.Child == who) is { } birth ? Math.Max(Of(birth.A), Of(birth.B)) + 1 : 0;
    }

    /// <summary>A1391 PR5: the name a parent chose for the child and has not yet given, or null.</summary>
    public string? PendingName(string parentId, string childId) => _pendingNames.TryGetValue((parentId, childId), out var n) ? n.Name : null;

    // The naming was carried out by the child: the waiting name is given if it is still free (the child may have been named or
    // the name taken meanwhile - then it lapses).
    private void NamingDone(World world, Inhabitant parent, Inhabitant child, string action)
    {
        if (action != NamePerson || !_pendingNames.Remove((parent.Id, child.Id), out var pending) || child.Name is not null)
        {
            return;
        }

        NameChild(world, parent, child, pending.Name, pending.RequestId, _ => true);
    }

    /// <summary>
    /// A1391 PR3 (B9 R11): a parent's choice to name its child, with the decider's proposed name. The core's final check: a
    /// proper name in the shape of the name data, passing the guard (B3096), not the name of a living inhabitant nor what a
    /// living one calls the player (review GWTL #51983, the other way round of TakePlayerName). Passed:
    /// the child has it, both parents know it, the event named (its causes: the request, the check). Refused: null - the
    /// child stays unnamed and may be named later.
    /// </summary>
    public string? NameChild(World world, Inhabitant parent, Inhabitant child, string? proposed, string requestId, Func<string, bool> guardAllows)
    {
        // A free proper name (see Checked) is given at once - the way a done naming ends (NamingDone) and the tests' way in.
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(guardAllows);
        if (Checked(proposed, guardAllows) is not { } name)
        {
            return null;
        }

        child.Name = name;
        foreach (var birth in _births.Where(b => b.Child == child.Id))
        {
            foreach (var parentId in new[] { birth.A, birth.B })
            {
                if (_inhabitants.TryGet(parentId, out var each))
                {
                    each.KnownNames.Add(child.Id);
                }
            }
        }

        _inhabitants.Report(new WorldEvent(Named, world.Tick, parent.Id, null, child.Id) { Detail = name, Causes = new EventCauses([requestId], "proper_name") });
        return name;
    }

    // A3158: once per expectation and parent, when it ends an action at a shelter within retreat_hours before the birth.
    private void Retreat(WorldEvent worldEvent, string shelter)
    {
        var who = worldEvent.InhabitantId;
        var index = _expecting.FindIndex(e => (e.A == who || e.B == who) && e.Retreated?.Contains(who, StringComparer.Ordinal) != true);
        if (index < 0 || !ExpectsSoon(who, worldEvent.Tick))
        {
            return;
        }

        var e = _expecting[index];
        _expecting[index] = e with { Retreated = [.. e.Retreated ?? [], who] };
        _inhabitants.Report(new WorldEvent(Retreated, worldEvent.Tick, who, null, shelter)
        {
            Causes = new EventCauses([], "retreat_hours", null, null, $"{ChildExpected}:{e.A}|{e.B}@{e.SinceTick}"),
        });
    }

    private static long NumberOf(string id) =>
        id.Length > 4 && long.TryParse(id.AsSpan(4), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0;

    private void OnReported(WorldEvent worldEvent)
    {
        if (worldEvent.Kind == InhabitantsSystem.ActionFinished && worldEvent.TargetId is { } at && _expecting.Count > 0 && IsShelter?.Invoke(at) == true)
        {
            Retreat(worldEvent, at);
            return;
        }

        if (worldEvent.Kind != InhabitantsSystem.ActionFinished || worldEvent.TargetId is not { } targetId
            || !_inhabitants.TryGet(worldEvent.InhabitantId, out var actor) || !_inhabitants.TryGet(targetId, out var other))
        {
            return;
        }

        if (worldEvent.Action == Propose && _rules.MayPartner(actor, other) && !Pending(Proposal, actor.Id, other.Id) && !Rests(Proposal, actor.Id, other.Id, worldEvent.Tick))
        {
            // The first consent: carried out, the other one is asked (Advance).
            _proposals.Add(new SavedProposal(actor.Id, other.Id, worldEvent.Tick, null, FromRequest: worldEvent.RequestId));
        }
        else if (worldEvent.Action == Wish && MayWishChild(actor, other, worldEvent.Tick) && !Pending(ChildWish, actor.Id, other.Id) && !Rests(ChildWish, actor.Id, other.Id, worldEvent.Tick))
        {
            // A1390 PR3: the first consent to a child - the partner is asked in its own question.
            _proposals.Add(new SavedProposal(actor.Id, other.Id, worldEvent.Tick, null, ChildWish, worldEvent.RequestId));
        }
        else if (worldEvent.Action == Care && _caredAt.ContainsKey(other.Id))
        {
            // A1390 PR4: looked after now.
            _caredAt[other.Id] = worldEvent.Tick;
        }
        else if (worldEvent.Action == End && actor.Partners.Remove(other.Id))
        {
            other.Partners.Remove(actor.Id);
            _inhabitants.Report(new WorldEvent(PartnershipEnded, worldEvent.Tick, actor.Id, null, other.Id)
            {
                Causes = new EventCauses([worldEvent.RequestId ?? EventCauses.Routine], "partners"),
            });
            Rest(Proposal, actor.Id, other.Id, worldEvent.Tick);
        }
    }

    // One of two may wish for a child: its stage, health where measured, will to live, not expecting, its last birth long enough ago.
    private bool Fit(Inhabitant who, FamilyChild rule, long tick) =>
        who.LifeStage is { } stage && rule.Stages.Contains(stage)
        && (HealthOf is not { } health || health(who.Id) >= rule.MinHealth)
        && who.WillToLive >= rule.MinWillToLive
        && !IsExpecting(who.Id)
        && (!_lastBirths.TryGetValue(who.Id, out var born) || tick - born >= (long)rule.MinDaysBetweenBirths * _ticksPerDay);

    private bool Pending(string kind, string a, string b) =>
        _proposals.Exists(p => (p.Kind ?? Proposal) == kind && ((p.From == a && p.To == b) || (p.From == b && p.To == a)));

    private bool Rests(string kind, string a, string b, long tick)
    {
        var (x, y) = Pair(a, b);
        return _cooldowns.TryGetValue((kind, x, y), out var until) && tick < until;
    }

    private void Rest(string kind, string a, string b, long tick)
    {
        var hours = kind == ChildWish ? _rules.Child?.CooldownHours ?? 0 : _rules.Partnership?.CooldownHours ?? 0;
        if (hours > 0)
        {
            var (x, y) = Pair(a, b);
            _cooldowns[(kind, x, y)] = tick + (hours * _ticksPerHour);
        }
    }

    private static (string, string) Pair(string a, string b) => string.CompareOrdinal(a, b) <= 0 ? (a, b) : (b, a);

    // The core's final check of a child's name: a proper name in the shape of the name data, passing the guard (B3096), not the
    // name of a living inhabitant nor what a living one calls the player (review GWTL #51983-2). The trimmed name, or null.
    private string? Checked(string? proposed, Func<string, bool> guardAllows) =>
        proposed?.Trim() is { Length: > 0 } name && Content.ContentSet.IsProperName(name) && guardAllows(name)
        && !_inhabitants.All.Any(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(i.PlayerCalled, name, StringComparison.OrdinalIgnoreCase))
            ? name
            : null;
}
