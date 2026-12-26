using System.Collections.Frozen;
using GlassWorld.Contracts;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Behaviour;

/// <summary>An option the routine layer can choose.</summary>
/// <param name="Action">Action id.</param>
/// <param name="TargetId">Id of the target (an object, or another inhabitant for a consideration with target_inhabitant) or null.</param>
/// <param name="Score">Utility score (higher is better).</param>
public sealed record ScoredOption(string Action, string? TargetId, double Score)
{
    /// <summary>For a search (looking further away): the search key (need, else action) it serves; null otherwise.</summary>
    public string? SearchFor { get; init; }
}

/// <summary>
/// An option as the brain scores it, before any order (<see cref="UtilityBrain.Candidates"/>): the same
/// values as a <see cref="ScoredOption"/>, as a value, so choosing among thousands of them allocates nothing.
/// </summary>
/// <param name="Action">Action id.</param>
/// <param name="TargetId">Id of the target or null.</param>
/// <param name="Score">Utility score (higher is better).</param>
/// <param name="SearchFor">For a search: the search key it serves; null otherwise.</param>
/// <param name="Partner">A3156: the thing the action hands over (a giving action), or null.</param>
/// <param name="Destination">A3218: where to walk instead of the target's place - where the inhabitant last saw an own child it does not see now; null = the target's place.</param>
public readonly record struct Candidate(string Action, string? TargetId, double Score, string? SearchFor = null, string? Partner = null, Position? Destination = null);

/// <summary>
/// The routine layer (utility AI): scores the options the core allows with weights and curves from data
/// (content/behaviour/utility.json). It sees only the inhabitant's BELIEFS, never the truth. Ties are
/// broken by option order (action, then target id), so the choice is deterministic.
/// </summary>
public sealed class UtilityBrain
{
    private readonly (Consideration Data, Curve Curve, Curve? Novelty)[] _considerations;

    // A3231: the sleep place lines (sleep_place) - offered only between nightfall and bedtime, by Candidates alone.
    private readonly (Consideration Data, Curve Curve)[] _sleepPlaces;
    private readonly IReadOnlyDictionary<string, double> _neglectBelow;
    private readonly Familiarity? _familiarity;
    private readonly ActionRules _actions;
    private readonly Curve? _runtimeCurve;

    /// <summary>
    /// Creates the brain and checks ids against the action rules and needs. A search action must be an
    /// action without a target (<paramref name="targetlessActions"/>, the vocabulary's target none; without
    /// it: an action no rule needs a target for) on a consideration with a target property or an inhabitant
    /// target. A trait must be one of <paramref name="traits"/> (when given); exploring (novelty_curve) yields
    /// to the needs in <paramref name="neglectBelow"/> (need id to neglect threshold; without it: to every
    /// need). A consideration with an inhabitant target (W1744) needs an action aimed at inhabitants
    /// (<paramref name="inhabitantActions"/>, the vocabulary's target inhabitant, when given) and neither a
    /// target property nor avoided properties nor a novelty curve; who is familiar and who is asleep comes
    /// from <paramref name="familiarity"/> (without it such a consideration offers nothing; the content
    /// check refuses that combination).
    /// </summary>
    public UtilityBrain(UtilityWeights weights, ActionRules actions, IReadOnlySet<string> needs, IReadOnlySet<string> properties, IReadOnlySet<string>? targetlessActions = null, IReadOnlySet<string>? traits = null, IReadOnlyDictionary<string, double>? neglectBelow = null, Familiarity? familiarity = null, IReadOnlySet<string>? inhabitantActions = null)
    {
        ArgumentNullException.ThrowIfNull(weights);
        ArgumentNullException.ThrowIfNull(actions);
        Weights = weights;
        _familiarity = familiarity;
        _actions = actions;
        _runtimeCurve = weights.RuntimeNeed is { } runtime ? new Curve(runtime.Curve) : null;
        if (weights.SearchWeight > weights.UnknownTargetBelief)
        {
            // Trying something unknown close by is how inhabitants learn; searching far away must not outbid it.
            throw new InvalidDataException("Utility weights: search_weight must not exceed unknown_target_belief.");
        }

        _neglectBelow = neglectBelow ?? needs.ToDictionary(n => n, _ => 0.0, StringComparer.Ordinal);
        _considerations = [.. weights.Considerations.Where(c => c.SleepPlace is null).Select(c => (c, new Curve(c.Curve), c.NoveltyCurve is { } novelty ? new Curve(novelty) : null))];
        _sleepPlaces = [.. weights.Considerations.Where(c => c.SleepPlace is not null).Select(c => (c, new Curve(c.Curve)))]; // A3231
        var near = weights.Considerations.Where(c => c.TargetInhabitant is { MissedSince: InhabitantTargetMissedSince.Near, ArrivedM: not null }).ToList();
        NearM = near.Select(c => (double?)c.TargetInhabitant!.ArrivedM!.Value).Max();
        NearStages = near.Count == 0 || near.Any(c => c.TargetInhabitant!.Stages is null)
            ? null
            : new SortedSet<string>(near.SelectMany(c => c.TargetInhabitant!.Stages!), StringComparer.Ordinal);
        AimsAtInhabitants = _considerations.Any(c => c.Data.TargetInhabitant is not null) || _sleepPlaces.Any(c => c.Data.TargetInhabitant is not null);
        foreach (var (c, _, novelty) in _considerations)
        {
            if (novelty is not null && c.SearchAction is not null)
            {
                // A1506: trying the unknown is done on what is in sight - never a search for something new far away.
                throw new InvalidDataException($"Utility consideration for '{c.Action}': novelty_curve needs search_action null.");
            }

            if (c.Trait is { } trait && traits is not null && !traits.Contains(trait))
            {
                throw new InvalidDataException($"Utility consideration for '{c.Action}' uses an unknown trait '{trait}'.");
            }

            _ = actions.Timing(c.Action);
            if (c.TargetInhabitant is not null)
            {
                if (c.TargetProperty is not null || c.AvoidProperties.Count > 0 || novelty is not null)
                {
                    throw new InvalidDataException($"Utility consideration for '{c.Action}': target_inhabitant needs target_property and novelty_curve null and no avoid_properties.");
                }

                if (c.TargetInhabitant.HoldsProperty is { Count: > 0 } held
                    && (c.TargetInhabitant.NeedOfTarget is null || held.Any(p => !properties.Contains(p))))
                {
                    throw new InvalidDataException($"Utility consideration for '{c.Action}': holds_property needs need_of_target and known properties.");
                }

                if (c.TargetInhabitant.PassesOn == true && c.TargetInhabitant.NeedOfTarget is not null)
                {
                    throw new InvalidDataException($"Utility consideration for '{c.Action}': passes_on and need_of_target do not go together.");
                }

                if (inhabitantActions is not null && !inhabitantActions.Contains(c.Action))
                {
                    throw new InvalidDataException($"Utility consideration for '{c.Action}': target_inhabitant needs an action aimed at inhabitants (vocabulary target inhabitant).");
                }
            }

            if (c.TargetInhabitant is { } target
                && ((target.Relation == InhabitantTargetRelation.Own_child) != (target.OutOfSight == true)
                    || (target.OutOfSight == true && (target.MissedFullHours is null || target.ArrivedM is null || target.NeedOfTarget is not null || target.PassesOn == true))
                    || ((target.KinStages is { Count: > 0 } || target.MissedSince is not null) && target.Relation != InhabitantTargetRelation.Own_child)))
            {
                // A3218: the own child out of sight is one shape - the hours since it was seen are the input, nothing of the child itself.
                throw new InvalidDataException($"Utility consideration for '{c.Action}': relation own_child goes with out_of_sight, missed_full_hours and arrived_m (no need_of_target, no passes_on); kin_stages and missed_since only with own_child.");
            }

            if (c.TargetInhabitant is { } small && !ArmsShape(small))
            {
                throw new InvalidDataException($"Utility consideration for '{c.Action}': alone_within_m and in_own_arms go with relation familiar and stages, without need_of_target, passes_on and each other; in_own_arms with exactly one of carried_full_hours and settled_within_m, which need it; minded_by_stages with alone_within_m and settled_within_m, and only there.");
            }

            if (c.ByRelation is { Count: > 0 } && c.TargetInhabitant is null)
            {
                throw new InvalidDataException($"Utility consideration for '{c.Action}': by_relation needs target_inhabitant.");
            }

            if (c.SearchAction is { } search)
            {
                _ = actions.Timing(search);
                if ((c.TargetProperty is null && c.TargetInhabitant is null) || !(targetlessActions?.Contains(search) ?? !actions.NeedsTarget(search)))
                {
                    throw new InvalidDataException($"Utility consideration for '{c.Action}': search_action '{search}' needs a target_property or a target_inhabitant and must be an action without a target.");
                }
            }

            if (c.SearchRemembered == true && (c.SearchAction is null || c.TargetInhabitant is { OutOfSight: true }
                || weights.SearchRememberedHalfM is null || weights.SearchRememberedHalfHours is null || weights.SearchArrivedM is null))
            {
                // A3261: looking where it remembers what would help - the data says how near and fresh weigh and when it has looked there.
                throw new InvalidDataException($"Utility consideration for '{c.Action}': search_remembered needs a search_action (not with out_of_sight) and search_remembered_half_m, search_remembered_half_hours and search_arrived_m.");
            }

            if (c.RequiresAlso is not null && (c.TargetProperty is null || c.SearchAction is not null))
            {
                throw new InvalidDataException($"Utility consideration for '{c.Action}': requires_also needs a target_property and no search_action.");
            }

            if ((c.Need is not null && !needs.Contains(c.Need))
                || (c.TargetProperty is not null && !properties.Contains(c.TargetProperty))
                || (c.RequiresAlso is not null && !properties.Contains(c.RequiresAlso))
                || c.AvoidProperties.Any(p => !properties.Contains(p)))
            {
                throw new InvalidDataException($"Utility consideration for '{c.Action}' uses an unknown need or property.");
            }
        }
    }

