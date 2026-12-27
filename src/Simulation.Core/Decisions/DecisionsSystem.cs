using System.Globalization;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.Safety;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Decisions;

/// <summary>An open question of an inhabitant (B2487: shown as a question mark until answered).</summary>
/// <param name="Id">Question id, e.g. <c>q-000001</c> (no wording; the UI shows only that there is one).</param>
/// <param name="InhabitantId">Who asks.</param>
/// <param name="Kind">What was not understood (trigger kind).</param>
/// <param name="Subject">Object id or subject key the question is about.</param>
/// <param name="RequestId">Request sent to the decider; empty for a question that was never sent: it waits for the compute night (trigger data: ask night), or it is held back while its inhabitant is busy with the decider (A1487) and is asked later.</param>
/// <param name="AskedTick">Tick the question was asked.</param>
/// <param name="Options">Options offered (option id → action, target), to check the answer against.</param>
/// <param name="RetryAtTick">After a retryable error: tick at which the question is sent again (B2487).</param>
/// <param name="Partners">Option id → the things that option uses together with its target (combine, B2687); null when no option has any.</param>
/// <param name="Json">GWTL #50680 (D3723 B10 equation b, like A3066 for the night jobs): the request line as it was sent - after
/// loading it goes out again as it was (same request id, same content), so the loaded world goes on like one never saved.
/// Not hashed: it follows from the hashed state at its tick. Null for a question never sent and in save games from before.</param>
/// <param name="Remembered">A3266: option id → the thing whose remembered place that option goes to; null when no option has one.</param>
public sealed record OpenQuestion(string Id, string InhabitantId, string Kind, string Subject, string RequestId, long AskedTick, IReadOnlyList<(string OptionId, string Action, string? TargetId)> Options, long? RetryAtTick = null, IReadOnlyDictionary<string, IReadOnlyList<string>>? Partners = null, string? Json = null, IReadOnlyDictionary<string, string>? Remembered = null)
{
    /// <summary>A3266: the thing whose remembered place an option goes to; null for all others.</summary>
    public string? RememberedOf(string optionId) => Remembered?.GetValueOrDefault(optionId);

    /// <summary>The things an option uses together with its target (combine, B2687); empty for all others.</summary>
    public IReadOnlyList<string> PartnersOf(string optionId) =>
        Partners is not null && Partners.TryGetValue(optionId, out var partners) ? partners : [];
}

/// <summary>A command from the player, checked by the core at the next tick (ADR-0005).</summary>
/// <param name="Kind">Command kind (<c>inhabitant_clicked</c>, <c>place_gift</c>, ...).</param>
/// <param name="InhabitantId">Inhabitant concerned, or null for commands without one (weather, gifts in B6).</param>
public sealed record PlayerCommand(string Kind, string? InhabitantId)
{
    /// <summary>
    /// The id a command is about: object type of a gift, weather of <c>set_weather</c>, epoch of
    /// <c>set_look_epoch</c> (vocabulary ids).
    /// </summary>
    public string? TypeId { get; init; }

    /// <summary>World position X of a gift (metres).</summary>
    public double? X { get; init; }

    /// <summary>World position Z of a gift (metres).</summary>
    public double? Z { get; init; }

    /// <summary>A whole number for commands that need one (e.g. the start favour).</summary>
    public int? Amount { get; init; }

    /// <summary>Mailbox message a command is about (acknowledge).</summary>
    public string? MessageId { get; init; }

    /// <summary>What the player says to an inhabitant (send_text, B6 R13).</summary>
    public string? Text { get; init; }

    /// <summary>
    /// A2816 (B2535): the player's name from the settings, sent with send_text so a replay hears the same; an inhabitant
    /// learns it only when the text says it. Never shown inside the world otherwise.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PlayerName { get; init; }

    /// <summary>The thing a command is about (move_object, B6 R22).</summary>
    public string? ObjectId { get; init; }
}

/// <summary>Result of a player command.</summary>
/// <param name="Accepted">True if the core accepted it.</param>
/// <param name="ReasonKey">Text key with the reason when rejected (DE/EN in content/i18n).</param>
public sealed record CommandResult(bool Accepted, string? ReasonKey);

/// <summary>
/// Questions to the decider (a world system that runs before the inhabitants). Whatever an inhabitant
/// does not understand becomes a question (W1595): an object type it has no belief about, or noticing the
/// player. Answers are collected at the tick boundary, checked against the contract and against the
/// options that were offered, and turn into the inhabitant's next activity; until then the routine layer
/// keeps the inhabitant living (B2487). Every request and answer is logged for replays.
/// </summary>
public sealed partial class DecisionsSystem : IWorldSystem
{
    /// <summary>The world's weather for the decider's environment (B2 R13); null = fallback values from the settings.</summary>
    public Weather.WeatherSystem? WeatherSource { get; init; }

    /// <summary>
    /// Whether a request is validated against its schema before it leaves (ADR-0009; set by the host from
    /// <see cref="SimulationHostOptions.ValidateRequests"/>): on in tests and check runs, off in the running game.
    /// </summary>
    public bool ValidateRequests { get; init; } = true;

    /// <summary>Knowledge data (B4a): passing actions as options, knowledge and relationships in the request.</summary>
    public KnowledgeSettings? Knowledge { get; init; }

    /// <summary>
    /// Whether the compute night answers questions in this world (a job port and the night questions data;
    /// set by the host). Only then a trigger with <c>ask: night</c> waits for the night; otherwise its
    /// question goes to the decider at once, so nobody waits for an answer that cannot come.
    /// </summary>
    public bool NightAnswers { get; init; }

    /// <summary>
    /// The player's switch 'learn by day as well' (B2652): while on, no trigger waits for the night. Set only by
    /// the logged command <see cref="SetLearnByDay"/> (and on restore from the log).
    /// </summary>
    public bool LearnByDay { get; internal set; }

    /// <summary>
    /// A1587 (B7 R24, R28): the day requests per game hour the data allow at the game's speed, shared with the talks;
    /// null = no limit (tests, as before). Also sets the service's time budget of a request by the speed.
    /// </summary>
    public AiBudget? Budget { get; init; }

    /// <summary>
    /// A1568 (B2757, Marcel W2134 'Tag ohne KI'): true while the decider is asked nothing - by day in the day mode
    /// night_only (<see cref="Night.NightQueueSystem.HoldsNow"/>). A question keeps its mark and goes with the compute
    /// night (A1587 S4), a free moment is not asked; the day runs on the core alone. Null = never.
    /// </summary>
    public Func<bool>? Quiet { get; set; }

    /// <summary>
    /// Whether the compute night can answer questions of a trigger at all: it guesses about object types, so
    /// only a trigger whose questions are about a type qualifies (checked when the world is assembled).
    /// </summary>
    public static bool NightCanAnswer(string kind) => string.Equals(kind, UnknownObject, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The inhabitants' own name of an invented type (null for content types, which the data names); set by
    /// the host once the invention system exists. Used for the topic of passing options (D625).
    /// </summary>
    public Func<string, LocalizedName?>? InventedName { get; set; }

    /// <summary>Whether the inhabitant has an open question about a type, out with the decider or waiting.</summary>
    public bool HasOpenQuestion(string inhabitantId, string typeId) =>
        _openOf.TryGetValue(inhabitantId, out var questions) && HasSubject(questions, TypeSubject, typeId);

    /// <summary>
    /// Whether a question of the inhabitant about a type is out with the decider right now (W1595: the routine
    /// waits for that answer, A1551). A question that only waits - held back, for the night, or for its next
    /// try after an error - is not out: nobody is working on an answer, so the routine is not kept waiting.
    /// </summary>
    public bool IsAskingAbout(string inhabitantId, string typeId)
    {
        if (!_openOf.TryGetValue(inhabitantId, out var questions))
        {
            return false;
        }

        foreach (var question in questions)
        {
            if (question.RequestId.Length > 0 && question.RetryAtTick is null && IsSubject(question.Subject, TypeSubject, typeId))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Trigger: an object type without any belief.</summary>
    public const string UnknownObject = "unknown_object";

    /// <summary>Trigger: another inhabitant in sight whose own name the inhabitant does not know (B4a R8).</summary>
    public const string UnknownInhabitant = "unknown_inhabitant";

    /// <summary>Trigger: the inhabitant noticed the player (e.g. was clicked).</summary>
    public const string NoticedPlayer = "noticed_player";

    /// <summary>Trigger: a felt condition of the data the inhabitant felt for the first time (A3118, TH171; pain first).</summary>
    public const string UnknownFeeling = "unknown_feeling";

    /// <summary>Subject prefix of an unknown_feeling question: <c>feeling:&lt;condition&gt;:&lt;body part or empty&gt;</c>.</summary>
    public const string FeelingSubject = "feeling:";

    /// <summary>Event: what the inhabitant believes about a feeling it felt for the first time (A3118; Detail = condition, Text = its words).</summary>
    public const string FeelingBelieved = "feeling_believed";

    /// <summary>
    /// A3118: the first feeling of an inhabitant it has not yet been asked about (felt condition and body part), or null - set
    /// by the host from the systems that know such feelings (pain first). Unset: nothing is asked.
    /// </summary>
    public Func<string, (string Condition, string? Place)?>? UnknownFeelingOf { get; set; }

    /// <summary>A3118: the question about the inhabitant's first feeling is made (open, held back or waiting for the night).</summary>
    public Action<string>? FeelingAsked { get; set; }

    /// <summary>Trigger: nothing presses the inhabitant and it is bored - what will it do now? (B2663, A1601; data leisure).</summary>
    public const string Leisure = "leisure";

    /// <summary>Event of a free moment the decider is asked about (GW2 D895: no question, so not counted as one).</summary>
    public const string LeisureOpened = "leisure_opened";

    /// <summary>Event of a free moment the decider answered.</summary>
    public const string LeisureAnswered = "leisure_answered";

    /// <summary>Event of a free moment that brought no answer.</summary>
    public const string LeisureFailed = "leisure_failed";

    /// <summary>
    /// The needs that can press (the model's needs with a neglect threshold: hunger, thirst, sleep ...), set by the host.
    /// A leisure question needs none of them below the data's value. Boredom itself rises while fun is low, so fun,
    /// company and purpose do not count - otherwise a bored inhabitant could never be at leisure (B2663).
    /// </summary>
    public IReadOnlySet<string> PressingNeeds { get; set; } = new HashSet<string>(StringComparer.Ordinal);

    // The subject of a leisure question: one per inhabitant at a time, cooled down by the data's every_hours.
    private const string LeisureSubject = "leisure";

    /// <summary>Occasion of a free moment that offers the morning's intention (B2687 step 2, decider v12).</summary>
    public const string IntentionOccasion = "intention";

    // The intention a free moment offers while its request is built (Send reads it; empty otherwise), and whether
    // the request that went out carried it (its action was among the options).
    private Intention? _offering;
    private bool _offered;

    /// <summary>Question kind: a building is stuck and the builder asks what to do (A1373 step 2, D850); subject = invention type.</summary>
    public const string BuildStuck = "build_stuck";

    /// <summary>Question kind and occasion: where to build an approved invention (A1373, D827 R15).</summary>
    public const string BuildSite = "build_site";

    /// <summary>A2839 (D3723 B14): the places an inhabitant remembers how it felt at, nearest first (the body's memory); set by the host.</summary>
    public Func<Inhabitant, IReadOnlyList<(string Felt, Position At, long Tick)>>? FeltPlacesNear { get; set; }

    /// <summary>
    /// A3231 (GWTL #55389): the sleep places with a target the routine would offer the asker now (InhabitantsSystem.SleepPlaceTargets):
    /// action, target, spot - empty outside the time between nightfall and bedtime. Null = none. Set by the host.
    /// </summary>
    public Func<Inhabitant, IReadOnlyList<(string Action, string TargetId, Position Spot)>>? SleepPlacesFor { get; set; }

    /// <summary>
    /// A3266 (GWTL #57277): the remembered places the asker may choose to go to (InhabitantsSystem.RememberedTargets), for needs below the given
    /// value and at most the given number. Null = none. Set by the host; asked only while the data's remembered_places are on.
    /// </summary>
    public Func<Inhabitant, double, int, IReadOnlyList<(string Action, string ThingId, PlaceMemory Place)>>? RememberedPlacesFor { get; set; }

    /// <summary>
    /// A3327 (GWTL #57894): the things in sight the asker believes to help against its pressing needs, one per need (InhabitantsSystem.HelpInSight):
    /// asker, things in sight, needs, below which value, whether an action on a thing may be offered. Null = none. Set by the host.
    /// </summary>
    public Func<Inhabitant, IReadOnlyList<WorldObject>, IReadOnlyCollection<string>, double, Func<string, WorldObject, bool>, IReadOnlyList<(string Action, string ThingId)>>? HelpInSight { get; set; }

    /// <summary>A3266: where the asker still remembers a thing, or null when going there leads nowhere any more. Set by the host.</summary>
    public Func<Inhabitant, string, Position?>? StillRemembered { get; set; }

    /// <summary>A2839: the remembered places' distances are rounded to this many metres in the request.</summary>
    public double FeltRoundToM { get; set; } = 1;

    /// <summary>Question kind and occasion: another asked this inhabitant to stay together for good (A1390 PR2, B9 R7); subject = who asked.</summary>
    public const string PartnershipProposed = "partnership_proposed";

    /// <summary>Question kind and occasion: one's partner wishes for a child (A1390 PR3, B9 R8); subject = who wished.</summary>
    public const string ChildWished = "child_wished";

    /// <summary>A1390 PR2/PR3: the options of a question of two (accept/decline towards who asked) for (kind, asked, proposer); set by the family system.</summary>
    public Func<string, string, string, IReadOnlyList<(string Action, string? TargetId)>>? ProposalOptions { get; set; }

    /// <summary>A1390 PR2/PR3: a question of two was answered - (world, kind, asked, proposer, chosen action, request id); no walk, the family system decides.</summary>
    public Action<World, string, string, string, string, string>? ProposalAnswered { get; set; }

    // A1390: the question kinds the family system asks two about (a proposal, a wish for a child).
    private static bool OfTwo(string kind) => kind is PartnershipProposed or ChildWished;

    /// <summary>A1391 PR3 (B9 R11): the action that names one's own child; its answer carries the name (name_text).</summary>
    public const string NamePersonAction = "name_person";

    /// <summary>A1391 PR3: a parent names its child with the decider's proposed name - the name if it passed the core's check, else null; set by the family system.</summary>
    public Func<World, Inhabitant, Inhabitant, string?, string, Func<string, bool>, string?>? ChildNamed { get; set; }

    /// <summary>A1390 PR2: whether a family action towards another is offered (proposing, parting) - by the family system's rules.</summary>
    public Func<Inhabitant, string, Inhabitant, bool>? FamilyOffers { get; set; }

    /// <summary>
    /// A3218 (GWTL #54360/#54382): the children the asker would go back to now by a family action, out of sight (the routine's
    /// own reason: the hours since it saw them); offered to the decider too, the walk going to where it saw them last. Null = none.
    /// </summary>
    public Func<Inhabitant, string, long, IReadOnlyList<string>>? Missed { get; set; }

    /// <summary>A1390 PR2: whether an action is a family action, offered by <see cref="FamilyOffers"/> rather than by a need.</summary>
    public Func<string, bool>? IsFamilyAction { get; set; }

    /// <summary>A1373: the options of a build site question (one per place, data order) for (inhabitant, invention type); set by the host.</summary>
    public Func<string, string, IReadOnlyList<(string Action, string? TargetId)>>? SiteOptions { get; set; }

    /// <summary>A1373: the places of those options, in the same order; set by the host.</summary>
    public Func<string, string, IReadOnlyList<BuildPlace>>? SitePlaces { get; set; }

    /// <summary>A1373: the answer - (inhabitant, invention type, index of the chosen place in data order); set by the host.</summary>
    public Action<string, string, int>? SiteAnswered { get; set; }

    /// <summary>A1373 step 2 (set by the host): the options of a stuck building (inhabitant, invention type), fresh each time a request is built.</summary>
    public Func<string, string, IReadOnlyList<(string Action, string? TargetId)>>? StuckOptions { get; set; }

    /// <summary>Whether the asker's life phase allows an action (B9 R1, data); null = every action.</summary>
    public Func<Inhabitant, string, bool>? ActionAllowed { get; set; }

    /// <summary>A1393 PR2b (B9 R23): the core's refusal of an action on a thing for the asker (a reason, or null); null = none refused.</summary>
    public Func<Inhabitant, string, WorldObject?, string?>? ThingRefusal { get; set; }

    /// <summary>A1391 PR2 (B9 R4): an inhabitant's family as it knows it (the family view); set by the host.</summary>
    public Func<string, IReadOnlyList<FamilyTie>>? FamilyOf { get; set; }

    /// <summary>A1393 PR4 (B9 R21): the settlement an inhabitant lives in (id) or null; set by the host, null = none.</summary>
    public Func<string, string?>? SettlementOf { get; set; }

    /// <summary>A1390 PR4 (B9 R9): whether the decider is asked for an inhabitant at all (its life phase; a baby is not); set by the host.</summary>
    public Func<Inhabitant, bool>? Decides { get; set; }

    /// <summary>
    /// A1390 (B9 R7): the core's refusal of an action towards another inhabitant (family rules) - a note, or null when allowed.
    /// Such an option is never offered, and an answer with it anyway is refused and logged with the note.
    /// </summary>
    public Func<Inhabitant, string, Inhabitant?, string?>? Refusal { get; set; }

    /// <summary>A1373 step 2 (set by the host): what a stuck building's request tells the decider (inhabitant, invention type).</summary>
    public Func<string, string, StuckBuilding?>? StuckContext { get; set; }

    /// <summary>A1373 step 2 (set by the host): a stuck building's question was answered (inhabitant, invention type).</summary>
    public Action<string, string>? StuckAnswered { get; set; }

    /// <summary>Player command: an inhabitant was clicked.</summary>
    public const string InhabitantClicked = "inhabitant_clicked";

    /// <summary>
    /// Player command: the player switched the language (#20043). Requests from the tick it takes effect
    /// use it; logged like every command, so a replay switches at the same tick.
    /// </summary>
    public const string SetDisplayLocale = "set_display_locale";

    /// <summary>
    /// The language requests use until a <see cref="SetDisplayLocale"/> is logged: every save from before
    /// #20043 asked in it, so replays and restores start with it.
    /// </summary>
    public const string DefaultDisplayLocale = "de";

    /// <summary>
    /// Player command (B2652, A1568, the switch 'learn by day as well'): Text <c>on</c> or <c>off</c>. While on,
    /// questions of triggers that ask at night (<c>ask: night</c>) go to the decider at once, like any other; a
    /// question already waiting for the night goes out the next tick. Logged like every command, so a replay
    /// switches at the same tick; after a restore the last logged switch counts (as for the language).
    /// </summary>
    public const string SetLearnByDay = "set_learn_by_day";

    /// <summary>Text of <see cref="SetLearnByDay"/> that switches learning by day on.</summary>
    public const string LearnByDayOn = "on";

    /// <summary>Text of <see cref="SetLearnByDay"/> that switches it off (the default: new things are learned at night).</summary>
    public const string LearnByDayOff = "off";

    /// <summary>
    /// Detail of <c>question_failed</c> for a question that was held back (A1487) and never asked: when its
    /// inhabitant was free again, what had raised it no longer held (the thing or the other out of sight,
    /// understood meanwhile, the other asleep).
    /// </summary>
    public const string Lapsed = "lapsed";

    /// <summary>Text key: unknown command.</summary>
    public const string ReasonUnknownCommand = "msg.command.unknown";

    /// <summary>Text key: the command names no existing inhabitant.</summary>
    public const string ReasonNoInhabitant = "msg.command.no_inhabitant";

    private readonly SortedDictionary<string, OpenQuestion> _open = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, long> _lastAsked = new(StringComparer.Ordinal);

    // Indexes, not state (they follow from _open and _lastAsked; ForgetDerived builds them anew): the open
    // questions of each inhabitant, and for the unknown_inhabitant trigger when and how often one inhabitant
    // asked who another is. The triggers ask "may it ask?" for every inhabitant and every stranger in sight in
    // every tick; without the indexes each of those walks all open questions of the world and builds key
    // strings. They hold because each table has one way in:
    // - _open is written only by AddOpen, SetOpen and RemoveOpen, which keep _openOf in step;
    // - _lastAsked is written only by NoteAsked (and filled by a load), which drops the pair from _askedWho
    //   (a load clears it), so what is kept there is always what the table says.
    // _askedWho is keyed by the ids of the pair and never shrinks: inhabitants are never taken out of the
    // world, so it holds at most n x (n - 1) small entries (9900 with a hundred inhabitants).
    private readonly Dictionary<string, List<OpenQuestion>> _openOf = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Asker, string Other), (long? LastAsked, long Asks)> _askedWho = [];
    private readonly Queue<PlayerCommand> _commands = new();
    private readonly Dictionary<string, (Func<PlayerCommand, CommandResult> Check, Action<World, PlayerCommand> Apply)> _handlers = new(StringComparer.Ordinal);
    private readonly DeciderSettings _settings;
    private readonly InhabitantsSystem _inhabitants;
    private readonly WorldObjects _objects;
    private readonly ActionRules _actions;
    private readonly UtilityBrain _brain;
    private readonly IDecisionPort _port;
    private readonly TextGuard _guard;
    private string _displayLocale;
    private readonly Dictionary<string, VocabularyEntryTarget> _actionTargets;
    private ILookup<long, PlayerCommand>? _replayCommands;
    private long _counter;

    // max_requests_per_step: how many requests went out in the step of _sentTick. Derived from the step
    // alone - it starts at 0 in every tick, so it is neither saved nor hashed.
    private long _sentTick = -1;
    private int _sentInStep;

    /// <summary>Creates the system.</summary>
    public DecisionsSystem(DeciderSettings settings, InhabitantsSystem inhabitants, WorldObjects objects, ActionRules actions, UtilityBrain brain, Vocabulary actionVocabulary, IDecisionPort port, TextGuard guard, string displayLocale)
    {
        ArgumentNullException.ThrowIfNull(actionVocabulary);
        _guard = guard ?? throw new ArgumentNullException(nameof(guard));
        _actionTargets = actionVocabulary.Entries.ToDictionary(e => e.Id, e => e.Target ?? VocabularyEntryTarget.None, StringComparer.Ordinal);
        // A3221: what a failure's question offers besides are known actions without a target (they happen where one stands).
        var unfit = (settings.Failures?.OptionsAfter?.Values.SelectMany(a => a) ?? [])
            .Where(a => !_actionTargets.TryGetValue(a, out var aimed) || aimed != VocabularyEntryTarget.None).Distinct(StringComparer.Ordinal).ToList();
        if (unfit.Count > 0)
        {
            throw new InvalidDataException($"Decider settings: failures.options_after names what is no action without a target [{string.Join(", ", unfit)}].");
        }

        _settings = settings;
        _inhabitants = inhabitants;
        _objects = objects;
        _actions = actions;
        _brain = brain;
        _port = port;
        _displayLocale = displayLocale;
    }

    /// <inheritdoc/>
    public string Name => "decisions";

    /// <summary>Language of the texts the decider writes (display_locale of the requests).</summary>
    public string DisplayLocale
    {
        get => _displayLocale;
        internal set => _displayLocale = value;
    }

    /// <summary>The replay log.</summary>
    public DecisionLog Log { get; } = new();

    /// <summary>Open questions in id order.</summary>
    public IEnumerable<OpenQuestion> Open => _open.Values;

    /// <summary>
    /// Open questions of one inhabitant (ids only for the UI window, no wording). A leisure request is none: the inhabitant
    /// wonders about nothing, it only has a free moment (review GW2 #309).
    /// </summary>
    public IReadOnlyList<string> OpenQuestionIds(string inhabitantId) =>
        [.. _open.Values.Where(q => q.InhabitantId == inhabitantId && q.Kind != Leisure).Select(q => q.Id)];

    /// <summary>
    /// Open questions that still puzzle the inhabitant (TL #19921, for the question mark): a question about
    /// a type it has looked at since leaves only the effect open, so it no longer counts.
    /// </summary>
    public IReadOnlyList<string> PuzzlingQuestionIds(Inhabitant inhabitant)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        return [.. _open.Values
            .Where(q => q.InhabitantId == inhabitant.Id
                && !(q.Subject.StartsWith(TypeSubject, StringComparison.Ordinal) && InhabitantsSystem.HasLookedAt(Knowledge, inhabitant, q.Subject[TypeSubject.Length..])))
            .Select(q => q.Id)];
    }

    private const string TypeSubject = "type:";

    /// <summary>
    /// Replay mode: player commands come from a recorded log at the ticks they took effect (they change the
    /// world, so they belong to the replay like the answers of the decider).
    /// </summary>
    public void LoadReplay(DecisionLog log)
    {
        ArgumentNullException.ThrowIfNull(log);
        _replayCommands = log.Entries
            .Where(e => e.Kind == DecisionLogKind.Command)
            .ToLookup(e => e.Tick, e => System.Text.Json.JsonSerializer.Deserialize<PlayerCommand>(e.Json)!);
    }

    /// <summary>Complete state for save games.</summary>
    public (long Counter, IReadOnlyList<OpenQuestion> Questions, IReadOnlyList<KeyValuePair<string, long>> LastAsked) CaptureState() =>
        (_counter, [.. _open.Values], [.. _lastAsked]);

    /// <summary>Restores the state of a save game (the log continues where it ended).</summary>
    public void RestoreState(long counter, IEnumerable<OpenQuestion> questions, IEnumerable<KeyValuePair<string, long>> lastAsked, IEnumerable<DecisionLogEntry> log)
    {
        ArgumentNullException.ThrowIfNull(questions);
        ArgumentNullException.ThrowIfNull(lastAsked);
        ArgumentNullException.ThrowIfNull(log);
        _counter = counter;
        foreach (var question in questions)
        {
            AddOpen(question);
        }

        foreach (var (key, tick) in lastAsked)
        {
            _lastAsked.Add(key, tick);
        }

        _askedWho.Clear();

        foreach (var entry in log)
        {
            Log.Add(entry);
        }
    }

    /// <summary>
    /// After loading: questions whose request went to the previous process never reach the new port by themselves.
    /// GWTL #50680 (D3723 B10 equation b, as A3066 for the night jobs): each goes out again as it was sent - the same
    /// request id and line, in the order they first went out, before the first step, nothing logged again, its tick
    /// and deadline as they were - so the loaded world goes on like one that was never saved (the AI service takes the
    /// same id with the same content again). A question of a save game from before, which kept no line, is sent anew
    /// at the next tick as before (B2487).
    /// </summary>
    public void ResendPendingAfterLoad(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        // A question that waits for the night was never sent: nothing to send again.
        foreach (var question in _open.Values.Where(q => q.RetryAtTick is null && q.RequestId.Length > 0)
            .OrderBy(q => q.AskedTick).ThenBy(q => q.Id, StringComparer.Ordinal).ToList())
        {
            if (question.Json is { } json)
            {
                _port.Send(question.RequestId, json);
            }
            else
            {
                SetOpen(question with { RetryAtTick = world.Tick });
            }
        }
    }

    /// <summary>
    /// Registers a command kind handled by another world system (e.g. gifts by the player system): the
    /// check runs at submit, the apply at the tick it takes effect. Every command goes through the same
    /// log, so replays apply it at the same tick.
    /// </summary>
    public void RegisterCommand(string kind, Func<PlayerCommand, CommandResult> check, Action<World, PlayerCommand> apply)
    {
        ArgumentException.ThrowIfNullOrEmpty(kind);
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(apply);
        _handlers[kind] = (check, apply);
    }

    /// <summary>
    /// World setup only (before the first tick): applies a registered command at once and logs it at the
    /// current tick, so a save game made right after creation already holds it in the log (GW1 #73 F1).
    /// A replay applies it again at the first tick.
    /// </summary>
    public CommandResult ApplySetup(World world, PlayerCommand command)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(command);
        if (!_handlers.TryGetValue(command.Kind, out var handler))
        {
            return new CommandResult(false, ReasonUnknownCommand);
        }

        var result = handler.Check(command);
        if (result.Accepted)
        {
            Log.Add(new DecisionLogEntry(DecisionLogKind.Command, string.Empty, world.Tick, System.Text.Json.JsonSerializer.Serialize(command), null));
            handler.Apply(world, command);
        }

        return result;
    }

