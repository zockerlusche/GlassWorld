using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Player;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3137 PR2 (B6 R13, GWTL #52263 b, #52571): the service's AI check refused the player's text (outcome refused). As
/// with the prefilter's refusal: no favour lost, the line forgotten, nothing changes; a calm event with the category.
/// </summary>
public sealed class ConversationRefusedTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void ARefusedTextGivesTheFavourBackAndChangesNothing()
    {
        var (host, id) = Host();
        host.Conversation.Port = new RefusingPort();
        var events = Collect(host);
        var favor = host.Player.Favor;
        var start = host.Conversation.MemoryOf(id);
        var trust = host.Inhabitants.Get(id).Relationships.Get(ConversationSystem.PlayerId, default).Trust;

        Assert.True(Say(host, id, "Ein Satz, den die KI-Pruefung ablehnt.").Accepted);
        host.World.Run(2);

        Assert.True(host.Player.Favor >= favor - 1e-9, $"favour {host.Player.Favor} back to at least {favor}");
        Assert.False(host.Conversation.IsWaiting(id));
        var memory = host.Conversation.MemoryOf(id);
        Assert.Equal(start.Understanding, memory.Understanding, 9);
        Assert.Equal(start.Fear, memory.Fear, 9);
        Assert.Empty(memory.Lines); // forgotten: the line would go into every later request
        Assert.DoesNotContain(host.Conversation.HistoryOf(id), l => l.FromPlayer);
        Assert.Equal(trust, host.Inhabitants.Get(id).Relationships.Get(ConversationSystem.PlayerId, default).Trust, 9);

        var refused = Assert.Single(events, e => e.Kind == ConversationSystem.TextRefused);
        Assert.Equal(id, refused.InhabitantId);
        Assert.Equal("violence", refused.Detail);
        Assert.Null(refused.Text); // never the text
        Assert.DoesNotContain(events, e => e.Kind is "said" or "gestured" or "declined" or "not_understood" or "no_answer");
    }

    [Fact]
    public void OnlyTheRefusedLineIsForgottenEarlierLinesStay()
    {
        var (host, id) = Host();
        host.Conversation.Port = new MockConversationPort();
        Say(host, id, "Hallo!");
        host.World.Run(3);
        var before = host.Conversation.MemoryOf(id).Lines.ToList();
        Assert.NotEmpty(before);

        host.Conversation.Port = new RefusingPort();
        Say(host, id, "Ein abgelehnter Satz.");
        host.World.Run(2);

        Assert.Equal(before, host.Conversation.MemoryOf(id).Lines);
        Assert.DoesNotContain(host.Conversation.HistoryOf(id), l => l.Text == "Ein abgelehnter Satz.");
        Assert.Contains(host.Conversation.HistoryOf(id), l => l.Text == "Hallo!");
    }

    [Fact]
    public void ARefusedSentenceWithThePlayersNameTeachesNoName()
    {
        // GW1 #52617 (1): the name the sentence says is learned only with an answer that is no refusal.
        var (host, id) = Host();
        host.Conversation.Port = new RefusingPort();
        var events = Collect(host);
        var who = host.Inhabitants.Get(id);

        Assert.True(Say(host, id, "Ich heisse Marcel.", "Marcel").Accepted);
        host.World.Run(2);

        Assert.Equal(((string?)null, false), (who.PlayerCalled, who.PlayerNameHeard));
        Assert.DoesNotContain(events, e => e.Kind == ConversationSystem.PlayerNameLearned);

        host.Conversation.Port = new MockConversationPort();
        Assert.True(Say(host, id, "Ich heisse Marcel.", "Marcel").Accepted);
        host.World.Run(3);
        Assert.Equal(("Marcel", true), (who.PlayerCalled, who.PlayerNameHeard)); // answered: learned as before
    }

    [Fact]
    public void AFirstSentenceRefusedLeavesNoStateBehind()
    {
        // GW1 #52617 (2): no empty entries with start values - the world is as if the sentence had never come.
        var (host, id) = Host();
        host.Conversation.Port = new RefusingPort();
        Assert.False(host.Conversation.HasState);

        Say(host, id, "Ein abgelehnter erster Satz.");
        host.World.Run(2);

        Assert.False(host.Conversation.HasState);
        var state = host.Conversation.Capture();

        // GWTL #52620: the hash as without the sentence - only the request counter counts on (request ids never repeat,
        // the replay log keeps request and answer under their id): an untouched world with the same counter hashes alike.
        var (twin, _) = Host();
        twin.Conversation.Restore(new ConversationState(new Dictionary<string, ConversationMemory>(), [], state.Counter, []));
        Assert.Equal(Hash(twin.Conversation), Hash(host.Conversation));
        Assert.Empty(state.Memories);
        Assert.True(state.History is null || state.History.Count == 0);
    }

    [Fact]
    public void TheEventIsAWordOfTheVocabularyInBothLanguages()
    {
        var events = File.ReadAllText(Path.Combine(ContentDirectory, "vocabulary", "events.json"));
        Assert.Contains("\"id\": \"text_refused\"", events, StringComparison.Ordinal);
        foreach (var locale in new[] { "de", "en" })
        {
            var texts = File.ReadAllText(Path.Combine(ContentDirectory, "i18n", locale + ".json"));
            Assert.Contains("\"key\": \"vocab.event.text_refused\"", texts, StringComparison.Ordinal);
        }
    }

    private static (SimulationHost Host, string Id) Host()
    {
        var host = SimulationHost.CreatePlaceholderWorld(ContentDirectory, 1, new MockDecisionPort(), "de");
        return (host, host.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).First().Id);
    }

    private static CommandResult Say(SimulationHost host, string id, string text, string? playerName = null) =>
        host.Decisions.Submit(new PlayerCommand(ConversationSystem.SendText, id) { Text = text, PlayerName = playerName });

    private static string Hash(ConversationSystem conversation)
    {
        using var hasher = new StateHasher();
        conversation.WriteState(hasher);
        return hasher.Finish();
    }

    private static List<WorldEvent> Collect(SimulationHost host)
    {
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        return events;
    }

    /// <summary>The service's answer when its AI check refused the player's text.</summary>
    private sealed class RefusingPort : IConversationPort
    {
        private readonly Queue<PortMessage> _ready = new();

        public void Send(string requestId, string requestJson)
        {
            var request = ContractSerializer.Deserialize<ConversationRequest>(requestJson);
            var response = new ConversationResponse
            {
                ContractVersion = request.ContractVersion,
                RequestId = request.RequestId,
                Tick = request.Tick,
                Outcome = ConversationResponseOutcome.Refused,
                Reply = null,
                Expression = null,
                SafetyCategory = "violence",
                Rationale = "AI text check refused the player's text (violence)",
                Meta = new ResponseMeta { Source = ResponseMetaSource.Model, Model = "test", LatencyMs = 300, Attempts = 1 },
            };
            _ready.Enqueue(new PortMessage(requestId, ContractSerializer.Serialize(response), IsError: false));
        }

        public IReadOnlyList<PortMessage> Receive(long tick)
        {
            var messages = _ready.ToList();
            _ready.Clear();
            return messages;
        }
    }
}
