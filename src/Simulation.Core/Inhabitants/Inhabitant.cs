using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Inhabitants;

/// <summary>What an inhabitant is doing right now.</summary>
/// <param name="Action">Action id from the vocabulary.</param>
/// <param name="TargetId">Target object id, or null.</param>
/// <param name="Destination">Where the inhabitant walks before the action starts.</param>
/// <param name="RemainingTicks">Ticks left once the action has started; null while still walking.</param>
/// <param name="Route">Waypoints still to walk on a map (B2 R10), searched once when the walk starts; null without a map.</param>
/// <param name="DecidedTick">
/// The mark of a choice of the decider (A1487): the tick its answer was accepted or, for a choice that waited
/// behind another action, the tick its turn came (so its walk has the whole time limit of the decider data).
/// Null for everything the routine or another system chose. It stays with the activity while it waits, walks and runs.
/// </param>
/// <param name="Partners">The things used together with the target (combine, B2687), in the order of the option; null for all other actions.</param>
/// <param name="StallSinceTick">A1751: the tick since which the walk has come no closer to its destination; null while it gets on.</param>
/// <param name="StallFromM">A1751: the distance to the destination when it stopped getting on; null while it gets on.</param>
/// <param name="RequestId">A1390 PR5 (A2): the decider's request whose answer chose this activity; null for the routine's.</param>
/// <param name="Then">
/// A3273: what follows once this one has put its target into the hand - the try a partner was fetched for (its walk goes to
/// where the inhabitant knows the thing, <paramref name="Destination"/>). Dropped when the thing does not end up in the hand.
/// Null for everything else.
/// </param>
public sealed record Activity(string Action, string? TargetId, Position Destination, long? RemainingTicks, IReadOnlyList<Position>? Route = null, long? DecidedTick = null, IReadOnlyList<string>? Partners = null, long? StallSinceTick = null, double? StallFromM = null, string? RequestId = null, Activity? Then = null);

/// <summary>
/// The same action done again and again at one spot without any effect (W1696): which action on which
/// target, where the run began and how many times in a row it brought nothing.
/// </summary>
/// <param name="Action">Action id.</param>
/// <param name="TargetId">Target id, or null.</param>
/// <param name="Place">Where the run began.</param>
/// <param name="Count">Times in a row without effect.</param>
public sealed record RepeatRun(string Action, string? TargetId, Position Place, int Count);

/// <summary>
/// An action that rests after repeats without effect (W1696), for one target: the target id, or for an
/// action without a target the place where it rested (it counts within the data's same_place_m).
/// </summary>
/// <param name="Action">Action id.</param>
/// <param name="TargetId">Target id, or null for an action without a target.</param>
/// <param name="Place">Where the run without effect ended.</param>
/// <param name="Until">First tick at which it may be chosen again.</param>
public sealed record RestingAction(string Action, string? TargetId, Position Place, long Until)
{
    /// <summary>
    /// A3220: the signs its target (an inhabitant) showed when it began to rest and has shown ever since, as far as the one it rests
    /// for saw, joined by '+' (empty = none); null when not kept.
    /// </summary>
    public string? Signs { get; init; }
}

/// <summary>
/// A3121 (GWTL #52092): a target on which an action rested after repeats without effect - the inhabitant's own
/// experience that it brought nothing there, remembered until <paramref name="Until"/> (data: repetition.fruitless).
/// </summary>
/// <param name="Action">The action that brought nothing.</param>
/// <param name="TargetId">Its target.</param>
/// <param name="Until">Tick at which it is forgotten.</param>
public sealed record FruitlessTarget(string Action, string TargetId, long Until)
{
    /// <summary>A3220: as <see cref="RestingAction.Signs"/>; null when not kept.</summary>
    public string? Signs { get; init; }
}

/// <summary>
/// A3366 (GWTL #59046): something woke the inhabitant, and it weighs what to do now before an older answer of the decider runs.
/// </summary>
/// <param name="Tick">When it was woken; an answer asked for up to then is an older one.</param>
/// <param name="Weighed">It has weighed since; what it chose is still under way.</param>
public sealed record WokenUp(long Tick, bool Weighed);

