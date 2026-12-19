using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Player;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A2809 (B2932, B2585): an utterance of the voice that is no tip is remembered with the player's words - nothing is
/// believed and nothing is confirmed - and talking passes it on: the hearer remembers it about the teller (heard).
/// </summary>
public sealed class VoiceMemoryTests
{
    private const string Words = "Am Abend wird es kalt.";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));

    [Fact]
    public void AnUnderstoodUtteranceThatIsNoTipIsRememberedWithTheWordsAndNothingIsBelieved()
    {
        var (host, id) = Host();
        var who = host.Inhabitants.Get(id);
        host.World.Step();
        var beliefsBefore = who.Beliefs.All.Count();
        host.Conversation.Port = new AnswerPort(ConversationResponseOutcome.Reply, "Oh?", null);
        Assert.True(Say(host, id, Words).Accepted);
        host.World.Run(2);

        var spoken = Assert.Single(who.Memory.Events, e => e.Kind == ConversationSystem.VoiceSpoke);
        Assert.Equal(Words, spoken.Said);
        Assert.Null(spoken.AboutId);
        Assert.Equal(beliefsBefore, who.Beliefs.All.Count()); // B2585: the player's truth is never confirmed by the core
    }

    [Fact]
    public void ATipANotUnderstoodSentenceAndARefusedOneLeaveNoVoiceMemory()
    {
        // A tip takes the way of B2830 (a belief of its own), not this one.
        var (host, id) = Host();
        var who = host.Inhabitants.Get(id);
        host.World.Step();
        host.Conversation.Port = new AnswerPort(ConversationResponseOutcome.Reply, "Hm.", ConversationSystem.TipKind);
        Say(host, id, "Das kann man essen.");
        host.World.Run(2);
        Assert.DoesNotContain(who.Memory.Events, e => e.Kind == ConversationSystem.VoiceSpoke);

        // Not understood: the words did not reach it.
        host.Conversation.Port = new AnswerPort(ConversationResponseOutcome.Not_understood, null, null);
        host.World.Run(host.World.Calendar.Settings.TicksPerHour * 2);
        Say(host, id, Words);
        host.World.Run(2);
        Assert.DoesNotContain(who.Memory.Events, e => e.Kind == ConversationSystem.VoiceSpoke);

        // The content guard refuses first (B3096): no conversation, no memory.
        Assert.False(Say(host, id, "Ich töte den Hasen.").Accepted);
        host.World.Run(2);
        Assert.DoesNotContain(who.Memory.Events, e => e.Kind == ConversationSystem.VoiceSpoke);
    }

    [Fact]
    public void TalkingRetellsTheVoiceOnceAndTheHearerRemembersItAboutTheTeller()
    {
        var (host, _) = Host();
        var all = host.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).ToList();
        var (teller, hearer, third) = (all[0], all[1], all[2]);
        var max = Content.Value.Knowledge.Memory!.MaxEvents;
        teller.Memory.Remember(host.World.Tick, ConversationSystem.VoiceSpoke, null, null, formative: true, max, said: Words);
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;

        Talk(host, teller, hearer);
        var retold = Assert.Single(hearer.Memory.Events, e => e.Kind == ConversationSystem.VoiceRetold);
        Assert.Equal((Words, InhabitantsSystem.AboutInhabitant, teller.Id), (retold.Said, retold.AboutKind, retold.AboutId));
        Assert.DoesNotContain(hearer.Memory.Events, e => e.Kind == ConversationSystem.VoiceSpoke); // heard, not the voice's own
        Assert.Single(events, e => e.Kind == ConversationSystem.VoiceRetold);

        // The same words are told to the same hearer only once.
        Talk(host, teller, hearer);
        Assert.Single(hearer.Memory.Events, e => e.Kind == ConversationSystem.VoiceRetold);

        // Whoever remembers no utterance of the voice has nothing to tell (the core checks the teller's memory).
        Talk(host, third, hearer);
        Assert.DoesNotContain(hearer.Memory.Events, e => e.Kind == ConversationSystem.VoiceRetold && e.AboutId == third.Id);

        // Only the data's actions retell; another finished action towards the hearer does not.
        host.Inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionFinished, host.World.Tick, teller.Id, "approach", third.Id));
        Assert.DoesNotContain(third.Memory.Events, e => e.Kind == ConversationSystem.VoiceRetold);
    }

    [Fact]
    public void TheWordsStayWithTheMemoryThroughASaveAndLoad()
    {
        var (host, id) = Host();
        var who = host.Inhabitants.Get(id);
        who.Memory.Remember(host.World.Tick, ConversationSystem.VoiceSpoke, null, null, formative: true, Content.Value.Knowledge.Memory!.MaxEvents, said: Words);
        var path = Path.Combine(Path.GetTempPath(), "glassworld-voice-" + Path.GetRandomFileName() + ".db");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            Assert.Equal(SaveGameStore.SchemaVersion, SaveGameStore.VersionOf(path));
            var loaded = SaveGameStore.Load(path);
            var memory = loaded.Inhabitants.Single(i => i.Id == id).Memory!;
            Assert.Equal(Words, Assert.Single(memory.Events, e => e.Kind == ConversationSystem.VoiceSpoke).Said);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void Talk(SimulationHost host, Inhabitant from, Inhabitant to) =>
        host.Inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionFinished, host.World.Tick, from.Id, "talk_to", to.Id));

    private static (SimulationHost Host, string Id) Host()
    {
        var host = SimulationHost.CreatePlaceholderWorld(ContentDirectory, 1, new MockDecisionPort(), "de");
        return (host, host.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).First().Id);
    }

    private static CommandResult Say(SimulationHost host, string id, string text) =>
        host.Decisions.Submit(new PlayerCommand(ConversationSystem.SendText, id) { Text = text });

    private sealed class AnswerPort(ConversationResponseOutcome outcome, string? text, string? voice) : IConversationPort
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
                Outcome = outcome,
                Reply = text is null ? null : new GeneratedText { Locale = request.DisplayLocale, Text = text },
                Voice = voice == ConversationSystem.TipKind
                    ? new VoiceClass { Kind = voice, Tip = new VoiceTip { Type = "red_berry_bush", Property = "edible", Value = true } }
                    : null,
                Rationale = "test",
                Meta = new ResponseMeta { Source = ResponseMetaSource.Mock, Model = "test", LatencyMs = 0, Attempts = 1 },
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
