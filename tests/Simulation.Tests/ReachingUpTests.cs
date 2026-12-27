using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3321 (GWTL #57785/#58373): how high one gets comes from the own body, and a long stiff thing in the hand gets further up. What it gets
/// at falls to the ground. The core tells nobody: only who found it out or was told counts on it. Both are switched off in the data.
/// </summary>
public sealed class ReachingUpTests
{
    private const string Property = "reaches_up";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<string> SwitchedOn = new(CopyWithBothOn);

    [Fact]
    public void SwitchedOffEverybodyReachesTheSameAndAThingInTheHandChangesNothing()
    {
        var (host, who, high, events) = Island(ContentDirectory);
        Assert.All(host.Inhabitants.All, one => Assert.Equal(host.Content.InhabitantModel.Reach!.HeightCm, host.Inhabitants.HandReachCm(one)));
        Hold(host, who, "driftwood");
        Try(host, who, high);
        Assert.Contains(events, e => e.Kind == InhabitantsSystem.OutOfReach && e.TargetId == high.Id && e.Detail == InhabitantsSystem.TooHigh);
        Assert.DoesNotContain(events, e => e.Kind == InhabitantsSystem.KnockedDown);
        Assert.True(host.Map!.AboveCm(high.Id) > 0, "it still hangs");
    }

    [Fact]
    public void WithALongStiffThingTheFruitFallsAndItKnowsWhatThatKindOfThingIsGoodFor()
    {
        var (host, who, high, events) = Island(SwitchedOn.Value);
        var pole = Hold(host, who, "driftwood");
        Assert.False(who.Beliefs.TryGet("driftwood", Property, out _), "nobody told it");
        Try(host, who, high);

        var knocked = Assert.Single(events, e => e.Kind == InhabitantsSystem.KnockedDown);
        Assert.Equal((high.Id, "apple", "driftwood"), (knocked.TargetId, knocked.TargetType, knocked.Detail));
        Assert.DoesNotContain(events, e => e.Kind == InhabitantsSystem.OutOfReach);
        Assert.True(host.Objects.TryGet(high.Id, out _), "it was not eaten by the try, it lies there");
        Assert.Equal(0, host.Map!.AboveCm(high.Id));
        Assert.Null(host.Objects.HeldBy(high.Id));
        Assert.Equal(pole.Id, who.Held);
        Assert.True(who.Beliefs.TryGet("driftwood", Property, out var belief) && belief.Value);
        Assert.Equal(KnowledgeSources.Experienced, belief.Source);
        Assert.Empty(who.Unreached);
    }

    [Fact]
    public void ALongThingThatIsNotStiffDoesNotHelp()
    {
        var (host, who, high, events) = Island(SwitchedOn.Value);
        Hold(host, who, "reed");
        Try(host, who, high);
        Assert.Contains(events, e => e.Kind == InhabitantsSystem.OutOfReach && e.TargetId == high.Id);
        Assert.DoesNotContain(events, e => e.Kind == InhabitantsSystem.KnockedDown);
        Assert.False(who.Beliefs.TryGet("reed", Property, out _));
    }

    [Fact]
    public void WhatHungTooHighStaysSoWithAThingInTheHandUntilItKnows()
    {
        // GWTL #58373 (2): the core must not betray it - taking up a stick alone changes nothing for what one remembers.
        var (host, who, high, _) = Island(SwitchedOn.Value);
        Try(host, who, high);
        Assert.Single(who.Unreached);
        Hold(host, who, "driftwood");
        var unknowing = Score(host, who, high);
        who.Beliefs.Set("driftwood", Property, true, 0.4, KnowledgeSources.Guessed);
        Assert.Equal(unknowing, Score(host, who, high), 6);
        who.Beliefs.Set("driftwood", Property, true, 0.9);
        var knowing = Score(host, who, high);
        Assert.Equal(knowing * host.Content.Brain.Weights.Repetition!.OutOfReach!.Weight, unknowing, 6);
    }

    [Fact]
    public void WhoKnowsItTeachesAnotherAndForThatOneItNoLongerHangsTooHigh()
    {
        // GWTL #58390 (4): what one found out wanders on - told by another, it lifts what one remembers as too high.
        var (host, who, high, events) = Island(SwitchedOn.Value);
        Try(host, who, high);
        Assert.Single(who.Unreached);
        Hold(host, who, "driftwood");
        var before = Score(host, who, high);

        var teller = host.Inhabitants.All.First(o => o.Id != who.Id);
        teller.Beliefs.Set("driftwood", Property, true, 1.0);
        var passed = InhabitantsSystem.PassableBelief(host.Content.Knowledge, teller, who, "teach");
        Assert.Equal(("driftwood", Property), (passed?.TypeId, passed?.PropertyId));
        teller.Position = who.Position;
        (teller.Activity, teller.Planned) = (new Activity("teach", who.Id, who.Position, null), null);
        for (var i = 0; i < 200 && !who.Beliefs.TryGet("driftwood", Property, out _); i++)
        {
            host.World.Step();
        }

        Assert.True(who.Beliefs.TryGet("driftwood", Property, out var heard) && heard.Value, "it was told");
        Assert.Equal((KnowledgeSources.Heard, teller.Id), (heard.Source, heard.ToldBy));
        Assert.DoesNotContain(events, e => e.Kind == InhabitantsSystem.KnockedDown);

        // The remembered 'too high' weighed the apple down to the data's share (0.05); now it weighs in full again.
        var weight = host.Content.Brain.Weights.Repetition!.OutOfReach!.Weight;
        Assert.InRange(Score(host, who, high), before / weight * 0.5, before / weight * 2);
    }

    [Fact]
    public void ASmallOneReachesLessHighThanAGrownUp()
    {
        var (host, who, _, _) = Island(SwitchedOn.Value);
        var permille = host.Content.InhabitantModel.Reach!.ByBody!.PermilleOfHeight;
        var stages = host.Inhabitants.Looks!.AgeStages;
        int At(string stage)
        {
            who.Appearance = who.Appearance! with { AgeStage = stage };
            Assert.Equal((int)(who.Appearance.HeightCm * stages.Single(s => s.Id == stage).Scale * permille / 1000), host.Inhabitants.HandReachCm(who));
            return host.Inhabitants.HandReachCm(who);
        }

        Assert.True(At("baby") < At("child"));
        Assert.True(At("child") < At("youth"));
        Assert.True(At("youth") < At("adult"));
    }

    // The start island: one stands 5 m from an apple that hangs above its hands, but not above a driftwood in its hand.
    private static (SimulationHost Host, Inhabitant Who, WorldObject High, List<WorldEvent> Events) Island(string content)
    {
        var host = SimulationHost.CreateGeneratedWorld(content, 23, new SilentPort(), "de", "start_island");
        host.World.Run(1);
        var routes = host.Inhabitants.Routes!;
        var who = host.Inhabitants.All.First();
        who.Traits["patience"] = 1.0;
        var hands = Math.Max(host.Inhabitants.HandReachCm(who), host.Content.InhabitantModel.Reach!.HeightCm);
        var further = host.Content.Objects.Params("driftwood").LengthCm!.Value * host.Content.InhabitantModel.Reach.WithHeld!.LengthPermille / 1000;
        foreach (var high in host.Objects.All.Where(o => o.TypeId == "apple" && host.Map!.AboveCm(o.Id) is var above && above > hands && above <= host.Inhabitants.HandReachCm(who) + further))
        {
            var spot = new Position(high.Position.X + 5, high.Position.Z);
            if (routes.Standable(spot) && routes.Connected(spot, high.Position))
            {
                who.Position = spot;
                who.Needs["hunger"] = 0.2;
                (who.Activity, who.Planned) = (new Activity("idle", null, spot, 10_000), null);
                var events = new List<WorldEvent>();
                host.Inhabitants.Reported += e =>
                {
                    if (e.InhabitantId == who.Id)
                    {
                        events.Add(e);
                    }
                };
                return (host, who, high, events);
            }
        }

        throw new InvalidOperationException("no apple between the hands and the driftwood");
    }

    private static WorldObject Hold(SimulationHost host, Inhabitant who, string typeId)
    {
        var thing = host.Objects.Spawn(typeId, who.Position);
        host.Objects.SetHeld(thing.Id, who.Id);
        who.Held = thing.Id;
        return thing;
    }

    private static void Try(SimulationHost host, Inhabitant who, WorldObject target)
    {
        var at = who.Position;
        (who.Activity, who.Planned) = (new Activity("eat", target.Id, target.Position, null), null);
        for (var i = 0; i < 200 && who.Activity is { } a && a.TargetId == target.Id; i++)
        {
            host.World.Step();
        }

        Assert.False(who.Activity is { } still && still.TargetId == target.Id, "the try did not end");
        (who.Position, who.Needs["hunger"]) = (at, 0.2);
        (who.Activity, who.Planned) = (new Activity("idle", null, at, 10_000), null);
    }

    // What eating that thing weighs for the routine as soon as it chooses.
    private static double Score(SimulationHost host, Inhabitant who, WorldObject target)
    {
        double? seen = null;
        host.Inhabitants.ChoiceSeen = (one, all, _) =>
        {
            if (ReferenceEquals(one, who))
            {
                seen ??= all.Where(o => o.Action == "eat" && o.TargetId == target.Id).Select(o => (double?)o.Score).Max();
            }
        };
        var at = who.Position;
        who.Needs["hunger"] = 0.2;
        for (var tick = 0; tick < 5 && seen is null; tick++)
        {
            (who.Activity, who.Planned) = (null, null);
            host.World.Step();
        }

        host.Inhabitants.ChoiceSeen = null;
        (who.Position, who.Activity, who.Planned) = (at, new Activity("idle", null, at, 10_000), null);
        Assert.NotNull(seen);
        return seen.Value;
    }

    private static string CopyWithBothOn()
    {
        var copy = Path.Combine(Path.GetTempPath(), "gw-reach-content-" + Guid.NewGuid().ToString("N"));
        foreach (var file in Directory.GetFiles(ContentDirectory, "*.json", SearchOption.AllDirectories))
        {
            var target = Path.Combine(copy, Path.GetRelativePath(ContentDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        var model = Path.Combine(copy, "inhabitants", "model.json");
        var text = File.ReadAllText(model);
        foreach (var part in new[] { "by_body", "with_held" })
        {
            var off = $"\"{part}\": {{ \"enabled\": false";
            Assert.Contains(off, text, StringComparison.Ordinal);
            text = text.Replace(off, $"\"{part}\": {{ \"enabled\": true", StringComparison.Ordinal);
        }

        File.WriteAllText(model, text);
        return copy;
    }

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
