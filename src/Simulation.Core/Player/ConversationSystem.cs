using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.Safety;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Player;

/// <summary>Connection to the AI service for conversations (B6 R13): shaped like <see cref="IDecisionPort"/>.</summary>
public interface IConversationPort
{
    /// <summary>Sends a conversation request (JSON of the contract conversation-request).</summary>
    void Send(string requestId, string requestJson);

    /// <summary>Answers or errors that arrived (taken in the tick that reads them).</summary>
    IReadOnlyList<PortMessage> Receive(long tick);
}

/// <summary>Kind of a conversation log entry.</summary>
public enum ConversationLogKind
{
    /// <summary>A request sent.</summary>
    Request,

    /// <summary>An answer taken.</summary>
    Response,

    /// <summary>An error taken (service off, timeout).</summary>
    Error,
}

/// <summary>One logged conversation message (replays take answers only from here).</summary>
/// <param name="Kind">What it is.</param>
/// <param name="RequestId">The request.</param>
/// <param name="Tick">Tick it was sent or taken.</param>
/// <param name="Json">The message.</param>
public sealed record ConversationLogEntry(ConversationLogKind Kind, string RequestId, long Tick, string Json);

/// <summary>A line of a conversation an inhabitant remembers.</summary>
/// <param name="FromPlayer">True if the player said it.</param>
/// <param name="Tick">When.</param>
/// <param name="Locale">Language of the text.</param>
/// <param name="Text">What was said.</param>
public sealed record ConversationLineState(bool FromPlayer, long Tick, string Locale, string Text);

/// <summary>What an inhabitant keeps from talking with the player.</summary>
/// <param name="Understanding">How well it understands the player (0..1, grows from gestures to sentences).</param>
/// <param name="Fear">Fear of the player (trust and respect live in the relationships, other id "player").</param>
/// <param name="Lines">Recent lines, oldest first, at most the data's count.</param>
public sealed record ConversationMemory(double Understanding, double Fear, IReadOnlyList<ConversationLineState> Lines)
{
    /// <summary>When praise last counted (A1538), or null: praise counts at most once per the data's minutes.</summary>
    public long? LastPraiseTick { get; init; }
}

/// <summary>A sentence of the player waiting for an answer.</summary>
/// <param name="RequestId">Request sent for it.</param>
/// <param name="InhabitantId">Who was spoken to.</param>
/// <param name="Tick">When it was said.</param>
public sealed record OpenConversation(string RequestId, string InhabitantId, long Tick)
{
    /// <summary>The type the player pointed at and the speaker saw (A1617), or null: a naming counts only for it.</summary>
    public string? PointedAt { get; init; }

    /// <summary>
    /// The player's name as the sentence says it (A2816), or null - learned only with the answer, so a sentence the AI
    /// check refuses teaches nothing (A3137, GW1 #52617). The sentence itself holds the word, nothing private is added.
    /// </summary>
    public string? PlayerName { get; init; }
}

/// <summary>Saved conversation state.</summary>
/// <param name="Memories">Per inhabitant.</param>
/// <param name="Open">Sentences waiting for an answer.</param>
/// <param name="Counter">Request counter (ids).</param>
/// <param name="Log">Requests and answers (replay).</param>
public sealed record ConversationState(IReadOnlyDictionary<string, ConversationMemory> Memories, IReadOnlyList<OpenConversation> Open, long Counter, IReadOnlyList<ConversationLogEntry> Log)
{
    /// <summary>The conversation history per inhabitant for its memory page (B8 R16); null in save games from before.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<ConversationLineState>>? History { get; init; }
}

/// <summary>
/// Talking with an inhabitant (B6 R13, A1342; D333). The player's sentence becomes the command send_text:
/// it goes through the content guard first (refused text costs no favour), costs a little favour and
/// asks the AI service through <see cref="IConversationPort"/>. The answer is only a proposal (B2462):
/// the core checks it (contract, request, content guard, expression vocabulary) and computes every change
/// to understanding, fear and the relationship to the player from the data's rules, never from numbers
/// of the answer. Not understood becomes a question to the AI with a question mark (B2511); no answer
/// gives a calm hint and the favour back (R16). The service's AI check may refuse the player's text
/// (outcome refused, A3137/B6 R13): like the prefilter's refusal it costs no favour, the line is
/// forgotten and nothing changes. The state is optional: worlds without conversations keep their hash.
/// </summary>
public sealed class ConversationSystem : IWorldSystem, IOptionalWorldState
{
    /// <summary>Player command: say something to an inhabitant.</summary>
    public const string SendText = "send_text";

    /// <summary>Reason: the content guard refused the text.</summary>
    public const string ReasonRefused = "msg.command.text_refused";

    /// <summary>Reason: nothing to say.</summary>
    public const string ReasonEmpty = "msg.command.text_empty";

    /// <summary>Reason: the inhabitant has not answered the last sentence yet.</summary>
    public const string ReasonOpen = "msg.command.conversation_open";

    /// <summary>Other id of the player in an inhabitant's relationships.</summary>
    public const string PlayerId = "player";

    /// <summary>Intervention id of a conversation in the favour costs.</summary>
    public const string Intervention = "conversation";

    private readonly ConversationSettings _settings;
    private readonly KnowledgeSettings _knowledge;
    private readonly InhabitantsSystem _inhabitants;
    private readonly PlayerSystem _player;
    private readonly DecisionsSystem _decisions;
    private readonly TextGuard _guard;
    private readonly IReadOnlySet<string> _expressions;
    private string _displayLocale;
    private readonly int _ticksPerHour;
    private readonly SortedDictionary<string, ConversationMemory> _memories = new(StringComparer.Ordinal);

    // The conversation history per inhabitant for its memory page (B8 R16): every remembered line, at most the data's
    // history_lines_max, oldest dropped first. State like the memories (hashed, saved).
    private readonly SortedDictionary<string, List<ConversationLineState>> _history = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, OpenConversation> _open = new(StringComparer.Ordinal);
    private readonly List<ConversationLogEntry> _log = [];
    private long _counter;

