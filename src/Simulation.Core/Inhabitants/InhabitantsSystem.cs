using System.Collections.Frozen;
using System.Globalization;
using GlassWorld.Contracts;
using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.Random;
using GlassWorld.Simulation.State;
using GlassWorld.Simulation.Time;

namespace GlassWorld.Simulation.Inhabitants;

/// <summary>Something that happened in a tick (for the UI, sound, chronicle and tests).</summary>
/// <param name="Kind">Event kind (language-neutral id).</param>
/// <param name="Tick">Tick at which it happened.</param>
/// <param name="InhabitantId">Inhabitant involved.</param>
/// <param name="Action">Action id, if any.</param>
/// <param name="TargetId">Target object id, if any.</param>
public sealed record WorldEvent(string Kind, long Tick, string InhabitantId, string? Action, string? TargetId)
{
    /// <summary>
    /// Text for the player (thought bubble), already in the player's language; null for most events - also for
    /// no_answer, which puts no words in the inhabitant's mouth (D1096 #8).
    /// </summary>
    public string? Text { get; init; }

    /// <summary>Language-neutral detail of the event (e.g. the need of a call for help, the type of a gift).</summary>
    public string? Detail { get; init; }

    /// <summary>
    /// The object type of the thing an action is aimed at (set for started and finished actions; the thing
    /// itself may be used up by then); null for other events and for actions without a thing.
    /// </summary>
    public string? TargetType { get; init; }

    /// <summary>
    /// What came of a finished action (<see cref="ActionOutcomes"/>), by the measure of the repetition guard
    /// (W1696); null for every other event.
    /// </summary>
    public string? Outcome { get; init; }

    /// <summary>
    /// A1735: the talk between two inhabitants a said event belongs to (the id of its dialogue job), so the
    /// game groups its turns and the listener looks at the speaker; null for every other event.
    /// </summary>
    public string? Conversation { get; init; }

    /// <summary>A1735: the number of this turn in its talk (1 = the first), with <see cref="Turns"/>; null outside a talk.</summary>
    public int? Turn { get; init; }

    /// <summary>A1735: how many turns the talk has (all that passed the core's checks); null outside a talk.</summary>
    public int? Turns { get; init; }

    /// <summary>A1390 PR5 (B9 R29, A2): with action_finished, the decider's request that chose the action; null for the routine's.</summary>
    public string? RequestId { get; init; }

    /// <summary>A1390 PR5 (B9 R29, A2): what an event of the family came from - requests, the core's check, the stream and its draw.</summary>
    public EventCauses? Causes { get; init; }
}

/// <summary>
/// A1390 PR5 (B9 R29, A2): the cause chain of an event - the decider's requests it rests on (an action the routine chose is
/// named <see cref="Routine"/>), the core's check that let it happen, the random stream and the value drawn from it, and an
/// earlier event it follows from. Not state: it travels with the event into the trace (tools/trace_events checks it).
/// </summary>
public sealed record EventCauses(IReadOnlyList<string> RequestIds, string? Check = null, string? Stream = null, long? Drawn = null, string? FromEvent = null)
{
    /// <summary>Stands for an action the routine chose, not the decider (it has no request).</summary>
    public const string Routine = "routine";
}

/// <summary>
/// What the core knows came of a finished action - the two parts of the one measure the repetition guard
/// uses (W1696): the action's own effect, and what was learned through it. Without both it was "without
/// effect", which is what the guard counts.
/// </summary>
public static class ActionOutcomes
{
    /// <summary>The action had its effect: a need, a mood or the will to live changed (by at least the data's min_effect), or the thing was used up.</summary>
    public const string Done = "done";

    /// <summary>The action changed nothing itself, but something was learned through it (knowledge gained, a name learned).</summary>
    public const string FoundOut = "found_out";

    /// <summary>Neither: without any effect (what the repetition guard counts).</summary>
    public const string Nothing = "nothing";

    /// <summary>The outcome for the two parts of the measure.</summary>
    public static string Of(bool effect, bool learned) => effect ? Done : learned ? FoundOut : Nothing;

    /// <summary>Whether an outcome is one the repetition guard counts as without effect.</summary>
    public static bool WithoutEffect(string outcome) => string.Equals(outcome, Nothing, StringComparison.Ordinal);

    /// <summary>All outcomes.</summary>
    public static IReadOnlyList<string> All { get; } = [Done, FoundOut, Nothing];
}

/// <summary>What an activity or a decider option is aimed at: another inhabitant, an object of the world or a single animal.</summary>
/// <param name="Inhabitant">The other inhabitant (passing knowledge on, B4a R4), or null.</param>
/// <param name="Thing">The object, or null.</param>
/// <param name="Animal">A2806: where the single animal is (creature system), or null.</param>
/// <param name="Species">A2806: the animal's species, or null.</param>
public readonly record struct ActivityTarget(Inhabitant? Inhabitant, WorldObject? Thing, Position? Animal = null, string? Species = null)
{
    /// <summary>Where the target is now.</summary>
    public Position Position => Inhabitant?.Position ?? Thing?.Position ?? Animal!.Value;
}

/// <summary>An event with its running number (UI and sound read everything since their last number).</summary>
/// <param name="Seq">Running number, starting at 1, never reused.</param>
/// <param name="Event">The event.</param>
public sealed record SequencedEvent(long Seq, WorldEvent Event);

/// <summary>
/// All inhabitants (a world system): needs decay, moods follow drivers, the will to live sinks only after
/// long neglect (B2484), and the routine layer chooses and performs actions whose effects come from the
/// TRUE properties of the target. Experience updates beliefs (the frame for learning, extended in B4a).
/// Every number comes from data; the code names no need, mood or action.
/// </summary>
public sealed partial class InhabitantsSystem : IWorldSystem
{
    /// <summary>Event: an action started (after walking to the target).</summary>
    public const string ActionStarted = "action_started";

    /// <summary>Event: an action finished and its effects applied.</summary>
    public const string ActionFinished = "action_finished";

    /// <summary>D1105 H3: an inhabitant could not get its hands on a thing (detail: why).</summary>
    public const string OutOfReach = "out_of_reach";

    /// <summary>Detail of <see cref="OutOfReach"/>: the thing hangs above one's reach.</summary>
    public const string TooHigh = "too_high";

    /// <summary>D1105 H3: how high a thing hangs above the ground in centimetres (the map); null = all on the ground.</summary>
    public Func<string, int>? AboveCm { get; set; }

    /// <summary>Detail of <see cref="OutOfReach"/>: what one tried to climb gives no grip (D1105 H3b).</summary>
    public const string TooSmooth = "too_smooth";

    /// <summary>A1816 E10: why an action on a thing cannot start for its weight (the body stores), or null; null hook = never.</summary>
    public Func<Inhabitant, string, WorldObject, string?>? LiftRefusal { get; set; }

    /// <summary>A1816 E10: event - an inhabitant could not lift a thing (target = the thing, detail = why).</summary>
    public const string CannotLift = "cannot_lift";

    /// <summary>D1105 H3b: why an action on a thing cannot start (the body's climbing check), or null; null hook = never.</summary>
    public Func<Inhabitant, string, WorldObject, string?>? ClimbRefusal { get; set; }

    /// <summary>D1105 H3b: how much higher an inhabitant reaches a thing because it is up in that thing's crown; null = never.</summary>
    public Func<Inhabitant, WorldObject, int>? UpCm { get; set; }

    /// <summary>An inhabitant took a thing into its hand (AK1a).</summary>
    public const string PickedUp = "picked_up";

    /// <summary>An inhabitant put down the thing it held (AK1a).</summary>
    public const string Dropped = "dropped";

    /// <summary>A3146: an inhabitant scooped a portion at a source into the container it holds (target = the portion, detail = the source).</summary>
    public const string Scooped = "scooped";

    /// <summary>A3315: water without a container seeped away (target = the portion; the inhabitant who poured it out, or nobody).</summary>
    public const string Seeped = "seeped";

    /// <summary>A3148: an inhabitant handed a thing to someone (inhabitant = giver, target = receiver, detail = the thing).</summary>
    public const string Given = "given";

    /// <summary>A3148, detail of a cancelled give: the thing is no longer in the giver's hand or held container.</summary>
    public const string NotInHand = "not_in_hand";

    /// <summary>A3148, detail of a cancelled give: the receiver sleeps.</summary>
    public const string ReceiverAsleep = "receiver_asleep";

    /// <summary>A3148, detail of a cancelled give: the receiver's life stage takes nothing handed (the data's receive_stages).</summary>
    public const string ReceiverStage = "receiver_stage";

    /// <summary>A3148, detail of a cancelled give: the receiver has no free hand and no room in a held container for it.</summary>
    public const string HandsFull = "hands_full";

    /// <summary>A3146: what a held container can do (the data's), set by the host; null = a hand holds one thing, as before.</summary>
    public ContainerRules? Containers { get; set; }

    /// <summary>
    /// Event (A3269): an action on a thing did not work, though the inhabitant had believed the thing had what it takes (A3354: or a
    /// container let the water through); target = the thing it was wrong about, detail = the missing property (for the log only -
    /// no text and no memory says why).
    /// </summary>
    public const string DidNotWork = "tried_in_vain";

    /// <summary>An inhabitant put a thing on its body (K4).</summary>
    public const string PutOn = "worn";

    /// <summary>An inhabitant took off what it wore (K4).</summary>
    public const string TakenOff = "taken_off";

    /// <summary>Event: an action was cancelled (target gone, or the action rests after repeats without effect).</summary>
    public const string ActionCancelled = "action_cancelled";

    /// <summary>Detail of <see cref="ActionFinished"/> when the run without effect reached the limit and the action now rests (W1696).</summary>
    public const string RepeatLimit = "repeat_limit";

    /// <summary>A1727: detail of <see cref="ActionCancelled"/> - the target is in someone else's hand (AK1a); transient by the decider data.</summary>
    public const string HeldByOther = "held_by_other";

    /// <summary>Detail of <see cref="ActionCancelled"/> for an action that rests after repeats without effect (W1696).</summary>
    public const string Resting = "resting";

    // The inhabitants by id for the look-up and in id order for every pass of a tick, hash and save.
    private readonly Dictionary<string, Inhabitant> _inhabitants = new(StringComparer.Ordinal);
    private readonly HashSet<string> _gaveWay = new(StringComparer.Ordinal); // A1795: who gave way this tick (view only)
    private readonly List<Inhabitant> _ordered = [];

    // A1710: thoughts that came while their inhabitant slept, shown when it wakes (presentation, not state).
    private readonly Dictionary<string, List<WorldEvent>> _heldThoughts = new(StringComparer.Ordinal);

    private const string ThoughtKind = "thought";

    // Where everybody stood when the tick began, side by side in id order (not state): the passes over all
    // pairs at the start of a tick (being together, meeting, bonding) read these instead of every object.
    private double[] _xs = [];
    private double[] _zs = [];

    // Counts the changes of who is in the system (the places in the id order change with them).
    private int _population;

    // The needs, moods and mood drivers of the model as arrays: every inhabitant walks them in every tick.
    private readonly NeedModel[] _needs;
    private readonly MoodModel[] _moods;
    private readonly MoodDriver[] _moodDrivers;

    // "Is this the id of an inhabitant?" as one delegate for the passes that ask it.
    private readonly Func<string, bool> _isInhabitant;

    // Working memory of the routine's choice, reused from inhabitant to inhabitant (not state).
    private readonly UtilityBrain.Scratch _scoring = new();

    // A3231: the world of the choice being scored, for the sleep place hooks of the scratch (set in Choose).
    private World? _scoringWorld;
    private readonly List<WorldObject> _aim = [];
    private readonly List<WorldEvent> _events = [];
    private readonly InhabitantModel _model;
    private readonly ActionRules _actions;
    private readonly UtilityBrain _brain;
    private readonly HashSet<string> _putAway;

    // A1393 PR4: actions offered only where the core holds a rule for them (core_rule) - never while there is none.
    private readonly HashSet<string> _coreRuled;
    private readonly GaitTable _gaits;
    private readonly WorldObjects _objects;
    private readonly int _ticksPerHour;
    private long _eventsTick = -1;
    private readonly LinkedList<SequencedEvent> _history = new();

    /// <summary>Creates the system.</summary>
    public InhabitantsSystem(InhabitantModel model, ActionRules actions, UtilityBrain brain, GaitTable gaits, WorldObjects objects, int ticksPerHour)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(gaits);
        ArgumentOutOfRangeException.ThrowIfLessThan(ticksPerHour, 1);
        _model = model;
        _actions = actions;
        _brain = brain;
        _putAway = [.. brain.Weights.Considerations.Where(c => c.ToOwnPlace == true).Select(c => c.Action)];
        _coreRuled = [.. brain.Weights.Considerations.Where(c => c.CoreRule == true).Select(c => c.Action)];
        _gaits = gaits;
        _objects = objects;
        _ticksPerHour = ticksPerHour;

        // A held or worn thing that is used up (eaten from the hand) or otherwise gone leaves the hand / the body free (AK1a, K4).
        _objects.Removed += gone =>
        {
            foreach (var holder in _ordered)
            {
                if (holder.Held == gone.Id)
                {
                    holder.Held = null;

                    // A3146: what was in a container that is gone lies where the container was.
                    foreach (var thing in holder.Carried)
                    {
                        _objects.SetHeld(thing, null);
                        _objects.Move(thing, gone.Position);
                        if (Containers?.ContentsStay == true)
                        {
                            _objects.PutIn(thing, WorldObjects.PouredOut); // A3315: it finds its place with the next step
                        }
                    }

                    holder.Carried.Clear();
                }

                holder.Carried.Remove(gone.Id);

                if (holder.Worn == gone.Id)
                {
                    holder.Worn = null;
                }
            }
        };

