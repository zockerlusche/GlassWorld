using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.Ui;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation.Inhabitants;

namespace GlassWorld.Presentation.Tests;

/// <summary>Game screen decisions without Godot (B6 R5, R7, R12, R15).</summary>
public sealed class ScreenModelTests
{
    private const string Unnamed = "Bewohner {number}";

    private static readonly Contracts.WorldTimeSettings Time =
        ContractSerializer.Deserialize<Contracts.WorldTimeSettings>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "world", "time.json")));

    [Fact]
    public void TimeChoicesComeFromTheData()
    {
        var choices = ScreenModel.TimeChoices(Time);
        Assert.Equal(0, choices[0].Speed);
        Assert.Equal(1, choices[1].Speed);
        Assert.Equal(Time.FastForwardFactors.Order().Select(f => (double)f), choices.Skip(2).Select(c => c.Speed));
        Assert.All(choices.Skip(2), c => Assert.Equal("ui.time.fast", c.TooltipKey));
        Assert.All(choices, c => Assert.DoesNotContain(c.Symbol, char.IsLetter));
    }

    /// <summary>B2-6 R31: one key action per time choice; the pause key toggles.</summary>
    [Fact]
    public void TimeKeysFollowTheChoicesAndThePauseKeyToggles()
    {
        var actions = Enumerable.Range(0, ScreenModel.TimeChoices(Time).Count).Select(ScreenModel.TimeAction).ToList();
        Assert.Equal(["gw_time_pause", "gw_time_normal", "gw_time_fast_1", "gw_time_fast_2"], actions.Take(4));
        Assert.Equal(actions.Count, actions.Distinct().Count());

        Assert.Equal(0, ScreenModel.TimeKeyTarget(key: 0, current: 3, beforePause: 1));
        Assert.Equal(3, ScreenModel.TimeKeyTarget(key: 0, current: 0, beforePause: 3));
        Assert.Equal(1, ScreenModel.TimeKeyTarget(key: 0, current: 0, beforePause: 0));
        Assert.Equal(2, ScreenModel.TimeKeyTarget(key: 2, current: 0, beforePause: 3));
    }

    [Fact]
    public void OnlyNewQuestionsBecomeHintsInOneGroup()
    {
        var rows = new[] { new InhabitantRow("inh-000002", 2, 80, false, null, 1) };
        var events = new[]
        {
            new WorldEvent("question_opened", 5, "inh-000002", null, "q-1"),
            new WorldEvent("question_answered", 6, "inh-000002", null, "q-1"),
            new WorldEvent(InhabitantsSystem.ActionStarted, 6, "inh-000002", "eat", null),
        };
        var hint = Assert.Single(ScreenModel.Hints(events, rows, Unnamed));
        Assert.Equal("msg.hint.question", hint.TextKey);
        Assert.Equal("msg.hint.question|inh-000002", hint.Group);
        Assert.Equal("msg.hint.questions_many", hint.ManyKey);
        Assert.Equal("2", hint.Args["number"]);
    }

    [Fact]
    public void AKnockNamesWhoKnocksOnceAndLeadsThere()
    {
        // A1714 (D1112 #7): a knock had only a sound - now a hint names who knocks and has the look button; a call for
        // help in the same batch already names the inhabitant, so no second hint.
        var rows = new[] { new InhabitantRow("inh-000002", 2, 80, false, null, 0, Name: "Elin"), new InhabitantRow("inh-000003", 3, 80, false, null, 0, Name: "Lino") };
        var knock = new WorldEvent(Simulation.Player.MailboxSystem.MailArrived, 7, "inh-000002", null, "m-000001") { Detail = Simulation.Player.MailboxSystem.KnockKind };
        var hint = Assert.Single(ScreenModel.Hints([knock], rows, Unnamed));
        Assert.Equal((ScreenModel.KnockHint, "Elin", "inh-000002"), (hint.TextKey, hint.Args["name"], hint.LookAt));

        var call = new WorldEvent(Simulation.Player.PlayerSystem.HelpNeeded, 7, "inh-000002", null, null) { Detail = "thirst" };
        Assert.Equal(["msg.hint.help_needed"], ScreenModel.Hints([call, knock], rows, Unnamed).Select(h => h.TextKey));

        var other = new WorldEvent(Simulation.Player.MailboxSystem.MailArrived, 7, "inh-000003", null, "m-000002") { Detail = "complaint" };
        Assert.Empty(ScreenModel.Hints([other], rows, Unnamed)); // only knocks
    }

    [Theory]
    [InlineData("Toma", "Toma")]
    [InlineData(null, "Bewohner 2")]
    [InlineData("  ", "Bewohner 2")]
    public void TheScreenShowsTheOwnNameAndTheNumberOnlyWithoutOne(string? name, string expected)
    {
        // W1698: the list, card, logs and hints show the real name; "Inhabitant N" is the fallback only.
        var row = new InhabitantRow("inh-000002", 2, 80, false, null, 1, Name: name);
        Assert.Equal(expected, ScreenModel.DisplayName(row, Unnamed));
        var hint = Assert.Single(ScreenModel.Hints([new WorldEvent("question_opened", 5, "inh-000002", null, "q-1")], [row], Unnamed));
        Assert.Equal(expected, hint.Args["name"]);
    }

    [Fact]
    public void AQuestionHintHoldsOnlyWhileItsInhabitantHasAnOpenQuestion()
    {
        // D705 A4: the hint said "wonders about something" while the window said nobody does.
        var open = new InhabitantRow("inh-000002", 2, 80, false, null, 1);
        var settled = open with { OpenQuestions = 0 };
        var opened = new[] { new WorldEvent("question_opened", 5, "inh-000002", null, "q-1") };
        var hint = Assert.Single(ScreenModel.Hints(opened, [open], Unnamed));
        Assert.False(ScreenModel.IsSettledQuestionHint(hint, [open]));
        Assert.True(ScreenModel.IsSettledQuestionHint(hint, [settled]));
        Assert.True(ScreenModel.IsSettledQuestionHint(hint, []));
        Assert.False(ScreenModel.IsSettledQuestionHint(new GlassWorld.Presentation.Ui.ToastMessage("msg.hint.autosaved", new Dictionary<string, string>(), null), [settled]));

        // A question that is settled when its events arrive raises no hint at all.
        Assert.Empty(ScreenModel.Hints(opened, [settled], Unnamed));

        // Nor does it count towards "several" while another question of the same inhabitant is open:
        // 30 opened and settled within one frame and one still open give one hint, not 31.
        string? Subject(string id) => id == "q-open" ? "unknown_object:flint" : null;
        var many = Enumerable.Range(0, 30).Select(i => new WorldEvent("question_opened", 5, "inh-000002", null, "q-" + i))
            .Append(new WorldEvent("question_opened", 6, "inh-000002", null, "q-open")).ToList();
        Assert.Single(ScreenModel.Hints(many, [open], Unnamed, Subject, new HashSet<string>(StringComparer.Ordinal)));
    }

    [Fact]
    public void TheSameQuestionIsHintedOnceAndLeadsToTheInhabitant()
    {
        var rows = new[] { new InhabitantRow("inh-000002", 2, 80, false, null, 1) };
        var hinted = new HashSet<string>(StringComparer.Ordinal);
        string? Subject(string id) => "noticed_player:player";
        var first = Assert.Single(ScreenModel.Hints([new WorldEvent("question_opened", 5, "inh-000002", null, "q-1")], rows, Unnamed, Subject, hinted));
        Assert.Equal("inh-000002", first.LookAt);
        Assert.Empty(ScreenModel.Hints([new WorldEvent("question_opened", 9, "inh-000002", null, "q-2")], rows, Unnamed, Subject, hinted));
    }

    /// <summary>An expired queued answer (F5275) belongs to a question already answered: no question hint.</summary>
    [Fact]
    public void AnExpiredAnswerIsNoQuestion()
    {
        var rows = new[] { new InhabitantRow("inh-000002", 2, 80, false, null, 0) };
        var events = new[] { new WorldEvent(InhabitantsSystem.AnswerExpired, 7, "inh-000002", "sleep", null) { Detail = InhabitantsSystem.NeedNeglected } };
        Assert.Empty(ScreenModel.Hints(events, rows, Unnamed));
    }

    [Fact]
    public void NoAnswerToTalkingGivesOneCalmHint()
    {
        // B6 R16: the service is off or too slow; several unanswered sentences bundle into one hint.
        var rows = new[] { new InhabitantRow("inh-000001", 1, 80, false, null, 0) };
        var events = new[] { new WorldEvent("no_answer", 9, "inh-000001", null, null), new WorldEvent("no_answer", 9, "inh-000002", null, null) };
        var hint = Assert.Single(ScreenModel.Hints(events, rows, Unnamed));
        Assert.Equal("msg.hint.no_answer", hint.TextKey);
    }

    [Fact]
    public void ATextTheAICheckRefusedGivesTheSameCalmHintAsThePrefilter()
    {
        // A3137 (B6 R13): the service's AI check refused the player's text - no new sentence, the prefilter's own.
        var rows = new[] { new InhabitantRow("inh-000001", 1, 80, false, null, 0) };
        var events = new[] { new WorldEvent(Simulation.Player.ConversationSystem.TextRefused, 9, "inh-000001", null, null) { Detail = "violence" } };
        var hint = Assert.Single(ScreenModel.Hints(events, rows, Unnamed));
        Assert.Equal(Simulation.Player.ConversationSystem.ReasonRefused, hint.TextKey);
        Assert.Equal(LogModel.NoteHint, ScreenModel.LogCategory(hint)); // GW3 #52647: a note in the log, no question
    }

    [Fact]
    public void AHintGoesIntoTheLogUnderItsCategory()
    {
        var empty = new Dictionary<string, string>();
        Assert.Equal(LogModel.HelpHint, ScreenModel.LogCategory(new ToastMessage("msg.hint.help", empty, "help")));
        Assert.Equal(LogModel.NoteHint, ScreenModel.LogCategory(new ToastMessage(Simulation.Player.ConversationSystem.ReasonRefused, empty, "text_refused")));
        Assert.Equal(LogModel.QuestionHint, ScreenModel.LogCategory(new ToastMessage("msg.hint.question", empty, "question")));
        Assert.Equal(LogModel.QuestionHint, ScreenModel.LogCategory(new ToastMessage("msg.hint.question", empty, null)));
    }

    [Fact]
    public void ACallForHelpBecomesAHintNamingTheNeed()
    {
        var rows = new[] { new InhabitantRow("inh-000003", 3, 80, false, null, 0) };
        var events = new[] { new WorldEvent(Simulation.Player.PlayerSystem.HelpNeeded, 9, "inh-000003", null, null) { Detail = "thirst" } };
        var hint = Assert.Single(ScreenModel.Hints(events, rows, Unnamed));
        Assert.Equal("msg.hint.help_needed", hint.TextKey);
        Assert.Equal("vocab.need.thirst", hint.Args["need"]);
        Assert.Equal("3", hint.Args["number"]);

        // Without an own name the hint reads "Bewohner 3 ...", the filled unnamed text, never a bare "3" (one rule).
        Assert.Equal("Bewohner 3", hint.Args["name"]);
        Assert.Equal("Bewohner 3 findet nichts gegen Durst.", Ui.TextFill.Fill("{name} findet nichts gegen Durst.", hint.Args));
    }

    [Fact]
    public void PickTakesTheNearestFigureWithinTheRadius()
    {
        var figures = new[] { ("a", 100.0, 100.0), ("b", 130.0, 100.0), ("c", 400.0, 400.0) };
        Assert.Equal("b", ScreenModel.Pick(figures, 125, 100, 48));
        Assert.Null(ScreenModel.Pick(figures, 250, 250, 48));
    }

    [Theory]
    [InlineData(1920, 1400, 500, 16, 1400)]
    [InlineData(960, 500, 480, 16, 960)]
    [InlineData(960, 512, 480, 16, 512)]
    public void CardStaysLeftOfThePanelsOrBecomesForeground(double area, double free, double card, double margin, double expected)
        => Assert.Equal(expected, ScreenModel.CardRoom(area, free, card, margin));

    [Theory]
    [InlineData(0, "")]
    [InlineData(1, "?")]
    [InlineData(2, "?")]
    [InlineData(7, "?")]
    public void OneQuestionMarkWhateverHowMany(int open, string expected) => Assert.Equal(expected, ScreenModel.QuestionMarks(open)); // A1788: one sign, one meaning
}
