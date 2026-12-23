using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Player;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A2816 (TH145, B2535, D333 Spieler-Rolle): the inhabitants do not know the player's name - they give it a name of
/// their own (the AI proposes, the core checks, the first stays), learn the player's own name only when the player says
/// it, and pass it on; what an inhabitant thought when it noticed the player stays as a belief.
/// </summary>
public sealed class PlayerNameTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void OnlyTheOneThePlayerSaysItsNameToLearnsIt()
    {
        var (host, id) = Host();
        var who = host.Inhabitants.Get(id);
        var other = host.Inhabitants.All.First(i => i.Id != id);
        host.World.Step();
        host.Conversation.Port = new AnswerPort(null);

        Say(host, id, "Hallo, wie geht es dir?", "Marcel");
        host.World.Run(2);
        Assert.Null(who.PlayerCalled);

        host.World.Run(host.World.Calendar.Settings.TicksPerHour * 2);
        Say(host, id, "Ich heisse marcel.", "Marcel");
        host.World.Run(2);
        Assert.Equal(("Marcel", true), (who.PlayerCalled, who.PlayerNameHeard));
        Assert.Null(other.PlayerCalled);
        Assert.Contains(who.Memory.Events, e => e.Kind == ConversationSystem.PlayerNameLearned && e.Said == "Marcel");
    }

    [Fact]
    public void TheNameGoesIntoTheCommandLogOnlyWhenThePlayerSaysIt()
    {
        // Review GWTL #51877 (B2535, A1427): no private data in the save game or a shared world - the game's command
        // carries the name only when the text holds it.
        var (host, id) = Host();
        host.World.Step();
        host.Conversation.Port = new AnswerPort(null);
        Assert.Null(ConversationSystem.SendTextCommand(id, "Hallo, wie geht es dir?", null, "Marcel").PlayerName);
        Assert.Equal("Marcel", ConversationSystem.SendTextCommand(id, "Ich bin marcel.", null, "Marcel").PlayerName);

        host.Decisions.Submit(ConversationSystem.SendTextCommand(id, "Hallo, wie geht es dir?", null, "Marcel"));
        host.World.Run(2);
        var logged = Assert.Single(host.Decisions.Log.Entries, e => e.Kind == DecisionLogKind.Command && e.Json.Contains(ConversationSystem.SendText, StringComparison.Ordinal));
        Assert.DoesNotContain("Marcel", logged.Json, StringComparison.Ordinal);
        Assert.DoesNotContain("PlayerName", logged.Json, StringComparison.Ordinal);
    }

    [Fact]
    public void TheNameCountsOnlyAsAWholeWord()
    {
        var (host, id) = Host();
        host.World.Step();
        host.Conversation.Port = new AnswerPort(null);
        Say(host, id, "Das ist Marcelino.", "Marcel");
        host.World.Run(2);
        Assert.Null(host.Inhabitants.Get(id).PlayerCalled);
    }

    [Fact]
    public void TheAiMayGiveThePlayerANameOfItsOwnAndTheFirstStays()
    {
        var (host, id) = Host();
        var who = host.Inhabitants.Get(id);
        host.World.Step();
        host.Conversation.Port = new AnswerPort("Klopfer");
        Say(host, id, "Hallo!", null);
        host.World.Run(2);
        Assert.Equal(("Klopfer", false), (who.PlayerCalled, who.PlayerNameHeard));
        Assert.Contains(who.Memory.Events, e => e.Kind == ConversationSystem.PlayerNamed && e.Said == "Klopfer");

        host.Conversation.Port = new AnswerPort("Riese");
        host.World.Run(host.World.Calendar.Settings.TicksPerHour * 2);
        Say(host, id, "Hallo noch mal!", null);
        host.World.Run(2);
        Assert.Equal("Klopfer", who.PlayerCalled);

        // The player's own name, once said, replaces the own name for it.
        host.Conversation.Port = new AnswerPort(null);
        host.World.Run(host.World.Calendar.Settings.TicksPerHour * 2);
        Say(host, id, "Ich bin Marcel.", "Marcel");
        host.World.Run(2);
        Assert.Equal(("Marcel", true), (who.PlayerCalled, who.PlayerNameHeard));
    }

    [Theory]
    [InlineData("x1")] // not a proper name in the game's form
    [InlineData("Waffe")] // a word the content guard refuses (B3096) is never a name, checked like every name of the AI
    public void ANameTheCoreDoesNotAcceptIsNotTaken(string name)
    {
        var (host, id) = Host();
        var who = host.Inhabitants.Get(id);
        host.World.Step();
        host.Conversation.Port = new AnswerPort(name);
        Say(host, id, "Hallo!", null);
        host.World.Run(2);
        Assert.Null(who.PlayerCalled);
    }

    [Fact]
    public void TheOwnNameOfAnInhabitantIsNoNameForThePlayer()
    {
        var (host, id) = Host();
        var who = host.Inhabitants.Get(id);
        var taken = host.Inhabitants.All.First(i => i.Name is not null).Name!;
        host.World.Step();
        host.Conversation.Port = new AnswerPort(taken);
        Say(host, id, "Hallo!", null);
        host.World.Run(2);
        Assert.Null(who.PlayerCalled);
    }

    [Fact]
    public void ThePlayersNameIsRetoldByTalkingButAnOwnNameIsNot()
    {
        var (host, _) = Host();
        var all = host.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).ToList();
        var (teller, hearer, third) = (all[0], all[1], all[2]);
        teller.PlayerCalled = "Marcel";
        teller.PlayerNameHeard = true;
        third.PlayerCalled = "Klopfer"; // a name of its own: nothing to pass on

        Talk(host, teller, hearer);
        Assert.Equal(("Marcel", true), (hearer.PlayerCalled, hearer.PlayerNameHeard));
        Assert.Contains(hearer.Memory.Events, e => e.Kind == ConversationSystem.PlayerNameRetold && e.AboutId == teller.Id);

        hearer.PlayerCalled = null;
        hearer.PlayerNameHeard = false;
        Talk(host, third, hearer);
        Assert.Null(hearer.PlayerCalled);
    }

    [Fact]
    public void TheConversationRequestSaysWhatTheInhabitantCallsThePlayer()
    {
        var (host, id) = Host();
        var who = host.Inhabitants.Get(id);
        who.PlayerCalled = "Klopfer";
        host.World.Step();
        var port = new CapturePort();
        host.Conversation.Port = port;
        Say(host, id, "Hallo!", null);
        host.World.Run(1);
        var request = ContractSerializer.Deserialize<ConversationRequest>(Assert.Single(port.Requests));
        Assert.Equal(("Klopfer", false), (request.Speaker.RelationToPlayer.Called, request.Speaker.RelationToPlayer.CalledHeard));
    }

    [Fact]
    public void TheConversationRequestCarriesTheSpeakersOwnNameAndNoneWithoutOne()
    {
        // A3263 (GWTL #55678): asked who it is, it knows its name - and never takes it for the player's.
        Assert.Equal("Tavi", AskedName("Tavi"));
        Assert.Null(AskedName(null));
    }

    [Fact]
    public void WhatItThoughtWhenItNoticedThePlayerStaysAsABelief()
    {
        var host = SimulationHost.CreatePlaceholderWorld(ContentDirectory, 1, new ThinkingPort("Was ist das hinter dem Glas?"), "de");
        var id = host.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).First().Id;
        host.World.Run(2);
        Assert.True(host.Decisions.Submit(new PlayerCommand(DecisionsSystem.InhabitantClicked, id)).Accepted);
        host.World.Run(10);
        var noticed = Assert.Single(host.Inhabitants.Get(id).Memory.Events, e => e.Kind == DecisionsSystem.PlayerNoticed);
        Assert.Equal("Was ist das hinter dem Glas?", noticed.Said);
    }

    [Fact]
    public void TheNameForThePlayerStaysThroughASaveAndLoad()
    {
        var (host, id) = Host();
        var who = host.Inhabitants.Get(id);
        who.PlayerCalled = "Marcel";
        who.PlayerNameHeard = true;
        var path = Path.Combine(Path.GetTempPath(), "glassworld-playername-" + Path.GetRandomFileName() + ".db");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var saved = SaveGameStore.Load(path).Inhabitants.Single(i => i.Id == id);
            Assert.Equal(("Marcel", (bool?)true), (saved.PlayerCalled, saved.PlayerNameHeard));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string? AskedName(string? name)
    {
        var (host, id) = Host();
        host.Inhabitants.Get(id).Name = name;
        host.World.Step();
        var port = new CapturePort();
        host.Conversation.Port = port;
        Say(host, id, "Wie heißt du?", null);
        host.World.Run(1);
        return ContractSerializer.Deserialize<ConversationRequest>(Assert.Single(port.Requests)).Speaker.Name;
    }

    private static void Talk(SimulationHost host, Inhabitant from, Inhabitant to) =>
        host.Inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionFinished, host.World.Tick, from.Id, "talk_to", to.Id));

    private static (SimulationHost Host, string Id) Host()
    {
        var host = SimulationHost.CreatePlaceholderWorld(ContentDirectory, 1, new MockDecisionPort(), "de");
        return (host, host.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).First().Id);
    }

    private static CommandResult Say(SimulationHost host, string id, string text, string? playerName) =>
        host.Decisions.Submit(new PlayerCommand(ConversationSystem.SendText, id) { Text = text, PlayerName = playerName });

    private sealed class CapturePort : IConversationPort
    {
        public List<string> Requests { get; } = [];

        public void Send(string requestId, string requestJson) => Requests.Add(requestJson);

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }

    private sealed class AnswerPort(string? playerName) : IConversationPort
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
                Outcome = ConversationResponseOutcome.Reply,
                Reply = new GeneratedText { Locale = request.DisplayLocale, Text = "Oh?" },
                PlayerName = playerName,
                Rationale = "test",
                Meta = new ResponseMeta { Source = ResponseMetaSource.Mock, Model = "test", LatencyMs = 0, Attempts = 1 },
            };
            _ready.Enqueue(new PortMessage(requestId, ContractSerializer.Serialize(response, validate: false), IsError: false));
        }

        public IReadOnlyList<PortMessage> Receive(long tick)
        {
            var messages = _ready.ToList();
            _ready.Clear();
            return messages;
        }
    }

    private sealed class ThinkingPort(string thought) : IDecisionPort
    {
        private readonly Queue<PortMessage> _ready = new();

        public void Send(string requestId, string requestJson)
        {
            var request = ContractSerializer.Deserialize<DecisionRequest>(requestJson);
            var response = new DecisionResponse
            {
                ContractVersion = request.ContractVersion,
                RequestId = request.RequestId,
                Tick = request.Tick,
                OptionId = request.Options.First().OptionId,
                Expression = null,
                Rationale = "test",
                Thought = new Thought { Locale = request.DisplayLocale, Text = thought },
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
