using System.Globalization;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3269 (D4869, GWTL #55984/#57235): the next invention and plan job for the same need tell what the inhabitant made for it before
/// and what it found out about it itself - only what it had expected of the thing, only tried or seen, never the core's measure.
/// </summary>
public sealed partial class BuildingTests
{
    private const string Holds = "container";

    [Fact]
    public void TheNextJobsForTheSameNeedTellWhatItMadeBeforeAndFoundOut()
    {
        var (host, port, typeId) = Built(41);
        var maker = host.Inhabitants.All.Single();
        maker.Beliefs.Set(typeId, Holds, false, 1, KnowledgeSources.Experienced, null, host.World.Tick);
        var first = Assert.Single(port.Submitted, j => j.Kind == JobKind.Invention);
        Assert.Null(first.Payload.Invention!.Earlier);
        Assert.Null(port.Submitted.First(j => j.Kind == JobKind.Build_plan).Payload.BuildPlan!.Earlier);
        Assert.DoesNotContain("\"earlier\"", port.Json[first.RequestId], StringComparison.Ordinal);

        var trigger = Content.Value.Inventions.Settings.Trigger;
        var ticks = (trigger.CooldownHours + trigger.HoursBelow + 2) * host.World.Calendar.Settings.TicksPerHour;
        for (var i = 0; i < ticks && port.Submitted.Count(j => j.Kind == JobKind.Invention) < 2; i++)
        {
            // The same lack goes on for days; nothing else becomes the greater one meanwhile.
            foreach (var need in maker.Needs.Keys.ToList())
            {
                maker.Needs[need] = need == Need ? 0 : 1;
            }

            host.World.Step();
        }

        Assert.Equal(2, port.Submitted.Count(j => j.Kind == JobKind.Invention));
        var second = port.Submitted.Last(j => j.Kind == JobKind.Invention);
        Assert.Equal(Need, second.Payload.Invention!.Want);
        Assert.Empty(ContractValidator.Validate("generation-job", port.Json[second.RequestId]));
        IsTheFailedBowl(second.Payload.Invention.Earlier, typeId);

        // It has moved on meanwhile: the new thing is made of something it sees now, else the core refuses it.
        var approved = Approved(second);
        var next = approved.Result!.Invention!.Invention!;
        next.Materials = [second.Payload.Invention.Materials.First(m => m.Type != typeId).Type];
        foreach (var step in next.Steps)
        {
            step.Materials = [.. next.Materials];
        }

        port.Answer(second, approved);
        host.World.Step();
        Assert.True(
            port.Submitted.Count(j => j.Kind == JobKind.Build_plan) == 2,
            "no second plan job; job log: " + string.Join(" | ", host.Inventions.Log.Entries.Select(e => $"{e.Kind}:{e.Note}")));
        var plan = port.Submitted.Last(j => j.Kind == JobKind.Build_plan);
        Assert.Empty(ContractValidator.Validate("generation-job", port.Json[plan.RequestId]));
        IsTheFailedBowl(plan.Payload.BuildPlan!.Earlier, typeId); // the thing to be built now is not among them
    }

    [Theory]
    [InlineData(KnowledgeSources.Experienced, true, true)]
    [InlineData(KnowledgeSources.Seen, true, true)]
    [InlineData(KnowledgeSources.Experienced, false, true)]
    [InlineData(KnowledgeSources.Heard, false, false)]
    [InlineData(KnowledgeSources.Guessed, true, false)]
    [InlineData(KnowledgeSources.Read, false, false)]
    [InlineData(KnowledgeSources.Voice, false, false)]
    public void OnlyWhatItTriedOrSawItselfIsTold(string source, bool value, bool told)
    {
        var (host, _, typeId) = Built(42);
        var maker = host.Inhabitants.All.Single();
        maker.Beliefs.Set(typeId, Holds, value, 0.9, source, null, host.World.Tick);

        var earlier = host.Inventions.EarlierFor(maker, Need);
        if (!told)
        {
            Assert.Null(earlier);
            return;
        }

        var noticed = Assert.Single(Assert.Single(earlier!).Noticed);
        Assert.Equal((Holds, value, source), (noticed.Property, noticed.Value, noticed.Source.ToString().ToLower(CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void WhatItNeverExpectedAnotherNeedAndAnUnfinishedThingAreNotTold()
    {
        var (host, port, typeId) = Invented(43);
        var maker = host.Inhabitants.All.Single();
        maker.Beliefs.Set(typeId, Holds, false, 1, KnowledgeSources.Experienced, null, host.World.Tick);
        Assert.Null(host.Inventions.EarlierFor(maker, Need)); // not built yet

        AnswerPlan(port, Plan());
        RunUntil(host, () => host.Inventions.Builds.Single().BuiltObjectId is not null, 3000);
        maker.Beliefs.Set(typeId, Holds, false, 1, KnowledgeSources.Experienced, null, host.World.Tick);
        maker.Beliefs.Set(typeId, "hard", true, 1, KnowledgeSources.Experienced, null, host.World.Tick);
        Assert.Equal(Holds, Assert.Single(Assert.Single(host.Inventions.EarlierFor(maker, Need)!).Noticed).Property);
        Assert.Null(host.Inventions.EarlierFor(maker, "warmth"));
    }

    [Fact]
    public void WhatItMadeBeforeIsToldTheSameAfterLoading()
    {
        var (host, _, typeId) = Built(44);
        var maker = host.Inhabitants.All.Single();
        maker.Beliefs.Set(typeId, Holds, false, 1, KnowledgeSources.Experienced, null, host.World.Tick);
        var loaded = JobsAfterLoad.Reload(host, EagerContent.Value, new ScriptedJobPort(), new MockDecisionPort());

        IsTheFailedBowl(loaded.Inventions.EarlierFor(loaded.Inhabitants.All.Single(), Need), typeId);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
    }

    private static (SimulationHost Host, ScriptedJobPort Port, string TypeId) Built(ulong seed)
    {
        var (host, port, typeId) = Invented(seed);
        AnswerPlan(port, Plan());
        RunUntil(host, () => host.Inventions.Builds.Single().BuiltObjectId is not null, 3000);
        return (host, port, typeId);
    }

    private static void IsTheFailedBowl(IEnumerable<EarlierThing>? earlier, string typeId)
    {
        var thing = Assert.Single(earlier!);
        Assert.Equal(typeId, thing.Type);
        Assert.Equal(Invention().Name.De, thing.Label!.De);
        Assert.Equal([NearbyTypes[0]], thing.MadeOf.Select(m => m.Type));
        var noticed = Assert.Single(thing.Noticed);
        Assert.Equal((Holds, false, KnowledgeSource.Experienced), (noticed.Property, noticed.Value, noticed.Source));
    }
}