/// <summary>
/// A3318 (GWTL #57772): a thing the inhabitant could not get at - its own experience, remembered until <paramref name="Until"/>
/// (data: repetition.out_of_reach) or until it sees that the thing hangs or lies otherwise.
/// </summary>
/// <param name="TargetId">The thing.</param>
/// <param name="Until">Tick at which it is forgotten.</param>
/// <param name="At">Where the thing was.</param>
/// <param name="AboveCm">How high it hung when that was too high; null: no way led there.</param>
/// <param name="From">Where the inhabitant stood when it found no way; null: it hung too high.</param>
public sealed record UnreachedThing(string TargetId, long Until, Position At, int? AboveCm, Position? From);

/// <summary>
/// A3272 (GWTL #56186, D4787): kinds of things the inhabitant itself put together and nothing came of it - its own
/// experience, kept until <paramref name="Until"/> (data: repetition.fruitless.forget_hours). Never what the world knows.
/// </summary>
/// <param name="Action">The action of the try (combine).</param>
/// <param name="Kinds">The kinds of the things, sorted and joined by '+' (a pair counts the same either way round).</param>
/// <param name="Until">Tick at which it is forgotten.</param>
public sealed record TriedInVain(string Action, string Kinds, long Until)
{
    /// <summary>The key of things of these kinds put together: the kinds sorted (ordinal) and joined by '+'.</summary>
    public static string KindsOf(IEnumerable<string> kinds) => string.Join('+', kinds.Order(StringComparer.Ordinal));

