using System.Globalization;
using GlassWorld.Contracts;
using GlassWorld.Presentation.Ui;
using GlassWorld.Simulation.Inhabitants;

namespace GlassWorld.Presentation.World;

/// <summary>A choice of the time control (B6 R5): a compact, language-neutral symbol plus a tooltip key.</summary>
/// <param name="Symbol">What the button shows (no letters, e.g. <c>||</c>, <c>&gt;</c>, <c>&gt;&gt; ×4</c>).</param>
/// <param name="TooltipKey">Text key of the tooltip (D366 section 6: symbol buttons always have one).</param>
/// <param name="Args">Placeholder values for the tooltip (e.g. the factor).</param>
/// <param name="Speed">Speed factor for the world: 0 = pause, 1 = normal.</param>
public sealed record TimeChoice(string Symbol, string TooltipKey, IReadOnlyDictionary<string, string> Args, double Speed);

/// <summary>
/// Decisions of the game screen that need no Godot (ADR-0008): time control choices from the world
/// time data, the neutral name of an inhabitant, which events become calm hints, and which figure a
/// click selects.
/// </summary>
public static class ScreenModel
{
    /// <summary>Pause, normal and the fast-forward factors of content/world/time.json, in this order.</summary>
    public static IReadOnlyList<TimeChoice> TimeChoices(WorldTimeSettings time)
    {
        ArgumentNullException.ThrowIfNull(time);
        var none = new Dictionary<string, string>();
        return
        [
            new("||", "ui.time.pause", none, 0),
            new(">", "ui.time.normal", none, 1),
            .. time.FastForwardFactors.Order().Select(f => new TimeChoice(
                ">> ×" + f.ToString(CultureInfo.InvariantCulture),
                "ui.time.fast",
                new Dictionary<string, string> { ["factor"] = f.ToString(CultureInfo.InvariantCulture) },
                f)),
        ];
    }

    /// <summary>
    /// InputMap action of the time choice at a position of <see cref="TimeChoices"/> (B2-6 R31): pause,
    /// normal, then one action per fast-forward factor of the data (<c>gw_time_fast_1</c> is the slowest).
    /// </summary>
    public static string TimeAction(int index) => index switch
    {
        0 => "gw_time_pause",
        1 => "gw_time_normal",
        _ => "gw_time_fast_" + (index - 1).ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>
    /// The time choice a time key leads to: the key's own choice, except that the pause key pressed while
    /// paused goes back to the choice before the pause (the pause key toggles).
    /// </summary>
    /// <param name="key">Position of the pressed key's choice (0 = pause).</param>
    /// <param name="current">Position of the choice that is on.</param>
    /// <param name="beforePause">Position of the last choice that was not the pause.</param>
    public static int TimeKeyTarget(int key, int current, int beforePause) =>
        key == 0 && current == 0 ? Math.Max(1, beforePause) : key;

    /// <summary>
    /// Placeholder values for texts about an inhabitant: <c>number</c> and <c>name</c>, the name the screen
    /// shows (<see cref="DisplayName"/>, the one rule, W1698).
    /// </summary>
    /// <param name="row">The inhabitant.</param>
    /// <param name="unnamedText">The translated text of <c>ui.inhabitant.unnamed</c>.</param>
    public static IReadOnlyDictionary<string, string> NameArgs(InhabitantRow row, string unnamedText) =>
        new Dictionary<string, string> { ["number"] = Number(row), ["name"] = DisplayName(row, unnamedText) };

    /// <summary>
    /// The name the screen shows for an inhabitant (W1698): its own name, or "Inhabitant N" from the
    /// <c>ui.inhabitant.unnamed</c> text only while it has none (cannot happen after #171, saves get names on load).
    /// </summary>
    /// <param name="row">The inhabitant.</param>
    /// <param name="unnamedText">The translated text of <c>ui.inhabitant.unnamed</c>.</param>
    public static string DisplayName(InhabitantRow row, string unnamedText)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(unnamedText);
        return string.IsNullOrWhiteSpace(row.Name)
            ? TextFill.Fill(unnamedText, new Dictionary<string, string> { ["number"] = Number(row) })
            : row.Name;
    }

    private static string Number(InhabitantRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Number.ToString(CultureInfo.InvariantCulture);
    }

    private const string QuestionHint = "msg.hint.question";