    // A3219: a child lying alone, or the one in the own arms - each one shape, nothing mixed.
    private static bool ArmsShape(InhabitantTarget t)
    {
        var inArms = t.InOwnArms == true;
        if (inArms ? t.CarriedFullHours is null == t.SettledWithinM is null : t.CarriedFullHours is not null || t.SettledWithinM is not null)
        {
            return false;
        }

        if (t.MindedByStages is { Count: > 0 } != (t.AloneWithinM is not null || t.SettledWithinM is not null))
        {
            return false;
        }

        return (!inArms && t.AloneWithinM is null)
            || (inArms != t.AloneWithinM is not null && t.Relation == InhabitantTargetRelation.Familiar && t.Stages is { Count: > 0 } && t.NeedOfTarget is null && t.PassesOn != true);
    }

    /// <summary>The data in use.</summary>
    public UtilityWeights Weights { get; }

    /// <summary>A3218 (GWTL #54626): the largest arrived_m of the lines that count from near (missed_since); null = none does.</summary>
    public double? NearM { get; }

    /// <summary>
    /// A3218 (GWTL #54861 (2)): the life stages of the children the lines that count from near are for - only children of these
    /// stages have a near time; null with a near line for every stage (or with no near line, see <see cref="NearM"/>).
    /// </summary>
    public IReadOnlySet<string>? NearStages { get; }

    /// <summary>
    /// What a thing is by being made (the invention data's implied properties, D9): unknown counts as not, never as
    /// the unknown-target belief - nobody takes a found thing for a made one (GW2 D971).
    /// </summary>
    public FrozenSet<string> MadeProperties { get; internal set; } = FrozenSet<string>.Empty;

    /// <summary>A1713: whether a property of a type is visible at a glance (looking data; set at load); null = nothing is.</summary>
    public Func<string, string, bool>? Visible { get; internal set; }

    /// <summary>Whether any consideration aims at other inhabitants (target_inhabitant, W1744).</summary>
    public bool AimsAtInhabitants { get; }

    /// <summary>Who is familiar and who is asleep for considerations with an inhabitant target; null without the data.</summary>
    public Familiarity? Familiarity => _familiarity;

    /// <summary>
    /// Whether the inhabitant's needs suggest an action (F5275 A): an action with need-based considerations
    /// is suggested only while one of them gives it some urgency (weight x the need's curve above 0); an
    /// action without any is always suggested. An exploring consideration (novelty_curve) counts the same
    /// way: it suggests its action on <paramref name="targetTypeId"/> while its score there is above 0
    /// (curiosity, novelty, no pressing need; TL #19921). Data only - no action names in code.
    /// </summary>
    public bool NeedSuggests(Inhabitant inhabitant, string action, string? targetTypeId = null)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        var needBased = false;
        foreach (var (c, curve, novelty) in _considerations)
        {
            if (!string.Equals(c.Action, action, StringComparison.Ordinal))
            {
                continue;
            }

            if (novelty is not null)
            {
                needBased = true;
                if (targetTypeId is not null && Exploring(inhabitant, c, curve, novelty, targetTypeId) > 0)
                {
                    return true;
                }

                continue;
            }

            // GW2 D971: a consideration about a made thing suggests nothing for a thing the inhabitant does not know
            // to be made (use is not offered on clay).
            if (targetTypeId is not null && !MadeAsBelieved(inhabitant, c, targetTypeId))
            {
                needBased = true;
                continue;
            }

            // A1713 (D1112 #11): an unknown thing is tried only where the inhabitant has seen what the data name (water to drink).
            if (targetTypeId is not null && SeenFactor(inhabitant, targetTypeId, c) <= 0)
            {
                needBased = true;
                continue;
            }

            // A1726: a known_only consideration suggests its action only on what the inhabitant believes has the property.
            if (targetTypeId is not null && c.KnownOnly == true && c.TargetProperty is { } known && BelievedFactor(inhabitant, targetTypeId, known) <= 0)
            {
                needBased = true;
                continue;
            }

            // A consideration that yields to the needs (yields_to_needs, B2-6 R14) counts like a need-based
            // one: it suggests its action only while the needs leave room for it.
            var yields = c.YieldsToNeeds ?? false;
            if (c.Need is null && (!yields || c.TargetInhabitant?.NeedOfTarget is not null))
            {
                // A3156: a line on another's need (need_of_target) is no need of the asker's - the decider offers the action as without it.
                continue;
            }

            needBased = true;
            if (c.Weight * curve.At(c.Need is null ? 1.0 : inhabitant.Needs.GetValueOrDefault(c.Need, 1.0)) * TraitFactor(inhabitant, c) * (yields ? Calm(inhabitant) : 1.0) > 0)
            {
                return true;
            }
        }