    /// <summary>Creates the system; the AI connection is set later through <see cref="Port"/>.</summary>
    public ConversationSystem(ConversationSettings settings, KnowledgeSettings knowledge, InhabitantsSystem inhabitants, PlayerSystem player, DecisionsSystem decisions, TextGuard guard, IReadOnlySet<string> expressions, string displayLocale, int ticksPerHour)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _knowledge = knowledge ?? throw new ArgumentNullException(nameof(knowledge));
        _inhabitants = inhabitants ?? throw new ArgumentNullException(nameof(inhabitants));
        _player = player ?? throw new ArgumentNullException(nameof(player));
        _decisions = decisions ?? throw new ArgumentNullException(nameof(decisions));
        _guard = guard ?? throw new ArgumentNullException(nameof(guard));
        _expressions = expressions ?? throw new ArgumentNullException(nameof(expressions));
        _displayLocale = displayLocale;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ticksPerHour);
        _ticksPerHour = ticksPerHour;
        if (settings.VoiceMemory is { RetellActions.Count: > 0 })
        {
            inhabitants.Reported += Retell; // A2809: talking passes on what the voice said
        }

        var outcomes = settings.Outcomes.Select(o => o.Outcome).ToHashSet();
        if (outcomes.Count != Enum.GetValues<OutcomeChangeOutcome>().Length)
        {
            throw new InvalidDataException("Conversation: every outcome needs exactly one entry of changes.");
        }
    }

    /// <summary>
    /// The connection to the AI service (the game sets it like the decision port; tests the mock). Null =
    /// no service: every sentence ends in no answer after the data's time (R16). Not part of the state.
    /// </summary>
    public IConversationPort? Port { get; set; }

    /// <summary>
    /// The diary of started actions (TL #20472), set by the host: it tells the request since when the speaker
    /// has been doing what it does (W1737). Without it the action counts as begun now.
    /// </summary>
    public InhabitantDiary? Diary { get; set; }

    /// <inheritdoc/>
    public string Name => "conversation";

    /// <summary>
    /// Whether a request is validated against its schema before it leaves (ADR-0009; set by the host from
    /// <see cref="SimulationHostOptions.ValidateRequests"/>): on in tests and check runs, off in the running game.
    /// </summary>
    public bool ValidateRequests { get; init; } = true;

    /// <summary>Language of the player's sentences and the answers (display_locale; set with the player's language).</summary>
    public string DisplayLocale
    {
        get => _displayLocale;
        internal set => _displayLocale = value;
    }

    /// <inheritdoc/>
    public bool HasState => _memories.Count > 0 || _open.Count > 0 || _history.Count > 0;

    /// <summary>Logged requests and answers.</summary>
    public IReadOnlyList<ConversationLogEntry> Log => _log;

    /// <summary>
    /// The inhabitant's conversations with the player, oldest first, at most the data's history_lines_max (B8 R16): the
    /// player's sentences and the inhabitant's spoken answers as they were said, nothing added.
    /// </summary>
    public IReadOnlyList<ConversationLineState> HistoryOf(string inhabitantId) =>
        _history.TryGetValue(inhabitantId, out var lines) ? [.. lines] : [];

    /// <summary>What an inhabitant keeps from talking with the player (start values if never spoken to).</summary>
    public ConversationMemory MemoryOf(string inhabitantId) =>
        _memories.GetValueOrDefault(inhabitantId) ?? new ConversationMemory(_settings.UnderstandingStart, _settings.FearStart, []);

    /// <summary>Whether a sentence to the inhabitant still waits for an answer.</summary>
    public bool IsWaiting(string inhabitantId) => _open.Values.Any(o => o.InhabitantId == inhabitantId);

    /// <summary>Checks send_text at once (the UI shows the reason).</summary>
    public CommandResult Check(PlayerCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        // "player" is the reserved other id of the player in the relationships: never an inhabitant.
        if (command.InhabitantId is null || command.InhabitantId == PlayerId || Find(command.InhabitantId) is null)
        {
            return new CommandResult(false, "msg.command.no_inhabitant");
        }

        if (string.IsNullOrWhiteSpace(command.Text))
        {
            return new CommandResult(false, ReasonEmpty);
        }

        if (!_guard.Check(command.Text).Allowed)
        {
            return new CommandResult(false, ReasonRefused);
        }

        if (IsWaiting(command.InhabitantId))
        {
            return new CommandResult(false, ReasonOpen);
        }

        return _player.CanAfford(Intervention) ? new CommandResult(true, null) : new CommandResult(false, PlayerSystem.ReasonNoFavor);
    }

    /// <summary>Applies send_text at its tick (checked again: things may have changed).</summary>
    public void Apply(World world, PlayerCommand command)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (!Check(command).Accepted)
        {
            return;
        }

        var inhabitant = _inhabitants.Get(command.InhabitantId!);
        // A1710 (GW3/GW2 #455): the player's word wakes a sleeper, so its answer comes awake and is shown.
        _inhabitants.WakeForPlayer(world, inhabitant);
        var text = command.Text!.Trim();
        _player.Spend(Intervention);
        var memory = MemoryOf(inhabitant.Id);
        var request = Request(world, inhabitant, memory, text, command.TypeId);
        _memories[inhabitant.Id] = Remember(inhabitant.Id, memory, new ConversationLineState(true, world.Tick, _displayLocale, text));
        _open[request.RequestId] = new OpenConversation(request.RequestId, inhabitant.Id, world.Tick)
        {
            PointedAt = request.PointedAt,
            PlayerName = SaidPlayerName(text, command.PlayerName),
        };
        var json = ContractSerializer.Serialize(request, ValidateRequests);
        Append(new ConversationLogEntry(ConversationLogKind.Request, request.RequestId, world.Tick, json));
        _inhabitants.Report(new WorldEvent("conversation_started", world.Tick, inhabitant.Id, null, null) { Text = text });
        Port?.Send(request.RequestId, json);
    }

    /// <inheritdoc/>
    public void Advance(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        foreach (var message in Port?.Receive(world.Tick) ?? [])
        {
            Take(world, message);
        }

        // No answer in time (service off or too slow): calm hint and the favour back (R16).
        var limit = (long)Math.Ceiling(_settings.NoAnswerAfterHours * _ticksPerHour);
        foreach (var open in _open.Values.Where(o => world.Tick - o.Tick >= limit).ToList())
        {
            NoAnswer(world, open);
        }
    }

    /// <inheritdoc/>
    public void WriteState(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        hasher.Write(_counter).Write(_memories.Count);
        foreach (var (id, memory) in _memories)
        {
            hasher.Write(id).Write(memory.Understanding).Write(memory.Fear).Write(memory.Lines.Count);
            if (memory.LastPraiseTick is { } praised)
            {
                // A1538, only once praise counted: worlds without keep their hashes.
                hasher.Write(praised);
            }

            foreach (var line in memory.Lines)
            {
                hasher.Write(line.FromPlayer ? 1 : 0).Write(line.Tick).Write(line.Locale).Write(line.Text);
            }
        }

        // The memory pages' history only when there is one: worlds without it hash as before.
        if (_history.Count > 0)
        {
            hasher.Write(_history.Count);
            foreach (var (id, lines) in _history)
            {
                hasher.Write(id).Write(lines.Count);
                foreach (var line in lines)
                {
                    hasher.Write(line.FromPlayer ? 1 : 0).Write(line.Tick).Write(line.Locale).Write(line.Text);
                }
            }
        }

        hasher.Write(_open.Count);
        foreach (var open in _open.Values)
        {
            hasher.Write(open.RequestId).Write(open.InhabitantId).Write(open.Tick);
            if (open.PointedAt is { } pointed)
            {
                // A1617, only while a pointed sentence waits: other worlds keep their hashes.
                hasher.Write(pointed);
            }

            if (open.PlayerName is { } name)
            {
                // A3137, only while a sentence with the player's name waits: other worlds keep their hashes.
                hasher.Write(name);
            }
        }
    }

    /// <summary>The state to save.</summary>
    public ConversationState Capture() => new(new SortedDictionary<string, ConversationMemory>(_memories, StringComparer.Ordinal), [.. _open.Values], _counter, [.. _log])
    {
        History = _history.Count == 0 ? null : _history.ToDictionary(h => h.Key, h => (IReadOnlyList<ConversationLineState>)[.. h.Value], StringComparer.Ordinal),
    };

    /// <summary>Restores saved state (null = a save game from before conversations).</summary>
    public void Restore(ConversationState? state)
    {
        _memories.Clear();
        _history.Clear();
        _open.Clear();
        _log.Clear();
        _counter = state?.Counter ?? 0;
        foreach (var (id, memory) in state?.Memories ?? new Dictionary<string, ConversationMemory>())
        {
            _memories[id] = memory;
        }

        foreach (var open in state?.Open ?? [])
        {
            _open[open.RequestId] = open;
        }

        _log.AddRange(state?.Log ?? []);
        // Kept to the data's bound also on load: data with a smaller history_lines_max (or none) trim an older save's
        // history the same way talking would (review GW1 #285).
        var most = _settings.HistoryLinesMax ?? 0;
        foreach (var (id, lines) in state?.History ?? new Dictionary<string, IReadOnlyList<ConversationLineState>>())
        {
            if (most > 0)
            {
                _history[id] = [.. lines.TakeLast(most)];
            }
        }
    }

    private ConversationRequest Request(World world, Inhabitant inhabitant, ConversationMemory memory, string text, string? pointedType = null)
    {
        _counter++;
        var start = new Relation(_knowledge.RelationshipStart.Affection, _knowledge.RelationshipStart.Trust, _knowledge.RelationshipStart.Respect);
        var relation = inhabitant.Relationships.Get(PlayerId, start);
        var seen = _decisions.PerceivedTypes(inhabitant);

        // A1617 (B2678): what the player points at - only a thing the speaker sees; one it cannot see is dropped
        // (the sentence still goes out). A thing pointed at is always among the listed sights (at most SeesMax), so
        // the service can find it there by name.
        var pointed = pointedType is not null && seen.Contains(pointedType) ? pointedType : null;
        var listed = pointed is null ? seen.Take(SeesMax) : seen.Where(t => t != pointed).Take(SeesMax - 1).Append(pointed);
        return new ConversationRequest
        {
            ContractVersion = ContractInfo.Version,
            RequestId = DecisionIds.RequestId(world.Seed, world.Tick, inhabitant.Id, _counter),
            Tick = world.Tick,
            // Created on the first sentence only (a new stream changes the hash), so worlds without
            // conversations keep theirs.
            Seed = world.Random.Get("conversation/seed").NextInt(0, int.MaxValue),
            DeadlineMs = _settings.DeadlineMs,
            DisplayLocale = Enum.Parse<Locale>(_displayLocale, ignoreCase: true),
            Speaker = new Speaker
            {
                Id = inhabitant.Id,

                // A3263 (GWTL #55678): its own name, so it says who it is and never takes it for the player's.
                Name = inhabitant.Name,

                // B4a R5: its memory, as in the decision request (the summary and the newest events).
                Memory = InhabitantStates.MemoryOf(inhabitant, _inhabitants.LabelOf),
                Needs = [.. inhabitant.Needs.Select(n => new Level { Id = n.Key, Value = n.Value })],
                Mood = [.. inhabitant.Moods.Where(m => m.Value > 0).Select(m => new Level { Id = m.Key, Value = m.Value })],
                Traits = [.. inhabitant.Traits.Select(t => new Level { Id = t.Key, Value = t.Value })],
                WillToLive = inhabitant.WillToLive,
                Understanding = memory.Understanding,
                RelationToPlayer = new RelationToPlayer
                {
                    Trust = relation.Trust,
                    Awe = relation.Respect,
                    Fear = memory.Fear,

                    // A2816 (B2535): what it calls the player - its own name for it, or the player's own once heard.
                    Called = inhabitant.PlayerCalled,
                    CalledHeard = inhabitant.PlayerCalled is null ? null : inhabitant.PlayerNameHeard,
                },

                // W1737: what it does, knows and sees, so the answer stays with what is there. Beliefs only,
                // never the truth.
                Doing = Doing(world, inhabitant),
                Knowledge = Known(inhabitant, seen),
                Sees = [.. listed.Order(StringComparer.Ordinal)],
                SeesLabels = SeenLabels(inhabitant, seen),
            },
            PlayerText = text,
            PointedAt = pointed,
            RecentLines = [.. memory.Lines.Select(l => new ConversationLine
            {
                Author = l.FromPlayer ? ConversationLineAuthor.Player : ConversationLineAuthor.Inhabitant,
                Tick = l.Tick,
                Text = new GeneratedText { Locale = Enum.Parse<Locale>(l.Locale, ignoreCase: true), Text = l.Text },
            })],
        };
    }

    // Limits of the conversation request contract (maxItems of speaker.knowledge and speaker.sees).
    private const int KnowledgeMax = 24;
    private const int SeesMax = 16;

    /// <summary>
    /// What the speaker is doing (W1737): its action, the thing or inhabitant it is about, since when, and the
    /// step it has planned. Null while it does nothing. A thing is named by its type, as the speaker sees it.
    /// </summary>
    private ConversationDoing? Doing(World world, Inhabitant inhabitant)
    {
        if (inhabitant.Activity is not { } activity)
        {
            return null;
        }

        // The diary notes an action when it starts (after the walk to its target): while the action itself runs,
        // the speaker's last entry is this one. On the way there it has only just set out.
        var started = activity.RemainingTicks is not null && Diary?.Of(inhabitant.Id) is { Count: > 0 } entries ? entries[^1] : null;
        if (started is not null && !(string.Equals(started.Action, activity.Action, StringComparison.Ordinal)
            && string.Equals(started.TargetId, activity.TargetId, StringComparison.Ordinal)))
        {
            started = null;
        }

        var target = About(activity.TargetId, started?.TargetType);
        var planned = inhabitant.Planned is { } next ? About(next.TargetId, null) : null;
        return new ConversationDoing
        {
            Action = activity.Action,
            Target = target,
            Label = LabelOf(inhabitant, target),
            SinceTick = started?.Tick ?? world.Tick,
            Planned = inhabitant.Planned is { } step ? new ConversationStep { Action = step.Action, Target = planned, Label = LabelOf(inhabitant, planned) } : null,
        };
    }

    /// <summary>What the speaker calls the kind of thing a subject names (an invention it knows something about); null otherwise.</summary>
    private LocalizedName? LabelOf(Inhabitant inhabitant, Subject? subject) =>
        subject is { Kind: SubjectKind.Type } ? _inhabitants.TypeLabelOf(inhabitant, subject.Id) : null;

    /// <summary>
    /// The speaker's own names for the kinds of things it sees that the data do not name (the entries of
    /// <c>sees</c> it has a name for), sorted by type; null when it has none.
    /// </summary>
    private List<SeenLabel>? SeenLabels(Inhabitant inhabitant, IReadOnlyList<string> seen)
    {
        var labels = seen.Take(SeesMax).Order(StringComparer.Ordinal)
            .Select(type => (Type: type, Label: _inhabitants.TypeLabelOf(inhabitant, type)))
            .Where(x => x.Label is not null)
            .Select(x => new SeenLabel { Type = x.Type, Label = x.Label! })
            .ToList();
        return labels.Count > 0 ? labels : null;
    }

    private Subject? About(string? targetId, string? knownType)
    {
        if (targetId is null)
        {
            return null;
        }

        if (_inhabitants.All.Any(i => string.Equals(i.Id, targetId, StringComparison.Ordinal)))
        {
            return new Subject { Kind = SubjectKind.Inhabitant, Id = targetId };
        }

        return (knownType ?? _decisions.TypeOf(targetId)) is { } type ? new Subject { Kind = SubjectKind.Type, Id = type } : null;
    }

    /// <summary>
    /// What the speaker believes (W1737): first about what it sees, chosen as in the decision request, then its
    /// newest other beliefs, up to the contract's limit.
    /// </summary>
    private List<KnowledgeEntry> Known(Inhabitant inhabitant, IReadOnlyList<string> seen)
    {
        var known = (InhabitantStates.Of(inhabitant, _knowledge, seen, [], null, _inhabitants.TypeLabelOf, unsure: _inhabitants.UnsureOf).Knowledge ?? []).Take(KnowledgeMax).ToList();
        var seenTypes = seen.ToHashSet(StringComparer.Ordinal);
        var visible = _knowledge.Looking?.VisibleProperties.ToHashSet(StringComparer.Ordinal) ?? [];
        known.AddRange(inhabitant.Beliefs.All

            // As in the first part: what a thing is not by its look says little and would crowd out the rest.
            .Where(b => !seenTypes.Contains(b.TypeId) && (b.Belief.Value || !visible.Contains(b.PropertyId)))
            .OrderByDescending(b => b.Belief.Tick)
            .ThenBy(b => b.TypeId, StringComparer.Ordinal)
            .ThenBy(b => b.PropertyId, StringComparer.Ordinal)
            .Take(KnowledgeMax - known.Count)
            .Select(b => InhabitantStates.Entry(inhabitant, b.TypeId, b.PropertyId, b.Belief, _inhabitants.TypeLabelOf, _inhabitants.UnsureOf)));
        return known;
    }

    private void Take(World world, PortMessage message)
    {
        if (!_open.TryGetValue(message.RequestId, out var open))
        {
            return; // late or unknown: nothing waits for it any more
        }

        Append(new ConversationLogEntry(message.IsError ? ConversationLogKind.Error : ConversationLogKind.Response, message.RequestId, world.Tick, message.Json));
        if (message.IsError)
        {
            NoAnswer(world, open);
            return;
        }

        ConversationResponse response;
        try
        {
            response = ContractSerializer.Deserialize<ConversationResponse>(message.Json);
        }
        catch (ContractViolationException)
        {
            NoAnswer(world, open);
            return;
        }

        if (response.RequestId != open.RequestId)
        {
            NoAnswer(world, open);
            return;
        }

        _open.Remove(open.RequestId);
        if (response.Outcome == ConversationResponseOutcome.Refused)
        {
            Refuse(world, open, response);
            return;
        }

        if (Find(open.InhabitantId) is not { } inhabitant)
        {
            return; // the inhabitant is gone (B9): nobody answers any more
        }

        LearnPlayerName(world, inhabitant, open.PlayerName);

        // The answer is a proposal: text only if the guard allows it, expressions only from the vocabulary.
        var reply = response.Reply is { } r && !string.IsNullOrWhiteSpace(r.Text) && _guard.Check(r.Text).Allowed ? r : null;
        var expression = response.Expression is { } e && _expressions.Contains(e) ? e : null;
        var outcome = response.Outcome switch
        {
            ConversationResponseOutcome.Reply when reply is null => OutcomeChangeOutcome.Gesture,
            ConversationResponseOutcome.Reply => OutcomeChangeOutcome.Reply,
            ConversationResponseOutcome.Gesture => OutcomeChangeOutcome.Gesture,
            ConversationResponseOutcome.Decline => OutcomeChangeOutcome.Decline,
            _ => OutcomeChangeOutcome.Not_understood,
        };
        Change(inhabitant, outcome, reply is null ? null : new ConversationLineState(false, world.Tick, reply.Locale.ToString().ToLowerInvariant(), reply.Text));
        Praise(world, inhabitant, response, outcome);
        TakeNaming(world, inhabitant, open.PointedAt, response, outcome);
        TakeTip(world, inhabitant, response, outcome);
        TakeTipIdea(world, inhabitant, response, outcome);
        RememberVoice(world, inhabitant, open, response, outcome);
        TakePlayerName(world, inhabitant, response, outcome);
        switch (outcome)
        {
            case OutcomeChangeOutcome.Reply:
                _inhabitants.Report(new WorldEvent("said", world.Tick, inhabitant.Id, null, null) { Text = reply!.Text, Detail = expression });
                break;
            case OutcomeChangeOutcome.Gesture:
                _inhabitants.Report(new WorldEvent("gestured", world.Tick, inhabitant.Id, null, null) { Detail = expression });
                break;
            case OutcomeChangeOutcome.Decline:
                _inhabitants.Report(new WorldEvent("declined", world.Tick, inhabitant.Id, null, null) { Text = reply?.Text, Detail = expression });
                break;
            default:
                // The asking back is said like a decline (W1701): the guarded sentence goes with the event.
                _inhabitants.Report(new WorldEvent("not_understood", world.Tick, inhabitant.Id, null, null) { Text = reply?.Text, Detail = expression });
                _decisions.NoticePlayer(world, inhabitant.Id); // B2511: a question with a question mark
                break;
        }
    }

    /// <summary>
    /// Event: the service's AI check refused the player's text (A3137, B6 R13); Detail = the category of the content
    /// rules, never the text.
    /// </summary>
    public const string TextRefused = "text_refused";

    /// <summary>
    /// A3137 (B6 R13, GWTL #52263 b): the AI check refused the player's text. As with the prefilter's refusal the player
    /// loses no favour (always, whatever RefundOnNoAnswer says), the inhabitant forgets the line - it would go into
    /// every later request - and nothing about understanding, fear, the relationship or the name for the player changes
    /// (the name the sentence says is learned only with an answer, GW1 #52617).
    /// </summary>
    private void Refuse(World world, OpenConversation open, ConversationResponse response)
    {
        _player.Refund(Intervention);
        Forget(open);
        _inhabitants.Report(new WorldEvent(TextRefused, world.Tick, open.InhabitantId, null, null) { Detail = response.SafetyCategory });
    }

    /// <summary>
    /// Takes the player's line of an open conversation out of the recent lines and the history again; what is left at its
    /// start values goes too, so the world is as if the sentence had never come (GW1 #52617: state and hash).
    /// </summary>
    private void Forget(OpenConversation open)
    {
        var id = open.InhabitantId;
        bool Said(ConversationLineState line) => line.FromPlayer && line.Tick == open.Tick;
        if (_memories.TryGetValue(id, out var memory))
        {
            var kept = memory with { Lines = [.. memory.Lines.Where(l => !Said(l))] };
            if (kept.Lines.Count == 0 && kept.LastPraiseTick is null
                && kept.Understanding == _settings.UnderstandingStart && kept.Fear == _settings.FearStart)
            {
                _memories.Remove(id);
            }
            else
            {
                _memories[id] = kept;
            }
        }

        if (_history.TryGetValue(id, out var history))
        {
            history.RemoveAll(Said);
            if (history.Count == 0)
            {
                _history.Remove(id);
            }
        }
    }

    /// <summary>Event: the voice said something that is no tip (A2809, B2932, B2585); Text = the player's words.</summary>
    public const string VoiceSpoke = "voice_spoke";

    /// <summary>Event: another inhabitant (target) told this one what the voice had said to it (A2809); Text = those words.</summary>
    public const string VoiceRetold = "voice_retold";

    /// <summary>
    /// A2809 (B2932, B2585): only a tip takes the way of B2830 (TakeTip, TakeTipIdea); every other utterance the inhabitant
    /// understood (a reply or a gesture) is remembered as what the voice said - the player's words as the content guard let
    /// them pass when they were sent, nothing more. The core never confirms them: no belief, no truth (B2585); what they
    /// mean is for the inhabitant's own look back. The memory data decide whether the words stay (with_text).
    /// </summary>
    private void RememberVoice(World world, Inhabitant inhabitant, OpenConversation open, ConversationResponse response, OutcomeChangeOutcome outcome)
    {
        if (outcome is not (OutcomeChangeOutcome.Reply or OutcomeChangeOutcome.Gesture)
            || response.Voice is { Kind: TipKind or IdeaKind }
            || PlayerLine(inhabitant.Id, open.Tick) is not { } words)
        {
            return;
        }

        _inhabitants.Report(new WorldEvent(VoiceSpoke, world.Tick, inhabitant.Id, null, null) { Text = words });
    }

    /// <summary>The player's line to an inhabitant sent at <paramref name="tick"/> (the conversation's own memory), or null.</summary>
    private string? PlayerLine(string inhabitantId, long tick)
    {
        IReadOnlyList<ConversationLineState> lines = _history.TryGetValue(inhabitantId, out var history) && history.Count > 0 ? history : MemoryOf(inhabitantId).Lines;
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            if (lines[i].FromPlayer && lines[i].Tick == tick)
            {
                return lines[i].Text;
            }
        }

        return null;
    }

    /// <summary>
    /// A2809: an inhabitant that finishes one of the data's actions (voice_memory.retell_actions, e.g. talk_to) towards
    /// another one and remembers what the voice said tells it - the newest such words the other one has not heard from it
    /// yet. The core checks that the teller has that memory; the hearer remembers it about the teller (heard from it,
    /// event voice_retold), never as the voice's own words. A sleeper hears nothing. Nothing is confirmed (B2585).
    /// </summary>
    private void Retell(WorldEvent worldEvent)
    {
        if (worldEvent.Kind != InhabitantsSystem.ActionFinished
            || worldEvent.Action is not { } action
            || _settings.VoiceMemory?.RetellActions.Contains(action) != true
            || worldEvent.TargetId is not { } hearerId
            || Find(worldEvent.InhabitantId) is not { } teller
            || Find(hearerId) is not { } hearer
            || ReferenceEquals(teller, hearer)
            || _inhabitants.IsAsleep(hearer))
        {
            return;
        }

        RetellPlayerName(worldEvent.Tick, teller, hearer);
        RetellAttitude(teller, hearer);
        var heard = hearer.Memory.Events
            .Where(e => e.Kind == VoiceRetold && e.AboutId == teller.Id && e.Said is not null)
            .Select(e => e.Said!)
            .ToHashSet(StringComparer.Ordinal);
        var told = teller.Memory.Events.LastOrDefault(e => e.Kind == VoiceSpoke && e.Said is { } said && !heard.Contains(said));
        if (told?.Said is not { } words)
        {
            return;
        }

        _inhabitants.Report(new WorldEvent(VoiceRetold, worldEvent.Tick, hearer.Id, null, teller.Id) { Text = words });
    }

    /// <summary>
    /// A2816 PR3 (TH145, B2585): talking passes on what the teller feels towards the player - trust, awe (respect) and
    /// fear move towards the teller's by the data's share, times the hearer's trust in the teller: one who hardly trusts
    /// the teller takes over hardly anything, so doubt and mockery stay possible. Only a teller with an attitude of its
    /// own (a relationship to the player) passes it on; affection is its own. No belief value of its own (B3057).
    /// </summary>
    private void RetellAttitude(Inhabitant teller, Inhabitant hearer)
    {
        var share = _settings.VoiceMemory?.AttitudeShare ?? 0;
        if (share <= 0 || !teller.Relationships.All.Any(r => r.Other == PlayerId))
        {
            return;
        }

        var start = new Relation(_knowledge.RelationshipStart.Affection, _knowledge.RelationshipStart.Trust, _knowledge.RelationshipStart.Respect);
        var weight = share * Math.Clamp(hearer.Relationships.Get(teller.Id, start).Trust, 0, 1);
        if (weight <= 0)
        {
            return;
        }

        var told = teller.Relationships.Get(PlayerId, start);
        var own = hearer.Relationships.Get(PlayerId, start);
        hearer.Relationships.Set(PlayerId, new Relation(
            own.Affection,
            Math.Clamp(own.Trust + ((told.Trust - own.Trust) * weight), 0, 1),
            Math.Clamp(own.Respect + ((told.Respect - own.Respect) * weight), 0, 1)));
        var fear = MemoryOf(hearer.Id);
        _memories[hearer.Id] = fear with
        {
            Fear = Math.Clamp(fear.Fear + ((MemoryOf(teller.Id).Fear - fear.Fear) * weight), 0, 1),
        };
    }

    /// <summary>Event: the inhabitant gave the player a name of its own (A2816, B2535; Text = the name).</summary>
    public const string PlayerNamed = "player_named";

    /// <summary>Event: the inhabitant heard the player say the player's own name (A2816; Text = the name).</summary>
    public const string PlayerNameLearned = "player_name_learned";

    /// <summary>Event: another inhabitant (target) told this one the player's name (A2816; Text = the name).</summary>
    public const string PlayerNameRetold = "player_name_retold";

    /// <summary>
    /// A2816 (B2535): the inhabitants do not know the player's name; only the one the player says it to learns it - when
    /// the text the content guard let pass holds the name from the settings as a whole word (case does not matter). It
    /// then calls the player by it (heard), also instead of a name of its own. A name that is no proper name in the
    /// game's form (one word, Latin letters) is not learned.
    /// </summary>
    private void LearnPlayerName(World world, Inhabitant inhabitant, string? name)
    {
        if (name is null || (inhabitant.PlayerNameHeard && inhabitant.PlayerCalled == name))
        {
            return;
        }

        inhabitant.PlayerCalled = name;
        inhabitant.PlayerNameHeard = true;
        _inhabitants.Report(new WorldEvent(PlayerNameLearned, world.Tick, inhabitant.Id, null, null) { Text = name });
    }

    /// <summary>
    /// A2816 (B2535): the player's name in the game's proper-name form when <paramref name="text"/> holds it as a whole word
    /// (case does not matter), else null. The game and the core use this one check, so the name only goes with a command -
    /// and into the command log and the save game - when the player really says it (review GWTL #51877: no private data).
    /// </summary>
    public static string? SaidPlayerName(string? text, string? playerName)
    {
        var name = ProperPlayerName(playerName);
        return name is not null && !string.IsNullOrEmpty(text) && System.Text.RegularExpressions.Regex.IsMatch(
            text,
            @"(?<!\p{L})" + System.Text.RegularExpressions.Regex.Escape(name) + @"(?!\p{L})",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)
            ? name
            : null;
    }

    /// <summary>
    /// A2816: the send_text command of the game - the player's name goes with it only when the text says it
    /// (<see cref="SaidPlayerName"/>); otherwise it stays outside the world, as B2535 wants.
    /// </summary>
    public static PlayerCommand SendTextCommand(string inhabitantId, string text, string? typeId, string? playerName) =>
        new(SendText, inhabitantId) { Text = text, TypeId = typeId, PlayerName = SaidPlayerName(text, playerName) };

    /// <summary>The player's name in the game's proper-name form (first letter upper case), or null when it is none.</summary>
    private static string? ProperPlayerName(string? name)
    {
        var word = name?.Trim();
        if (string.IsNullOrEmpty(word))
        {
            return null;
        }

        var proper = char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant();
        return Content.ContentSet.IsProperName(proper) ? proper : null;
    }

    /// <summary>
    /// A2816 (B2535): while an inhabitant has no name for the player, an understood answer may give it one (player_name).
    /// The core checks it like every name of the AI - content guard, the game's proper-name form, not the own name of an
    /// inhabitant (that would confuse) - and keeps the first; later ones are ignored.
    /// </summary>
    private void TakePlayerName(World world, Inhabitant inhabitant, ConversationResponse response, OutcomeChangeOutcome outcome)
    {
        if (inhabitant.PlayerCalled is not null
            || outcome is not (OutcomeChangeOutcome.Reply or OutcomeChangeOutcome.Gesture)
            || response.PlayerName?.Trim() is not { Length: > 0 } name
            || !Content.ContentSet.IsProperName(name)
            || !_guard.Check(name).Allowed
            || _inhabitants.All.Any(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        inhabitant.PlayerCalled = name;
        inhabitant.PlayerNameHeard = false;
        _inhabitants.Report(new WorldEvent(PlayerNamed, world.Tick, inhabitant.Id, null, null) { Text = name });
    }

    /// <summary>
    /// A2816: an inhabitant that knows the player's own name (heard) passes it on with the data's retell actions, like the
    /// voice's words; the hearer then calls the player by it (heard from the teller), also instead of a name of its own.
    /// </summary>
    private void RetellPlayerName(long tick, Inhabitant teller, Inhabitant hearer)
    {
        if (!teller.PlayerNameHeard || teller.PlayerCalled is not { } name || (hearer.PlayerNameHeard && hearer.PlayerCalled == name))
        {
            return;
        }

        hearer.PlayerCalled = name;
        hearer.PlayerNameHeard = true;
        _inhabitants.Report(new WorldEvent(PlayerNameRetold, tick, hearer.Id, null, teller.Id) { Text = name });
    }

    private void NoAnswer(World world, OpenConversation open)
    {
        _open.Remove(open.RequestId);
        if (_settings.RefundOnNoAnswer)
        {
            _player.Refund(Intervention);
        }

        if (Find(open.InhabitantId) is { } inhabitant)
        {
            LearnPlayerName(world, inhabitant, open.PlayerName); // heard, even without an answer
            Change(inhabitant, OutcomeChangeOutcome.No_answer, null);
        }

        // Nothing is said (D1096 #8, PR2/B2644): no fixed sentence in the inhabitant's mouth. The game shows a wordless
        // '…' and a neutral log line ('did not answer'); the event carries no text.
        _inhabitants.Report(new WorldEvent("no_answer", world.Tick, open.InhabitantId, null, null));
    }

    /// <summary>Event: the player's praise reached an inhabitant (A1538).</summary>
    public const string Praised = "praised";

    /// <summary>Event: the inhabitant heard the player's word for a thing it sees (A1617).</summary>
    public const string WordHeard = "word_heard";

    /// <summary>The voice kind of a naming (vocabulary voice_kind).</summary>
    public const string NamingKind = "naming";

    /// <summary>The voice kind of praise (vocabulary voice_kind).</summary>
    public const string PraiseKind = "praise";

    /// <summary>
    /// A1538 (B2678): praise works on the inhabitant - the service only says what the player's text IS; the effect
    /// comes from the data, only when the inhabitant understood (reply or gesture), at most once per the data's
    /// minutes (a calm world: praise is felt, not farmed).
    /// </summary>
    private void Praise(World world, Inhabitant inhabitant, ConversationResponse response, OutcomeChangeOutcome outcome)
    {
        if (_settings.Praise is not { } praise || response.Voice?.Kind != PraiseKind || outcome is not (OutcomeChangeOutcome.Reply or OutcomeChangeOutcome.Gesture))
        {
            return;
        }

        var memory = MemoryOf(inhabitant.Id);
        var every = (long)praise.EveryMinutes * _ticksPerHour / 60;
        if (memory.LastPraiseTick is { } last && world.Tick - last < every)
        {
            return;
        }

        _memories[inhabitant.Id] = memory with { Fear = Math.Clamp(memory.Fear + praise.Fear, 0, 1), LastPraiseTick = world.Tick };
        if (inhabitant.Moods.TryGetValue(praise.Mood, out var mood))
        {
            inhabitant.Moods[praise.Mood] = Math.Clamp(mood + praise.MoodDelta, 0, 1);
        }

        var start = new Relation(_knowledge.RelationshipStart.Affection, _knowledge.RelationshipStart.Trust, _knowledge.RelationshipStart.Respect);
        var r = inhabitant.Relationships.Get(PlayerId, start);
        inhabitant.Relationships.Set(PlayerId, new Relation(
            Math.Clamp(r.Affection + praise.Affection, 0, 1),
            Math.Clamp(r.Trust + praise.Trust, 0, 1),
            Math.Clamp(r.Respect + praise.Respect, 0, 1)));
        _inhabitants.Report(new WorldEvent(Praised, world.Tick, inhabitant.Id, null, null));
    }

    /// <summary>
    /// A1538/A1617 (B2678): a word for a thing - into the memory first (a name proposal by trust comes with A1536).
    /// The core checks again: understood (reply or gesture), the very thing the player pointed at and the inhabitant
    /// still sees, a word the guard allows.
    /// </summary>
    private void TakeNaming(World world, Inhabitant inhabitant, string? pointedAt, ConversationResponse response, OutcomeChangeOutcome outcome)
    {
        if (_settings.Naming is not { } naming || response.Voice is not { Kind: NamingKind, Naming: { } named }
            || outcome is not (OutcomeChangeOutcome.Reply or OutcomeChangeOutcome.Gesture)
            || string.IsNullOrWhiteSpace(named.Word) || !_guard.Check(named.Word).Allowed
            || pointedAt is null || !string.Equals(named.Type, pointedAt, StringComparison.Ordinal)
            || !_decisions.PerceivedTypes(inhabitant).Contains(named.Type, StringComparer.Ordinal))
        {
            return;
        }

        var memory = MemoryOf(inhabitant.Id);
        _memories[inhabitant.Id] = memory with { Understanding = Math.Clamp(memory.Understanding + naming.Understanding, 0, _settings.UnderstandingMax) };
        _inhabitants.Report(new WorldEvent(WordHeard, world.Tick, inhabitant.Id, null, named.Type) { Detail = named.Word.Trim() });
    }

    /// <summary>The voice kind of a tip about a thing (vocabulary voice_kind, A1536).</summary>
    public const string TipKind = "tip";

    /// <summary>Event: an inhabitant took a tip of the voice as a belief (target = type, detail = property|value).</summary>
    public const string VoiceBelieved = "voice_believed";

    /// <summary>The knowledge source of what the voice said (vocabulary knowledge_source, B6 R20).</summary>
    public const string VoiceSource = KnowledgeSources.Voice;

    /// <summary>
    /// A1536 (B6 R20, spec 31 acceptance 15): an inhabitant's own doing tested a tip of the voice - proven, its trust in the
    /// player rises by the data; false, it falls. A tip nobody tries changes nothing. Subscribed by the host.
    /// </summary>
    public void Observe(WorldEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Kind != InhabitantsSystem.VoiceTested || _settings.Tip is not { } rule || Find(e.InhabitantId) is not { } inhabitant)
        {
            return;
        }

        var proven = e.Detail?.EndsWith("/" + InhabitantsSystem.VoiceProven, StringComparison.Ordinal) == true;
        var change = proven ? rule.ProvenTrust ?? 0 : rule.FailedTrust ?? 0;
        if (change == 0)
        {
            return;
        }

        var start = new Relation(_knowledge.RelationshipStart.Affection, _knowledge.RelationshipStart.Trust, _knowledge.RelationshipStart.Respect);
        var r = inhabitant.Relationships.Get(PlayerId, start);
        inhabitant.Relationships.Set(PlayerId, r with { Trust = Math.Clamp(r.Trust + change, 0, 1) });
    }

    /// <summary>Whether an id is a property of the vocabulary (set by the host from the object catalog; null = any).</summary>
    public Func<string, bool>? PropertyKnown { get; set; }

    /// <summary>A1805: whether an id is an action of the vocabulary that exists in the world (not reserved; set by the host; null = any).</summary>
    public Func<string, bool>? ActionKnown { get; set; }

    /// <summary>Voice kind (vocabulary voice_kind): the player suggests something to try (A1805).</summary>
    public const string IdeaKind = "idea";

    /// <summary>Event (A1805): a tip of the voice became an idea (detail = action|thing|target|expected).</summary>
    public const string VoiceIdea = "voice_idea";

    /// <summary>
    /// A1805 (B2830 points 2-5): what the player suggests to try becomes an idea of the inhabitant on the normal way -
    /// nothing is given (B2741). The core checks it as A1797: understood (reply or gesture); the action one of the
    /// world's; the thing (and a second thing, if any) one it sees or knows something about - what is foreign to its
    /// world falls out; the expected property one of the vocabulary. The idea is rooted in the voice and its things;
    /// it starts as strong as a tip is believed (the data's rule over trust, awe and fear) and ripens like every
    /// idea - the inhabitant tries it only then, and how it goes moves its trust (InventionSystem, voice_tested).
    /// A thing only seen is enough to take the idea, but it ripens only once the inhabitant believes something about
    /// each of its things (InventionSystem.RipeIdea, review GW1 #47921): a tip does not replace getting to know them.
    /// </summary>
    private void TakeTipIdea(World world, Inhabitant inhabitant, ConversationResponse response, OutcomeChangeOutcome outcome)
    {
        if (_settings.Tip is not { } rule || response.Voice is not { Kind: IdeaKind, TipIdea: { } tip }
            || outcome is not (OutcomeChangeOutcome.Reply or OutcomeChangeOutcome.Gesture)
            || ActionKnown?.Invoke(tip.Action) == false
            || PropertyKnown?.Invoke(tip.Expected) == false
            || !Familiar(tip.Thing) || (tip.Target is { } other && !Familiar(other)))
        {
            return;
        }

        bool Familiar(string type) =>
            inhabitant.Beliefs.About(type).Any() || _decisions.PerceivedTypes(inhabitant).Contains(type, StringComparer.Ordinal);

        var start = new Relation(_knowledge.RelationshipStart.Affection, _knowledge.RelationshipStart.Trust, _knowledge.RelationshipStart.Respect);
        var relation = inhabitant.Relationships.Get(PlayerId, start);
        var strength = Math.Clamp(rule.Base + (rule.Trust * relation.Trust) + (rule.Awe * relation.Respect) + (rule.Fear * MemoryOf(inhabitant.Id).Fear), 0, rule.Max);
        if (strength <= 0)
        {
            return;
        }

        List<IdeaRoot> roots = [new(IdeaRootKinds.Type, tip.Thing)];
        if (tip.Target is { } second && second != tip.Thing)
        {
            roots.Add(new(IdeaRootKinds.Type, second));
        }

        roots.Add(new(IdeaRootKinds.Voice, PlayerId));

        // Review GW1 #47921: the text goes to the AI (invention, night) - a runtime type by the name the inhabitant
        // knows (TypeLabelOf), never its id; a content type by its id as in every other idea.
        string Named(string type) =>
            _inhabitants.TypeLabelOf(inhabitant, type)?.En
            ?? (type.StartsWith(Inventions.InventionSystem.TypePrefix, StringComparison.Ordinal) ? "made thing" : type);

        var text = tip.Target is { } with
            ? $"What if I {tip.Action} the {Named(tip.Thing)} with the {Named(with)}? It might become {tip.Expected} (the voice said so)."
            : $"What if I {tip.Action} the {Named(tip.Thing)}? It might become {tip.Expected} (the voice said so).";
        var max = _knowledge.Review?.MaxIdeas ?? 8;
        var idea = inhabitant.Ideas.Take(null, text, roots, world.Tick, strength, 0, max);
        _inhabitants.Report(new WorldEvent(VoiceIdea, world.Tick, inhabitant.Id, tip.Action, idea.Id)
        {
            Detail = string.Join('|', tip.Action, tip.Thing, tip.Target ?? string.Empty, tip.Expected),
        });
    }

    /// <summary>
    /// A1536 (B6 R20, B2830): what the player says a thing is like becomes a weak belief with the source voice. The core
    /// checks again (B2462): understood (reply or gesture); a type the inhabitant sees or knows something about (what is
    /// foreign to its world falls out, as A1797); a property of the vocabulary. How sure: the data's rule over its trust,
    /// awe and fear toward the player, never above the data's max; a belief it holds more surely stays. The truth is not
    /// touched - a wrong tip is a wrong belief, and experience corrects it.
    /// </summary>
    private void TakeTip(World world, Inhabitant inhabitant, ConversationResponse response, OutcomeChangeOutcome outcome)
    {
        if (_settings.Tip is not { } rule || response.Voice is not { Kind: TipKind, Tip: { } tip }
            || outcome is not (OutcomeChangeOutcome.Reply or OutcomeChangeOutcome.Gesture)
            || PropertyKnown?.Invoke(tip.Property) == false
            || !(inhabitant.Beliefs.About(tip.Type).Any() || _decisions.PerceivedTypes(inhabitant).Contains(tip.Type, StringComparer.Ordinal)))
        {
            return;
        }

        var start = new Relation(_knowledge.RelationshipStart.Affection, _knowledge.RelationshipStart.Trust, _knowledge.RelationshipStart.Respect);
        var relation = inhabitant.Relationships.Get(PlayerId, start);
        var fear = MemoryOf(inhabitant.Id).Fear;
        var confidence = Math.Clamp(rule.Base + (rule.Trust * relation.Trust) + (rule.Awe * relation.Respect) + (rule.Fear * fear), 0, rule.Max);
        if (confidence <= 0 || (inhabitant.Beliefs.TryGet(tip.Type, tip.Property, out var held) && held.Confidence >= confidence))
        {
            return;
        }

        inhabitant.Beliefs.Set(tip.Type, tip.Property, tip.Value, confidence, VoiceSource, PlayerId, world.Tick);
        _inhabitants.Report(new WorldEvent(VoiceBelieved, world.Tick, inhabitant.Id, null, tip.Type) { Detail = tip.Property + "|" + (tip.Value ? "true" : "false") });
    }

    /// <summary>Applies the data's changes for an outcome (never numbers from the answer, B2462).</summary>
    private void Change(Inhabitant inhabitant, OutcomeChangeOutcome outcome, ConversationLineState? line)
    {
        var rule = _settings.Outcomes.Single(o => o.Outcome == outcome);
        var memory = MemoryOf(inhabitant.Id);
        memory = memory with
        {
            Understanding = Math.Clamp(memory.Understanding + rule.Understanding, 0, _settings.UnderstandingMax),
            Fear = Math.Clamp(memory.Fear + rule.Fear, 0, 1),
        };
        _memories[inhabitant.Id] = line is null ? memory : Remember(inhabitant.Id, memory, line);
        if (rule.Affection != 0 || rule.Trust != 0 || rule.Respect != 0)
        {
            var start = new Relation(_knowledge.RelationshipStart.Affection, _knowledge.RelationshipStart.Trust, _knowledge.RelationshipStart.Respect);
            var r = inhabitant.Relationships.Get(PlayerId, start);
            inhabitant.Relationships.Set(PlayerId, new Relation(
                Math.Clamp(r.Affection + rule.Affection, 0, 1),
                Math.Clamp(r.Trust + rule.Trust, 0, 1),
                Math.Clamp(r.Respect + rule.Respect, 0, 1)));
        }
    }

    private Inhabitant? Find(string inhabitantId) => _inhabitants.All.FirstOrDefault(i => i.Id == inhabitantId);

    /// <summary>Adds a log entry and keeps the log within the data's bound (entries of waiting sentences stay).</summary>
    private void Append(ConversationLogEntry entry)
    {
        _log.Add(entry);
        var excess = _log.Count - _settings.LogMaxEntries;
        for (var i = 0; excess > 0 && i < _log.Count;)
        {
            if (_open.ContainsKey(_log[i].RequestId))
            {
                i++;
                continue;
            }

            _log.RemoveAt(i);
            excess--;
        }
    }

    private ConversationMemory Remember(string inhabitantId, ConversationMemory memory, ConversationLineState line)
    {
        if (_settings.HistoryLinesMax is > 0 and var most)
        {
            if (!_history.TryGetValue(inhabitantId, out var history))
            {
                _history[inhabitantId] = history = [];
            }

            history.Add(line);
            if (history.Count > most)
            {
                history.RemoveRange(0, history.Count - most);
            }
        }

        var lines = memory.Lines.Append(line).TakeLast(_settings.RecentLinesMax).ToList();
        return memory with { Lines = lines };
    }
}

