using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3327 (GWTL #57894): one who is thirsty and sees water may choose to drink, whatever the question is about. In 1041 recorded questions 19
/// thirsty ones had known water in sight and none was offered to drink: things were offered only as the subject of a question. Offered is what
/// it believes to help, never what does; and a request may say who in sight sleeps.
/// </summary>
public sealed class NeedOptionTests
{
    private const string Actor = "inh-000001";
    private const string Spring = "spring_water";
    private const string Apple = "apple";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void TheShippedDataOffersWhatHelpsWithTheLimitOfTheRememberedPlaces()
    {
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        Assert.NotNull(settings.NeedOptions);
        Assert.True(settings.NeedOptions.Enabled); // on with decide v38 (GWTL #58890)
        Assert.Equal(["thirst", "hunger"], settings.NeedOptions.Needs);
        Assert.Equal(settings.RememberedPlaces!.NeedBelow, settings.NeedOptions.NeedBelow);
        Assert.False(settings.AsleepInRequest);
    }

    [Fact]
    public void TheThirstyMayChooseTheNearestWaterItKnows()
    {
        var (host, asker) = World();
        host.Objects.Spawn(Spring, new Position(12, 0));
        var near = host.Objects.Spawn(Spring, new Position(-6, 0));
        Assert.Equal([("drink", near.Id)], Help(host, asker));

        asker.Needs["thirst"] = 0.5;
        Assert.Empty(Help(host, asker)); // not pressing
    }

    [Fact]
    public void EachPressingNeedGetsOneThingTheMostPressingFirst()
    {
        var (host, asker) = World();
        var water = host.Objects.Spawn(Spring, new Position(6, 0));
        var apple = host.Objects.Spawn(Apple, new Position(8, 0));
        host.Objects.Spawn(Apple, new Position(9, 0));
        asker.Beliefs.Set(Apple, "edible", true, 0.9);
        asker.Needs["hunger"] = 0.2;
        Assert.Equal([("eat", apple.Id), ("drink", water.Id)], Help(host, asker));
    }

    [Fact]
    public void WhatItBelievesCountsNotWhatIsTrue()
    {
        var (host, asker) = World();
        var spring = host.Objects.Spawn(Spring, new Position(6, 0));
        var clay = host.Objects.Spawn("clay", new Position(3, 0));
        asker.Beliefs.Set("clay", "drinkable", true, 0.6); // wrong, and it does not know that
        Assert.Equal([("drink", clay.Id)], Help(host, asker));

        asker.Beliefs.Set("clay", "drinkable", false, 0.6);
        Assert.Equal([("drink", spring.Id)], Help(host, asker));

        asker.Beliefs.Set(Spring, "salty", true, 0.6); // wrong again: it takes the spring for salty
        Assert.Empty(Help(host, asker));
    }

    [Fact]
    public void WaterItKnowsNothingAboutIsNoHelpToIt()
    {
        var (host, asker) = World(knowsWater: false);
        host.Objects.Spawn(Spring, new Position(6, 0));
        Assert.Empty(Help(host, asker));
    }

    [Fact]
    public void WhatHangsTooHighIsPassedOverForTheNextInReach()
    {
        var (host, asker) = World();
        var high = host.Objects.Spawn(Apple, new Position(3, 0));
        var low = host.Objects.Spawn(Apple, new Position(9, 0));
        asker.Beliefs.Set(Apple, "edible", true, 0.9);
        (asker.Needs["thirst"], asker.Needs["hunger"]) = (1.0, 0.2);
        host.Inhabitants.AboveCm = id => id == high.Id ? 500 : 0;
        Assert.Equal([("eat", low.Id)], Help(host, asker));
    }

    [Fact]
    public void WhatTheCallerDoesNotAllowIsPassedOver()
    {
        var (host, asker) = World();
        var near = host.Objects.Spawn(Spring, new Position(3, 0));
        var far = host.Objects.Spawn(Spring, new Position(9, 0));
        Assert.Equal([("drink", far.Id)], host.Inhabitants.HelpInSight(host.World, asker, [near, far], ["thirst"], 0.5, (_, thing) => thing.Id != near.Id));
    }

    [Fact]
    public void TheRequestOffersItOnceAndTheAnswerIsActedOn()
    {
        var port = new Port();
        var (host, asker) = World(true, port);
        var spring = host.Objects.Spawn(Spring, new Position(6, 0));
        Ask(host, asker, port);
        Assert.NotNull(port.Request);
        var option = Assert.Single(port.Request.Options, o => o.Action == "drink");
        Assert.Equal(spring.Id, option.Target);
        Assert.Contains(port.Request.Perception.Objects, o => o.Id == spring.Id); // told, not offered blind

        port.Answer(option.OptionId);
        host.World.Run(1);
        var going = new[] { asker.Activity, asker.Planned }.FirstOrDefault(a => a?.RequestId is not null);
        Assert.Equal(("drink", spring.Id), (going?.Action, going?.TargetId));
    }

    [Theory]
    [InlineData(false, 0.4)] // off: as before
    [InlineData(true, 0.6)] // on, but nothing presses: nobody is tempted to eat or drink more
    public void OffOrWithoutAPressingNeedTheOptionsAreAsBefore(bool on, double thirst)
    {
        var port = new Port();
        var (host, asker) = World(on, port);
        host.Objects.Spawn(Spring, new Position(6, 0));
        Ask(host, asker, port, thirst);
        Assert.NotNull(port.Request);
        Assert.DoesNotContain(port.Request.Options, o => o.Action is "drink" or "eat");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARequestSaysWhoSleepsOnlyWhenTheDataSaySo(bool on)
    {
        var port = new Port();
        var (host, asker) = World(false, port, asleep: on);
        var sleeper = Add(host, "inh-000002", new Position(3, 0));
        var waking = Add(host, "inh-000003", new Position(4, 0));
        Ask(host, asker, port, 1.0, () =>
        {
            sleeper.Activity = new Activity("sleep", null, sleeper.Position, 1000);
            (waking.Activity, waking.Planned) = (null, null);
        });
        Assert.NotNull(port.Request);
        Assert.Equal(on ? true : null, port.Request.Perception.Inhabitants.Single(i => i.Id == sleeper.Id).Asleep);
        Assert.Null(port.Request.Perception.Inhabitants.Single(i => i.Id == waking.Id).Asleep);
        Assert.Equal(on, port.Json.Contains("\"asleep\":", StringComparison.Ordinal));
    }

    private static IReadOnlyList<(string Action, string ThingId)> Help(SimulationHost host, Inhabitant asker) =>
        host.Inhabitants.HelpInSight(host.World, asker, [.. host.Objects.Ordered], ["thirst", "hunger"], 0.5, (_, _) => true);

    /// <summary>Holds the asker where it stands, free and with nothing but the given thirst, until a question went out.</summary>
    private static void Ask(SimulationHost host, Inhabitant asker, Port port, double thirst = 0.4, Action? hold = null)
    {
        for (var i = 0; i < 600 && port.Request is null; i++)
        {
            (asker.Position, asker.Activity, asker.Planned) = (new Position(0, 0), null, null);
            foreach (var need in asker.Needs.Keys.ToList())
            {
                asker.Needs[need] = need switch { "thirst" => thirst, "fun" => 0.9, _ => 1.0 };
            }

            hold?.Invoke();
            host.World.Run(1);
        }
    }

    private static DeciderSettings Settings(bool on, bool asleep = false)
    {
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        settings.NeedOptions!.Enabled = on;

        if (asleep)
        {
            settings.AsleepInRequest = true;
        }

        return settings;
    }

    private static (SimulationHost Host, Inhabitant Asker) World(bool on = true, IDecisionPort? port = null, bool asleep = false, bool knowsWater = true)
    {
        var factory = new SimulationHostFactory(ContentSet.Load(ContentDirectory), Settings(on, asleep), port ?? new Port(), "de");
        var host = factory.Assemble(new World(11, factory.Content.Calendar));
        var asker = Add(host, Actor, new Position(0, 0));
        asker.Needs["thirst"] = 0.4;
        if (knowsWater)
        {
            asker.Beliefs.Set(Spring, "drinkable", true, 1.0);
        }

        return (host, asker);
    }

    private static Inhabitant Add(SimulationHost host, string id, Position at)
    {
        var model = ContentSet.Load(ContentDirectory).InhabitantModel;
        var who = new Inhabitant(id, "female", 1, at, model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal), model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal), model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), model.WillToLive.Start)
        {
            LifeStage = "adult",
        };
        host.Inhabitants.Add(who);
        return who;
    }

    /// <summary>Keeps the first question and answers it with the given option when told to.</summary>
    private sealed class Port : IDecisionPort
    {
        private readonly List<PortMessage> _ready = [];

        public DecisionRequest? Request { get; private set; }

        public string Json { get; private set; } = string.Empty;

        public void Send(string requestId, string requestJson)
        {
            if (Request is null)
            {
                (Request, Json) = (ContractSerializer.Deserialize<DecisionRequest>(requestJson), requestJson);
            }
        }

        public void Answer(string optionId) => _ready.Add(new PortMessage(Request!.RequestId, ContractSerializer.Serialize(new DecisionResponse
        {
            ContractVersion = ContractInfo.Version,
            RequestId = Request.RequestId,
            Tick = Request.Tick,
            OptionId = optionId,
            Rationale = "x",
            Meta = new ResponseMeta { Source = ResponseMetaSource.Mock, Model = "mock", LatencyMs = 0, Attempts = 1 },
        }), false));

        public IReadOnlyList<PortMessage> Receive(long tick)
        {
            var messages = _ready.ToList();
            _ready.Clear();
            return messages;
        }
    }
}
