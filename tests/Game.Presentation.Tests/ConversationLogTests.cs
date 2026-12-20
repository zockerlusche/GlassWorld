using GlassWorld.Presentation.World;
using GlassWorld.Simulation.Inhabitants;

namespace GlassWorld.Presentation.Tests;

public sealed class ConversationLogTests
{
    private static WorldEvent Event(string kind, string who, string? text, long tick = 1) => new(kind, tick, who, null, null) { Text = text };

    [Fact]
    public void KeepsThoughtsSentencesAndThePlayerNewestFirst()
    {
        var log = new ConversationLog(10);
        log.Add([Event("conversation_started", "i-1", "Hallo"), Event("said", "i-1", "Hallo du"), Event("thought", "i-2", "Wasser"), Event("moved", "i-2", null)]);
        var lines = log.Newest();
        Assert.Equal([LogLineKind.Thought, LogLineKind.Said, LogLineKind.Player], lines.Select(l => l.Kind));
        Assert.Equal("i-2", lines[0].InhabitantId);
    }

    [Fact]
    public void ATextTheAICheckRefusedIsTakenOutOfTheLog()
    {
        // A3137 (GW1 #52617): like the prefilter's refusal, a refused text is never shown - only that line goes.
        var log = new ConversationLog(10);
        log.Add([Event("conversation_started", "i-1", "Hallo", 1), Event("said", "i-1", "Hallo du", 2), Event("conversation_started", "i-2", "Hallo", 3)]);
        log.Add([Event("conversation_started", "i-1", "Ein abgelehnter Satz", 4)]);
        var version = log.Version;

        log.Add([Event(GlassWorld.Simulation.Player.ConversationSystem.TextRefused, "i-1", null, 5)]);

        Assert.True(log.Version > version);
        Assert.DoesNotContain(log.Newest(), l => l.Text == "Ein abgelehnter Satz");
        Assert.Equal(3, log.Newest().Count); // the earlier lines and the other inhabitant's stay
        Assert.Contains(log.Newest(), l => l.InhabitantId == "i-2" && l.Kind == LogLineKind.Player);
        Assert.Contains(log.Newest(), l => l.InhabitantId == "i-1" && l.Text == "Hallo");
    }

    [Fact]
    public void ASentenceSaidAgainAndThenRefusedCountsDownByOne()
    {
        // GW3 #52625: the same sentence twice is one line with a count - the refusal takes one back, not the line.
        var log = new ConversationLog(10);
        log.Add([Event("conversation_started", "i-1", "Noch mal", 1), Event("conversation_started", "i-1", "Noch mal", 2)]);
        Assert.Equal(2, Assert.Single(log.Newest()).Count);

        log.Add([Event(GlassWorld.Simulation.Player.ConversationSystem.TextRefused, "i-1", null, 3)]);
        Assert.Equal(1, Assert.Single(log.Newest()).Count);

        log.Add([Event(GlassWorld.Simulation.Player.ConversationSystem.TextRefused, "i-1", null, 4)]);
        Assert.Empty(log.Newest());

        log.Add([Event(GlassWorld.Simulation.Player.ConversationSystem.TextRefused, "i-1", null, 5)]);
        Assert.Empty(log.Newest()); // nothing left to take back: nothing happens
    }

    [Fact]
    public void TheSameLineAgainCountsUpAndMovesToTheTop()
    {
        var log = new ConversationLog(10);
        log.Add([Event("thought", "i-1", "Ich gehe zum Menschen", 1), Event("thought", "i-2", "Wasser", 2), Event("thought", "i-1", "Ich gehe zum Menschen", 3)]);
        var lines = log.Newest();
        Assert.Equal(2, lines.Count);
        Assert.Equal(("i-1", 2, 3L), (lines[0].InhabitantId, lines[0].Count, lines[0].Tick));
    }