    /// <summary>Queues a player command; it takes effect at the next tick.</summary>
    public CommandResult Submit(PlayerCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (_handlers.TryGetValue(command.Kind, out var handler))
        {
            var result = handler.Check(command);
            if (result.Accepted)
            {
                _commands.Enqueue(command);
            }

            return result;
        }

        if (command.Kind != InhabitantClicked)
        {
            return new CommandResult(false, ReasonUnknownCommand);
        }

        if (command.InhabitantId is null || !_inhabitants.All.Any(i => i.Id == command.InhabitantId))
        {
            return new CommandResult(false, ReasonNoInhabitant);
        }

        _commands.Enqueue(command);
        return new CommandResult(true, null);
    }

    /// <summary>Step part (<see cref="IStepProbe"/>): taking in the decider's answers and the player's commands.</summary>
    public const string PartAnswers = "decisions/answers";

    /// <summary>Step part: questions that were held back and go out now, or lapse (A1487).</summary>
    public const string PartHeld = "decisions/held";

    /// <summary>Step part: looking for things an inhabitant has no belief about (trigger unknown_object).</summary>
    public const string PartUnknownObject = "decisions/unknown_object";

    /// <summary>Step part: looking for others whose name an inhabitant does not know (trigger unknown_inhabitant).</summary>
    public const string PartUnknownInhabitant = "decisions/unknown_inhabitant";

    /// <summary>Step part: first feelings an inhabitant has not yet asked about (trigger unknown_feeling, A3118).</summary>
    public const string PartUnknownFeeling = "decisions/unknown_feeling";

    /// <summary>Step part: sending a request - its id, the log entry, the port (inside the parts that ask).</summary>
    public const string PartRequest = "decisions/request";

    /// <summary>Step part of a request: who and what the asker perceives.</summary>
    public const string PartRequestLook = "decisions/request_look";

    /// <summary>Step part of a request: the options the core allows.</summary>
    public const string PartRequestOptions = "decisions/request_options";

    /// <summary>Step part of a request: the asker's state, its perception and the options as the contract carries them.</summary>
    public const string PartRequestBuild = "decisions/request_build";

    /// <summary>Step part of a request: writing it as JSON (and validating it, where that is on).</summary>
    public const string PartRequestJson = "decisions/request_json";

    /// <inheritdoc/>
    public void Advance(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        var probe = world.Probe;
        probe?.Enter(PartAnswers);
        foreach (var message in _port.Receive(world.Tick))
        {
            Apply(world, message);
        }

        if (_replayCommands is not null)
        {
            _commands.Clear();
            foreach (var replayed in _replayCommands[world.Tick])
            {
                _commands.Enqueue(replayed);
            }
        }

        while (_commands.TryDequeue(out var command))
        {
            Log.Add(new DecisionLogEntry(DecisionLogKind.Command, string.Empty, world.Tick, System.Text.Json.JsonSerializer.Serialize(command), null));
            if (_handlers.TryGetValue(command.Kind, out var handler))
            {
                handler.Apply(world, command);
                continue;
            }

            if (command.InhabitantId is not null && Enabled(NoticedPlayer))
            {
                Ask(world, _inhabitants.Get(command.InhabitantId), NoticedPlayer, "player", null);
            }
        }

        foreach (var due in _open.Values.Where(q => q.RetryAtTick is { } at && at <= world.Tick).ToList())
        {
            // Over the step's limit the question stays due and goes out in a later step.
            if (!MaySend(world))
            {
                break;
            }

            // Over the game hour's budget (A1587) it stays due as well; what the player raised still goes.
            if (!HasBudget(world, due.InhabitantId, due.Kind))
            {
                continue;
            }

            Resend(world, due);
        }

        probe?.Leave(PartAnswers);
        probe?.Enter(PartHeld);
        if (_open.Count > 0)
        {
            // A1487: questions that were held back go out once their inhabitant is free again, oldest first
            // (each one sent keeps the next back in turn).
            // A1587 S3 (R23): the higher rank first (the followed inhabitant, then what is new), each rank oldest first.
            foreach (var held in _open.Values.Where(q => q.RequestId.Length == 0 && !WaitsForNight(q.Kind)).OrderBy(q => RankOf(q.InhabitantId, q.Kind)).ToList())
            {
                // Over the step's limit the rest waits on as it is, in the same order, for the next step.
                if (!MaySend(world))
                {
                    break;
                }

                // Over the game hour's budget (A1587) a question keeps its question mark and waits on (R25).
                if (!HasBudget(world, held.InhabitantId, held.Kind))
                {
                    continue;
                }

                AskHeld(world, held);
            }
        }

        probe?.Leave(PartHeld);
        probe?.Enter(PartUnknownObject);
        if (Enabled(UnknownObject))
        {
            foreach (var inhabitant in _inhabitants.All)
            {
                // No room for another question: asking would be refused whatever the thing, so nothing is looked for.
                if (!HasRoom(inhabitant, UnknownObject))
                {
                    continue;
                }

                var unknown = NearestUnknown(world, inhabitant);

                // A1391 PR2 (B9 R10): a child asks someone familiar near first - answered so, nobody asks the decider.
                if (unknown is not null && _inhabitants.AnswerChild(world, inhabitant, unknown))
                {
                    continue;
                }

                if (unknown is not null)
                {
                    Ask(world, inhabitant, UnknownObject, "type:" + unknown.TypeId, unknown);
                }
            }
        }

        probe?.Leave(PartUnknownObject);
        probe?.Enter(PartUnknownInhabitant);
        if (Enabled(UnknownInhabitant))
        {
            // B4a R8: the other is at first an unknown human; who it is becomes a question (W1595), whose
            // options (approach, talk to, introduce ...) are the core's, the choice the decider's.
            // The nearest stranger (ties by id) it may ask about now: one cooling down or asked about
            // unknown_inhabitant_max_asks times already does not hide a second one (review GW3 #207).
            // Nobody asks who a sleeper is (W1744): every answer would be an action on a sleeper, which the
            // rule checker cancels; the question comes when the other is awake and in sight again.
            var cooldown = (long)_settings.AskCooldownHours * world.Calendar.Settings.TicksPerHour;
            var maxAsks = _settings.UnknownInhabitantMaxAsks ?? int.MaxValue;
            var everyone = _inhabitants.Ordered;
            foreach (var inhabitant in everyone)
            {
                if (!HasRoom(inhabitant, UnknownInhabitant))
                {
                    continue;
                }

                // One pass in id order instead of sorting everyone in sight: the nearest who passes wins,
                // and of two at the same distance the one met first here, which has the lower id. What is
                // asked of each is AskableStranger and MayAsk, piece by piece: a name not known, awake, not
                // asked about too often; room (above), no question open about them, not cooling down.
                var subjects = _openOf.GetValueOrDefault(inhabitant.Id);
                var radius = _inhabitants.SightRadiusMAt(inhabitant.Position); // A1689: the light where the asker stands
                Inhabitant? stranger = null;
                var nearest = double.MaxValue;
                for (var i = 0; i < everyone.Count; i++)
                {
                    var other = everyone[i];
                    if (ReferenceEquals(other, inhabitant))
                    {
                        continue;
                    }

                    var distance = Distance(inhabitant.Position, other.Position);
                    if (distance > radius || distance >= nearest
                        || other.Name is null || inhabitant.KnownNames.Contains(other.Id) || _inhabitants.IsAsleep(other)
                        || (subjects is not null && HasSubject(subjects, InhabitantSubject, other.Id)))
                    {
                        continue;
                    }

                    var asked = AskedWho(inhabitant, other);
                    if ((asked.LastAsked is { } last && world.Tick - last < cooldown) || asked.Asks >= maxAsks)
                    {
                        continue;
                    }

                    stranger = other;
                    nearest = distance;
                }

                if (stranger is not null)
                {
                    Ask(world, inhabitant, UnknownInhabitant, InhabitantSubject + stranger.Id, null);
                }
            }
        }

        probe?.Leave(PartUnknownInhabitant);
        probe?.Enter(PartUnknownFeeling);
        if (Enabled(UnknownFeeling) && UnknownFeelingOf is { } unknownFeeling)
        {
            // A3118 (TH171): the first pain is unknown and becomes a question - asked once, it waits like any question (no
            // interrupt, calm world). It stays the occasion even when the pain has eased before the question goes out.
            foreach (var inhabitant in _inhabitants.Ordered)
            {
                if (!HasRoom(inhabitant, UnknownFeeling) || unknownFeeling(inhabitant.Id) is not { } feeling)
                {
                    continue;
                }

                var subject = FeelingSubject + feeling.Condition + ":" + (feeling.Place ?? string.Empty);
                Ask(world, inhabitant, UnknownFeeling, subject, null);
                if (_openOf.GetValueOrDefault(inhabitant.Id) is { } open && HasSubject(open, string.Empty, subject))
                {
                    FeelingAsked?.Invoke(inhabitant.Id);
                }
            }
        }

        probe?.Leave(PartUnknownFeeling);
        if (Enabled(Leisure) && _settings.Leisure is { } leisure)
        {
            AskAtLeisure(world, leisure);
        }
    }

    /// <summary>
    /// B2663 (A1601, D871): an awake inhabitant without an open question, none of whose pressing needs is below the
    /// data's needs_at_least (<see cref="PressingNeeds"/>) and whose mood (boredom) is at least the data's
    /// value asks the decider what to do now - at most every every_hours game hours. The options are the core's as for
    /// any question without a subject; the AI chooses and thinks. Before this, once everything in reach was known,
    /// nobody asked any more and the days went silent.
    /// </summary>
    // A1794: what a free moment leaves out of its options - set by Send for every leisure request, also one held back and
    // sent later or sent again (review GW3 #531).
    private ICollection<string>? _notOffered;

    // A3221: what the question being built offers besides, after the failure it is about (failures.options_after).
    private IEnumerable<string> _offeredBesides = [];

    /// <summary>
    /// A3221 (GWTL #57461): why an action without a target would bring nothing where the inhabitant stands, or null; asked for the
    /// additional options after a failure (failures.options_after). Set by the host, null: nothing is known to refuse.
    /// </summary>
    public Func<Inhabitant, string, string?>? HereRefusal { get; set; }

    private void AskAtLeisure(World world, LeisureSettings leisure)
    {
        foreach (var inhabitant in _inhabitants.Ordered)
        {
            // D1086 (B2728): drive makes free moments come more often and with less strength - how often, never what.
            var every = (long)(leisure.EveryHours / Math.Max(0.01, TraitFactor.Of(leisure.EveryHoursByTrait, inhabitant.Traits)) * world.Calendar.Settings.TicksPerHour);

            // A1794 (D1212): one who stands idle is asked again sooner - three idle actions are a free moment, not hours.
            if (leisure.WhenIdle is { } idle && inhabitant.Activity?.Action == idle.Action)
            {
                every = Math.Min(every, Math.Max(1, (long)idle.EveryMinutes * world.Calendar.Settings.TicksPerHour / 60));
            }

            var needsAtLeast = leisure.NeedsAtLeast * TraitFactor.Of(leisure.NeedsAtLeastByTrait, inhabitant.Traits);
            // Busy is no free moment (review GW2 #309): something planned, a choice of the decider under way, or an
            // action only the core plans (decider_option false, e.g. a building step).
            if (_openOf.GetValueOrDefault(inhabitant.Id) is { Count: > 0 } || _inhabitants.IsAsleep(inhabitant)
                || inhabitant.Planned is not null || HeldBack(world, inhabitant, Leisure) || !HasBudget(world, inhabitant.Id, Leisure)
                || (inhabitant.Activity is { } doing && !_actions.Timing(doing.Action).Offered)
                || (_lastAsked.TryGetValue(inhabitant.Id + "|" + LeisureSubject, out var last) && world.Tick - last < every)
                || (leisure.Mood is { } moodId && (!inhabitant.Moods.TryGetValue(moodId, out var mood) || mood < (leisure.MoodAtLeast ?? 0))))
            {
                continue;
            }

            var presses = false;
            foreach (var (need, value) in inhabitant.Needs)
            {
                if (value < needsAtLeast && PressingNeeds.Contains(need))
                {
                    presses = true;
                    break;
                }
            }

            if (!presses)
            {
                // B2687 step 2: an intention of the morning is offered once - with a thing of its kind in sight as the
                // target (the core's options for it), or without a subject; the AI may take it up or not (PR2).
                var things = inhabitant.Ideas.Intentions.Count > 0 ? Perceived(inhabitant) : [];
                var intention = inhabitant.Ideas.Intentions.FirstOrDefault(i => i.AboutId is null || things.Any(t => t.TypeId == i.AboutId));
                var target = intention?.AboutId is { } typeId ? things.Where(t => t.TypeId == typeId).MinBy(t => ((t.Position.X - inhabitant.Position.X) * (t.Position.X - inhabitant.Position.X)) + ((t.Position.Z - inhabitant.Position.Z) * (t.Position.Z - inhabitant.Position.Z))) : null;
                _offering = intention;
                _offered = false;
                Ask(world, inhabitant, Leisure, LeisureSubject, target);
                _offering = null;

                // Used up only when a request really went out with it (review GW1 #333): a held-back question is asked
                // later as a plain free moment, and one whose action rests went out without it.
                if (intention is not null && _offered)
                {
                    inhabitant.Ideas.Use(intention);
                }
            }
        }
    }

