using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.Player;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3366 (GWTL #59046, D5034): whoever is woken weighs once what to do now; an answer of the decider from before the waking waits
/// until that is done. Found in L13265: of 317 woken by crying 140 carried out such an answer, and 3 % of those looked after a child.
/// </summary>
public sealed class WokenWeighsFirstTests
{
    private const string Older = "sing";
    private const string OlderRequest = "older-answer";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void SwitchedOffInTheDataTheOlderAnswerRunsAtOnce()
    {
        Assert.NotEqual(true, ContentSet.Load(ContentDirectory).InhabitantModel.Togetherness!.WokenWeighsFirst);
        var scene = Asleep(on: false);
        scene.Host.Inhabitants.WakeForPlayer(scene.Host.World, scene.Who);
        scene.Host.World.Step();
        Assert.Equal(OlderRequest, scene.Who.Activity?.RequestId);
        Assert.Equal(0, scene.Weighed());
        Assert.Null(scene.Who.Woken);
    }

    [Fact]
    public void WokenItWeighsFirstAndTheOlderAnswerComesAfterwards()
    {
        var scene = Asleep(on: true);
        scene.Host.Inhabitants.WakeForPlayer(scene.Host.World, scene.Who);
        scene.Host.World.Step();
        Assert.Equal(1, scene.Weighed());
        Assert.NotEqual(OlderRequest, scene.Who.Activity?.RequestId);
        Assert.Equal(OlderRequest, scene.Who.Planned?.RequestId);

        var limit = 24 * scene.Host.World.Calendar.Settings.TicksPerHour;
        for (var i = 0; i < limit && scene.Who.Activity?.RequestId != OlderRequest; i++)
        {
            scene.Host.World.Step();
        }

        Assert.Equal(OlderRequest, scene.Who.Activity?.RequestId);
        Assert.Null(scene.Who.Woken);
    }

    [Fact]
    public void WokenByItsOwnNeedIsNotedAndTheOlderAnswerIsKeptForNow()
    {
        // Only that much: with the need this low the older answer would be dropped anyway (need_neglected), with or without the order.
        var scene = Asleep(on: true);
        var thirst = scene.Host.Content.InhabitantModel.Needs.Single(n => n.Id == "thirst");
        scene.Who.Needs["thirst"] = thirst.NeglectBelow - 0.01;
        for (var i = 0; i < 3 * scene.Host.World.Calendar.Settings.TicksPerHour && scene.Host.Inhabitants.IsAsleep(scene.Who); i++)
        {
            scene.Host.World.Step();
        }

        Assert.Equal(new WokenUp(scene.Who.Woken!.Tick, false), scene.Who.Woken);
        Assert.Equal(OlderRequest, scene.Who.Planned?.RequestId);
    }

    [Fact]
    public void AnOlderAnswerWhoseTargetIsGoneByThenIsGivenUp()
    {
        var scene = Asleep(on: true);
        var (host, who) = (scene.Host, scene.Who);
        // Out of sight, so that what it weighs first is never this stone.
        var stone = host.Objects.Spawn("flint", new Position(500, 500));
        who.Planned = OlderAnswer(who, host.World.Tick) with { Action = "inspect", TargetId = stone.Id };
        host.Inhabitants.WakeForPlayer(host.World, who);
        host.World.Step();
        Assert.Equal(OlderRequest, who.Planned?.RequestId);
        Assert.True(host.Objects.Remove(stone.Id));

        var told = new List<string>();
        host.Inhabitants.Reported += e =>
        {
            if (e.InhabitantId == who.Id && e.TargetId == stone.Id)
            {
                told.Add(e.Kind);
            }
        };
        for (var i = 0; i < 24 * host.World.Calendar.Settings.TicksPerHour && who.Planned is not null; i++)
        {
            Hold(who);
            host.World.Step();
        }

        Assert.Null(who.Planned);
        Assert.Equal([InhabitantsSystem.ActionCancelled], told);
        Assert.NotEqual(OlderRequest, who.Activity?.RequestId);
    }

    [Fact]
    public void RestedNothingWokeItAndTheAnswerRunsAsBefore()
    {
        var scene = Asleep(on: true);
        while (scene.Host.World.Calendar.MinutesSinceNightfall(scene.Host.World.Tick) is not null)
        {
            Hold(scene.Who);
            scene.Host.World.Step();
        }

        scene.Who.Needs["sleep"] = 1.0;
        scene.Who.Planned = OlderAnswer(scene.Who, scene.Host.World.Tick);
        scene.Who.Activity = new Activity("sleep", null, scene.Who.Position, 1);
        var before = scene.Weighed();
        scene.Host.World.Run(2);
        Assert.Equal(OlderRequest, scene.Who.Activity?.RequestId);
        Assert.Equal(before, scene.Weighed());
        Assert.Null(scene.Who.Woken);
    }

    [Fact]
    public void AnAnswerAskedForBeforeTheWakingWaitsAndOneAskedForAfterwardsDoesNot()
    {
        var scene = Asleep(on: true);
        var who = scene.Who;
        scene.Host.Inhabitants.WakeForPlayer(scene.Host.World, who);
        var woken = who.Woken!.Tick;
        Assert.True(InhabitantsSystem.WaitsForWeighing(who, woken));
        Assert.False(InhabitantsSystem.WaitsForWeighing(who, woken + 1));

        // It weighed and is at what it chose: still. That done: no longer.
        who.Woken = who.Woken with { Weighed = true };
        who.Activity = new Activity("idle", null, who.Position, 5);
        Assert.True(InhabitantsSystem.WaitsForWeighing(who, woken));
        who.Activity = null;
        Assert.False(InhabitantsSystem.WaitsForWeighing(who, woken));
        who.Woken = null;
        Assert.False(InhabitantsSystem.WaitsForWeighing(who, 0));
    }

    [Fact]
    public void WhatWaitsAndThatItWasWokenSurviveSavingAndLoading()
    {
        var content = On(ContentSet.Load(ContentDirectory));
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var host = SimulationHost.Assemble(content, settings, new World(5, content.Calendar), new SilentPort(), "de");
        host.Inhabitants.SpawnStartInhabitants(host.World, [new(0, 0), new(30, 0), new(60, 60), new(-60, -60)]);
        var who = host.Inhabitants.All.First();
        who.Activity = new Activity("sleep", null, who.Position, 400);
        who.Planned = OlderAnswer(who, host.World.Tick);
        host.Inhabitants.WakeForPlayer(host.World, who);
        Assert.NotNull(who.Woken);

        var path = Path.Combine(Path.GetTempPath(), "gw-woken-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var loaded = StateCodec.Restore(new SimulationHostFactory(content, settings, new SilentPort(), "de"), SaveGameStore.Load(path));
            Assert.Equal(who.Woken, loaded.Inhabitants.Get(who.Id).Woken);
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
            host.World.Run(120);
            loaded.World.Run(120);
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // nothing waits
    public void SpokenToAtBedtimeItStaysAwakeForItsAnswerWhichComesAsBefore(bool olderAnswer)
    {
        // GWTL #59051: a sleeper's words are left out (A1710), so whoever weighed and lay down again would never answer the player.
        const int answersAfter = 5;
        List<(long Tick, string? Text)> Said(bool on)
        {
            var scene = Asleep(on);
            var (host, who) = (scene.Host, scene.Who);
            while (!host.Inhabitants.AtBedtime(host.World))
            {
                Hold(who);
                host.World.Step();
            }

            who.Activity = new Activity("sleep", null, who.Position, 400);
            who.Planned = olderAnswer ? OlderAnswer(who, host.World.Tick) : null;
            host.Conversation.Port = new LatePort(answersAfter);
            var said = new List<(long, string?)>();
            var asked = host.World.Tick;
            host.Inhabitants.Reported += e =>
            {
                if (e.Kind == "said" && e.InhabitantId == who.Id)
                {
                    said.Add((e.Tick - asked, e.Text));
                }
            };
            Assert.True(host.Decisions.Submit(new PlayerCommand(ConversationSystem.SendText, who.Id) { Text = "Hallo, bist du wach?" }).Accepted);
            for (var i = 0; i < answersAfter + 5; i++)
            {
                Hold(who);
                host.World.Step();
            }

            return said;
        }

        var with = Said(on: true);
        Assert.Equal(LatePort.Words, Assert.Single(with).Text);
        if (olderAnswer)
        {
            Assert.Equal(Said(on: false), with);
        }
    }

    [Fact]
    public void SpokenToTwiceInANightItAnswersBothTimesAndSleepsAgainAfterEach()
    {
        const int answersAfter = 5;
        var scene = Asleep(on: true);
        var (host, who) = (scene.Host, scene.Who);
        while (!host.Inhabitants.AtBedtime(host.World))
        {
            Hold(who);
            host.World.Step();
        }

        who.Activity = new Activity("sleep", null, who.Position, 400);
        who.Planned = null;
        host.Conversation.Port = new LatePort(answersAfter);
        var said = 0;
        host.Inhabitants.Reported += e => said += e.Kind == "said" && e.InhabitantId == who.Id ? 1 : 0;
        for (var time = 1; time <= 2; time++)
        {
            Assert.True(host.Decisions.Submit(new PlayerCommand(ConversationSystem.SendText, who.Id) { Text = "Hallo, bist du wach?" }).Accepted);
            host.World.Step();
            Assert.False(host.Inhabitants.IsAsleep(who));
            for (var i = 0; i < host.World.Calendar.Settings.TicksPerHour && !host.Inhabitants.IsAsleep(who); i++)
            {
                Hold(who);
                host.World.Step();
            }

            Assert.Equal(time, said);
            Assert.True(host.Inhabitants.IsAsleep(who));
        }
    }

    // One alone in an empty world, asleep, with an answer of the decider waiting for it to wake.
    private static Scene Asleep(bool on)
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 3, new SilentPort(), "de");
        if (on)
        {
            On(host.Content);
        }

        var model = host.Content.InhabitantModel;
        var who = new Inhabitant(
            "inh-000001",
            "female",
            1,
            new Position(0, 0),
            model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal),
            model.WillToLive.Start);
        host.Inhabitants.Add(who);
        Hold(who);
        who.Activity = new Activity("sleep", null, who.Position, null);
        host.World.Step();
        Assert.True(host.Inhabitants.IsAsleep(who));
        who.Planned = OlderAnswer(who, host.World.Tick);
        var weighed = 0;
        host.Inhabitants.ChoiceSeen = (_, _, _) => weighed++;
        return new Scene(host, who, () => weighed);
    }

    private static ContentSet On(ContentSet content)
    {
        content.InhabitantModel.Togetherness!.WokenWeighsFirst = true;
        return content;
    }

    private static Activity OlderAnswer(Inhabitant who, long tick) => new(Older, null, who.Position, null, DecidedTick: tick, RequestId: OlderRequest);

    // Nothing presses, and it could sleep.
    private static void Hold(Inhabitant who)
    {
        foreach (var need in who.Needs.Keys.ToList())
        {
            who.Needs[need] = need == "sleep" ? 0.6 : 1.0;
        }
    }

    private sealed record Scene(SimulationHost Host, Inhabitant Who, Func<int> Weighed);

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }

    /// <summary>Answers the player some minutes later, as the real AI does.</summary>
    private sealed class LatePort(int after) : IConversationPort
    {
        public const string Words = "Jetzt schon.";
        private readonly List<(long At, PortMessage Message)> _ready = [];

        public void Send(string requestId, string requestJson)
        {
            var request = ContractSerializer.Deserialize<ConversationRequest>(requestJson);
            var response = new ConversationResponse
            {
                ContractVersion = request.ContractVersion,
                RequestId = request.RequestId,
                Tick = request.Tick,
                Outcome = ConversationResponseOutcome.Reply,
                Reply = new GeneratedText { Locale = request.DisplayLocale, Text = Words },
                Rationale = "test",
                Meta = new ResponseMeta { Source = ResponseMetaSource.Mock, Model = "test", LatencyMs = 0, Attempts = 1 },
            };
            _ready.Add((request.Tick + after, new PortMessage(requestId, ContractSerializer.Serialize(response), IsError: false)));
        }

        public IReadOnlyList<PortMessage> Receive(long tick)
        {
            var due = _ready.Where(r => r.At <= tick).Select(r => r.Message).ToList();
            _ready.RemoveAll(r => r.At <= tick);
            return due;
        }
    }
}