/// <summary>
/// Stand-in for the AI service in tests and offline runs: answers at the next tick, deterministically from
/// the request (seed and understanding): little understanding gives gestures or not understood, more gives
/// a short reply in the player's language.
/// </summary>
public sealed class MockConversationPort : IConversationPort
{
    private readonly Queue<PortMessage> _ready = new();

    /// <inheritdoc/>
    public void Send(string requestId, string requestJson)
    {
        var request = ContractSerializer.Deserialize<ConversationRequest>(requestJson);
        var roll = (request.Seed % 100) / 100.0;
        var understanding = request.Speaker.Understanding;
        var outcome = roll > understanding + 0.6 ? ConversationResponseOutcome.Not_understood
            : understanding < 0.3 ? ConversationResponseOutcome.Gesture
            : ConversationResponseOutcome.Reply;
        var reply = outcome == ConversationResponseOutcome.Reply
            ? new GeneratedText { Locale = request.DisplayLocale, Text = request.DisplayLocale == Locale.De ? "Hm, ja." : "Hm, yes." }
            : null;
        var response = new ConversationResponse
        {
            ContractVersion = request.ContractVersion,
            RequestId = request.RequestId,
            Tick = request.Tick,
            Outcome = outcome,
            Reply = reply,
            Expression = outcome == ConversationResponseOutcome.Gesture ? "wave" : null,
            Rationale = "mock",
            Meta = new ResponseMeta { Source = ResponseMetaSource.Mock, Model = "mock", LatencyMs = 0, Attempts = 1 },
        };
        _ready.Enqueue(new PortMessage(requestId, ContractSerializer.Serialize(response), IsError: false));
    }

    /// <inheritdoc/>
    public IReadOnlyList<PortMessage> Receive(long tick)
    {
        var messages = _ready.ToList();
        _ready.Clear();
        return messages;
    }
}

/// <summary>Replays answers and errors from a conversation log at their logged ticks (deterministic replay).</summary>
public sealed class ReplayConversationPort(IEnumerable<ConversationLogEntry> log) : IConversationPort
{
    private readonly List<ConversationLogEntry> _answers = [.. log.Where(e => e.Kind != ConversationLogKind.Request)];

    /// <inheritdoc/>
    public void Send(string requestId, string requestJson)
    {
    }

    /// <inheritdoc/>
    public IReadOnlyList<PortMessage> Receive(long tick) =>
        [.. _answers.Where(e => e.Tick == tick).Select(e => new PortMessage(e.RequestId, e.Json, e.Kind == ConversationLogKind.Error))];
}