    /// <summary>A1816 step 2: how an inhabitant feels (complaints, contract FeltCondition), set by the host; null = nothing felt.</summary>
    public Func<string, IReadOnlyList<FeltCondition>>? FeltOf { get; set; }

    private InhabitantState WithFelt(InhabitantState state, string inhabitantId)
    {
        if (FeltOf?.Invoke(inhabitantId) is { Count: > 0 } felt)
        {
            state.Conditions = [.. felt.Take(8)];
        }

        return state;
    }

    /// <summary>
    /// A3316 (GWTL #57740, B2543): how warm it feels to the inhabitant - the felt value its warmth need uses, so clothing, a fire or a
    /// shelter show in it - and what it wears with what it BELIEVES of that kind, the surest first. Wearing nothing says nothing.
    /// Only with the data's switch (body_in_request).
    /// </summary>
    private void WithBody(World world, Inhabitant inhabitant, InhabitantState state)
    {
        if (_settings.BodyInRequest is not { Enabled: true } body)
        {
            return;
        }

        state.FeltTemperatureC = _inhabitants.FeltTenthC(world, inhabitant) is { } felt ? felt / 10.0 : null;
        if (inhabitant.Worn is not { } id || !_objects.TryGet(id, out var worn))
        {
            return;
        }

        state.Worn =
        [
            new WornItem
            {
                Slot = body.WornSlot,
                TypeId = worn.TypeId,
                Properties = [.. inhabitant.Beliefs.About(worn.TypeId).Where(b => b.Belief.Value)
                    .OrderByDescending(b => b.Belief.Confidence).ThenBy(b => b.PropertyId, StringComparer.Ordinal).Take(MaxWornProperties).Select(b => b.PropertyId)],
                Label = _inhabitants.TypeLabelOf(inhabitant, worn.TypeId),
            },
        ];
    }

    /// <summary>A3316: the most properties told of a worn thing (the contract's maxItems of WornItem.properties).</summary>
    private const int MaxWornProperties = 8;

    /// <summary>A2405: an inhabitant's callings (set by the host); null = nothing counted. Its last days go with the look back only (A3317).</summary>
    public Func<string, IReadOnlyList<string>>? CallingsOf { get; set; }

    /// <summary>
    /// A1391 PR2 (B9 R4) / A3251 (GWTL #56240): the family the request names - a relative has died only as far as the asker
    /// knows; else still a living tie. A partner who died stays its partner until it knows (the world ended the partnership
    /// at the death). Null while it has none.
    /// </summary>
    internal List<FamilyTie>? FamilyFor(string inhabitantId)
    {
        var family = (FamilyOf?.Invoke(inhabitantId) ?? [])
            .Select(t => t.Deceased && KnowsDeath?.Invoke(inhabitantId, t.Other) == false
                ? new FamilyTie { Other = t.Other, Relation = t.Relation, Deceased = false }
                : t)
            .ToList();
        var partners = family.Count(t => t.Relation == Family.FamilyTreeView.Partner);
        foreach (var lost in PartnersLost?.Invoke(inhabitantId) ?? [])
        {
            if (!family.Exists(t => t.Other == lost))
            {
                family.Insert(partners++, new FamilyTie
                {
                    Other = lost,
                    Relation = Family.FamilyTreeView.Partner,
                    Deceased = KnowsDeath?.Invoke(inhabitantId, lost) != false,
                });
            }
        }

        if (_settings.SexInRequest == true && _inhabitants.TryGet(inhabitantId, out var asker))
        {
            family = [.. family.Select(t => new FamilyTie { Other = t.Other, Relation = t.Relation, Deceased = t.Deceased, Sex = SexOf(asker, t.Other) })]; // A3367
        }

        return family.Count > 0 ? family : null;
    }

    private InhabitantState WithLife(InhabitantState state, string inhabitantId)
    {
        // A1391 PR2 (B9 R4, R10): its family as it knows it (parents, children, siblings, partners) - for a child its
        // people to turn to; absent while it has none.
        if (FamilyFor(inhabitantId) is { } family)
        {
            state.Family = family;
        }

        // A1393 PR4 (B9 R21): the settlement it lives in; its sayings come with the culture entries (A3103) - absent while none.
        if (SettlementOf?.Invoke(inhabitantId) is { } settlement)
        {
            state.Settlement = new SettlementContext { Id = settlement };
        }

        if (CallingsOf?.Invoke(inhabitantId) is { Count: > 0 } callings)
        {
            state.Callings = [.. callings.Take(8)];
        }

        return state;
    }

    /// <inheritdoc/>
    public void WriteState(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        hasher.Write(_counter).Write(_open.Count);
        foreach (var q in _open.Values)
        {
            hasher.Write(q.Id).Write(q.InhabitantId).Write(q.Kind).Write(q.Subject).Write(q.RequestId).Write(q.AskedTick).Write(q.RetryAtTick ?? -1).Write(q.Options.Count);
            foreach (var (optionId, action, target) in q.Options)
            {
                hasher.Write(optionId).Write(action).Write(target ?? string.Empty);

                // Partners (combine, B2687) only where an option has some, so questions without keep their hashes.
                var partners = q.PartnersOf(optionId);
                if (partners.Count > 0)
                {
                    hasher.Write("partners").Write(partners.Count);
                    foreach (var partner in partners)
                    {
                        hasher.Write(partner);
                    }
                }

                // A3266: only where an option goes to a remembered place, so questions without keep their hashes.
                if (q.RememberedOf(optionId) is { } thingId)
                {
                    hasher.Write("remembered").Write(thingId);
                }
            }
        }

        hasher.Write(_lastAsked.Count);
        foreach (var (key, tick) in _lastAsked)
        {
            hasher.Write(key).Write(tick);
        }
    }