        // A3315: a standing container that turned into something that holds nothing (burnt, worked on) keeps nothing in it.
        _objects.TypeChanged += (_, now) =>
        {
            if (_objects.InsideOf(now.Id).Count > 0 && Containers?.IsContainer(now.TypeId) != true)
            {
                foreach (var thing in _objects.InsideOf(now.Id).ToList())
                {
                    _objects.PutIn(thing, WorldObjects.PouredOut);
                }
            }
        };
        _isInhabitant = _inhabitants.ContainsKey;
        _needs = [.. model.Needs];
        _moods = [.. model.Moods];
        _moodDrivers = [.. model.MoodDrivers];
    }

    /// <summary>
    /// Needs inventions brought (A1372, TL B2658), set by the host: gained on the first use of a thing of the
    /// invention's type, filled by using it again, falling by their own decay; null = none.
    /// </summary>
    public NeedRegister? RuntimeNeeds { get; set; }

    /// <summary>The name of a need an invention brought (both languages), or null for every other need (A1372).</summary>
    public LocalizedName? NeedLabelOf(string needId) =>
        RuntimeNeeds?.Added.FirstOrDefault(n => string.Equals(n.Id, needId, StringComparison.Ordinal)) is { } need
            ? new LocalizedName { De = need.NameDe, En = need.NameEn }
            : null;

    /// <inheritdoc/>
    public string Name => "inhabitants";

    /// <summary>All inhabitants in id order.</summary>
    public IEnumerable<Inhabitant> All => _ordered;

    /// <summary>All inhabitants in id order, by index (for the passes of the core's own systems).</summary>
    internal IReadOnlyList<Inhabitant> Ordered => _ordered;

    /// <summary>Events of the most recent tick that had events (UI, sound and tests read them each tick).</summary>
    public IReadOnlyList<WorldEvent> Events => _events;

    /// <summary>
    /// How many events are kept for <see cref="EventsSince"/>. Technical buffer, not a game value: at
    /// x16 the game advances up to max_ticks_per_frame ticks per frame and reads once per frame.
    /// </summary>
    public const int EventHistoryCapacity = 4096;

    /// <summary>Running number of the last event (0 = none yet).</summary>
    public long LastEventSeq { get; private set; }

    /// <summary>
    /// All kept events with a running number greater than <paramref name="seq"/>, oldest first. A reader
    /// that falls behind by more than <see cref="EventHistoryCapacity"/> events sees a gap in the numbers.
    /// </summary>
    public IReadOnlyList<SequencedEvent> EventsSince(long seq) => [.. _history.Where(e => e.Seq > seq)];

    /// <summary>Raised for every reported event, right away and in report order (chronicle, D471 D8).</summary>
    public event Action<WorldEvent>? Reported;

    /// <summary>Adds an event; the per-tick list is cleared when the first event of a new tick arrives.</summary>
    public void Report(WorldEvent worldEvent)
    {
        ArgumentNullException.ThrowIfNull(worldEvent);
        if (EventKinds.Count > 0 && !EventKinds.Contains(worldEvent.Kind))
        {
            throw new InvalidDataException($"Event kind '{worldEvent.Kind}' is not in the event vocabulary (content/vocabulary/events.json).");
        }

        // A1710 (D1112 #8): a sleeper neither speaks nor thinks aloud - the one gate for every source (a late
        // answer, the night look-back, a conversation). What it decided stands; only the words are left out.
        if (_model.Togetherness?.SilentWhileAsleep is { Count: > 0 } silent && silent.Contains(worldEvent.Kind)
            && TryGet(worldEvent.InhabitantId, out var speaker) && IsAsleep(speaker))
        {
            // GW2 #455: the night look-back's thoughts are morning thoughts - the latest few wait for the waking.
            if (worldEvent.Kind == ThoughtKind && _model.Togetherness.ThoughtsOnWaking is > 0 and var keep)
            {
                var held = _heldThoughts.TryGetValue(speaker.Id, out var list) ? list : _heldThoughts[speaker.Id] = [];
                held.Add(worldEvent);
                if (held.Count > keep)
                {
                    held.RemoveRange(0, held.Count - keep);
                }
            }

            return;
        }

        if (worldEvent.Tick != _eventsTick)
        {
            _events.Clear();
            _eventsTick = worldEvent.Tick;
        }

        _events.Add(worldEvent);
        LastEventSeq++;
        _history.AddLast(new SequencedEvent(LastEventSeq, worldEvent));
        if (_history.Count > EventHistoryCapacity)
        {
            _history.RemoveFirst();
        }

        // What the event does to the inhabitant it is about (data: event_effects, W1744), before anyone hears of it.
        if (_inhabitants.TryGetValue(worldEvent.InhabitantId, out var about))
        {
            foreach (var effect in _actions.EventEffects(worldEvent.Kind, worldEvent.Detail))
            {
                Apply(about, effect, effect.Delta);
            }
        }

        Reported?.Invoke(worldEvent);
    }

    /// <summary>
    /// A1393 (B9 R22, T3 via B3101): adds a member of a neighbour island's small group, when the island is first reached - a grown-up
    /// with the start inhabitants' ranges (character and needs from its own stream), a stranger to everybody (met nobody), no
    /// knowledge, no name yet. Id, sex and group come from the caller.
    /// </summary>
    public Inhabitant AddNewcomer(World world, string id, string sex, int group, Position at)
    {
        ArgumentNullException.ThrowIfNull(world);
        var rng = world.Random.Get($"inhabitant/{id}/start");
        var traits = _model.Start.Traits.ToDictionary(t => t.Id, t => t.Min + ((t.Max - t.Min) * rng.NextDouble()), StringComparer.Ordinal);
        var needs = _model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal);
        foreach (var range in _model.Start.Needs)
        {
            needs[range.Id] = range.Min + ((range.Max - range.Min) * rng.NextDouble());
        }

        var moods = _model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal);
        var newcomer = new Inhabitant(id, sex, group, at, needs, moods, traits, _model.WillToLive.Start);
        if (Looks is { } looks)
        {
            var place = ClothingAt?.Invoke(world, at) ?? ClothingContext.Unknown;
            newcomer.Appearance = Appearance.Draw(looks, RandomStreams.Create(world.Seed, $"inhabitant/{id}/appearance"), looks.StartAgeDays, sex, place);
        }

        Add(newcomer);
        return newcomer;
    }

    /// <summary>A1390 PR3b (B9 R8): adds a newborn inhabitant beside a parent (id, sex and group given by the family system).</summary>
    public Inhabitant AddChild(World world, string id, string sex, int group, Position at)
    {
        ArgumentNullException.ThrowIfNull(world);
        // A1390 PR3b (B9 R8): a newborn - full needs, the moods' baselines, a character drawn in the start ranges from its own
        // stream (inheritance comes with B9-2), the will to live of a start, born now (the aging makes it a baby).
        var rng = world.Random.Get($"inhabitant/{id}/start");
        var traits = _model.Start.Traits.ToDictionary(t => t.Id, t => t.Min + ((t.Max - t.Min) * rng.NextDouble()), StringComparer.Ordinal);
        var needs = _model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal);
        var moods = _model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal);
        var child = new Inhabitant(id, sex, group, at, needs, moods, traits, _model.WillToLive.Start) { BornTick = world.Tick };
        if (Looks is { } looks)
        {
            var place = ClothingAt?.Invoke(world, at) ?? ClothingContext.Unknown;
            child.Appearance = Appearance.Draw(looks, RandomStreams.Create(world.Seed, $"inhabitant/{id}/appearance"), 0, sex, place);
        }

        Add(child);
        return child;
    }

    /// <summary>
    /// Creates the start inhabitants from the world seed (B2503): traits and start needs are drawn from
    /// the data ranges with one stream per inhabitant, so the same seed always gives the same people.
    /// </summary>
    /// <param name="world">The world (seed and streams).</param>
    /// <param name="positions">Where they stand, in the order of the starters.</param>
    /// <param name="count">
    /// How many inhabitants the world starts with; null = those the data lists. See <see cref="StartersFor"/>.
    /// </param>
    /// <param name="design">
    /// A1774: the start inhabitants the player designed, in start order (null = all drawn). The draws of traits, needs,
    /// sex and appearance stay as without a design; names are drawn for the undesigned from the names not yet taken, so a
    /// designed name can change which names the others get (review GW3 #598).
    /// </param>
    public void SpawnStartInhabitants(World world, IReadOnlyList<Position> positions, int? count = null, IReadOnlyList<State.StartInhabitantSpec>? design = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(positions);
        var starters = StartersFor(_model.Start, count);
        if (positions.Count < starters.Count)
        {
            throw new ArgumentException($"Need {starters.Count} start positions.", nameof(positions));
        }

        for (var i = 0; i < starters.Count; i++)
        {
            var id = string.Create(CultureInfo.InvariantCulture, $"inh-{i + 1:000000}");
            var rng = world.Random.Get($"inhabitant/{id}/start");
            var traits = _model.Start.Traits.ToDictionary(t => t.Id, t => t.Min + ((t.Max - t.Min) * rng.NextDouble()), StringComparer.Ordinal);
            var needs = _model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal);
            foreach (var range in _model.Start.Needs)
            {
                needs[range.Id] = range.Min + ((range.Max - range.Min) * rng.NextDouble());
            }

            var moods = _model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal);
            var sex = starters[i].Sex == StartInhabitantSex.Female ? "female" : "male";

            // A1774 (B2805): what the player designed replaces what was drawn (the draws stay, so the others keep theirs);
            // character values as a share of the data's range, so they stay within the frame.
            var own = design is not null && i < design.Count ? design[i] : null;
            if (own?.Sex is "female" or "male")
            {
                sex = own.Sex;
            }

            foreach (var range in _model.Start.Traits)
            {
                if (own?.Traits is { } shares && shares.TryGetValue(range.Id, out var share))
                {
                    traits[range.Id] = range.Min + ((range.Max - range.Min) * Math.Clamp(share, 0.0, 1.0));
                }
            }

            var inhabitant = new Inhabitant(id, sex, starters[i].Group, positions[i], needs, moods, traits, _model.WillToLive.Start);
            if (Looks is { } looks)
            {
                // Own stream, not kept among the world's streams: the record is drawn once and saved.
                var place = ClothingAt?.Invoke(world, positions[i]) ?? ClothingContext.Unknown;
                inhabitant.Appearance = Appearance.Draw(looks, RandomStreams.Create(world.Seed, $"inhabitant/{id}/appearance"), looks.StartAgeDays, sex, place);
            }

            // A designed name only in the shape of the name data (review GW3 #598: it reaches the AI prompts; a save or a
            // later command line could carry anything) - otherwise one is drawn.
            if (own?.Name?.Trim() is { } designedName && Content.ContentSet.IsProperName(designedName))
            {
                inhabitant.Name = designedName;
            }

            Add(inhabitant);
        }

        MeetStartGroups();
        GiveNames(world.Seed);
    }

    /// <summary>
    /// Who starts a world with <paramref name="count"/> inhabitants (null = those the data lists): the data's
    /// start inhabitants in their order; when more are asked for than the data lists, the list repeats, each
    /// repeat as groups of its own (the data's pairs 1 and 2 are followed by the pairs 3 and 4, and so on).
    /// So a bigger start population (measurements, B2 acceptance with 100 inhabitants) is made of the same
    /// start inhabitants as every world: same data ranges, one random stream each, same start relationships.
    /// </summary>
    public static IReadOnlyList<StartInhabitant> StartersFor(StartModel start, int? count)
    {
        ArgumentNullException.ThrowIfNull(start);
        var listed = start.Inhabitants.ToList();
        if (count is not { } wanted)
        {
            return listed;
        }

        ArgumentOutOfRangeException.ThrowIfNegative(wanted, nameof(count));
        if (wanted > listed.Count && listed.Count == 0)
        {
            throw new InvalidDataException("The inhabitant model lists no start inhabitants to repeat.");
        }

        var groups = listed.Count == 0 ? 0 : listed.Max(s => s.Group);
        var starters = new List<StartInhabitant>(wanted);
        for (var n = 0; n < wanted; n++)
        {
            var like = listed[n % listed.Count];
            starters.Add(n < listed.Count ? like : new StartInhabitant { Sex = like.Sex, Group = like.Group + (n / listed.Count * groups) });
        }

        return starters;
    }

    /// <summary>Own names to pick from (content/inhabitants/names.json, W1698); empty = nobody gets a name.</summary>
    public IReadOnlyList<string> Names { get; init; } = [];

    /// <summary>
    /// The names of <see cref="Names"/> that are only for one sex (A1557): an inhabitant of that sex picks from
    /// these and the names in no such list; one of a sex without a list picks from all names.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> NamesBySex { get; init; } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    /// <summary>
    /// Gives every inhabitant without a name one from <see cref="Names"/> (W1698) that fits its sex (A1557,
    /// <see cref="NamesBySex"/>): in id order, drawn from the world seed with an own stream (not kept among the
    /// world's streams), distinct while the fitting names allow.
    /// Also used when a save game from before names is loaded.
    /// </summary>
    public void GiveNames(ulong seed)
    {
        if (Names.Count == 0)
        {
            return;
        }

        var rng = RandomStreams.Create(seed, "inhabitant/names");
        var sexed = NamesBySex.Values.SelectMany(n => n).ToHashSet(StringComparer.Ordinal);
        var anybody = Names.Where(n => !sexed.Contains(n)).ToList();

        // What an inhabitant of a sex may be called, in list order: its own names and those for anybody.
        List<string> Fitting(string sex) => NamesBySex.TryGetValue(sex, out var own) ? [.. own, .. anybody] : [.. Names];
        var used = _ordered.Where(i => i.Name is not null).Select(i => i.Name!).ToHashSet(StringComparer.Ordinal);
        foreach (var inhabitant in _ordered.Where(i => i.Name is null))
        {
            // Distinct while the fitting names last; then they may repeat.
            var fitting = Fitting(inhabitant.Sex);
            var pool = fitting.Where(n => !used.Contains(n)).ToList();
            if (pool.Count == 0)
            {
                pool = fitting;
            }

            var name = pool[rng.NextInt(0, pool.Count)];
            inhabitant.Name = name;
            used.Add(name);
        }
    }

    /// <summary>Where and when a start inhabitant is dressed (F4: season, climate, biome, tech level); null = unknown.</summary>
    public Func<World, Position, ClothingContext>? ClothingAt { get; init; }

    /// <summary>Adds an inhabitant (start, tests, save games).</summary>
    public void Add(Inhabitant inhabitant)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        _inhabitants.Add(inhabitant.Id, inhabitant);
        var at = _ordered.Count;
        while (at > 0 && string.CompareOrdinal(_ordered[at - 1].Id, inhabitant.Id) > 0)
        {
            at--;
        }

        _ordered.Insert(at, inhabitant);
        for (var i = at; i < _ordered.Count; i++)
        {
            _ordered[i].Ordinal = i;
        }

        _population++;
    }

    /// <summary>
    /// A1392 PR1 (B9 R15): takes a dead inhabitant out of the world - called by the LifeEndSystem alone, the one place where a
    /// life ends (a test holds that no other code calls it). Its id is never given again; the others keep what they knew.
    /// </summary>
    internal void RemoveDeceased(string id)
    {
        if (!_inhabitants.TryGetValue(id, out var leaving))
        {
            return;
        }

        Departing?.Invoke(leaving);
        _inhabitants.Remove(id);
        _ordered.Remove(leaving);
        for (var i = 0; i < _ordered.Count; i++)
        {
            _ordered[i].Ordinal = i;
        }

        _population++;
    }

    /// <summary>A1392 PR2 (B2472): whether an action may take a thing as target (bodies and graves); set by the host. Null: all.</summary>
    public Func<string, WorldObject?, bool>? RemainsAllow { get; set; }

    /// <summary>A1392 PR2: whether an action is a remains action; set by the host.</summary>
    public Func<string, bool>? RemainsAction { get; set; }

    /// <summary>A1392 PR2: a remains action was done at a body or grave (world, inhabitant, action, thing); set by the host.</summary>
    public Action<World, string, string, WorldObject>? RemainsDone { get; set; }

    /// <summary>
    /// A1393 PR2b (B9 R23): whether an inhabitant is on the water - it does nothing else then (no choosing, no walking); the
    /// crossing moves it. Set by the host; null: nobody ever is.
    /// </summary>
    public Func<string, bool>? Aboard { get; set; }

    /// <summary>
    /// A3219: whether a small child is in somebody's arms - it does not walk then (it rests and sleeps where it is) and nobody
    /// keeps a distance from it. Set by the host; null: nobody ever is.
    /// </summary>
    public Func<string, bool>? InArms { get; set; }

    /// <summary>A3219: the core's refusal of taking up and setting down a child (who, action, target); set by the host.</summary>
    public Func<Inhabitant, string, string?, string?>? CarryRefusal { get; set; }

    /// <summary>A3219: one about to begin an action lays down the child it carries when the arms are needed; a reason when it cannot. Set by the host.</summary>
    public Func<World, Inhabitant, string, string?>? FreeArms { get; set; }

    // A3219: everybody but the children in somebody's arms, in id order, as the tick began (one laid down in it counts from the next).
    // A List on purpose: going through it allocates nothing, as before (GWTL #57442).
    private List<Inhabitant> OnTheGround => InArms is null ? _ordered : _onTheGround;
    private readonly List<Inhabitant> _onTheGround = [];

    /// <summary>
    /// A3219: the actions done with the hands on somebody (taking a child up, setting it down) - from the action's own reach, not
    /// the conversation distance, and on a sleeper too: it is not addressed and sleeps on. Set by the host; null: none.
    /// </summary>
    public IReadOnlySet<string>? HandsOn { get; set; }

    /// <summary>
    /// A3219 (GWTL #57442): why a child in somebody's arms cannot do an action from there - its target is out of reach, or
    /// without a target it happens elsewhere (the data's destination: strolling, exploring, playing about) - or null. For the
    /// routine, the decider's options and at the doing; null for everybody on the ground.
    /// </summary>
    public string? ArmsRefusal(Inhabitant inhabitant, string action, string? targetId)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        if (InArms?.Invoke(inhabitant.Id) != true || !_actions.HasTiming(action))
        {
            return null;
        }

        if (targetId is null)
        {
            return _actions.Timing(action) is { RandomNearby: false, Frontier: false } ? null : HeldInArms;
        }

        var other = _inhabitants.GetValueOrDefault(targetId);
        var at = other?.Position ?? (_objects.TryGet(targetId, out var lying) ? lying.Position : inhabitant.Position);
        return Distance(inhabitant.Position, at) > ReachOf(action, other) ? HeldInArms : null;
    }

    /// <summary>A3219: whether nobody on the ground is nearer to a spot than the limit.</summary>
    public bool HasRoomAt(Position spot, double limit) =>
        !_ordered.Any(o => InArms?.Invoke(o.Id) != true && Distance(o.Position, spot) < limit - 1e-9);

    /// <summary>
    /// A1393 PR2b (B9 R23): the core's refusal of an action on a target for an inhabitant standing at a place (world, who,
    /// action, target, place) - a reason, or null when the action may be done there. The routine offers nothing refused (the place
    /// is the target's, where it would stand), and the doing checks it again where it stands. Set by the host; null: nothing refused.
    /// </summary>
    public Func<World, Inhabitant, string, WorldObject?, Position, string?>? Refusal { get; set; }

    /// <summary>
    /// A1393 PR4 (B9 R21): the core's refusal of an action by its target id (who, action, target id or null) - for actions on another
    /// inhabitant or without a target, which <see cref="Refusal"/> does not see (founding and joining a settlement). Offered by the
    /// routine only when null, checked again at the doing. Set by the host; null: nothing refused.
    /// </summary>
    public Func<Inhabitant, string, string?, string?>? TargetRefusal { get; set; }

    /// <summary>
    /// A1393 PR2b (GWTL #52318): what a fruitless experience of an action on a target is remembered by (who, action, target) - the
    /// target itself when null or for null; e.g. a voyage remembers the direction it went into nothing, not the craft. Set by the host.
    /// </summary>
    public Func<Inhabitant, string, string, string?>? FruitlessKey { get; set; }

    /// <summary>A1391 PR5 (B9 R20): an inhabitant's generation (family data); null = all of one generation.</summary>
    public Func<string, int>? GenerationOf { get; set; }

    /// <summary>A1391 PR5: an inhabitant is about to leave the world for good (before its knowledge goes with it).</summary>
    public event Action<Inhabitant>? Departing;

    /// <summary>
    /// A1391 PR5 (B9 R20): the depth of a belief passed from the teller to the listener - the teller's, one more when the
    /// listener is of a younger generation ("grandmother told me"), the same among those of one generation.
    /// </summary>
    public int DepthPassed(Inhabitant teller, Inhabitant listener, Belief belief)
    {
        ArgumentNullException.ThrowIfNull(teller);
        ArgumentNullException.ThrowIfNull(listener);
        return GenerationOf is { } generation && generation(listener.Id) > generation(teller.Id) ? belief.Depth + 1 : belief.Depth;
    }

    /// <summary>A1391 PR5: an action towards another inhabitant was carried out (speaker, listener, action) - e.g. a naming.</summary>
    public event Action<World, Inhabitant, Inhabitant, string>? SpokenDone;

    /// <summary>A1392 PR4 (R14): the routine's factor for an action of an inhabitant at a tick while it is careful after a pain (set by the host); null = 1.</summary>
    public Func<string, string, long, double>? CarefulFactor { get; set; }

    /// <summary>A1392 PR2: whether a thing is a body or a grave - the routine never takes one as a target; set by the host.</summary>
    public Func<WorldObject, bool>? IsRemains { get; set; }

    /// <summary>
    /// A3261 (GWTL #56512): whether one knows that another died (LifeEndSystem.KnowsDeath, A3251); set by the host. A search for company
    /// skips the spot where it last saw a dead one only once it knows of the death - before, it goes there and finds nobody (or the grave).
    /// </summary>
    public Func<string, string, bool>? KnowsDeath { get; set; }

    /// <summary>Routes on the island map (B2 R10); null on worlds without a map, where walking is straight.</summary>
    public Map.IRouteFinder? Routes { get; init; }

    /// <summary>
    /// A1498 (B2828): the nearest dry ground to a position within a distance - the position itself when it is dry, null when
    /// there is none (or no map); set by the host from the map.
    /// </summary>
    public Func<Position, double, Position?>? DryGroundNear { get; set; }

    /// <summary>A3231: whether a thing warms now - a fire that burns, not one gone out or only embers; set by the host (fire).</summary>
    public Func<WorldObject, bool>? WarmsNow { get; set; }

    /// <summary>A3231: the places an inhabitant remembers how it felt at (body felt_places, nearest first); set by the host.</summary>
    public Func<Inhabitant, IReadOnlyList<(string Felt, Position At, long Tick)>>? FeltPlacesOf { get; set; }

    /// <summary>
    /// A1390 PR4 (B9 R1, R9): whether the inhabitant's life phase allows an action (the aging data) - the routine keeps to it as
    /// the decider's options do (a baby only sleeps and rests). Null: everything.
    /// </summary>
    public Func<Inhabitant, string, bool>? PhaseAllows { get; set; }

    /// <summary>A3220 (GWTL #55393): whether an inhabitant's life phase takes knowledge from words (aging data); null = every phase does.</summary>
    public Func<Inhabitant, bool>? LearnsFromWords { get; set; }

    /// <summary>A3220 (B2543): the signs inhabitants show per life phase (aging data); null = nobody shows any. Set by the host.</summary>
    public SignRules? Signs { get; set; }

    /// <summary>A3220: the signs one sees of an inhabitant now, awake or asleep; empty when there is nothing to see.</summary>
    public IReadOnlyList<string> SignsOf(Inhabitant other) => Signs?.Shown(other, IsAsleep(other)) ?? [];

    /// <summary>A3220: what one sees of another's need by its signs; null when it shows no signs (its phase has none).</summary>
    public double? NeedAsSeen(Inhabitant other, string need) => Signs?.Reading(other, need, IsAsleep(other));

    /// <summary>
    /// A3220 (GWTL #55405): whether an action may be offered towards someone asleep - one that shows a sign the action would help
    /// with (the action's asleep_below, read by the sign). Never for one whose phase shows no signs: then nobody could know.
    /// </summary>
    public bool CallsInSleep(string action, Inhabitant other) =>
        Signs is { } signs && signs.Shows(other) && IsAsleep(other) && _actions.ToSleeper(action, other.Needs, need => NeedAsSeen(other, need));

    /// <summary>A3220: whether what another passes on in words (warn, show, teach) can reach this inhabitant (its life phase).</summary>
    public bool ListensToWords(Inhabitant listener) => LearnsFromWords?.Invoke(listener) != false;

    /// <summary>
    /// How far the inhabitants see right now (B2594: the weather lowers it; B5 adds the light); full sight
    /// when the host sets none. Every system that asks what an inhabitant perceives reads it here.
    /// </summary>
    public Sight Sight { get; init; } = Sight.Clear;

    /// <summary>
    /// The perception radius right now in metres: the data's <c>perception_radius_m</c> as far as
    /// <see cref="Sight"/> lets the inhabitants see.
    /// </summary>
    public double SightRadiusM => Sight.Metres(_brain.Weights.PerceptionRadiusM);

    /// <summary>A1689 (B5 R33): how far an inhabitant sees from where it stands right now (the light near it counts).</summary>
    public double SightRadiusMAt(Position at) => Sight.MetresAt(_brain.Weights.PerceptionRadiusM, at);

    /// <summary>
    /// What an inhabitant can aim at right now (B2594), the one answer for the routine's goals and for the
    /// check whether it sees anything that helps: every thing it sees (within <see cref="SightRadiusM"/>)
    /// and, while the sight is shorter than the radius of the data, every thing it remembers (place memory,
    /// #142) within that usual radius. So the weather hides what the inhabitant does not know, and nobody
    /// goes thirsty in the fog next to the water it knows. Seen things first, in the order of the objects,
    /// then remembered ones in the order of their ids; whether a thing can be walked to is the caller's question.
    /// <para>
    /// A remembered place counts only while its thing still stands there. That is a small piece of the
    /// world's truth in the routine: in the fog the inhabitant cannot see that the thing is gone. It is
    /// chosen on purpose, so nobody walks to nothing; B5 "last seen" (D634 R35) must pick this up and let
    /// the inhabitant find out for itself.
    /// </para>
    /// </summary>
    public List<WorldObject> InAim(Inhabitant inhabitant)
    {
        var aim = new List<WorldObject>();
        AddInAim(inhabitant, aim);
        return aim;
    }

    /// <summary>As <see cref="InAim"/>, added to a list of the caller.</summary>
    private void AddInAim(Inhabitant inhabitant, List<WorldObject> aim)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        var radius = _brain.Weights.PerceptionRadiusM;
        var sight = Sight.MetresAt(radius, inhabitant.Position);
        _objects.Within(inhabitant.Position, sight, aim);

        // A3146: what is in its own container is at hand (water scooped for later, berries carried along).
        foreach (var id in inhabitant.Carried)
        {
            if (_objects.TryGet(id, out var inside))
            {
                aim.Add(inside);
            }
        }
        if (sight < radius)
        {
            foreach (var (objectId, place) in inhabitant.Places)
            {
                var distance = DistanceSquared(inhabitant.Position, place.Position);
                if (distance > sight * sight && distance <= radius * radius
                    && _objects.TryGet(objectId, out var known) && known.TypeId == place.TypeId && known.Position == place.Position)
                {
                    aim.Add(known);
                }
            }
        }
    }

    /// <summary>
    /// Where the land an inhabitant has not seen yet begins (B2-6 R14, set by the host on worlds with an
    /// island); null from it = nothing left to explore on foot. Without it no action happens at the frontier.
    /// </summary>
    public Func<Inhabitant, Position?>? FrontierOf { get; set; }

    /// <summary>Whether an action without a target happens at the frontier (destination <c>frontier</c> of the data).</summary>
    public bool AtFrontier(string action) => _actions.Timing(action).Frontier;

    /// <summary>Knowledge with its source and trust (B4a R3/R4/R7); without it learning works as in B1.</summary>
    public KnowledgeSettings? Knowledge { get; init; }

    /// <summary>Event kinds from the vocabulary; reporting another kind is a data error (empty = no check).</summary>
    public IReadOnlySet<string> EventKinds { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// Whether a question of an inhabitant about a type is out with the AI right now (W1595, A1551); set by the
    /// decisions system. While it is out the routine leaves the listed actions on that type alone; a question
    /// that only waits (held back, for the night, for its next try) keeps nothing back.
    /// </summary>
    public Func<string, string, bool>? QuestionOpen { get; set; }

    /// <summary>
    /// The inhabitants' name of an invented type as far as one inhabitant knows it (set by the host once the
    /// invention system exists); null from it = it knows no name for that type.
    /// </summary>
    public Func<Inhabitant, string, LocalizedName?>? InventionNameKnownTo { get; set; }

    /// <summary>
    /// What an inhabitant calls the subject of a remembered event, by its own knowledge only (GW2 #227):
    /// another inhabitant's own name once it has learned it (W1698), the name of an invention it knows;
    /// null when it knows none and for things the data name. Asked when a request or job is built, so a
    /// name learned after the event is there; never a truth the inhabitant does not know.
    /// </summary>
    public LocalizedName? LabelOf(Inhabitant inhabitant, MemoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.AboutId is not { } id)
        {
            return null;
        }

        if (entry.AboutKind == AboutInhabitant)
        {
            return inhabitant.KnownNames.Contains(id) && _inhabitants.TryGetValue(id, out var other) && other.Name is { } name
                ? new LocalizedName { De = name, En = name }
                : null;
        }

        return entry.AboutKind == AboutType ? TypeLabelOf(inhabitant, id) : null;
    }

    /// <summary>Whether the inhabitant is no longer sure of a belief (fading knowledge, D1017 G1); null = always sure.</summary>
    public Func<Inhabitant, string, string, bool>? UnsureOf { get; set; }

    /// <summary>
    /// What an inhabitant calls a kind of thing, by its own knowledge only: the inhabitants' name of an
    /// invented type it knows (<see cref="InventionNameKnownTo"/>: its inventor, or whoever believes anything
    /// about the type); null when it knows nothing of it and for things the data name. The one rule for
    /// every place a request or job names a type as an inhabitant sees it (memory, knowledge, perception),
    /// so the AI never has to read a runtime type id; never a truth the inhabitant does not know.
    /// </summary>
    public LocalizedName? TypeLabelOf(Inhabitant inhabitant, string typeId)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        ArgumentNullException.ThrowIfNull(typeId);
        return InventionNameKnownTo?.Invoke(inhabitant, typeId);
    }

    /// <summary>Event: an inhabitant now knows or believes something new (B4a R3).</summary>
    public const string KnowledgeGained = "knowledge_gained";

    /// <summary>Event: an inhabitant now knows another's own name (W1698); target = whose name.</summary>
    public const string NameLearned = "name_learned";

    /// <summary>Detail of a cancelled action whose destination cannot be reached on foot.</summary>
    public const string Unreachable = "unreachable";

    /// <summary>Detail of a cancelled action whose route search ran out of its budget.</summary>
    public const string NoRouteInBudget = "no_route_in_budget";

    /// <summary>
    /// Detail of a cancelled action towards an inhabitant who is asleep (B2466: nobody addresses a sleeper).
    /// Until D715 (W1743, A1509) the rule is the same for every action aimed at an inhabitant, a warning
    /// included: which actions count as addressing somebody, and whether one of them (a warning) may wake
    /// the other, becomes data with the per-action flag decided there.
    /// </summary>
    public const string ListenerAsleep = "listener_asleep";

    /// <summary>Detail of a cancelled action towards an inhabitant who was no longer where the actor last saw them.</summary>
    public const string ListenerOutOfSight = "listener_out_of_sight";

    /// <summary>
    /// Detail of a cancelled walk whose next step would end on ground nobody can walk on although the way
    /// was just searched anew (a safety net: such a walk would otherwise search again every tick).
    /// </summary>
    public const string NoWalkableStep = "no_walkable_step";

    /// <summary>Detail of a cancelled action whose partner thing is gone or out of reach of its target (combine, B2687).</summary>
    public const string PartnerGone = "partner_gone";

    /// <summary>
    /// A3273: detail of <see cref="ActionCancelled"/> - the thing it went to fetch is not where it knew it (gone, taken, moved):
    /// the place is forgotten, the try it was for is dropped.
    /// </summary>
    public const string NotWhereKnown = "not_where_known";

    /// <summary>A3219: a child in somebody's arms wants something out of its reach - it does not walk there.</summary>
    public const string HeldInArms = "held_in_arms";

    /// <summary>A3273: detail of <see cref="ActionCancelled"/> for the try whose partner did not end up in the hand.</summary>
    public const string NotFetched = "not_fetched";

    /// <summary>Event: something came of using things together (combine, B2687); target = the new thing, detail = the rule.</summary>
    public const string Combined = "combined";

    /// <summary>Value ranges for the appearance of new inhabitants (null = no appearance, tests).</summary>
    public LookAppearance? Looks { get; init; }

    /// <summary>Looks up an inhabitant.</summary>
    public Inhabitant Get(string id) => _inhabitants[id];

    /// <summary>The inhabitant with this id, if it lives here (A1376: a helper may have gone).</summary>
    public bool TryGet(string id, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Inhabitant? inhabitant) => _inhabitants.TryGetValue(id, out inhabitant);

    /// <summary>
    /// The one resolver for targets of activities and decider options (review GW3 #118): another
    /// inhabitant first, then an object; null when it no longer exists. Inhabitant and object ids never collide.
    /// </summary>
    public ActivityTarget? ResolveTarget(string targetId)
    {
        ArgumentNullException.ThrowIfNull(targetId);
        if (_inhabitants.TryGetValue(targetId, out var other))
        {
            return new ActivityTarget(other, null);
        }

        if (_objects.TryGet(targetId, out var obj))
        {
            return new ActivityTarget(null, obj);
        }

        // A2806: a single animal while it is here and calm - one moving away is no target (nobody chases an animal).
        return CreatureAt?.Invoke(targetId) is { Fleeing: false } animal ? new ActivityTarget(null, null, animal.At, animal.Species) : null;
    }

    /// <summary>
    /// A2806: an inhabitant finished an action at an animal (action, inhabitant id, animal id, holds a property) - the
    /// object type the animal gave, or null. Set by the host (the creature system: trust, products).
    /// </summary>
    public Func<string, string, string, Func<string, bool>, string?>? AnimalActed { get; set; }

    /// <summary>A2806: where a single animal is (species, moving away) by its id, or null when it is gone - set by the host.</summary>
    public Func<string, (Position At, string Species, bool Fleeing)?>? CreatureAt { get; set; }

    /// <summary>
    /// A2806: whether the inhabitant holds a thing with this TRUE property (feed: something edible) - the world's truth,
    /// as for every effect; what it believes is for the decider to weigh.
    /// </summary>
    public bool HoldsWith(Inhabitant inhabitant, string property)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        return inhabitant.Held is { } held && _objects.TryGet(held, out var thing) && _objects.Catalog.HasProperty(thing.TypeId, property);
    }

    /// <summary>
    /// AK1a, A3146: whether the holding action may take this thing now - with a free hand any thing nobody holds; with a container
    /// in the hand a small thing nobody holds (or a portion at a source it scoops at) while the container has room. Whether it
    /// really goes into the hand is still the effect rules' (portable): this is only about the hand.
    /// </summary>
    public bool MayTake(Inhabitant inhabitant, WorldObject target)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        ArgumentNullException.ThrowIfNull(target);
        if (_objects.HeldBy(target.Id) is not null)
        {
            return false;
        }

        if (inhabitant.Held is null)
        {
            // A3315: water out of a standing container only into another container, not into the bare hand.
            return target.In is null || Containers?.Flows(target.TypeId) != true;
        }

        if (_objects.InsideOf(target.Id).Count > 0)
        {
            return false; // A3315: a container with things in it only into a free hand, as when it is handed on (GiveRefusal)
        }

        return Containers is { } rules && _objects.TryGet(inhabitant.Held, out var container) && rules.IsContainer(container.TypeId)
            && (rules.PortionFrom(target.TypeId, container.TypeId) is { } portion
                ? ScoopAmount(rules, inhabitant, container, portion) != 0
                : rules.Fits(container.TypeId, Inside(inhabitant), target));
    }

    // A3146: what is in the container an inhabitant holds.
    private List<WorldObject> Inside(Inhabitant inhabitant)
    {
        var inside = new List<WorldObject>();
        foreach (var id in inhabitant.Carried)
        {
            if (_objects.TryGet(id, out var thing))
            {
                inside.Add(thing);
            }
        }

        return inside;
    }

    /// <summary>A3232: how many millilitres of a portion type the inhabitant can still carry (its strength against its load); null = no limit known (set by the host).</summary>
    public Func<Inhabitant, string, int?>? CarriesMl { get; set; }

    // A3232 (GWTL #54711 (2)): what goes in now, at most what the inhabitant can carry; null = one whole portion as before, 0 = nothing.
    private int? ScoopAmount(ContainerRules rules, Inhabitant inhabitant, WorldObject container, string portion) =>
        rules.ScoopMl(container.TypeId, Inside(inhabitant), portion) is { } room
            ? CarriesMl?.Invoke(inhabitant, portion) is { } most ? Math.Clamp(room, 0, Math.Max(0, most)) : room
            : null;

    /// <summary>
    /// A3269 (GWTL #55984): whether the inhabitant would try the holding action on this thing now - as <see cref="MayTake"/>, but by
    /// what it believes about the thing in its hand: only what it takes for a container, and that also when it is wrong - or what
    /// it sees to be one (<see cref="SeesOn"/>, GWTL #57064), unless it has found out otherwise. What comes of the try is the
    /// truth's (<see cref="MayTake"/>). A3354: at a source not with a container it has found out to let the water through.
    /// </summary>
    public bool WouldTake(Inhabitant inhabitant, WorldObject target)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        ArgumentNullException.ThrowIfNull(target);
        if (inhabitant.Held is null || _objects.HeldBy(target.Id) is not null || Containers is not { } rules || !_objects.TryGet(inhabitant.Held, out var holding))
        {
            return MayTake(inhabitant, target);
        }

        if (rules.IsSource(target.TypeId) && FoundOutToLeak(inhabitant, holding.TypeId, rules))
        {
            return false;
        }

        var takenForOne = inhabitant.Beliefs.TryGet(holding.TypeId, rules.Property, out var belief)
            && (belief.Value || belief.Source == KnowledgeSources.Experienced) ? belief.Value : SeesOn(holding.TypeId, rules.Property);
        return takenForOne
            && (rules.IsContainer(holding.TypeId) ? MayTake(inhabitant, target) : rules.IsSource(target.TypeId) || rules.Small(target.TypeId));
    }

    /// <summary>
    /// A3365 (GWTL #59006): whether the holding action would take this thing now only because of what is in the hand - water at a source or in
    /// a standing container never goes into a bare hand; everything else it could take with an empty one. By its own belief, as <see cref="WouldTake"/>.
    /// </summary>
    public bool WouldTakeOnlyWithHeld(Inhabitant inhabitant, WorldObject target)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        ArgumentNullException.ThrowIfNull(target);
        return inhabitant.Held is not null && Containers is { } rules
            && (rules.IsSource(target.TypeId) || (target.In is not null && rules.Flows(target.TypeId)))
            && WouldTake(inhabitant, target);
    }

    /// <summary>
    /// Whether a thing in the hand shows this property at a glance (the looking data's visible properties, as A1713): only that it
    /// has it. What it lacks is not said and nothing is written down, so the silence tells nobody anything.
    /// </summary>
    private bool SeesOn(string typeId, string property) =>
        Knowledge?.Looking?.VisibleProperties.Contains(property) == true && _objects.Catalog.HasProperty(typeId, property);

    // A3354: whether it knows by its own try that a container of this type lets the water through.
    private static bool FoundOutToLeak(Inhabitant inhabitant, string typeId, ContainerRules rules) =>
        inhabitant.Beliefs.TryGet(typeId, rules.ScoopProperty, out var keeps) && !keeps.Value && keeps.Source == KnowledgeSources.Experienced;

    private static bool Believes(Inhabitant inhabitant, string typeId, string property) =>
        inhabitant.Beliefs.TryGet(typeId, property, out var belief) && belief.Value;

    /// <summary>
    /// A3148: why a giving action cannot hand <paramref name="thingId"/> from <paramref name="giver"/> to <paramref name="receiver"/> now, or
    /// null when it can - the thing in the giver's hand (or held container), the receiver awake and of a life stage of the data, with a
    /// free hand or room for it in the container it holds (a container with things in it only into a free hand). Reach is the walk's.
    /// </summary>
    public string? GiveRefusal(string action, Inhabitant giver, Inhabitant receiver, string thingId)
    {
        ArgumentNullException.ThrowIfNull(giver);
        ArgumentNullException.ThrowIfNull(receiver);
        if (giver.Id == receiver.Id || !(giver.Held == thingId || giver.Carried.Contains(thingId)) || !_objects.TryGet(thingId, out var thing))
        {
            return NotInHand;
        }

        if (IsAsleep(receiver))
        {
            return ReceiverAsleep;
        }

        if (receiver.LifeStage is { } stage && _actions.Timing(action).GiveStages is { } stages && !stages.Contains(stage, StringComparer.Ordinal))
        {
            return ReceiverStage;
        }

        if (receiver.Held is null)
        {
            return null;
        }

        var full = giver.Held == thingId && giver.Carried.Count > 0;
        return !full && Containers is { } rules && _objects.TryGet(receiver.Held, out var container) && rules.IsContainer(container.TypeId)
            && rules.Fits(container.TypeId, Inside(receiver), thing) && !rules.IsSource(thing.TypeId) ? null : HandsFull;
    }

    // A3156: a routine option of a giving action only with its thing and while the core's check lets it through (as the decider's).
    private bool Handable(Inhabitant inhabitant, in Candidate o) =>
        !_actions.Timing(o.Action).Gives
        || (o.Partner is { } thing && o.TargetId is { } to && _inhabitants.TryGetValue(to, out var receiver) && GiveRefusal(o.Action, inhabitant, receiver, thing) is null);

    // A3148: the thing goes from the giver's hand (or held container, with what is in it when it is the container) to the receiver's
    // free hand or into the container it holds; checked before with GiveRefusal.
    private void Hand(World world, Inhabitant giver, Inhabitant receiver, string action, string thingId)
    {
        List<string> along = [];
        if (giver.Held == thingId)
        {
            giver.Held = null;
            along.AddRange(giver.Carried);
            giver.Carried.Clear();
        }
        else
        {
            giver.Carried.Remove(thingId);
        }

        if (receiver.Held is null)
        {
            receiver.Held = thingId;
            receiver.Carried.AddRange(along);
        }
        else
        {
            receiver.Carried.Add(thingId);
        }

        foreach (var id in along.Prepend(thingId))
        {
            _objects.SetHeld(id, receiver.Id);
            _objects.Move(id, receiver.Position);
        }

        _objects.TryGet(thingId, out var thing);
        Report(new WorldEvent(Given, world.Tick, giver.Id, action, receiver.Id) { Detail = thingId, TargetType = thing?.TypeId });
    }

    /// <summary>A3146: whether the putting-down action may take this thing - the held one, or one in the held container.</summary>
    public static bool MayPutDown(Inhabitant inhabitant, string targetId)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        return inhabitant.Held == targetId || inhabitant.Carried.Contains(targetId);
    }

    /// <summary>
    /// A3146: the portion the holding action scoops at this source with the held container now, or null - none when the source lacks
    /// one of the portion's properties right now (a spring that ran dry has no water to scoop).
    /// </summary>
    private string? ScoopAt(World world, Inhabitant inhabitant, string action, WorldObject source)
    {
        if (Containers is not { } rules || !_actions.Timing(action).Holds || inhabitant.Held is not { } held
            || !_objects.TryGet(held, out var container) || !rules.IsContainer(container.TypeId)
            || rules.PortionFrom(source.TypeId, container.TypeId) is not { } portion || ScoopAmount(rules, inhabitant, container, portion) == 0)
        {
            return null;
        }

        return Gives(world, source, portion) ? portion : null;
    }

    // A3146: whether the source has its portion now (it lacks none of the properties the two share).
    private bool Gives(World world, WorldObject source, string portion)
    {
        var shared = _objects.Catalog.TrueProperties(portion).Where(p => _objects.Catalog.HasProperty(source.TypeId, p));
        return Lacks is not { } lacks || !shared.Any(p => lacks(world, source, p));
    }

    // A3146: puts down what is in the held container at the inhabitant's feet, each thing reported.
    private void PutDownContents(World world, Inhabitant inhabitant, string action)
    {
        foreach (var id in inhabitant.Carried.ToList())
        {
            _objects.SetHeld(id, null);
            _objects.Move(id, inhabitant.Position);
            if (_objects.TryGet(id, out var thing) && !SeepsAway(world, inhabitant, action, thing))
            {
                Report(new WorldEvent(Dropped, world.Tick, inhabitant.Id, action, id) { TargetType = thing.TypeId });
            }
        }

        inhabitant.Carried.Clear();
    }

    /// <summary>
    /// A3315 (GWTL #57877/#58384): water that is put down without a container seeps away - pouring out is putting down the water, not the
    /// container. Only with the data's contents_stay; before, it lay there as a thing.
    /// </summary>
    private bool SeepsAway(World world, Inhabitant? inhabitant, string? action, WorldObject thing)
    {
        if (!SeepsWhenPutDown(thing))
        {
            return false;
        }

        Report(new WorldEvent(Seeped, world.Tick, inhabitant?.Id ?? string.Empty, action, thing.Id) { TargetType = thing.TypeId });
        _objects.Remove(thing.Id);
        return true;
    }

    /// <summary>A3315: whether this thing seeps away when it is put down without a container - the request says it, the hand does it.</summary>
    public bool SeepsWhenPutDown(WorldObject thing)
    {
        ArgumentNullException.ThrowIfNull(thing);
        return Containers is { ContentsStay: true } rules && rules.Flows(thing.TypeId);
    }

    // A3315: what lost its container since the last step (it burnt, fell apart, was put on): water seeps away, things lie where it stood.
    private void FindPlaces(World world)
    {
        if (_objects.OutOfPlace.Count == 0)
        {
            return;
        }

        foreach (var id in _objects.OutOfPlace.ToList())
        {
            if (_objects.TryGet(id, out var thing) && !SeepsAway(world, null, null, thing))
            {
                _objects.PutIn(id, null);
            }
        }
    }

    /// <summary>
    /// The gait the inhabitant walks in (gait id of content/behaviour/gaits.json), or null when it is not on
    /// its way (no activity, or the action has started). Derived from the state, so it is not saved or hashed.
    /// </summary>
    public string? GaitOf(Inhabitant inhabitant)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        return inhabitant.Activity is { RemainingTicks: null } activity ? _gaits.GaitFor(inhabitant, activity.Action) : null;
    }

    /// <summary>
    /// A1795 (Marcel W2242): whether the inhabitant stepped back this tick to give way on a narrow path (W1726). The
    /// figure keeps facing the way it goes only then; any other walk backwards turns it round. A view of this tick,
    /// not state: not saved, not hashed.
    /// </summary>
    public bool GaveWay(Inhabitant inhabitant)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        return _gaveWay.Contains(inhabitant.Id);
    }

    /// <summary>Step part (<see cref="IStepProbe"/>): being together, first meetings and bonds of the tick.</summary>
    public const string PartMeeting = "inhabitants/meeting";

    /// <summary>Step part: needs, the air, moods and the will to live of every inhabitant.</summary>
    public const string PartState = "inhabitants/state";

    /// <summary>Step part: what every inhabitant does (without the two parts inside it).</summary>
    public const string PartAct = "inhabitants/act";

    /// <summary>Step part: the routine choosing the next action (inside <see cref="PartAct"/>).</summary>
    public const string PartChoose = "inhabitants/choose";

    /// <summary>Step part: walking, with the route searches (inside <see cref="PartAct"/>).</summary>
    public const string PartWalk = "inhabitants/walk";

    /// <summary>Step part: searching a route on the map (inside the walk).</summary>
    public const string PartRoute = "inhabitants/route";

    /// <summary>Step part: keeping clear of each other after a move (personal space).</summary>
    public const string PartSpacing = "inhabitants/spacing";

    /// <inheritdoc/>
    public void Advance(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        var probe = world.Probe;
        FindPlaces(world);
        HabitsMissed(world); // A1391 PR4 (B9 R12): a time of day that ended - habits of it that were not kept
        probe?.Enter(PartMeeting);
        if (_xs.Length < _ordered.Count)
        {
            _xs = new double[_ordered.Count];
            _zs = new double[_ordered.Count];
        }

        _gaveWay.Clear();
        for (var i = 0; i < _ordered.Count; i++)
        {
            var at = _ordered[i].Position;
            _ordered[i].StartOfTick = at;
            _xs[i] = at.X;
            _zs[i] = at.Z;
        }

        if (InArms is { } inArms)
        {
            _onTheGround.Clear();
            foreach (var inhabitant in _ordered)
            {
                if (!inArms(inhabitant.Id))
                {
                    _onTheGround.Add(inhabitant);
                }
            }
        }

        ReleaseHeldThoughts(world);
        var together = Together();
        Meet(world);
        SeeEachOther(world);
        NoteNear(world);
        Bond();
        WakeByCrying(world); // A3324
        probe?.Leave(PartMeeting);
        foreach (var inhabitant in _ordered)
        {
            probe?.Enter(PartState);
            FadeImprints(world, inhabitant);

            // B5 R5/R6: how warm it feels now, for this tick's need rates and pace (derived from the state, no lag);
            // the felt temperature is computed once for the level and the warmth need (review GW3 #435).
            _keepFelt = true;
            _feltOnce = null;
            _levelNow = (inhabitant.Id, ComfortLevelOf(world, inhabitant));
            DecayNeeds(world, inhabitant);
            FeelTheAir(world, inhabitant);
            _keepFelt = false;
            _feltOnce = null;
            if (together.Contains(inhabitant.Id))
            {
                FillTogether(inhabitant, _model.Togetherness!);
            }

            UpdateMoods(inhabitant);
            UpdateWillToLive(inhabitant);
            probe?.Leave(PartState);
            if (Aboard?.Invoke(inhabitant.Id) == true)
            {
                // A1393 PR2b: one on the water feels its needs, but does nothing else; the crossing moves it.
                continue;
            }

            var before = inhabitant.Position;
            var planned = inhabitant.Activity;
            probe?.Enter(PartAct);
            Act(world, inhabitant);
            probe?.Leave(PartAct);
            if (inhabitant.Position != before)
            {
                probe?.Enter(PartSpacing);
                var walked = inhabitant.Position;
                var squeezes = StuckFor(world, planned, Space?.SqueezeAfterMinutes);

                // A3293: while it squeezes past somebody, keeping apart does not put it back.
                var passing = KeepClearOnTheWay(inhabitant, before, squeezes, StuckFor(world, planned, Space?.SqueezeAnywayAfterMinutes)) || (squeezes && Touches(inhabitant, before, Space!.MinSeparationM));
                if (!InReachOfStartedTarget(inhabitant))
                {
                    // W1936: arrived and begun - the way is not shortened short of the thing.
                    inhabitant.Position = walked;
                }
                if (inhabitant.Position != walked && inhabitant.Activity is { Route: not null } activity
                    && planned is not null && planned.Action == activity.Action && planned.TargetId == activity.TargetId)
                {
                    // Shortened on a route: the waypoints it did not reach stay ahead (no corner cut over blocked cells).
                    inhabitant.Activity = activity with { Route = planned.Route };
                }

                // Arrived, it makes room again: nobody lies down or works in somebody else.
                if (!passing || !Walking(inhabitant))
                {
                    Separate(inhabitant);
                }

                probe?.Leave(PartSpacing);
            }

            GiveUpStuckWalk(world, inhabitant, planned, before);
        }

        // AK1a, K4: what an inhabitant holds or wears goes where it goes (the hand's height and the body are the look's).
        foreach (var holder in _ordered)
        {
            if (holder.Held is { } held && !_objects.Move(held, holder.Position))
            {
                holder.Held = null;
            }

            // A3146: what is in the held container goes along with it.
            if (holder.Carried.Count > 0)
            {
                holder.Carried.RemoveAll(thing => !_objects.Move(thing, holder.Position));
            }

            if (holder.Worn is { } worn && !_objects.Move(worn, holder.Position))
            {
                holder.Worn = null;
            }
        }
    }

    /// <summary>
    /// W1695 (walking through each other): the game shows a move as a straight walk over the tick, both
    /// inhabitants at once. A move that would come closer than the minimum separation to another on the way
    /// (the other standing, or walking its own straight move of this tick) is shortened to the longest part
    /// that stays clear; if hardly anything is left, the walker steps aside (right, else left) when that is
    /// clear. Where there is no room aside (a path one cell wide, W1726 seed 2), the walker gives way to a
    /// walking inhabitant with the lower id that blocks it: it steps back its move, so the other walks on
    /// and both can pass where the way is wider; otherwise it waits. Pairs already closer at the start of
    /// the tick are left to the separation. Deterministic: fixed bisection, id order, no random draw.
    /// <para>
    /// A3293: whoever stands awake where there is no room to pass steps aside (<see cref="MakeWay"/>); a walk stuck for the
    /// data's squeeze_after_minutes squeezes past those who do not (asleep, too small, no room) at a slower step - a child
    /// asleep before a niche kept the one inside from food and water for days.
    /// </para>
    /// </summary>
    /// <returns>Whether it squeezed past somebody.</returns>
    private bool KeepClearOnTheWay(Inhabitant mover, Position from, bool squeezes, bool anyway)
    {
        if (Space is not { } space || space.MinSeparationM <= 0 || PathClear(mover, from, mover.Position))
        {
            return false;
        }

        var to = mover.Position;
        var (dx, dz) = (to.X - from.X, to.Z - from.Z);
        if (anyway && SqueezePast(mover, from, to))
        {
            // Stepping aside has not got it past for long enough.
            return true;
        }

        var (low, high) = (0.0, 1.0);
        for (var i = 0; i < 16; i++)
        {
            var mid = (low + high) / 2;
            (low, high) = PathClear(mover, from, new Position(from.X + (dx * mid), from.Z + (dz * mid))) ? (mid, high) : (low, mid);
        }

        var length = Math.Sqrt((dx * dx) + (dz * dz));
        var part = new Position(from.X + (dx * low), from.Z + (dz * low));

        // A part of a route that cut a corner may end on a blocked cell: then it waits where it was.
        part = Walkable(from, part) ? part : from;
        if ((low * length >= space.YieldOffsetM / 2 && part != from) || length < 1e-9)
        {
            mover.Position = part;
            return false;
        }

        // Blocked straight ahead: a step aside, right first (as when meeting head-on), lets it pass next tick.
        var (rx, rz) = (-dz / length * space.YieldOffsetM, dx / length * space.YieldOffsetM);
        foreach (var aside in new[] { new Position(from.X + rx, from.Z + rz), new Position(from.X - rx, from.Z - rz) })
        {
            if (Walkable(from, aside) && PathClear(mover, from, aside))
            {
                mover.Position = aside;
                return false;
            }
        }

        // No room aside, and stuck for long enough: past the one standing or lying there, at a slower step.
        if (squeezes && SqueezePast(mover, from, to))
        {
            return true;
        }

        // No room aside: give way to a walker with the lower id in the way (never to one standing still,
        // which would only send it back and forth).
        var back = new Position(from.X - dx, from.Z - dz);
        if (OnTheGround.Any(other => !ReferenceEquals(other, mover) && string.CompareOrdinal(other.Id, mover.Id) < 0 && Walking(other) && !Clear(mover, other, from, to))
            && Walkable(from, back) && PathClear(mover, from, back))
        {
            mover.Position = back;
            _gaveWay.Add(mover.Id);
            return false;
        }

        mover.Position = part;
        MakeWay(mover, from, to);
        return false;
    }

    /// <summary>
    /// A3293: where one lies down that stands closer to somebody resting than the minimum separation - the nearest free spot on dry
    /// ground within the data's dry_ground_within_m. Null when it has room where it is, and when there is none anywhere near (then
    /// it lies down where it is: no search tick after tick).
    /// </summary>
    private Position? RoomToLie(Inhabitant inhabitant)
    {
        if (Space is not { MinSeparationM: > 0 and var apart } || _model.Togetherness?.DryGroundWithinM is not { } within || !Touches(inhabitant, inhabitant.Position, apart))
        {
            return null;
        }

        var from = inhabitant.Position;
        bool Free(Position spot) =>
            Walkable(from, spot) && Routes?.Clear(spot) != false && !OnTheGround.Any(o => !ReferenceEquals(o, inhabitant) && Distance(o.Position, spot) < apart)
            && (DryGroundNear?.Invoke(spot, within) is not { } dry || dry == spot);
        var c = Math.Sqrt(0.5);
        (double X, double Z)[] directions = [(1, 0), (c, c), (0, 1), (-c, c), (-1, 0), (-c, -c), (0, -1), (c, -c)];
        for (var radius = apart / 2; radius <= within; radius += apart / 2)
        {
            foreach (var (x, z) in directions)
            {
                var spot = new Position(from.X + (radius * x), from.Z + (radius * z));
                if (Free(spot))
                {
                    return spot;
                }
            }
        }

        return null;
    }

    /// <summary>A3293: whether a walk has been stuck for these minutes of the data (the count of A1751); never for 0 or none.</summary>
    private bool StuckFor(World world, Activity? walk, int? minutes) =>
        minutes is > 0 and var wait && walk is { RemainingTicks: null, StallSinceTick: { } since } && world.Tick - since >= (long)wait * _ticksPerHour / 60;

    /// <summary>A3293: the step past those who stand or lie there, slower than usual; false when a walker is in the way.</summary>
    private bool SqueezePast(Inhabitant mover, Position from, Position to)
    {
        if (!PathClear(mover, from, to, squeezes: true))
        {
            return false;
        }

        var pace = Space!.SqueezePace ?? 1.0;
        var slower = new Position(from.X + ((to.X - from.X) * pace), from.Z + ((to.Z - from.Z) * pace));
        mover.Position = Walkable(from, slower) ? slower : to;
        return true;
    }

    /// <summary>
    /// A3293: the ones standing awake in the way of a walker that has no room to pass step to the nearest free spot beside its
    /// line (right of it first), so it passes from the next tick on. Whoever sleeps, is too small to walk (its life phase does
    /// not allow the data's step_aside_action) or would leave the reach of the thing it is busy with stays. No random draw.
    /// </summary>
    private void MakeWay(Inhabitant walker, Position from, Position to)
    {
        if (Space is not { StepAsideAction: { } step } space)
        {
            return;
        }

        var (dx, dz) = (to.X - from.X, to.Z - from.Z);
        var length = Math.Sqrt((dx * dx) + (dz * dz));
        var (ux, uz) = (dx / length, dz / length);
        var c = Math.Sqrt(0.5);
        (double X, double Z)[] directions =
        [
            (-uz, ux), (uz, -ux),
            ((ux - uz) * c, (uz + ux) * c), ((ux + uz) * c, (uz - ux) * c),
            ((-ux - uz) * c, (-uz + ux) * c), ((-ux + uz) * c, (-uz - ux) * c),
        ];
        foreach (var other in OnTheGround)
        {
            if (ReferenceEquals(other, walker) || Walking(other) || Clear(walker, other, from, to) || IsAsleep(other)
                || PhaseAllows?.Invoke(other, step) == false || Aboard?.Invoke(other.Id) == true)
            {
                continue;
            }

            var at = other.Position;
            foreach (var (x, z) in directions)
            {
                var spot = new Position(at.X + (x * space.MinSeparationM), at.Z + (z * space.MinSeparationM));
                if (!Walkable(at, spot) || ToSegment(spot, from, to) < space.MinSeparationM - 1e-9 || !PathClear(other, at, spot)
                    || (StartedTargetOf(other) is { } held && Distance(spot, held.Position) > held.Reach + 1e-9))
                {
                    continue;
                }

                other.Position = spot;
                break;
            }
        }
    }

    /// <summary>The distance of a point from the straight way between two others.</summary>
    private static double ToSegment(Position point, Position a, Position b)
    {
        var (dx, dz) = (b.X - a.X, b.Z - a.Z);
        var square = (dx * dx) + (dz * dz);
        var t = square < 1e-12 ? 0 : Math.Clamp((((point.X - a.X) * dx) + ((point.Z - a.Z) * dz)) / square, 0, 1);
        return Distance(point, new Position(a.X + (dx * t), a.Z + (dz * t)));
    }

    /// <summary>Detail of <see cref="ActionCancelled"/>: the walk came no closer for the data's minutes (A1751).</summary>
    public const string Blocked = "blocked";

    /// <summary>
    /// A1751 (D1159): a walk that has come no closer to its destination for the data's stall_minutes is given up, so the
    /// routine or the decider chooses anew. Four walkers jammed on a narrow way waited for each other seven days before:
    /// keeping apart left none of them a step, and nothing ended a walk that did not get on. Only while stuck is anything
    /// kept (the tick and the distance it stopped getting on at); getting stall_gain_m closer clears it.
    /// </summary>
    private void GiveUpStuckWalk(World world, Inhabitant inhabitant, Activity? planned, Position before)
    {
        if (Space is not { StallMinutes: > 0 } space || inhabitant.Activity is not { RemainingTicks: null } walk || planned is null
            || walk.Action != planned.Action || walk.TargetId != planned.TargetId)
        {
            return;
        }

        // Along the route where there is one (review GW1 #485): a detour round a lake or a cliff gets on although it
        // leads away from the destination for a while.
        // A route found or searched anew this tick changes the measure: the count starts afresh (the first ticks of a
        // walk on a map have no route yet, its route is longer than the straight line).
        if ((planned.Route is null) != (walk.Route is null) || (walk.Route?.Count ?? 0) > (planned.Route?.Count ?? 0))
        {
            if (walk.StallSinceTick is not null)
            {
                inhabitant.Activity = walk with { StallSinceTick = null, StallFromM = null };
            }

            return;
        }

        var now = RemainingM(inhabitant.Position, walk.Route, walk.Destination);
        var limit = (long)space.StallMinutes.Value * _ticksPerHour / 60;
        var gain = space.StallGainM ?? 0;
        if (walk.StallSinceTick is not { } since)
        {
            // A tick slower than the pace the data ask for (stall_gain_m over stall_minutes) starts the count; a
            // walk that gets on as usual keeps nothing.
            var was = RemainingM(before, planned.Route, walk.Destination);
            if (was - now < gain / Math.Max(1, limit) && now > 1e-9)
            {
                inhabitant.Activity = walk with { StallSinceTick = world.Tick, StallFromM = was };
            }

            return;
        }

        // A3293: one squeezing past somebody keeps on until it is clear of them - else keeping apart would put it back.
        var passing = StuckFor(world, walk, space.SqueezeAfterMinutes) && Touches(inhabitant, inhabitant.Position, space.MinSeparationM);
        if (now < (walk.StallFromM ?? now) - gain && !passing)
        {
            inhabitant.Activity = walk with { StallSinceTick = null, StallFromM = null };
            return;
        }

        // Nobody gives up in the middle of passing (on slow ground it takes longer), but not without end.
        if (world.Tick - since >= (passing ? 2 * limit : limit))
        {
            Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, walk.Action, walk.TargetId) { Detail = Blocked });
            inhabitant.Activity = null;
        }
    }

    /// <summary>
    /// A1751: the way still to go from a position - along the route's waypoints to the destination where there is a
    /// route, else straight.
    /// </summary>
    internal static double RemainingM(Position from, IReadOnlyList<Position>? route, Position destination)
    {
        if (route is not { Count: > 0 })
        {
            return Distance(from, destination);
        }

        var total = Distance(from, route[0]);
        for (var i = 1; i < route.Count; i++)
        {
            total += Distance(route[i - 1], route[i]);
        }

        return total + Distance(route[^1], destination);
    }

    /// <summary>Whether somebody who does not walk is closer to a spot of the inhabitant than the limit.</summary>
    private bool Touches(Inhabitant inhabitant, Position at, double limit) =>
        OnTheGround.Any(o => !ReferenceEquals(o, inhabitant) && !Walking(o) && Distance(o.Position, at) < limit - 1e-9);

    /// <summary>Whether the inhabitant is on its way somewhere (an action without a running duration and a destination elsewhere).</summary>
    private static bool Walking(Inhabitant inhabitant) =>
        inhabitant.Activity is { RemainingTicks: null } activity && Distance(inhabitant.Position, activity.Destination) > 1e-9;

    /// <summary>
    /// Whether a straight move of <paramref name="mover"/> from <paramref name="from"/> to <paramref name="to"/>
    /// over this tick stays at least the minimum separation from every other inhabitant moving straight from
    /// where it began the tick to where it is now (pairs closer already at the start do not count).
    /// </summary>
    private bool PathClear(Inhabitant mover, Position from, Position to, bool squeezes = false)
    {
        foreach (var other in OnTheGround)
        {
            if (!ReferenceEquals(other, mover) && !Clear(mover, other, from, to, squeezes))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether the straight move of <paramref name="mover"/> stays clear of <paramref name="other"/> (see <see cref="PathClear"/>).</summary>
    private bool Clear(Inhabitant mover, Inhabitant other, Position from, Position to, bool squeezes = false)
    {
        // A3293: a squeezing walker comes nearer to those who stand; to walkers it keeps its distance.
        var limit = (squeezes && !Walking(other) ? Space!.SqueezeSeparationM ?? Space.MinSeparationM : Space!.MinSeparationM) - 1e-9;
        if (limit <= 0)
        {
            return true;
        }

        var start = other.StartOfTick;

        // Relative position p + t·v for t in [0, 1]; its closest approach to zero.
        var (px, pz) = (from.X - start.X, from.Z - start.Z);
        var (vx, vz) = ((to.X - from.X) - (other.Position.X - start.X), (to.Z - from.Z) - (other.Position.Z - start.Z));
        if ((px * px) + (pz * pz) < limit * limit)
        {
            return true;
        }

        var vv = (vx * vx) + (vz * vz);
        var t = vv < 1e-12 ? 0 : Math.Clamp(-((px * vx) + (pz * vz)) / vv, 0, 1);
        var (cx, cz) = (px + (vx * t), pz + (vz * t));
        return (cx * cx) + (cz * cz) >= limit * limit;
    }

    /// <summary>
    /// Whom the inhabitant turns its whole body to (B2528, W1691), or null. One action owns legs and body
    /// (TL #20001): the actor of a running action aimed at another inhabitant faces its listener; the listener
    /// faces the first such actor (id order) only when it has no action of its own or one the data lets turn
    /// (spacing.listener_turns_during). Nobody turns while walking. Derived from the state, never stored.
    /// </summary>
    public string? FacingOf(Inhabitant inhabitant)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        if (Space is not { } space || inhabitant.Activity is { RemainingTicks: null })
        {
            return null;
        }

        if (inhabitant.Activity is { TargetId: { } id } && _inhabitants.ContainsKey(id))
        {
            return id;
        }

        if (inhabitant.Activity is { } own && !space.ListenerTurnsDuring.Contains(own.Action, StringComparer.Ordinal))
        {
            return null;
        }

        return _ordered.FirstOrDefault(o => o.Activity is { RemainingTicks: not null } a && a.TargetId == inhabitant.Id)?.Id;
    }

    /// <summary>
    /// What an action aimed at another inhabitant is about: the type id of the belief it would pass on
    /// (B4a R4), or null (no such action, no knowledge data, nothing to pass). For the UI; never stored.
    /// </summary>
    public string? TopicOf(Inhabitant inhabitant)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        return inhabitant.Activity is { TargetId: { } id } activity
            && Knowledge is { } knowledge
            && _inhabitants.TryGetValue(id, out var listener)
            && PassableBelief(knowledge, inhabitant, listener, activity.Action, ListensToWords(listener)) is { } belief
                ? belief.TypeId
                : null;
    }

    /// <inheritdoc/>
    public void WriteState(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        hasher.Write(_inhabitants.Count);
        foreach (var inhabitant in _ordered)
        {
            inhabitant.WriteState(hasher);
        }
    }

    /// <summary>True if the will to live is below the "fading" threshold (consequences in B9).</summary>
    public bool IsFading(Inhabitant inhabitant)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        return inhabitant.WillToLive < _model.WillToLive.FadingBelow;
    }

    private double PerTick(double perHour) => perHour / _ticksPerHour;

    /// <summary>
    /// Being together (TL #20190, data: togetherness in the inhabitant model): the inhabitants that, at the start
    /// of the tick, stand within the distance of another they are familiar with (own relationship at least the
    /// data's trust and affection; start values when they have not met), neither of them asleep. Only a need
    /// effect follows, no behaviour. Deterministic: id order, no random draw.
    /// </summary>
    private HashSet<string> Together()
    {
        var together = new HashSet<string>(StringComparer.Ordinal);
        if (_model.Togetherness is not { } data || Knowledge is not { } knowledge || (data.DistanceM ?? Space?.ConversationMaxM) is not { } reach)
        {
            return together;
        }

        var start = Start(knowledge);
        var (xs, zs) = (_xs, _zs);
        for (var i = 0; i < _ordered.Count; i++)
        {
            var inhabitant = _ordered[i];
            if (Asleep(inhabitant, data))
            {
                continue;
            }

            // The distance first: it rules out nearly everybody, and it is the cheapest thing to ask.
            for (var j = 0; j < _ordered.Count; j++)
            {
                var dx = xs[i] - xs[j];
                var dz = zs[i] - zs[j];
                if (j != i && (dx * dx) + (dz * dz) <= reach * reach && !Asleep(_ordered[j], data)
                    && inhabitant.Relationships.Get(_ordered[j].Id, start) is var relation
                    && relation.Trust >= data.MinTrust && relation.Affection >= data.MinAffection)
                {
                    together.Add(inhabitant.Id);
                    break;
                }
            }
        }

        return together;
    }

    /// <summary>Detail of a sleep started at bedtime (B2680).</summary>
    public const string Bedtime = "bedtime";

    /// <summary>B2680: whether it is past the data's bedtime after nightfall (inhabitant model, togetherness).</summary>
    public bool AtBedtime(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        // Only in a night that began in this world: a new world starts at midnight, and nobody is sent to bed at once.
        // A1711 (D1112 #4): only within the data's window from bedtime - after a whole night one wakes rested and
        // is not sent back to bed; then only tiredness lies it down.
        return _model.Togetherness?.BedtimeAfterNightfallHours is { } hours && world.Calendar.MinutesSinceNightfall(world.Tick) is { } since && since >= hours * 60
            && (_model.Togetherness.BedtimeWindowHours is not { } window || since < (hours + window) * 60)
            && world.Calendar.NightBeganInWorld(world.Tick);
    }

    /// <summary>A3231 (GWTL #55717): how many ways were looked for to a place to sleep so far (a measurement, not part of the state).</summary>
    public long SleepSpotRoutes { get; private set; }

    /// <summary>A3231: whether bedtime begins at this tick - past bedtime now (<see cref="AtBedtime"/>), not yet a tick before.</summary>
    public bool BedtimeBegins(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        return AtBedtime(world) && _model.Togetherness?.BedtimeAfterNightfallHours is { } hours
            && (world.Calendar.MinutesSinceNightfall(world.Tick - 1) is not { } before || before < hours * 60);
    }

    /// <summary>
    /// A3231 (GWTL #55389): whether it is between nightfall and bedtime, in a night
    /// that began in this world - the time a place to sleep may be gone to.
    /// </summary>
    public bool BeforeBedtime(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        return _model.Togetherness is { BedtimeAfterNightfallHours: { } hours } together && world.Calendar.MinutesSinceNightfall(world.Tick) is { } since
            && since >= 0 && since < hours * 60 && world.Calendar.NightBeganInWorld(world.Tick);
    }

    /// <summary>
    /// A3231 (GWTL #55389): where the inhabitant would lie down to sleep near a place - within arrive_m of it on its own side (where
    /// it already is when it is that near), never nearer than keep_from_heat_m to a thing that warms, on dry ground as every sleep -
    /// or null when it cannot get there on foot before bedtime (the way, not the air line, at its own pace) or cannot stand there.
    /// GWTL #55954: null too while it is not yet time to set off - the time left until bedtime more than the way time by the air line
    /// times leave_ahead_factor plus leave_ahead_minutes (who is near goes late, who is far goes earlier; checked before any way search).
    /// GWTL #56021: not so with <paramref name="leaveAhead"/> false - for one who goes to sleep anyway, and for the decider.
    /// </summary>
    internal Position? SleepSpot(World world, Inhabitant inhabitant, Position at, double arriveM, double? keepM, bool leaveAhead = true)
    {
        if (_model.Togetherness is not { } together)
        {
            return null;
        }

        // GWTL #56023: in the evening the walk must end before bedtime; at other hours only one who goes to sleep anyway (not
        // leaveAhead) walks to a place, and how far it goes is the distance factor's matter against lying down here.
        long? ticksLeft = null;
        if (BeforeBedtime(world) && together.BedtimeAfterNightfallHours is { } hours && world.Calendar.MinutesSinceNightfall(world.Tick) is { } since)
        {
            ticksLeft = (long)Math.Floor(((hours * 60) - since) * _ticksPerHour / 60.0);
        }
        else if (leaveAhead)
        {
            return null;
        }

        var step = StepOf(inhabitant);
        if (ticksLeft <= 0 || step <= 0)
        {
            return null;
        }

        var dx = inhabitant.Position.X - at.X;
        var dz = inhabitant.Position.Z - at.Z;
        var apart = Math.Sqrt((dx * dx) + (dz * dz));
        var keep = keepM ?? 0;
        Position spot;
        if (keep <= 0 && apart <= arriveM)
        {
            spot = inhabitant.Position;
        }
        else
        {
            var lie = Math.Max(keep, Math.Min(arriveM, apart));
            spot = apart > 1e-9 ? new Position(at.X + (dx / apart * lie), at.Z + (dz / apart * lie)) : new Position(at.X + lie, at.Z);
        }

        var aheadTicks = (Distance(inhabitant.Position, spot) / step * (together.LeaveAheadFactor ?? 1.5)) + ((together.LeaveAheadMinutes ?? 10) * _ticksPerHour / 60.0);
        if (leaveAhead && ticksLeft is { } left && left > aheadTicks)
        {
            return null; // not yet time to set off for this one
        }

        if (together.DryGroundWithinM is { } within && DryGroundNear?.Invoke(spot, within) is { } dry)
        {
            spot = dry;
        }

        if ((keep > 0 && Distance(spot, at) < keep) || (Routes is { } ground && !ground.Standable(spot)))
        {
            return null;
        }

        var way = Distance(inhabitant.Position, spot);
        if (ticksLeft is { } before && way / step > before)
        {
            return null;
        }

        if (Routes is { } routes && way > 0)
        {
            if (!routes.Connected(inhabitant.Position, spot))
            {
                return null;
            }

            SleepSpotRoutes++;
            if (routes.Find(inhabitant.Position, spot) is not { Status: Map.PathStatus.Found } route)
            {
                return null;
            }

            var length = 0.0;
            var from = inhabitant.Position;
            foreach (var point in route.Waypoints)
            {
                length += Distance(from, point);
                from = point;
            }

            if (ticksLeft is { } until && length / step > until)
            {
                return null;
            }
        }

        return spot;
    }

    /// <summary>Detail of an action_started event that is a first try (GW3 #22738): the actor knows nothing yet of what the action depends on.</summary>
    public const string Try = "try";

    /// <summary>
    /// Whether the inhabitant's current action on a thing is a first try (GW3 #22741, for the card and the diary):
    /// see <see cref="Tries"/>. False without an action on a thing.
    /// </summary>
    public bool IsTrying(Inhabitant inhabitant)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        return inhabitant.Activity is { TargetId: { } id } activity && _objects.TryGet(id, out var thing) && Tries(inhabitant, activity.Action, thing.TypeId);
    }

    /// <summary>
    /// A first try: the action's effect rules depend on properties of the target (eat: edible, drink: drinkable ...)
    /// and the inhabitant holds no belief about any of them for this type - it tries to find out (learning by trying).
    /// </summary>
    private bool Tries(Inhabitant inhabitant, string action, string typeId)
    {
        var depends = _actions.Rules(action).Select(r => r.RequiresProperty).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        return depends.Count > 0 && depends.All(property => !inhabitant.Beliefs.TryGet(typeId, property, out _));
    }

    /// <summary>
    /// Whether an inhabitant is asleep (the one definition, data: togetherness.sleep_action of the inhabitant
    /// model, once that action has started): nobody addresses a sleeper (B2466), so the rule checker cancels
    /// an action aimed at one, and the decider is neither offered such an action nor asked who a sleeper is.
    /// Always false without the togetherness data.
    /// </summary>
    public bool IsAsleep(Inhabitant inhabitant)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        return _model.Togetherness is { } data && Asleep(inhabitant, data);
    }

    private static bool Asleep(Inhabitant inhabitant, Togetherness data) =>
        inhabitant.Activity is { RemainingTicks: not null } activity && string.Equals(activity.Action, data.SleepAction, StringComparison.Ordinal);

    /// <summary>
    /// A1710 (GW3 #455): the player's word wakes a sleeper - it answers awake. What it slept stays; the sleep ends
    /// as when a need wakes it (action_cancelled, detail woken_by_player).
    /// </summary>
    public void WakeForPlayer(World world, Inhabitant inhabitant)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(inhabitant);
        if (!IsAsleep(inhabitant))
        {
            return;
        }

        Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, inhabitant.Activity!.Action, null) { Detail = WokenByPlayer });
        inhabitant.Activity = null;
        NoteWoken(world, inhabitant);
    }

    // A3366 (GWTL #59046): of 317 woken by crying 140 carried out an answer from before the waking, and 3 % of those looked after
    // a small one - of those who weighed 79 % (L13265).
    private void NoteWoken(World world, Inhabitant inhabitant)
    {
        if (_model.Togetherness?.WokenWeighsFirst == true)
        {
            inhabitant.Woken = new WokenUp(world.Tick, Weighed: false);
        }
    }

    /// <summary>
    /// A3366: whether an answer to a question asked at <paramref name="askedTick"/> waits, because something woke the inhabitant
    /// since and it weighs, or does, what it chose then.
    /// </summary>
    public static bool WaitsForWeighing(Inhabitant inhabitant, long askedTick)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        return inhabitant.Woken is { } woken && askedTick <= woken.Tick && (!woken.Weighed || inhabitant.Activity is not null);
    }

    /// <summary>A3366: whether the player waits for a word of this inhabitant (conversation); null without conversations.</summary>
    public Func<string, bool>? PlayerWaitsFor { get; set; }

    /// <summary>Detail of the action_cancelled event when the player's word wakes a sleeper (A1710).</summary>
    public const string WokenByPlayer = "woken_by_player";

    // In inhabitant order: the thoughts held for one that is awake now come, oldest first, at this tick.
    private void ReleaseHeldThoughts(World world)
    {
        if (_heldThoughts.Count == 0)
        {
            return;
        }

        foreach (var inhabitant in _ordered)
        {
            if (_heldThoughts.TryGetValue(inhabitant.Id, out var held) && !IsAsleep(inhabitant))
            {
                _heldThoughts.Remove(inhabitant.Id);
                foreach (var thought in held)
                {
                    Report(thought with { Tick = world.Tick });
                }
            }
        }

        foreach (var gone in _heldThoughts.Keys.Where(id => !TryGet(id, out _)).ToList())
        {
            _heldThoughts.Remove(gone);
        }
    }

    /// <summary>Togetherness fills its need by the data's rate per hour, never above the cap (TL #20190).</summary>
    private void FillTogether(Inhabitant inhabitant, Togetherness data)
    {
        if (inhabitant.Needs.TryGetValue(data.Need, out var value) && value < data.Cap)
        {
            inhabitant.Needs[data.Need] = Math.Min(value + PerTick(data.PerHour), data.Cap);
        }
    }

    /// <summary>
    /// B2773 (GW1 #26014): whether all conditions of a need's decay_when hold for an inhabitant now - the day phase,
    /// nobody else within alone_m (inhabitants in their fixed order), no shelter near (<see cref="Sheltered"/>).
    /// </summary>
    // The day phases of each decay_when, read once (review GW5 #451: no text compare per inhabitant and tick).
    private readonly Dictionary<NeedDecayWhen, HashSet<DayPhase>> _phasesOf = [];

    private HashSet<DayPhase> PhasesOf(NeedDecayWhen when)
    {
        if (!_phasesOf.TryGetValue(when, out var phases))
        {
            phases = [.. Enum.GetValues<DayPhase>().Where(p => when.DayPhases!.Contains(p.ToString().ToLowerInvariant(), StringComparer.Ordinal))];
            _phasesOf[when] = phases;
        }

        return phases;
    }

    private bool Holds(World world, Inhabitant inhabitant, NeedDecayWhen when)
    {
        ArgumentNullException.ThrowIfNull(when);
        if (when.DayPhases is { Count: > 0 } && !PhasesOf(when).Contains(world.Now.Phase))
        {
            return false;
        }

        if (when.AloneM is { } alone)
        {
            foreach (var other in _ordered)
            {
                if (!ReferenceEquals(other, inhabitant) && DistanceSquared(other.Position, inhabitant.Position) <= alone * alone)
                {
                    return false;
                }
            }
        }

        return when.Unsheltered != true || Sheltered?.Invoke(inhabitant) != true;
    }

    private void DecayNeeds(World world, Inhabitant inhabitant)
    {
        foreach (var need in _needs)
        {
            if (inhabitant.Needs.TryGetValue(need.Id, out var value))
            {
                // B2773: under the data's conditions the need falls by its own rate instead (safety alone at night);
                // where they do not hold it may recover (by day, in company, under shelter).
                if (need.DecayWhen is { } when)
                {
                    var holds = Holds(world, inhabitant, when);
                    inhabitant.Needs[need.Id] = holds
                        ? Math.Clamp(value - PerTick(when.PerHour * NeedFactor(inhabitant, need.Id)), 0.0, 1.0)
                        : when.RecoverPerHour is { } recover
                            ? Math.Clamp(value + PerTick(recover), 0.0, 1.0)
                            : Math.Clamp(value - PerTick(need.DecayPerHour * NeedFactor(inhabitant, need.Id)), 0.0, 1.0);
                    continue;
                }

                inhabitant.Needs[need.Id] = Math.Clamp(value - PerTick(need.DecayPerHour * NeedFactor(inhabitant, need.Id)), 0.0, 1.0);

                // A1690 (B5 R40): out in the rain, unsheltered, the need rises - only up to the data's up_to.
                if (need.RisesInRain is { } rain && inhabitant.Needs[need.Id] < rain.UpTo
                    && AirAt?.Invoke(world, inhabitant.Position) is { Precipitation: true } && Sheltered?.Invoke(inhabitant) != true)
                {
                    inhabitant.Needs[need.Id] = Math.Min(rain.UpTo, inhabitant.Needs[need.Id] + PerTick(rain.PerHour));
                }
            }
        }

        // A1372: the needs of inventions the inhabitant has, by their own decay per day.
        if (RuntimeNeeds is { Added.Count: > 0 } runtime)
        {
            foreach (var need in runtime.Added)
            {
                if (inhabitant.Needs.TryGetValue(need.Id, out var value))
                {
                    inhabitant.Needs[need.Id] = Math.Clamp(value - (need.DecayPerDay / runtime.TicksPerDay), 0.0, 1.0);
                }
            }
        }
    }

    /// <summary>
    /// A1372 (TL B2658): using a thing of an invention's type with one of the actions of a need it brought gives
    /// the inhabitant that need the first time (full, it was just met) and fills it every time after. True if a
    /// need was gained or changed.
    /// </summary>
    private bool FillRuntimeNeeds(World world, Inhabitant inhabitant, string action, string typeId)
    {
        if (RuntimeNeeds is not { Added.Count: > 0 } runtime)
        {
            return false;
        }

        var changed = false;
        foreach (var need in runtime.Added)
        {
            if (!string.Equals(need.SourceTypeId, typeId, StringComparison.Ordinal) || !need.Actions.Contains(action, StringComparer.Ordinal))
            {
                continue;
            }

            if (inhabitant.Needs.TryGetValue(need.Id, out var value))
            {
                inhabitant.Needs[need.Id] = Math.Min(1.0, value + runtime.FillPerUse);
                changed |= inhabitant.Needs[need.Id] > value;
            }
            else
            {
                inhabitant.Needs[need.Id] = 1.0;
                Report(new WorldEvent(NeedRegister.NeedGained, world.Tick, inhabitant.Id, action, typeId) { Detail = need.Id });
                changed = true;
            }
        }

        return changed;
    }

    private void UpdateMoods(Inhabitant inhabitant)
    {
        foreach (var mood in _moods)
        {
            var value = inhabitant.Moods.GetValueOrDefault(mood.Id, mood.Baseline);
            var step = PerTick(mood.ReturnPerHour);
            value = value > mood.Baseline ? Math.Max(mood.Baseline, value - step) : Math.Min(mood.Baseline, value + step);
            inhabitant.Moods[mood.Id] = value;
        }

        foreach (var driver in _moodDrivers)
        {
            var acts = driver.Sensation is { } sensation
                ? Feels?.Invoke(inhabitant, sensation) == true
                : driver.Need is { } needId && inhabitant.Needs.TryGetValue(needId, out var need) && need < (driver.Below ?? 0);
            if (acts && inhabitant.Moods.TryGetValue(driver.Mood, out var mood))
            {
                // A2049: a trait scales how strongly (a brave one fears less, a patient one is frustrated less).
                inhabitant.Moods[driver.Mood] = Math.Clamp(mood + PerTick(driver.DeltaPerHour * TraitFactor.Product(driver.ByTrait, inhabitant.Traits)), 0.0, 1.0);
            }
        }
    }

    private void UpdateWillToLive(Inhabitant inhabitant)
    {
        var w = _model.WillToLive;
        var neglected = false;
        foreach (var need in _needs)
        {
            if (need.NeglectBelow > 0 && inhabitant.Needs.GetValueOrDefault(need.Id, 1.0) < need.NeglectBelow)
            {
                neglected = true;
                break;
            }
        }

        inhabitant.NeglectTicks = neglected ? inhabitant.NeglectTicks + 1 : 0;
        if (inhabitant.NeglectTicks > (long)w.NeglectHoursBeforeDecline * _ticksPerHour)
        {
            inhabitant.WillToLive = Math.Max(0.0, inhabitant.WillToLive - PerTick(w.DeclinePerHour));
        }
        else if (!neglected && inhabitant.WillToLive < w.Start)
        {
            inhabitant.WillToLive = Math.Min(w.Start, inhabitant.WillToLive + PerTick(w.RecoverPerHour));
        }
    }

    /// <summary>Event kind of an answered question whose queued answer was dropped before it started (vocabulary event).</summary>
    public const string AnswerExpired = "answer_expired";

    /// <summary>Reason of a queued answer dropped because a need fell below its neglect threshold while it waited.</summary>
    public const string NeedNeglected = "need_neglected";

    /// <summary>Reason of a queued answer dropped because the needs no longer suggest its action when its turn comes (B2681: no second sleep when rested).</summary>
    public const string NeedMet = "need_met";

    /// <summary>Reason of a sleep not begun because a pressing need is below its neglect threshold (B2681).</summary>
    public const string KeptAwakeBy = "kept_awake_by";

    /// <summary>Reason of a sleep cut short because a pressing need fell below its neglect threshold (B2681, W1938).</summary>
    public const string WokenByNeed = "woken_by_need";

    /// <summary>Reason of a sleep ended by day because the sleeper is rested (B2778, A1711).</summary>
    public const string WokenRested = "woken_rested";

    /// <summary>Event: its own doing tested a tip of the voice (target = type, detail = property/proven|failed; A1536).</summary>
    public const string VoiceTested = "voice_tested";

    /// <summary>Detail of <see cref="VoiceTested"/>: the tip was true.</summary>
    public const string VoiceProven = "proven";

    /// <summary>Detail of <see cref="VoiceTested"/>: the tip was false.</summary>
    public const string VoiceFailed = "failed";

    /// <summary>
    /// Whether an answer of the decider has gone stale by neglect (the one definition, F5275 B): a need of the
    /// inhabitant is below its neglect threshold (neglect_below of the inhabitant model) and the action - one
    /// the decider may be offered - serves none of the neglected needs. A queued answer is dropped by it when
    /// its turn comes, and an accepted choice no longer keeps further questions back (A1487).
    /// </summary>
    public bool StaleByNeglect(Inhabitant inhabitant, string action)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        var neglected = _model.Needs.Where(n => n.NeglectBelow > 0 && inhabitant.Needs.GetValueOrDefault(n.Id, 1.0) < n.NeglectBelow).Select(n => n.Id).ToList();
        return neglected.Count > 0
            && _actions.OfferedActions.Contains(action, StringComparer.Ordinal)
            && !neglected.Any(need => _brain.Serves(action, need));
    }

    /// <summary>
    /// B2681 (W1938): the pressing need that keeps an inhabitant from sleeping (<paramref name="action"/>) or wakes
    /// it: the first need with a neglect threshold (inhabitant model, data order) below it that the action does not
    /// serve - unless the inhabitant is exhausted itself (a need the action serves is below its own threshold too):
    /// then it sleeps until that is no longer so. Null when nothing keeps it awake.
    /// </summary>
    private string? PressingBelowNeglect(Inhabitant inhabitant, string action)
    {
        bool Below(Contracts.NeedModel n) => n.NeglectBelow > 0 && inhabitant.Needs.GetValueOrDefault(n.Id, 1.0) < n.NeglectBelow;
        // A3324: a small child wakes for its thirst earlier than the others (data: crying.child_wakes).
        bool Presses(Contracts.NeedModel n) => Below(n) || Crying?.WakesFor(inhabitant, n.Id) == true;
        return _model.Needs.Any(n => Below(n) && _brain.Serves(action, n.Id))
            ? null
            : _model.Needs.FirstOrDefault(n => Presses(n) && !_brain.Serves(action, n.Id))?.Id;
    }

    private void Act(World world, Inhabitant inhabitant)
    {
        // A3366: just woken it weighs once; what it had been answered before waits until that is done.
        var weighsFirst = inhabitant.Activity is null && inhabitant.Woken is { Weighed: false };
        if (inhabitant.Activity is null && !weighsFirst)
        {
            inhabitant.Woken = null;
        }

        if (inhabitant.Activity is null && !weighsFirst && inhabitant.Planned is { } planned)
        {
            inhabitant.Planned = null;
            // A queued answer (an action the decider may be offered; a building step never is, the content
            // check guarantees it) goes stale when a need fell below its neglect threshold while it waited
            // and the answer serves none of the neglected needs (F5275 B, review GW3 #137): it is dropped
            // and logged, and the routine or the decider decides anew. A thirsty inhabitant keeps a queued
            // drink.
            if (StaleByNeglect(inhabitant, planned.Action))
            {
                Report(new WorldEvent(AnswerExpired, world.Tick, inhabitant.Id, planned.Action, planned.TargetId) { Detail = NeedNeglected });
            }
            else if (planned.DecidedTick is not null && _actions.OfferedActions.Contains(planned.Action, StringComparer.Ordinal)
                && _model.Needs.Any(n => n.NeglectBelow > 0 && _brain.Serves(planned.Action, n.Id))
                && !_brain.NeedSuggests(inhabitant, planned.Action, planned.TargetId is { } id && ResolveTarget(id)?.Thing is { } thing ? thing.TypeId : null))
            {
                // B2681 (W1938): the same rule as for offering it (F5275 A), for actions that serve a body need -
                // an answer asked for while sleepy is not carried out by one who has slept since; the routine or
                // the decider decides anew. Looking and the like keep their answers (novelty changes by looking).
                Report(new WorldEvent(AnswerExpired, world.Tick, inhabitant.Id, planned.Action, planned.TargetId) { Detail = NeedMet });
            }
            else
            {
                // A choice of the decider keeps its mark; the time limit of its walk counts from now (A1487).
                inhabitant.Activity = planned.DecidedTick is null ? planned : planned with { DecidedTick = world.Tick };
            }
        }

        // A3231 (GWTL #55389, B2680): whoever is still on the way to sleep when bedtime comes lies down where it is - on the nearest
        // dry ground, as every sleep; the place it set off for is not reached after bedtime. Only at the minute bedtime begins: a
        // walk given later (a fixture's direction) is no walk that was still under way at bedtime.
        if (inhabitant.Activity is { RemainingTicks: null, TargetId: null } going && string.Equals(going.Action, _model.Togetherness?.SleepAction, StringComparison.Ordinal)
            && going.Destination != inhabitant.Position && BedtimeBegins(world))
        {
            var here = _model.Togetherness?.DryGroundWithinM is { } dryWithin && DryGroundNear?.Invoke(inhabitant.Position, dryWithin) is { } dry ? dry : inhabitant.Position;
            if (here != going.Destination)
            {
                inhabitant.Activity = going with { Destination = here, Route = null };
            }
        }

        EndVainOnNewSigns(inhabitant);
        if (inhabitant.Activity is null)
        {
            world.Probe?.Enter(PartChoose);
            inhabitant.Activity = Choose(world, inhabitant);
            world.Probe?.Leave(PartChoose);
            if (weighsFirst)
            {
                inhabitant.Woken = inhabitant.Woken! with { Weighed = true };
            }
        }

        var activity = inhabitant.Activity;
        if (activity is null)
        {
            return;
        }

        if (activity.RemainingTicks is null && Rests(inhabitant, activity.Action, activity.TargetId, world.Tick))
        {
            // W1696: an answer that waited for an action which now rests after repeats without effect is dropped.
            Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, activity.TargetId) { Detail = Resting });
            inhabitant.Activity = null;
            return;
        }

        WorldObject? target = null;
        Inhabitant? listener = null;
        Position? animal = null;
        string? species = null;
        if (activity.TargetId is not null)
        {
            if (ResolveTarget(activity.TargetId) is not { } resolved)
            {
                Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, activity.TargetId) { Detail = activity.Then is null ? null : NotWhereKnown });
                ForgetFetched(inhabitant, activity);
                inhabitant.Activity = null;
                return;
            }

            target = resolved.Thing;
            listener = resolved.Inhabitant;
            (animal, species) = (resolved.Animal, resolved.Species);

            // AK1a: a thing in someone else's hand is no target (others see it, but cannot act on it).
            if (target is not null && _objects.HeldBy(target.Id) is { } holder && holder != inhabitant.Id)
            {
                Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, activity.TargetId) { Detail = HeldByOther });
                ForgetFetched(inhabitant, activity);
                inhabitant.Activity = null;
                return;
            }
        }

        // A2806: an action that needs a held thing (feed: something edible) ends when the hand no longer has one.
        if (_actions.Timing(activity.Action).HeldProperty is { } needs && !HoldsWith(inhabitant, needs))
        {
            Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, activity.TargetId));
            inhabitant.Activity = null;
            return;
        }

        // A2806: on the way to an animal, follow it - planned again only once it has moved more than the action's reach.
        if (animal is { } at && activity.RemainingTicks is null && Distance(activity.Destination, at) > ReachOf(activity.Action, null))
        {
            activity = activity with { Destination = at, Route = null };
            inhabitant.Activity = activity;
        }

        // A3218 (GWTL #54382): an action that may go to a sleeper in great need (care, asleep_below) is given up only once the
        // actor sees that the other sleeps and needs nothing so badly - out of sight it cannot know.
        if (listener is not null && activity.RemainingTicks is null && IsAsleep(listener) && HandsOn?.Contains(activity.Action) != true
            && !_actions.ToSleeper(activity.Action, listener.Needs, need => NeedAsSeen(listener, need))
            && (_actions.Timing(activity.Action).AsleepBelow is null || Sees(inhabitant, listener)))
        {
            // B2466 (calm world): nobody addresses a sleeper. Whoever is on the way to one gives it up. The
            // decider is not offered sleepers; this is the net for someone who falls asleep in between.
            Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, activity.TargetId) { Detail = ListenerAsleep });
            inhabitant.Activity = null;
            return;
        }

        // The actor knows where the other is only while it sees them (W1744: beliefs, never the truth);
        // out of sight it walks on to where it saw them last.
        var seen = listener is null || Sees(inhabitant, listener);
        if (listener is not null && activity.RemainingTicks is null && seen && Following(activity, listener))
        {
            // Actions towards another inhabitant (warn, show, teach): walk over to them and follow when they
            // move. On a route map the way is planned again only once they have moved more than the action's
            // reach, not every tick. Follow-up (review GW3 #118): a give-up rule for a listener who keeps
            // walking away.
            activity = activity with { Destination = listener.Position, Route = null };
            inhabitant.Activity = activity;
        }

        if (activity.RemainingTicks is null)
        {
            var timing = _actions.Timing(activity.Action);
            // A2396: a held thing being put away goes along to the activity's place (its own place), not where the thing is.
            // A3273: a partner being fetched is looked for where the inhabitant knew it, not where it truly is.
            var destination = target is not null && activity.Then is null && !(target.Id == inhabitant.Held && PutsAway(activity.Action)) ? target.Position : activity.Destination;
            var from = inhabitant.Position;
            world.Probe?.Enter(PartWalk);
            var inArms = InArms?.Invoke(inhabitant.Id) == true;
            if (inArms && (ArmsRefusal(inhabitant, activity.Action, activity.TargetId) is not null
                || (activity.TargetId is not null && Distance(inhabitant.Position, destination) > ReachOf(activity.Action, listener))))
            {
                // A3219: whatever is elsewhere stays so while it is carried (without this it would count as arrived everywhere).
                world.Probe?.Leave(PartWalk);
                Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, activity.TargetId) { Detail = HeldInArms });
                inhabitant.Activity = null;
                return;
            }

            var there = inArms || MoveTowards(world, inhabitant, destination, ReachOf(activity.Action, listener));
            world.Probe?.Leave(PartWalk);
            if (!there)
            {
                if (inhabitant.Activity is not null)
                {
                    Yield(inhabitant, from, listener);
                }

                return;
            }

            // A1498 (B2828): nobody lies down in the water - one about to sleep on a wet cell goes to dry ground first.
            if (target is null && listener is null && string.Equals(activity.Action, _model.Togetherness?.SleepAction, StringComparison.Ordinal)
                && !inArms
                && _model.Togetherness?.DryGroundWithinM is { } within && DryGroundNear?.Invoke(inhabitant.Position, within) is { } dry
                && dry != inhabitant.Position)
            {
                inhabitant.Activity = activity with { Destination = dry, Route = null };
                return;
            }

            // A3293 (GWTL #57175): nobody lies down in somebody else either - one who squeezed to a place without room for two (a
            // niche somebody lies before) goes on to the nearest free spot and sleeps there.
            if (target is null && listener is null && string.Equals(activity.Action, _model.Togetherness?.SleepAction, StringComparison.Ordinal)
                && !inArms && RoomToLie(inhabitant) is { } room)
            {
                inhabitant.Activity = activity with { Destination = room, Route = null };
                return;
            }

            if (activity.Then is not null && target is not null && Distance(target.Position, activity.Destination) > ReachOf(activity.Action, null))
            {
                // A3273 (GWTL #56202): arrived where it knew the partner, which is not there any more - the place is forgotten and
                // the try it was for is dropped (the decider decides anew, from what it sees now).
                Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, activity.TargetId) { Detail = NotWhereKnown });
                ForgetFetched(inhabitant, activity);
                inhabitant.Activity = null;
                return;
            }

            if (listener is not null && !seen)
            {
                // Arrived where it last saw the other, who is not there any more: nothing to say to nobody.
                Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, activity.TargetId) { Detail = ListenerOutOfSight });
                inhabitant.Activity = null;
                return;
            }

            if (!_actions.Timing(activity.Action).Gives && !PartnersReady(inhabitant, activity, target))
            {
                // B2687: the rule checker at the start - the partner thing must still lie within reach.
                Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, activity.TargetId) { Detail = PartnerGone });
                inhabitant.Activity = null;
                return;
            }

            // D1105 H3: hands on a thing that hangs above one's reach - the rule checker says why, never how.
            // D1105 H3b: climbing what is too smooth fails honestly as well (why, never how).
            // A1816 E10: a thing heavier than the inhabitant can lift - a cancelled try with its reason, counted like a use without
            // effect (the action rests on that thing after repeats); what it makes of it is its own.
            if (target is not null && LiftRefusal?.Invoke(inhabitant, activity.Action, target) is { } heavy)
            {
                Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, target.Id) { Detail = heavy });
                Report(new WorldEvent(CannotLift, world.Tick, inhabitant.Id, activity.Action, target.Id) { TargetType = target.TypeId, Detail = heavy });
                CountRepeat(world, inhabitant, activity, changed: false);
                inhabitant.Activity = null;
                return;
            }

            if (target is not null && ClimbRefusal?.Invoke(inhabitant, activity.Action, target) is { } refused)
            {
                Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, target.Id) { Detail = refused });
                Report(new WorldEvent(OutOfReach, world.Tick, inhabitant.Id, activity.Action, target.Id) { TargetType = target.TypeId, Detail = refused });
                CountRepeat(world, inhabitant, activity, changed: false);
                inhabitant.Activity = null;
                return;
            }

            // Up in a crown (H3b) the reach grows by the height climbed, for the things of that crown.
            if (target is not null && HangsTooHigh(inhabitant, activity.Action, target))
            {
                // A cancelled try as every other (review GW3 #471: building frees its pending thing, the repeat rest
                // counts it), and the reason as its own event for memory and ideas.
                Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, target.Id) { Detail = TooHigh });
                Report(new WorldEvent(OutOfReach, world.Tick, inhabitant.Id, activity.Action, target.Id) { TargetType = target.TypeId, Detail = TooHigh });

                // A try out of reach changes nothing, like a use without effect (W1696): tried again and again, the
                // action rests on that thing for the data's hours - the routine chose the same high apple every minute.
                CountRepeat(world, inhabitant, activity, changed: false);
                RememberUnreached(world, inhabitant, target, AboveCm?.Invoke(target.Id), null);
                inhabitant.Activity = null;
                return;
            }

            GotAt(inhabitant, activity.Action, target);
            if (listener is not null)
            {
                KeepConversationDistance(inhabitant, listener);
            }

            if (string.Equals(activity.Action, _model.Togetherness?.SleepAction, StringComparison.Ordinal) && PressingBelowNeglect(inhabitant, activity.Action) is { } pressing)
            {
                // B2681: one with a pressing need below its threshold does not lie down, whoever chose the sleep.
                Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, null) { Detail = KeptAwakeBy + "/" + pressing });
                inhabitant.Activity = null;
                return;
            }

            if ((CarryRefusal?.Invoke(inhabitant, activity.Action, activity.TargetId) ?? FreeArms?.Invoke(world, inhabitant, activity.Action)) is { } armsRefused)
            {
                // A3219: not to be taken up or set down here, or both arms are needed and there is no place for the child.
                Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, activity.TargetId) { Detail = armsRefused });
                inhabitant.Activity = null;
                return;
            }

            if (target is not null && target.Id == inhabitant.Held && PutsAway(activity.Action))
            {
                // A2396: the thing carried to the own place is in the hand where the action starts (it follows the holder
                // only at the end of the step otherwise).
                _objects.Move(target.Id, inhabitant.Position);
            }

            inhabitant.Activity = activity with { RemainingTicks = SkilledDuration(inhabitant, activity.Action, timing.DurationTicks), Route = null };
            Report(new WorldEvent(ActionStarted, world.Tick, inhabitant.Id, activity.Action, activity.TargetId)
            {
                TargetType = target?.TypeId,
                Detail = target is not null && Tries(inhabitant, activity.Action, target.TypeId) ? Try
                    : string.Equals(activity.Action, _model.Togetherness?.SleepAction, StringComparison.Ordinal) && AtBedtime(world) ? Bedtime : null,
            });
            Imprint(world, inhabitant, activity, target, listener);
            return;
        }

        var timingNow = _actions.Timing(activity.Action);
        if (timingNow.Gradual)
        {
            // A1690 (B5 R48): at a resting place its rating fills the comfort need and scales the recovery the data name.
            var factor = 1.0;
            if (RestPlace is { } rest && rest.Actions.Contains(activity.Action, StringComparer.Ordinal))
            {
                var rating = RestRating(world, inhabitant);
                factor = new Behaviour.Curve(rest.FactorByRating).At(rating) / 1000.0;
                if (inhabitant.Needs.TryGetValue(rest.ComfortNeed, out var comfort))
                {
                    inhabitant.Needs[rest.ComfortNeed] = Math.Min(1.0, comfort + PerTick(rest.ComfortPerHour * rating / 1000.0));
                }
            }

            // B2681: the effects work while the action lasts, an equal share every tick (sleep rises while sleeping).
            foreach (var share in Present(world, _actions.Applying(activity.Action, target?.TypeId), target).SelectMany(r => r.Effects).Where(e => e.ListenerOnly != true))
            {
                var scaled = RestPlace is { } scaling && share.Kind == EffectKind.Need && string.Equals(share.Id, scaling.ScalesNeed, StringComparison.Ordinal) && share.Delta > 0
                    ? factor
                    : 1.0;
                Apply(inhabitant, share, share.Delta * scaled / timingNow.DurationTicks);
            }

            if (IsAsleep(inhabitant) && timingNow.DurationTicks - activity.RemainingTicks.Value >= timingNow.WakeAfterTicks
                && PressingBelowNeglect(inhabitant, activity.Action) is { } woken)
            {
                // B2681 (W1938): a pressing need the sleep does not serve wakes the sleeper; what it slept stays.
                Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, null) { Detail = WokenByNeed + "/" + woken });
                inhabitant.Activity = null;
                NoteWoken(world, inhabitant);
                return;
            }

            // B2778 (A1711): by day a sleeper wakes once rested - a nap is not the whole night's sleep; and after the
            // data's nap hours at most, rested or not (A1498, B2828: Kira slept six hours of the afternoon at 81 %) - only a
            // sleep that began by day is a nap: the night's sleep is not cut at dawn (A1798's earlier sunrise showed it).
            var sleptTicks = timingNow.DurationTicks - activity.RemainingTicks.Value;
            if (IsAsleep(inhabitant) && sleptTicks >= timingNow.WakeAfterTicks
                && _model.Togetherness?.WakeRested is { } rested && world.Calendar.MinutesSinceNightfall(world.Tick) is null
                && ((inhabitant.Needs.TryGetValue(rested.Need, out var slept) && slept >= rested.At)
                    || (rested.MaxNapHours is { } nap && sleptTicks >= (long)Math.Round(nap * _ticksPerHour)
                    && world.Calendar.MinutesSinceNightfall(Math.Max(0, world.Tick - sleptTicks)) is null)))
            {
                Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, null) { Detail = WokenRested });
                inhabitant.Activity = null;
                return;
            }
        }

        var remaining = activity.RemainingTicks.Value - 1;
        if (remaining <= 0 && _model.Togetherness is { SleepThroughNight: true } && IsAsleep(inhabitant)
            && world.Calendar.MinutesSinceNightfall(world.Tick) is not null)
        {
            // B2778 (A1711): the night's sleep lasts until morning - the day wakes it (or a pressing need).
            remaining = 1;
        }

        if (remaining <= 0 && KeepsSheltering(world, inhabitant, activity, target))
        {
            // A1793 (D1192 #7): taking shelter lasts while the rain or the cold lasts - one action, not short pieces.
            remaining = timingNow.DurationTicks;
        }

        if (remaining > 0)
        {
            inhabitant.Activity = activity with { RemainingTicks = remaining };
            return;
        }

        // A1392 PR2 (B2472): the hard rule at the doing - a body or a grave is touched by the remains actions alone, and
        // those touch nothing else; whatever path the action came on (routine, decider, invention), it ends here.
        if (RemainsAllow is { } allows && (!allows(activity.Action, target)
            || (activity.Partners ?? []).Any(p => _objects.TryGet(p, out var partner) && !allows(activity.Action, partner))))
        {
            Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, activity.TargetId) { Detail = LifeEndSystem.RemainsProtected });
            inhabitant.Activity = null;
            return;
        }

        if ((Refusal?.Invoke(world, inhabitant, activity.Action, target, inhabitant.Position)
            ?? TargetRefusal?.Invoke(inhabitant, activity.Action, activity.TargetId)) is { } crossingRefused)
        {
            // A1393 PR2b (B9 R23): the core's own rule at the doing, whatever path the action came on - e.g. no crossing away
            // from the shore, in a storm or without strength.
            Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, activity.TargetId) { Detail = crossingRefused });
            inhabitant.Activity = null;
            return;
        }

        // A3148: handing over - the core's check again at the end (the thing still in the hand, the receiver awake, room for it).
        var given = timingNow.Gives && listener is not null && activity.Partners is [var handed] ? handed : null;
        if (timingNow.Gives && (listener is null || given is null || GiveRefusal(activity.Action, inhabitant, listener, given) is not null))
        {
            var why = listener is not null && given is not null ? GiveRefusal(activity.Action, inhabitant, listener, given) : NotInHand;
            Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, activity.TargetId) { Detail = why });
            inhabitant.Activity = null;
            return;
        }

        if (!timingNow.Gives && !PartnersReady(inhabitant, activity, target))
        {
            // B2687: and again at the end - someone may have taken or eaten the partner meanwhile; then
            // nothing is used up and nothing comes of it.
            Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, activity.TargetId) { Detail = PartnerGone });
            inhabitant.Activity = null;
            return;
        }

        var seq = LastEventSeq;
        var effect = Finish(world, inhabitant, activity, target, effectsDone: timingNow.Gradual);
        if (species is not null && AnimalActed is { } acted && (timingNow.HeldProperty is not { } offered || HoldsWith(inhabitant, offered)))
        {
            // A2806: the animal answers - it comes to trust who feeds it (PR2), or gives what is ready (PR3: milk into the
            // container held, which stays in the hand); a product appears beside the inhabitant.
            if (acted(activity.Action, inhabitant.Id, activity.TargetId!, property => HoldsWith(inhabitant, property)) is { } product)
            {
                _objects.Spawn(product, inhabitant.Position);
                effect = true;
            }
        }

        if (timingNow.HeldProperty is { } used && HoldsWith(inhabitant, used))
        {
            // A2806: what was held out is gone (the animal took it); the hand is free again.
            effect |= _objects.Remove(inhabitant.Held!);
        }

        if (target is not null && RemainsDone is { } done && RemainsAllow?.Invoke(activity.Action, target) == true && RemainsAction?.Invoke(activity.Action) == true)
        {
            done(world, inhabitant.Id, activity.Action, target);
        }
        if (listener is not null && given is not null)
        {
            Hand(world, inhabitant, listener, activity.Action, given);
            effect = true;
        }

        if (listener is not null)
        {
            Share(listener, activity.Action);
            Pass(world, inhabitant, listener, activity.Action);
            Introduce(world, inhabitant, listener, activity.Action);
            BondByAction(inhabitant, listener, activity.Action);
            SpokenDone?.Invoke(world, inhabitant, listener, activity.Action);
        }

        // The events this action reported, newest first (walking back from the end of the history).
        var learned = false;
        for (var node = _history.Last; node is not null && node.Value.Seq > seq && !learned; node = node.Previous)
        {
            learned = node.Value.Event.Kind is KnowledgeGained or NameLearned;
        }

        // One measure for the repetition guard and for what the inhabitant remembers of the action.
        var outcome = ActionOutcomes.Of(effect, learned);
        var limit = CountRepeat(world, inhabitant, activity, changed: !ActionOutcomes.WithoutEffect(outcome));
        Report(new WorldEvent(ActionFinished, world.Tick, inhabitant.Id, activity.Action, activity.TargetId) { Detail = limit ? RepeatLimit : null, TargetType = target?.TypeId ?? species, Outcome = outcome, RequestId = activity.RequestId });
        inhabitant.Activity = null;
        if (activity.Then is { } then)
        {
            // A3273: the fetched partner in the hand - the try it was fetched for follows, its walk's time limit from now. Not in
            // the hand (it could not be carried, the hand was full): the try is dropped, without consequences like any cancel.
            if (activity.TargetId is { } fetched && inhabitant.Held == fetched)
            {
                inhabitant.Activity = then.DecidedTick is null ? then : then with { DecidedTick = world.Tick };
            }
            else
            {
                Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, then.Action, then.TargetId) { Detail = NotFetched });
            }
        }
    }

    /// <summary>A3273: a thing it went to fetch and did not find where it knew it - that place is no longer a place it knows.</summary>
    private static void ForgetFetched(Inhabitant inhabitant, Activity activity)
    {
        if (activity.Then is not null && activity.TargetId is { } id)
        {
            inhabitant.Places.Remove(id);
        }
    }

    /// <summary>
    /// Counts runs of the same action on the same target at one spot that change nothing (W1696, data:
    /// repetition): an action with an effect ends the run; at the limit the action rests for the data's hours.
    /// Returns true when the limit was reached now.
    /// </summary>
    private bool CountRepeat(World world, Inhabitant inhabitant, Activity activity, bool changed)
    {
        inhabitant.Resting.RemoveAll(r => r.Until <= world.Tick);

        // A3121: an effect there again ends what was learned about that target (and old experience is forgotten).
        if (inhabitant.Fruitless.Count > 0)
        {
            inhabitant.Fruitless.RemoveAll(f => f.Until <= world.Tick || (changed && f.Action == activity.Action && f.TargetId == activity.TargetId));
        }

        if (_brain.Weights.Repetition is not { } repetition || changed || repetition.ExemptActions?.Contains(activity.Action) == true)
        {
            inhabitant.Repeat = null;
            return false;
        }

        var run = inhabitant.Repeat is { } r && r.Action == activity.Action && r.TargetId == activity.TargetId
            && Distance(r.Place, inhabitant.Position) <= repetition.SamePlaceM
            ? r with { Count = r.Count + 1 }
            : new RepeatRun(activity.Action, activity.TargetId, inhabitant.Position, 1);
        // A2049: a patient one tries more often before the action rests (the data's curve; at least once).
        var most = Math.Max(1, (int)Math.Round(repetition.MaxRepeatsWithoutEffect * TraitFactor.Of(repetition.RepeatsByTrait, inhabitant.Traits)));
        if (run.Count < most)
        {
            inhabitant.Repeat = run;
            return false;
        }

        inhabitant.Repeat = null;
        inhabitant.Resting.RemoveAll(r => r.Action == activity.Action && r.TargetId == activity.TargetId
            && (r.TargetId is not null || Distance(r.Place, inhabitant.Position) <= repetition.SamePlaceM));
        inhabitant.Resting.Add(new RestingAction(activity.Action, activity.TargetId, inhabitant.Position, world.Tick + Math.Max(1, (long)Math.Round(repetition.RestHours * _ticksPerHour)))
        {
            Signs = SignsKept(activity.TargetId),
        });
        // A3121 (GWTL #52092): the inhabitant keeps that it brought nothing there - beyond the rest, until forgotten or
        // until it works there again; the routine then weighs that target behind the others (WeighFruitless).
        if (repetition.Fruitless is { } fruitless && activity.TargetId is { } targetId)
        {
            inhabitant.Fruitless.RemoveAll(f => f.Action == activity.Action && f.TargetId == targetId);
            inhabitant.Fruitless.Add(new FruitlessTarget(activity.Action, targetId, world.Tick + Math.Max(1, (long)Math.Round(fruitless.ForgetHours * _ticksPerHour)))
            {
                Signs = SignsKept(targetId),
            });
        }

        return true;
    }

    /// <summary>
    /// A3220 (GWTL #55405/#56989, data: repetition.ends_on_new_sign): an action that rests on another inhabitant, or was
    /// fruitless there, counts anew once the one who tried sees or hears a new sign on that inhabitant - one that was not there
    /// when it gave up, or that was gone since and is back. A sign that lasts is not new. Its own perception - what the
    /// other truly needs plays no part. Asleep it perceives nothing.
    /// </summary>
    private void EndVainOnNewSigns(Inhabitant inhabitant)
    {
        if (Signs is null || (inhabitant.Resting.Count == 0 && inhabitant.Fruitless.Count == 0)
            || !(inhabitant.Resting.Exists(r => r.Signs is not null) || inhabitant.Fruitless.Exists(f => f.Signs is not null))
            || IsAsleep(inhabitant))
        {
            return;
        }

        for (var i = inhabitant.Resting.Count - 1; i >= 0; i--)
        {
            if (inhabitant.Resting[i] is { Signs: { } before, TargetId: { } id } resting && SignsSince(inhabitant, id, before) is var still)
            {
                if (still is null)
                {
                    inhabitant.Resting.RemoveAt(i);
                }
                else if (still != before)
                {
                    inhabitant.Resting[i] = resting with { Signs = still };
                }
            }
        }

        for (var i = inhabitant.Fruitless.Count - 1; i >= 0; i--)
        {
            if (inhabitant.Fruitless[i] is { Signs: { } before } vain && SignsSince(inhabitant, vain.TargetId, before) is var still)
            {
                if (still is null)
                {
                    inhabitant.Fruitless.RemoveAt(i);
                }
                else if (still != before)
                {
                    inhabitant.Fruitless[i] = vain with { Signs = still };
                }
            }
        }
    }

    /// <summary>A3220: the signs of <paramref name="before"/> the other still shows as far as one sees it; null when a new one shows.</summary>
    private string? SignsSince(Inhabitant inhabitant, string otherId, string before)
    {
        if (!TryGet(otherId, out var other))
        {
            return before;
        }

        var known = before.Split('+', StringSplitOptions.RemoveEmptyEntries);
        if (Sees(inhabitant, other))
        {
            var shown = SignsOf(other);
            return shown.Any(s => !known.Contains(s, StringComparer.Ordinal)) ? null
                : shown.Count == known.Length ? before : string.Join('+', shown);
        }

        // Out of sight only what is heard; that a sign has ended one does not hear.
        return Signs!.Heard(other, IsAsleep(other)) is { } heard && !known.Contains(heard.Sign, StringComparer.Ordinal)
            && DistanceSquared(inhabitant.Position, other.Position) <= heard.RangeM * heard.RangeM ? null : before;
    }

    /// <summary>A3220: the signs to keep with an action given up on a target; null without the data's switch or for a target that shows none.</summary>
    private string? SignsKept(string? targetId) =>
        _brain.Weights.Repetition?.EndsOnNewSign == true && Signs is { } signs && targetId is not null && TryGet(targetId, out var other) && signs.Shows(other)
            ? string.Join('+', SignsOf(other)) : null;

    /// <summary>
    /// A3121 (GWTL #52092): an action on a target where it brought nothing for the inhabitant (it rested there after repeats
    /// without effect) weighs the data's factor (repetition.fruitless.weight) - it counts behind the targets of that action
    /// without this experience. The inhabitant's own experience, never what the world knows about the target.
    /// </summary>
    private void WeighFruitless(World world, Inhabitant inhabitant, List<Candidate> options)
    {
        if (inhabitant.Fruitless.Count == 0 || _brain.Weights.Repetition?.Fruitless is not { } fruitless)
        {
            return;
        }

        for (var i = 0; i < options.Count; i++)
        {
            var option = options[i];
            if (option.TargetId is { } targetId && (FruitlessKey?.Invoke(inhabitant, option.Action, targetId) ?? targetId) is var key
                && inhabitant.Fruitless.Exists(f => f.Until > world.Tick && f.Action == option.Action && f.TargetId == key))
            {
                options[i] = option with { Score = option.Score * fruitless.Weight };
            }
        }
    }

    /// <summary>A1393 PR2b: whether the core would let the inhabitant do the action at the target's place (see <see cref="Refusal"/>).</summary>
    private bool Offerable(World world, Inhabitant inhabitant, string action, string? targetId)
    {
        if (TargetRefusal is { } targetRefusal ? targetRefusal(inhabitant, action, targetId) is not null : _coreRuled.Contains(action))
        {
            return false;
        }

        if (CarryRefusal?.Invoke(inhabitant, action, targetId) is not null)
        {
            return false; // A3219
        }

        if (ArmsRefusal(inhabitant, action, targetId) is not null)
        {
            return false; // A3219
        }

        if (Refusal is not { } refusal)
        {
            return true;
        }

        var thing = targetId is not null && _objects.TryGet(targetId, out var found) ? found : null;
        return refusal(world, inhabitant, action, thing, thing?.Position ?? inhabitant.Position) is null;
    }

    /// <summary>Whether the action on that target (or, without one, here) rests for the inhabitant (W1696).</summary>
    private bool Rests(Inhabitant inhabitant, string action, string? targetId, long tick) =>
        inhabitant.Resting.Count > 0 && inhabitant.Rests(action, targetId, inhabitant.Position, tick, _brain.Weights.Repetition?.SamePlaceM ?? 0);

    /// <summary>Whether a walk to a listener must head for the listener's new position.</summary>
    private bool Following(Activity activity, Inhabitant listener) =>
        Routes is null
            ? activity.Destination != listener.Position
            : Distance(activity.Destination, listener.Position) > ReachOf(activity.Action, listener);

    /// <summary>Personal space between inhabitants (content/behaviour/gaits.json spacing), or null.</summary>
    private Spacing? Space => _gaits.Data.Spacing;

    /// <summary>
    /// Distance at which an action can start: towards another inhabitant the upper conversation distance
    /// (W1691), else the action's reach.
    /// </summary>
    private double ReachOf(string action, Inhabitant? listener) =>
        listener is not null && Space is { } space && HandsOn?.Contains(action) != true ? space.ConversationMaxM : _actions.Timing(action).ReachM;

    /// <summary>
    /// Whether a step from <paramref name="from"/> to <paramref name="to"/> stays on walkable ground - and, A1502 (B2611),
    /// does not end inside a trunk or a rock (making room by the rock niche put one into the rock).
    /// </summary>
    // A3148: a short step (keeping apart, giving way, stepping aside) never ends on a cell nobody can stand on when it starts on one
    // that can be stood on - Connected lets an obstacle cell at the edge of an area through (A2414), and a push there left the one
    // pushed on a rock (IslandWalkTests, seed 7, beside a rock niche someone else used).
    public bool CanStep(Position from, Position to) => Walkable(from, to);

    /// <summary>
    /// A3185: whether a thing may be laid down at <paramref name="at"/> by one standing at <paramref name="from"/> - a cell one
    /// can stand on, in the same walkable area, out of every clearance (strictly: never in a rock, even for one who stands within).
    /// </summary>
    public bool FreeToLie(Position from, Position at) =>
        Routes is null || (Routes.Connected(from, at) && Routes.Standable(at) && Routes.Clear(at));

    private bool Walkable(Position from, Position to) =>
        Routes is null || (Routes.Connected(from, to) && Routes.KeepsOut(from, to) && (Routes.Standable(to) || !Routes.Standable(from)));

    /// <summary>
    /// W1691: an actor that arrived closer to its listener than the lower conversation distance steps back
    /// on the line between them (stays where it is when that is not walkable).
    /// </summary>
    private void KeepConversationDistance(Inhabitant actor, Inhabitant listener)
    {
        if (Space is not { } space)
        {
            return;
        }

        var dx = actor.Position.X - listener.Position.X;
        var dz = actor.Position.Z - listener.Position.Z;
        var distance = Math.Sqrt((dx * dx) + (dz * dz));
        if (distance >= space.ConversationMinM || distance < 1e-9)
        {
            return;
        }

        var back = new Position(listener.Position.X + (dx * space.ConversationMinM / distance), listener.Position.Z + (dz * space.ConversationMinM / distance));
        if (Walkable(actor.Position, back))
        {
            actor.Position = back;
        }
    }

    /// <summary>
    /// B2569 (Marcel W1688): a walker that has another inhabitant ahead within the look-ahead and closer to
    /// its line than the minimum separation steps to its RIGHT (relative to its walking direction this tick),
    /// in addition to its step; the one it walks to is no obstacle. Two walkers meeting head-on both step
    /// to their right and pass each other. Deterministic: no random draw.
    /// </summary>
    private void Yield(Inhabitant walker, Position from, Inhabitant? walkingTo)
    {
        if (Space is not { } space || space.YieldOffsetM <= 0)
        {
            return;
        }

        var dx = walker.Position.X - from.X;
        var dz = walker.Position.Z - from.Z;
        var length = Math.Sqrt((dx * dx) + (dz * dz));
        if (length < 1e-9)
        {
            return;
        }

        // Map x and z are the ground plane as the game shows it (x to the right, z towards the viewer), so
        // the right-hand side of the walking direction (ux, uz) is (-uz, ux).
        var (ux, uz) = (dx / length, dz / length);
        var (rx, rz) = (-uz, ux);
        var threatened = false;
        foreach (var other in OnTheGround)
        {
            if (ReferenceEquals(other, walker) || ReferenceEquals(other, walkingTo))
            {
                continue;
            }

            var ox = other.Position.X - from.X;
            var oz = other.Position.Z - from.Z;
            var along = (ox * ux) + (oz * uz);
            var aside = (ox * rx) + (oz * rz);
            if (along > 0 && along <= space.YieldLookaheadM && Math.Abs(aside) < space.MinSeparationM)
            {
                threatened = true;
                break;
            }
        }

        var right = new Position(walker.Position.X + (rx * space.YieldOffsetM), walker.Position.Z + (rz * space.YieldOffsetM));
        if (threatened && Walkable(walker.Position, right))
        {
            walker.Position = right;
        }
    }

    /// <summary>
    /// W1687: no inhabitant ends a move closer than the minimum separation to another. The one that moved
    /// goes to the free spot at exactly that distance beside the other that lies nearest to where it is
    /// heading (its target, else its own spot): eight directions around the other, starting with straight
    /// away from it, all walkable and clear of everyone else. Deterministic, square roots only (no trigonometry).
    /// </summary>
    private void Separate(Inhabitant mover)
    {
        if (Space is not { } space || space.MinSeparationM <= 0)
        {
            return;
        }

        var limit = space.MinSeparationM - 1e-9;
        var c = Math.Sqrt(0.5);
        for (var round = 0; round < 3; round++)
        {
            Inhabitant? other = null;
            foreach (var o in OnTheGround)
            {
                if (!ReferenceEquals(o, mover) && Distance(o.Position, mover.Position) < limit)
                {
                    other = o;
                    break;
                }
            }

            if (other is null)
            {
                return;
            }

            var anchor = AnchorOf(mover);
            var bx = mover.Position.X - other.Position.X;
            var bz = mover.Position.Z - other.Position.Z;
            var length = Math.Sqrt((bx * bx) + (bz * bz));
            (bx, bz) = length < 1e-9 ? (1.0, 0.0) : (bx / length, bz / length);
            (double X, double Z)[] directions =
            [
                (bx, bz),
                ((bx * c) - (bz * c), (bx * c) + (bz * c)),
                ((bx * c) + (bz * c), (bz * c) - (bx * c)),
                (-bz, bx),
                (bz, -bx),
                ((-bx * c) - (bz * c), (bx * c) - (bz * c)),
                ((bz * c) - (bx * c), (-bx * c) - (bz * c)),
                (-bx, -bz),
            ];
            Position? best = null;
            var bestDistance = double.MaxValue;
            foreach (var (x, z) in directions)
            {
                var spot = new Position(other.Position.X + (x * space.MinSeparationM), other.Position.Z + (z * space.MinSeparationM));
                if (!Walkable(mover.Position, spot) || !BesideNotBeyond(mover.Position, other.Position, spot) || Crowded(spot, mover, other, limit))
                {
                    continue;
                }

                if (StartedTargetOf(mover) is { } held && Distance(spot, held.Position) > held.Reach + 1e-9)
                {
                    // W1936: one whose action on a thing has begun stays within its reach; others give way.
                    continue;
                }

                var d = Distance(spot, anchor);
                if (d < bestDistance - 1e-9)
                {
                    (best, bestDistance) = (spot, d);
                }
            }

            if (best is not { } chosen)
            {
                return;
            }

            mover.Position = chosen;
        }
    }

    /// <summary>The thing of an action that has begun (and how near it must stay), or null (W1936).</summary>
    private (Position Position, double Reach)? StartedTargetOf(Inhabitant inhabitant) =>
        inhabitant.Activity is { RemainingTicks: not null, TargetId: { } id } activity && ResolveTarget(id)?.Thing is { } thing
            ? (thing.Position, ReachOf(activity.Action, null))
            : null;

    /// <summary>Whether an inhabitant with a begun action on a thing is within its reach (true without one).</summary>
    private bool InReachOfStartedTarget(Inhabitant inhabitant) =>
        StartedTargetOf(inhabitant) is not { } held || Distance(inhabitant.Position, held.Position) <= held.Reach + 1e-9;

    /// <summary>Whether anybody but the two stands closer to a spot than the limit.</summary>
    private bool Crowded(Position spot, Inhabitant mover, Inhabitant other, double limit)
    {
        foreach (var o in OnTheGround)
        {
            if (!ReferenceEquals(o, mover) && !ReferenceEquals(o, other) && Distance(o.Position, spot) < limit)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// W1695: a separation spot on the near side of the other (not past it), so the shown move never leads
    /// through the other: the spot lies no further along the line from the mover through the other than the
    /// other itself.
    /// </summary>
    private static bool BesideNotBeyond(Position mover, Position other, Position spot)
    {
        var (ax, az) = (other.X - mover.X, other.Z - mover.Z);
        return ((spot.X - other.X) * ax) + ((spot.Z - other.Z) * az) <= 1e-9;
    }

    /// <summary>Where an inhabitant is heading: its target's position, its activity's destination, or its own spot.</summary>
    private Position AnchorOf(Inhabitant inhabitant) =>
        inhabitant.Activity is not { } activity ? inhabitant.Position
            : activity.TargetId is { } id && ResolveTarget(id) is { } target ? target.Position
            : activity.Destination;

    /// <summary>
    /// A3162 (GWTL #52960): measurement only, never set in a world - the options of a routine choice as weighed, and the
    /// index of the chosen one (-1: none). An option that compares better than the chosen one was kept out by a rule.
    /// </summary>
    internal Action<Inhabitant, IReadOnlyList<Candidate>, int>? ChoiceSeen { get; set; }

    /// <summary>A3218: the family ties of an inhabitant (the family view: partners, parents, siblings, children, who has died); null = none known.</summary>
    public Func<string, IReadOnlyList<FamilyTie>>? FamilyOf { get; set; }

    /// <summary>A3218: the children the inhabitant would go back to now by the action, out of sight (for the decider's options).</summary>
    public IReadOnlyList<string> MissedFor(Inhabitant inhabitant, string action, long tick)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        ScratchForMissed(tick);
        return [.. _brain.MissedOptions(inhabitant, action, InSight(inhabitant), _scoring).Select(o => o.TargetId!)];
    }

    // A3231: the sleep place - between nightfall and bedtime, reached in time, only what it knows.
    private void ScratchForSleep(World world)
    {
        _scoringWorld = world;
        _scoring.BeforeBedtime ??= () => _scoringWorld is { } now && BeforeBedtime(now);
        _scoring.SleepSpot ??= (who, at, arrive, keep) => _scoringWorld is { } now ? SleepSpot(now, who, at, arrive, keep, !_scoring.SleepingAnyway) : null;
        _scoring.WarmsNow = WarmsNow;
        _scoring.FeltPlaces = FeltPlacesOf;
    }

    /// <summary>A3231: the sleep action of the inhabitant model (togetherness), or null.</summary>
    public string? SleepAction => _model.Togetherness?.SleepAction;

    /// <summary>
    /// A3231 (GWTL #55389): the sleep places with a target (an own child, a familiar one, a thing) the routine would offer the
    /// inhabitant now, with the spot it would lie down at - for the decider's options and, checked again, at its answer. Empty outside
    /// the time between nightfall and bedtime.
    /// </summary>
    public IReadOnlyList<(string Action, string TargetId, Position Spot)> SleepPlaceTargets(World world, Inhabitant inhabitant)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(inhabitant);
        var perceived = new List<WorldObject>();
        AddInAim(inhabitant, perceived);
        if (Routes is { } reachable)
        {
            perceived.RemoveAll(o => !reachable.Connected(inhabitant.Position, o.Position));
        }

        if (IsRemains is { } isRemains)
        {
            perceived.RemoveAll(o => isRemains(o));
        }

        ScratchForMissed(world.Tick);
        ScratchForSleep(world);
        return _brain.SleepPlaceTargets(inhabitant, perceived, InSight(inhabitant), _scoring, _model.Togetherness?.SleepPlaceOptions is { } most ? (int)most : 3);
    }

    /// <summary>
    /// A3266 (GWTL #57277): the remembered places the decider may choose now (<see cref="UtilityBrain.RememberedTargets"/>) - the same places as the
    /// routine's, from the inhabitant's own memory and belief.
    /// </summary>
    public IReadOnlyList<(string Action, string ThingId, PlaceMemory Place)> RememberedTargets(World world, Inhabitant inhabitant, double needBelow, int most)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(inhabitant);
        if (inhabitant.Places.Count == 0)
        {
            return [];
        }

        var perceived = new List<WorldObject>();
        AddInAim(inhabitant, perceived);
        if (Routes is { } reachable)
        {
            perceived.RemoveAll(o => !reachable.Connected(inhabitant.Position, o.Position));
        }

        if (IsRemains is { } isRemains)
        {
            perceived.RemoveAll(o => isRemains(o));
        }

        _scoring.Feels = Feels;
        _scoring.ExpectsSoon = ExpectsSoon;
        ScratchForSleep(world);
        ScratchForMissed(world.Tick);
        return _brain.RememberedTargets(inhabitant, perceived, SearchesGivenUp(world, inhabitant), _scoring, needBelow, most);
    }

    /// <summary>
    /// A3327 (GWTL #57894): what in sight the inhabitant believes to help against its pressing needs (<see cref="UtilityBrain.HelpInSight"/>)
    /// and can get at: a way leads there and it does not hang too high for its hands, both of which it sees; never a body or a grave.
    /// </summary>
    public IReadOnlyList<(string Action, string ThingId)> HelpInSight(World world, Inhabitant inhabitant, IReadOnlyList<WorldObject> things, IReadOnlyCollection<string> needs, double needBelow, Func<string, WorldObject, bool> possible)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(inhabitant);
        ArgumentNullException.ThrowIfNull(possible);
        _scoring.Feels = Feels;
        _scoring.ExpectsSoon = ExpectsSoon;
        ScratchForSleep(world);
        ScratchForMissed(world.Tick);
        return _brain.HelpInSight(inhabitant, things, needs, needBelow, (action, thing) => possible(action, thing) && GetsAt(inhabitant, action, thing), _scoring);
    }

    /// <summary>
    /// A3327, A3365: whether the inhabitant can get at a thing for this action, as far as it sees: a way leads there and it does not hang too
    /// high for its hands; never a body or a grave.
    /// </summary>
    public bool GetsAt(Inhabitant inhabitant, string action, WorldObject thing)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        ArgumentNullException.ThrowIfNull(thing);
        return IsRemains?.Invoke(thing) != true && !HangsTooHigh(inhabitant, action, thing) && Routes?.Connected(inhabitant.Position, thing.Position) != false;
    }

    // Beyond the reach of the hands for an action that needs them; up in a crown the reach grows by the height climbed.
    private bool HangsTooHigh(Inhabitant inhabitant, string action, WorldObject thing) =>
        _model.Reach is { } reach && AboveCm?.Invoke(thing.Id) is { } above
        && above > reach.HeightCm + (UpCm?.Invoke(inhabitant, thing) ?? 0)
        && reach.Actions.Contains(action, StringComparer.Ordinal);

    /// <summary>A3266: where the inhabitant still remembers the thing, or null when going there leads nowhere any more (<see cref="UtilityBrain.StillRemembered"/>).</summary>
    public Position? StillRemembered(World world, Inhabitant inhabitant, string thingId)
    {
        ArgumentNullException.ThrowIfNull(world);
        ScratchForMissed(world.Tick);
        return _brain.StillRemembered(inhabitant, thingId, _scoring);
    }

    /// <summary>The searches given up for now: running longer than the data's hours without an end (search_give_up_hours).</summary>
    private HashSet<string> SearchesGivenUp(World world, Inhabitant inhabitant)
    {
        var giveUpTicks = (long)(_brain.Weights.SearchGiveUpHours * _ticksPerHour);
        return inhabitant.SearchSince.Where(s => world.Tick - s.Value >= giveUpTicks).Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
    }

    private void ScratchForMissed(long tick)
    {
        _scoring.KinToLookAfter = FamilyOf is null ? null : KinToLookAfter;
        _scoring.NeedAsSeen = Signs is null ? null : NeedAsSeen; // A3220
        _scoring.InhabitantById ??= id => TryGet(id, out var who) ? who : null;
        _scoring.KnowsDeath = KnowsDeath; // A3261
        _scoring.Walkable = Routes is { } walk ? walk.Connected : null;
        _scoring.Clock = (tick, _ticksPerHour);
        _scoring.UnreachedWeight = _brain.Weights.Repetition?.OutOfReach is { Enabled: true } ? UnreachedWeight : null; // A3318
    }

    /// <summary>
    /// A3218 (GWTL #54360/#54382 point 4): the children an inhabitant looks after - its own living children, and, while neither
    /// parent of a child lives, its living grandchildren and younger siblings (Own false; the data's kin_stages decide whether it
    /// may). Facts of the family, nothing of where they are or how they fare.
    /// </summary>
    internal IReadOnlyList<(string Id, bool Own)> KinToLookAfter(Inhabitant inhabitant)
    {
        if (FamilyOf is not { } familyOf)
        {
            return [];
        }

        var ties = familyOf(inhabitant.Id);
        var kin = new List<(string Id, bool Own)>();
        bool Orphan(string child) => familyOf(child).Where(t => t.Relation == Family.FamilyTreeView.Parent).All(t => t.Deceased);
        foreach (var tie in ties)
        {
            if (tie.Deceased)
            {
                continue;
            }

            if (tie.Relation == Family.FamilyTreeView.Child)
            {
                kin.Add((tie.Other, true));
            }
            else if (tie.Relation == Family.FamilyTreeView.Sibling && Orphan(tie.Other))
            {
                kin.Add((tie.Other, false));
            }
        }

        foreach (var child in ties.Where(t => t.Relation == Family.FamilyTreeView.Child))
        {
            foreach (var grandchild in familyOf(child.Other).Where(t => t.Relation == Family.FamilyTreeView.Child && !t.Deceased && Orphan(t.Other)))
            {
                kin.Add((grandchild.Other, false));
            }
        }

        return kin;
    }

    private Activity? Choose(World world, Inhabitant inhabitant)
    {
        // B2680: at bedtime an awake inhabitant lies down, unless a pressing need keeps it awake (B2681)
        // or crying woke it in this very tick (A3324): then it weighs this once, sleeping on among the rest.
        // Nor does whoever the player waits for a word from (A3366): asleep its answer would be left out.
        var talking = _model.Togetherness?.WokenWeighsFirst == true && PlayerWaitsFor?.Invoke(inhabitant.Id) == true;
        if (!talking && !_wokenNow.Contains(inhabitant.Id) && AtBedtime(world) && _model.Togetherness?.SleepAction is { } bed && PressingBelowNeglect(inhabitant, bed) is null)
        {
            return new Activity(bed, null, inhabitant.Position, null);
        }

        // The radius of the data stays the measure for walking (distance falloff, a random spot nearby);
        // what the inhabitant can aim at ends where the weather lets it see, known places aside (B2594, InAim).
        var radius = _brain.Weights.PerceptionRadiusM;
        // On a map only what can be walked to counts (B2 R10): things beyond deep water or cliffs are no goals.
        var perceived = _aim;
        perceived.Clear();
        AddInAim(inhabitant, perceived);
        if (Routes is { } reachable)
        {
            var kept = 0;
            for (var i = 0; i < perceived.Count; i++)
            {
                if (reachable.Connected(inhabitant.Position, perceived[i].Position))
                {
                    perceived[kept++] = perceived[i];
                }
            }

            perceived.RemoveRange(kept, perceived.Count - kept);
        }

        LookedWhereRemembered(world, inhabitant, perceived); // A3261

        // Looking further away gives up after the data's hours, until the need is met or something that
        // seems as good is in sight again (review GW3 #118: no endless search for what is gone).
        var givenUp = SearchesGivenUp(world, inhabitant);
        var searching = new HashSet<string>(StringComparer.Ordinal);
        // The options as the brain makes them, not sorted: the best one that the rules below let through is
        // looked for (UtilityBrain.Compare is the order a sorted list would have), and a rule is asked only
        // about an option that would be the best so far.
        _scoring.Feels = Feels;
        _scoring.ExpectsSoon = ExpectsSoon; // A3158
        ScratchForSleep(world); // A3231
        _scoring.SearchFactor = SearchFactor;
        _scoring.HasToPass ??= (teller, listener, action) => Knowledge is { } known && PassableBelief(known, teller, listener, action, ListensToWords(listener)) is not null; // A1391 PR5, A3220
        _scoring.TypeOfThing ??= id => _objects.TryGet(id, out var thing) ? thing.TypeId : null; // A3156
        ScratchForMissed(world.Tick); // A3218
        if (IsRemains is { } isRemains)
        {
            perceived.RemoveAll(o => isRemains(o)); // A1392 PR2: the routine never takes a body or a grave as target
        }

        SeeUnreached(world, inhabitant, perceived);
        var options = _brain.Candidates(inhabitant, perceived, givenUp, searching, _brain.AimsAtInhabitants ? InSight(inhabitant) : null, _scoring);
        if (RuntimeNeeds is { Added.Count: > 0 } runtime)
        {
            // A1372: the needs inventions brought, for the things of their type in sight (data: runtime_need).
            _brain.AddRuntimeNeeds(inhabitant, perceived, runtime.Added, options);
        }

        // A1744: under a shelter in rain or cold, what leads out of it weighs less (body data).
        WeighLeavingShelter(world, inhabitant, options);

        // A1391 PR4 (B9 R12): its own habits of the time of day weigh more (from its imprinting, never a plan).
        WeighHabits(world, inhabitant, options);

        // A1392 PR4 (R14): after a pain it already knew, what it did then weighs less for a while (pain data).
        WeighFruitless(world, inhabitant, options); // A3121: where it brought nothing counts behind
        WeighUnreached(inhabitant, options); // A3318: what it could not get at counts far behind

        if (CarefulFactor is { } careful)
        {
            for (var i = 0; i < options.Count; i++)
            {
                var factor = careful(inhabitant.Id, options[i].Action, world.Tick);
                if (factor != 1.0)
                {
                    options[i] = options[i] with { Score = options[i].Score * factor };
                }
            }
        }


        // W1696: an action resting after repeats without effect is not chosen, and nothing is done in its
        // place that no need asks for (score 0): the inhabitant then just stands there instead of being
        // sent off on a stroll that leads it away from water and food.
        var resting = false;
        for (var i = 0; i < options.Count && inhabitant.Resting.Count > 0 && !resting; i++)
        {
            resting = Rests(inhabitant, options[i].Action, options[i].TargetId, world.Tick);
        }

        if (inhabitant.SearchSince.Count > 0)
        {
            foreach (var over in inhabitant.SearchSince.Keys.Where(k => !searching.Contains(k)).ToList())
            {
                inhabitant.SearchSince.Remove(over);
            }
        }

        // W1595: what the inhabitant asked about is not eaten (or drunk …) before the answer comes.
        var waitFor = Knowledge is { WaitWhileQuestionOpen.Count: > 0 } knowledge && QuestionOpen is not null ? knowledge.WaitWhileQuestionOpen : null;
        // B2681: a pressing need keeps it from lying down to sleep (it would be woken at once).
        var sleepAction = _model.Togetherness?.SleepAction;
        var keptAwake = sleepAction is not null && (talking || PressingBelowNeglect(inhabitant, sleepAction) is not null);
        bool Allowed(in Candidate o) =>
            PhaseAllows?.Invoke(inhabitant, o.Action) != false
            && Offerable(world, inhabitant, o.Action, o.TargetId)
            && Handable(inhabitant, o)
            && !(keptAwake && string.Equals(o.Action, sleepAction, StringComparison.Ordinal))
            && (!resting || (!Rests(inhabitant, o.Action, o.TargetId, world.Tick) && o.Score > 0))
            && (waitFor is null
                || o.TargetId is null
                || !waitFor.Contains(o.Action)
                || !_objects.TryGet(o.TargetId, out var thing)
                || !QuestionOpen!(inhabitant.Id, thing.TypeId));

        // B2-6 R14: an action at the frontier is an option only while its score counts and land the
        // inhabitant has not seen can be reached on foot (never on worlds without a map). The frontier is
        // looked for only when such an action would be chosen, so the search is paid once per walk.
        Position? frontier = null;
        var atFrontier = true;
        int chosen;
        while (true)
        {
            chosen = -1;
            for (var i = 0; i < options.Count; i++)
            {
                var o = options[i];
                if ((chosen < 0 || UtilityBrain.Compare(o, i, options[chosen], chosen) < 0) && (atFrontier || !AtFrontier(o.Action)) && Allowed(o))
                {
                    chosen = i;
                }
            }

            if (chosen < 0)
            {
                ChoiceSeen?.Invoke(inhabitant, options, -1);
                return null;
            }

            if (!AtFrontier(options[chosen].Action))
            {
                break;
            }

            frontier = options[chosen].Score > 0 ? FrontierOf?.Invoke(inhabitant) : null;
            if (frontier is not null)
            {
                break;
            }

            // No unseen land to walk to: the actions at the frontier are no options, the next best is looked for.
            atFrontier = false;
        }

        ChoiceSeen?.Invoke(inhabitant, options, chosen);
        var best = options[chosen];
        if (sleepAction is not null && string.Equals(best.Action, sleepAction, StringComparison.Ordinal) && best.TargetId is null && best.Destination is null
            && best.SearchFor is null && _brain.SleepWhere(inhabitant, perceived, InSight(inhabitant), _scoring) is { } sleepAt)
        {
            // GWTL #56021/#56023: it goes to sleep anyway (the plain sleep won, at any hour) - then it chooses WHERE: a place it knows
            // and reaches, or here.
            best = best with { Destination = sleepAt };
        }
        if (best.SearchFor is { } search)
        {
            inhabitant.SearchSince.TryAdd(search, world.Tick);
        }

        if (best.TargetId is not null && best.TargetId == inhabitant.Held && PutsAway(best.Action))
        {
            // A2396 (B2540): putting away - to its own place; the first time, where it stands becomes that place.
            inhabitant.OwnPlace ??= inhabitant.Position;
            return new Activity(best.Action, best.TargetId, inhabitant.OwnPlace.Value, null);
        }

        if (best.Destination is { } remembered)
        {
            // A3218: towards where it saw the other last (its own memory); once it sees it again the walk follows it (Act).
            return new Activity(best.Action, best.TargetId, remembered, null);
        }

        if (best.TargetId is not null && ResolveTarget(best.TargetId) is { } target)
        {
            // A thing, or another inhabitant where it is seen now (W1744); the walk follows them (Act). A3156: with the thing to hand over.
            return new Activity(best.Action, best.TargetId, target.Position, null, Partners: best.Partner is { } partner ? [partner] : null);
        }

        // Actions without a target happen here or, if the data says so, at a random spot nearby
        // (drawn from the inhabitant's own stream).
        var destination = inhabitant.Position;
        if (frontier is { } edge && AtFrontier(best.Action))
        {
            destination = edge;
        }
        else if (_actions.Timing(best.Action).RandomNearby)
        {
            var rng = world.Random.Get($"inhabitant/{inhabitant.Id}/wander");
            destination = new Position(
                inhabitant.Position.X + (((rng.NextDouble() * 2.0) - 1.0) * radius),
                inhabitant.Position.Z + (((rng.NextDouble() * 2.0) - 1.0) * radius));
            if (Routes is not null && !Routes.Connected(inhabitant.Position, destination))
            {
                // A spot in the sea or beyond a cliff: stay here instead (no search for the impossible).
                destination = inhabitant.Position;
            }
        }

        return new Activity(best.Action, null, destination, null);
    }

    /// <summary>
    /// A3261 (GWTL #55621 point 3, #56505): standing where it remembers something (search_arrived_m), the inhabitant sees whether it is
    /// there - its own finding out, the search walks to its memory, never to the truth. A thing it remembers there and does not see
    /// (not in its aim) is forgotten, so the next remembered place leads; another inhabitant it last saw there and does not see makes the
    /// spot fruitless for the search (repetition.fruitless forget_hours). Without search_arrived_m nothing changes.
    /// </summary>
    private void LookedWhereRemembered(World world, Inhabitant inhabitant, List<WorldObject> aim)
    {
        if (_brain.Weights.SearchArrivedM is not { } arrived)
        {
            return;
        }

        var near = arrived * arrived;
        List<string>? gone = null;
        foreach (var (objectId, place) in inhabitant.Places)
        {
            if (DistanceSquared(inhabitant.Position, place.Position) <= near && !aim.Exists(o => string.Equals(o.Id, objectId, StringComparison.Ordinal)))
            {
                (gone ??= []).Add(objectId);
            }
        }

        foreach (var objectId in gone ?? [])
        {
            inhabitant.Places.Remove(objectId);
        }

        if (_brain.LastSeenSearches.Count == 0 || _brain.Weights.Repetition?.Fruitless is not { } fruitless || inhabitant.LastSeen.Count == 0)
        {
            return;
        }

        List<Inhabitant>? inSight = null;
        foreach (var (otherId, seen) in inhabitant.LastSeen)
        {
            if (DistanceSquared(inhabitant.Position, seen.Position) > near)
            {
                continue;
            }

            inSight ??= InSight(inhabitant);
            if (inSight.Exists(o => string.Equals(o.Id, otherId, StringComparison.Ordinal)))
            {
                continue;
            }

            foreach (var search in _brain.LastSeenSearches)
            {
                inhabitant.Fruitless.RemoveAll(f => f.TargetId == otherId && string.Equals(f.Action, search, StringComparison.Ordinal));
                inhabitant.Fruitless.Add(new FruitlessTarget(search, otherId, world.Tick + Math.Max(1, (long)Math.Round(fruitless.ForgetHours * _ticksPerHour))));
            }
        }
    }

    /// <summary>
    /// The other inhabitants the routine may aim at (W1744): those the inhabitant sees right now
    /// (<see cref="SightRadiusM"/>) and, on a map, can walk to; in id order. Who of them is familiar and
    /// awake is the brain's question.
    /// </summary>
    private List<Inhabitant> InSight(Inhabitant inhabitant)
    {
        var sight = SightRadiusMAt(inhabitant.Position);
        var seen = new List<Inhabitant>();
        foreach (var other in _ordered)
        {
            if (!ReferenceEquals(other, inhabitant) && DistanceSquared(inhabitant.Position, other.Position) <= sight * sight
                && (Routes is null || Routes.Connected(inhabitant.Position, other.Position)))
            {
                seen.Add(other);
            }
        }

        return seen;
    }

    /// <summary>
    /// A3218 (GWTL #54626): for the lines that count from near (missed_since), each inhabitant notes when it is within the
    /// lines' arrived_m of each child it looks after - only children of the lines' stages (GWTL #54861 (2): one who grows out
    /// of them drops out, so the save and hash do not grow with every grown child). A child it has no time for yet (newly born
    /// to it, an older save) counts from now. GWTL #54861 (1): it starts from the living children of those stages (mostly
    /// none to a few - none, and it is done) and finds their carers from them, not every inhabitant's whole family each tick.
    /// </summary>
    private void NoteNear(World world)
    {
        if (_brain.NearM is not { } nearM || FamilyOf is not { } familyOf)
        {
            return;
        }

        var stages = _brain.NearStages;
        Dictionary<string, List<Inhabitant>>? caredFor = null;
        foreach (var child in _ordered)
        {
            if (stages is not null && (child.LifeStage is not { } stage || !stages.Contains(stage)))
            {
                continue;
            }

            foreach (var carer in CarersOf(child.Id, familyOf))
            {
                caredFor ??= new Dictionary<string, List<Inhabitant>>(StringComparer.Ordinal);
                if (!caredFor.TryGetValue(carer, out var children))
                {
                    caredFor[carer] = children = [];
                }

                children.Add(child);
            }
        }

        var squared = nearM * nearM;
        foreach (var inhabitant in _ordered)
        {
            if (caredFor?.GetValueOrDefault(inhabitant.Id) is not { } children)
            {
                inhabitant.LastNear.Clear(); // looks after no child of the stages (any more)
                continue;
            }

            foreach (var child in children)
            {
                if (DistanceSquared(inhabitant.Position, child.Position) <= squared || !inhabitant.LastNear.ContainsKey(child.Id))
                {
                    inhabitant.LastNear[child.Id] = world.Tick;
                }
            }

            if (inhabitant.LastNear.Count > children.Count)
            {
                foreach (var gone in inhabitant.LastNear.Keys.Where(k => !children.Any(c => c.Id == k)).ToList())
                {
                    inhabitant.LastNear.Remove(gone); // grown out of the stages, or no longer living
                }
            }
        }
    }

    // A3218: who looks after a child - the same ties as KinToLookAfter, seen from the child: its living parents; while neither
    // parent lives, its living siblings and grandparents.
    private static IEnumerable<string> CarersOf(string child, Func<string, IReadOnlyList<FamilyTie>> familyOf)
    {
        var ties = familyOf(child);
        var parents = ties.Where(t => t.Relation == Family.FamilyTreeView.Parent).ToList();
        foreach (var parent in parents.Where(p => !p.Deceased))
        {
            yield return parent.Other;
        }

        if (parents.Any(p => !p.Deceased))
        {
            yield break;
        }

        foreach (var sibling in ties.Where(t => t.Relation == Family.FamilyTreeView.Sibling && !t.Deceased))
        {
            yield return sibling.Other;
        }

        foreach (var parent in parents)
        {
            foreach (var grandparent in familyOf(parent.Other).Where(t => t.Relation == Family.FamilyTreeView.Parent && !t.Deceased))
            {
                yield return grandparent.Other;
            }
        }
    }

    /// <summary>
    /// A1691 (B5 R35): every inhabitant notes where it sees each other one now (place and tick) - its own last-seen
    /// memory, saved and hashed. The sight is the observer's where it stands (light, weather), taken once per observer.
    /// </summary>
    private void SeeEachOther(World world)
    {
        if (_ordered.Count < 2)
        {
            return;
        }

        foreach (var observer in _ordered)
        {
            var sight = SightRadiusMAt(observer.Position);
            var squared = sight * sight;
            foreach (var other in _ordered)
            {
                if (!ReferenceEquals(other, observer) && DistanceSquared(observer.Position, other.Position) <= squared)
                {
                    observer.LastSeen[other.Id] = new SeenAt(other.Position, world.Tick);
                    GiveNickname(world, observer, other); // A3176 (R11.3): a stranger gets a feature nickname at first sight
                }
            }
        }
    }

    /// <summary>Whether an inhabitant sees another right now: within the sight of this tick (B2594).</summary>
    private bool Sees(Inhabitant inhabitant, Inhabitant other)
    {
        var sight = SightRadiusMAt(inhabitant.Position);
        return DistanceSquared(inhabitant.Position, other.Position) <= sight * sight;
    }

    private bool MoveTowards(World world, Inhabitant inhabitant, Position destination, double reach)
    {
        if (Routes is { } routes && inhabitant.Activity is { } activity)
        {
            return FollowRoute(world, inhabitant, activity, routes, destination, reach);
        }

        var dx = destination.X - inhabitant.Position.X;
        var dz = destination.Z - inhabitant.Position.Z;
        var distance = Math.Sqrt((dx * dx) + (dz * dz));
        if (distance <= reach)
        {
            return true;
        }

        var step = StepOf(inhabitant);
        var travel = Math.Min(step, distance - reach);
        inhabitant.Position = new Position(inhabitant.Position.X + (dx * travel / distance), inhabitant.Position.Z + (dz * travel / distance));
        return distance - travel <= reach;
    }

    /// <summary>
    /// A1790: how far short of a route's last point the walker may stop - so that it is still within reach of the
    /// destination. The last point is the destination itself (the full reach), or a point in front of a trunk or a rock
    /// the walk goes to (less by how far that point lies from it).
    /// </summary>
    private static double LastStop(IReadOnlyList<Position> route, Position destination, double reach) =>
        route.Count > 0 ? Math.Max(0, reach - Distance(route[^1], destination)) : reach;

    /// <summary>
    /// Walks along the route to the destination (B2 R10): the route is searched once when the walk starts
    /// and kept in the activity (saved and hashed, so a loaded game walks on identically); speed follows
    /// the ground (shallow water, slopes). No route: the action is cancelled with the reason.
    /// <para>
    /// A walker that was pushed off its route (giving way, keeping apart) may have its next waypoint beyond
    /// ground nobody can walk on. A step that would end there is not taken: the way is searched anew from
    /// where the walker stands (a new route begins with a neighbouring cell, so its first step stays on
    /// walkable ground). Without this the walker stood on a blocked cell, from where nothing can be walked to.
    /// The search is bounded: one new route per step, and if the first step of a route just searched would
    /// leave the walkable ground as well, the walk is cancelled (<see cref="NoWalkableStep"/>). A new search
    /// from the same spot would find the same route, so trying again tick after tick could only loop.
    /// </para>
    /// </summary>
    private bool FollowRoute(World world, Inhabitant inhabitant, Activity activity, Map.IRouteFinder routes, Position destination, double reach)
    {
        if (Distance(inhabitant.Position, destination) <= reach)
        {
            return true;
        }

        var from = inhabitant.Position;
        var route = activity.Route;
        var kept = route is not null;
        if (route is null && (route = FindRoute(world, inhabitant, activity, routes, destination)) is null)
        {
            return false;
        }

        var budget = StepOf(inhabitant) * routes.SpeedFactor(from);
        var (position, ahead, arrived) = Step(inhabitant, from, route, budget, LastStop(route, destination, reach), routes);
        if (OnWalkableGround(routes, from) && !routes.Connected(from, position))
        {
            if (kept)
            {
                if ((route = FindRoute(world, inhabitant, activity, routes, destination)) is null)
                {
                    return false;
                }

                (position, ahead, arrived) = Step(inhabitant, from, route, budget, LastStop(route, destination, reach), routes);
            }

            if (!routes.Connected(from, position))
            {
                Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, activity.TargetId) { Detail = NoWalkableStep });
                inhabitant.Activity = null;
                return false;
            }
        }

        inhabitant.Position = position;
        inhabitant.Activity = activity with { Route = ahead };
        return arrived || Distance(inhabitant.Position, destination) <= reach;
    }

    /// <summary>
    /// One tick's walk along a route: where it ends, the waypoints still ahead and whether it arrived.
    /// <para>
    /// A waypoint somebody stands on cannot be reached: the minimum separation keeps the walker off it, and
    /// heading for it again and again it circled the one standing there until they left (W1744, seed 42:
    /// seven hours around a sleeping partner on the way to food). So the walk leaves out a waypoint
    /// somebody stands on - never the last one, the destination - and passes beside, kept apart by the
    /// rules of personal space. If that step would leave the walkable ground, the route is walked as it is.
    /// </para>
    /// <para>
    /// Only the waypoints this step heads for are looked at (the next one and those it passes with its
    /// budget), not the whole route: the cost per walker and tick stays a handful of waypoints times the
    /// inhabitants, whatever the length of the route, and a place far ahead is judged when the walker gets
    /// there, not by who stands on it now.
    /// </para>
    /// <para>
    /// A waypoint left out is gone from the kept route, also when the one standing there leaves a tick
    /// later; the walker does not turn back to it. (Only a step that keeping clear shortened puts the route
    /// of before the step back, see <see cref="Advance"/>.) That is safe because a waypoint is nothing the
    /// walk has to touch: the waypoints still ahead are the same cells of the same route, and every step
    /// towards the next of them is checked where it lands - never on ground nobody can walk on, else the
    /// route as it is or a new search (<see cref="FollowRoute"/>).
    /// </para>
    /// </summary>
    private (Position Position, IReadOnlyList<Position> Ahead, bool Arrived) Step(Inhabitant walker, Position from, IReadOnlyList<Position> route, double budget, double reach, Map.IRouteFinder routes)
    {
        if (Space is { MinSeparationM: > 0 } space)
        {
            var limit = space.MinSeparationM - 1e-9;
            var leftOut = false;
            bool Taken(Position point)
            {
                foreach (var other in OnTheGround)
                {
                    if (!ReferenceEquals(other, walker) && Distance(other.Position, point) < limit && !Walking(other))
                    {
                        leftOut = true;
                        return true;
                    }
                }

                return false;
            }

            var beside = Along(from, route, budget, reach, Taken);
            if (!leftOut || routes.Connected(from, beside.Position))
            {
                return (beside.Position, [.. route.Skip(beside.Next)], beside.Arrived);
            }
        }

        var (position, next, arrived) = Along(from, route, budget, reach, null);
        return (position, [.. route.Skip(next)], arrived);
    }

    /// <summary>
    /// Whether a position lies on ground that can be walked on (a cell of a walkable area). Somebody who
    /// stands elsewhere (an older save) is let walk off it.
    /// </summary>
    private static bool OnWalkableGround(Map.IRouteFinder routes, Position position) => routes.Connected(position, position);

    /// <summary>Searches the route to the destination; without one the action is cancelled with the reason and null returned.</summary>
    private IReadOnlyList<Position>? FindRoute(World world, Inhabitant inhabitant, Activity activity, Map.IRouteFinder routes, Position destination)
    {
        world.Probe?.Enter(PartRoute);
        var found = routes.Find(inhabitant.Position, destination);
        world.Probe?.Leave(PartRoute);
        if (found.Status == Map.PathStatus.Found)
        {
            return found.Waypoints;
        }

        Report(new WorldEvent(ActionCancelled, world.Tick, inhabitant.Id, activity.Action, activity.TargetId)
        {
            Detail = found.Status == Map.PathStatus.Unreachable ? Unreachable : NoRouteInBudget,
        });
        if (activity.TargetId is { } id && _objects.TryGet(id, out var thing))
        {
            RememberUnreached(world, inhabitant, thing, null, inhabitant.Position);
        }

        inhabitant.Activity = null;
        return null;
    }

    /// <summary>
    /// One tick's walk along the waypoints with the given budget in metres: where it ends, how many waypoints
    /// lie behind it (reached, or left out) and whether the last one was reached (within the reach). A
    /// waypoint the walk is about to head for is left out when <paramref name="taken"/> says so (never the
    /// last one); waypoints beyond what the budget reaches are not asked about.
    /// </summary>
    private static (Position Position, int Next, bool Arrived) Along(Position position, IReadOnlyList<Position> route, double budget, double reach, Func<Position, bool>? taken)
    {
        var next = 0;
        var arrived = false;
        while (budget > 1e-9 && next < route.Count)
        {
            if (taken is not null && next < route.Count - 1 && taken(route[next]))
            {
                next++;
                continue;
            }

            var point = route[next];
            var last = next == route.Count - 1;
            var stop = last ? reach : 0.0;
            var distance = Distance(position, point);
            var travel = Math.Min(budget, Math.Max(0.0, distance - stop));
            if (distance > 0)
            {
                position = new Position(
                    position.X + ((point.X - position.X) * travel / distance),
                    position.Z + ((point.Z - position.Z) * travel / distance));
            }

            budget -= travel;
            if (distance - travel <= stop + 1e-9)
            {
                next++;
                arrived = last;
            }
            else
            {
                break;
            }
        }

        return (position, next, arrived);
    }

    /// <summary>Metres the inhabitant walks this tick on flat ground, by its gait (data, F5264).</summary>
    // B5 R6: the comfort pace applies to the inhabitant being updated in this tick (Act runs in that loop); asked for
    // anyone else (planning a route budget outside the loop) the pace factor is 1 (review GW3 #435).
    private double StepOf(Inhabitant inhabitant) => _gaits.MetresPerTick(GaitOf(inhabitant) ?? _gaits.Data.DefaultGait) * PaceFactor(inhabitant);

    private static double Distance(Position a, Position b) => Math.Sqrt(((b.X - a.X) * (b.X - a.X)) + ((b.Z - a.Z) * (b.Z - a.Z)));

    /// <summary>A1384 (R18): the duration of an action by the actor's skill level (the data's table; as it is without one).</summary>
    private long SkilledDuration(Inhabitant inhabitant, string action, long ticks)
    {
        if (_actions.Skilled(action) is not { Duration: { } curve } skilled || SkillLevel is not { } levelOf)
        {
            return ticks;
        }

        return Math.Max(1, (long)Math.Round(ticks * curve.At(levelOf(inhabitant.Id, skilled.Skill)) / 1000.0, MidpointRounding.AwayFromZero));
    }

    /// <summary>
    /// A1384 (R18): whether the try worked - the skill table's chance at the actor's level against a roll of the seed, the
    /// actor, the action, the target and the tick (no random stream: the same in a replay and after a load). True without one.
    /// </summary>
    private bool Worked(World world, Inhabitant inhabitant, Activity activity)
    {
        if (_actions.Skilled(activity.Action) is not { Chance: { } curve } skilled || SkillLevel is not { } levelOf)
        {
            return true;
        }

        var hash = 14695981039346656037UL ^ world.Seed;
        foreach (var c in inhabitant.Id + "|" + activity.Action + "|" + activity.TargetId)
        {
            hash = (hash ^ c) * 1099511628211UL;
        }

        hash = (hash ^ (ulong)world.Tick) * 1099511628211UL;
        hash ^= hash >> 29;
        return (hash % 1_000_000UL) / 1000.0 < curve.At(levelOf(inhabitant.Id, skilled.Skill));
    }

    /// <summary>
    /// A1380 N4: the effect rules whose required property the target has right now (<see cref="Lacks"/>: a spring that ran
    /// dry lacks its water, wet fuel its burning) - the others bring nothing this time. All of them without the hook.
    /// </summary>
    private IReadOnlyList<EffectRule> Present(World world, IReadOnlyList<EffectRule> applying, WorldObject? target)
    {
        if (Lacks is not { } lacks || target is null || applying.Count == 0)
        {
            return applying;
        }

        var present = applying.Where(r => r.RequiresProperty is not { } property || !lacks(world, target, property)).ToList();
        return present.Count == applying.Count ? applying : present;
    }

    /// <summary>
    /// Applies the action's effects; true if a need, a mood or the will to live changed (by at least the data's min_effect) or the target was used up.
    /// With <paramref name="effectsDone"/> (a gradual action, B2681) the effects were applied while it lasted; it counts as
    /// changed when they are large enough to be an effect at all.
    /// </summary>
    private bool Finish(World world, Inhabitant inhabitant, Activity activity, WorldObject? target, bool effectsDone = false)
    {
        // A1384 (R18): a try that did not work (the skill table's chance) brings none of the action's effects.
        var applying = Worked(world, inhabitant, activity) ? Present(world, _actions.Applying(activity.Action, target?.TypeId), target) : [];
        var changed = false;
        var least = Math.Max(_brain.Weights.Repetition?.MinEffect ?? 0, double.Epsilon);

        // A3232 (GWTL #54711): all effects by how much is used - a small cup gives a small drink. For a whole portion and every other thing 1.
        var share = target is not null && applying.Any(r => r.ConsumesTarget) && Containers is { } amounts ? amounts.ShareOfUse(target) : 1;

        // A1390 PR4: an effect only for the listener (care feeds the baby) does not reach the actor.
        foreach (var effect in applying.SelectMany(r => r.Effects).Where(e => e.ListenerOnly != true))
        {
            changed |= effectsDone ? Math.Abs(effect.Delta) >= least : Apply(inhabitant, effect, effect.Delta * share) >= least;
        }

        if (target is not null)
        {
            changed |= FillRuntimeNeeds(world, inhabitant, activity.Action, target.TypeId);
            var missing = MissedBelief(inhabitant, activity.Action, target.TypeId); // before the outcome corrects the belief
            Learn(world, inhabitant, activity.Action, target.TypeId);
            if (Knowledge?.Looking is { } looking && string.Equals(activity.Action, looking.Action, StringComparison.Ordinal))
            {
                Look(world, inhabitant, looking, target);
            }
            if (applying.Any(r => r.ConsumesTarget))
            {
                _objects.UseUp(target.Id);
                changed = true;
            }
            else if (applying.Count > 0 && Knowledge?.Looking is { } memory)
            {
                // B2594: a thing the inhabitant has used and that is still there is a place it knows, like
                // one it has looked at: it finds its way back to it when the weather hides it.
                inhabitant.RememberPlace(target.Id, new PlaceMemory(target.TypeId, target.Position, world.Tick), PlaceMemoryMax(memory, inhabitant));
            }

            // Only a thing the data let it take (a rule of the action fits its truth, e.g. portable) goes into the hand.
            changed |= (applying.Count > 0 || _actions.Timing(activity.Action) is { Releases: true } or { Unwears: true } || ScoopAt(world, inhabitant, activity.Action, target) is not null)
                && HoldOrRelease(world, inhabitant, activity.Action, target);
            if (!TriedAsContainer(world, inhabitant, activity.Action, target, applying.Count > 0) && !changed && missing is not null)
            {
                Report(new WorldEvent(DidNotWork, world.Tick, inhabitant.Id, activity.Action, target.Id) { TargetType = target.TypeId, Detail = missing });
            }

            if (activity.Partners is { Count: > 0 })
            {
                // A1379: fuel into a fire, else things used together (B2687).
                if (_actions.Timing(activity.Action).Feeds)
                {
                    changed |= Feeding?.Invoke(world, inhabitant, target.Id, activity.Partners[0]) ?? false;
                }
                else
                {
                    // A3272: the kinds before the try (what comes of it may use them up or change them).
                    var kinds = KindsOfTry(target, activity.Partners);
                    var made = Combine(world, inhabitant, activity, target);
                    RememberTry(world, inhabitant, activity.Action, kinds, made);
                    changed |= made;
                }
            }
        }

        return changed;
    }

    /// <summary>
    /// A3269: the property the inhabitant believed a thing of this type has for the action and it has not, when none of the action's
    /// rules fits it (it tried and it cannot work); null when a rule fits or it was not wrong - a rock niche does shelter, though
    /// the rule of 'use' is only for made things.
    /// </summary>
    private string? MissedBelief(Inhabitant inhabitant, string action, string typeId) =>
        _actions.Applying(action, typeId).Count > 0 ? null : _actions.RequiredProperties(action)
            .FirstOrDefault(p => Believes(inhabitant, typeId, p) && !_objects.Catalog.HasProperty(typeId, p));

    /// <summary>
    /// A3269 (GWTL #56046 Nr. 3): the inhabitant used the thing in its hand as a container and it is none - nothing went in, and it
    /// has found that out (experienced), so it does not try the same again. Only when the other side was fine: a small thing it
    /// may take or a source that has its portion now; a full container, a dry source or too big a thing teach nothing about it.
    /// A3354 (GWTL #58705): a real container that lets the water through is found out at a source in the same way - of this type only.
    /// </summary>
    private bool TriedAsContainer(World world, Inhabitant inhabitant, string action, WorldObject target, bool takes)
    {
        if (Containers is not { } rules || !_actions.Timing(action).Holds || inhabitant.Held is not { } held || held == target.Id
            || !_objects.TryGet(held, out var holding))
        {
            return false;
        }

        var portion = rules.PortionOf(target.TypeId);
        var real = rules.IsContainer(holding.TypeId);
        var fine = real
            ? portion is not null && rules.PortionFrom(target.TypeId, holding.TypeId) is null && Gives(world, target, portion)
                && ScoopAmount(rules, inhabitant, holding, portion) != 0 && !FoundOutToLeak(inhabitant, holding.TypeId, rules)
            : Believes(inhabitant, holding.TypeId, rules.Property)
                && (portion is not null ? Gives(world, target, portion) : takes && rules.Small(target.TypeId) && _objects.HeldBy(target.Id) is null);
        if (!fine)
        {
            return false;
        }

        var missing = real ? rules.ScoopProperty : rules.Property;
        Experience(world.Tick, inhabitant, action, holding.TypeId, [missing]);
        Report(new WorldEvent(DidNotWork, world.Tick, inhabitant.Id, action, holding.Id) { TargetType = holding.TypeId, Detail = missing });
        return true;
    }

    /// <summary>
    /// AK1a (D1046 v2): an action whose timing holds takes its target into the free hand - a thing nobody holds that is
    /// still there; one whose timing releases puts the held thing down at the inhabitant's feet. The data say which action
    /// does what; the code names none.
    /// </summary>
    private bool HoldOrRelease(World world, Inhabitant inhabitant, string action, WorldObject target)
    {
        var timing = _actions.Timing(action);
        if (timing.Holds && inhabitant.Held is null && MayTake(inhabitant, target) && _objects.TryGet(target.Id, out _))
        {
            inhabitant.Held = target.Id;
            _objects.SetHeld(target.Id, inhabitant.Id);
            _objects.Move(target.Id, inhabitant.Position);
            foreach (var inside in _objects.InsideOf(target.Id).ToList())
            {
                inhabitant.Carried.Add(inside); // A3315: what stood in it comes along
                _objects.SetHeld(inside, inhabitant.Id);
            }

            Report(new WorldEvent(PickedUp, world.Tick, inhabitant.Id, action, target.Id) { TargetType = target.TypeId });
            return true;
        }

        // A3146: with a container in the hand - a portion scooped at a source, else the small thing goes in while there is room.
        if (timing.Holds && inhabitant.Held is not null && ScoopAt(world, inhabitant, action, target) is { } portionType)
        {
            _objects.TryGet(inhabitant.Held, out var into);
            var ml = ScoopAmount(Containers!, inhabitant, into, portionType);
            var portion = ml is null ? null : Inside(inhabitant).LastOrDefault(t => t.TypeId == portionType);
            if (portion is not null)
            {
                _objects.SetAmount(portion.Id, Containers!.AmountMl(portion)!.Value + ml!.Value); // A3232: filled up, it stays the same water
            }
            else
            {
                portion = _objects.Spawn(portionType, inhabitant.Position);
                inhabitant.Carried.Add(portion.Id);
                _objects.SetHeld(portion.Id, inhabitant.Id);
                if (ml is { } filled)
                {
                    _objects.SetAmount(portion.Id, filled);
                }
            }

            Report(new WorldEvent(Scooped, world.Tick, inhabitant.Id, action, portion.Id) { TargetType = portion.TypeId, Detail = target.Id });
            return true;
        }

        if (timing.Holds && inhabitant.Held is { } holding && target.Id != holding && MayTake(inhabitant, target) && !Containers!.IsSource(target.TypeId)
            && _objects.TryGet(target.Id, out _))
        {
            inhabitant.Carried.Add(target.Id);
            _objects.SetHeld(target.Id, inhabitant.Id);
            _objects.Move(target.Id, inhabitant.Position);
            Report(new WorldEvent(PickedUp, world.Tick, inhabitant.Id, action, target.Id) { TargetType = target.TypeId, Detail = holding });
            return true;
        }

        // K4 (B2752): wearing works like holding - one thing on the body, nobody else's; a thing in its own hand may go on.
        var on = _objects.HeldBy(target.Id);
        if (timing.Wears && inhabitant.Worn is null && (on is null || (on == inhabitant.Id && inhabitant.Held == target.Id))
            && _objects.TryGet(target.Id, out _))
        {
            if (inhabitant.Held == target.Id)
            {
                PutDownContents(world, inhabitant, action); // A3146: a container put on keeps nothing in it
                inhabitant.Held = null;
            }

            foreach (var inside in _objects.InsideOf(target.Id).ToList())
            {
                _objects.PutIn(inside, WorldObjects.PouredOut); // A3315: put on from the ground it keeps nothing in it either
            }

            inhabitant.Worn = target.Id;
            _objects.SetHeld(target.Id, inhabitant.Id);
            _objects.Move(target.Id, inhabitant.Position);
            Report(new WorldEvent(PutOn, world.Tick, inhabitant.Id, action, target.Id) { TargetType = target.TypeId });
            return true;
        }

        if (timing.Unwears && inhabitant.Worn == target.Id)
        {
            inhabitant.Worn = null;
            _objects.SetHeld(target.Id, null);
            _objects.Move(target.Id, inhabitant.Position);
            Report(new WorldEvent(TakenOff, world.Tick, inhabitant.Id, action, target.Id) { TargetType = target.TypeId });
            return true;
        }

        if (timing.Releases && inhabitant.Held == target.Id)
        {
            inhabitant.Held = null;
            _objects.SetHeld(target.Id, null);
            _objects.Move(target.Id, inhabitant.Position);
            if (SeepsAway(world, inhabitant, action, target))
            {
                return true;
            }

            RememberPutDown(world, inhabitant, target);
            Report(new WorldEvent(Dropped, world.Tick, inhabitant.Id, action, target.Id) { TargetType = target.TypeId });
            if (Containers?.ContentsStay == true)
            {
                // A3315: the container stands there with what is in it.
                foreach (var inside in inhabitant.Carried)
                {
                    _objects.SetHeld(inside, null);
                    _objects.Move(inside, inhabitant.Position);
                    _objects.PutIn(inside, target.Id);
                }

                inhabitant.Carried.Clear();
            }
            else
            {
                PutDownContents(world, inhabitant, action); // A3146: the container put down, everything in it is put down
            }

            return true;
        }

        // A3146: putting down a thing in the held container takes that one out.
        if (timing.Releases && inhabitant.Carried.Remove(target.Id))
        {
            _objects.SetHeld(target.Id, null);
            _objects.Move(target.Id, inhabitant.Position);
            if (SeepsAway(world, inhabitant, action, target))
            {
                return true;
            }

            RememberPutDown(world, inhabitant, target);
            Report(new WorldEvent(Dropped, world.Tick, inhabitant.Id, action, target.Id) { TargetType = target.TypeId });
            return true;
        }

        return false;
    }

    /// <summary>
    /// Applies one effect with the given delta (clamped to 0..1) and returns how much the value changed.
    /// </summary>
    private double Apply(Inhabitant inhabitant, Effect effect, double delta)
    {
        switch (effect.Kind)
        {
            case EffectKind.Need when inhabitant.Needs.TryGetValue(effect.Id, out var need):
                inhabitant.Needs[effect.Id] = Math.Clamp(need + delta, 0.0, 1.0);
                return Math.Abs(inhabitant.Needs[effect.Id] - need);
            case EffectKind.Mood when inhabitant.Moods.TryGetValue(effect.Id, out var mood):
                inhabitant.Moods[effect.Id] = Math.Clamp(mood + delta, 0.0, 1.0);
                return Math.Abs(inhabitant.Moods[effect.Id] - mood);
            case EffectKind.Trait when inhabitant.Traits.TryGetValue(effect.Id, out var trait):
                // D1086 (B2728): success strengthens a trait, never beyond its start range's max.
                var most = _model.Start.Traits.FirstOrDefault(t => t.Id == effect.Id)?.Max ?? 1.0;
                inhabitant.Traits[effect.Id] = Math.Clamp(trait + delta, 0.0, Math.Max(most, trait));
                return Math.Abs(inhabitant.Traits[effect.Id] - trait);
            case EffectKind.Will_to_live:
                var will = inhabitant.WillToLive;
                inhabitant.WillToLive = Math.Clamp(will + delta, 0.0, 1.0);
                return Math.Abs(inhabitant.WillToLive - will);
            default:
                return 0;
        }
    }

    /// <summary>
    /// The other participant of an action aimed at an inhabitant gets the data's listener share of each effect
    /// of the action as well (TL #20190); effects without a share reach only the actor.
    /// </summary>
    private void Share(Inhabitant listener, string action)
    {
        foreach (var effect in _actions.Applying(action, null).SelectMany(r => r.Effects).Where(e => e.ListenerShare > 0 || e.ListenerOnly == true))
        {
            // A1390 PR4: listener_only - the whole delta, for the listener alone.
            Apply(listener, effect, effect.ListenerOnly == true ? effect.Delta : effect.Delta * effect.ListenerShare!.Value);
        }
    }

    /// <summary>
    /// Experience: for every rule of the action that depends on a property, the inhabitant now believes
    /// what really happened (the property was there or not). With knowledge data the belief is
    /// "experienced" and certain (B4a R3); without it confidence grows with repeated experience (B1).
    /// </summary>
    /// <summary>
    /// A3265: whether an action of the data brings anything on a thing of this type by its truth (a rule fits): a spring
    /// is neither carried nor building material, so a building step on it takes nothing.
    /// </summary>
    public bool Fits(string action, string typeId) => _actions.Applying(action, typeId).Count > 0;

    /// <summary>
    /// A3265: the properties of which the action's rule asks one (requires_any, in the data's order); null when the action
    /// has no such rule.
    /// </summary>
    public IReadOnlyList<string>? AskedBy(string action) =>
        _actions.Rules(action).FirstOrDefault(r => r.RequiresAny is { Count: > 0 })?.RequiresAny?.ToList();

    /// <summary>
    /// A3279: the properties that keep the action's rules off a thing (excludes_any, in the data's order, e.g. rooted for a
    /// building step); empty when there are none.
    /// </summary>
    public IReadOnlyList<string> ExcludedBy(string action) =>
        [.. _actions.Rules(action).SelectMany(r => r.ExcludesAny ?? []).Distinct(StringComparer.Ordinal)];

    private void Learn(World world, Inhabitant inhabitant, string action, string typeId)
    {
        Experience(world.Tick, inhabitant, action, typeId, _actions.Rules(action).Select(r => r.RequiresProperty).OfType<string>().Distinct(StringComparer.Ordinal));
        if (AskedBy(action) is { Count: > 0 } any)
        {
            // A3265 (GWTL #55649/#55659): if it worked, only what made it possible (the listed properties the thing has -
            // building with grass never teaches 'no building material'); if it took nothing, all of them as missing, which
            // is then the truth (a spring: neither portable nor building material).
            var has = any.Where(p => _objects.Catalog.HasProperty(typeId, p)).ToList();
            Experience(world.Tick, inhabitant, action, typeId, has.Count > 0 ? has : any);
        }

        // A3279: what kept the rule off the thing (a tree is rooted) is learned by the try as well.
        if (ExcludedBy(action).Where(p => _objects.Catalog.HasProperty(typeId, p)).ToList() is { Count: > 0 } excluded)
        {
            Experience(world.Tick, inhabitant, action, typeId, excluded);
        }
    }

    /// <summary>
    /// A3208 (D4694 Nr. 9, B2649): what one notices of a thing one has just made or worked on - of its true properties only
    /// those one sees (the looking data's visible properties) or feels while working (the making data's felt properties).
    /// Whether it is edible, burns or keeps water out is learned as before, by using, trying, watching or being told.
    /// Without making data every true property (as before).
    /// </summary>
    public IEnumerable<string> NoticedWhileMaking(IEnumerable<string> trueProperties)
    {
        ArgumentNullException.ThrowIfNull(trueProperties);
        if (Knowledge?.Making is not { } making)
        {
            return trueProperties;
        }

        _noticedWhileMaking ??= making.FeltProperties.Concat(Knowledge.Looking?.VisibleProperties ?? []).ToFrozenSet(StringComparer.Ordinal);
        var noticed = _noticedWhileMaking;
        return trueProperties.Where(noticed.Contains);
    }

    private FrozenSet<string>? _noticedWhileMaking;

    /// <summary>A3208 (D4694 Nr. 9): the inhabitant made or worked on a thing of this type - it learns what it notices of it (<see cref="NoticedWhileMaking"/>).</summary>
    public void ExperienceMade(long tick, Inhabitant inhabitant, string? action, string typeId, IEnumerable<string> trueProperties) =>
        Experience(tick, inhabitant, action, typeId, NoticedWhileMaking(trueProperties));

    /// <summary>
    /// What an inhabitant finds out about a type by its own doing (<paramref name="action"/>) at
    /// <paramref name="tick"/>: for each of <paramref name="properties"/> it now believes the truth of the
    /// world (the type has it or not), by the one path of experience - source experienced, as sure as the
    /// knowledge data says, over what it heard (with the trust change for the teller), reported as
    /// <see cref="KnowledgeGained"/> when it is new. A finished action learns through it what its rules
    /// depend on; other systems name what their doing shows (building: that the thing is made, D9).
    /// </summary>
    public void Experience(long tick, Inhabitant inhabitant, string? action, string typeId, IEnumerable<string> properties)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        ArgumentNullException.ThrowIfNull(properties);
        var step = _brain.Weights.LearningStep;
        foreach (var property in properties)
        {
            var truth = _objects.Catalog.HasProperty(typeId, property);
            var known = inhabitant.Beliefs.TryGet(typeId, property, out var old);
            if (Knowledge is not { } knowledge)
            {
                // B1: confidence grows with repeated experience.
                inhabitant.Beliefs.Set(typeId, property, truth, known && old.Value == truth ? old.Confidence + step : step);
                continue;
            }

            // B4a R3: one's own experience is certain and overrides what one heard; whoever told the
            // inhabitant something false is trusted less afterwards (and a little more when it was true).
            if (known && old.Source == KnowledgeSources.Heard && old.ToldBy is { } teller)
            {
                var start = Start(knowledge);
                var relation = inhabitant.Relationships.Get(teller, start);
                var change = old.Value == truth ? knowledge.TrustTrueHeardGain : -knowledge.TrustFalseHeardLoss;
                inhabitant.Relationships.Set(teller, relation with { Trust = relation.Trust + change });
                BondByProof(inhabitant, teller, old.Value == truth);
            }

            // A1536 (B6 R20): a tip of the voice that its own doing tested - proven or not; the conversation weighs it.
            if (known && old.Source == KnowledgeSources.Voice)
            {
                Report(new WorldEvent(VoiceTested, tick, inhabitant.Id, action, typeId) { Detail = property + "/" + (old.Value == truth ? VoiceProven : VoiceFailed) });
            }

            var confidence = Math.Max(knowledge.ExperiencedConfidence, known && old.Value == truth && old.Source == KnowledgeSources.Experienced ? old.Confidence : 0);
            inhabitant.Beliefs.Set(typeId, property, truth, confidence, KnowledgeSources.Experienced, null, tick);
            if (!known || old.Value != truth || old.Source != KnowledgeSources.Experienced)
            {
                Report(new WorldEvent(KnowledgeGained, tick, inhabitant.Id, action, typeId) { Detail = property + "/" + KnowledgeSources.Experienced });
            }
        }
    }

    /// <summary>
    /// A guess of an inhabitant about a type at <paramref name="tick"/>: it now believes the type has
    /// <paramref name="property"/> (or not), source guessed, as sure as <paramref name="confidence"/> but
    /// at most as sure as the knowledge data lets a guess be (<c>guessed_cap</c>; without a confidence:
    /// that cap), never replacing a belief it has; reported as <see cref="KnowledgeGained"/>. A guess may
    /// be wrong: looking and trying replace it by what is seen or found out. Without knowledge data
    /// nothing is guessed (B1 knows no sources). Returns whether the guess was taken.
    /// </summary>
    public bool Guess(long tick, Inhabitant inhabitant, string? action, string typeId, string property, bool value, double? confidence = null)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        if (Knowledge is not { } knowledge || inhabitant.Beliefs.TryGet(typeId, property, out _))
        {
            return false;
        }

        inhabitant.Beliefs.Set(typeId, property, value, Math.Min(confidence ?? knowledge.GuessedCap, knowledge.GuessedCap), KnowledgeSources.Guessed, null, tick);
        Report(new WorldEvent(KnowledgeGained, tick, inhabitant.Id, action, typeId) { Detail = property + "/" + KnowledgeSources.Guessed });
        return true;
    }

    /// <summary>
    /// Looking closely (TL #19921): the inhabitant now sees the thing's visible properties (true or false, as
    /// sure as the data says, source seen; never over something tried or surer), guesses from them what it might be good for (source guessed, never replacing
    /// a belief it has) and remembers where the thing stands. Effects are never learned by looking.
    /// </summary>
    private void Look(World world, Inhabitant inhabitant, KnowledgeLooking looking, WorldObject target)
    {
        var typeId = target.TypeId;
        foreach (var property in looking.VisibleProperties)
        {
            // Looking never overrides what was tried or what the inhabitant is at least as sure of (review GW2 #142).
            if (inhabitant.Beliefs.TryGet(typeId, property, out var old) && (old.Source == KnowledgeSources.Experienced || old.Confidence >= looking.InspectConfidence))
            {
                continue;
            }

            var truth = _objects.Catalog.HasProperty(typeId, property);
            if (!truth && old.Value && looking.FeltOnlyRefutes?.Contains(property) == true)
            {
                // A3269: whether it holds something is not to be seen - it goes on believing so until it tries.
                continue;
            }

            inhabitant.Beliefs.Set(typeId, property, truth, looking.InspectConfidence, KnowledgeSources.Seen, null, world.Tick);
            if (truth)
            {
                Report(new WorldEvent(KnowledgeGained, world.Tick, inhabitant.Id, looking.Action, typeId) { Detail = property + "/" + KnowledgeSources.Seen });
            }
        }

        foreach (var guess in looking.Guesses)
        {
            if (_objects.Catalog.HasProperty(typeId, guess.Seen) && !inhabitant.Beliefs.TryGet(typeId, guess.Property, out _))
            {
                inhabitant.Beliefs.Set(typeId, guess.Property, guess.Value, looking.GuessedConfidence, KnowledgeSources.Guessed, null, world.Tick);
                Report(new WorldEvent(KnowledgeGained, world.Tick, inhabitant.Id, looking.Action, typeId) { Detail = guess.Property + "/" + KnowledgeSources.Guessed });
            }
        }

        inhabitant.RememberPlace(target.Id, new PlaceMemory(typeId, target.Position, world.Tick), PlaceMemoryMax(looking, inhabitant));
    }

    /// <summary>A2396: whether an action puts the held thing away at the own place (a consideration with to_own_place).</summary>
    private bool PutsAway(string action) => _putAway.Contains(action);

    /// <summary>A2049 (B2540): how many places the inhabitant keeps in mind - the data's number times its trait factor, at least 1.</summary>
    private static int PlaceMemoryMax(KnowledgeLooking looking, Inhabitant inhabitant) =>
        Math.Max(1, (int)Math.Round(looking.PlaceMemoryMax * TraitFactor.Of(looking.PlaceMemoryMaxByTrait, inhabitant.Traits)));

    /// <summary>
    /// A2049 (B2540): where it put a thing down it remembers - with the data's chance times its trait factor, rolled from the
    /// seed, the inhabitant and the tick (no stream). An untidy one may lose track of what it laid down; it finds it again
    /// only by seeing it.
    /// </summary>
    private void RememberPutDown(World world, Inhabitant inhabitant, WorldObject thing)
    {
        if (Knowledge?.Looking is not { PutDownRemembered: { } rule } looking)
        {
            return;
        }

        var chance = Math.Clamp(rule.Chance * TraitFactor.Of(rule.ByTrait, inhabitant.Traits), 0, 1);
        if (Roll(world.Seed, "put_down|" + inhabitant.Id + "|" + thing.Id, world.Tick) < chance)
        {
            inhabitant.RememberPlace(thing.Id, new PlaceMemory(thing.TypeId, inhabitant.Position, world.Tick), PlaceMemoryMax(looking, inhabitant));
        }
    }

    /// <summary>A number in 0..1 from the world seed, a key and a tick (FNV-1a; no random stream used).</summary>
    private static double Roll(ulong seed, string key, long tick)
    {
        var text = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{seed}|{key}|{tick}");
        var hash = 14695981039346656037UL;
        foreach (var c in text)
        {
            hash ^= c;
            hash *= 1099511628211UL;
        }

        return (hash >> 11) * (1.0 / (1UL << 53));
    }

    /// <summary>Whether the inhabitant has looked at a type: it believes something about a visible property of it.</summary>
    public static bool HasLookedAt(KnowledgeSettings? knowledge, Inhabitant inhabitant, string typeId)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        return knowledge?.Looking is { } looking && looking.VisibleProperties.Any(p => inhabitant.Beliefs.TryGet(typeId, p, out _));
    }

    /// <summary>Event detail of knowledge_gained when someone familiar answered a child's question (A1391 PR2, B9 R10).</summary>
    public const string AnsweredChild = "answered_child";

    /// <summary>
    /// A1391 PR2 (B9 R10): a child (the data's stages) meets a thing it knows nothing about - someone familiar to it, awake and
    /// within the data's distance, who believes something about that kind of thing answers without the decider: each of its
    /// beliefs about the kind goes to the child as heard, as sure as it is times the child's trust in it. Its conviction, not
    /// the world's truth - a false belief is passed on just the same; the child's own experience is never overwritten.
    /// True if someone answered (then nobody asks the decider).
    /// </summary>
    public bool AnswerChild(World world, Inhabitant child, WorldObject thing)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(thing);
        if (Knowledge is not { ChildQuestions: { } rule } knowledge || child.LifeStage is not { } stage || !rule.Stages.Contains(stage))
        {
            return false;
        }

        var teller = _ordered
            .Where(o => !ReferenceEquals(o, child) && !IsAsleep(o) && Distance(o.Position, child.Position) <= rule.AnswerWithinM
                && FamiliarTo(knowledge, child, o) && o.Beliefs.About(thing.TypeId).Any())
            .OrderBy(o => Distance(o.Position, child.Position)).ThenBy(o => o.Id, StringComparer.Ordinal)
            .FirstOrDefault();
        if (teller is null)
        {
            return false;
        }

        var trust = child.Relationships.Get(teller.Id, Start(knowledge)).Trust;
        foreach (var (propertyId, belief) in teller.Beliefs.About(thing.TypeId).ToList())
        {
            // Its own experience is never overwritten, and something heard only by a surer answer (review GWTL #51973-2).
            if (child.Beliefs.TryGet(thing.TypeId, propertyId, out var own)
                && (own.Source == KnowledgeSources.Experienced || own.Confidence >= belief.Confidence * trust))
            {
                continue;
            }

            child.Beliefs.Set(thing.TypeId, propertyId, belief.Value, belief.Confidence * trust, KnowledgeSources.Heard, teller.Id, world.Tick, DepthPassed(teller, child, belief));
            Report(new WorldEvent(KnowledgeGained, world.Tick, child.Id, null, thing.TypeId) { Detail = propertyId + "/" + KnowledgeSources.Heard, Outcome = AnsweredChild });
        }

        return true;
    }

    // Someone familiar to the child: its own relationship to the other reaches the togetherness thresholds (the one
    // definition of familiar), or the other is one it has met with the start values counting.
    private bool FamiliarTo(KnowledgeSettings knowledge, Inhabitant child, Inhabitant other) =>
        _model.Togetherness is { } together && child.Relationships.Get(other.Id, Start(knowledge)) is var r
        && r.Trust >= together.MinTrust && r.Affection >= together.MinAffection;

    /// <summary>
    /// Passing on knowledge (B4a R4): the teller's surest belief that the action carries (data) goes to the
    /// listener as heard, as sure as the teller is times the listener's trust in the teller. False beliefs
    /// are passed on just the same; the listener's own experience is never overwritten.
    /// </summary>
    private void Pass(World world, Inhabitant teller, Inhabitant listener, string action)
    {
        // A3220: a phase that takes no knowledge from words gets none, also from an answer chosen before (the effect counts, not only the offer).
        if (Knowledge is not { } knowledge || PassableBelief(knowledge, teller, listener, action, ListensToWords(listener)) is not { } belief)
        {
            return;
        }

        var trust = listener.Relationships.Get(teller.Id, Start(knowledge)).Trust;
        listener.Beliefs.Set(belief.TypeId, belief.PropertyId, belief.Belief.Value, belief.Belief.Confidence * trust, KnowledgeSources.Heard, teller.Id, world.Tick, DepthPassed(teller, listener, belief.Belief));
        Report(new WorldEvent(KnowledgeGained, world.Tick, listener.Id, action, belief.TypeId) { Detail = belief.PropertyId + "/" + KnowledgeSources.Heard });
    }

    /// <summary>
    /// Learning names on a first meeting (W1698, data: knowledge.naming): each side learns the other's name unless
    /// the one who would tell it is busy with an urgent need - one rule for both, the levels are data
    /// (A1532, D763 F2: the listener by busy_need_below, the asker by asker_busy_need_below, omitted = never busy).
    /// One name_learned event per learner.
    /// </summary>
    private void Introduce(World world, Inhabitant asker, Inhabitant listener, string action)
    {
        if (Knowledge?.Naming is not { } naming || !string.Equals(naming.Action, action, StringComparison.Ordinal))
        {
            return;
        }

        static bool Busy(Inhabitant teller, double? below) => below is { } level && teller.Needs.Values.Any(v => v < level);
        if (!Busy(asker, naming.AskerBusyNeedBelow))
        {
            Learn(world, listener, asker, action);
        }

        if (!Busy(listener, naming.BusyNeedBelow))
        {
            Learn(world, asker, listener, action);
        }
    }

    private void Learn(World world, Inhabitant learner, Inhabitant other, string action)
    {
        if (other.Name is not null && learner.KnownNames.Add(other.Id))
        {
            Report(new WorldEvent(NameLearned, world.Tick, learner.Id, action, other.Id));
        }
    }

    /// <summary>
    /// Whether an action aimed at another inhabitant still has something to bring (an option the decider may
    /// take): knowledge to pass on (B4a R4), for the naming action a name the asker does not know yet (W1698),
    /// for a meeting action (approach, talk to ...) the conditions of its data (B4a R8, <see cref="Offered"/>). A3220: knowledge only
    /// to one who takes knowledge from words (<paramref name="listens"/>, its life phase).
    /// </summary>
    public static bool HasPurpose(KnowledgeSettings knowledge, Inhabitant asker, Inhabitant other, string action, bool listens = true)
    {
        ArgumentNullException.ThrowIfNull(knowledge);
        return HasPurpose(knowledge, asker, other, action, MeetingOptionsOf(knowledge, action), out _, listens);
    }

    /// <summary>
    /// The meeting options of the knowledge data for an action, or null when it has none. An action may have several
    /// (A1726: approach a stranger, or someone when cold); it is offered while any of them holds.
    /// </summary>
    internal static IReadOnlyList<KnowledgeMeetingOption>? MeetingOptionsOf(KnowledgeSettings knowledge, string action) =>
        knowledge.Meeting?.Options.Where(o => string.Equals(o.Action, action, StringComparison.Ordinal)).ToList() is { Count: > 0 } of ? of : null;

    /// <summary>
    /// <see cref="HasPurpose(KnowledgeSettings, Inhabitant, Inhabitant, string, bool)"/> for whoever asks about one
    /// action towards several others (the options of a request): the action's meeting option is looked up
    /// once by the caller (<see cref="MeetingOptionsOf"/>), and the belief a passing action would carry is
    /// handed back, so it need not be looked for a second time.
    /// </summary>
    internal static bool HasPurpose(KnowledgeSettings knowledge, Inhabitant asker, Inhabitant other, string action, IReadOnlyList<KnowledgeMeetingOption>? meeting, out (string TypeId, string PropertyId, Belief Belief)? passable, bool listens = true)
    {
        ArgumentNullException.ThrowIfNull(knowledge);
        ArgumentNullException.ThrowIfNull(asker);
        ArgumentNullException.ThrowIfNull(other);
        passable = null;
        if (meeting is not null)
        {
            return meeting.Any(option => Offered(knowledge, option, asker, other));
        }

        if (knowledge.Naming is { } naming && string.Equals(naming.Action, action, StringComparison.Ordinal))
        {
            return other.Name is not null && !asker.KnownNames.Contains(other.Id);
        }

        passable = PassableBelief(knowledge, asker, other, action, listens);
        return passable is not null;
    }

    /// <summary>
    /// The belief a passing action would carry from teller to listener, or null: matching the action's data
    /// (properties, value), sure enough, not something the listener experienced itself; surest first, then
    /// type and property by id. A belief the listener already holds the same way and at least as surely as it
    /// would hear it is not passed again (W1696: telling what the other already knows brings nothing), nor one
    /// it already heard from this very teller (A1624, D921: teaching raises trust, so 'as surely' alone offered
    /// the same topic again and again). A3220 (GWTL #55393): nothing to one who takes no knowledge from words (<paramref name="listens"/>
    /// false, its life phase - a baby); what it already holds stays.
    /// </summary>
    public static (string TypeId, string PropertyId, Belief Belief)? PassableBelief(KnowledgeSettings knowledge, Inhabitant teller, Inhabitant listener, string action, bool listens = true)
    {
        ArgumentNullException.ThrowIfNull(knowledge);
        ArgumentNullException.ThrowIfNull(teller);
        ArgumentNullException.ThrowIfNull(listener);
        var rule = knowledge.Passing.FirstOrDefault(p => p.Action == action);
        if (rule is null || !listens)
        {
            return null;
        }

        var trust = listener.Relationships.Get(teller.Id, Start(knowledge)).Trust;
        (string TypeId, string PropertyId, Belief Belief)? best = null;

        // A2049: a kind teller passes on what it is less sure of (the data's curve for this action; how readily, not what).
        var least = knowledge.MinTellerConfidence * TraitFactor.Of(rule.ConfidenceByTrait, teller.Traits);
        var beliefs = teller.Beliefs.Ordered;
        for (var i = 0; i < beliefs.Count; i++)
        {
            var b = beliefs[i];
            if (b.Belief.Confidence < least
                || (rule.Properties.Count > 0 && !rule.Properties.Contains(b.PropertyId))
                || (rule.Value is { } value && b.Belief.Value != value)
                || (listener.Beliefs.TryGet(b.TypeId, b.PropertyId, out var own)
                    && (own.Source == KnowledgeSources.Experienced
                        // A1391 PR5 (review GWTL #51973-2): what it already believes is replaced only by something surer,
                        // whatever the value - a weaker word does not overturn a surer belief.
                        || own.Confidence >= b.Belief.Confidence * trust
                        || (own.Value == b.Belief.Value && own.ToldBy == teller.Id))))
            {
                continue;
            }

            if (best is null || b.Belief.Confidence > best.Value.Belief.Confidence)
            {
                best = b;
            }
        }

        return best;
    }

    private static Relation Start(KnowledgeSettings knowledge) =>
        new(knowledge.RelationshipStart.Affection, knowledge.RelationshipStart.Trust, knowledge.RelationshipStart.Respect);

    private static double DistanceSquared(Position a, Position b)
    {
        var dx = a.X - b.X;
        var dz = a.Z - b.Z;
        return (dx * dx) + (dz * dz);
    }
}