    /// <summary>Whether the inhabitant remembers at <paramref name="tick"/> that these kinds brought nothing with this action.</summary>
    public static bool Remembers(Inhabitant inhabitant, string action, string kinds, long tick)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        foreach (var t in inhabitant.TriedInVain)
        {
            if (t.Until > tick && t.Action == action && t.Kinds == kinds)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>A remembered place (TL #19921): a thing of a type stood here when the inhabitant looked at it.</summary>
/// <param name="TypeId">Object type.</param>
/// <param name="Position">Where it stood.</param>
/// <param name="Tick">When the inhabitant saw it there.</param>
public readonly record struct PlaceMemory(string TypeId, Position Position, long Tick);

/// <summary>How a place felt to an inhabitant the last time (B5 R32, D1099): a feeling of the vocabulary felt, when.</summary>
/// <param name="Felt">Feeling id (vocabulary felt).</param>
/// <param name="Tick">When it felt so.</param>
public readonly record struct FeltPlace(string Felt, long Tick);

/// <summary>A1691 (B5 R35): where another inhabitant was seen last, and at which tick.</summary>
public readonly record struct SeenAt(Position Position, long Tick);

/// <summary>
/// What an imprinting counter counts (B4a R6): an action, what it was about (kind <c>type</c> or
/// <c>inhabitant</c> and its id; both empty for an action without a target) and the time of day it began.
/// </summary>
/// <param name="Action">Action id.</param>
/// <param name="AboutKind">Subject kind (<c>type</c>, <c>inhabitant</c>) or empty.</param>
/// <param name="AboutId">Subject id or empty.</param>
/// <param name="TimeOfDay">Time of day id (vocabulary time_of_day).</param>
public readonly record struct ImprintKey(string Action, string AboutKind, string AboutId, string TimeOfDay)
{
    /// <summary>Ordinal order by action, kind, id and time of day (saving, hashing, ties).</summary>
    public static IComparer<ImprintKey> Order { get; } = Comparer<ImprintKey>.Create((x, y) =>
    {
        var c = string.CompareOrdinal(x.Action, y.Action);
        c = c != 0 ? c : string.CompareOrdinal(x.AboutKind, y.AboutKind);
        c = c != 0 ? c : string.CompareOrdinal(x.AboutId, y.AboutId);
        return c != 0 ? c : string.CompareOrdinal(x.TimeOfDay, y.TimeOfDay);
    });
}

/// <summary>
/// An inhabitant's state. Needs, moods and traits are registers keyed by vocabulary id (not enums), so
/// data and later inventions can add new ones without code changes (B4b R11).
/// </summary>
public sealed class Inhabitant
{
    /// <summary>Creates an inhabitant.</summary>
    public Inhabitant(string id, string sex, int group, Position position, IDictionary<string, double> needs, IDictionary<string, double> moods, IDictionary<string, double> traits, double willToLive)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentException.ThrowIfNullOrEmpty(sex);
        Id = id;
        Sex = sex;
        Group = group;
        Position = position;
        Needs = new SortedDictionary<string, double>(needs, StringComparer.Ordinal);
        Moods = new SortedDictionary<string, double>(moods, StringComparer.Ordinal);
        Traits = new SortedDictionary<string, double>(traits, StringComparer.Ordinal);
        WillToLive = willToLive;
    }

    /// <summary>Entity id, e.g. <c>inh-000001</c>.</summary>
    public string Id { get; }

    /// <summary>Sex (<c>female</c> or <c>male</c>, B2517); partnership rules in B9 (B2519).</summary>
    public string Sex { get; }

    /// <summary>Start group (members wake up near each other, F5249).</summary>
    public int Group { get; }

    /// <summary>Where the inhabitant is.</summary>
    public Position Position { get; internal set; }

    /// <summary>
    /// Where the inhabitant stood when the tick that is running began (set by the inhabitants system at the
    /// start of every tick, read within the tick by the rules of personal space). Not state: never saved or hashed.
    /// </summary>
    internal Position StartOfTick { get; set; }

    /// <summary>The inhabitant's place in the id order of its inhabitants system (kept by the system; not state).</summary>
    internal int Ordinal { get; set; }

    /// <summary>
    /// Whom of the others it has met, as a row over their places in the system's id order: worked out from
    /// <see cref="Met"/> by the system and valid for the versions in <see cref="MetRowFor"/> (not state).
    /// </summary>
    internal bool[] MetRow { get; set; } = [];

    /// <summary>The version of <see cref="Met"/> and of the system's population <see cref="MetRow"/> was worked out for.</summary>
    internal (int Met, int Population) MetRowFor { get; set; } = (-1, -1);

    /// <summary>Need levels 0 (urgent) … 1 (satisfied), by need id.</summary>
    public SortedDictionary<string, double> Needs { get; }

    /// <summary>Feelings 0 … 1, by mood id.</summary>
    public SortedDictionary<string, double> Moods { get; }

    /// <summary>Character traits 0 … 1, by trait id.</summary>
    public SortedDictionary<string, double> Traits { get; }

    /// <summary>Will to live 0 … 1.</summary>
    public double WillToLive { get; internal set; }

    /// <summary>Continuous ticks with at least one neglected need.</summary>
    public long NeglectTicks { get; internal set; }

    /// <summary>What the inhabitant believes about object types.</summary>
    public BeliefSet Beliefs { get; } = new();

    /// <summary>Affection, trust and respect towards others (B4a R7).</summary>
    public RelationshipSet Relationships { get; } = new();

    /// <summary>Current activity, or null when the routine has to choose.</summary>
    public Activity? Activity { get; internal set; }

    /// <summary>
    /// A decided activity that waits until the current one is finished (an answer of the decider never
    /// breaks off an action in progress, e.g. sleep).
    /// </summary>
    public Activity? Planned { get; internal set; }

    /// <summary>A3366: set while something has woken it and it weighs, or does, what it then chose; null otherwise and without the data's switch.</summary>
    public WokenUp? Woken { get; internal set; }

    /// <summary>
    /// Since which tick the inhabitant has been looking further away, per search key (need); removed once the
    /// need is met or something helpful is in sight again. Searches give up after search_give_up_hours.
    /// </summary>
    public SortedDictionary<string, long> SearchSince { get; } = new(StringComparer.Ordinal);

    /// <summary>The current run of one action without effect at one spot (W1696), or null.</summary>
    public RepeatRun? Repeat { get; internal set; }

    /// <summary>The thing it holds in its hand (AK1a, D1046 v2), or null. The thing stays in the world and follows it.</summary>
    public string? Held { get; internal set; }

    /// <summary>
    /// A3146: what lies in the container it holds, in the order it went in; empty without one. The things stay in the world, held
    /// by it like the container, and follow it; putting the container down puts them down.
    /// </summary>
    public List<string> Carried { get; } = [];

    /// <summary>A2396 (B2540): its own place - where it lays down what it holds when it puts things away; null until it first does.</summary>
    public Position? OwnPlace { get; internal set; }

    /// <summary>Tick of birth (B9 R1); null until the aging data gave it one. Start inhabitants were born before tick 0.</summary>
    public long? BornTick { get; internal set; }

    /// <summary>Its life phase now (vocabulary life_stage), from its tick of birth; null without aging. Not state: it follows.</summary>
    public string? LifeStage { get; internal set; }

    /// <summary>Its age in life years now; null without aging. Not state: it follows from the tick of birth.</summary>
    public int? AgeYears { get; internal set; }

    /// <summary>The thing it wears on its body (K4, B2752), or null. Like a held thing it stays in the world and follows it.</summary>
    public string? Worn { get; internal set; }

    /// <summary>
    /// Actions that rest after too many repeats without effect (W1696), each for its target or, without a
    /// target, for its place (content/behaviour/utility.json: repetition), in the order they began to rest.
    /// </summary>
    public List<RestingAction> Resting { get; } = [];

    /// <summary>Targets on which an action brought nothing (A3121, data: repetition.fruitless), in the order they were found.</summary>
    public List<FruitlessTarget> Fruitless { get; } = [];

    /// <summary>Things it could not get at (A3318, data: repetition.out_of_reach), in the order it found that out.</summary>
    public List<UnreachedThing> Unreached { get; } = [];

    /// <summary>Kinds put together in vain (A3272), in the order they were tried; the offer puts them behind the untried.</summary>
    public List<TriedInVain> TriedInVain { get; } = [];

    /// <summary>
    /// A1393 PR3 (B9 R24): where it came from across the water (e.g. region/2) - the group of a reached neighbour island and the
    /// newcomers over a connection; null for the start island's people and the children born here (one origin, home).
    /// </summary>
    public string? Origin { get; set; }

    /// <summary>
    /// Whether <paramref name="action"/> on <paramref name="targetId"/> rests at <paramref name="tick"/>; an action
    /// without a target rests only within <paramref name="samePlaceM"/> of where it began to rest
    /// (<paramref name="at"/>: where the inhabitant would do it). Resting with one target never blocks another.
    /// </summary>
    public bool Rests(string action, string? targetId, Position at, long tick, double samePlaceM)
    {
        foreach (var r in Resting)
        {
            if (r.Until > tick && r.Action == action && r.TargetId == targetId
                && (targetId is not null || Math.Sqrt(((r.Place.X - at.X) * (r.Place.X - at.X)) + ((r.Place.Z - at.Z) * (r.Place.Z - at.Z))) <= samePlaceM))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Remembered places by object id (TL #19921), at most the knowledge data's place_memory_max.</summary>
    public SortedDictionary<string, PlaceMemory> Places { get; } = new(StringComparer.Ordinal);

    /// <summary>Remembers where a thing stands; beyond <paramref name="max"/> places the oldest is forgotten (ties by id).</summary>
    public void RememberPlace(string objectId, PlaceMemory place, int max)
    {
        ArgumentException.ThrowIfNullOrEmpty(objectId);
        if (max <= 0)
        {
            return;
        }

        Places[objectId] = place;
        while (Places.Count > max)
        {
            var oldest = Places.MinBy(p => (p.Value.Tick, p.Key), PlaceOrder.Instance).Key;
            Places.Remove(oldest);
        }
    }

    /// <summary>
    /// How places felt the last time (B5 R32, D1099): grid square "x/z" (in units of the data's cell size) to the
    /// latest feeling there; at most the data's max, forgotten after the data's time.
    /// </summary>
    public SortedDictionary<string, FeltPlace> FeltPlaces { get; } = new(StringComparer.Ordinal);

    /// <summary>A1391 PR4 (B9 R12): when each imprinted action (its imprinting key) was last started - whether a habit was kept. Saved and hashed.</summary>
    public SortedDictionary<ImprintKey, long> HabitStarted { get; } = new(ImprintKey.Order);

    /// <summary>A1390 (B9 R7): this inhabitant's partners (ids). Saved and hashed.</summary>
    public SortedSet<string> Partners { get; } = new(StringComparer.Ordinal);

    /// <summary>A1691 (B5 R35): where and when this inhabitant last saw each other inhabitant (by id). Saved and hashed.</summary>
    public SortedDictionary<string, SeenAt> LastSeen { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// A3218 (GWTL #54626): when this inhabitant was last near each child it looks after (within the data's arrived_m; by id) -
    /// kept only while a line counts from near (missed_since). Saved and hashed.
    /// </summary>
    public SortedDictionary<string, long> LastNear { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// A3176 (B2572, R11.3): what this inhabitant calls others whose names it did not know when it first saw them (by id) - a
    /// feature, kept; once it learns the name the name counts and the entry stays as a memory. Saved and hashed.
    /// </summary>
    public SortedDictionary<string, HeldNickname> Nicknames { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Remembers how a place felt (R32): the newest feeling replaces the old one; feelings older than
    /// <paramref name="forgetTicks"/> are forgotten, and beyond <paramref name="max"/> places the oldest (ties by place).
    /// </summary>
    public void RememberFelt(string place, FeltPlace felt, int max, long forgetTicks)
    {
        ArgumentException.ThrowIfNullOrEmpty(place);
        foreach (var old in FeltPlaces.Where(p => felt.Tick - p.Value.Tick >= forgetTicks).Select(p => p.Key).ToList())
        {
            FeltPlaces.Remove(old);
        }

        if (max <= 0)
        {
            return;
        }

        FeltPlaces[place] = felt;
        while (FeltPlaces.Count > max)
        {
            var oldest = FeltPlaces.MinBy(p => (p.Value.Tick, p.Key), PlaceOrder.Instance).Key;
            FeltPlaces.Remove(oldest);
        }
    }

    /// <summary>How the inhabitant looks (B2 R27); null only in worlds built without look data (tests).</summary>
    public Appearance? Appearance { get; set; }

    /// <summary>The inhabitant's own name (W1698, a ProperName from the data list); null in worlds without names.</summary>
    public string? Name { get; internal set; }

    /// <summary>Ids of the inhabitants whose own name this one knows (per observer, W1698).</summary>
    public IdSet KnownNames { get; } = [];

    /// <summary>
    /// Ids of the inhabitants this one has met (B4a R8): the own start group from the start, everybody else
    /// once it has seen them (first_meeting).
    /// </summary>
    public IdSet Met { get; } = [];

    /// <summary>
    /// A2816 (B2535): what this inhabitant calls the player - a name it gave the player itself, or the player's own
    /// name once it heard the player say it (<see cref="PlayerNameHeard"/>); null while it has none.
    /// </summary>
    public string? PlayerCalled { get; set; }

    /// <summary>A2816: true = <see cref="PlayerCalled"/> is the player's own name (heard from the player or retold).</summary>
    public bool PlayerNameHeard { get; set; }

    /// <summary>
    /// Imprinting counters (B4a R6): repeated experiences, each counter grows by one per repetition and
    /// fades with time (data: knowledge imprinting). The core only counts; habits are read from here.
    /// </summary>
    public SortedDictionary<ImprintKey, double> Imprints { get; } = new(ImprintKey.Order);

    /// <summary>
    /// What the inhabitant remembers (B4a R5): its summary and its remembered events (data: knowledge memory).
    /// The requests to the AI carry it; the core itself decides nothing by it.
    /// </summary>
    public InhabitantMemory Memory { get; } = new();

    /// <summary>Its ideas and intentions from the nightly look back (A1584, B2578, B2592); empty until the first one.</summary>
    public InhabitantIdeas Ideas { get; } = new();

    /// <summary>Writes the complete state in canonical order.</summary>
    public void WriteState(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        hasher.Write(Id).Write(Sex).Write(Group).Write(Position.X).Write(Position.Z).Write(WillToLive).Write(NeglectTicks);
        WriteRegister(hasher, Needs);
        WriteRegister(hasher, Moods);
        WriteRegister(hasher, Traits);
        Beliefs.WriteState(hasher);

        // Relationships only once there are any, so worlds without them keep their hashes.
        if (Relationships.Count > 0)
        {
            Relationships.WriteState(hasher);
        }
        WriteActivity(hasher, Activity);
        WriteActivity(hasher, Planned);
        hasher.Write(Appearance is not null);
        Appearance?.WriteState(hasher);

        // Searches only while there are any, so states without them keep their hashes.
        if (SearchSince.Count > 0)
        {
            hasher.Write("search").Write(SearchSince.Count);
            foreach (var (key, tick) in SearchSince)
            {
                hasher.Write(key).Write(tick);
            }
        }

        // Places only once there are any, so states without them keep their hashes.
        if (Places.Count > 0)
        {
            hasher.Write("places").Write(Places.Count);
            foreach (var (objectId, place) in Places)
            {
                hasher.Write(objectId).Write(place.TypeId).Write(place.Position.X).Write(place.Position.Z).Write(place.Tick);
            }
        }

        // A held thing only while it holds one (AK1a), so states without carrying keep their hashes.
        if (Held is { } held)
        {
            hasher.Write("held").Write(held);
        }

        // A3146: what is in the held container, only while something is, so states without keep their hashes.
        if (Carried.Count > 0)
        {
            hasher.Write("carried").Write(Carried.Count);
            foreach (var thing in Carried)
            {
                hasher.Write(thing);
            }
        }

        // A worn thing only while it wears one (K4), so states without wearing keep their hashes.
        if (Worn is { } worn)
        {
            hasher.Write("worn").Write(worn);
        }

        // A1391 PR4 (B9 R12): when the imprinted actions were last started, once any was.
        if (HabitStarted.Count > 0)
        {
            hasher.Write("habit_started").Write(HabitStarted.Count);
            foreach (var (key, tick) in HabitStarted)
            {
                hasher.Write(key.Action).Write(key.AboutKind).Write(key.AboutId).Write(key.TimeOfDay).Write(tick);
            }
        }

        // A1390 (B9 R7): partners, once there are any.
        if (Partners.Count > 0)
        {
            hasher.Write("partners").Write(Partners.Count);
            foreach (var partner in Partners)
            {
                hasher.Write(partner);
            }
        }

        // A1691 (B5 R35): where the others were last seen, once anyone was.
        if (LastSeen.Count > 0)
        {
            hasher.Write("last_seen").Write(LastSeen.Count);
            foreach (var (other, seen) in LastSeen)
            {
                hasher.Write(other).Write(seen.Position.X).Write(seen.Position.Z).Write(seen.Tick);
            }
        }

        // A3218: when it was last near the children it looks after, only once there is any, so other states keep their hashes.
        if (LastNear.Count > 0)
        {
            hasher.Write("last_near").Write(LastNear.Count);
            foreach (var (other, tick) in LastNear)
            {
                hasher.Write(other).Write(tick);
            }
        }

        // A3176 (R11.3): nicknames only once there are any, so states without them keep their hashes.
        if (Nicknames.Count > 0)
        {
            hasher.Write("nicknames").Write(Nicknames.Count);
            foreach (var (other, nickname) in Nicknames)
            {
                hasher.Write(other).Write(nickname.Feature).Write(nickname.Heard).Write(nickname.Tick);
            }
        }

        // Felt places only once there are any (B5 R32), so states without them keep their hashes.
        if (FeltPlaces.Count > 0)
        {
            hasher.Write("felt_places").Write(FeltPlaces.Count);
            foreach (var (place, felt) in FeltPlaces)
            {
                hasher.Write(place).Write(felt.Felt).Write(felt.Tick);
            }
        }

        // Its own place only once it has one (A2396), so states without putting away keep their hashes.
        if (OwnPlace is { } own)
        {
            hasher.Write("own_place").Write(own.X).Write(own.Z);
        }

        // The tick of birth only once there is one (B9 R1), so worlds without aging keep their hashes.
        if (BornTick is { } born)
        {
            hasher.Write("born").Write(born);
        }

        // Repeats without effect only while there are any, so states without them keep their hashes.
        if (Repeat is { } run)
        {
            hasher.Write("repeat").Write(run.Action).Write(run.TargetId ?? string.Empty).Write(run.Place.X).Write(run.Place.Z).Write(run.Count);
        }

        if (Resting.Count > 0)
        {
            hasher.Write("resting").Write(Resting.Count);
            foreach (var r in Resting)
            {
                hasher.Write(r.Action).Write(r.TargetId ?? string.Empty).Write(r.Place.X).Write(r.Place.Z).Write(r.Until);
                if (r.Signs is { } signs)
                {
                    hasher.Write("signs").Write(signs); // A3220: only where kept, so other states keep their hashes
                }
            }
        }

        // A1393 PR3: the origin only where there is one, so the start island's people keep their hashes.
        if (Origin is { } origin)
        {
            hasher.Write("origin").Write(origin);
        }

        // A3121: fruitless targets only while there are any, so states without them keep their hashes.
        if (Fruitless.Count > 0)
        {
            hasher.Write("fruitless").Write(Fruitless.Count);
            foreach (var f in Fruitless)
            {
                hasher.Write(f.Action).Write(f.TargetId).Write(f.Until);
                if (f.Signs is { } signs)
                {
                    hasher.Write("signs").Write(signs); // A3220: only where kept
                }
            }
        }

        // A3366: only while it matters, so states without it keep their hashes.
        if (Woken is { } woken)
        {
            hasher.Write("woken").Write(woken.Tick).Write(woken.Weighed);
        }

        // A3318: things out of reach only while there are any, so states without them keep their hashes.
        if (Unreached.Count > 0)
        {
            hasher.Write("unreached").Write(Unreached.Count);
            foreach (var u in Unreached)
            {
                hasher.Write(u.TargetId).Write(u.Until).Write(u.At.X).Write(u.At.Z).Write(u.AboveCm ?? -1);
                if (u.From is { } from)
                {
                    hasher.Write(from.X).Write(from.Z);
                }
            }
        }

        // A3272: kinds tried in vain only while there are any, so states without them keep their hashes.
        if (TriedInVain.Count > 0)
        {
            hasher.Write("tried_in_vain").Write(TriedInVain.Count);
            foreach (var t in TriedInVain)
            {
                hasher.Write(t.Action).Write(t.Kinds).Write(t.Until);
            }
        }

        // Own name and known names only while there are any, so worlds without them keep their hashes.
        if (Name is not null)
        {
            hasher.Write("name").Write(Name);
        }

        if (KnownNames.Count > 0)
        {
            hasher.Write("known_names").Write(KnownNames.Count);
            foreach (var other in KnownNames)
            {
                hasher.Write(other);
            }
        }

        // A2816: the name for the player only while there is one, so worlds without it keep their hashes.
        if (PlayerCalled is not null)
        {
            hasher.Write("player_called").Write(PlayerCalled).Write(PlayerNameHeard);
        }

        // Met inhabitants and imprinting counters only while there are any (B4a R6/R8).
        if (Met.Count > 0)
        {
            hasher.Write("met").Write(Met.Count);
            foreach (var other in Met)
            {
                hasher.Write(other);
            }
        }

        if (Imprints.Count > 0)
        {
            hasher.Write("imprints").Write(Imprints.Count);
            foreach (var (key, count) in Imprints)
            {
                hasher.Write(key.Action).Write(key.AboutKind).Write(key.AboutId).Write(key.TimeOfDay).Write(count);
            }
        }

        // The memory only once it holds anything (B4a R5), so worlds without memory data keep their hashes.
        if (Memory.HasState)
        {
            hasher.Write("memory");
            Memory.WriteState(hasher);
        }

        // Ideas and intentions only once there are any (A1584), so worlds without them keep their hashes.
        if (Ideas.HasState)
        {
            Ideas.WriteState(hasher);
        }
    }

    private static void WriteActivity(StateHasher hasher, Activity? activity)
    {
        hasher.Write(activity is not null);
        if (activity is { } a)
        {
            hasher.Write(a.Action).Write(a.TargetId ?? string.Empty).Write(a.Destination.X).Write(a.Destination.Z).Write(a.RemainingTicks ?? -1);
            hasher.Write(a.Route?.Count ?? -1);
            foreach (var point in a.Route ?? [])
            {
                hasher.Write(point.X).Write(point.Z);
            }

            // The decider's mark only where there is one, so activities without it keep their hashes.
            if (a.DecidedTick is { } decided)
            {
                hasher.Write("decided").Write(decided);
            }

            // A1390 PR5 (A2): the request that chose it, where there is one (saved and hashed like DecidedTick).
            if (a.RequestId is { } request)
            {
                hasher.Write("request").Write(request);
            }

            // A walk that got stuck (A1751) only while it is: walks that get on keep their hashes.
            if (a.StallSinceTick is { } stalled)
            {
                hasher.Write("stalled").Write(stalled).Write(a.StallFromM ?? 0);
            }

            // The things used together with the target (combine, B2687) only where there are any.
            if (a.Partners is { Count: > 0 } partners)
            {
                hasher.Write("partners").Write(partners.Count);
                foreach (var partner in partners)
                {
                    hasher.Write(partner);
                }
            }

            // A3273: the try after fetching its partner only where there is one.
            if (a.Then is { } then)
            {
                hasher.Write("then");
                WriteActivity(hasher, then);
            }
        }
    }

    private sealed class PlaceOrder : IComparer<(long Tick, string Id)>
    {
        public static readonly PlaceOrder Instance = new();

        public int Compare((long Tick, string Id) x, (long Tick, string Id) y)
        {
            var byTick = x.Tick.CompareTo(y.Tick);
            return byTick != 0 ? byTick : string.CompareOrdinal(x.Id, y.Id);
        }
    }

    private static void WriteRegister(StateHasher hasher, SortedDictionary<string, double> register)
    {
        hasher.Write(register.Count);
        foreach (var (id, value) in register)
        {
            hasher.Write(id).Write(value);
        }
    }
}