        return !needBased;
    }

    /// <summary>Whether the inhabitant believes the target is made, where the consideration asks for it (true otherwise).</summary>
    /// <summary>
    /// Whether the inhabitant believes a thing of <paramref name="typeId"/> is made wherever an action's considerations
    /// ask for it (GW2 D971, #358): true for actions that ask for no made-property. Used where an action is offered
    /// without the needs' say (an intention in a free moment, B2687), so 'use' is still not offered on clay.
    /// </summary>
    public bool BelievesMadeFor(Inhabitant inhabitant, string action, string typeId)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        return _considerations.Where(c => string.Equals(c.Data.Action, action, StringComparison.Ordinal))
            .All(c => MadeAsBelieved(inhabitant, c.Data, typeId));
    }

    private bool MadeAsBelieved(Inhabitant inhabitant, Consideration c, string typeId) =>
        new[] { c.TargetProperty, c.RequiresAlso }.All(p => p is null || !MadeProperties.Contains(p)
            || (inhabitant.Beliefs.TryGet(typeId, p, out var belief) && belief.Value));

    /// <summary>
    /// Whether an action is about made things (D999): one of its considerations asks for a made property
    /// (target_property or requires_also among <see cref="MadeProperties"/>) - 'use' in the shipped data. Since A1726
    /// 'use' is also about what shelters by nature (a rock niche); which things a free moment offers is still
    /// <see cref="BelievesMadeFor"/>, so only made things.
    /// </summary>
    public bool IsAboutMadeThings(string action)
    {
        var of = _considerations.Where(c => string.Equals(c.Data.Action, action, StringComparison.Ordinal)).ToList();
        return MadeProperties.Count > 0 && of.Count > 0
            && of.Any(c => (c.Data.TargetProperty is { } p && MadeProperties.Contains(p)) || (c.Data.RequiresAlso is { } q && MadeProperties.Contains(q)));
    }

    /// <summary>Whether an action serves a need: one of its considerations names that need (data).</summary>
    public bool Serves(string action, string need) =>
        _considerations.Any(c => string.Equals(c.Data.Action, action, StringComparison.Ordinal) && string.Equals(c.Data.Need, need, StringComparison.Ordinal));

    /// <summary>The key a search is kept under (its need, else its action).</summary>
    public static string SearchKey(Consideration consideration)
    {
        ArgumentNullException.ThrowIfNull(consideration);
        return consideration.Need ?? consideration.Action;
    }

    /// <summary>All options with their scores, best first; ties in option order.</summary>
    public IReadOnlyList<ScoredOption> Score(Inhabitant inhabitant, IReadOnlyList<WorldObject> perceived) =>
        Score(inhabitant, perceived, new HashSet<string>(StringComparer.Ordinal), null);

    /// <summary>
    /// Working memory of <see cref="Candidates"/>, kept by the caller from call to call (one per world: the
    /// brain itself is content and may serve several worlds at once). The list a call returns is this
    /// scratch's and holds until the next call with it.
    /// </summary>
    public sealed class Scratch
    {
        /// <summary>
        /// Whether an inhabitant feels a sensation now, for considerations with <c>when_felt</c> (K4); null = it feels
        /// nothing, so such considerations are not offered. Set by the caller that owns this scratch.
        /// </summary>
        public Func<Inhabitant, string, bool>? Feels { get; set; }

        /// <summary>
        /// A3158: whether the inhabitant itself expects a child born soon (family retreat_hours), for considerations with
        /// <c>when_expecting</c>; null = nobody does, so such considerations are not offered. Set by the caller.
        /// </summary>
        public Func<Inhabitant, bool>? ExpectsSoon { get; set; }

        /// <summary>
        /// A3231: whether it is between nightfall and bedtime now (togetherness), for considerations with <c>when_before_bedtime</c>;
        /// null = never, so such considerations are not offered. Set by the caller.
        /// </summary>
        public Func<bool>? BeforeBedtime { get; set; }

        /// <summary>
        /// A3231: where the inhabitant would lie down to sleep near a place (inhabitant, place, arrive_m, keep_from_heat_m) - on dry
        /// ground, reached on foot before bedtime - or null when it cannot get there in time. Null = no sleep place is offered.
        /// </summary>
        public Func<Inhabitant, Position, double, double?, Position?>? SleepSpot { get; set; }

        /// <summary>
        /// GWTL #56021: while true the inhabitant goes to sleep anyway (the choice WHERE) or the decider is asked - a place is not
        /// held back until it is time to set off (SleepSpot without leave_ahead). Set and reset by the brain around those calls.
        /// </summary>
        public bool SleepingAnyway { get; set; }

        /// <summary>A3231: whether a thing warms now (a fire that burns, not one gone out or only embers); null = nothing does.</summary>
        public Func<WorldObject, bool>? WarmsNow { get; set; }

        /// <summary>A3231: the places the inhabitant remembers how it felt at (body felt_places, nearest first); null = none.</summary>
        public Func<Inhabitant, IReadOnlyList<(string Felt, Position At, long Tick)>>? FeltPlaces { get; set; }

        /// <summary>
        /// B3057 (A2812): a factor on searching further away for a need (inhabitant id, need), 0..1 and never 0 by its
        /// data - frequent help from the player makes the own search for the same thing weaker. Null = 1.
        /// </summary>
        public Func<string, string, double>? SearchFactor { get; set; }

        /// <summary>
        /// A1391 PR5 (B9 R20): whether the teller has something to pass on to the listener by the action (the knowledge
        /// data's pass_on); null = nothing, so a consideration with passes_on offers nothing.
        /// </summary>
        public Func<Inhabitant, Inhabitant, string, bool>? HasToPass { get; set; }

        /// <summary>A3156: the type of a thing by its id (what the inhabitant holds), or null; without it holds_property offers nothing.</summary>
        public Func<string, string?>? TypeOfThing { get; set; }

        /// <summary>
        /// A3218: the children an inhabitant looks after (relation own_child) - its own (Own true) and, while neither parent of a
        /// child lives, a grandchild or younger sibling (Own false); facts it knows. Null = nobody, so such considerations offer nothing.
        /// </summary>
        public Func<Inhabitant, IReadOnlyList<(string Id, bool Own)>>? KinToLookAfter { get; set; }

        /// <summary>
        /// A3220 (GWTL #55405): what one sees of another's need (its signs) - null for one that shows no signs, then the need itself
        /// counts. Null = nobody shows signs. Set by the caller.
        /// </summary>
        public Func<Inhabitant, string, double?>? NeedAsSeen { get; set; }

        /// <summary>A3261 (GWTL #56512): whether the first knows that the second died (its own knowledge, A3251); null = it knows of no death.</summary>
        public Func<string, string, bool>? KnowsDeath { get; set; }

        /// <summary>A3219: the child an inhabitant carries in its arms and since which tick, or null; null = nobody carries anybody.</summary>
        public Func<string, (string Child, long Since)?>? InArmsOf { get; set; }

        /// <summary>A3219: whether somebody is carried in the arms; null = nobody is.</summary>
        public Func<string, bool>? IsCarried { get; set; }

        /// <summary>A3219: the actions done with the hands on somebody, on a sleeper too; null = none.</summary>
        public IReadOnlySet<string>? HandsOn { get; set; }

        /// <summary>A3219: whether one sees a sign of a need on somebody (A3220); null = nobody shows any.</summary>
        public Func<Inhabitant, bool>? ShowsSign { get; set; }

        /// <summary>A3219: whether a place lies under a shelter; null = none does.</summary>
        public Func<Position, bool>? ShelteredAt { get; set; }

        /// <summary>A3218: an inhabitant by id (alive), or null.</summary>
        public Func<string, Inhabitant?>? InhabitantById { get; set; }

        /// <summary>A3218: whether a place can be walked to from another (route map); null = everything can.</summary>
        public Func<Position, Position, bool>? Walkable { get; set; }

        /// <summary>A3218: the world's tick now and its ticks per hour - for the hours since an inhabitant last saw another.</summary>
        public (long Tick, long PerHour) Clock { get; set; }

        internal List<Candidate> Options { get; } = [];

        internal Dictionary<string, int> Types { get; } = new(StringComparer.Ordinal);

        internal List<string> TypeIds { get; } = [];

        internal int[] TypeOf { get; set; } = [];

        internal double[] Near { get; set; } = [];

        internal double[] PerType { get; set; } = [];
    }

    /// <summary>
    /// The order of the options: higher score first, then action, then target id (none first), then the
    /// order they were made in. A total order, so "the best" is the same whether one sorts or looks for it.
    /// </summary>
    public static int Compare(in Candidate a, int madeA, in Candidate b, int madeB)
    {
        var order = b.Score.CompareTo(a.Score);
        if (order == 0)
        {
            order = string.CompareOrdinal(a.Action, b.Action);
        }

        if (order == 0)
        {
            order = string.CompareOrdinal(a.TargetId ?? string.Empty, b.TargetId ?? string.Empty);
        }

        return order != 0 ? order : madeA.CompareTo(madeB);
    }

    /// <summary>
    /// All options with their scores, best first. A consideration with a search action also offers looking
    /// further away while the inhabitant believes some kind of thing helps, scored urgency x surest such
    /// belief x search_weight, so a weak target in sight competes fairly. Searches in
    /// <paramref name="givenUp"/> are not offered; <paramref name="searching"/> receives the keys whose
    /// search is still called for (need not met, nothing in sight that seems as good as searching).
    /// <para>
    /// A consideration with an inhabitant target (W1744) offers its action on every inhabitant of
    /// <paramref name="inSight"/> (the others the inhabitant sees and can walk to) that it is familiar with
    /// and that is awake, scored urgency x distance factor and only while that is above 0. Its search action
    /// is offered (urgency x search_weight) while the inhabitant knows someone familiar and none of them is
    /// there: in sight with the action offered on them, or in sight and asleep (nobody walks off from a
    /// sleeping partner).
    /// </para>
    /// </summary>
    public IReadOnlyList<ScoredOption> Score(Inhabitant inhabitant, IReadOnlyList<WorldObject> perceived, IReadOnlySet<string> givenUp, ISet<string>? searching, IReadOnlyList<Inhabitant>? inSight = null)
    {
        var options = Candidates(inhabitant, perceived, givenUp, searching, inSight, new Scratch());
        var order = new int[options.Count];
        for (var i = 0; i < order.Length; i++)
        {
            order[i] = i;
        }

        Array.Sort(order, (x, y) => Compare(options[x], x, options[y], y));
        var sorted = new ScoredOption[order.Length];
        for (var i = 0; i < order.Length; i++)
        {
            var option = options[order[i]];
            sorted[i] = new ScoredOption(option.Action, option.TargetId, option.Score) { SearchFor = option.SearchFor };
        }

        return sorted;
    }

    /// <summary>
    /// The options of <see cref="Score(Inhabitant, IReadOnlyList{WorldObject}, IReadOnlySet{string}, ISet{string}?, IReadOnlyList{Inhabitant}?)"/>
    /// with the same scores, in the order they are made (consideration by consideration, thing by thing),
    /// not sorted: the routine needs the best one, found with <see cref="Compare"/>, not the whole order.
    /// <para>
    /// What a consideration asks about a thing in sight depends on the thing's type and its distance only,
    /// so both are worked out once (per type, per thing) and not once per consideration and thing: on the
    /// start island an inhabitant sees more than a thousand things of a few dozen kinds.
    /// </para>
    /// </summary>
    public List<Candidate> Candidates(Inhabitant inhabitant, IReadOnlyList<WorldObject> perceived, IReadOnlySet<string> givenUp, ISet<string>? searching, IReadOnlyList<Inhabitant>? inSight, Scratch scratch)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        ArgumentNullException.ThrowIfNull(perceived);
        ArgumentNullException.ThrowIfNull(givenUp);
        ArgumentNullException.ThrowIfNull(scratch);
        var options = scratch.Options;
        options.Clear();
        var types = scratch.Types;
        var typeIds = scratch.TypeIds;
        types.Clear();
        typeIds.Clear();
        if (scratch.TypeOf.Length < perceived.Count)
        {
            scratch.TypeOf = new int[Math.Max(perceived.Count, 2 * scratch.TypeOf.Length)];
            scratch.Near = new double[scratch.TypeOf.Length];
        }

        var typeOf = scratch.TypeOf;
        var near = scratch.Near;
        for (var i = 0; i < perceived.Count; i++)
        {
            var obj = perceived[i];
            if (!types.TryGetValue(obj.TypeId, out var type))
            {
                type = typeIds.Count;
                types.Add(obj.TypeId, type);
                typeIds.Add(obj.TypeId);
            }

            typeOf[i] = type;
            near[i] = DistanceFactor(inhabitant.Position, obj.Position);
        }

        if (scratch.PerType.Length < typeIds.Count)
        {
            scratch.PerType = new double[Math.Max(typeIds.Count, 2 * scratch.PerType.Length)];
        }

        var perType = scratch.PerType;
        var nearInSight = new List<int>();
        foreach (var (c, curve, novelty) in _considerations)
        {
            if (!Applies(inhabitant, c, scratch))
            {
                continue;
            }

            if (novelty is not null)
            {
                // Exploring (TL #19921): every thing in sight, by how little the inhabitant knows of its kind.
                for (var type = 0; type < typeIds.Count; type++)
                {
                    perType[type] = Exploring(inhabitant, c, curve, novelty, typeIds[type]);
                }

                for (var i = 0; i < perceived.Count; i++)
                {
                    var score = perType[typeOf[i]] * near[i];
                    if (score > 0)
                    {
                        options.Add(new Candidate(c.Action, perceived[i].Id, score));
                    }
                }

                continue;
            }

            var urgency = c.Weight * curve.At(c.Need is null ? 1.0 : inhabitant.Needs.GetValueOrDefault(c.Need, 1.0)) * TraitFactor(inhabitant, c);
            if (c.YieldsToNeeds ?? false)
            {
                // B2-6 R14: gives way to pressing needs, like exploring by novelty.
                urgency *= Calm(inhabitant);
            }

            if (c.TargetInhabitant is { OutOfSight: true } missed)
            {
                // A3218 (GWTL #54360/#54382): an own child not in sight - from the inhabitant's own memory of it, never its truth.
                Missed(inhabitant, c, missed, curve, inSight ?? [], givenUp, searching, scratch, options, nearInSight);
                continue;
            }

            if (c.TargetInhabitant is { NeedOfTarget: { } ofTarget } aimed)
            {
                // A1390 PR4 (B9 R9): the other's own need is the input (a baby's hunger) - a consideration, no rule.
                Cared(inhabitant, c, aimed, curve, ofTarget, inSight ?? [], scratch, options);
                continue;
            }

            if (c.TargetInhabitant is { InOwnArms: true } carried)
            {
                InArms(inhabitant, c, carried, curve, urgency, inSight ?? [], scratch, options);
                continue;
            }

            if (c.TargetInhabitant is { AloneWithinM: { } alone } lying)
            {
                LyingAlone(inhabitant, c, lying, alone, urgency, inSight ?? [], scratch, options);
                continue;
            }

            if (c.TargetInhabitant is { PassesOn: true } teaching)
            {
                // A1391 PR5 (B9 R20): teaching the young - only one it has something to tell, by its relation to them.
                Taught(inhabitant, c, teaching, urgency, inSight ?? [], scratch.HasToPass, options);
                continue;
            }

            if (c.TargetInhabitant is not null)
            {
                Company(inhabitant, c, urgency, inSight ?? [], givenUp, searching, scratch, options);
                continue;
            }

            if (c.ToOwnPlace == true)
            {
                // A2396 (B2540): putting away - the held thing, while it is away from its own place (or has none yet).
                if (inhabitant.Held is { } held && urgency > 0
                    && (inhabitant.OwnPlace is not { } own || Distance(own, inhabitant.Position) > (c.OwnPlaceRadiusM ?? 0)))
                {
                    options.Add(new Candidate(c.Action, held, urgency));
                }

                continue;
            }

            if (c.TargetProperty is null)
            {
                options.Add(new Candidate(c.Action, null, urgency));
                continue;
            }

            for (var type = 0; type < typeIds.Count; type++)
            {
                perType[type] = (c.KnownOnly == true ? BelievedFactor(inhabitant, typeIds[type], c.TargetProperty) : BeliefFactor(inhabitant, typeIds[type], c.TargetProperty)) * AvoidFactor(inhabitant, typeIds[type], c.AvoidProperties) * AlsoFactor(inhabitant, typeIds[type], c.RequiresAlso)
                    * SeenFactor(inhabitant, typeIds[type], c);
            }

            var bestInSight = 0.0;
            for (var i = 0; i < perceived.Count; i++)
            {
                var belief = perType[typeOf[i]];
                if (belief > 0)
                {
                    var score = urgency * belief * near[i];
                    options.Add(new Candidate(c.Action, perceived[i].Id, score));
                    bestInSight = Math.Max(bestInSight, score);
                }
            }

            var known = SurestHelpfulBelief(inhabitant, c.TargetProperty, c.AvoidProperties);
            if (c.SearchAction is { } search && urgency > 0 && known > 0)
            {
                // The inhabitant knows of a kind of thing that would help: the need's urgency drives looking
                // for it further away (the data names the action), instead of waiting where nothing turns up.
                var key = SearchKey(c);
                var score = urgency * known * Weights.SearchWeight * (c.Need is { } need && scratch.SearchFactor is { } factor ? factor(inhabitant.Id, need) : 1.0);
                if (score > bestInSight)
                {
                    searching?.Add(key);
                }

                if (!givenUp.Contains(key))
                {
                    // A3261 (GWTL #55621): first where it remembers such a thing (Destination), only without one at random nearby.
                    options.Add(new Candidate(search, null, score, key, Destination: c.SearchRemembered == true ? RememberedPlace(inhabitant, c, scratch) : null));
                }
            }
        }

        // A3231 (GWTL #55389): going to a place to sleep there, between nightfall and bedtime - a possibility, never a script; only
        // places of its own knowledge, reached before bedtime. Kept apart from the other lines: they suggest nothing else (the decider's
        // sleep, the gait, the player's hints stay as they were).
        // GWTL #55717: the way is looked for only for the best place by the air line, then the next, until one fits - the routine
        // takes the best place it can reach, one candidate.
        if (_sleepPlaces.Length > 0 && scratch.BeforeBedtime?.Invoke() == true)
        {
            SleepPlaces(inhabitant, perceived, inSight ?? [], scratch, 1, false, false, (c, _, spot, score) => options.Add(new Candidate(c.Action, null, score, Destination: spot)));
        }

        // A3218 (GWTL #54626): a child in sight missed since the inhabitant was last near it - where the same action on it is also
        // offered through a need of the child, the stronger one counts.
        if (nearInSight.Count > 0)
        {
            var drop = new SortedSet<int>();
            foreach (var at in nearInSight)
            {
                var missed = options[at];
                var same = Enumerable.Range(0, options.Count).Where(i => i != at && options[i].Action == missed.Action && options[i].TargetId == missed.TargetId
                    && options[i].Destination is null && options[i].SearchFor is null).ToList();
                if (same.Count > 0 && same.Max(i => options[i].Score) >= missed.Score)
                {
                    drop.Add(at);
                }
                else
                {
                    drop.UnionWith(same);
                }
            }

            foreach (var at in drop.Reverse())
            {
                options.RemoveAt(at);
            }
        }

        return options;
    }

    /// <summary>
    /// A1372 (TL B2658): options for the needs inventions brought, after <see cref="Candidates"/>. For each such
    /// need the inhabitant has, its urgency (data runtime_need: weight x curve of its value, yielding to pressing
    /// needs if the data say so) for the need's first action with timing on every thing of the invention's type
    /// in sight, nearer scores higher. No search: only things in sight. Without the data nothing is added.
    /// </summary>
    public void AddRuntimeNeeds(Inhabitant inhabitant, IReadOnlyList<WorldObject> perceived, IReadOnlyList<Inhabitants.NeedInfo> needs, List<Candidate> options)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        ArgumentNullException.ThrowIfNull(perceived);
        ArgumentNullException.ThrowIfNull(needs);
        ArgumentNullException.ThrowIfNull(options);
        if (Weights.RuntimeNeed is not { } data || _runtimeCurve is null)
        {
            return;
        }

        foreach (var need in needs)
        {
            if (!inhabitant.Needs.TryGetValue(need.Id, out var value) || need.Actions.FirstOrDefault(_actions.HasTiming) is not { } action)
            {
                continue;
            }

            var urgency = data.Weight * _runtimeCurve.At(value) * (data.YieldsToNeeds ?? false ? Calm(inhabitant) : 1.0);
            if (urgency <= 0)
            {
                continue;
            }

            foreach (var obj in perceived)
            {
                if (string.Equals(obj.TypeId, need.SourceTypeId, StringComparison.Ordinal))
                {
                    options.Add(new Candidate(action, obj.Id, urgency * DistanceFactor(inhabitant.Position, obj.Position)));
                }
            }
        }
    }

    /// <summary>
    /// A1390 PR4 (B9 R9): a consideration whose input is the other's need - for every familiar one in sight in the data's stages
    /// and awake, weight x curve(its need) x the inhabitant's trait factors x nearness. Never for oneself.
    /// </summary>
    private void Cared(Inhabitant inhabitant, Consideration c, InhabitantTarget aimed, Curve curve, string need, IReadOnlyList<Inhabitant> inSight, Scratch scratch, List<Candidate> options)
    {
        var (typeOf, seen) = (scratch.TypeOfThing, scratch.NeedAsSeen);
        if (_familiarity is not { } familiarity)
        {
            return;
        }

        // A3156: sharing - only with a thing in hand (or held container) it believes would help; that thing is the partner.
        string? partner = null;
        if (aimed.HoldsProperty is { Count: > 0 } wanted)
        {
            partner = (inhabitant.Held is { } hand ? inhabitant.Carried.Prepend(hand) : inhabitant.Carried)
                .FirstOrDefault(id => typeOf?.Invoke(id) is { } type && wanted.Any(p => BelievedFactor(inhabitant, type, p) > 0));
            if (partner is null)
            {
                return;
            }
        }

        // A3156: yielding to its own pressing needs, as the data say (one shares what it does not need now).
        var calm = c.YieldsToNeeds ?? false ? Calm(inhabitant) : 1.0;

        foreach (var other in inSight)
        {
            // A3218 (GWTL #54382): a sleeping child counts only in great need (the action's asleep_below); care does not wake it.
            // A3219: what is done with the hands on it (taking it up) does not wake it either.
            if (ReferenceEquals(other, inhabitant) || (familiarity.Asleep(other) && scratch.HandsOn?.Contains(c.Action) != true && !_actions.ToSleeper(c.Action, other.Needs, n => seen?.Invoke(other, n))) || !familiarity.Familiar(inhabitant, other.Id)
                || (aimed.Stages is { Count: > 0 } stages && (other.LifeStage is not { } stage || !stages.Contains(stage))))
            {
                continue;
            }

            // A3220: whoever shows signs is judged by them, as the decider sees it - never by the true need.
            var score = c.Weight * curve.At(seen?.Invoke(other, need) ?? other.Needs.GetValueOrDefault(need, 1.0)) * TraitFactor(inhabitant, c) * DistanceFactor(inhabitant.Position, other.Position) * calm;
            if (score > 0)
            {
                options.Add(new Candidate(c.Action, other.Id, score, Partner: partner));
            }
        }
    }

    // A3219 (D4885): the action on every familiar small one in sight with nobody else beside it, as far as the inhabitant sees -
    // itself and whoever is not of the data's minded_by_stages do not count as company for it. One in somebody's arms is not alone.
    private void LyingAlone(Inhabitant inhabitant, Consideration c, InhabitantTarget aimed, double withinM, double urgency, IReadOnlyList<Inhabitant> inSight, Scratch scratch, List<Candidate> options)
    {
        if (_familiarity is not { } familiarity || urgency <= 0)
        {
            return;
        }

        foreach (var other in inSight)
        {
            if (ReferenceEquals(other, inhabitant) || !OfStages(aimed, other) || scratch.IsCarried?.Invoke(other.Id) == true
                || (familiarity.Asleep(other) && scratch.HandsOn?.Contains(c.Action) != true) || !familiarity.Familiar(inhabitant, other.Id)
                || inSight.Any(o => !ReferenceEquals(o, inhabitant) && Minds(aimed, o) && Distance(o.Position, other.Position) <= withinM))
            {
                continue;
            }

            options.Add(new Candidate(c.Action, other.Id, urgency * DistanceFactor(inhabitant.Position, other.Position)));
        }
    }

    // A3219 (D4885): the action on the child in the own arms - by the time it has been carried, or while it is settled: no sign of a
    // need on it, and somebody familiar the inhabitant sees is near with free arms, or the place is sheltered. No sign alone is not
    // enough: it would lay the child back where it lay alone.
    private void InArms(Inhabitant inhabitant, Consideration c, InhabitantTarget aimed, Curve curve, double urgency, IReadOnlyList<Inhabitant> inSight, Scratch scratch, List<Candidate> options)
    {
        if (scratch.InArmsOf?.Invoke(inhabitant.Id) is not { } held || scratch.InhabitantById?.Invoke(held.Child) is not { } child || !OfStages(aimed, child))
        {
            return;
        }

        double score;
        if (aimed.CarriedFullHours is { } full)
        {
            var hours = scratch.Clock.PerHour > 0 ? Math.Max(0, scratch.Clock.Tick - held.Since) / (double)scratch.Clock.PerHour : 0;
            score = c.Weight * curve.At(Math.Min(1.0, hours / full)) * TraitFactor(inhabitant, c) * (c.YieldsToNeeds ?? false ? Calm(inhabitant) : 1.0);
        }
        else
        {
            var settled = scratch.ShowsSign?.Invoke(child) != true
                && (scratch.ShelteredAt?.Invoke(inhabitant.Position) == true
                    || (_familiarity is { } familiarity && inSight.Any(o => !ReferenceEquals(o, inhabitant) && Minds(aimed, o) && familiarity.Familiar(inhabitant, o.Id)
                        && scratch.InArmsOf.Invoke(o.Id) is null && Distance(o.Position, inhabitant.Position) <= aimed.SettledWithinM!.Value)));
            score = settled ? urgency : 0;
        }

        if (score > 0)
        {
            options.Add(new Candidate(c.Action, child.Id, score));
        }
    }

    private static bool OfStages(InhabitantTarget aimed, Inhabitant other) => other.LifeStage is { } stage && aimed.Stages?.Contains(stage) == true;

    // Whether somebody counts as company for a small child (the data's minded_by_stages): one lying beside a sibling that is a child
    // itself lies alone, and is not laid down with it (GWTL #57679).
    private static bool Minds(InhabitantTarget aimed, Inhabitant other) => other.LifeStage is { } stage && aimed.MindedByStages?.Contains(stage) == true;

    // A3218 (GWTL #54360/#54382): the action on every child the inhabitant looks after (scratch.KinToLookAfter) in the stages that
    // it does not see now - scored by the hours since it last saw it (its own memory, LastSeen) over missed_full_hours, aimed at
    // where it saw it (Candidate.Destination), never at where it is or what it needs. A place that cannot be walked to is no
    // option. Arrived there (arrived_m) without seeing it - or still looking round - it searches (search_action) instead.
    // With missed_since near (GWTL #54626) the hours count from the last time it was near the child (Inhabitant.LastNear), also
    // while the child is in sight - then aimed at the child itself (its index listed in nearInSight), not within arrived_m of it, and a
    // sleeping one only as the action lets (asleep_below).
    private void Missed(Inhabitant inhabitant, Consideration c, InhabitantTarget aimed, Curve curve, IReadOnlyList<Inhabitant> inSight, IReadOnlySet<string> givenUp, ISet<string>? searching, Scratch scratch, List<Candidate> options, List<int>? nearInSight = null)
    {
        if (scratch.KinToLookAfter is not { } kinOf || scratch.InhabitantById is not { } byId || scratch.Clock.PerHour <= 0)
        {
            return;
        }

        foreach (var (id, own) in kinOf(inhabitant))
        {
            if ((!own && (aimed.KinStages is not { Count: > 0 } kin || inhabitant.LifeStage is not { } mine || !kin.Contains(mine)))
                || byId(id) is not { } child
                || (aimed.Stages is { Count: > 0 } stages && (child.LifeStage is not { } stage || !stages.Contains(stage))))
            {
                continue;
            }

            var near = aimed.MissedSince == InhabitantTargetMissedSince.Near;
            if (inSight.Any(o => ReferenceEquals(o, child)))
            {
                if (near && inhabitant.LastNear.TryGetValue(id, out var wasNear) && Distance(inhabitant.Position, child.Position) > aimed.ArrivedM!.Value
                    && (_familiarity is not { } familiar || !familiar.Asleep(child) || _actions.ToSleeper(c.Action, child.Needs, n => scratch.NeedAsSeen?.Invoke(child, n))))
                {
                    var missing = c.Weight * curve.At(Math.Min(1.0, Math.Max(0, scratch.Clock.Tick - wasNear) / (double)scratch.Clock.PerHour / aimed.MissedFullHours!.Value)) * TraitFactor(inhabitant, c);
                    if (missing > 0)
                    {
                        nearInSight?.Add(options.Count);
                        options.Add(new Candidate(c.Action, id, missing * DistanceFactor(inhabitant.Position, child.Position)));
                    }
                }

                continue;
            }

            if (!inhabitant.LastSeen.TryGetValue(id, out var seen)
                || (scratch.Walkable is { } walkable && !walkable(inhabitant.Position, seen.Position)))
            {
                continue;
            }

            var since = near && inhabitant.LastNear.TryGetValue(id, out var lastNear) ? lastNear : seen.Tick;
            var hours = Math.Max(0, scratch.Clock.Tick - since) / (double)scratch.Clock.PerHour;
            var score = c.Weight * curve.At(Math.Min(1.0, hours / aimed.MissedFullHours!.Value)) * TraitFactor(inhabitant, c);
            if (score <= 0)
            {
                continue;
            }

            var key = SearchKey(c) + ":" + id;
            if (inhabitant.SearchSince.ContainsKey(key) || Distance(inhabitant.Position, seen.Position) <= aimed.ArrivedM!.Value)
            {
                // Looked where it was and did not see it: look round (as company does), not back to the same spot again.
                if (c.SearchAction is { } search)
                {
                    searching?.Add(key);
                    if (!givenUp.Contains(key))
                    {
                        options.Add(new Candidate(search, null, score * Weights.SearchWeight, key));
                    }
                }

                continue;
            }

            options.Add(new Candidate(c.Action, id, score * DistanceFactor(inhabitant.Position, seen.Position), Destination: seen.Position));
        }
    }

    /// <summary>
    /// Whether a line counts now by its conditions. K4 (review GW1 #436): only while the inhabitant feels the data's sensation (put on only
    /// when too cold). A3158 (B9 R28): only while it expects a child soon itself (it was told so) - a possibility, never a script.
    /// A3231 (GWTL #55389): only between nightfall and bedtime.
    /// </summary>
    private static bool Applies(Inhabitant inhabitant, Consideration c, Scratch scratch) =>
        (c.WhenFelt is not { } felt || scratch.Feels?.Invoke(inhabitant, felt) == true)
        && (c.WhenExpecting != true || scratch.ExpectsSoon?.Invoke(inhabitant) == true)
        && (c.WhenBeforeBedtime != true || scratch.BeforeBedtime?.Invoke() == true);

    /// <summary>
    /// A3231 (GWTL #55389): the sleep places the routine would offer now that have a target (an own child, a familiar one, a thing) -
    /// the action, the target and the spot it would lie down at; for the decider's options and its answer (felt places have no target).
    /// GWTL #55717: at most <paramref name="wanted"/>, the best by the air line whose way fits.
    /// </summary>
    public List<(string Action, string TargetId, Position Spot)> SleepPlaceTargets(Inhabitant inhabitant, IReadOnlyList<WorldObject> perceived, IReadOnlyList<Inhabitant> inSight, Scratch scratch, int wanted)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        ArgumentNullException.ThrowIfNull(scratch);
        var found = new List<(string Action, string TargetId, Position Spot)>();
        if (_sleepPlaces.Length > 0)
        {
            // GWTL #56021 point 3, #56023: wherever sleep is offered, its places are too - at any hour, not only at its time to set off.
            scratch.SleepingAnyway = true;
            try
            {
                SleepPlaces(inhabitant, perceived, inSight, scratch, wanted, true, false, (c, id, spot, _) => found.Add((c.Action, id!, spot)));
            }
            finally
            {
                scratch.SleepingAnyway = false;
            }
        }

        return found;
    }

    /// <summary>
    /// GWTL #56021/#56023: the second step of one who goes to sleep anyway, at any hour (the plain sleep won) - WHERE: the best of
    /// the places it knows and reaches on foot (score urgency x factor x distance factor, as the routine's; in the evening also
    /// before bedtime) and of the data's here lines (sleep_place.here: where it stands, distance 0). The spot to walk to, or null to
    /// lie down where it stands (here wins, or no place). Not held back until it is time to set off; the way is looked for only
    /// here, after sleep won.
    /// </summary>
    public Position? SleepWhere(Inhabitant inhabitant, IReadOnlyList<WorldObject> perceived, IReadOnlyList<Inhabitant> inSight, Scratch scratch)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        ArgumentNullException.ThrowIfNull(scratch);
        if (_sleepPlaces.Length == 0)
        {
            return null;
        }

        Position? where = null;
        scratch.SleepingAnyway = true;
        try
        {
            SleepPlaces(inhabitant, perceived, inSight, scratch, 1, false, true, (c, _, spot, _) => where = c.SleepPlace!.Here == true ? null : spot);
        }
        finally
        {
            scratch.SleepingAnyway = false;
        }

        return where;
    }

    // GWTL #55717: every sleep line's places, rated by the air line (no way looked for yet).
    private List<(Consideration Line, string? Id, Position At, double? Keep, double Urgency, double Factor, double Air)> SleepPlacesByAir(Inhabitant inhabitant, IReadOnlyList<WorldObject> perceived, IReadOnlyList<Inhabitant> inSight, Scratch scratch, bool withHere)
    {
        var all = new List<(Consideration Line, string? Id, Position At, double? Keep, double Urgency, double Factor, double Air)>();
        foreach (var (c, curve) in _sleepPlaces)
        {
            if (c.SleepPlace!.Here == true && !withHere)
            {
                continue;
            }

            var urgency = c.Weight * curve.At(c.Need is null ? 1.0 : inhabitant.Needs.GetValueOrDefault(c.Need, 1.0)) * TraitFactor(inhabitant, c);
            if (c.YieldsToNeeds ?? false)
            {
                urgency *= Calm(inhabitant);
            }

            SleepPlaces(inhabitant, c, c.SleepPlace!, urgency, perceived, inSight, scratch, (id, at, keep, factor) =>
                all.Add((c, id, at, keep, urgency, factor, urgency * factor * SleepDistanceFactor(inhabitant.Position, at))));
        }

        return all;
    }

    // GWTL #55717: the places best by the air line first (in the data's order on a tie), the way looked for one after the other until
    // wanted fit; with targets only, one per target.
    private void SleepPlaces(Inhabitant inhabitant, IReadOnlyList<WorldObject> perceived, IReadOnlyList<Inhabitant> inSight, Scratch scratch, int wanted, bool targetsOnly, bool withHere, Action<Consideration, string?, Position, double> add)
    {
        if (scratch.SleepSpot is not { } spotOf || wanted <= 0)
        {
            return;
        }

        var taken = new HashSet<string>(StringComparer.Ordinal);
        var fit = 0;
        foreach (var place in SleepPlacesByAir(inhabitant, perceived, inSight, scratch, withHere).OrderByDescending(p => p.Air))
        {
            if (place.Air <= 0 || (targetsOnly && (place.Id is null || taken.Contains(place.Id))))
            {
                continue;
            }

            Position spot;
            if (place.Line.SleepPlace!.Here == true)
            {
                spot = inhabitant.Position; // GWTL #56021: lying down here, no way
            }
            else if (spotOf(inhabitant, place.At, place.Line.SleepPlace!.ArriveM, place.Keep) is { } reached)
            {
                spot = reached;
            }
            else
            {
                continue;
            }

            var score = place.Urgency * place.Factor * SleepDistanceFactor(inhabitant.Position, spot);
            if (score <= 0)
            {
                continue;
            }

            if (place.Id is not null)
            {
                taken.Add(place.Id);
            }

            add(place.Line, place.Id, spot, score);
            if (++fit >= wanted)
            {
                return;
            }
        }
    }

    /// <summary>
    /// A3231 (GWTL #55389): going to sleep at a place (Candidate.Destination, no target - a moving one is not followed):
    /// beside an own child (where it sees it, else where it saw it last, as A3218), beside a familiar one in sight who is not on
    /// its own way to sleep (two who choose each other do not swap places), at a thing it believes has the target property -
    /// with keep_from_heat_m only one that warms now, and never nearer than that - or at a place it remembers having felt one of
    /// the data's feelings at. Nothing it does not know counts; the spot must be reached before bedtime (Scratch.SleepSpot, looked for
    /// by the caller for the best places only). Gives each place with where it is, the heat distance and its factor.
    /// </summary>
    private void SleepPlaces(Inhabitant inhabitant, Consideration c, SleepPlace place, double urgency, IReadOnlyList<WorldObject> perceived, IReadOnlyList<Inhabitant> inSight, Scratch scratch, Action<string?, Position, double?, double> add)
    {
        if (urgency <= 0)
        {
            return;
        }

        void Offer(string? id, Position at, double factor, double? keep)
        {
            if (factor > 0)
            {
                add(id, at, keep, factor);
            }
        }

        if (place.Here == true)
        {
            Offer(null, inhabitant.Position, 1.0, null); // GWTL #56021: where it stands
            return;
        }

        if (c.TargetInhabitant is { Relation: InhabitantTargetRelation.Own_child } own)
        {
            foreach (var (id, mine) in scratch.KinToLookAfter?.Invoke(inhabitant) ?? [])
            {
                if ((!mine && (own.KinStages is not { Count: > 0 } kin || inhabitant.LifeStage is not { } stage || !kin.Contains(stage)))
                    || scratch.InhabitantById?.Invoke(id) is not { } child
                    || (own.Stages is { Count: > 0 } stages && (child.LifeStage is not { } its || !stages.Contains(its))))
                {
                    continue;
                }

                if (inSight.Any(o => ReferenceEquals(o, child)))
                {
                    Offer(id, child.Position, 1.0, null);
                }
                else if (inhabitant.LastSeen.TryGetValue(id, out var seen) && (scratch.Walkable is not { } walkable || walkable(inhabitant.Position, seen.Position)))
                {
                    Offer(id, seen.Position, 1.0, null);
                }
            }
        }
        else if (c.TargetInhabitant is not null && _familiarity is { } familiarity)
        {
            foreach (var other in inSight)
            {
                if (ReferenceEquals(other, inhabitant) || !familiarity.Familiar(inhabitant, other.Id)
                    || (other.Activity is { RemainingTicks: null } going && string.Equals(going.Action, familiarity.SleepAction, StringComparison.Ordinal)))
                {
                    continue;
                }

                Offer(other.Id, other.Position, RelationFactor(inhabitant.Relationships.Get(other.Id, familiarity.Start), c), null);
            }
        }
        else if (c.TargetProperty is { } property)
        {
            foreach (var thing in perceived)
            {
                if (place.KeepFromHeatM is { } keep && scratch.WarmsNow?.Invoke(thing) != true)
                {
                    continue;
                }

                Offer(thing.Id, thing.Position, BelievedFactor(inhabitant, thing.TypeId, property) * AvoidFactor(inhabitant, thing.TypeId, c.AvoidProperties), place.KeepFromHeatM);
            }
        }

        if (place.Felt is { Count: > 0 } felt && scratch.FeltPlaces?.Invoke(inhabitant) is { Count: > 0 } remembered)
        {
            foreach (var (how, at, _) in remembered)
            {
                if (felt.Contains(how))
                {
                    Offer(null, at, 1.0, null);
                }
            }
        }
    }

    /// <summary>
    /// A3218: the children the inhabitant would go back to now by this action, out of sight (relation own_child, out_of_sight) -
    /// the same options as the routine's (Candidate.Destination = where it saw them last), never a search; for the decider's options.
    /// </summary>
    public List<Candidate> MissedOptions(Inhabitant inhabitant, string action, IReadOnlyList<Inhabitant> inSight, Scratch scratch)
    {
        ArgumentNullException.ThrowIfNull(scratch);
        var found = new List<Candidate>();
        foreach (var (c, curve, _) in _considerations)
        {
            if (string.Equals(c.Action, action, StringComparison.Ordinal) && c.TargetInhabitant is { OutOfSight: true } missed)
            {
                Missed(inhabitant, c, missed, curve, inSight, FrozenSet<string>.Empty, null, scratch, found);
            }
        }

        found.RemoveAll(o => o.Destination is null);
        return found;
    }

    // A1391 PR5: the action on every familiar, waking other in the stages it has something to pass on to - nearer and dearer
    // (the data's relation curves) scores higher.
    private void Taught(Inhabitant inhabitant, Consideration c, InhabitantTarget aimed, double urgency, IReadOnlyList<Inhabitant> inSight, Func<Inhabitant, Inhabitant, string, bool>? hasToPass, List<Candidate> options)
    {
        if (urgency <= 0 || _familiarity is not { } familiarity || hasToPass is null)
        {
            return;
        }

        foreach (var other in inSight)
        {
            if (ReferenceEquals(other, inhabitant) || familiarity.Asleep(other) || !familiarity.Familiar(inhabitant, other.Id)
                || (aimed.Stages is { Count: > 0 } stages && (other.LifeStage is not { } stage || !stages.Contains(stage)))
                || !hasToPass(inhabitant, other, c.Action))
            {
                continue;
            }

            var score = urgency * RelationFactor(inhabitant.Relationships.Get(other.Id, familiarity.Start), c) * DistanceFactor(inhabitant.Position, other.Position);
            if (score > 0)
            {
                options.Add(new Candidate(c.Action, other.Id, score));
            }
        }
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<By_relation, Curve> RelationCurves = new();

    /// <summary>A1391 PR5: the product of the data's curves over the inhabitant's relation to the other (absent = 1).</summary>
    private static double RelationFactor(Relation relation, Consideration c)
    {
        if (c.ByRelation is not { Count: > 0 } curves)
        {
            return 1.0;
        }

        var factor = 1.0;
        foreach (var entry in curves)
        {
            var value = entry.Value switch
            {
                By_relationValue.Trust => relation.Trust,
                By_relationValue.Respect => relation.Respect,
                _ => relation.Affection,
            };
            factor *= RelationCurves.GetValue(entry, e => new Curve(e.Curve)).At(Math.Clamp(value, 0, 1));
        }

        return factor;
    }

    /// <summary>
    /// Options of a consideration with an inhabitant target (W1744): the action on every familiar, waking
    /// inhabitant in sight (nearer scores higher, ties by id), else the search action while the inhabitant
    /// knows someone familiar and sees none of them. Only its own relationships decide who is familiar.
    /// </summary>
    private void Company(Inhabitant inhabitant, Consideration c, double urgency, IReadOnlyList<Inhabitant> inSight, IReadOnlySet<string> givenUp, ISet<string>? searching, Scratch scratch, List<Candidate> options)
    {
        if (urgency <= 0 || _familiarity is not { } familiarity)
        {
            return;
        }

        var there = false;
        foreach (var other in inSight)
        {
            if (ReferenceEquals(other, inhabitant) || !familiarity.Familiar(inhabitant, other.Id))
            {
                continue;
            }

            // There = a sleeper (nobody walks off from a sleeping partner) or somebody the action is offered
            // on. Somebody at the edge of sight whose option scores 0 (distance_falloff 1) is neither: the
            // need must not wait without an option and without a search.
            var score = urgency * DistanceFactor(inhabitant.Position, other.Position);
            if (familiarity.Asleep(other))
            {
                there = true;
            }
            else if (score > 0)
            {
                there = true;
                options.Add(new Candidate(c.Action, other.Id, score));
            }
        }

        if (c.SearchAction is { } search && !there && familiarity.KnowsSomeone(inhabitant))
        {
            var key = SearchKey(c);
            searching?.Add(key);
            if (!givenUp.Contains(key))
            {
                // A3261 (GWTL #56505): first where it last saw one of them (its own memory, LastSeen), only then at random nearby.
                options.Add(new Candidate(search, null, urgency * Weights.SearchWeight, key, Destination: c.SearchRemembered == true ? LastSeenPlace(inhabitant, c, scratch) : null));
            }
        }
    }

    /// <summary>
    /// A3261: the search actions that look where another was last seen (search_remembered with a target_inhabitant); a spot looked at
    /// without seeing the other is marked fruitless for them (InhabitantsSystem), so the search does not go back there at once.
    /// </summary>
    public IReadOnlyList<string> LastSeenSearches => _lastSeenSearches ??= [.. Weights.Considerations.Where(c => c.SearchRemembered == true && c.TargetInhabitant is not null && c.SearchAction is not null).Select(c => c.SearchAction!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    private string[]? _lastSeenSearches;

    /// <summary>A3261: whether this inhabitant's life stage looks at remembered places first (search_remembered_stages; omitted = every stage).</summary>
    private bool SearchesRemembered(Inhabitant inhabitant) =>
        Weights.SearchRememberedStages is not { Count: > 0 } stages || (inhabitant.LifeStage is { } stage && stages.Contains(stage));

    /// <summary>A3261: how much a remembered place leads the search - near before far, fresh before old (both halves from the data).</summary>
    private double RememberedWeight(Inhabitant inhabitant, Position place, long seenTick, Scratch scratch)
    {
        var hours = scratch.Clock.PerHour > 0 ? Math.Max(0, scratch.Clock.Tick - seenTick) / (double)scratch.Clock.PerHour : 0.0;
        return 1.0 / (1.0 + (Distance(inhabitant.Position, place) / Weights.SearchRememberedHalfM!.Value)) / (1.0 + (hours / Weights.SearchRememberedHalfHours!.Value));
    }

    /// <summary>
    /// A3261 (GWTL #55621 points 3-5): the place of a thing the inhabitant remembers (Inhabitant.Places) and believes has the target property
    /// and nothing it avoids - its own memory, never a look at the world: if the thing is gone it walks there anyway and finds out (the system
    /// forgets the place once it stands there, search_arrived_m). The best by belief x nearness x freshness; places it stands at do not lead
    /// (looked there), nor ones it cannot walk to. Null = no such place: the search goes at random nearby.
    /// </summary>
    private Position? RememberedPlace(Inhabitant inhabitant, Consideration c, Scratch scratch) => RememberedThing(inhabitant, c, scratch)?.Place.Position;

    /// <summary>
    /// A3266 (GWTL #57277): the remembered places the decider may choose to go to - for each need below <paramref name="needBelow"/> the
    /// one place the routine would look at (<see cref="RememberedThing"/>), while nothing in sight is believed to help and the routine has not given the
    /// search up. The most pressing need first, each thing once, at most <paramref name="most"/>. Only memory and belief, never the world's truth.
    /// </summary>
    public List<(string Action, string ThingId, PlaceMemory Place)> RememberedTargets(Inhabitant inhabitant, IReadOnlyList<WorldObject> perceived, IReadOnlySet<string> givenUp, Scratch scratch, double needBelow, int most)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        ArgumentNullException.ThrowIfNull(perceived);
        ArgumentNullException.ThrowIfNull(givenUp);
        ArgumentNullException.ThrowIfNull(scratch);
        var found = new List<(string Action, string ThingId, PlaceMemory Place)>();
        foreach (var (c, _, _) in _considerations
            .Where(line => line.Data is { SearchRemembered: true, SearchAction: not null, TargetProperty: not null, Need: not null } && inhabitant.Needs.GetValueOrDefault(line.Data.Need, 1.0) < needBelow)
            .OrderBy(line => inhabitant.Needs.GetValueOrDefault(line.Data.Need!, 1.0)))
        {
            if (found.Count >= most)
            {
                break;
            }

            if (Applies(inhabitant, c, scratch) && !givenUp.Contains(SearchKey(c))
                && !perceived.Any(o => BelievedFactor(inhabitant, o.TypeId, c.TargetProperty!) * AvoidFactor(inhabitant, o.TypeId, c.AvoidProperties) > 0)
                && RememberedThing(inhabitant, c, scratch) is { } thing && !found.Exists(f => f.ThingId == thing.Id))
            {
                found.Add((c.SearchAction!, thing.Id, thing.Place));
            }
        }

        return found;
    }

    /// <summary>
    /// A3266: where the inhabitant remembers a thing, if going there still leads anywhere (it remembers it, does not stand there, can walk
    /// there); else null. The same tests as <see cref="RememberedThing"/>.
    /// </summary>
    public Position? StillRemembered(Inhabitant inhabitant, string thingId, Scratch scratch)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        ArgumentNullException.ThrowIfNull(scratch);
        return inhabitant.Places.TryGetValue(thingId, out var place) && LeadsAnywhere(inhabitant, place, scratch) ? place.Position : null;
    }

    /// <summary>Whether a remembered place is one to go to: not where it stands (looked there), and it can walk there.</summary>
    private bool LeadsAnywhere(Inhabitant inhabitant, PlaceMemory place, Scratch scratch) =>
        Weights.SearchArrivedM is { } arrived && Distance(inhabitant.Position, place.Position) > arrived
        && (scratch.Walkable is not { } walkable || walkable(inhabitant.Position, place.Position));

    /// <summary>A3261/A3266: the remembered thing behind <see cref="RememberedPlace"/>, with its id.</summary>
    private (string Id, PlaceMemory Place)? RememberedThing(Inhabitant inhabitant, Consideration c, Scratch scratch)
    {
        if (c.TargetProperty is not { } property || inhabitant.Places.Count == 0 || !SearchesRemembered(inhabitant))
        {
            return null;
        }

        (string Id, PlaceMemory Place)? best = null;
        var bestScore = 0.0;
        foreach (var (id, place) in inhabitant.Places)
        {
            if (!LeadsAnywhere(inhabitant, place, scratch))
            {
                continue;
            }

            var score = BelievedFactor(inhabitant, place.TypeId, property) * AvoidFactor(inhabitant, place.TypeId, c.AvoidProperties) * RememberedWeight(inhabitant, place.Position, place.Tick, scratch);
            if (score > bestScore)
            {
                best = (id, place);
                bestScore = score;
            }
        }

        return best;
    }

    /// <summary>
    /// A3261 (GWTL #56505): where the inhabitant last saw one of the others the consideration aims at (its own memory, LastSeen) - near before far,
    /// fresh before old; not a spot it stands at, one marked fruitless for that other (looked there, not seen), one it cannot walk to,
    /// nor one whose death it knows of (a death it does not know of it finds out there).
    /// Null = none: the search goes at random nearby.
    /// </summary>
    private Position? LastSeenPlace(Inhabitant inhabitant, Consideration c, Scratch scratch)
    {
        if (inhabitant.LastSeen.Count == 0 || _familiarity is not { } familiarity || !SearchesRemembered(inhabitant))
        {
            return null;
        }

        var arrived = Weights.SearchArrivedM!.Value;
        Position? best = null;
        var bestScore = 0.0;
        foreach (var (id, seen) in inhabitant.LastSeen)
        {
            if (!familiarity.Familiar(inhabitant, id)
                || scratch.KnowsDeath?.Invoke(inhabitant.Id, id) == true // only a death it knows of, never the world's truth (GWTL #56512)
                || Distance(inhabitant.Position, seen.Position) <= arrived
                || inhabitant.Fruitless.Exists(f => f.TargetId == id && f.Until > scratch.Clock.Tick && string.Equals(f.Action, c.SearchAction, StringComparison.Ordinal))
                || (scratch.Walkable is { } walkable && !walkable(inhabitant.Position, seen.Position)))
            {
                continue;
            }

            var score = RememberedWeight(inhabitant, seen.Position, seen.Tick, scratch);
            if (score > bestScore)
            {
                best = seen.Position;
                bestScore = score;
            }
        }

        return best;
    }

    /// <summary>A1726 (known_only): the confidence that a type has a property, 0 when the inhabitant believes nothing about it.</summary>
    public static double BelievedFactor(Inhabitant inhabitant, string typeId, string property)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        return inhabitant.Beliefs.TryGet(typeId, property, out var belief) && belief.Value ? belief.Confidence : 0.0;
    }

    /// <summary>
    /// Belief that an object of <paramref name="typeId"/> has <paramref name="property"/>: the confidence
    /// of a positive belief, 0 for a negative belief, and the data value for "not known yet" (trying
    /// unknown things is how inhabitants learn without prior knowledge); a made property not known yet is 0.
    /// </summary>
    public double BeliefFactor(Inhabitant inhabitant, string typeId, string property)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        return inhabitant.Beliefs.TryGet(typeId, property, out var belief)
            ? (belief.Value ? belief.Confidence : 0.0)
            : MadeProperties.Contains(property) ? 0.0 : Weights.UnknownTargetBelief;
    }

    /// <summary>
    /// A1713 (D1112 #11): 1 unless the consideration names unknown_seen_any and the inhabitant neither knows the target
    /// property of the type nor perceives one of those properties - believed, or visible at a glance (the looking data's
    /// visible properties: water looks like water; never what it is good for); then 0.
    /// </summary>
    private double SeenFactor(Inhabitant inhabitant, string typeId, Consideration c)
    {
        if (c.UnknownSeenAny is not { Count: > 0 } seen || c.TargetProperty is not { } property || inhabitant.Beliefs.TryGet(typeId, property, out _))
        {
            return 1.0;
        }

        foreach (var any in seen)
        {
            if ((inhabitant.Beliefs.TryGet(typeId, any, out var belief) && belief.Value) || Visible?.Invoke(typeId, any) == true)
            {
                return 1.0;
            }
        }

        return 0.0;
    }

    /// <summary>
    /// How new a type is to the inhabitant: 1 - its surest belief about the type (any property, any
    /// source); 1 = it knows nothing about it, 0 = it is sure of something.
    /// </summary>
    public static double Novelty(Inhabitant inhabitant, string typeId)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        return 1.0 - inhabitant.Beliefs.Surest(typeId);
    }

    /// <summary>
    /// A1506: how new <paramref name="property"/> of things of <paramref name="typeId"/> is to the inhabitant - 1 - its own confidence
    /// in that belief (1 = it has none). Looking teaches what can be seen (kind, look), never whether a thing is edible, so a looked-at
    /// berry stays new to eat; once tried (experienced), it is no longer new.
    /// </summary>
    public static double Novelty(Inhabitant inhabitant, string typeId, string property)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        return inhabitant.Beliefs.TryGet(typeId, property, out var belief) ? 1.0 - belief.Confidence : 1.0;
    }

    /// <summary>
    /// How calm the inhabitant's needs are for exploring: 0 while a need is below its neglect threshold,
    /// else 1 - the highest urgency (weight x curve) of a consideration for a need that can be neglected.
    /// </summary>
    public double Calm(Inhabitant inhabitant)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        var pressing = 0.0;
        foreach (var (c, curve, novelty) in _considerations)
        {
            if (c.Need is not { } need || !_neglectBelow.TryGetValue(need, out var below))
            {
                continue;
            }

            var value = inhabitant.Needs.GetValueOrDefault(need, 1.0);
            if (value < below)
            {
                return 0.0;
            }

            if (novelty is not null)
            {
                // A1506: trying the unknown is no pressing need - only its threshold counts, not its curve.
                continue;
            }

            pressing = Math.Max(pressing, c.Weight * curve.At(value));
        }

        return Math.Clamp(1.0 - pressing, 0.0, 1.0);
    }

    /// <summary>
    /// The score of an exploring consideration on things of <paramref name="typeId"/>: weight x need curve x trait x the novelty
    /// curve x how calm the needs are. With a target property (A1506, trying the unknown: eat by curiosity) also the inhabitant's
    /// own belief in the property and its avoided properties (as any consideration with a target), and the novelty is that of the
    /// property (<see cref="Novelty(Inhabitant, string, string)"/>) - all from what the inhabitant itself believes, never the truth.
    /// </summary>
    private double Exploring(Inhabitant inhabitant, Consideration c, Curve curve, Curve novelty, string typeId)
    {
        var score = c.Weight * curve.At(c.Need is null ? 1.0 : inhabitant.Needs.GetValueOrDefault(c.Need, 1.0)) * TraitFactor(inhabitant, c) * Calm(inhabitant);
        if (c.TargetProperty is not { } property)
        {
            return score * novelty.At(Novelty(inhabitant, typeId));
        }

        if (score <= 0 || !MadeAsBelieved(inhabitant, c, typeId))
        {
            return 0.0;
        }

        return score * novelty.At(Novelty(inhabitant, typeId, property))
            * (c.KnownOnly == true ? BelievedFactor(inhabitant, typeId, property) : BeliefFactor(inhabitant, typeId, property))
            * AvoidFactor(inhabitant, typeId, c.AvoidProperties) * AlsoFactor(inhabitant, typeId, c.RequiresAlso) * SeenFactor(inhabitant, typeId, c);
    }

    /// <summary>A2396: the straight distance between two places in metres.</summary>
    private static double Distance(Position a, Position b)
    {
        var dx = a.X - b.X;
        var dz = a.Z - b.Z;
        return Math.Sqrt((dx * dx) + (dz * dz));
    }

    /// <summary>The trait's value (0 if the inhabitant lacks it), or 1 without a trait; times the data's trait curves (A2049).</summary>
    private static double TraitFactor(Inhabitant inhabitant, Consideration c) =>
        (c.Trait is { } trait ? inhabitant.Traits.GetValueOrDefault(trait, 0.0) : 1.0)
        * Behaviour.TraitFactor.Product(c.ByTrait, inhabitant.Traits) // A2049: how readily, by the data's curves
        * StageFactor(inhabitant, c) * MoodFactor(inhabitant, c); // A1391 PR1 (B9 R13): and by life phase and state of mind

    /// <summary>A1391 PR1 (B9 R13): the data's factor for the inhabitant's life phase (a phase not listed = 1).</summary>
    private static double StageFactor(Inhabitant inhabitant, Consideration c)
    {
        if (c.ByStage is not { Count: > 0 } stages || inhabitant.LifeStage is not { } stage)
        {
            return 1.0;
        }

        foreach (var entry in stages)
        {
            if (string.Equals(entry.Stage, stage, StringComparison.Ordinal))
            {
                return entry.Factor;
            }
        }

        return 1.0;
    }

    // Review GWTL #51398: one curve per data entry, built at its first use (not per candidate and tick).
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<By_mood, Curve> MoodCurves = new();

    /// <summary>A1391 PR1 (B9 R13): the product of the data's curves over the inhabitant's moods (absent = 1).</summary>
    private static double MoodFactor(Inhabitant inhabitant, Consideration c)
    {
        if (c.ByMood is not { Count: > 0 } moods)
        {
            return 1.0;
        }

        var factor = 1.0;
        foreach (var entry in moods)
        {
            factor *= MoodCurves.GetValue(entry, e => new Curve(e.Curve)).At(inhabitant.Moods.GetValueOrDefault(entry.Mood, 0.0));
        }

        return factor;
    }

    /// <summary>
    /// The surest belief that some type has the property, times what the inhabitant would avoid in it
    /// (its own beliefs only; 0 = it knows of nothing that helps).
    /// </summary>
    private static double SurestHelpfulBelief(Inhabitant inhabitant, string property, IEnumerable<string> avoid) =>
        inhabitant.Beliefs.All
            .Where(b => b.PropertyId == property && b.Belief.Value)
            .Select(b => b.Belief.Confidence * AvoidFactor(inhabitant, b.TypeId, avoid))
            .DefaultIfEmpty(0.0)
            .Max();

    /// <summary>
    /// B2668: the second property a consideration needs (requires_also) counts only when the inhabitant believes the
    /// type has it (its confidence); unknown or believed absent = 0, so a natural thing is never taken for a made one.
    /// </summary>
    private static double AlsoFactor(Inhabitant inhabitant, string typeId, string? also) =>
        also is null ? 1.0 : inhabitant.Beliefs.TryGet(typeId, also, out var belief) && belief.Value ? belief.Confidence : 0.0;

    /// <summary>For each avoided property the inhabitant believes the type has: factor 1 - confidence.</summary>
    private static double AvoidFactor(Inhabitant inhabitant, string typeId, IEnumerable<string> avoid)
    {
        var factor = 1.0;
        foreach (var property in avoid)
        {
            if (inhabitant.Beliefs.TryGet(typeId, property, out var belief) && belief.Value)
            {
                factor *= 1.0 - belief.Confidence;
            }
        }

        return factor;
    }

    // A3231 (GWTL #56159): places to sleep - half at the data's sleep_place_half_m, never cut off; else the general factor.
    private double SleepDistanceFactor(Position from, Position to) =>
        Weights.SleepPlaceHalfM is { } half ? 1.0 / (1.0 + (Distance(from, to) / half)) : DistanceFactor(from, to);

    private double DistanceFactor(Position from, Position to)
    {
        var dx = to.X - from.X;
        var dz = to.Z - from.Z;
        var distance = Math.Sqrt((dx * dx) + (dz * dz));
        return 1.0 - (Weights.DistanceFalloff * Math.Min(1.0, distance / Weights.PerceptionRadiusM));
    }
}