    /// <summary>
    /// The inhabitant noticed the player (e.g. did not understand what the player said, B2511): opens a
    /// question to the AI with a question mark, like a click, within the usual limits and cooldown.
    /// </summary>
    public void NoticePlayer(World world, string inhabitantId)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (Enabled(NoticedPlayer))
        {
            Ask(world, _inhabitants.Get(inhabitantId), NoticedPlayer, "player", null);
        }
    }

    private bool Enabled(string kind) =>
        _settings.Triggers.Any(t => t.Enabled && string.Equals(t.Kind.ToString(), kind, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A1487: whether a question of this trigger waits for the compute night (data: ask night) instead of
    /// going to the decider now. Omitted or immediate = now, as before.
    /// </summary>
    private bool WaitsForNight(string kind) =>
        NightAnswers && !LearnByDay && _settings.Triggers.Any(t => t.Enabled && t.Ask == TriggerAsk.Night && string.Equals(t.Kind.ToString(), kind, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A1487: whether a question of this trigger goes out even while its inhabitant is busy (data: interrupts).
    /// Always false while questions are never held back (no choice_protection_hours).
    /// </summary>
    private bool Interrupts(string kind) =>
        _settings.ChoiceProtectionHours > 0 && _settings.Triggers.Any(t => t.Enabled && t.Interrupts == true && string.Equals(t.Kind.ToString(), kind, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A1487, one thing at a time: whether a question of this trigger has to wait now, because its inhabitant
    /// is busy with the decider - a question of it is out with the decider, or a choice the decider made for
    /// it is queued (<see cref="Inhabitant.Planned"/>) or under way (its <see cref="Inhabitant.Activity"/>,
    /// walking there or doing it; the mark is <see cref="Activity.DecidedTick"/>). Read from the state alone.
    /// The protection ends by itself when the choice has finished, was cancelled or dropped (the activity is
    /// gone). Nothing holds questions back forever: an action that runs ends by its duration, and so does
    /// the wait of a choice queued behind it; what has no end of its own - a question that is out, a walk -
    /// protects only for the data's hours (choice_protection_hours). The rule does not hold for a trigger that
    /// interrupts (data), nor for a choice that has gone stale by neglect
    /// (<see cref="InhabitantsSystem.StaleByNeglect"/>: a need below its neglect threshold that the choice
    /// does not serve). An answer still replaces whatever is queued or walked to, as before; the rule only
    /// keeps the questions from going out.
    /// </summary>
    private bool HeldBack(World world, Inhabitant inhabitant, string kind)
    {
        var hours = _settings.ChoiceProtectionHours ?? 0;
        if (hours <= 0 || Interrupts(kind))
        {
            return false;
        }

        var limit = (long)Math.Round(hours * world.Calendar.Settings.TicksPerHour);
        var walking = inhabitant.Activity is { RemainingTicks: null };

        // Under way: doing it (ends by itself), or walking there within the limit. Queued: its turn comes when
        // the running action ends; behind a walk it waits within the limit only.
        return Protects(inhabitant.Activity, bounded: !walking) || Protects(inhabitant.Planned, bounded: !walking)
            || OutWithTheDecider(inhabitant, world.Tick, limit);

        bool Protects(Activity? choice, bool bounded) =>
            choice?.DecidedTick is { } since && (bounded || world.Tick - since < limit) && !_inhabitants.StaleByNeglect(inhabitant, choice.Action);
    }

    /// <summary>Whether a question of the inhabitant is out with the decider and was asked less than <paramref name="limit"/> ticks ago.</summary>
    private bool OutWithTheDecider(Inhabitant inhabitant, long tick, long limit)
    {
        if (_openOf.TryGetValue(inhabitant.Id, out var questions))
        {
            foreach (var question in questions)
            {
                if (question.RequestId.Length > 0 && tick - question.AskedTick < limit)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// A1487: a question that was held back, looked at once its inhabitant is free: it goes to the decider if
    /// what raised it still holds (the trigger's own condition for its subject: a thing of the type in sight
    /// and still not understood; the other in sight, awake, its name unknown, not asked about too often).
    /// Otherwise it lapses. Nothing is lost by that: the trigger raises the question anew the moment the
    /// thing is in sight again (no cooldown has begun), while a request without its subject among the
    /// options would be an AI call for nothing. A question about nothing in the world (the player) is asked.
    /// </summary>
    private void AskHeld(World world, OpenQuestion held)
    {
        var inhabitant = _inhabitants.Get(held.InhabitantId);
        if (HeldBack(world, inhabitant, held.Kind))
        {
            return;
        }

        WorldObject? target = null;
        var holds = true;
        if (held.Kind == UnknownObject)
        {
            var typeId = held.Subject[TypeSubject.Length..];
            target = inhabitant.Beliefs.About(typeId).Any() ? null : Perceived(inhabitant).FirstOrDefault(o => o.TypeId == typeId);
            holds = target is not null;
        }
        else if (held.Kind == UnknownInhabitant)
        {
            holds = PerceivedInhabitants(inhabitant).Any(o => InhabitantSubject + o.Id == held.Subject && AskableStranger(inhabitant, o));
        }

        if (!holds)
        {
            Close(world, held, "question_failed", Lapsed);
            return;
        }

        _counter++;
        var sent = Send(world, inhabitant, held.Id, held.Kind, held.Subject, target);
        NoteAsked(world, inhabitant, held.Kind, held.Subject);
        if (sent is null)
        {
            Close(world, held, "question_failed", Lapsed); // A3121: no option left
            return;
        }

        SetOpen(sent);
    }

    /// <summary>
    /// Whether the inhabitant may ask who the other is (trigger unknown_inhabitant): the other has a name it
    /// does not know, is awake, and it has not asked about them the data's number of times yet.
    /// </summary>
    private bool AskableStranger(Inhabitant inhabitant, Inhabitant other) =>
        other.Name is not null && !inhabitant.KnownNames.Contains(other.Id) && !_inhabitants.IsAsleep(other)
        && AsksAbout(inhabitant, other) < (_settings.UnknownInhabitantMaxAsks ?? int.MaxValue);

    /// <summary>
    /// What begins when a question is really asked (not while it is only held back): the cooldown of its
    /// subject and, for who-is-that, its count for the pair. The only place that writes
    /// <see cref="_lastAsked"/>; for a subject that is an inhabitant it drops what <see cref="AskedWho"/>
    /// keeps about the pair, so that is read again from the table.
    /// </summary>
    private void NoteAsked(World world, Inhabitant inhabitant, string kind, string subject)
    {
        _lastAsked[inhabitant.Id + "|" + subject] = world.Tick;
        if (kind == UnknownInhabitant)
        {
            var asks = AsksKey(inhabitant, subject);
            _lastAsked[asks] = _lastAsked.GetValueOrDefault(asks) + 1;
        }

        if (subject.StartsWith(InhabitantSubject, StringComparison.Ordinal))
        {
            _askedWho.Remove((inhabitant.Id, subject[InhabitantSubject.Length..]));
        }
    }

    /// <summary>
    /// The nearest perceived object whose type the inhabitant has no belief about and is not cooling down on
    /// (ties by id): a thing it asked about lately without learning anything (the answer did not teach the type,
    /// the question lapsed) does not hide a second unknown thing a little farther away (A1551). A thing it is
    /// asking about right now (its cooldown runs from the asking) keeps its place - nothing more is asked about
    /// things meanwhile, so questions about things do not take the room that questions about strangers need.
    /// This runs
    /// every tick for every inhabitant that has room for a question, so it walks only the objects of the
    /// types the inhabitant knows nothing about (none at all once it knows something about every kind of
    /// thing there is), without sorting.
    /// </summary>
    private WorldObject? NearestUnknown(World world, Inhabitant inhabitant)
    {
        var sightHere = _inhabitants.SightRadiusMAt(inhabitant.Position);
        var radiusSquared = sightHere * sightHere;
        WorldObject? best = null;
        var bestDistance = double.MaxValue;
        var position = inhabitant.Position;
        var byType = _objects.ByType;
        for (var t = 0; t < byType.Count; t++)
        {
            var objects = byType[t].Objects;
            if (objects.Count == 0 || inhabitant.Beliefs.Knows(byType[t].TypeId))
            {
                continue;
            }

            WorldObject? nearest = null;
            var nearestDistance = double.MaxValue;
            for (var i = 0; i < objects.Count; i++)
            {
                var obj = objects[i];
                var dx = obj.Position.X - position.X;
                var dz = obj.Position.Z - position.Z;
                var d = (dx * dx) + (dz * dz);
                if (d <= radiusSquared && (d < nearestDistance || (d == nearestDistance && string.CompareOrdinal(obj.Id, nearest!.Id) < 0)))
                {
                    nearest = obj;
                    nearestDistance = d;
                }
            }

            if (nearest is not null
                && (nearestDistance < bestDistance || (nearestDistance == bestDistance && string.CompareOrdinal(nearest.Id, best!.Id) < 0))
                && (HasOpenQuestion(inhabitant.Id, nearest.TypeId) || !CoolingDown(world, inhabitant, TypeSubject + nearest.TypeId)))
            {
                best = nearest;
                bestDistance = nearestDistance;
            }
        }

        return best;
    }

    /// <summary>The object types the inhabitant perceives right now, nearest first, each once (W1737).</summary>
    internal IReadOnlyList<string> PerceivedTypes(Inhabitant inhabitant) =>
        [.. Perceived(inhabitant).Select(o => o.TypeId).Distinct(StringComparer.Ordinal)];

    /// <summary>The type of a thing in the world by its id; null when there is no such thing (any more).</summary>
    internal string? TypeOf(string objectId) => _objects.TryGet(objectId, out var thing) ? thing.TypeId : null;

    // Scratch of a look around (one at a time, on the simulation thread): who or what lies in sight, with
    // its distance, before it is put in order.
    private readonly List<(double Distance, WorldObject Thing)> _thingsInSight = [];
    private readonly List<(double Distance, Inhabitant Other)> _othersInSight = [];

    private static readonly Comparison<(double Distance, WorldObject Thing)> NearestThingFirst = (a, b) =>
    {
        var byDistance = a.Distance.CompareTo(b.Distance);
        return byDistance != 0 ? byDistance : string.CompareOrdinal(a.Thing.Id, b.Thing.Id);
    };

    private static readonly Comparison<(double Distance, Inhabitant Other)> NearestOtherFirst = (a, b) =>
    {
        var byDistance = a.Distance.CompareTo(b.Distance);
        return byDistance != 0 ? byDistance : string.CompareOrdinal(a.Other.Id, b.Other.Id);
    };

    /// <summary>
    /// The objects within the perception radius as it is right now (B2594), nearest first, ties by id. Only
    /// what lies in sight is put in order, not every object of the world; ids are unique, so the order is
    /// the same whatever sorts it.
    /// </summary>
    private List<WorldObject> Perceived(Inhabitant inhabitant)
    {
        var radius = _inhabitants.SightRadiusMAt(inhabitant.Position);
        var position = inhabitant.Position;
        var all = _objects.Ordered;
        var inSight = _thingsInSight;
        inSight.Clear();
        for (var i = 0; i < all.Count; i++)
        {
            // AK1a: what it holds is in its hand (distance 0); what another holds is no thing for it.
            if (_objects.HeldBy(all[i].Id) is { } holder && holder != inhabitant.Id)
            {
                continue;
            }

            var distance = Distance(position, all[i].Position);
            if (distance <= radius)
            {
                inSight.Add((distance, all[i]));
            }
        }

        inSight.Sort(NearestThingFirst);
        var things = new List<WorldObject>(inSight.Count);
        foreach (var (_, thing) in inSight)
        {
            things.Add(thing);
        }

        inSight.Clear();
        return things;
    }

    private const string InhabitantSubject = "inhabitant:";

    /// <summary>
    /// How often the inhabitant has asked who another is (unknown_inhabitant). Kept with the cooldowns under
    /// an own key prefix (value = count, not a tick), so it is saved and hashed with them.
    /// </summary>
    private long AsksAbout(Inhabitant inhabitant, Inhabitant other) => _lastAsked.GetValueOrDefault(AsksKey(inhabitant, InhabitantSubject + other.Id));

    private static string AsksKey(Inhabitant inhabitant, string subject) => "asks|" + inhabitant.Id + "|" + subject;

    /// <summary>
    /// When the inhabitant last asked who the other is (null = never) and how often: the two entries of
    /// <see cref="_lastAsked"/> (cooldown and count), looked up by key once and kept by the pair until
    /// <see cref="NoteAsked"/> writes one of them.
    /// </summary>
    private (long? LastAsked, long Asks) AskedWho(Inhabitant inhabitant, Inhabitant other)
    {
        if (!_askedWho.TryGetValue((inhabitant.Id, other.Id), out var asked))
        {
            asked = (_lastAsked.TryGetValue(inhabitant.Id + "|" + InhabitantSubject + other.Id, out var last) ? last : null, AsksAbout(inhabitant, other));
            _askedWho[(inhabitant.Id, other.Id)] = asked;
        }

        return asked;
    }

    /// <summary>
    /// Throws away everything that is only worked out from the state (the open questions per inhabitant,
    /// who asked about whom) and builds it anew from the state, as a load does. Nothing may depend on
    /// whether this is called: a test runs a world with it before every tick against one without.
    /// </summary>
    internal void ForgetDerived()
    {
        _askedWho.Clear();
        _openOf.Clear();
        foreach (var question in _open.Values)
        {
            Index(question);
        }
    }

    /// <summary>
    /// Whether a question about the subject may be asked now: room for one more, none open about it, not
    /// cooling down. A trigger that interrupts (A1487) is not kept out by questions that only wait, held back
    /// or for the night: the player always goes first.
    /// </summary>
    private bool MayAsk(World world, Inhabitant inhabitant, string subject, string kind)
    {
        // A free moment keeps its own every_hours (scaled by drive, D1086); ask_cooldown_hours would hold it to at least that.
        var questions = _openOf.GetValueOrDefault(inhabitant.Id);
        return Decides?.Invoke(inhabitant) != false
            && HasRoom(inhabitant, kind)
            && !(questions is not null && HasSubject(questions, string.Empty, subject))
            && (kind == Leisure || !CoolingDown(world, inhabitant, subject));
    }

    /// <summary>Whether the inhabitant asked about the subject less than ask_cooldown_hours ago.</summary>
    private bool CoolingDown(World world, Inhabitant inhabitant, string subject)
    {
        // A1778: a failure is asked about again only after the data's own hours (once per kind of failure).
        var cooldown = subject.StartsWith(FailedSubject, StringComparison.Ordinal) && _settings.Failures is { } failures
            ? (long)Math.Round(failures.AskAgainAfterHours * world.Calendar.Settings.TicksPerHour)
            : (long)_settings.AskCooldownHours * world.Calendar.Settings.TicksPerHour;
        return _lastAsked.TryGetValue(inhabitant.Id + "|" + subject, out var last) && world.Tick - last < cooldown;
    }

    /// <summary>
    /// Whether the inhabitant has room for another open question of this trigger (the first thing
    /// <see cref="MayAsk"/> asks, whatever the subject): fewer open questions than the data allows, where a
    /// trigger that interrupts (A1487) does not count the ones that only wait (never sent: held back, or for the night).
    /// </summary>
    private bool HasRoom(Inhabitant inhabitant, string kind)
    {
        var questions = _openOf.GetValueOrDefault(inhabitant.Id);
        // A1391 PR2 (B9 R10): a child has its own limit of open questions (knowledge data child_questions.max_open).
        var limit = Knowledge?.ChildQuestions is { } children && inhabitant.LifeStage is { } stage && children.Stages.Contains(stage)
            ? Math.Min(children.MaxOpen, _settings.MaxOpenQuestions)
            : _settings.MaxOpenQuestions;
        if (questions is null || questions.Count < limit)
        {
            return true;
        }

        if (!Interrupts(kind))
        {
            return false;
        }

        var sent = 0;
        foreach (var question in questions)
        {
            sent += question.RequestId.Length == 0 ? 0 : 1;
        }

        return sent < _settings.MaxOpenQuestions;
    }

    /// <summary>Whether one of the questions is about <paramref name="prefix"/> followed by <paramref name="id"/> (without building that string).</summary>
    private static bool HasSubject(List<OpenQuestion> questions, string prefix, string id)
    {
        foreach (var question in questions)
        {
            if (IsSubject(question.Subject, prefix, id))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a subject is <paramref name="prefix"/> followed by <paramref name="id"/> (without building that string).</summary>
    private static bool IsSubject(string subject, string prefix, string id) =>
        subject.Length == prefix.Length + id.Length && subject.StartsWith(prefix, StringComparison.Ordinal) && subject.EndsWith(id, StringComparison.Ordinal);

    /// <summary>Adds an open question. With <see cref="SetOpen"/> and <see cref="RemoveOpen"/> the only way to write <see cref="_open"/>.</summary>
    private void AddOpen(OpenQuestion question)
    {
        _open.Add(question.Id, question);
        Index(question);
    }

    /// <summary>Puts a changed question (a new request, a retry tick) in the place of the open one with its id.</summary>
    private void SetOpen(OpenQuestion question)
    {
        _open[question.Id] = question;
        var questions = _openOf.GetValueOrDefault(question.InhabitantId);
        var at = questions?.FindIndex(q => q.Id == question.Id) ?? -1;
        if (at >= 0)
        {
            questions![at] = question;
        }
        else
        {
            Index(question);
        }
    }

    /// <summary>Takes an open question away; false if it was not open.</summary>
    /// <summary>A1392 PR1: one who died asks nothing any more - its open questions go (no answer can reach it).</summary>
    public void DropQuestionsOf(World world, string inhabitantId)
    {
        ArgumentNullException.ThrowIfNull(world);
        foreach (var question in _openOf.GetValueOrDefault(inhabitantId)?.ToList() ?? [])
        {
            RemoveOpen(question);
        }

        _openOf.Remove(inhabitantId);
    }

    private bool RemoveOpen(OpenQuestion question)
    {
        if (!_open.Remove(question.Id))
        {
            return false;
        }

        _openOf.GetValueOrDefault(question.InhabitantId)?.RemoveAll(q => q.Id == question.Id);
        return true;
    }

    private void Index(OpenQuestion question)
    {
        if (!_openOf.TryGetValue(question.InhabitantId, out var questions))
        {
            _openOf[question.InhabitantId] = questions = [];
        }

        questions.Add(question);
    }

    private void Ask(World world, Inhabitant inhabitant, string kind, string subject, WorldObject? target)
    {
        if (!MayAsk(world, inhabitant, subject, kind))
        {
            return;
        }

        _counter++;
        var questionId = string.Create(CultureInfo.InvariantCulture, $"q-{_counter:000000}");

        // A question that waits for the night opens with its question mark but asks nobody by day: no
        // request, no options; the night's question job answers it (NightJobsSystem). A question that is
        // held back (A1487) opens the same way and is asked once its inhabitant is free again (AskHeld).
        // Over the step's limit (max_requests_per_step) a question waits the same way and goes out in a
        // later step as one that was held back.
        var held = !WaitsForNight(kind) && (HeldBack(world, inhabitant, kind) || !MaySend(world) || !HasBudget(world, inhabitant.Id, kind));
        var question = held || WaitsForNight(kind)
            ? new OpenQuestion(questionId, inhabitant.Id, kind, subject, string.Empty, world.Tick, [])
            : Send(world, inhabitant, questionId, kind, subject, target);
        if (question is null)
        {
            // A3121: no option left - nothing to ask; its cooldown begins as if asked, so it is not tried every step.
            NoteAsked(world, inhabitant, kind, subject);
            return;
        }

        AddOpen(question);
        if (!held)
        {
            NoteAsked(world, inhabitant, kind, subject);
        }

        _inhabitants.Report(new WorldEvent(EventOf(question, "question_opened"), world.Tick, inhabitant.Id, null, question.Id));
    }

    // What a passing action of the request that is being built would carry to each of the others it has
    // something for: found when the options are built, read when the request names the topic of an option
    // (what is not kept here is looked for there, as before). The asker's and the others' beliefs do not
    // change in between. Empty outside Send.
    private readonly Dictionary<(string Action, string OtherId), (string TypeId, string PropertyId, Objects.Belief Belief)> _passable = [];

    /// <summary>
    /// Whether one more request may go to the decider in this step (max_requests_per_step; no value = no
    /// limit). The data bound the cost of one step, not what is asked: what is over waits and is asked later.
    /// </summary>
    private bool MaySend(World world)
    {
        if (_settings.MaxRequestsPerStep is not { } most)
        {
            return true;
        }

        return _sentTick != world.Tick || _sentInStep < most;
    }

    /// <summary>
    /// A1587 (B7 R23, R24, R26): whether a request of this inhabitant and kind may go now - its rank is allowed at the
    /// game's speed and the hour's budget has room. What the player raised (being noticed) always goes; without a
    /// budget everything does.
    /// </summary>
    private bool HasBudget(World world, string inhabitantId, string kind)
    {
        if (Quiet?.Invoke() == true)
        {
            return false;
        }

        if (Budget is null)
        {
            return true;
        }

        var rank = RankOf(inhabitantId, kind);
        return rank <= AiBudget.RankPlayer || (Budget.Allows(rank) && Budget.HasRoom(world.Tick));
    }

    /// <summary>The rank of a day request (A1587 S3); every request ranks alike without a budget.</summary>
    private int RankOf(string inhabitantId, string kind) =>
        Budget?.RankOf(inhabitantId, kind, id => _inhabitants.TryGet(id, out var who) ? who.Position : null) ?? AiBudget.RankOther;

    /// <summary>
    /// Builds and sends one decision request; null when no option is left (A3121, GWTL #52073): a request without an option
    /// breaks the contract and asks nothing - the question is not asked, and the step's count and the hour's budget count only
    /// requests that go out.
    /// </summary>
    private OpenQuestion? Send(World world, Inhabitant inhabitant, string questionId, string kind, string subject, WorldObject? target)
    {
        var probe = world.Probe;
        probe?.Enter(PartRequest);
        var requestId = DecisionIds.RequestId(world.Seed, world.Tick, inhabitant.Id, _counter);

        // One look around per request: the options and the request describe the same moment.
        probe?.Enter(PartRequestLook);
        var others = PerceivedInhabitants(inhabitant);
        var things = Perceived(inhabitant);
        probe?.Leave(PartRequestLook);
        probe?.Enter(PartRequestOptions);
        _passable.Clear();
        LastUndescribed = 0;
        IReadOnlyDictionary<string, IReadOnlyList<string>>? partners = null;
        IReadOnlyDictionary<string, string>? remembered = null;
        var options = kind == BuildStuck && StuckOptions is { } stuck
            ? Shuffled(stuck(inhabitant.Id, subject), OrderSeed(world.Seed, questionId))
            : kind == BuildSite && SiteOptions is { } sites
            ? Shuffled(sites(inhabitant.Id, subject), OrderSeed(world.Seed, questionId))
            : OfTwo(kind) && ProposalOptions is { } proposal
            ? Shuffled(proposal(kind, inhabitant.Id, subject), OrderSeed(world.Seed, questionId))
            : BuildOptionsFor(kind, subject, inhabitant, target, world.Tick, others, things, OrderSeed(world.Seed, questionId), out partners, out remembered);
        probe?.Leave(PartRequestOptions);
        if (options.Count == 0)
        {
            _passable.Clear();
            probe?.Leave(PartRequest);
            return null;
        }

        if (_sentTick != world.Tick)
        {
            _sentTick = world.Tick;
            _sentInStep = 0;
        }

        _sentInStep++;
        if (kind != NoticedPlayer)
        {
            Budget?.Note(world.Tick);
        }

        probe?.Enter(PartRequestBuild);
        var request = BuildRequest(world, inhabitant, requestId, options, others, things, partners);
        DescribeRemembered(world, inhabitant, request, remembered);
        if (kind == BuildStuck)
        {
            request.Building = StuckContext?.Invoke(inhabitant.Id, subject);
        }

        // A1373: where to build - each option carries its place (how far, near what the builder knows), never a value (PR2).
        if (kind == BuildSite && SitePlaces?.Invoke(inhabitant.Id, subject) is { } places)
        {
            request.Occasion = BuildSite;
            // The places follow the options through the same shuffle (review GW2 #526): Shuffled cuts to MaxOptions first and
            // then shuffles exactly options.Count items with this seed, so shuffling their positions alike gives each sent
            // option its place - the same coupling InDataOrder undoes (D1025). A changed Shuffled must change both.
            var order = Enumerable.Range(0, options.Count).ToList();
            Shuffle(order, OrderSeed(world.Seed, questionId));
            var sentOptions = request.Options.ToList();
            for (var sent = 0; sent < sentOptions.Count && sent < order.Count; sent++)
            {
                sentOptions[sent].Place = order[sent] < places.Count ? places[order[sent]] : null;
            }
        }

        // A1390 PR2: who asked to stay together - by the name the one asked knows, never a judgement.
        if (OfTwo(kind))
        {
            request.Occasion = kind;
            request.Proposal = new PartnershipProposal
            {
                Proposer = subject,
                KnownName = _inhabitants.TryGet(subject, out var proposer) && proposer.Name is { } proposerName && inhabitant.KnownNames.Contains(subject) ? proposerName : null,
            };
        }

        // A3118: a feeling felt for the first time says which and where - also when it has eased and is no longer felt.
        if (kind == UnknownFeeling)
        {
            request.Occasion = UnknownFeeling;
            request.Feeling = FeelingOf(subject);
        }

        // A1778: a failed action says what failed and why (never what would work, PR2).
        if (kind == ActionFailed)
        {
            request.Occasion = ActionFailed;
            request.Failure = FailureOf(subject);
        }

        // Why the core asks (B2663, GW2 #308): a free moment says so, so the prompt can name it (v10 'Right now').
        if (kind == Leisure)
        {
            request.Occasion = Leisure;
            if (_offering is { } offered && options.Any(o => o.Action == offered.Action))
            {
                _offered = true;
                request.Occasion = IntentionOccasion;
                request.Intention = new MorningIntention
                {
                    Action = offered.Action,
                    About = offered.AboutId is { } about ? new Subject { Kind = Enum.Parse<SubjectKind>(offered.AboutKind ?? "type", ignoreCase: true), Id = about } : null,
                    Thought = offered.Thought is { } text ? new GeneratedText { Locale = Enum.Parse<Locale>(DisplayLocale, ignoreCase: true), Text = text } : null,
                };
            }
        }

        _passable.Clear();
        probe?.Leave(PartRequestBuild);
        probe?.Enter(PartRequestJson);
        var json = ContractSerializer.Serialize(request, ValidateRequests);
        probe?.Leave(PartRequestJson);
        // A3276: how many options were left out because the request could not describe their target (none = no note).
        UndescribedOptions += LastUndescribed;
        Log.Add(new DecisionLogEntry(DecisionLogKind.Request, requestId, world.Tick, json, LastUndescribed > 0 ? string.Create(CultureInfo.InvariantCulture, $"undescribed_options:{LastUndescribed}") : null));
        _port.Send(requestId, json);
        probe?.Leave(PartRequest);
        return new OpenQuestion(questionId, inhabitant.Id, kind, subject, requestId, world.Tick, options, Partners: partners, Json: json, Remembered: remembered);
    }

    /// <summary>Sends a question again after a retryable error, with the current state and a new request id.</summary>
    private void Resend(World world, OpenQuestion question)
    {
        _counter++;
        WorldObject? target = null;
        // The subject is the first target in the data's order (D1025: the sent order is shuffled from the request id).
        var targetId = InDataOrder(question, world.Seed).Select(o => o.TargetId).FirstOrDefault(id => id is not null);
        if (targetId is not null && _objects.TryGet(targetId, out var found))
        {
            target = found;
        }

        var resent = Send(world, _inhabitants.Get(question.InhabitantId), question.Id, question.Kind, question.Subject, target);
        if (resent is null)
        {
            Close(world, question, "question_failed", Lapsed); // A3121: no option left
            return;
        }

        SetOpen(resent with { AskedTick = question.AskedTick });
    }

    /// <summary>
    /// A1373 step 2 (D850): asks the decider what to do about a stuck building, with the options the core leaves
    /// open (<see cref="StuckOptions"/>) and the building's lines (<see cref="StuckContext"/>). A day decision like
    /// any other: it goes out only within the step's limit (max_requests_per_step); false if it did not go out now
    /// (the building asks again in a later tick). Answered, the choice is an activity like every decision.
    /// </summary>
    public bool AskBuildStuck(World world, string inhabitantId, string typeId)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (!MaySend(world) || !HasBudget(world, inhabitantId, BuildStuck) || StuckOptions is null || _openOf.GetValueOrDefault(inhabitantId)?.Any(q => q.Kind == BuildStuck && q.Subject == typeId) == true)
        {
            return false;
        }

        _counter++;
        var questionId = string.Create(CultureInfo.InvariantCulture, $"q-{_counter:000000}");
        var inhabitant = _inhabitants.Get(inhabitantId);
        var question = Send(world, inhabitant, questionId, BuildStuck, typeId, null);
        if (question is null)
        {
            return false; // A3121: no option left
        }

        AddOpen(question);
        _inhabitants.Report(new WorldEvent("question_opened", world.Tick, inhabitant.Id, null, question.Id));
        return true;
    }

    /// <summary>
    /// A1373 (D827 R15): asks the decider where to build an approved invention, with the places the core found
    /// (<see cref="SiteOptions"/>, <see cref="SitePlaces"/>). Within the step's limit like any day decision; false if
    /// it did not go out now. Answered, the choice moves the site (<see cref="SiteAnswered"/>) - no walk.
    /// </summary>
    public bool AskBuildSite(World world, string inhabitantId, string typeId)
    {
        ArgumentNullException.ThrowIfNull(world);
        // A1587 S2 (review GW2 #526): the hour's budget holds for where to build as for a stuck building; without room the nearest place stays.
        if (!MaySend(world) || !HasBudget(world, inhabitantId, BuildSite) || SiteOptions is null || _openOf.GetValueOrDefault(inhabitantId)?.Any(q => q.Kind == BuildSite && q.Subject == typeId) == true)
        {
            return false;
        }

        _counter++;
        var questionId = string.Create(CultureInfo.InvariantCulture, $"q-{_counter:000000}");
        var question = Send(world, _inhabitants.Get(inhabitantId), questionId, BuildSite, typeId, null);
        if (question is null)
        {
            return false; // A3121: no option left
        }

        AddOpen(question);
        _inhabitants.Report(new WorldEvent("question_opened", world.Tick, inhabitantId, null, question.Id));
        return true;
    }

    /// <summary>
    /// A1390 PR2 (B9 R7): asks the one proposed to whether it says yes - accept or decline towards who asked
    /// (<see cref="ProposalOptions"/>). Within the step's limit and the hour's budget like any day decision; false if it did
    /// not go out now (the family system asks again later, within the proposal's window).
    /// </summary>
    public bool AskPartnership(World world, string askedId, string proposerId) => AskPair(world, PartnershipProposed, askedId, proposerId);

    /// <summary>
    /// A1390 PR2/PR3: asks one of two about the other's wish (<paramref name="kind"/>: a proposal or a wish for a child) - accept
    /// or decline towards who asked (<see cref="ProposalOptions"/>). Within the step's limit and the hour's budget; false if it
    /// did not go out now (the family system asks again later, within the window).
    /// </summary>
    public bool AskPair(World world, string kind, string askedId, string proposerId)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (!OfTwo(kind) || !MaySend(world) || !HasBudget(world, askedId, kind) || ProposalOptions is null || IsAskingPair(kind, askedId, proposerId))
        {
            return false;
        }

        _counter++;
        var questionId = string.Create(CultureInfo.InvariantCulture, $"q-{_counter:000000}");
        var question = Send(world, _inhabitants.Get(askedId), questionId, kind, proposerId, null);
        if (question is null)
        {
            return false; // A3121: no option left
        }

        AddOpen(question);
        _inhabitants.Report(new WorldEvent("question_opened", world.Tick, askedId, null, question.Id));
        return true;
    }

    /// <summary>Whether a proposal question of an inhabitant about who asked is open (A1390 PR2).</summary>
    public bool IsAskingPartnership(string askedId, string proposerId) => IsAskingPair(PartnershipProposed, askedId, proposerId);

    /// <summary>Whether a question of two of this kind to an inhabitant about who asked is open (A1390 PR3).</summary>
    public bool IsAskingPair(string kind, string askedId, string proposerId) =>
        _openOf.GetValueOrDefault(askedId)?.Any(q => q.Kind == kind && q.Subject == proposerId) == true;

    /// <summary>Whether a stuck-building question of an inhabitant about an invention type is open (A1373 step 2).</summary>
    public bool IsAskingAboutBuilding(string inhabitantId, string typeId) =>
        _openOf.GetValueOrDefault(inhabitantId)?.Any(q => q.Kind == BuildStuck && q.Subject == typeId) == true;

    /// <summary>Most options a decision request may hold (contract decision-request: options maxItems).</summary>
    public const int MaxOptions = 32;

    /// <summary>
    /// Options the core allows: object actions on the subject and every action without a target (target
    /// kind from the action vocabulary), each only while the asker's needs suggest it (<see cref="Behaviour.UtilityBrain.NeedSuggests"/>)
    /// and it does not rest after repeats without effect (W1696).
    /// </summary>
    /// <summary>The options of a question of this kind: a free moment leaves out the data's not_offered (A1794).</summary>
    private List<(string OptionId, string Action, string? TargetId)> BuildOptionsFor(string kind, string subject, Inhabitant asker, WorldObject? target, long tick, List<Inhabitant> others, List<WorldObject> things, int orderSeed, out IReadOnlyDictionary<string, IReadOnlyList<string>>? partners, out IReadOnlyDictionary<string, string>? remembered)
    {
        _notOffered = kind == Leisure ? _settings.Leisure?.NotOffered : null;
        _offeredBesides = kind == ActionFailed && FailureOf(subject) is { } failure && _settings.Failures?.OptionsAfter is { } after && after.TryGetValue(failure.Reason, out var besides) ? besides : [];
        try
        {
            return BuildOptions(asker, target, tick, others, things, orderSeed, out partners, out remembered);
        }
        finally
        {
            _notOffered = null;
            _offeredBesides = [];
        }
    }

    private List<(string OptionId, string Action, string? TargetId)> BuildOptions(Inhabitant asker, WorldObject? target, long tick, List<Inhabitant> others, List<WorldObject> things, int orderSeed, out IReadOnlyDictionary<string, IReadOnlyList<string>>? partners, out IReadOnlyDictionary<string, string>? remembered)
    {
        List<Inhabitant>? awake = null;
        var raw = new List<(string Action, string? TargetId, string? Partner)>();
        var passOn = new List<(string Action, string? TargetId, string? Partner)>();
        var meeting = new List<(string Action, string? TargetId, string? Partner)>();

        // B2687 (review GW1 #333): the intention a free moment offers is an option even when the needs do not suggest
        // it (e.g. inspecting a thing no longer new), first so the limit never cuts it; Rests and HasPurpose still hold.
        var intended = _offering?.Action;
        var first = new List<(string Action, string? TargetId, string? Partner)>();
        foreach (var action in _actions.OfferedActions)
        {
            // A1794 (D1212): a free moment does not offer what the data leave out (standing idle).
            if (_notOffered?.Contains(action) == true)
            {
                continue;
            }

            // The intention bypasses the needs, not the rule for made things (review GW2 #358): no 'use' on clay.
            var isIntended = action == intended && (target is null || _brain.BelievesMadeFor(asker, action, target.TypeId));

            // Only what the asker's needs suggest (F5275 A): no sleep offered to someone wide awake, so a
            // queued answer cannot chain sleeps while thirsty.
            // B9 R1: only what its life phase allows (data) - checked by the core, not the prompt.
            if (ActionAllowed?.Invoke(asker, action) == false)
            {
                continue;
            }

            // A1393 PR2b (B9 R23): nothing the core would refuse at the thing's place (a crossing only at the shore, in calm
            // weather, with strength) - checked by the core, not the prompt.
            if (ThingRefusal?.Invoke(asker, action, target) is not null)
            {
                continue;
            }

            // A meeting option without a need of its own (approach a stranger) is offered whatever the needs say, as
            // before A1726 gave approach a consideration (cold); options with a need (talk_to) still yield to the
            // considerations as before (review GW2 #479).
            // A1392 PR2 (B2472): at a body or a grave only the remains actions, and those only there - no need of their own.
            if (RemainsAllow?.Invoke(action, target) == false
                || (_actionTargets.GetValueOrDefault(action, VocabularyEntryTarget.None) == VocabularyEntryTarget.Object && target is null && RemainsAction?.Invoke(action) == true))
            {
                continue;
            }

            var atRemains = target is not null && RemainsAction?.Invoke(action) == true;
            if (!isIntended && !atRemains && !_brain.NeedSuggests(asker, action, target?.TypeId) && IsFamilyAction?.Invoke(action) != true
                && (Knowledge is not { } meets || InhabitantsSystem.MeetingOptionsOf(meets, action)?.Any(o => o.Need is null) != true))
            {
                continue;
            }

            switch (_actionTargets.GetValueOrDefault(action, VocabularyEntryTarget.None))
            {
                case VocabularyEntryTarget.Object when target is not null && !Rests(asker, action, target.Id, tick)
                    && Fits(asker, _actions.Timing(action), target) && OffersOn?.Invoke(action, target) != false
                    && OffersFor?.Invoke(asker, action, target) != false:
                    if (_actions.Timing(action) is { PartnerOptions: > 0 } withOthers)
                    {
                        // A1379: fuel only for a burning thing that takes fuel (the data of its type).
                        if (withOthers.Feeds && TakesFuel?.Invoke(target) != true)
                        {
                            break;
                        }

                        // B2687: an action that uses a second thing (combine) with things within reach of the subject -
                        // never by whether a rule fits (R39): what comes of it is the world's truth, whether one tries is
                        // the inhabitant's. Nothing near, no option. A3272: one partner per kind, the untried first (PairsOffered).
                        // R39 (GW2 D979): with known_only only things the asker already believes something about.
                        if (withOthers.KnownOnly && !asker.Beliefs.About(target.TypeId).Any())
                        {
                            break;
                        }

                        foreach (var (_, partner) in PairsOffered(action, asker, target, Untouchable(things), withOthers, orderSeed, tick))
                        {
                            (isIntended ? first : raw).Add((action, target.Id, partner));
                        }
                    }
                    else
                    {
                        (isIntended ? first : raw).Add((action, target.Id, null));
                    }

                    break;
                case VocabularyEntryTarget.None when !Rests(asker, action, null, tick)
                    && (!_inhabitants.AtFrontier(action) || _inhabitants.FrontierOf?.Invoke(asker) is not null):
                    // An action at the frontier (B2-6 R14) only while unseen land can be reached on foot.
                    (isIntended ? first : raw).Add((action, null, null));
                    break;
                case VocabularyEntryTarget.Inhabitant when _actions.Timing(action).Gives:
                    // A3148: handing a thing over - one option per awake person in sight and thing in the asker's own hand (the held
                    // one, then what is in its held container), each only while the core's check lets it through. Which one, to whom,
                    // or not at all, is the asker's choice.
                    foreach (var receiver in others.Where(o => !_inhabitants.IsAsleep(o)).Take(Knowledge?.RequestMaxInhabitants ?? MaxAnimals))
                    {
                        if (Rests(asker, action, receiver.Id, tick))
                        {
                            continue;
                        }

                        foreach (var thing in (asker.Held is { } held ? asker.Carried.Prepend(held) : asker.Carried).ToList())
                        {
                            if (_inhabitants.GiveRefusal(action, asker, receiver, thing) is null)
                            {
                                (isIntended ? first : raw).Add((action, receiver.Id, thing));
                            }
                        }
                    }

                    break;
                case VocabularyEntryTarget.Inhabitant when Knowledge is { } knowledge:
                    // Passing on knowledge (B4a R4): offered towards someone in sight when the asker knows
                    // something this action carries and the other has not experienced it. The naming action
                    // (W1698) only while the asker does not know the other's name; meeting actions (B4a R8)
                    // while the conditions of their data hold. Never towards a sleeper (W1744): the rule
                    // checker would cancel the answer, an AI call for nothing.
                    awake ??= [.. others.Where(o => !_inhabitants.IsAsleep(o)).Take(knowledge.RequestMaxInhabitants)];

                    // What kind of action it is, is looked up once for all the others; what a passing action
                    // would carry to each of them is kept for the request, which names it (TopicOf).
                    var meetingOption = InhabitantsSystem.MeetingOptionsOf(knowledge, action);
                    // A1390 PR2: a family action (proposing, parting) has the family rules as its only purpose - it passes
                    // no knowledge, so a spoken word alone never offers it.
                    var familyAction = IsFamilyAction?.Invoke(action) == true;
                    // A3220 (GWTL #55405): a sleeper that shows a sign the action would help with is offered as well - by what one
                    // sees, as the routine goes by it; without signs (or signs_in_request) a sleeper is never offered.
                    var sleepers = familyAction && _settings.SignsInRequest == true ? others.Where(o => _inhabitants.CallsInSleep(action, o)).Take(knowledge.RequestMaxInhabitants).ToList() : [];
                    foreach (var other in sleepers.Count == 0 ? awake : [.. awake, .. sleepers])
                    {
                        var family = familyAction && FamilyOffers?.Invoke(asker, action, other) == true;
                        (string TypeId, string PropertyId, Belief Belief)? carried = null;
                        var purpose = familyAction ? family : InhabitantsSystem.HasPurpose(knowledge, asker, other, action, meetingOption, out carried, _inhabitants.ListensToWords(other)); // A3220
                        if (carried is { } passing)
                        {
                            _passable[(action, other.Id)] = passing;
                        }

                        if (purpose && !Rests(asker, action, other.Id, tick) && Refusal?.Invoke(asker, action, other) is null)
                        {
                            (isIntended ? first : meetingOption is not null || family ? meeting : passOn).Add((action, other.Id, null));
                        }
                    }

                    // A3218: an own child out of sight that the asker misses - the family rules still decide (FamilyOffers).
                    if (familyAction && Missed?.Invoke(asker, action, tick) is { Count: > 0 } missed)
                    {
                        foreach (var childId in missed)
                        {
                            if (_inhabitants.TryGet(childId, out var child) && FamilyOffers?.Invoke(asker, action, child) == true
                                && !Rests(asker, action, childId, tick) && Refusal?.Invoke(asker, action, child) is null)
                            {
                                (isIntended ? first : meeting).Add((action, childId, null));
                            }
                        }
                    }

                    break;
                case VocabularyEntryTarget.Creature when AnimalsWithin is { } animalsNear
                    && (_actions.Timing(action).HeldProperty is not { } needs || _inhabitants.HoldsWith(asker, needs)):
                    // A2806 (TH138): towards the calm animals the asker sees, nearest first, as many as a request names; one
                    // moving away is never offered (nobody chases an animal). Which actions may aim at an animal is the
                    // vocabulary's (target creature) - never eating, picking up, combining or using (B2481).
                    foreach (var near in animalsNear(asker.Position, _inhabitants.SightRadiusMAt(asker.Position))
                        .Where(a => !a.Fleeing)
                        .OrderBy(a => Distance(asker.Position, a.At)).ThenBy(a => a.Id, StringComparer.Ordinal)
                        .Take(MaxAnimals))
                    {
                        if (!Rests(asker, action, near.Id, tick) && AnimalAccepts?.Invoke(action, asker, near.Id) != false)
                        {
                            (isIntended ? first : raw).Add((action, near.Id, null));
                        }
                    }

                    break;
                case VocabularyEntryTarget.Object when target is null && _actions.Timing(action) is { PartnerOptions: > 0, KnownOnly: true, Feeds: false } free:
                    // R39, GW2 D979, TL TH142: without a subject (a free moment) pairs of things the asker already
                    // believes something about - so putting known things together comes up when there is time, not only
                    // at an unknown thing. A3272: kinds, not the nearest pieces, and each pair of kinds once (PairsOffered).
                    foreach (var (subject, partner) in PairsOffered(action, asker, null, Untouchable(things), free, orderSeed, tick))
                    {
                        (isIntended ? first : raw).Add((action, subject, partner));
                    }

                    break;
                case VocabularyEntryTarget.Object when target is null && _brain.IsAboutMadeThings(action):
                    // D999 (TL TH143): in a free moment, the made things in sight the asker knows are made (#358), nearest
                    // first - so what was built can be used when there is time, not only when a need is low. Whether it
                    // helps is the world's matter (the effect rules of its true properties).
                    foreach (var made in things.Where(o => _brain.BelievesMadeFor(asker, action, o.TypeId) && !Rests(asker, action, o.Id, tick)))
                    {
                        (isIntended ? first : raw).Add((action, made.Id, null));
                    }

                    break;
                case VocabularyEntryTarget.Object when target is null && _actions.Timing(action).Releases && _settings.ReleaseOptionsMax is > 0 and var most:
                    // A3277 (GWTL #56582): without a subject (a free moment) putting down what it has with it - the held thing
                    // first, then the last thing put into its held container; only what the core can put down now
                    // (MayPutDown), at most the data's number. Only an offer: no weight, no time limit, never done for it
                    // (B2460, B2578) - whether it keeps it, puts it down or gives it away is the inhabitant's choice.
                    var released = 0;
                    var lastPutInFirst = asker.Carried.AsEnumerable().Reverse();
                    foreach (var thing in (asker.Held is { } inHand ? lastPutInFirst.Prepend(inHand) : lastPutInFirst).ToList())
                    {
                        if (released >= most)
                        {
                            break;
                        }

                        if (InhabitantsSystem.MayPutDown(asker, thing) && !Rests(asker, action, thing, tick))
                        {
                            (isIntended ? first : raw).Add((action, thing, null));
                            released++;
                        }
                    }

                    break;
                default:
                    // Other inhabitant actions follow with B3/B9; object actions need a subject.
                    break;
            }
        }

        // A3221 (GWTL #57461): after a failure what the data offer besides for its reason, where the core would let it succeed -
        // whether it helps, and with what, the inhabitant finds out itself (B2460). First, so the limit never cuts it; shuffled below.
        foreach (var action in _offeredBesides)
        {
            if (!raw.Concat(first).Any(o => o.Action == action && o.TargetId is null) && !Rests(asker, action, null, tick)
                && ActionAllowed?.Invoke(asker, action) != false && ThingRefusal?.Invoke(asker, action, null) is null && HereRefusal?.Invoke(asker, action) is null)
            {
                first.Add((action, null, null));
            }
        }

        // A3327 (GWTL #57894): one who is thirsty and sees water may choose to drink, whatever the question is about - before, only the
        // routine could (19 of 19 recorded questions of thirsty ones with known water in sight). First, so the limit never cuts it; the same
        // checks as for the subject's own options, each thing and action once.
        if (_settings.NeedOptions is { Enabled: true } pressing
            && HelpInSight?.Invoke(asker, things, [.. pressing.Needs], pressing.NeedBelow, (action, thing) => MayActOn(asker, action, thing, tick)) is { Count: > 0 } help)
        {
            first.AddRange(help.Where(h => !raw.Concat(first).Any(o => o.Action == h.Action && o.TargetId == h.ThingId)).Select(h => (h.Action, (string?)h.ThingId, (string?)null)).ToList());
        }

        // A3365 (GWTL #59006): what the thing in the hand makes possible at a thing in sight stands to choose, whatever the question is about -
        // before, only at the subject (scooping was offered in 1 of 25 recorded questions of those who held an empty vessel in sight of water).
        // First, so the limit never cuts it; the same checks as for the subject's own options, one per action.
        if (_settings.HandOptions is { Enabled: true } byHand && asker.Held is not null)
        {
            var left = byHand.Max;
            foreach (var action in _actions.OfferedActions)
            {
                if (left > 0 && NearestByHand(asker, action, things, tick) is { } found
                    && !raw.Concat(first).Any(o => o.Action == action && o.TargetId == found.ThingId && (found.Partner is null || o.Partner == found.Partner)))
                {
                    first.Add((action, found.ThingId, found.Partner));
                    left--;
                }
            }
        }

        // A3231 (GWTL #55389): between nightfall and bedtime the places the routine would go to sleep at, beside their target (an own
        // child, a familiar one, a thing it believes shelters or warms) - the same places as the routine's, never more; the spot is
        // fixed when the answer comes, and the walk does not follow the one it lies down beside.
        // GWTL #56023: wherever the plain sleep is offered, at any hour, and only then.
        if (raw.Concat(first).Any(r => r.TargetId is null && string.Equals(r.Action, _inhabitants.SleepAction, StringComparison.Ordinal))
            && SleepPlacesFor?.Invoke(asker) is { Count: > 0 } beds)
        {
            foreach (var (sleep, bedside, _) in beds)
            {
                if (_notOffered?.Contains(sleep) != true && ActionAllowed?.Invoke(asker, sleep) != false && !Rests(asker, sleep, bedside, tick))
                {
                    raw.Add((sleep, bedside, null));
                }
            }
        }

        // Passing knowledge on comes after the usual options and never pushes the request over the
        // contract's limit (review GW2 #103): at most the data's number, in a fixed order.
        raw.InsertRange(0, first);
        var room = Math.Max(0, MaxOptions - raw.Count);
        raw.AddRange(passOn.Take(Math.Min(room, Knowledge?.MaxPassOnOptions ?? 0)));

        // Meeting actions (B4a R8) are no knowledge passed on: they follow with the room that is left.
        raw.AddRange(meeting);

        // A3276 (GWTL #56354): an option is only offered when the request can describe what it aims at - a thing in sight
        // (the subject of a question asked again or held back may be out of sight by now), one in sight or remembered out
        // of sight. What is left out is counted (UndescribedOptions, the request's log note), never offered blind.
        LastUndescribed = raw.RemoveAll(o => !Describable(asker, o.TargetId, things, others) || (o.Partner is { } with && !Describable(asker, with, things, others)));
        // D1025: the cut keeps the intended option and the data's order of importance; what is sent is shuffled per
        // question (from the world seed and the question id, the same when it is sent again), so the position in the
        // list says nothing - a model tends to take the first option.
        // A3266 (GWTL #57277): last, with the room that is left - a remembered place never pushes another option out. Only where the plain
        // action is offered too (looking around for it), like a sleep place; the way there is the inhabitant's memory, not a target.
        var places = _settings.RememberedPlaces is { Enabled: true } offered
            ? RememberedPlacesFor?.Invoke(asker, offered.NeedBelow, offered.Max).Where(p => raw.Exists(r => r.TargetId is null && string.Equals(r.Action, p.Action, StringComparison.Ordinal)))
            : null;
        var cut = raw.Select(o => (o.Action, o.TargetId, o.Partner, ThingId: (string?)null))
            .Concat(places?.Select(p => (p.Action, TargetId: (string?)null, Partner: (string?)null, ThingId: (string?)p.ThingId)) ?? [])
            .Take(MaxOptions).ToList();
        Shuffle(cut, orderSeed);
        var kept = cut.Select((o, i) => (OptionId: string.Create(CultureInfo.InvariantCulture, $"o{i + 1}"), o.Action, o.TargetId, o.Partner, o.ThingId)).ToList();
        remembered = kept.Any(o => o.ThingId is not null)
            ? kept.Where(o => o.ThingId is not null).ToDictionary(o => o.OptionId, o => o.ThingId!, StringComparer.Ordinal)
            : null;
        partners = kept.Any(o => o.Partner is not null)
            ? kept.Where(o => o.Partner is not null).ToDictionary(o => o.OptionId, o => (IReadOnlyList<string>)[o.Partner!], StringComparer.Ordinal)
            : null;
        return [.. kept.Select(o => (o.OptionId, o.Action, o.TargetId))];
    }

    /// <summary>
    /// A3365: the nearest thing in sight the asker can do this action at with what is in its hand and could not with an empty one, with the
    /// partner of an action that needs one (the held thing); null = none. Which things go together is said nowhere: each action's own rule says
    /// what it asks of the hand.
    /// </summary>
    private (string ThingId, string? Partner)? NearestByHand(Inhabitant asker, string action, List<WorldObject> things, long tick)
    {
        if (asker.Held is not { } held || _actionTargets.GetValueOrDefault(action, VocabularyEntryTarget.None) != VocabularyEntryTarget.Object)
        {
            return null;
        }

        var timing = _actions.Timing(action);
        var nearest = things.Where(thing => thing.Id != held && !asker.Carried.Contains(thing.Id) && OnlyWithHeld(asker, action, timing, thing, things))
            .OrderBy(thing => Distance(asker.Position, thing.Position)).ThenBy(thing => thing.Id, StringComparer.Ordinal)
            .FirstOrDefault(thing => MayActOn(asker, action, thing, tick) && GetsAt?.Invoke(asker, action, thing) != false);
        return nearest is null ? null : (nearest.Id, timing.Feeds ? held : null);
    }

    // A3365: whether the action goes at this thing with what is in the hand and not with an empty one. Putting two things together (a partner,
    // no feeding) goes with an empty hand too - with what lies there or is fetched - and has its own offer (PairsOffered).
    private bool OnlyWithHeld(Inhabitant asker, string action, Behaviour.ActionTimingInfo timing, WorldObject thing, List<WorldObject> things) =>
        timing.Holds ? _inhabitants.WouldTakeOnlyWithHeld(asker, thing)
        : timing.Feeds ? TakesFuel?.Invoke(thing) == true && !things.Exists(other => other.Id != thing.Id && other.Id != asker.Held && !asker.Carried.Contains(other.Id)
            && Distance(thing.Position, other.Position) <= timing.PartnerReachM)
        : NeedsTool?.Invoke(asker, action, thing) == true;

    // A3327: what a question about this very thing would check before it offers the action on it.
    private bool MayActOn(Inhabitant asker, string action, WorldObject thing, long tick) =>
        _actions.OfferedActions.Contains(action) && _notOffered?.Contains(action) != true
        && ActionAllowed?.Invoke(asker, action) != false && ThingRefusal?.Invoke(asker, action, thing) is null
        && RemainsAllow?.Invoke(action, thing) != false && !Rests(asker, action, thing.Id, tick) && Fits(asker, _actions.Timing(action), thing)
        && OffersOn?.Invoke(action, thing) != false && OffersFor?.Invoke(asker, action, thing) != false;

    /// <summary>
    /// A3266 (GWTL #57277): says at each option that goes to a remembered place what the inhabitant remembers: the kind of thing, how far and
    /// where, how long ago it saw it, and what it believes of the kind (which may be wrong or out of date) - never what is there now.
    /// </summary>
    private void DescribeRemembered(World world, Inhabitant inhabitant, DecisionRequest request, IReadOnlyDictionary<string, string>? remembered)
    {
        if (remembered is null)
        {
            return;
        }

        var ticksPerHour = Math.Max(1, world.Calendar.Settings.TicksPerHour);
        var round = Perception is { RoundToM: > 0 } data ? data.RoundToM : 1;
        foreach (var option in request.Options)
        {
            if (remembered.TryGetValue(option.OptionId, out var thingId) && inhabitant.Places.TryGetValue(thingId, out var place))
            {
                option.Remembered = new RememberedPlace
                {
                    Type = place.TypeId,
                    DistanceM = Math.Round(Distance(inhabitant.Position, place.Position) / round) * round,
                    Direction = DirectionOf(inhabitant.Position, place.Position),
                    HoursAgo = (int)Math.Min(1_000_000, (world.Tick - place.Tick) / ticksPerHour),
                    KnownProperties = [.. inhabitant.Beliefs.About(place.TypeId).Take(32).Select(b => new KnownProperty { Property = b.PropertyId, Value = b.Belief.Value, Confidence = b.Belief.Confidence })],
                    Label = _inhabitants.TypeLabelOf(inhabitant, place.TypeId),
                };
            }
        }
    }

    /// <summary>A3276: options left out of the last built request because nothing in it would describe their target.</summary>
    private int LastUndescribed { get; set; }

    /// <summary>A3276 (GWTL #56354): all options left out so far because the request could not describe their target (not saved).</summary>
    public long UndescribedOptions { get; private set; }

    /// <summary>
    /// A3276: whether a request can describe a target - none, a thing in sight, an inhabitant in sight, one it remembers out of
    /// sight (when the request tells remembered ones) or one of its family (the family ties name them), an animal (the animals in sight are told with the option's ones first).
    /// </summary>
    private bool Describable(Inhabitant asker, string? targetId, List<WorldObject> things, List<Inhabitant> others)
    {
        if (targetId is null)
        {
            return true;
        }

        if (_inhabitants.TryGet(targetId, out _))
        {
            // In sight, remembered out of sight, or named in its family ties (a missed child it has not seen since the world began).
            return others.Exists(o => o.Id == targetId) || (Perception is not null && asker.LastSeen.ContainsKey(targetId))
                || FamilyFor(asker.Id)?.Exists(t => t.Other == targetId) == true;
        }

        // A thing is told while in sight or in its own hand or carried container (GWTL #56368: it knows it; told at distance 0,
        // see InHand); an animal or another kind of target (a place) is not checked here.
        return !_objects.TryGet(targetId, out _) || asker.Held == targetId || asker.Carried.Contains(targetId) || things.Exists(t => t.Id == targetId);
    }

    /// <summary>
    /// A3276 (GWTL #56354): the ones an option names always, then the nearest up to the limit; the result keeps the list's
    /// order (nearest first). More named ones than the limit keeps the nearest of them.
    /// </summary>
    private static List<T> NamedFirst<T>(List<T> nearestFirst, HashSet<string> named, int max, Func<T, string> id)
    {
        if (nearestFirst.Count <= max)
        {
            return nearestFirst;
        }

        var free = max;
        foreach (var x in nearestFirst)
        {
            if (named.Contains(id(x)))
            {
                free--;
            }
        }

        var result = new List<T>(max);
        foreach (var x in nearestFirst)
        {
            if (result.Count >= max)
            {
                break;
            }

            if (named.Contains(id(x)))
            {
                result.Add(x);
            }
            else if (free > 0)
            {
                result.Add(x);
                free--;
            }
        }

        return result;
    }

    /// <summary>
    /// A3276 (GWTL #56368): what it holds and what is in the container it carries, first (distance 0), then the things in sight -
    /// it knows them, so it can give or use them; one already in sight is not told twice.
    /// </summary>
    private List<WorldObject> InHand(Inhabitant inhabitant, List<WorldObject> things)
    {
        if (inhabitant.Held is null && inhabitant.Carried.Count == 0)
        {
            return things;
        }

        var own = new List<WorldObject>();
        foreach (var id in inhabitant.Held is { } held ? inhabitant.Carried.Prepend(held) : inhabitant.Carried)
        {
            if (_objects.TryGet(id, out var thing) && !own.Contains(thing))
            {
                own.Add(thing);
            }
        }

        return own.Count == 0 ? things : [.. own, .. things.Where(t => !own.Contains(t))];
    }

    /// <summary>A3276: every target and partner the options name.</summary>
    private static HashSet<string> NamedBy(List<(string OptionId, string Action, string? TargetId)> options, IReadOnlyDictionary<string, IReadOnlyList<string>>? partners)
    {
        var named = new HashSet<string>(StringComparer.Ordinal);
        foreach (var option in options)
        {
            if (option.TargetId is { } target)
            {
                named.Add(target);
            }
        }

        foreach (var with in partners?.Values ?? [])
        {
            named.UnionWith(with);
        }

        return named;
    }

    /// <summary>
    /// The options of a stuck building, cut to the contract's limit and shuffled like every question's (D1096 #7, D1025): the
    /// position in the list says nothing, so 'take something else' is not always first.
    /// </summary>
    private static List<(string OptionId, string Action, string? TargetId)> Shuffled(IReadOnlyList<(string Action, string? TargetId)> options, int seed)
    {
        var cut = options.Take(MaxOptions).ToList();
        Shuffle(cut, seed);
        return [.. cut.Select((o, i) => (string.Create(CultureInfo.InvariantCulture, $"o{i + 1}"), o.Action, o.TargetId))];
    }

    /// <summary>
    /// AK1a: taking into the hand only with a free hand, putting down only the held thing; K4 the same for the body. A3146: with a
    /// container in the hand also a small thing into it (or a portion at a source) while it has room, and a thing in it out again -
    /// A3269: with what it takes for a container, whether it is one or not.
    /// </summary>
    private bool Fits(Inhabitant asker, Behaviour.ActionTimingInfo timing, WorldObject target) =>
        (!timing.Holds || asker.Held is null || (target.Id != asker.Held && _inhabitants.WouldTake(asker, target)))
        && (!timing.Releases || InhabitantsSystem.MayPutDown(asker, target.Id))
        && (!timing.Wears || asker.Worn is null) && (!timing.Unwears || asker.Worn == target.Id);

    /// <summary>A question's options in the data's order: the shuffle of <see cref="BuildOptions"/> or <see cref="Shuffled"/> undone (D1025).</summary>
    private static (string OptionId, string Action, string? TargetId)[] InDataOrder(OpenQuestion question, ulong worldSeed)
    {
        var positions = Enumerable.Range(0, question.Options.Count).ToList();
        Shuffle(positions, OrderSeed(worldSeed, question.Id));
        var original = new (string OptionId, string Action, string? TargetId)[question.Options.Count];
        for (var sent = 0; sent < positions.Count; sent++)
        {
            original[positions[sent]] = question.Options[sent];
        }

        return original;
    }

    /// <summary>The seed of a question's option order (D1025): its world and its id, not the request (resends keep it).</summary>
    internal static int OrderSeed(ulong worldSeed, string questionId) =>
        DecisionIds.SeedOf(string.Create(CultureInfo.InvariantCulture, $"options/{worldSeed}/{questionId}"));

    /// <summary>
    /// D1025: a deterministic Fisher-Yates shuffle from a seed (SplitMix64) - no random stream of the world, so the
    /// order is the same in a replay and costs nothing in the hash.
    /// </summary>
    internal static void Shuffle<T>(List<T> items, int seed)
    {
        var state = (ulong)(uint)seed;
        for (var i = items.Count - 1; i > 0; i--)
        {
            state += 0x9E3779B97F4A7C15UL;
            var z = state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            z ^= z >> 31;
            var j = (int)(z % (ulong)(i + 1));
            (items[i], items[j]) = (items[j], items[i]);
        }
    }

    /// <summary>Whether a thing is burning and takes fuel (A1379; set by the host from the fires), or null = never.</summary>
    public Func<WorldObject, bool>? TakesFuel { get; set; }

    /// <summary>
    /// D1105 H3b: whether an action is offered on a thing at all by its sizes (climb: only on something that gives a
    /// hold, or towards a thing up high under such a thing); null = every action on every thing. Never by whether it works.
    /// </summary>
    public Func<string, WorldObject, bool>? OffersOn { get; set; }

    /// <summary>
    /// A1392 PR2 (B2472): whether an action may take a thing as target (a body or a grave only the remains actions, and those
    /// only there) - at the offer and again at the answer; set by the host. Null: all.
    /// </summary>
    public Func<string, WorldObject?, bool>? RemainsAllow { get; set; }

    /// <summary>A1392 PR2: whether an action is a remains action - offered at a body or grave without a need of its own; set by the host.</summary>
    public Func<string, bool>? RemainsAction { get; set; }

    /// <summary>A1392 PR2: whether a thing is a body or a grave - never a partner of another thing; set by the host.</summary>
    public Func<WorldObject, bool>? IsRemains { get; set; }

    /// <summary>A3319: the body of one who died that a thing is; null for every other thing, a grave as well - set by the host.</summary>
    public Func<WorldObject, SavedRemains?>? BodyAt { get; set; }

    // A1392 PR2: the things without bodies and graves (never a partner of a combining action).
    private List<WorldObject> Untouchable(List<WorldObject> things) => IsRemains is { } isRemains && things.Exists(t => isRemains(t)) ? things.FindAll(t => !isRemains(t)) : things;

    /// <summary>
    /// A1357 part 2: whether an action is offered to this asker on a thing by what the asker can do there (write only on a
    /// carrier it can write on, read only a text it can read); null = no such rule.
    /// </summary>
    public Func<Inhabitant, string, WorldObject, bool>? OffersFor { get; set; }

    /// <summary>A3365: whether the asker could do an action on a thing only with the tool in its hand (write); set by the host. Null = no action needs one.</summary>
    public Func<Inhabitant, string, WorldObject, bool>? NeedsTool { get; set; }

    /// <summary>A3365: whether the asker can get at a thing for an action, as far as it sees (InhabitantsSystem.GetsAt); set by the host. Null = always.</summary>
    public Func<Inhabitant, string, WorldObject, bool>? GetsAt { get; set; }

    /// <summary>A1357 part 2: what a write option would put down, shown as its topic (like teaching); null = none.</summary>
    public Func<Inhabitant, string, (string TypeId, string PropertyId, bool Value)?>? WriteTopic { get; set; }

    /// <summary>D1105 H2: how high a thing hangs above the ground in centimetres (0 = on it); null = all on the ground.</summary>
    public Func<string, int>? AboveCm { get; set; }

    /// <summary>
    /// A3322 (D4921): what an inhabitant knows of a thing in sight because it built it itself; null for every other thing. Set by
    /// the host, only with the data's own_work_in_request.
    /// </summary>
    public Func<Inhabitant, WorldObject, OwnWork?>? OwnWorkOf { get; set; }

    /// <summary>B5 R30: whether an inhabitant is wet (environment.wet); null = not stated. Set by the host.</summary>
    public Func<Inhabitant, bool>? IsWet { get; set; }

    /// <summary>Water one can stand in (vocabulary water_depth).</summary>
    public const string ShallowWater = "shallow";

    /// <summary>Water deeper than one wades in (vocabulary water_depth).</summary>
    public const string DeepWater = "deep";

    /// <summary>
    /// A3316 (B5 R41): how deep an inhabitant stands in water (<see cref="ShallowWater"/>, <see cref="DeepWater"/>), null when it
    /// stands in none. Set by the host; asked only with the data's body_in_request.
    /// </summary>
    public Func<Inhabitant, string?>? WaterDepthOf { get; set; }

    /// <summary>A3223 PR A2: the record of a dead inhabitant (LifeEndSystem), or null; set by the host. Null: nobody dies.</summary>
    public Func<string, SavedDeath?>? DeathOf { get; set; }

    /// <summary>
    /// A3251 (GWTL #56240, D4791): whether one knows that another died (LifeEndSystem.KnowsDeath); set by the host. Only what
    /// the request tells: a relative "has died" and the remembered ones. The world's rules keep the truth - also, openly, the
    /// two that touch what one would believe: missing and searching for a child out of sight, and a new partnership (else one
    /// would search for a dead child forever, long after its body faded). Null: every death counts as known (as before).
    /// </summary>
    public Func<string, string, bool>? KnowsDeath { get; set; }

    /// <summary>A3251: the dead whose partner one was (LifeEndSystem.PartnersLost); set by the host. Null: none.</summary>
    public Func<string, IEnumerable<string>>? PartnersLost { get; set; }

    /// <summary>A3251 (GWTL #56244): the known dead one was close to beyond its family (LifeEndSystem.Departed); set by the host. Null: none.</summary>
    public Func<Inhabitant, IReadOnlySet<string>, IReadOnlyList<string>>? DepartedOf { get; set; }

    /// <summary>
    /// A3251 (GWTL #56240/#56244): the known dead the asker was close to who are not its family - each as it called them
    /// (the rule for the remembered ones, never an id). Null while none.
    /// </summary>
    internal List<KnownDeparted>? DepartedFor(Inhabitant inhabitant, IEnumerable<FamilyTie>? family)
    {
        ArgumentNullException.ThrowIfNull(inhabitant);
        var ties = new HashSet<string>((family ?? []).Select(t => t.Other), StringComparer.Ordinal);
        var list = (DepartedOf?.Invoke(inhabitant, ties) ?? [])
            .Select(id => new KnownDeparted
            {
                Id = id,
                Called = DeathOf?.Invoke(id) is { } dead ? CalledOf(inhabitant, dead.Id, dead.Name, dead.Sex) : null,
                Sex = SexOf(inhabitant, id), // A3367
            })
            .ToList();
        return list.Count > 0 ? list : null;
    }

    /// <summary>A3272: the pairs an action with a partner would offer this asker now (what it sees, the question's seed); for tests.</summary>
    internal List<(string Subject, string Partner)> PairsFor(string action, Inhabitant asker, WorldObject? subject, int orderSeed, long tick) =>
        PairsOffered(action, asker, subject, Untouchable(Perceived(asker)), _actions.Timing(action), orderSeed, tick);

    /// <summary>
    /// A3272 (GWTL #56186, D4787): the pairs of things an action with a partner (combine) offers, at most the data's number.
    /// <list type="bullet">
    /// <item>Per KIND at most one partner: the piece of that kind nearest to the subject within the partner reach. Its own kind
    /// stays allowed (stone on stone) with another piece of it, and counts as one kind. What the asker holds or carries in its
    /// container is at hand: it comes along to the subject, so it is a partner wherever the subject lies (B2578: it can bring
    /// the flint to the wood).</item>
    /// <item>Without a subject (a free moment) the subjects are kinds too - the piece of each known kind nearest to the asker -
    /// and each pair of kinds counts once, whichever is the subject.</item>
    /// <item>The kinds the asker itself put together in vain (<see cref="TriedInVain"/>) come behind the untried ones -
    /// seldom, never taken away: heat, wetness or a tool may change what comes of them.</item>
    /// <item>Within each of the two groups the order is mixed from the question's seed, not by distance, and the data's number
    /// is taken from the front. Never by whether a rule fits (R39), never by what a thing is good for; fruit is a kind like any.</item>
    /// </list>
    /// The same in every run: the choice depends on positions, ids, the asker's memory and the seed only.
    /// </summary>
    private List<(string Subject, string Partner)> PairsOffered(string action, Inhabitant asker, WorldObject? subject, List<WorldObject> things, Behaviour.ActionTimingInfo timing, int orderSeed, long tick)
    {
        var known = new Dictionary<string, bool>(StringComparer.Ordinal);
        bool Knows(string typeId)
        {
            if (!timing.KnownOnly)
            {
                return true;
            }

            if (!known.TryGetValue(typeId, out var knows))
            {
                known[typeId] = knows = asker.Beliefs.About(typeId).Any();
            }

            return knows;
        }

        var atHand = new HashSet<string>(asker.Carried, StringComparer.Ordinal);
        if (asker.Held is { } held)
        {
            atHand.Add(held);
        }

        var subjects = new List<WorldObject>();
        if (subject is not null)
        {
            subjects.Add(subject);
        }
        else
        {
            // Things come nearest to the asker first: the first piece of a kind that does not rest is its subject - a piece that
            // rests after repeats without effect never shuts out its kind (GWTL #56409).
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var thing in things)
            {
                if (Knows(thing.TypeId) && !Rests(asker, action, thing.Id, tick) && seen.Add(thing.TypeId))
                {
                    subjects.Add(thing);
                }
            }

            subjects.Sort((a, b) => string.CompareOrdinal(a.TypeId, b.TypeId));
        }

        var untried = new List<(string Subject, string Partner)>();
        var tried = new List<(string Subject, string Partner)>();
        var pairs = new HashSet<string>(StringComparer.Ordinal);
        var nearest = new SortedDictionary<string, (WorldObject Thing, double Distance)>(StringComparer.Ordinal);
        foreach (var from in subjects)
        {
            nearest.Clear();
            foreach (var thing in things)
            {
                if (thing.Id == from.Id || !Knows(thing.TypeId))
                {
                    continue;
                }

                var distance = atHand.Contains(thing.Id) ? 0.0 : Distance(from.Position, thing.Position);
                if (distance > timing.PartnerReachM)
                {
                    continue;
                }

                if (!nearest.TryGetValue(thing.TypeId, out var best) || distance < best.Distance
                    || (distance == best.Distance && string.CompareOrdinal(thing.Id, best.Thing.Id) < 0))
                {
                    nearest[thing.TypeId] = (thing, distance);
                }
            }

            foreach (var (kind, (partner, _)) in nearest)
            {
                var kinds = TriedInVain.KindsOf([from.TypeId, kind]);
                if (pairs.Add(kinds))
                {
                    (TriedInVain.Remembers(asker, action, kinds, tick) ? tried : untried).Add((from.Id, partner.Id));
                }
            }
        }

        // A3273 (GWTL #56198/#56202): with a free hand, a kind of which no piece lies within reach of the subject comes with its
        // nearest piece the asker sees or remembers - chosen, it fetches that first (FetchWith). Not a piece it believes cannot be
        // carried (false for every property the fetching action's rules require): its own belief; what it does not know it may
        // try, and learns. Near and far are mixed from the seed below, never far behind near; each pair of kinds once, near first.
        if (timing.FetchWith is { } fetch && asker.Held is null && _inhabitants.PhaseAllows?.Invoke(asker, fetch) != false)
        {
            var carriedBy = _actions.RequiredProperties(fetch);
            foreach (var from in subjects)
            {
                nearest.Clear();
                foreach (var thing in things)
                {
                    if (thing.Id == from.Id || atHand.Contains(thing.Id) || !Knows(thing.TypeId) || BelievesNone(asker, thing.TypeId, carriedBy))
                    {
                        continue;
                    }

                    var distance = Distance(from.Position, thing.Position);
                    if (distance <= timing.PartnerReachM || !_inhabitants.MayTake(asker, thing))
                    {
                        continue;
                    }

                    if (!nearest.TryGetValue(thing.TypeId, out var best) || distance < best.Distance
                        || (distance == best.Distance && string.CompareOrdinal(thing.Id, best.Thing.Id) < 0))
                    {
                        nearest[thing.TypeId] = (thing, distance);
                    }
                }

                foreach (var (kind, (partner, _)) in nearest)
                {
                    var kinds = TriedInVain.KindsOf([from.TypeId, kind]);
                    if (pairs.Add(kinds))
                    {
                        (TriedInVain.Remembers(asker, action, kinds, tick) ? tried : untried).Add((from.Id, partner.Id));
                    }
                }
            }
        }

        var seed = unchecked((orderSeed * 31) + 3272);
        Shuffle(untried, seed);
        Shuffle(tried, seed);
        untried.AddRange(tried);
        return untried.Count > timing.PartnerOptions ? untried.GetRange(0, timing.PartnerOptions) : untried;
    }

    /// <summary>
    /// A3273: whether the inhabitant believes a type lacks every one of these properties (its own beliefs; one it knows nothing
    /// about, or no property asked, never counts). Like <see cref="GlassWorld.Simulation.Inventions.InventionSystem.BelievedNeverBuilt"/>.
    /// </summary>
    private static bool BelievesNone(Inhabitant inhabitant, string type, IReadOnlyList<string> properties) =>
        properties.Count > 0 && properties.All(p => inhabitant.Beliefs.TryGet(type, p, out var belief) && !belief.Value);

    /// <summary>W1696: an action that rests after repeats without effect (for this target, or here) is not offered.</summary>
    private bool Rests(Inhabitant asker, string action, string? targetId, long tick) =>
        asker.Resting.Count > 0 && asker.Rests(action, targetId, asker.Position, tick, _brain.Weights.Repetition?.SamePlaceM ?? 0);

    private DecisionRequest BuildRequest(World world, Inhabitant inhabitant, string requestId, List<(string OptionId, string Action, string? TargetId)> options, List<Inhabitant> others, List<WorldObject> things, IReadOnlyDictionary<string, IReadOnlyList<string>>? partners = null)
    {
        var seed = world.Random.Get("decisions/seed").NextInt(0, int.MaxValue);
        var named = NamedBy(options, partners); // A3276: what the options aim at is always described
        var state = WithLife(WithFelt(InhabitantStates.Of(inhabitant, Knowledge, things.Select(o => o.TypeId), others.Select(i => i.Id), _inhabitants.LabelOf, _inhabitants.TypeLabelOf, _inhabitants.NeedLabelOf, _inhabitants.UnsureOf), inhabitant.Id), inhabitant.Id);
        WithBody(world, inhabitant, state);
        return new DecisionRequest
        {
            ContractVersion = ContractInfo.Version,
            RequestId = requestId,
            Tick = world.Tick,
            Seed = seed,
            DeadlineMs = Budget?.DeadlineMs(_settings.DeadlineMs) ?? _settings.DeadlineMs,
            DisplayLocale = Enum.Parse<Locale>(_displayLocale, ignoreCase: true),
            Inhabitant = state,
            Departed = DepartedFor(inhabitant, state.Family), // A3251: close ones who died, as far as it knows
            Environment = new EnvironmentState
            {
                TimeOfDay = world.Now.Phase.ToString().ToLowerInvariant(),
                TemperatureC = WeatherSource is { } w ? Math.Round(w.Read(world).TemperatureTenthC / 10.0, 1) : _settings.FallbackEnvironment.TemperatureC,
                Weather = WeatherSource is { } source ? [.. source.Conditions] : [.. _settings.FallbackEnvironment.Weather],

                // B2594: how far it sees right now; what lies beyond is not in the perception lists.
                VisibilityM = Math.Round(_inhabitants.SightRadiusMAt(inhabitant.Position), 1),

                // A1689 (B5 R33): the light where it stands (day, dusk, night, or lit by a fire near).
                Light = _inhabitants.Sight.LevelAt(inhabitant.Position),

                // A1379: how warm it feels to this inhabitant, the same felt value its warmth need uses.
                Comfort = _inhabitants.ComfortLevelOf(world, inhabitant),

                // B5 R30 (GW2 #25455): whether it is wet; the prompt says it in words (v15), without a hint what to do.
                Wet = IsWet?.Invoke(inhabitant),
                InWater = _settings.BodyInRequest?.Enabled == true ? WaterDepthOf?.Invoke(inhabitant) : null, // A3316: absent on dry land
            },
            Perception = new Perception
            {
                Objects = PerceivedObjects(inhabitant, NamedFirst(InHand(inhabitant, things), named, MaxPerceivedObjects, t => t.Id)),

                // Contract 0.2 (B4a-S5): other inhabitants in sight, nearest first.
                // W1698: how the asker calls the other - its own name once the asker knows it.
                // A3276: one an option aims at always (a sleeper nearer took its place before), then the nearest.
                Inhabitants = [.. NamedFirst(others, named, Math.Min(MaxPerceivedInhabitants, Math.Max(Knowledge?.RequestMaxInhabitants ?? 0, others.Count(o => named.Contains(o.Id)))), i => i.Id)
                    .Take(MaxPerceivedInhabitants)
                    .Select(i => new PerceivedInhabitant
                    {
                        Id = i.Id,
                        DistanceM = Distance(inhabitant.Position, i.Position),
                        Called = CalledOf(inhabitant, i),
                        LifeStage = i.LifeStage,
                        VisibleConditions = _settings.SignsInRequest == true && _inhabitants.SignsOf(i) is { Count: > 0 } signs ? [.. signs] : null, // A3220 (B2543): what one sees, never why
                        Asleep = _settings.AsleepInRequest == true && _inhabitants.IsAsleep(i) ? true : null, // A3327: one sees that, too
                        Sex = _settings.SexInRequest == true ? i.Sex : null, // A3367: it sees them now
                    })],

                // A1691 (B5 R34/R35): what shows only as an outline beyond its sight, and where it last saw the others.
                Outlines = Outlines(world, inhabitant),
                RememberedInhabitants = Remembered(world, inhabitant, others),
                FeltPlaces = FeltPlaces(world, inhabitant), // A2839 (B14): where it remembers how it felt (none = absent)
                Animals = Animals(inhabitant, named), // A2805 PR3: the wild animals it sees (none = absent); A3276: the options' first
            },
            Options = [.. options.Select(o => new Option
            {
                OptionId = o.OptionId,
                Action = o.Action,
                Target = o.TargetId,
                Partners = partners is not null && partners.TryGetValue(o.OptionId, out var with) ? [.. with.Order(StringComparer.Ordinal)] : [],
                Topic = TopicOf(inhabitant, o.Action, o.TargetId),
            })],
        };
    }

    /// <summary>A1691 (B5 R34): the perception data (set by the host); null = no outlines and no last-seen places are told.</summary>
    public Contracts.PerceptionSettings? Perception { get; set; }

    /// <summary>A2805 PR3: the single animals within a distance of a place (id, species, where, moving away) - set by the host.</summary>
    public Func<Position, double, IReadOnlyList<(string Id, string Species, Position At, bool Fleeing)>>? AnimalsWithin { get; set; }

    /// <summary>
    /// A2806 PR3: whether an animal takes an action of the asker now (action, asker, animal id) - collect only when
    /// something is ready and the asker may have it. Set by the host (the creature system); absent = yes.
    /// </summary>
    public Func<string, Inhabitant, string, bool>? AnimalAccepts { get; set; }

    /// <summary>The most animals a request names (the contract's maxItems).</summary>
    internal const int MaxAnimals = 8;

    /// <summary>A3276: the most things a request describes (the contract's maxItems of perception.objects).</summary>
    internal const int MaxPerceivedObjects = 64;

    /// <summary>A3276: the most inhabitants in sight a request describes (the contract's maxItems).</summary>
    internal const int MaxPerceivedInhabitants = 16;

    /// <summary>
    /// A2805 PR3 (GW2 #51147): the animals the asker sees now - species (data, like an object's type), a rounded distance,
    /// one of eight directions and its state (vocabulary animal_state); nearest first, at most <see cref="MaxAnimals"/>.
    /// Null (absent) when it sees none, so requests without animals stay as they were.
    /// </summary>
    internal List<PerceivedAnimal>? Animals(Inhabitant inhabitant, HashSet<string>? named = null)
    {
        if (AnimalsWithin is null)
        {
            return null;
        }

        var seen = AnimalsWithin(inhabitant.Position, _inhabitants.SightRadiusMAt(inhabitant.Position));
        if (seen.Count == 0)
        {
            return null;
        }

        var round = Perception is { RoundToM: > 0 } data ? data.RoundToM : 1;
        var nearest = seen.Select(a => (Distance: Distance(inhabitant.Position, a.At), Animal: a))
            .OrderBy(a => a.Distance).ThenBy(a => a.Animal.Id, StringComparer.Ordinal).ToList();
        return [.. NamedFirst(nearest, named ?? [], MaxAnimals, a => a.Animal.Id).Take(MaxAnimals)
            .Select(a => new PerceivedAnimal
            {
                Id = a.Animal.Id, // A3121: an option aimed at an animal names it as its target
                Species = a.Animal.Species,
                DistanceM = Math.Round(a.Distance / round, MidpointRounding.AwayFromZero) * round,
                Direction = DirectionOf(inhabitant.Position, a.Animal.At),
                State = a.Animal.Fleeing ? "moving_away" : "calm",
            })];
    }

    /// <summary>
    /// A2839 (D3723 B14, B5 R32): the places the asker remembers how it felt at - what it felt, one of eight directions, a
    /// rounded distance, hours ago; nearest first. Null without such a memory. No hint what to do with it (B2584).
    /// </summary>
    internal List<FeltPlaceRemembered>? FeltPlaces(World world, Inhabitant inhabitant)
    {
        if (FeltPlacesNear?.Invoke(inhabitant) is not { Count: > 0 } places)
        {
            return null;
        }

        var round = FeltRoundToM > 0 ? FeltRoundToM : 1;
        var perHour = Math.Max(1, world.Calendar.Settings.TicksPerHour);
        return [.. places.Select(p => new FeltPlaceRemembered
        {
            Felt = p.Felt,
            Direction = DirectionOf(inhabitant.Position, p.At),
            DistanceM = Math.Round(Distance(inhabitant.Position, p.At) / round, MidpointRounding.AwayFromZero) * round,
            HoursAgo = (int)Math.Min(1_000_000, Math.Max(0, (world.Tick - p.Tick) / perHour)),
        })];
    }

    /// <summary>
    /// A1691 (B5 R34): things of a size class and other inhabitants beyond the asker's sight but within its far range -
    /// size, one of eight directions, a rounded distance, never a type; nearest first, at most the data's number. Null without data.
    /// </summary>
    internal List<PerceivedOutline>? Outlines(World world, Inhabitant inhabitant)
    {
        if (Perception is not { } data || data.MaxOutlines <= 0)
        {
            return null;
        }

        var sight = _inhabitants.SightRadiusMAt(inhabitant.Position);
        var far = new Behaviour.Curve(data.FarBySight).At(sight);

        var found = new List<(double Distance, string Size, Position At, string Id)>();
        var near = new List<WorldObject>();
        if (far > sight)
        {
            _objects.Within(inhabitant.Position, far, near);
        }

        foreach (var thing in near)
        {
            var distance = Distance(inhabitant.Position, thing.Position);
            if (distance > sight && distance <= far && _objects.HeldBy(thing.Id) is null && SizeOf(data, thing.TypeId) is { } size)
            {
                found.Add((distance, size, thing.Position, thing.Id));
            }
        }

        foreach (var other in _inhabitants.Ordered)
        {
            var distance = Distance(inhabitant.Position, other.Position);
            if (!ReferenceEquals(other, inhabitant) && distance > sight && distance <= far)
            {
                found.Add((distance, data.InhabitantSize, other.Position, other.Id));
            }
        }

        // A1691 part 2 (R35): beyond sight what is heard - a call of another, a loud thing - shows as an outline too.
        if (data.Hearing is { } hearing)
        {
            Heard(inhabitant, sight, hearing, found);
        }

        // A3220: a sign one hears (crying) is never cut by nearer trees; without signs the nearest, as before.
        var signs = SignsHeard(inhabitant, sight, data.Hearing, found);
        return [.. found.OrderBy(f => signs.ContainsKey(f.Id) ? 0 : 1).ThenBy(f => f.Distance).ThenBy(f => f.Id, StringComparer.Ordinal).Take(data.MaxOutlines)
            .OrderBy(f => f.Distance).ThenBy(f => f.Id, StringComparer.Ordinal)
            .Select(f => new PerceivedOutline
            {
                Size = f.Size,
                Direction = DirectionOf(inhabitant.Position, f.At),
                DistanceM = Math.Round(f.Distance / data.RoundToM, MidpointRounding.AwayFromZero) * data.RoundToM,
                Sign = signs.GetValueOrDefault(f.Id),
            })];
    }

    /// <summary>
    /// A3220 (GWTL #55393): the signs heard from inhabitants beyond sight (aging signs with heard_m, e.g. crying) by inhabitant id -
    /// one hears what it is, never who. One heard but not seen as an outline yet is added with the heard size.
    /// </summary>
    private Dictionary<string, string> SignsHeard(Inhabitant inhabitant, double sight, Contracts.PerceptionHearing? hearing, List<(double Distance, string Size, Position At, string Id)> found)
    {
        var heardFrom = new Dictionary<string, string>(StringComparer.Ordinal);
        if (hearing is null || _settings.SignsInRequest != true || _inhabitants.Signs is not { } signs)
        {
            return heardFrom;
        }

        foreach (var other in _inhabitants.Ordered)
        {
            var distance = Distance(inhabitant.Position, other.Position);
            if (ReferenceEquals(other, inhabitant) || distance <= sight
                || signs.Heard(other, _inhabitants.IsAsleep(other)) is not { } heard || distance > heard.RangeM)
            {
                continue;
            }

            heardFrom.Add(other.Id, heard.Sign);
            if (!found.Exists(f => f.Id == other.Id))
            {
                found.Add((distance, hearing.Size, other.Position, other.Id));
            }
        }

        return heardFrom;
    }

    /// <summary>
    /// A1691 part 2 (B5 R35): another inhabitant doing a loud action, or a thing with a loud TRUE property, beyond sight but
    /// within its own range - heard, not seen: an outline of the data's heard size (once per source, the seen one wins).
    /// </summary>
    private void Heard(Inhabitant inhabitant, double sight, Contracts.PerceptionHearing hearing, List<(double Distance, string Size, Position At, string Id)> found)
    {
        foreach (var other in _inhabitants.Ordered)
        {
            if (ReferenceEquals(other, inhabitant) || other.Activity is not { RemainingTicks: not null } doing
                || hearing.Actions.FirstOrDefault(a => string.Equals(a.Id, doing.Action, StringComparison.Ordinal)) is not { } loud)
            {
                continue;
            }

            var distance = Distance(inhabitant.Position, other.Position);
            if (distance > sight && distance <= loud.RangeM && !found.Exists(f => f.Id == other.Id))
            {
                found.Add((distance, hearing.Size, other.Position, other.Id));
            }
        }

        if (hearing.Properties.Count == 0)
        {
            return;
        }

        var near = new List<WorldObject>();
        _objects.Within(inhabitant.Position, hearing.Properties.Max(p => p.RangeM), near);
        foreach (var thing in near)
        {
            var distance = Distance(inhabitant.Position, thing.Position);
            if (distance <= sight || found.Exists(f => f.Id == thing.Id) || !_objects.Catalog.Contains(thing.TypeId))
            {
                continue;
            }

            if (hearing.Properties.Any(p => distance <= p.RangeM && _objects.Catalog.HasProperty(thing.TypeId, p.Id)))
            {
                found.Add((distance, hearing.Size, thing.Position, thing.Id));
            }
        }
    }

    /// <summary>A1691: the size class of a type by its params (the data's first fitting entry), or null for a small thing.</summary>
    private string? SizeOf(Contracts.PerceptionSettings data, string typeId)
    {
        var root = Content?.Contains(typeId) == true ? Content.Params(typeId) : null;
        if (root is null)
        {
            return null;
        }

        foreach (var size in data.Sizes)
        {
            if ((size.FromHeightCm is { } height && root.ShadeHeightCm >= height) || (size.FromRadiusCm is { } radius && root.ObstacleRadiusCm >= radius))
            {
                return size.Size;
            }
        }

        return null;
    }

    /// <summary>A1691: the object catalog of the content (types and their params), set by the host; null = no params known.</summary>
    public Objects.ObjectCatalog? Content { get; set; }

    /// <summary>
    /// A1691 (B5 R35): the other inhabitants out of sight that the asker saw before - how many whole hours ago and in which
    /// direction from here. Null without data or when there is none.
    /// </summary>
    internal List<RememberedInhabitant>? Remembered(World world, Inhabitant inhabitant, IReadOnlyList<Inhabitant> inSight)
    {
        if (Perception is null || inhabitant.LastSeen.Count == 0)
        {
            return null;
        }

        var ticksPerHour = Math.Max(1, world.Calendar.Settings.TicksPerHour);
        var list = inhabitant.LastSeen
            .Where(s => !inSight.Any(i => i.Id == s.Key))
            .Where(s => KnowsDeath?.Invoke(inhabitant.Id, s.Key) != true || _inhabitants.TryGet(s.Key, out _)) // A3251: a known death is said in the family, not as 'seen there'
            .OrderBy(s => s.Key, StringComparer.Ordinal)
            .Take(32)
            .Select(s => new RememberedInhabitant
            {
                Id = s.Key,
                HoursAgo = (int)Math.Min(1_000_000, (world.Tick - s.Value.Tick) / ticksPerHour),
                Direction = DirectionOf(inhabitant.Position, s.Value.Position),

                // A3223: what it calls the remembered one, the same rule as for one in sight (CalledOf) - not only 'someone'.
                // PR A2 (GWTL #55133): one who died is out of the register; who knew its name keeps it (SavedDeath).
                Called = _inhabitants.TryGet(s.Key, out var other) ? CalledOf(inhabitant, other)
                    : DeathOf?.Invoke(s.Key) is { } dead ? CalledOf(inhabitant, dead.Id, dead.Name, dead.Sex)
                    : null,
                Sex = SexOf(inhabitant, s.Key), // A3367
            })
            .ToList();
        return list.Count > 0 ? list : null;
    }

    /// <summary>
    /// A1691: one of the eight map directions (vocabulary direction) from one place to another: east is +X, north is -Z (the map
    /// as it is drawn); the inhabitants know no compass, the words only tell outlines apart (GW2 #22472).
    /// </summary>
    private static string DirectionOf(Position from, Position to)
    {
        var dx = to.X - from.X;
        var north = from.Z - to.Z;
        if (Math.Abs(dx) < 1e-9 && Math.Abs(north) < 1e-9)
        {
            return "north";
        }

        // Eight sectors of 45 degrees by the slope, without trigonometry (banned in the core): tan(22.5) ~ 0.4142.
        const double Tan22 = 0.41421356237;
        var ax = Math.Abs(dx);
        var an = Math.Abs(north);
        if (an >= ax / Tan22)
        {
            return north > 0 ? "north" : "south";
        }

        if (ax >= an / Tan22)
        {
            return dx > 0 ? "east" : "west";
        }

        return (north > 0, dx > 0) switch
        {
            (true, true) => "northeast",
            (true, false) => "northwest",
            (false, true) => "southeast",
            _ => "southwest",
        };
    }

    // What the asker knows about a type and what it calls it, while the things it perceives are listed
    // (most of them are of a few kinds). Empty outside PerceivedObjects.
    private readonly Dictionary<string, (List<KnownProperty> Known, LocalizedName? Label)> _knownOfType = new(StringComparer.Ordinal);

    /// <summary>
    /// The things in sight as the contract carries them (at most 64; A3276: what the options aim at first, then the nearest -
    /// chosen by the caller, nearest first): each with what the asker
    /// believes about its type and with what the asker itself calls this kind of thing - the name of an
    /// invention it knows something about; absent for what the data name and for a thing it knows nothing of.
    /// Both belong to the type, so they are looked up once per type and shared by the things of that type.
    /// </summary>
    private List<PerceivedObject> PerceivedObjects(Inhabitant inhabitant, List<WorldObject> things)
    {
        var count = Math.Min(MaxPerceivedObjects, things.Count);
        var objects = new List<PerceivedObject>(count);
        var ofType = _knownOfType;
        ofType.Clear();
        for (var i = 0; i < count; i++)
        {
            var thing = things[i];
            if (!ofType.TryGetValue(thing.TypeId, out var type))
            {
                var known = new List<KnownProperty>();
                foreach (var (property, belief) in inhabitant.Beliefs.About(thing.TypeId))
                {
                    known.Add(new KnownProperty { Property = property, Value = belief.Value, Confidence = belief.Confidence });
                }

                type = (known, _inhabitants.TypeLabelOf(inhabitant, thing.TypeId));
                ofType.Add(thing.TypeId, type);
            }

            // A3319 (GWTL #58392/#58461): one sees of a body that it lies still and whether somebody covered it; who knew the one
            // that lies there recognises it. Nothing says that it died (B2543).
            var body = _settings.RemainsInRequest == true ? BodyAt?.Invoke(thing) : null;
            var who = body is not null && inhabitant.Relationships.Knows(body.Who) ? body.Who : null;

            // Every perceived thing of one type shares the SAME list and label instance (the request is only
            // written out as JSON). Whoever edits a built request in place (trimming, a test helper) must copy
            // the list first, or the edit lands on every thing of that type.
            objects.Add(new PerceivedObject
            {
                Id = thing.Id,
                Type = thing.TypeId,
                DistanceM = inhabitant.Held == thing.Id || inhabitant.Carried.Contains(thing.Id) ? 0 : Distance(inhabitant.Position, thing.Position), // A3276: in its hand
                KnownProperties = type.Known,
                Label = type.Label,
                AboveM = AboveCm?.Invoke(thing.Id) is > 0 and var above ? Math.Round(above / 100.0, 1) : null,
                // A3277 (GWTL #56582): what it has with it - in its hand or in the container it holds; distance 0 alone
                // also fits a thing at its feet.
                Held = inhabitant.Held == thing.Id ? PerceivedObjectHeld.Hand
                    : inhabitant.Carried.Contains(thing.Id) ? PerceivedObjectHeld.Container
                    : null,
                Seeps = _inhabitants.SeepsWhenPutDown(thing) && inhabitant.Carried.Contains(thing.Id) ? true : null, // A3315
                KeepsContents = inhabitant.Held == thing.Id && inhabitant.Carried.Count > 0 && _inhabitants.Containers?.ContentsStay == true ? true : null, // A3315
                Inside = thing.In is { } standing && _objects.TryGet(standing, out _) ? standing : null, // A3315
                OwnWork = OwnWorkOf?.Invoke(inhabitant, thing), // A3322
                LyingStill = body is null ? null : true,
                Covered = body is { Covered: true } ? true : null,
                Who = who,
                Called = who is not null && DeathOf?.Invoke(who) is { } gone ? CalledOf(inhabitant, gone.Id, gone.Name, gone.Sex) : null,
                Sex = who is not null ? SexOf(inhabitant, who) : null, // A3367
            });
        }

        ofType.Clear();
        return objects;
    }

    /// <summary>
    /// What a passing option (show, teach, warn) is about (D625): the asker's own belief the core would pass
    /// to the target (the same one <see cref="InhabitantsSystem.TopicOf"/> shows), so the decider can name the
    /// thing. Null for every other option. Only in the request, never stored, so hashes stay as they were.
    /// </summary>
    private OptionTopic? TopicOf(Inhabitant asker, string action, string? targetId)
    {
        // A1357 part 2: a write option names what would be written (the writer's own belief, never the truth).
        if (targetId is not null && WriteTopic?.Invoke(asker, action) is { } written)
        {
            return new OptionTopic { ObjectType = written.TypeId, Name = InventedName?.Invoke(written.TypeId), Property = written.PropertyId, Value = written.Value };
        }

        if (Knowledge is not { } knowledge
            || targetId is null
            || _actionTargets.GetValueOrDefault(action, VocabularyEntryTarget.None) != VocabularyEntryTarget.Inhabitant
            || _inhabitants.ResolveTarget(targetId)?.Inhabitant is not { } listener
            || (_passable.TryGetValue((action, listener.Id), out var kept) ? kept : InhabitantsSystem.PassableBelief(knowledge, asker, listener, action, _inhabitants.ListensToWords(listener))) is not { } belief)
        {
            return null;
        }

        return new OptionTopic
        {
            ObjectType = belief.TypeId,
            Name = InventedName?.Invoke(belief.TypeId),
            Property = belief.PropertyId,
            Value = belief.Belief.Value,
        };
    }

    private void Apply(World world, PortMessage message)
    {
        var question = _open.Values.FirstOrDefault(q => q.RequestId == message.RequestId && q.RetryAtTick is null);
        if (message.IsError)
        {
            // A request the service refused as invalid has its own name in the log and in the event (ADR-0009).
            var note = ReplayNotes.OfError(message.Json);
            Log.Add(new DecisionLogEntry(DecisionLogKind.Error, message.RequestId, world.Tick, message.Json, note));
            if (question is not null && IsRetryable(message.Json))
            {
                // B2487: no fixed time limit; the question stays open and is asked again later.
                SetOpen(question with { RetryAtTick = world.Tick + ((long)_settings.RetryAfterMinutes * world.Calendar.Settings.TicksPerHour / 60) });
                return;
            }

            Close(world, question, "question_failed", note == ReplayNotes.RequestRejected ? note : null);
            return;
        }

        DecisionResponse response;
        try
        {
            response = ContractSerializer.Deserialize<DecisionResponse>(message.Json);
        }
        catch (ContractViolationException)
        {
            Log.Add(new DecisionLogEntry(DecisionLogKind.Error, message.RequestId, world.Tick, message.Json, ReplayNotes.ContractViolation));
            Close(world, question, "question_failed");
            return;
        }

        if (question is null || response.RequestId != question.RequestId)
        {
            Log.Add(new DecisionLogEntry(DecisionLogKind.Discarded, message.RequestId, world.Tick, message.Json, ReplayNotes.QuestionClosed));
            return;
        }

        var chosen = question.Options.Where(o => o.OptionId == response.OptionId).ToList();
        var resolved = chosen.Count == 1 && chosen[0].TargetId is { } id ? _inhabitants.ResolveTarget(id) : null;
        if (chosen.Count != 1 || (chosen[0].TargetId is not null && resolved is null))
        {
            Log.Add(new DecisionLogEntry(DecisionLogKind.Discarded, message.RequestId, world.Tick, message.Json, ReplayNotes.UnknownOption));
            Close(world, question, "question_failed", ReplayNotes.UnknownOption);
            return;
        }

        var inhabitant = _inhabitants.Get(question.InhabitantId);
        var (_, action, targetId) = chosen[0];

        // A1390 (B9 R7): what the family rules refuse is refused whatever the decider answered - logged with its note.
        if (Refusal?.Invoke(inhabitant, action, resolved?.Inhabitant) is { } refused)
        {
            Log.Add(new DecisionLogEntry(DecisionLogKind.Discarded, message.RequestId, world.Tick, message.Json, refused));
            Close(world, question, "question_failed", refused);
            return;
        }

        // A1390 PR2: a proposal's answer is a choice of the heart - nobody walks for it; the family system decides.
        if (OfTwo(question.Kind))
        {
            Log.Add(new DecisionLogEntry(DecisionLogKind.Response, message.RequestId, world.Tick, message.Json, null));
            Close(world, question, "question_answered");
            ProposalAnswered?.Invoke(world, question.Kind, question.InhabitantId, question.Subject, action, message.RequestId);
            if (response.Thought is { } proposalThought && _guard.Check(proposalThought.Text).Allowed)
            {
                _inhabitants.Report(new WorldEvent("thought", world.Tick, inhabitant.Id, action, targetId) { Text = proposalThought.Text });
            }

            return;
        }

        // A1373: a chosen build site is a choice of the mind - it moves the site, nobody walks for it.
        if (question.Kind == BuildSite)
        {
            var order = Enumerable.Range(0, question.Options.Count).ToList();
            Shuffle(order, OrderSeed(world.Seed, question.Id));
            var sent = question.Options.ToList().FindIndex(o => o.OptionId == response.OptionId);
            if (sent < 0 || sent >= order.Count)
            {
                // Review GW2 #526: an option the question did not have moves nothing - closed, the nearest place stays.
                Log.Add(new DecisionLogEntry(DecisionLogKind.Discarded, message.RequestId, world.Tick, message.Json, ReplayNotes.UnknownOption));
                Close(world, question, "question_failed", ReplayNotes.UnknownOption);
                return;
            }

            Log.Add(new DecisionLogEntry(DecisionLogKind.Response, message.RequestId, world.Tick, message.Json, null));
            Close(world, question, "question_answered");
            SiteAnswered?.Invoke(question.InhabitantId, question.Subject, order[sent]);
            if (response.Thought is { } siteThought && _guard.Check(siteThought.Text).Allowed)
            {
                _inhabitants.Report(new WorldEvent("thought", world.Tick, inhabitant.Id, action, targetId) { Text = siteThought.Text });
            }

            return;
        }
        // A stuck building's options are the core's own (asking another for help passes no knowledge, A1376).
        // A1390 PR5: a family action (proposing, parting, wishing for a child, care) has the family rules as its purpose, not
        // passing knowledge - checked again at the answer: no longer allowed, it is dropped (found by the cause-chain test).
        // A1392 PR2 (B2472): at the answer again - a body or a grave only for the remains actions (the thing may have become
        // one, or a grave, between offer and answer).
        if (resolved?.Thing is { } answeredThing && RemainsAllow?.Invoke(action, answeredThing) == false)
        {
            Log.Add(new DecisionLogEntry(DecisionLogKind.Discarded, message.RequestId, world.Tick, message.Json, ReplayNotes.RemainsProtected));
            Close(world, question, "question_failed", ReplayNotes.RemainsProtected);
            return;
        }

        // A3231 (GWTL #55389): a sleep place the decider chose is checked again now like the routine's - still between nightfall and
        // bedtime, reached in time, still of its own knowledge; else the answer is dropped. The spot is fixed now.
        Position? sleepSpot = null;
        if (targetId is not null && string.Equals(action, _inhabitants.SleepAction, StringComparison.Ordinal))
        {
            if (SleepPlacesFor?.Invoke(inhabitant).FirstOrDefault(p => p.TargetId == targetId) is not { TargetId: not null } bed)
            {
                Log.Add(new DecisionLogEntry(DecisionLogKind.Discarded, message.RequestId, world.Tick, message.Json, ReplayNotes.SleepPlaceGone));
                Close(world, question, "question_failed", ReplayNotes.SleepPlaceGone);
                return;
            }

            sleepSpot = bed.Spot;
        }

        // A3266 (GWTL #57277): a remembered place the decider chose is checked again now - it still remembers it, is not there yet, can walk there.
        Position? rememberedPlace = null;
        if (question.RememberedOf(response.OptionId) is { } thingId)
        {
            rememberedPlace = StillRemembered?.Invoke(inhabitant, thingId);
            if (rememberedPlace is null)
            {
                Log.Add(new DecisionLogEntry(DecisionLogKind.Discarded, message.RequestId, world.Tick, message.Json, ReplayNotes.RememberedPlaceGone));
                Close(world, question, "question_failed", ReplayNotes.RememberedPlaceGone);
                return;
            }
        }

        // A3231: lying down beside someone passes nothing on and is no family rule - nothing more to check for a sleep place.
        if (sleepSpot is null && IsFamilyAction?.Invoke(action) == true)
        {
            if (resolved?.Inhabitant is not { } relative || FamilyOffers?.Invoke(inhabitant, action, relative) != true)
            {
                Log.Add(new DecisionLogEntry(DecisionLogKind.Discarded, message.RequestId, world.Tick, message.Json, ReplayNotes.FamilyRule));
                Close(world, question, "question_failed", ReplayNotes.FamilyRule);
                return;
            }

            // A1391 PR3 (B9 R11): naming one's child - the decider's name passes the core's final check or the answer is dropped.
            if (action == NamePersonAction && ChildNamed?.Invoke(world, inhabitant, relative, response.NameText, message.RequestId, text => _guard.Check(text).Allowed) is null)
            {
                Log.Add(new DecisionLogEntry(DecisionLogKind.Discarded, message.RequestId, world.Tick, message.Json, ReplayNotes.NameRefused));
                Close(world, question, "question_failed", ReplayNotes.NameRefused);
                return;
            }
        }
        else if (sleepSpot is null && question.Kind != BuildStuck && resolved?.Inhabitant is { } listener && !_actions.Timing(action).Gives
            && (Knowledge is not { } knowledge || !InhabitantsSystem.HasPurpose(knowledge, inhabitant, listener, action, _inhabitants.ListensToWords(listener))))
        {
            // Between offer and answer the listener may have learned it themselves (or the asker the name):
            // no walk over for nothing.
            Log.Add(new DecisionLogEntry(DecisionLogKind.Discarded, message.RequestId, world.Tick, message.Json, ReplayNotes.NothingToPass));
            Close(world, question, "question_failed", ReplayNotes.NothingToPass);
            return;
        }

        // An action at the frontier (B2-6 R14) goes where unseen land begins now. If none is left since the
        // offer, the answer is dropped like one whose target is gone: nobody is paid for standing around.
        var atFrontier = _inhabitants.AtFrontier(action);
        var frontier = atFrontier ? _inhabitants.FrontierOf?.Invoke(inhabitant) : null;
        if (atFrontier && frontier is null)
        {
            Log.Add(new DecisionLogEntry(DecisionLogKind.Discarded, message.RequestId, world.Tick, message.Json, ReplayNotes.NothingToExplore));
            Close(world, question, "question_failed", ReplayNotes.NothingToExplore);
            return;
        }

        Log.Add(new DecisionLogEntry(DecisionLogKind.Response, message.RequestId, world.Tick, message.Json, null));
        var destination = resolved?.Position ?? rememberedPlace ?? frontier ?? inhabitant.Position;
        if (IsFamilyAction?.Invoke(action) == true && resolved?.Inhabitant is { } unseen && !PerceivedInhabitants(inhabitant).Contains(unseen)
            && inhabitant.LastSeen.TryGetValue(unseen.Id, out var lastSeen))
        {
            // A3218 (W1744): towards one it does not see, to where it saw them last - its memory, never where they are.
            destination = lastSeen.Position;
        }

        var with = question.PartnersOf(response.OptionId);
        var decided = sleepSpot is { } bedSpot
            ? new Activity(action, null, bedSpot, null, DecidedTick: world.Tick, RequestId: message.RequestId) // A3231: the spot, not the one beside it
            : new Activity(action, targetId, destination, null, DecidedTick: world.Tick, Partners: with.Count > 0 ? with : null, RequestId: message.RequestId);
        if (with is [var far] && _actions.Timing(action) is { FetchWith: { } fetch } partnered && resolved?.Thing is { } subject
            && inhabitant.Held != far && !inhabitant.Carried.Contains(far) && _objects.TryGet(far, out var partner)
            && Distance(subject.Position, partner.Position) > partnered.PartnerReachM)
        {
            // A3273 (GWTL #56198): a partner beyond reach is fetched first - to where the inhabitant knows it now - and the try
            // follows once it is in the hand. Nothing new: the holding action and the try, each with the core's checks.
            decided = new Activity(fetch, far, partner.Position, null, DecidedTick: world.Tick, RequestId: message.RequestId, Then: decided);
        }

        if (inhabitant.Activity?.RemainingTicks is not null || InhabitantsSystem.WaitsForWeighing(inhabitant, question.AskedTick))
        {
            // An action is in progress (e.g. sleeping): the answer waits, it never breaks it off. Nor does an answer from before the
            // waking what the woken one has weighed since (A3366).
            inhabitant.Planned = decided;
        }
        else
        {
            inhabitant.Activity = decided;
        }

        Close(world, question, "question_answered");
        if (question.Kind == BuildStuck)
        {
            StuckAnswered?.Invoke(question.InhabitantId, question.Subject);
        }

        if (response.Thought is { } thought && _guard.Check(thought.Text).Allowed)
        {
            // Thought bubble (B3): the only player-visible text of a decision, in the display language.
            // It is text of the AI, so it passes the content guard like every other visible AI text
            // (youth protection, B2466); a thought the guard does not allow is not shown and nothing
            // replaces it. The decision itself stands: the guard judges words, not the choice.
            _inhabitants.Report(new WorldEvent("thought", world.Tick, inhabitant.Id, action, targetId) { Text = thought.Text });
            if (question.Kind == NoticedPlayer)
            {
                // A2816 (D333 Spieler-Rolle): what it thought about the presence behind the glass stays as a belief - a
                // memory with its words (data: with_text), never proven, no truth the core confirms (B2585).
                _inhabitants.Report(new WorldEvent(PlayerNoticed, world.Tick, inhabitant.Id, null, null) { Text = thought.Text });
            }
            else if (question.Kind == UnknownFeeling && FeelingOf(question.Subject) is { } feeling)
            {
                // A3118: what it thinks the new feeling is stays as a belief with its words (memory with_text), no truth and no
                // belief entry the core confirms (B2585, B4a).
                _inhabitants.Report(new WorldEvent(FeelingBelieved, world.Tick, inhabitant.Id, null, null) { Detail = feeling.Condition, Text = thought.Text });
            }
        }
    }

    /// <summary>Event: the inhabitant noticed the player and thought about what it is (A2816; Text = its thought).</summary>
    public const string PlayerNoticed = "player_noticed";

    /// <summary>A3118: the feeling of an unknown_feeling subject (<c>feeling:&lt;condition&gt;:&lt;place&gt;</c>), or null.</summary>
    private static GlassWorld.Contracts.UnknownFeeling? FeelingOf(string subject)
    {
        if (!subject.StartsWith(FeelingSubject, StringComparison.Ordinal))
        {
            return null;
        }

        var parts = subject[FeelingSubject.Length..].Split(':');
        return parts[0].Length == 0 ? null : new GlassWorld.Contracts.UnknownFeeling { Condition = parts[0], BodyPart = parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null };
    }

    private static bool IsRetryable(string json)
    {
        try
        {
            return ContractSerializer.Deserialize<ServiceError>(json).Retryable;
        }
        catch (ContractViolationException)
        {
            return false;
        }
    }

    /// <summary>
    /// Settles an open question that was answered another way than by the decider (the compute night's guess,
    /// B7): it closes as answered, with <paramref name="reason"/> as the event's detail. An answer of the
    /// decider that comes later is dropped like every answer to a closed question. False if it is not open.
    /// </summary>
    public bool Settle(World world, string questionId, string reason)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(questionId);
        if (!_open.TryGetValue(questionId, out var question))
        {
            return false;
        }

        Close(world, question, "question_answered", reason);
        return true;
    }

    private void Close(World world, OpenQuestion? question, string eventKind, string? reason = null)
    {
        if (question is null)
        {
            return;
        }

        RemoveOpen(question);
        _inhabitants.Report(new WorldEvent(EventOf(question, eventKind), world.Tick, question.InhabitantId, null, question.Id) { Detail = reason });
    }

    /// <summary>
    /// The event a question reports: a free moment has its own kinds, so neither the player's hints nor a count of
    /// questions take it for one (GW2 D895).
    /// </summary>
    private static string EventOf(OpenQuestion question, string questionEvent) => question.Kind != Leisure ? questionEvent : questionEvent switch
    {
        "question_opened" => LeisureOpened,
        "question_answered" => LeisureAnswered,
        "question_failed" => LeisureFailed,
        _ => questionEvent,
    };

    /// <summary>Other inhabitants within the perception radius as it is right now (B2594), nearest first, ties by id.</summary>
    private List<Inhabitant> PerceivedInhabitants(Inhabitant inhabitant)
    {
        var radius = _inhabitants.SightRadiusMAt(inhabitant.Position);
        var position = inhabitant.Position;
        var everyone = _inhabitants.Ordered;
        var inSight = _othersInSight;
        inSight.Clear();
        for (var i = 0; i < everyone.Count; i++)
        {
            var other = everyone[i];
            if (other.Id == inhabitant.Id)
            {
                continue;
            }

            var distance = Distance(position, other.Position);
            if (distance <= radius)
            {
                inSight.Add((distance, other));
            }
        }

        inSight.Sort(NearestOtherFirst);
        var others = new List<Inhabitant>(inSight.Count);
        foreach (var (_, other) in inSight)
        {
            others.Add(other);
        }

        inSight.Clear();
        return others;
    }

    /// <summary>
    /// A3367 (GWTL #59062, D5035, B2543): whether another is female or male, as far as the asker saw them itself: in sight now, or in its own last-seen
    /// memory, which outlasts a death. Null for one it never saw, for a death kept without it, and while the data's sex_in_request is off.
    /// </summary>
    private string? SexOf(Inhabitant asker, string otherId) =>
        _settings.SexInRequest != true ? null
        : _inhabitants.TryGet(otherId, out var other)
            ? asker.LastSeen.ContainsKey(otherId) || Distance(asker.Position, other.Position) <= _inhabitants.SightRadiusMAt(asker.Position) ? other.Sex : null
        : asker.LastSeen.ContainsKey(otherId) ? DeathOf?.Invoke(otherId)?.Sex
        : null;

    /// <summary>
    /// W1698: how the asker calls the other - its own name once the asker knows it; A3176 (B2572, R11.3): else the feature
    /// nickname it gave (or heard), with the sex for the words' grammatical form; else nothing.
    /// </summary>
    private static CalledAs? CalledOf(Inhabitant asker, Inhabitant other) => CalledOf(asker, other.Id, other.Name, other.Sex);

    /// <summary>
    /// How the asker calls another - living (the register) or dead (SavedDeath, A3223 PR A2), one rule: a proper name it
    /// knows, else the feature label it gave (with the sex for the German article; without a known sex no label), else none.
    /// </summary>
    private static CalledAs? CalledOf(Inhabitant asker, string otherId, string? otherName, string? otherSex) =>
        otherName is { } name && asker.KnownNames.Contains(otherId) ? new CalledAs { Name = name, Label = null }
        : asker.Nicknames.TryGetValue(otherId, out var nickname) && otherSex is { } sex ? new CalledAs { Name = null, Label = nickname.Feature, Sex = sex }
        : null;

    private static double Distance(Position a, Position b)
    {
        var dx = a.X - b.X;
        var dz = a.Z - b.Z;
        return Math.Sqrt((dx * dx) + (dz * dz));
    }
}
