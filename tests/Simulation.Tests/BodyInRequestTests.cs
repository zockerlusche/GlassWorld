using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3316 (GWTL #57740): the request says how warm it feels to the inhabitant and what it wears, by its own belief. The contract had
/// both since B2540, the core filled neither (D4896): with the warmth need at its floor nobody could notice that a fur helps.
/// </summary>
public sealed class BodyInRequestTests
{
    private const string Wrap = "test_wrap";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void InFrostAFurMakesItFeelWarmerInTheRequestAndTheBeliefAboutItIsTold()
    {
        var (bare, _) = Request(true, null);
        var (furred, json) = Request(true, Wrap);

        Assert.True(bare.FeltTemperatureC < 0, $"it should freeze: {bare.FeltTemperatureC}");
        Assert.Equal(bare.FeltTemperatureC!.Value + 6.0, furred.FeltTemperatureC!.Value, 1); // body data worn.warm_tenth_c = 60

        // The need cannot say it: it stands at its floor with and without the fur.
        Assert.Equal(Warmth(bare), Warmth(furred), 3);

        var item = Assert.Single(furred.Worn!);
        Assert.Equal(("body", Wrap), (item.Slot, item.TypeId));
        Assert.Equal(["soft", "wearable"], item.Properties); // the surest belief first; what it thinks it is not stays out
        Assert.DoesNotContain("insulating", json, StringComparison.Ordinal); // the truth it does not know (B2543)
        Assert.Null(item.Label); // the data name the type
    }

    [Fact]
    public void WearingNothingSaysNothingAboutClothes()
    {
        var (state, json) = Request(true, null);
        Assert.Null(state.Worn);
        Assert.DoesNotContain("\"worn\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutTheSwitchTheRequestIsAsBefore()
    {
        Assert.False(Settings().BodyInRequest!.Enabled); // switched on with the measured prompt (GWTL #57740)
        foreach (var wear in new[] { null, Wrap })
        {
            var (state, json) = Request(false, wear);
            Assert.Null(state.FeltTemperatureC);
            Assert.Null(state.Worn);
            Assert.Equal(json, Request(null, wear).Json); // without the data at all: the same text
        }
    }

    private static double Warmth(InhabitantState state) => state.Needs.Single(n => n.Need == "warmth").Value;

    private static DeciderSettings Settings() =>
        ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));

    /// <summary>The first request of an inhabitant in a frozen world that wears <paramref name="wear"/>; <paramref name="told"/> null = no data for the switch.</summary>
    private static (InhabitantState State, string Json) Request(bool? told, string? wear)
    {
        var content = ContentSet.Load(ContentDirectory);
        foreach (var climate in content.WorldGen.Climates.Values)
        {
            climate.Weather.Temperature.BaseTenthC -= 300;
        }

        var settings = Settings();
        settings.BodyInRequest = told is { } on ? new BodyInRequest { Enabled = on, WornSlot = "body" } : null;
        var host = new SimulationHostFactory(content, settings, new MockDecisionPort(), "de").Assemble(new World(41, content.Calendar), "start_island");
        host.Types.Register(Wrap, ["wearable", "insulating", "crafted", "portable", "soft"]);
        var start = host.Map!.Island.Starts[0];
        var at = host.Map.CentreOf(start.X, start.Z);
        host.Inhabitants.SpawnStartInhabitants(host.World, [at], 1);
        var who = host.Inhabitants.All.Single();
        foreach (var need in who.Needs.Keys.ToList())
        {
            who.Needs[need] = need == "warmth" ? 0.3 : 1.0;
        }

        who.Beliefs.Set(Wrap, "wearable", true, 0.6);
        who.Beliefs.Set(Wrap, "soft", true, 0.9);
        who.Beliefs.Set(Wrap, "edible", false, 1.0);
        if (wear is not null)
        {
            var thing = host.Objects.Spawn(wear, at);
            host.Objects.SetHeld(thing.Id, who.Id);
            who.Worn = thing.Id;
        }

        host.Objects.Spawn("red_berry", new Position(at.X + 1, at.Z)); // unknown: it asks about it
        for (var i = 0; i < 120; i++)
        {
            host.World.Step();
            if (host.Decisions.Log.Entries.FirstOrDefault(e => e.Kind == DecisionLogKind.Request) is { } entry)
            {
                return (ContractSerializer.Deserialize<DecisionRequest>(entry.Json).Inhabitant, entry.Json);
            }
        }

        throw new InvalidOperationException("no question asked");
    }
}
