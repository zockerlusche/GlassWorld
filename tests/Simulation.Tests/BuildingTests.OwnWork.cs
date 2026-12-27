using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Inventions;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3322 (D4921, GWTL #57860): whoever built a thing knows that it did, what it made it for and whether it has tried it. With the real
/// AI only 5 of 61 chances to use an own thing were taken: the request named it like any other thing in sight.
/// </summary>
public sealed partial class BuildingTests
{
    [Fact]
    public void WhoBuiltAThingKnowsWhatForAndThatItHasNotTriedItUntilItDid()
    {
        var (host, builder, built) = BuiltAlone(41, keeps: true);
        var other = Helper(host, builder, new Position(builder.Position.X + 2, builder.Position.Z));

        var own = host.Inventions.OwnWorkOf(builder, built)!;
        Assert.Equal((Need, null, false), (own.ForNeed, own.ForIdea, own.Tried));
        Assert.Null(host.Inventions.OwnWorkOf(other, built)); // it did not build it
        Assert.Null(host.Inventions.OwnWorkOf(builder, host.Objects.All.First(o => o.Id != built.Id))); // nobody built that

        Used(host, other, built); // watching is not trying
        Assert.False(host.Inventions.OwnWorkOf(builder, built)!.Tried);
        Assert.Null(host.Inventions.OwnWorkOf(other, built));

        var before = host.World.StateHash();
        Used(host, builder, built);
        Assert.True(host.Inventions.OwnWorkOf(builder, built)!.Tried);
        Assert.NotEqual(before, host.World.StateHash());

        var loaded = JobsAfterLoad.Reload(host, EagerContent.Value, new ScriptedJobPort(), new MockDecisionPort());
        Assert.Equal([new Maker(builder.Id, true)], loaded.Inventions.Builds.Single().Makers);
    }

    [Fact]
    public void WhoHelpedToBuildIsAMakerTooButDoesNotKnowWhatForAndTriesForItself()
    {
        var decider = new EscalationPort(r => r.Options.FirstOrDefault(o => o.Action == Escalation.HelpAction)?.OptionId ?? "o99");
        var (host, port, _) = Invented(23, decisions: decider);
        host.Inventions.KeepsMakers = true;
        host.Objects.Remove(host.Objects.All.Single(o => o.TypeId == NearbyTypes[^1]).Id);
        AnswerPlan(port, Plan());
        RunUntil(host, () => host.Inventions.Builds.Single().WaitingSinceTick is not null, 3000);
        var builder = host.Inhabitants.All.Single();
        var helper = Helper(host, builder, new Position(builder.Position.X + 2, builder.Position.Z));
        var hours = host.World.Calendar.Settings.TicksPerHour;
        Awake(host, helper, () => host.Inventions.Builds.Single().Helper is not null, (int)(120 * hours));

        // As in TheHelperBuildsAlongAndBothGrowFonder: only the helper finds the missing material and works it in.
        helper.Position = new Position(builder.Position.X + (host.Inhabitants.SightRadiusM * 2), builder.Position.Z);
        host.Objects.Spawn(NearbyTypes[^1], new Position(helper.Position.X + 1, helper.Position.Z));
        Awake(host, helper, () => host.Inventions.Builds.Single().BuiltObjectId is not null, (int)(48 * hours));

        Assert.Equal([builder.Id, helper.Id], host.Inventions.Builds.Single().Makers!.Select(m => m.InhabitantId));
        var built = BuiltThing(host);
        Assert.Equal(Need, host.Inventions.OwnWorkOf(builder, built)!.ForNeed);
        var helped = host.Inventions.OwnWorkOf(helper, built)!;
        Assert.Equal((null, null, false), (helped.ForNeed, helped.ForIdea, helped.Tried));
        Assert.True(helped.Helped);
        Assert.Null(host.Inventions.OwnWorkOf(builder, built)!.Helped); // its own building, with or without a known reason

        Used(host, helper, built);
        Assert.True(host.Inventions.OwnWorkOf(helper, built)!.Tried);
        Assert.False(host.Inventions.OwnWorkOf(builder, built)!.Tried);
    }

    [Fact]
    public void WithoutTheSwitchNothingIsKeptAndOfAnOldBuildingNothingIsClaimedAboutTrying()
    {
        var (host, builder, built) = BuiltAlone(41, keeps: false);
        Assert.Null(host.Inventions.Builds.Single().Makers);

        // Switched on later (an old save): it still knows that it built it and what for, but not whether it tried it.
        host.Inventions.KeepsMakers = true;
        Used(host, builder, built);
        Assert.Null(host.Inventions.Builds.Single().Makers);
        var own = host.Inventions.OwnWorkOf(builder, built)!;
        Assert.Equal((Need, null), (own.ForNeed, own.Tried));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public void TheRequestTellsItOnlyWithTheSwitchAndOnlyOfTheOwnThing(bool? told)
    {
        var (host, builder, built) = BuiltAlone(41, keeps: true);
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(EagerContent.Value, "decider", "settings.json")));
        Assert.False(settings.OwnWorkInRequest); // switched on with the measured prompt
        settings.OwnWorkInRequest = told;
        var loaded = StateCodec.Restore(new SimulationHostFactory(ContentSet.Load(EagerContent.Value), settings, new MockDecisionPort(), "de", new ScriptedJobPort()), StateCodec.Capture(host));
        Assert.Equal(told == true, loaded.Inventions.KeepsMakers);

        var who = loaded.Inhabitants.Get(builder.Id);
        who.Position = built.Position;
        loaded.Objects.Spawn("red_berry", new Position(built.Position.X + 1, built.Position.Z)); // unknown: it asks about it
        var (from, json) = (loaded.Decisions.Log.Entries.Count, (string?)null);
        for (var i = 0; i < 2000 && json is null; i++)
        {
            foreach (var need in who.Needs.Keys.ToList())
            {
                who.Needs[need] = 1.0;
            }

            loaded.World.Step();
            json = loaded.Decisions.Log.Entries.Skip(from).FirstOrDefault(e => e.Kind == DecisionLogKind.Request && e.Json.Contains(built.Id, StringComparison.Ordinal))?.Json;
        }

        Assert.NotNull(json);
        Assert.Empty(ContractValidator.Validate("decision-request", json));
        var objects = ContractSerializer.Deserialize<DecisionRequest>(json).Perception.Objects;
        Assert.All(objects.Where(o => o.Id != built.Id), o => Assert.Null(o.OwnWork));
        var own = objects.Single(o => o.Id == built.Id).OwnWork;
        if (told == true)
        {
            Assert.Equal((Need, (bool?)false), (own!.ForNeed, own.Tried));
        }
        else
        {
            Assert.Null(own);
            Assert.DoesNotContain("own_work", json, StringComparison.Ordinal);
        }
    }

    /// <summary>A world in which its only inhabitant invented a thing out of a lack and built it alone.</summary>
    private static (SimulationHost Host, Inhabitant Builder, WorldObject Built) BuiltAlone(ulong seed, bool keeps)
    {
        var (host, port, _) = Invented(seed);
        host.Inventions.KeepsMakers = keeps;
        AnswerPlan(port, Plan());
        RunUntil(host, () => host.Inventions.Builds.Single().BuiltObjectId is not null, 3000);
        return (host, host.Inhabitants.All.Single(), BuiltThing(host));
    }

    private static WorldObject BuiltThing(SimulationHost host)
    {
        Assert.True(host.Objects.TryGet(host.Inventions.Builds.Single().BuiltObjectId!, out var built));
        return built;
    }

    /// <summary>What the core reports when somebody has used a thing.</summary>
    private static void Used(SimulationHost host, Inhabitant who, WorldObject thing) =>
        host.Inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionFinished, host.World.Tick, who.Id, Build.UseAction, thing.Id));
}