    /// <summary>
    /// True for a question hint whose inhabitant has no open question any more: the hint said "wonders about
    /// something" while the window said nobody does (D705 A4).
    /// </summary>
    public static bool IsSettledQuestionHint(ToastMessage message, IReadOnlyList<InhabitantRow> rows)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(rows);
        return message.TextKey == QuestionHint && message.LookAt is { } id && rows.FirstOrDefault(r => r.Id == id) is not { OpenQuestions: > 0 };
    }

    /// <summary>Text key of the hint that names who knocks at the glass (A1714).</summary>
    public const string KnockHint = "msg.hint.knock";

    /// <summary>
    /// Calm hints for new events (D366 section 9): an inhabitant has a new open question (B2487: that,
    /// not what). Hints of this kind form one group, so many questions bundle.
    /// </summary>
    /// <param name="events">New events.</param>
    /// <param name="rows">The inhabitants.</param>
    /// <param name="unnamedText">The translated text of <c>ui.inhabitant.unnamed</c>, for <see cref="NameArgs"/>.</param>
    /// <param name="questionSubject">What a question (by id) is about, so the same question is hinted only once (W1696: "13x"); null: every question.</param>
    /// <param name="hinted">Questions hinted already (inhabitant and subject), kept by the caller.</param>
    public static IEnumerable<ToastMessage> Hints(IEnumerable<WorldEvent> events, IReadOnlyList<InhabitantRow> rows, string unnamedText, Func<string, string?>? questionSubject = null, ISet<string>? hinted = null)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(unnamedText);
        foreach (var e in events.Where(e => e.Kind == Simulation.Player.PlayerSystem.HelpNeeded))
        {
            var row = rows.FirstOrDefault(r => r.Id == e.InhabitantId);
            if (row is not null && e.Detail is not null)
            {
                yield return new ToastMessage("msg.hint.help_needed", new Dictionary<string, string>(NameArgs(row, unnamedText)) { ["need"] = VocabKeys.Need(e.Detail) }, "help", row.Id);
            }
        }

        foreach (var e in events.Where(e => e.Kind == "question_opened"))
        {
            var row = rows.FirstOrDefault(r => r.Id == e.InhabitantId);
            var subject = e.TargetId is { } id ? questionSubject?.Invoke(id) : null;
            // A question that is over when its event arrives (several ticks in one frame) raises no hint and
            // does not count towards "several": the lookup knows only open questions (review GW1 #220).
            var over = questionSubject is not null && e.TargetId is not null && subject is null;
            if (row is not null && !over && row.OpenQuestions > 0 && (subject is null || hinted is null || hinted.Add(row.Id + "|" + subject)))
            {
                // A hint leads to the inhabitant (W1695: hints were not clickable). One hint per inhabitant:
                // several questions read "wonders about several things", not a growing count (D705 A4), and a
                // question already settled when the events arrive raises none.
                yield return new ToastMessage(QuestionHint, NameArgs(row, unnamedText), QuestionHint + "|" + row.Id, row.Id, "msg.hint.questions_many");
            }
        }

        // A1714 (D1112 #7): a knock names who knocks and leads there - a builder's knock, or one held while the sender
        // slept, had only a sound. A call for help in the same batch already named the inhabitant (no second hint).
        var called = events.Where(e => e.Kind == Simulation.Player.PlayerSystem.HelpNeeded).Select(e => e.InhabitantId).ToHashSet(StringComparer.Ordinal);
        foreach (var e in events.Where(e => e.Kind == Simulation.Player.MailboxSystem.MailArrived && e.Detail == Simulation.Player.MailboxSystem.KnockKind))
        {
            if (!called.Contains(e.InhabitantId) && rows.FirstOrDefault(r => r.Id == e.InhabitantId) is { } row)
            {
                yield return new ToastMessage(KnockHint, NameArgs(row, unnamedText), KnockHint + "|" + row.Id, row.Id);
            }
        }

        // Talking without an answer (service off or too slow, R16): one calm hint, the favour is back.
        if (events.Any(e => e.Kind == "no_answer"))
        {
            yield return new ToastMessage("msg.hint.no_answer", new Dictionary<string, string>(), "no_answer");
        }

        // The AI check refused the player's text (A3137, B6 R13): the same calm hint as the prefilter's refusal.
        if (events.Any(e => e.Kind == Simulation.Player.ConversationSystem.TextRefused))
        {
            yield return new ToastMessage(Simulation.Player.ConversationSystem.ReasonRefused, new Dictionary<string, string>(), "text_refused");
        }
    }

    /// <summary>
    /// The log category of a hint from <see cref="Hints"/> (A1684): a call for help is help, the calm hint of a refused
    /// text a note - it stands where the player's line was (A3137, GWTL #52620, GW3 #52647) - and every other a question.
    /// </summary>
    public static string LogCategory(ToastMessage hint)
    {
        ArgumentNullException.ThrowIfNull(hint);
        return hint.Group switch
        {
            "help" => LogModel.HelpHint,
            "text_refused" => LogModel.NoteHint,
            _ => LogModel.QuestionHint,
        };
    }

    /// <summary>The figure nearest to a click within the pick radius, or null (screen positions in logical px).</summary>
    public static string? Pick(IEnumerable<(string Id, double X, double Y)> figures, double clickX, double clickY, double radius)
    {
        ArgumentNullException.ThrowIfNull(figures);
        return figures
            .Select(f => (f.Id, Distance: Math.Sqrt(((f.X - clickX) * (f.X - clickX)) + ((f.Y - clickY) * (f.Y - clickY)))))
            .Where(f => f.Distance <= radius)
            .OrderBy(f => f.Distance)
            .ThenBy(f => f.Id, StringComparer.Ordinal)
            .Select(f => f.Id)
            .FirstOrDefault();
    }

    /// <summary>
    /// Width of the screen part the inhabitant card is centred in: everything left of the side bar and
    /// its open panel (<paramref name="freeRightEdge"/>). If the card does not fit there with its safe
    /// margins, it becomes a foreground window over the whole width (deliberately over the panel).
    /// </summary>
    public static double CardRoom(double areaWidth, double freeRightEdge, double cardMinWidth, double safeMargin)
        => freeRightEdge - (2 * safeMargin) >= cardMinWidth ? freeRightEdge : areaWidth;

    /// <summary>Question marks over a head: one per open question, at most three (B2487: several at once).</summary>
    public static string QuestionMarks(int openQuestions) => openQuestions > 0 ? "?" : string.Empty;

    /// <summary>
    /// Whether the question mark shows over a head: only with a puzzling question, never over a figure lying asleep (GW5 #510),
    /// and not while an ouch bubble that hides it stands there (A3123, look/pain.json).
    /// </summary>
    public static bool QuestionMarkShown(int puzzlingQuestions, bool lies, bool ouchHidesIt) =>
        puzzlingQuestions > 0 && !lies && !ouchHidesIt;
}
