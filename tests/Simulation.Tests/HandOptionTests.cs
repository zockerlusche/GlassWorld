using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3365 (GWTL #59006): what the thing in the hand makes possible at a thing in sight stands to choose, whatever the question is about. In 3301
/// recorded questions 25 were asked of somebody with an empty vessel in the hand and water in sight, and one offered to scoop. The rule is what
/// goes with the held thing and not with an empty hand; each action's own rule says what it asks of the hand, no list of pairs does.
/// </summary>
public sealed class HandOptionTests
{
    private const string Actor = "inh-000001";
    private const string Spring = "spring_water";
    private const string Vessel = "shell";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void TheShippedDataHasItSwitchedOff()
    {
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        Assert.NotNull(settings.HandOptions);
        Assert.False(settings.HandOptions.Enabled); // on after the measured world run (A3315)
        Assert.Equal(3, settings.HandOptions.Max);
    }

    [Fact]
    public void WhoHoldsAVesselMayChooseToScoopAtTheNearestWaterAndTheAnswerIsActedOn()
    {
        var (host, asker, port) = World();
        Put(host, asker, "pit", 1); // nearer, but nothing a hand or a vessel takes up
        Put(host, asker, "feather", 2); // small enough for the vessel, but an empty hand takes it up as well
        Put(host, asker, Spring, 12);
        var near = Put(host, asker, Spring, 6);
        Hold(host, asker, Vessel);
        var option = Assert.Single(Ask(host, asker, port).Options, o => o.Action == "pick_up");
        Assert.Equal(near.Id, option.Target);
        Assert.Contains(port.Request!.Perception.Objects, o => o.Id == near.Id); // told, not offered blind

        port.Answer(option.OptionId);
        host.World.Run(1);
        var going = new[] { asker.Activity, asker.Planned }.FirstOrDefault(a => a?.RequestId is not null);
        Assert.Equal(("pick_up", near.Id), (going?.Action, going?.TargetId));
    }

    [Theory]
    [InlineData(false, Vessel)] // off: as before
    [InlineData(true, null)] // an empty hand
    [InlineData(true, "feather")] // nothing one takes for a vessel
    public void OffOrWithoutAVesselNobodyIsOfferedToScoop(bool on, string? held)
    {
        var (host, asker, port) = World(on);
        Put(host, asker, Spring, 6);
        if (held is not null)
        {
            Hold(host, asker, held);
        }

        Assert.DoesNotContain(Ask(host, asker, port).Options, o => o.Action == "pick_up");
    }

    [Fact]
    public void WhatItBelievesOfTheThingInItsHandCountsAlsoWhenItIsWrong()
    {
        var (host, asker, port) = World();
        Put(host, asker, "pit", 1); // has no weight, so it would count as small enough for what is believed to be a vessel
        var water = Put(host, asker, Spring, 6);
        Hold(host, asker, "feather");
        asker.Beliefs.Set("feather", "container", true, 0.6);
        Assert.Equal(water.Id, Assert.Single(Ask(host, asker, port).Options, o => o.Action == "pick_up").Target);
    }

    [Fact]
    public void WhoFoundOutThatItLetsTheWaterThroughIsNotOfferedItAgain()
    {
        var (host, asker, port) = World();
        Put(host, asker, Spring, 6);
        Hold(host, asker, Vessel);
        asker.Beliefs.Set(Vessel, "waterproof", false, 1.0, KnowledgeSources.Experienced);
        Assert.DoesNotContain(Ask(host, asker, port).Options, o => o.Action == "pick_up");
    }

    [Fact]
    public void AFullVesselScoopsNoMore()
    {
        var (host, asker, port) = World();
        Put(host, asker, Spring, 6);
        Hold(host, asker, Vessel);
        var water = host.Objects.Spawn("scooped_water", asker.Position);
        host.Objects.SetHeld(water.Id, asker.Id);
        asker.Carried.Add(water.Id);
        Assert.DoesNotContain(Ask(host, asker, port).Options, o => o.Action == "pick_up");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // something lies beside the fire: an empty hand could put that in, so the hand opens nothing
    public void WhatIsInTheHandMayGoIntoAFireBesideWhichNothingLies(bool somethingThere)
    {
        var (host, asker, port) = World();
        var fire = Put(host, asker, "fire", 6);
        host.Fire.Advance(host.World); // it burns from here on: the first question goes out before the fires of its tick are looked at
        if (somethingThere)
        {
            Put(host, asker, "dry_wood", 7);
        }

        var wood = Hold(host, asker, "dry_wood");
        var options = Ask(host, asker, port).Options.Where(o => o.Action == "add_fuel").ToList();
        if (somethingThere)
        {
            Assert.Empty(options);
            return;
        }

        var option = Assert.Single(options);
        Assert.Equal(fire.Id, option.Target);
        Assert.Equal([wood.Id], option.Partners);
    }

    [Theory]
    [InlineData(3, new[] { "pick_up", "write" })]
    [InlineData(1, null)] // the data's limit
    public void AToolOpensWhatNoEmptyHandCanAndTheDataLimitHowMany(int max, string[]? expected)
    {
        var (host, asker, port) = World(max: max);
        host.SkillLevels.Restore([new SkillGain(asker.Id, host.Content.Writing.Write.Ability, 0.5)]);
        Put(host, asker, "fieldstone", 3); // painting on it needs no tool
        var wood = Put(host, asker, "dry_wood", 5);
        Put(host, asker, Spring, 6);
        Hold(host, asker, Vessel); // sharp as well
        var opened = Ask(host, asker, port).Options.Where(o => o.Action is "pick_up" or "write").ToList();
        if (expected is null)
        {
            Assert.Single(opened);
            return;
        }

        Assert.Equal(expected, opened.Select(o => o.Action).Order(StringComparer.Ordinal));
        Assert.Equal(wood.Id, opened.Single(o => o.Action == "write").Target);
    }

    /// <summary>Spawns a thing of a kind the asker already knows something about, so the free moment asks and not the unknown thing.</summary>
    private static WorldObject Put(SimulationHost host, Inhabitant asker, string type, double x)
    {
        asker.Beliefs.Set(type, "edible", false, 0.6);
        return host.Objects.Spawn(type, new Position(x, 0));
    }

    private static WorldObject Hold(SimulationHost host, Inhabitant asker, string type)
    {
        var thing = Put(host, asker, type, 0);
        host.Objects.SetHeld(thing.Id, asker.Id);
        asker.Held = thing.Id;
        return thing;
    }

    /// <summary>Holds the asker where it stands, free and content, until a question went out.</summary>
    private static DecisionRequest Ask(SimulationHost host, Inhabitant asker, Port port)
    {
        for (var i = 0; i < 600 && port.Request is null; i++)
        {
            (asker.Position, asker.Activity, asker.Planned) = (new Position(0, 0), null, null);
            foreach (var need in asker.Needs.Keys.ToList())
            {
                asker.Needs[need] = need == "fun" ? 0.9 : 1.0;
            }

            host.World.Run(1);
        }

        Assert.NotNull(port.Request);
        return port.Request;
    }

    private static (SimulationHost Host, Inhabitant Asker, Port Port) World(bool on = true, int max = 3)
    {
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        settings.HandOptions = new HandOptions { Enabled = on, Max = max };
        settings.NeedOptions!.Enabled = false;
        var port = new Port();
        var factory = new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, port, "de");
        var host = factory.Assemble(new World(11, factory.Content.Calendar));
        var model = factory.Content.InhabitantModel;
        var asker = new Inhabitant(Actor, "female", 1, new Position(0, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal), model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal), model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), model.WillToLive.Start)
        {
            LifeStage = "adult",
        };
        host.Inhabitants.Add(asker);
        return (host, asker, port);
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
