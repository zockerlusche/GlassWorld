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
/// D1017 G1 (B2707): knowledge fades when it is not used - weaker by the day, forgotten below the data's limit (kept,
/// never deleted), as sure as before once it is used again. Every number is read from the data.
/// </summary>
public sealed class ForgettingTests
{
    private const string Thing = "pyrite";
    private const string Property = "hard";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));

    [Fact]
    public void AHeardBeliefGrowsWeakerByTheDayAndIsForgottenBelowTheLimitButKept()
    {
        var (host, a) = World();
        var forgetting = Content.Value.Knowledge.Forgetting!;
        var decay = forgetting.DecayPerDay[KnowledgeSources.Heard];
        a.Beliefs.Set(Thing, Property, true, 0.8, KnowledgeSources.Heard, null, 0);
        var day = host.World.Calendar.TicksPerDay;

        // The fifth day's start is the step after five days of ticks.
        Live(host, (day * 5) + 1);
        Assert.True(a.Beliefs.TryGet(Thing, Property, out var weaker));
        Assert.Equal(0.8 * (1 - (decay * 5)), weaker.Confidence, 9);

        // Long unused: below the limit it leaves the mind, and is kept as it was.
        var days = (int)Math.Ceiling((1 - forgetting.ForgottenBelow) / decay) + 1;
        Live(host, day * (days - 5));
        Assert.False(a.Beliefs.TryGet(Thing, Property, out _));
        var kept = Assert.Single(host.Forgetting.Forgotten, f => f.InhabitantId == a.Id && f.TypeId == Thing);
        Assert.Equal((true, 0.8, KnowledgeSources.Heard), (kept.Value, kept.Confidence, kept.Source));
    }

    [Fact]
    public void ActingOnAThingOfItsKindMakesAFadingBeliefAsSureAsBefore()
    {
        var (host, a) = World();
        a.Beliefs.Set(Thing, Property, true, 0.8, KnowledgeSources.Heard, null, 0);
        Live(host, host.World.Calendar.TicksPerDay * 3);
        Assert.True(a.Beliefs.TryGet(Thing, Property, out var weaker) && weaker.Confidence < 0.8);

        host.Inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionFinished, host.World.Tick, a.Id, "inspect", null) { TargetType = Thing });
        Assert.True(a.Beliefs.TryGet(Thing, Property, out var again));
        Assert.Equal(0.8, again.Confidence, 9);

        // Used just now: the next day it has hardly faded.
        Live(host, host.World.Calendar.TicksPerDay);
        Assert.True(a.Beliefs.TryGet(Thing, Property, out var next) && next.Confidence > weaker.Confidence);
    }

    [Fact]
    public void WhatIsReadAgainStartsFreshAndIsNotPulledBackToTheOldBelief()
    {
        // A2837 (D3723 B1): reading writes the belief without knowledge_gained (WritingSystem) - the forgetting kept the old
        // belief's (original, used) and the next day pulled the read one back to the old certainty. A belief written again
        // since it was last seen fading starts fresh.
        var (host, a) = World();
        var day = host.World.Calendar.TicksPerDay;
        var decay = Content.Value.Knowledge.Forgetting!.DecayPerDay[KnowledgeSources.Read];
        a.Beliefs.Set(Thing, Property, true, 0.6, KnowledgeSources.Heard, null, 0);
        Live(host, (day * 3) + 1);
        Assert.True(a.Beliefs.TryGet(Thing, Property, out var faded) && faded.Confidence < 0.6);

        // Read now, as the writing system writes it: surer than before, from a text.
        a.Beliefs.Set(Thing, Property, true, 0.95, KnowledgeSources.Read, "inh-000002", host.World.Tick);
        Live(host, day);
        Assert.True(a.Beliefs.TryGet(Thing, Property, out var next));
        Assert.Equal(KnowledgeSources.Read, next.Source);
        Assert.True(next.Confidence >= (0.95 * (1 - (decay * 1.01))) - 1e-9, $"read 0.95, a day later {next.Confidence}");
    }

    [Fact]
    public void WhatTheVoiceSaysIsNotPulledBackToTheOldBeliefWhenUsed()
    {
        // A2837 (D3723 B1): a tip of the voice is written without knowledge_gained (ConversationSystem) - acting on the thing
        // made it "as sure as before it faded", the old heard belief's certainty.
        var (host, a) = World();
        a.Beliefs.Set(Thing, Property, true, 0.6, KnowledgeSources.Heard, null, 0);
        Live(host, (host.World.Calendar.TicksPerDay * 3) + 1);
        Assert.True(a.Beliefs.TryGet(Thing, Property, out var faded) && faded.Confidence < 0.6);

        a.Beliefs.Set(Thing, Property, true, 0.9, ConversationSystem.VoiceSource, ConversationSystem.PlayerId, host.World.Tick);
        Live(host, 1);
        host.Inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionFinished, host.World.Tick, a.Id, "inspect", null) { TargetType = Thing });
        Live(host, host.World.Calendar.TicksPerDay);
        Assert.True(a.Beliefs.TryGet(Thing, Property, out var told));
        Assert.Equal((ConversationSystem.VoiceSource, 0.9), (told.Source, Math.Round(told.Confidence, 9)));
    }

    [Fact]
    public void WhatHurtIsNeverForgottenOtherKnowledgeStillIs()
    {
        // D1077: a formative memory of a kind the data name (felt_bad) sets a floor under beliefs about that kind of thing.
        var (host, a) = World();
        var after = Assert.Single(Content.Value.Knowledge.Forgetting!.FloorAfter!);
        a.Beliefs.Set(Thing, Property, true, 0.8, KnowledgeSources.Heard, null, 0);
        a.Beliefs.Set("flint", Property, true, 0.8, KnowledgeSources.Heard, null, 0);
        host.Forgetting.Remembered(a, after.Kind, InhabitantsSystem.AboutType, Thing, formative: true);
        host.Forgetting.Remembered(a, after.Kind, InhabitantsSystem.AboutType, "flint", formative: false);

        Live(host, (host.World.Calendar.TicksPerDay * 60) + 1);
        Assert.True(a.Beliefs.TryGet(Thing, Property, out var kept));
        Assert.Equal(0.8 * after.Floor, kept.Confidence, 9);
        Assert.False(a.Beliefs.TryGet("flint", Property, out _));

        // The floor is saved with the rest.
        var restored = StateCodec.Restore(Factory(), StateCodec.Capture(host));
        Assert.Equal(host.World.StateHash(), restored.World.StateHash());
    }

    [Fact]
    public void AFadedBeliefGoesToTheAiAsNoLongerSureAFreshOneAsBefore()
    {
        // GW2 #395: below unsure_below it carries sure: false; above it, sure stays absent (requests unchanged).
        var (host, a) = World();
        var forgetting = Content.Value.Knowledge.Forgetting!;
        var decay = forgetting.DecayPerDay[KnowledgeSources.Heard];
        a.Beliefs.Set(Thing, Property, true, 0.8, KnowledgeSources.Heard, null, 0);
        Assert.Null(Sure(host, a));

        // Fewer days than it takes to fall below the mark: still sure.
        var day = host.World.Calendar.TicksPerDay;
        var unsureAfter = 1;
        while (1 - (decay * unsureAfter) >= forgetting.UnsureBelow!.Value)
        {
            unsureAfter++;
        }
        // Two days short of the mark (one day short sits on it, where rounding decides): still sure.
        Live(host, (day * (unsureAfter - 2)) + 1);
        Assert.Null(Sure(host, a));

        Live(host, day * 2);
        Assert.True(a.Beliefs.TryGet(Thing, Property, out _));
        Assert.False(Sure(host, a));

        // Used again: sure again.
        host.Inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionFinished, host.World.Tick, a.Id, "inspect", null) { TargetType = Thing });
        Assert.Null(Sure(host, a));
    }

    [Fact]
    public void TellingSomeoneUsesTheTellersKnowledgeToo()
    {
        // Review GW2 #392: the listener's belief names the teller; hearing it makes the teller's belief as sure as before.
        var (host, a) = World();
        var model = Content.Value.InhabitantModel;
        var b = new Inhabitant("inh-000002", "male", 1, new Position(1, 0),
            model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal),
            model.WillToLive.Start);
        host.Inhabitants.Add(b);
        b.Activity = new Activity("idle", null, b.Position, 100_000_000);
        a.Beliefs.Set(Thing, Property, true, 0.8, KnowledgeSources.Heard, null, 0);
        Live(host, (host.World.Calendar.TicksPerDay * 3) + 1);
        Assert.True(a.Beliefs.TryGet(Thing, Property, out var weaker) && weaker.Confidence < 0.8);

        b.Beliefs.Set(Thing, Property, true, 0.6, KnowledgeSources.Heard, a.Id, host.World.Tick);
        host.Inhabitants.Report(new WorldEvent(InhabitantsSystem.KnowledgeGained, host.World.Tick, b.Id, "teach", Thing) { Detail = Property + "/" + KnowledgeSources.Heard });
        Assert.True(a.Beliefs.TryGet(Thing, Property, out var again));
        Assert.Equal(0.8, again.Confidence, 9);
    }

    [Fact]
    public void FadingAndForgottenKnowledgeSurviveSavingAndLoadingWithTheSameHash()
    {
        var (host, a) = World();
        a.Beliefs.Set(Thing, Property, true, 0.8, KnowledgeSources.Heard, null, 0);
        a.Beliefs.Set("flint", Property, true, 0.5, KnowledgeSources.Guessed, null, 0);
        Live(host, host.World.Calendar.TicksPerDay * 20);
        Assert.True(host.Forgetting.HasState);

        var path = Path.Combine(Path.GetTempPath(), "gw-forgetting-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var loaded = StateCodec.Restore(Factory(), SaveGameStore.Load(path));
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
            Assert.Equal(host.Forgetting.Forgotten.Count, loaded.Forgetting.Forgotten.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ASourceTheDataDoNotListNeverFades()
    {
        var (host, a) = World();
        var unlisted = "unlisted_source";
        Assert.DoesNotContain(unlisted, Content.Value.Knowledge.Forgetting!.DecayPerDay.Keys);
        a.Beliefs.Set(Thing, Property, true, 0.8, unlisted, null, 0);
        Live(host, host.World.Calendar.TicksPerDay * 10);
        Assert.True(a.Beliefs.TryGet(Thing, Property, out var same));
        Assert.Equal(0.8, same.Confidence, 12);
    }

    private static bool? Sure(SimulationHost host, Inhabitant a) =>
        Assert.Single(InhabitantStates.Of(a, Content.Value.Knowledge, [Thing], [], unsure: host.Inhabitants.UnsureOf).Knowledge!).Sure;

    /// <summary>One inhabitant, busy with nothing, in an empty world (nothing to act on, nothing new to learn).</summary>
    // The world runs on with the one inhabitant kept alive: an idle inhabitant fades and would die after the death data's
    // days (A1392) - this test is about forgetting, not about that.
    private static void Live(SimulationHost host, long ticks)
    {
        var hour = host.World.Calendar.Settings.TicksPerHour;
        for (var left = ticks; left > 0; left -= hour)
        {
            foreach (var inhabitant in host.Inhabitants.All)
            {
                inhabitant.WillToLive = 1.0;
            }

            host.World.Run(Math.Min(hour, left));
        }
    }

    private static (SimulationHost Host, Inhabitant A) World()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 31, new MockDecisionPort(), "de");
        var model = Content.Value.InhabitantModel;
        var a = new Inhabitant(
            "inh-000001",
            "female",
            1,
            new Position(0, 0),
            model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal),
            model.WillToLive.Start);
        host.Inhabitants.Add(a);
        a.Activity = new Activity("idle", null, a.Position, 100_000_000);
        return (host, a);
    }

    private static SimulationHostFactory Factory()
    {
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        return new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, new MockDecisionPort(), "de");
    }
}
