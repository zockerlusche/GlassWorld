using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3266 (GWTL #55629, #57277): going to a place it remembers as an option of the decider. The routine does it since A3261, the decider could
/// only wander at random. Offered is the place the routine would look at too, for a need clearly low, while nothing in sight is believed to
/// help; told is only what the inhabitant remembers and believes, never what is there now. Checked again when the answer comes.
/// </summary>
public sealed class RememberedPlaceOptionTests
{
    private const string Actor = "inh-000001";
    private const string Spring = "spring_water";
    private const string Bush = "berry_bush";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void TheShippedDataHasItOffUntilItIsMeasured()
    {
        var places = Settings(null).RememberedPlaces;
        Assert.NotNull(places);
        Assert.False(places.Enabled);
        Assert.Equal(0.5, places.NeedBelow);
        Assert.Equal(2, places.Max);
    }

    [Fact]
    public void OfferedIsTheRoutinesPlaceOnlyWhileTheNeedIsLowAndNothingInSightHelps()
    {
        var (host, asker) = World(true);
        var near = Remember(host, asker, Spring, new Position(80, 0));
        Remember(host, asker, Spring, new Position(-200, 0));
        Assert.Equal(near.Id, Assert.Single(Places(host, asker)).ThingId);

        asker.Needs["thirst"] = 0.5;
        Assert.Empty(Places(host, asker));
        asker.Needs["thirst"] = 0.4;

        // A child follows the grown-ups, as in the routine's search.
        asker.LifeStage = "child";
        Assert.Empty(Places(host, asker));
        asker.LifeStage = "adult";

        // The search the routine has given up for now is not offered either.
        asker.SearchSince["thirst"] = -1_000_000;
        Assert.Empty(Places(host, asker));
        asker.SearchSince.Clear();
        Assert.Single(Places(host, asker));

        // It stands there: nothing to go to at the near one, so the far one leads.
        asker.Position = new Position(79, 0);
        Assert.Empty(Places(host, asker)); // the near one is in sight and helps
        host.Objects.Remove(near.Id);
        Assert.NotEqual(near.Id, Assert.Single(Places(host, asker)).ThingId);
    }

    [Fact]
    public void TheMostPressingNeedComesFirstEachThingOnceAndNeverMoreThanTheDataSay()
    {
        var (host, asker) = World(true);
        var spring = Remember(host, asker, Spring, new Position(80, 0));
        var bush = Remember(host, asker, Bush, new Position(-80, 0));
        asker.Beliefs.Set(Bush, "edible", true, 0.9);
        asker.Needs["hunger"] = 0.2;
        Assert.Equal([bush.Id, spring.Id], Places(host, asker).Select(p => p.ThingId));
        Assert.Equal(bush.Id, Assert.Single(host.Inhabitants.RememberedTargets(host.World, asker, 0.5, 1)).ThingId);

        // One thing it believes to help both needs is one place.
        asker.Places.Remove(spring.Id);
        asker.Beliefs.Set(Bush, "drinkable", true, 0.9);
        Assert.Equal(bush.Id, Assert.Single(Places(host, asker)).ThingId);
    }

    [Fact]
    public void TheOptionSaysWhatItRemembersAndBelievesNeverWhatIsThere()
    {
        var port = new Port();
        var (host, asker) = World(true, port);
        var spring = Remember(host, asker, Spring, new Position(80, 0));
        host.Objects.Remove(spring.Id); // gone by now - it cannot know
        var option = Asked(host, asker, port);
        Assert.Equal("wander", option.Action);
        Assert.Null(option.Target);
        Assert.Equal(Spring, option.Remembered!.Type);
        Assert.InRange(option.Remembered.DistanceM, 75, 85);
        Assert.Equal("east", option.Remembered.Direction);
        Assert.Contains(option.Remembered.KnownProperties, k => k.Property == "drinkable" && k.Value);
        Assert.Contains(port.Request!.Options, o => o.Action == "wander" && o.Remembered is null); // looking around stays an option
    }

    [Fact]
    public void WithoutTheSwitchTheRequestIsAsBefore()
    {
        var port = new Port { Any = true };
        var (host, asker) = World(false, port);
        Remember(host, asker, Spring, new Position(80, 0));
        Ask(host, asker, port);
        Assert.NotNull(port.Request);
        Assert.DoesNotContain(port.Request.Options, o => o.Remembered is not null);
        Assert.DoesNotContain("\"remembered\":", port.Json, StringComparison.Ordinal);
    }

    [Fact]
    public void ChosenItWalksToItsMemoryAndForgetsAnEmptyPlaceThere()
    {
        var port = new Port();
        var (host, asker) = World(true, port);
        var spot = new Position(60, 0);
        var spring = Remember(host, asker, Spring, spot);
        host.Objects.Remove(spring.Id);
        Asked(host, asker, port);
        port.Answer();
        host.World.Run(1);
        var going = new[] { asker.Activity, asker.Planned }.FirstOrDefault(a => a?.RequestId is not null);
        Assert.Equal("wander", going?.Action);
        Assert.Null(going?.TargetId);
        Assert.Equal(spot, going?.Destination);

        for (var i = 0; i < 2000 && asker.Places.ContainsKey(spring.Id); i++)
        {
            host.World.Run(1);
        }

        Assert.DoesNotContain(spring.Id, asker.Places.Keys);
        Assert.True(asker.Position.X > 40, $"it went to where it remembers the spring, not to {asker.Position}");
    }

    [Fact]
    public void ForgottenBeforeTheAnswerComesTheAnswerIsDroppedWithItsReason()
    {
        var port = new Port();
        var (host, asker) = World(true, port);
        var spring = Remember(host, asker, Spring, new Position(80, 0));
        host.Objects.Remove(spring.Id);
        Asked(host, asker, port);
        asker.Places.Remove(spring.Id);
        port.Answer();
        host.World.Run(1);
        Assert.Contains(host.Decisions.Log.Entries, e => e.Kind == DecisionLogKind.Discarded && e.Note == ReplayNotes.RememberedPlaceGone);
        Assert.DoesNotContain(new[] { asker.Activity, asker.Planned }, a => a?.RequestId is not null);
    }

    [Fact]
    public void AnOpenQuestionKeepsItsPlaceOverSavingAndLoading()
    {
        var port = new Port();
        var (host, asker) = World(true, port);
        var spring = Remember(host, asker, Spring, new Position(80, 0));
        var option = Asked(host, asker, port);
        var path = Path.Combine(Path.GetTempPath(), $"gw-a3266-{Guid.NewGuid():N}.sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var loaded = StateCodec.Restore(Factory(true, new Port()), SaveGameStore.Load(path));
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
            Assert.Contains(loaded.Decisions.CaptureState().Questions, q => q.RememberedOf(option.OptionId) == spring.Id);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static IReadOnlyList<(string Action, string ThingId, PlaceMemory Place)> Places(SimulationHost host, Inhabitant asker) =>
        host.Inhabitants.RememberedTargets(host.World, asker, 0.5, 8);

    private static WorldObject Remember(SimulationHost host, Inhabitant asker, string kind, Position at)
    {
        var thing = host.Objects.Spawn(kind, at);
        asker.RememberPlace(thing.Id, new PlaceMemory(kind, at, host.World.Tick), 64);
        return thing;
    }

    /// <summary>Holds the inhabitant where it stands, thirsty and free, until a question goes out the port takes.</summary>
    private static void Ask(SimulationHost host, Inhabitant asker, Port port)
    {
        for (var i = 0; i < 600 && port.Request is null; i++)
        {
            (asker.Position, asker.Activity, asker.Planned) = (new Position(0, 0), null, null);
            foreach (var need in asker.Needs.Keys.ToList())
            {
                asker.Needs[need] = need switch { "thirst" => 0.4, "fun" => 0.9, _ => 1.0 }; // at full fun nobody is offered to wander
            }

            host.World.Run(1);
        }
    }

    private static Option Asked(SimulationHost host, Inhabitant asker, Port port)
    {
        Ask(host, asker, port);
        Assert.True(port.Request is not null, $"no question offered the remembered place; asked: {string.Join(" | ", port.Asked)}; places {string.Join(",", asker.Places.Keys)}; "
            + $"now {string.Join(",", Places(host, asker).Select(p => p.Action + " " + p.ThingId))}; thirst {asker.Needs["thirst"]:0.00}; at {asker.Position}; tick {host.World.Tick}");
        return port.Request!.Options.Single(o => o.Remembered is not null);
    }

    private static DeciderSettings Settings(bool? on)
    {
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        if (on is { } enabled)
        {
            settings.RememberedPlaces!.Enabled = enabled;
        }

        return settings;
    }

    private static SimulationHostFactory Factory(bool on, IDecisionPort port) => new(ContentSet.Load(ContentDirectory), Settings(on), port, "de");

    private static (SimulationHost Host, Inhabitant Asker) World(bool on, IDecisionPort? port = null)
    {
        var factory = Factory(on, port ?? new Port());
        var host = factory.Assemble(new World(11, factory.Content.Calendar));
        var model = factory.Content.InhabitantModel;
        var needs = model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal);
        needs["thirst"] = 0.4;
        var asker = new Inhabitant(Actor, "female", 1, new Position(0, 0), needs, model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal), model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), model.WillToLive.Start)
        {
            LifeStage = "adult",
        };
        host.Inhabitants.Add(asker);
        asker.Beliefs.Set(Spring, "drinkable", true, 1.0);
        return (host, asker);
    }

    /// <summary>Keeps the first question that offers a remembered place (or any) and answers it with that option when told to.</summary>
    private sealed class Port : IDecisionPort
    {
        private readonly List<PortMessage> _ready = [];

        public bool Any { get; init; }

        public DecisionRequest? Request { get; private set; }

        public string Json { get; private set; } = string.Empty;

        /// <summary>Every question sent, for the message of a red test.</summary>
        public List<string> Asked { get; } = [];

        public void Send(string requestId, string requestJson)
        {
            var request = ContractSerializer.Deserialize<DecisionRequest>(requestJson);
            Asked.Add($"{request.Tick} {request.Occasion}: {string.Join(",", request.Options.Select(o => o.Action))}");
            if (Request is null && (Any || request.Options.Any(o => o.Remembered is not null)))
            {
                (Request, Json) = (request, requestJson);
            }
        }

        public void Answer() => _ready.Add(new PortMessage(Request!.RequestId, ContractSerializer.Serialize(new DecisionResponse
        {
            ContractVersion = ContractInfo.Version,
            RequestId = Request.RequestId,
            Tick = Request.Tick,
            OptionId = Request.Options.Single(o => o.Remembered is not null).OptionId,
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
