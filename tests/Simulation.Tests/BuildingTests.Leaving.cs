using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Inventions;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3237 (GWTL #54702): one who dies leaves the inventions at the farewell - its open building is given up and the world goes on,
/// its wish holds the only open place (max_open) no more, a late answer of the AI for it is discarded and logged, and an older
/// save with the wish of one who is gone ends it at the load. Nothing new happens: nobody finishes the building for it.
/// </summary>
public sealed partial class BuildingTests
{
    [Fact]
    public void ABuilderWhoDiesMidBuildLeavesItGivenUpAndTheWorldGoesOn()
    {
        var (host, port, typeId) = Invented(23);
        var events = Record(host);
        host.Objects.Remove(host.Objects.All.Single(o => o.TypeId == NearbyTypes[^1]).Id); // it waits for the step's material
        AnswerPlan(port, Plan());
        RunUntil(host, () => host.Inventions.Builds.Single().StepsDone == 1, 3000);
        var builder = host.Inhabitants.Get(host.Inventions.Builds.Single().InhabitantId);

        Die(host, builder);

        var task = host.Inventions.Builds.Single();
        Assert.True(task.GaveUp, $"open at the death and given up then: {task}");
        Assert.Null(task.BuiltObjectId);
        var failed = Assert.Single(events, e => e.Kind == InventionSystem.BuildFailed);
        Assert.Equal((builder.Id, typeId, InventionSystem.BuilderGone), (failed.InhabitantId, failed.TargetId, failed.Detail));
        Assert.True(host.Types.Contains(typeId), "what was invented stays in the world");
        Assert.Empty(host.Inventions.Wants);

        // The world goes on (this threw KeyNotFoundException, L11799), and the save keeps the given-up building.
        host.World.Run(2 * host.World.Calendar.Settings.TicksPerHour);
        var path = Path.Combine(_directory, "builder-gone.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        Assert.Equal(host.World.StateHash(), Restore(path, host).World.StateHash());
    }

    [Fact]
    public void TheWishOfOneWhoDiedFreesTheOnlyPlaceAndItsLateAnswerIsDiscarded()
    {
        var port = new ScriptedJobPort();
        var host = World(port, 23);
        Assert.Equal(1, Content.Value.Inventions.Settings.Trigger.MaxOpen);
        var first = host.Inhabitants.All.Single();
        var second = Second(host);
        var perHour = host.World.Calendar.Settings.TicksPerHour;
        var limit = (Content.Value.Inventions.Settings.Trigger.HoursBelow + 2) * perHour;
        for (var i = 0; i < limit && !port.Submitted.Any(j => j.Kind == JobKind.Invention); i++)
        {
            host.World.Step();
        }

        var job = Assert.Single(port.Submitted, j => j.Kind == JobKind.Invention);
        var wisher = host.Inhabitants.Get(Assert.Single(host.Inventions.Wants).InhabitantId);
        var other = ReferenceEquals(wisher, first) ? second : first;

        Die(host, wisher);
        Assert.Empty(host.Inventions.Wants);

        // The answer that comes for the dead one's wish finds nothing open: logged as discarded, no type.
        port.Answer(job, Approved(job));
        host.World.Step();
        Assert.Contains(host.Inventions.Log.Entries, e => e.Kind == DecisionLogKind.JobDiscarded && e.RequestId == job.RequestId);
        Assert.False(host.Types.Contains(InventionSystem.TypeIdFor(job.RequestId)));

        // The other one, lacking just as long, may wish now - the only place is free again.
        for (var i = 0; i < limit && host.Inventions.Wants.All(w => w.InhabitantId != other.Id); i++)
        {
            host.World.Step();
        }

        Assert.Contains(host.Inventions.Wants, w => w.InhabitantId == other.Id);
    }

    [Fact]
    public void AnOlderSaveWithTheWishOfOneWhoIsGoneEndsItAtTheLoad()
    {
        var port = new ScriptedJobPort();
        var host = World(port, 24);
        var second = Second(host);
        var limit = (Content.Value.Inventions.Settings.Trigger.HoursBelow + 2) * host.World.Calendar.Settings.TicksPerHour;
        for (var i = 0; i < limit && !host.Inventions.Wants.Any(); i++)
        {
            host.World.Step();
        }

        var wisher = Assert.Single(host.Inventions.Wants).InhabitantId;
        var state = StateCodec.Capture(host);
        Assert.Contains(state.Inventions!.Wants, w => w.InhabitantId == wisher);

        // As if saved by a version that left the wish behind when it died: the inhabitant is gone, its wish still there.
        var older = state with { Inhabitants = [.. state.Inhabitants.Where(i => i.Id != wisher)] };
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(EagerContent.Value, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(ContentSet.Load(EagerContent.Value), settings, new MockDecisionPort(), "de", new ScriptedJobPort()), older);

        Assert.Empty(loaded.Inventions.Wants);
        Assert.DoesNotContain(loaded.Decisions.CaptureState().Questions, q => q.InhabitantId == wisher);
        Assert.DoesNotContain(loaded.Inventions.Capture().Below, b => b.Key.StartsWith(wisher + "|", StringComparison.Ordinal));
        var survivor = wisher == second.Id ? "inh-000001" : second.Id;
        Assert.True(loaded.Inhabitants.TryGet(survivor, out _));
        loaded.World.Run(loaded.World.Calendar.Settings.TicksPerHour);
    }

    // A second inhabitant beside the first, lacking the same need from the start.
    private static Inhabitant Second(SimulationHost host)
    {
        var model = Content.Value.InhabitantModel;
        var second = new Inhabitant("inh-000002", "male", 2, new Position(0, 1), model.Needs.ToDictionary(n => n.Id, n => n.Id == Need ? 0.0 : 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal), model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), model.WillToLive.Start);
        host.Inhabitants.Add(second);
        return second;
    }

    // Very old, without will and fading for long: dies of age at once (content/life/death.json), by the core's own death rule.
    private static void Die(SimulationHost host, Inhabitant who)
    {
        var died = false;
        void Seen(WorldEvent e) => died |= e.Kind == LifeEndSystem.Died && e.InhabitantId == who.Id;
        host.Inhabitants.Reported += Seen;
        who.BornTick = host.World.Tick - (long)(150 * host.Aging!.TicksPerYear);
        who.WillToLive = 0.05;
        var state = host.LifeEnd!.Capture(); // fading for long already (as a save holds it): its time is up now
        host.LifeEnd.Restore(state with { FadingSince = new Dictionary<string, long>(state.FadingSince, StringComparer.Ordinal) { [who.Id] = host.World.Tick - (400 * host.World.Calendar.TicksPerDay) } });
        for (var t = 0; t < host.World.Calendar.TicksPerDay && !died; t++)
        {
            if (host.Inhabitants.TryGet(who.Id, out _))
            {
                who.WillToLive = 0.05;
            }

            host.World.Step();
        }

        host.Inhabitants.Reported -= Seen;
        Assert.True(died, $"{who.Id} did not die");
        Assert.False(host.Inhabitants.TryGet(who.Id, out _));
    }
}
