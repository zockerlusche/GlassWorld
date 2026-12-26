using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Family;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3219 (D4866, GWTL #57198): small children in the arms of others. Nobody must, everybody strong enough may; the child goes where
/// its carrier goes, keeps feeling its needs, is laid down on free ground - before anything that needs both arms - and never gets
/// lost: not when the carrier falls asleep or dies, not in a save. Switched off in the data nothing of it is there.
/// </summary>
public sealed class CarryTests : IDisposable
{
    private const string TakeUp = "take_up";
    private const string SetDown = "set_down";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    internal static readonly Lazy<string> Carrying = new(CopyContentWithCarrying);
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(Carrying.Value));
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-carry-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void SwitchedOffInTheDataNobodyCarriesAnybody()
    {
        var host = SimulationHost.CreatePlaceholderWorld(ContentDirectory, 7, new MockDecisionPort(), "de");
        Assert.False(host.Content.Carry!.Enabled);
        Assert.Null(host.Carry);
        Assert.Null(host.Inhabitants.InArms);
    }

    [Fact]
    public void AChildInTheArmsGoesWhereItsCarrierGoes()
    {
        var (host, carrier, child, _) = World();
        TakesUp(host, carrier, child);
        Assert.Equal(carrier.Id, host.Snapshot().Inhabitants.Single(i => i.Id == child.Id).CarriedBy);

        var from = carrier.Position;
        carrier.Activity = new Activity("wander", null, new Position(from.X + 6, from.Z), null);
        for (var tick = 0; tick < 8; tick++)
        {
            host.World.Step();
            Assert.Equal(carrier.Position, child.Position);
        }

        Assert.True(Distance(from, carrier.Position) > 5, $"{from} -> {carrier.Position}"); // the child does not keep it away
    }

    [Fact]
    public void AnythingThatNeedsBothArmsLaysTheChildDownBesideFirst()
    {
        var (host, carrier, child, _) = World();
        TakesUp(host, carrier, child);
        var events = Listen(host);
        carrier.Activity = new Activity("dance", null, carrier.Position, null);
        host.World.Step();

        Assert.Null(host.Carry!.CarrierOf(child.Id));
        Assert.Equal(CarrySystem.ArmsNeeded, Assert.Single(events, e => e.Kind == CarrySystem.SetDown).Detail);
        Assert.Equal("dance", carrier.Activity?.Action);
        Assert.True(Distance(carrier.Position, child.Position) >= Content.Value.Gaits.Data.Spacing!.MinSeparationM - 1e-6);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // no place anywhere near
    public void WhoFallsAsleepLaysTheChildBesideOrKeepsItWhereThereIsNoPlace(bool place)
    {
        var (host, carrier, child, _) = World();
        TakesUp(host, carrier, child);
        host.Family!.FreeToLie = place ? host.Family.FreeToLie : (_, _) => false;
        carrier.Needs["sleep"] = 0.1;
        carrier.Activity = new Activity(host.Content.InhabitantModel.Togetherness!.SleepAction, null, carrier.Position, null);
        for (var tick = 0; tick < 5 && !host.Inhabitants.IsAsleep(carrier); tick++)
        {
            host.World.Step();
        }

        Assert.True(host.Inhabitants.IsAsleep(carrier));
        Assert.Equal(place ? null : carrier.Id, host.Carry!.CarrierOf(child.Id));
        Assert.Equal(place, Distance(carrier.Position, child.Position) >= host.Content.Gaits.Data.Spacing!.MinSeparationM - 1e-6);
    }

    [Fact]
    public void WhoSleepsWithTheChildInTheArmsLiesDownWhereItStands()
    {
        // On the island, just the two of them, no place to lay the child down: the child in the arms is nobody one lies too close
        // to - otherwise the carrier would go on looking for room, taking the reason along.
        var host = SimulationHost.CreateGeneratedWorld(Carrying.Value, 7, new MockDecisionPort(), "de", "start_island", inhabitants: 2);
        host.World.Run(1);
        var (carrier, child) = (host.Inhabitants.All.First(), host.Inhabitants.All.Last());
        child.LifeStage = "baby";
        child.Position = carrier.Position;
        host.Carry!.Restore([new CarriedChild(carrier.Id, child.Id, host.World.Tick)]);
        host.Family!.FreeToLie = (_, _) => false;
        foreach (var need in carrier.Needs.Keys.ToList())
        {
            carrier.Needs[need] = 1.0;
        }

        carrier.Needs["sleep"] = 0.1;
        var at = carrier.Position;
        carrier.Activity = new Activity(host.Content.InhabitantModel.Togetherness!.SleepAction, null, at, null);
        host.World.Run(4);

        Assert.True(host.Inhabitants.IsAsleep(carrier), $"{at} -> {carrier.Position}, {carrier.Activity}");
        Assert.Equal(at, carrier.Position);
        Assert.Equal(carrier.Id, host.Carry.CarrierOf(child.Id));
    }

    [Fact]
    public void WithoutAPlaceTheChildStaysInTheArmsAndTheReasonIsSaid()
    {
        var (host, carrier, child, _) = World();
        TakesUp(host, carrier, child);
        host.Family!.FreeToLie = (_, _) => false;
        var events = Listen(host);
        foreach (var action in new[] { SetDown, "dance" })
        {
            events.Clear();
            carrier.Activity = new Activity(action, action == SetDown ? child.Id : null, carrier.Position, null);
            host.World.Run(3);
            Assert.Contains(events, e => e.Kind == InhabitantsSystem.ActionCancelled && e.InhabitantId == carrier.Id && e.Action == action && e.Detail == CarrySystem.NoPlace);
            Assert.Equal(carrier.Id, host.Carry!.CarrierOf(child.Id));
        }
    }

    [Fact]
    public void TwoWhoWantTheSameChildInTheSameTickOneGetsItTheOtherAReason()
    {
        var (host, first, child, second) = World();
        var events = Listen(host);
        first.Activity = new Activity(TakeUp, child.Id, child.Position, null);
        second.Activity = new Activity(TakeUp, child.Id, child.Position, null);
        for (var tick = 0; tick < 6 && !events.Any(e => e.Detail == CarrySystem.CarriedAlready); tick++)
        {
            host.World.Step();
        }

        Assert.Single(events, e => e.Kind == CarrySystem.TakenUp);
        Assert.Single(host.Carry!.Carried);
        Assert.Contains(events, e => e.Kind == InhabitantsSystem.ActionCancelled && e.Detail == CarrySystem.CarriedAlready);
    }

    [Fact]
    public void WhoIsNoSmallChildOrCarriesNoneIsRefusedWithItsReason()
    {
        var (host, carrier, child, other) = World();
        Assert.Equal(CarrySystem.NotCarried, host.Carry!.Refusal(carrier, TakeUp, other.Id));
        Assert.Equal(CarrySystem.CarriesNone, host.Carry.Refusal(carrier, SetDown, child.Id));
        Assert.Null(host.Carry.Refusal(carrier, TakeUp, child.Id));
        Assert.Null(host.Carry.Refusal(carrier, "eat", child.Id));
    }

    [Fact]
    public void WhatIsInTheHandIsPutDownWithAllThatIsInItWhenAChildIsTakenUp()
    {
        // GWTL #57723 A: a container counts as everything else, and what was in it lies there with it (A3146), nothing is lost.
        var (host, carrier, child, _) = World();
        var (shell, apple) = (Hold(host, carrier, "shell"), host.Objects.Spawn("apple", carrier.Position));
        carrier.Carried.Add(apple.Id);
        host.Objects.SetHeld(apple.Id, carrier.Id);
        var events = Listen(host);
        TakesUp(host, carrier, child);

        Assert.Null(carrier.Held);
        Assert.Empty(carrier.Carried);
        Assert.Equal([shell.Id, apple.Id], events.Where(e => e.Kind == InhabitantsSystem.Dropped && e.InhabitantId == carrier.Id && e.Action == TakeUp).Select(e => e.TargetId));
        Assert.All([shell.Id, apple.Id], id =>
        {
            Assert.Null(host.Objects.HeldBy(id));
            Assert.True(host.Objects.TryGet(id, out var lying));
            Assert.True(Distance(lying.Position, carrier.Position) < 1.0);
        });
    }

    [Theory]
    [InlineData("hunger")]
    [InlineData("thirst")]
    public void InNeedItselfOneKeepsWhatItHoldsAndTakesNobodyUp(string need)
    {
        var (host, carrier, child, _) = World();
        var apple = Hold(host, carrier, "apple");
        Assert.Null(host.Carry!.Refusal(carrier, TakeUp, child.Id));
        carrier.Needs[need] = 0.1;
        Assert.Equal(CarrySystem.ArmsFull, host.Carry.Refusal(carrier, TakeUp, child.Id));
        carrier.Activity = new Activity(TakeUp, child.Id, child.Position, null);
        host.World.Run(3);
        Assert.Equal(apple.Id, carrier.Held);
        Assert.Null(host.Carry.CarrierOf(child.Id));
    }

    [Fact]
    public void AThingPutIntoTheHandWhileOneTakesAChildUpKeepsTheArmsFull()
    {
        var (host, carrier, child, _) = World();
        var events = Listen(host);
        carrier.Activity = new Activity(TakeUp, child.Id, child.Position, null);
        for (var tick = 0; tick < 5 && carrier.Activity is not { RemainingTicks: not null }; tick++)
        {
            host.World.Step();
        }

        var apple = Hold(host, carrier, "apple");
        host.World.Run(3);
        Assert.Contains(events, e => e.Kind == InhabitantsSystem.ActionCancelled && e.InhabitantId == carrier.Id && e.Action == TakeUp && e.Detail == CarrySystem.ArmsFull);
        Assert.Null(host.Carry!.CarrierOf(child.Id));
        Assert.Equal(apple.Id, carrier.Held);
    }

    [Theory]
    [InlineData("inspect", true)] // GWTL #57723 B: one looks at a thing with the child in the arms
    [InlineData("pick_up", false)] // but takes nothing up
    public void LookingAtAThingKeepsTheChildInTheArmsPickingUpDoesNot(string action, bool keeps)
    {
        var (host, carrier, child, _) = World();
        TakesUp(host, carrier, child);
        Assert.Null(host.Carry!.FreeArms(host.World, carrier, action));
        Assert.Equal(keeps ? carrier.Id : null, host.Carry.CarrierOf(child.Id));
    }

    [Theory]
    [InlineData(20.0, 0.0, null)]
    [InlineData(6.0, 0.0, null)] // just what it can carry
    [InlineData(5.0, 0.0, CarrySystem.TooHeavy)]
    [InlineData(15.0, 10.0, CarrySystem.TooHeavy)] // with all else it carries
    public void TheChildsWeightCountsWithAllElseOneCarries(double strength, double load, string? refused)
    {
        var (host, carrier, child, _) = World();
        var carry = new CarrySystem(host.Content.Carry!, host.Inhabitants) { StrengthKg = _ => strength, LoadKg = _ => load };
        Assert.Equal(refused, carry.Refusal(carrier, TakeUp, child.Id));
    }

    [Fact]
    public void ASmallChildCarriesNoOther()
    {
        var (host, _, child, other) = World();
        other.LifeStage = "toddler";
        Assert.Equal(CarrySystem.TooHeavy, host.Carry!.Refusal(other, TakeUp, child.Id));
        Assert.Equal(CarrySystem.TooHeavy, host.Carry.Refusal(child, TakeUp, other.Id));
    }

    [Fact]
    public void ASleepingChildIsTakenUpAndSetDownWithoutWaking()
    {
        var (host, carrier, child, _) = World();
        child.Needs["sleep"] = 0.1;
        child.Activity = new Activity(host.Content.InhabitantModel.Togetherness!.SleepAction, null, child.Position, null);
        host.World.Run(3);
        Assert.True(host.Inhabitants.IsAsleep(child));
        TakesUp(host, carrier, child);
        Assert.True(host.Inhabitants.IsAsleep(child));

        carrier.Activity = new Activity(SetDown, child.Id, carrier.Position, null);
        host.World.Run(3);
        Assert.Null(host.Carry!.CarrierOf(child.Id));
        Assert.True(host.Inhabitants.IsAsleep(child));
    }

    [Fact]
    public void AChildIsTakenUpFromCloseByNotFromTalkingDistance()
    {
        var (host, carrier, child, _) = World();
        child.Position = new Position(carrier.Position.X + 1.4, carrier.Position.Z); // within the conversation distance, out of the action's reach
        var from = carrier.Position;
        TakesUp(host, carrier, child);
        Assert.True(Distance(from, carrier.Position) >= 0.4 - 1e-6, $"{from} -> {carrier.Position}");
    }

    [Fact]
    public void TheCarrierCaresForTheChildInItsArms()
    {
        var (host, carrier, child, _) = World();
        TakesUp(host, carrier, child);
        var events = Listen(host);
        carrier.Activity = new Activity("care", child.Id, carrier.Position, null);
        host.World.Run(12);
        Assert.Contains(events, e => e.Kind == InhabitantsSystem.ActionFinished && e.InhabitantId == carrier.Id && e.Action == "care");
        Assert.Equal(carrier.Id, host.Carry!.CarrierOf(child.Id));
    }

    [Fact]
    public void AChildWhoseCarrierIsGoneLiesOnTheGroundAndLivesOn()
    {
        var (host, carrier, child, _) = World();
        TakesUp(host, carrier, child);
        var events = Listen(host);
        host.LifeEnd!.Leaving!(host.World, carrier); // the two steps of the life's end (LifeEndSystem)
        host.Inhabitants.RemoveDeceased(carrier.Id);
        host.World.Step();

        Assert.False(host.Carry!.HasState);
        Assert.Equal(CarrySystem.CarrierGone, Assert.Single(events, e => e.Kind == CarrySystem.SetDown).Detail);
        Assert.Contains(host.Inhabitants.All, i => i.Id == child.Id);
    }

    [Fact]
    public void ACarriedChildFeelsItsNeedsAndSleepsInTheArms()
    {
        var (host, carrier, child, _) = World();
        TakesUp(host, carrier, child);
        var hunger = child.Needs["hunger"];
        child.Needs["sleep"] = 0.1;
        child.Activity = new Activity(host.Content.InhabitantModel.Togetherness!.SleepAction, null, new Position(child.Position.X + 9, child.Position.Z), null);
        carrier.Activity = new Activity("idle", null, carrier.Position, 200);
        host.World.Run(20);

        Assert.True(host.Inhabitants.IsAsleep(child));
        Assert.Equal(carrier.Position, child.Position);
        Assert.True(child.Needs["hunger"] < hunger);
    }

    [Fact]
    public void ACarriedChildReachesOnlyWhatIsAtHandNothingFarAway()
    {
        var (host, carrier, child, _) = World();
        TakesUp(host, carrier, child);
        carrier.Activity = new Activity("idle", null, carrier.Position, 200);
        var events = Listen(host);
        var far = host.Objects.Spawn("apple", new Position(child.Position.X + 9, child.Position.Z));
        child.Activity = new Activity("eat", far.Id, far.Position, null);
        host.World.Step();
        Assert.Contains(events, e => e.InhabitantId == child.Id && e.Kind == InhabitantsSystem.ActionCancelled && e.Detail == InhabitantsSystem.HeldInArms);
        Assert.True(host.Objects.TryGet(far.Id, out _));

        events.Clear();
        var near = host.Objects.Spawn("apple", child.Position);
        child.Activity = new Activity("eat", near.Id, near.Position, null);
        host.World.Run(2);
        Assert.DoesNotContain(events, e => e.InhabitantId == child.Id && e.Detail == InhabitantsSystem.HeldInArms);
    }

    [Theory]
    [InlineData("wander")]
    [InlineData("explore")]
    [InlineData("play")]
    public void WhatHappensElsewhereIsNeitherOfferedNorDoneInTheArms(string action)
    {
        // GWTL #57442: without this a carried child would count as arrived at once - a far place explored without going there.
        var (host, carrier, child, _) = World();
        child.LifeStage = "toddler";
        Assert.Null(host.Inhabitants.ArmsRefusal(child, action, null));
        TakesUp(host, carrier, child);
        carrier.Activity = new Activity("idle", null, carrier.Position, 200);
        Assert.Equal(InhabitantsSystem.HeldInArms, host.Inhabitants.ArmsRefusal(child, action, null));
        Assert.Equal(InhabitantsSystem.HeldInArms, host.Decisions.ThingRefusal!(child, action, null));
        Assert.Null(host.Inhabitants.ArmsRefusal(carrier, action, null));

        var events = Listen(host);
        child.Activity = new Activity(action, null, new Position(child.Position.X + 9, child.Position.Z), null);
        host.World.Step();
        Assert.Contains(events, e => e.InhabitantId == child.Id && e.Kind == InhabitantsSystem.ActionCancelled && e.Action == action && e.Detail == InhabitantsSystem.HeldInArms);
        Assert.DoesNotContain(events, e => e.InhabitantId == child.Id && e.Action == action && e.Kind == InhabitantsSystem.ActionStarted);
    }

    [Fact]
    public void InTheArmsAChildRestsSleepsAndTalksButNeverSetsOff()
    {
        // The control first: bored on the ground, the same toddler sets off by its own routine. The data let a toddler only sleep
        // and rest today (aging.json), and it walks slowly (carry.json own_walk) - here it may do everything, so that it is the arms that hold it and not its life phase.
        var (host, carrier, child, _) = World();
        child.LifeStage = "toddler";
        Assert.Contains(BoredFor(host, carrier, child, 300), e => e.Kind == InhabitantsSystem.ActionStarted && e.Action is "wander" or "play" or "explore");

        (host, carrier, child, _) = World();
        child.LifeStage = "toddler";
        TakesUp(host, carrier, child);
        foreach (var action in new[] { "idle", "sleep", "sing" })
        {
            Assert.Null(host.Inhabitants.ArmsRefusal(child, action, null));
        }

        Assert.Null(host.Inhabitants.ArmsRefusal(child, "talk_to", carrier.Id));
        var events = BoredFor(host, carrier, child, 600);
        Assert.Equal(carrier.Id, host.Carry!.CarrierOf(child.Id));
        Assert.Equal(carrier.Position, child.Position);
        Assert.Contains(events, e => e.Kind == InhabitantsSystem.ActionStarted); // its own routine finds what can be done there
        Assert.DoesNotContain(events, e => e.Kind == InhabitantsSystem.ActionStarted && e.Action is "wander" or "play" or "explore");
        Assert.DoesNotContain(events, e => e.Detail == InhabitantsSystem.HeldInArms); // never even chosen
    }

    // What the child's own routine does while nothing is any fun and its carrier (or whoever is beside it) stands still.
    private static List<WorldEvent> BoredFor(SimulationHost host, Inhabitant beside, Inhabitant child, int ticks)
    {
        host.Inhabitants.PhaseAllows = (_, _) => true;
        beside.Activity = new Activity("idle", null, beside.Position, 10_000);
        child.Activity = null;
        var events = Listen(host);
        for (var tick = 0; tick < ticks; tick++)
        {
            child.Needs["fun"] = 0.0;
            host.World.Step();
        }

        return [.. events.Where(e => e.InhabitantId == child.Id)];
    }

    [Fact]
    public void ASaveWhileCarryingGoesOnAlikeAndAnImpossibleOneIsRefused()
    {
        var (host, carrier, child, other) = World();
        var without = host.World.StateHash();
        TakesUp(host, carrier, child);
        Assert.NotEqual(without, host.World.StateHash());

        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "carry.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var loaded = Restored(SaveGameStore.Load(path));
        Assert.Equal(carrier.Id, loaded.Carry!.CarrierOf(child.Id));
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        host.World.Run(30);
        loaded.World.Run(30);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());

        Assert.Throws<InvalidDataException>(() => host.Carry!.Restore([new CarriedChild(carrier.Id, child.Id, 1), new CarriedChild(other.Id, child.Id, 1)]));
        Assert.Throws<InvalidDataException>(() => host.Carry!.Restore([new CarriedChild(carrier.Id, other.Id, 1)]));
    }

    // Two grown ones and a baby between them, all calm and near each other; the rest far away.
    private static (SimulationHost Host, Inhabitant Carrier, Inhabitant Child, Inhabitant Other) World()
    {
        var host = SimulationHost.CreatePlaceholderWorld(Carrying.Value, 7, new MockDecisionPort(), "de");
        TestData.AcquaintStartPairs(host.Inhabitants.All);
        var all = host.Inhabitants.All.ToList();
        var (carrier, child, other) = (all[0], all[1], all[2]);
        var at = carrier.Position;
        (child.Position, child.BornTick, child.LifeStage) = (new Position(at.X + 0.9, at.Z), host.World.Tick, "baby");
        other.Position = new Position(at.X + 1.8, at.Z);
        foreach (var who in all)
        {
            foreach (var need in who.Needs.Keys.ToList())
            {
                who.Needs[need] = 1.0;
            }

            (who.Activity, who.Planned, who.Held) = (new Activity("idle", null, who.Position, 10_000), null, null);
        }

        return (host, carrier, child, other);
    }

    private static WorldObject Hold(SimulationHost host, Inhabitant who, string type)
    {
        var thing = host.Objects.Spawn(type, who.Position);
        host.Objects.SetHeld(thing.Id, who.Id);
        who.Held = thing.Id;
        return thing;
    }

    private static void TakesUp(SimulationHost host, Inhabitant carrier, Inhabitant child)
    {
        carrier.Activity = new Activity(TakeUp, child.Id, child.Position, null);
        for (var tick = 0; tick < 5 && host.Carry!.CarrierOf(child.Id) is null; tick++)
        {
            host.World.Step();
        }

        Assert.Equal(carrier.Id, host.Carry!.CarrierOf(child.Id));
    }

    private static List<WorldEvent> Listen(SimulationHost host)
    {
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        return events;
    }

    private static double Distance(Position a, Position b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));

    private static SimulationHost Restored(SaveState state)
    {
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        return StateCodec.Restore(new SimulationHostFactory(Content.Value, settings, new MockDecisionPort(), "de"), state);
    }

    // The game's content with carrying switched on.
    private static string CopyContentWithCarrying()
    {
        var copy = Path.Combine(Path.GetTempPath(), "gw-carry-content-" + Guid.NewGuid().ToString("N"));
        foreach (var file in Directory.GetFiles(ContentDirectory, "*.json", SearchOption.AllDirectories))
        {
            var target = Path.Combine(copy, Path.GetRelativePath(ContentDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        var carry = Path.Combine(copy, "family", "carry.json");
        File.WriteAllText(carry, File.ReadAllText(carry).Replace("\"enabled\": false", "\"enabled\": true", StringComparison.Ordinal));
        return copy;
    }
}