    [Fact]
    public void AKnockAtTheGlassIsALineOfItsOwn()
    {
        // B8 R17 (B2608): "Hano klopft an die Scheibe" in the log; other mail is no line.
        var log = new ConversationLog(10);
        log.Add([
            new WorldEvent(Simulation.Player.MailboxSystem.MailArrived, 4, "i-1", null, "mail-1") { Detail = Simulation.Player.MailboxSystem.KnockKind },
            new WorldEvent(Simulation.Player.MailboxSystem.MailArrived, 4, "i-2", null, "mail-2") { Detail = "gift" },
        ]);

        var line = Assert.Single(log.Newest());
        Assert.Equal(("i-1", LogLineKind.Knock, string.Empty), (line.InhabitantId, line.Kind, line.Text));
    }

    [Fact]
    public void ABuiltThingIsALineThatKnowsTheThing()
    {
        // A1715 (D1112 #6): "Elin built a basket" in the log, with the thing's object id to take the camera there.
        var log = new ConversationLog(10);
        log.Add([
            new WorldEvent(Simulation.Inventions.InventionSystem.Built, 9, "i-1", null, "obj-001348"),
            new WorldEvent(Simulation.Inventions.InventionSystem.Built, 9, "i-2", null, null),
        ]);

        var line = Assert.Single(log.Newest());
        Assert.Equal(("i-1", LogLineKind.Built, "obj-001348"), (line.InhabitantId, line.Kind, line.Text));
    }

    [Fact]
    public void KeepsOnlyTheNewestLines()
    {
        var log = new ConversationLog(2);
        log.Add([Event("thought", "i-1", "a"), Event("thought", "i-1", "b"), Event("thought", "i-1", "c")]);
        Assert.Equal(["c", "b"], log.Newest().Select(l => l.Text));
    }

    [Fact]
    public void EmptyTextsAreNoLines()
    {
        var log = new ConversationLog(5);
        log.Add([Event("thought", "i-1", ""), Event("said", "i-1", null), Event("not_understood", "i-1", null)]);
        Assert.Equal([LogLineKind.NotUnderstood], log.Newest().Select(l => l.Kind));
    }

    [Fact]
    public void NoAnswerIsALineWithoutTheKeyAsWords()
    {
        var log = new ConversationLog(5);
        log.Add([Event("no_answer", "i-1", "msg.converse.no_answer")]);
        var line = Assert.Single(log.Newest());
        Assert.Equal((LogLineKind.NoAnswer, string.Empty), (line.Kind, line.Text));
    }

    [Fact]
    public void ADeclineWithoutWordsIsALineOfWhatWasSeen()
    {
        // TL #21712: no fixed sentence in the inhabitant's mouth; the log says it declined without a word.
        var log = new ConversationLog(5);
        log.Add([Event("declined", "i-1", null), Event("declined", "i-2", "Nein, danke.")]);
        var lines = log.Newest();
        Assert.Equal([(LogLineKind.Said, "Nein, danke."), (LogLineKind.Declined, string.Empty)], lines.Select(l => (l.Kind, l.Text)));
    }

    [Fact]
    public void NotUnderstoodKeepsItsTextWhenTheCoreSendsOne()
    {
        var log = new ConversationLog(5);
        log.Add([Event("not_understood", "i-1", "Was meinst du?")]);
        Assert.Equal("Was meinst du?", Assert.Single(log.Newest()).Text);
    }

    [Fact]
    public void AThoughtWithASpokenActionIsSaidAloud()
    {
        // A1510 (W1728): introducing, talking, warning, showing and teaching are said to the other one - "sagt", not "denkt".
        var log = new ConversationLog(5, new HashSet<string>(["warn"], StringComparer.Ordinal));
        log.Add([
            new WorldEvent("thought", 1, "inh-000001", "warn", "inh-000002") { Text = "Pass auf, die Beere!" },
            new WorldEvent("thought", 2, "inh-000001", "inspect", "obj-000001") { Text = "Hm, komisch." },
        ]);

        var lines = log.Newest();
        Assert.Equal(LogLineKind.Thought, lines[0].Kind);
        Assert.Equal(LogLineKind.Said, lines[1].Kind);
    }
}
