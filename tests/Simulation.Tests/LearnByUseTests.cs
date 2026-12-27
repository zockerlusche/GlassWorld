using System.Text.Json.Nodes;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3269 (D4777, GWTL #55984): an inhabitant tries by what it believes, what comes of it is the world's truth. A bowl that leaks
/// is taken for a bowl until it is used once; then its maker knows, by its own experience, and does not try the same again.
/// Nothing before the try gives the truth away.
/// </summary>
public sealed class LearnByUseTests : IDisposable
{
    private const string Container = "container";
    private const string PickUp = "pick_up";
    private const string Shell = "shell";
    private const string Small = "apple";

    /// <summary>What its maker holds for a bowl and what holds nothing: only made and portable.</summary>
    private const string FailedBowl = "inv_failed_bowl";

    /// <summary>A3354: real containers that let the water through - two kinds, and one that keeps it.</summary>
    private const string LeakingPot = "inv_leaking_pot";
    private const string OtherLeakingPot = "inv_other_leaking_pot";
    private const string TightPot = "inv_tight_pot";
    private const string Tight = "waterproof";
    private const string Spring = "spring_water";

    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));
    private readonly List<string> _directories = [];

    public void Dispose()
    {
        foreach (var directory in _directories)
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(Small)]
    [InlineData("spring_water")]
    public void ASupposedContainerIsTriedOnceAndThenKnownToBeNone(string what)
    {
        var (host, a, events) = World();
        var bowl = Hold(host, a, FailedBowl);
        Assert.True(host.Inhabitants.Guess(host.World.Tick, a, null, FailedBowl, Container, value: true));
        var thing = host.Objects.Spawn(what, new Position(0.5, 0));
        Assert.True(host.Inhabitants.WouldTake(a, thing)); // it would try - it believes so
        Assert.False(host.Inhabitants.MayTake(a, thing)); // the truth

        Do(host, a, PickUp, thing.Id);

        Assert.Empty(a.Carried);
        Assert.Null(host.Objects.HeldBy(thing.Id));
        Assert.True(a.Beliefs.TryGet(FailedBowl, Container, out var belief));
        Assert.False(belief.Value);
        Assert.Equal(KnowledgeSources.Experienced, belief.Source);
        var vain = Assert.Single(events, e => e.Kind == InhabitantsSystem.DidNotWork);
        Assert.Equal((PickUp, bowl.Id, FailedBowl, Container), (vain.Action, vain.TargetId, vain.TargetType, vain.Detail));
        Assert.False(host.Inhabitants.WouldTake(a, thing)); // no second try
    }

    [Fact]
    public void AVesselThatLetsTheWaterThroughIsTriedOnceAtASourceAndThenKnown()
    {
        // A3354 (GWTL #58705): it scooped in vain again and again - nothing went in and nobody learned anything.
        var (host, a, events) = World();
        var pot = Hold(host, a, LeakingPot);
        var spring = host.Objects.Spawn(Spring, new Position(0.5, 0));
        var apple = host.Objects.Spawn(Small, new Position(0.5, 0.3));
        Assert.True(host.Inhabitants.WouldTake(a, spring));
        Assert.False(a.Beliefs.TryGet(LeakingPot, Tight, out _)); // nothing before the try gives it away

        Do(host, a, PickUp, spring.Id);

        Assert.Empty(a.Carried);
        Assert.True(a.Beliefs.TryGet(LeakingPot, Tight, out var belief));
        Assert.Equal((false, KnowledgeSources.Experienced), (belief.Value, belief.Source));
        var vain = Assert.Single(events, e => e.Kind == InhabitantsSystem.DidNotWork);
        Assert.Equal((PickUp, pot.Id, LeakingPot, Tight), (vain.Action, vain.TargetId, vain.TargetType, vain.Detail));
        Assert.DoesNotContain(Tight, Assert.Single(a.Memory.Events, m => m.Kind == InhabitantsSystem.DidNotWork).ToString(), StringComparison.Ordinal);

        // The same again (an activity that was still under way) is no surprise.
        Do(host, a, PickUp, spring.Id);
        Assert.Single(events, e => e.Kind == InhabitantsSystem.DidNotWork);

        // Not this one at any source again, but it still is a container for things.
        Assert.False(host.Inhabitants.WouldTake(a, spring));
        Assert.False(host.Inhabitants.WouldTake(a, host.Objects.Spawn("waterhole", new Position(0.6, 0))));
        Assert.True(host.Inhabitants.WouldTake(a, apple));
        Do(host, a, PickUp, apple.Id);
        Assert.Equal([apple.Id], a.Carried);

        // The AI reads that this kind does not keep water, by its own experience, and of no other kind.
        var no = Assert.Single(InhabitantStates.Of(a, Content.Value.Knowledge, [LeakingPot, OtherLeakingPot, TightPot], []).Knowledge, k => k.Property == Tight);
        Assert.Equal((LeakingPot, false), (no.Subject.Id, no.Value));
    }

    [Fact]
    public void AnotherVesselOfTheSameStuffIsStillTried()
    {
        var (host, a, events) = World();
        a.Beliefs.Set(LeakingPot, Tight, false, 1, KnowledgeSources.Experienced, null, 1);
        Hold(host, a, OtherLeakingPot);
        var spring = host.Objects.Spawn(Spring, new Position(0.5, 0));
        Assert.True(host.Inhabitants.WouldTake(a, spring));
        a.Beliefs.Set(OtherLeakingPot, Tight, false, 0.4, KnowledgeSources.Heard, "inh-000002", 1);
        Assert.True(host.Inhabitants.WouldTake(a, spring)); // what others say does not keep it from trying
        Do(host, a, PickUp, spring.Id);
        Assert.Equal(OtherLeakingPot, Assert.Single(events, e => e.Kind == InhabitantsSystem.DidNotWork).TargetType);
        Assert.False(host.Inhabitants.WouldTake(a, spring));
    }

    [Theory]
    [InlineData(TightPot, false, false)] // it scoops
    [InlineData(LeakingPot, true, false)] // the source is dry
    [InlineData(LeakingPot, false, true)] // nothing more goes in
    public void WhatIsNoFaultOfTheVesselTeachesNothingAboutIt(string pot, bool dry, bool full)
    {
        var (host, a, events) = World();
        Hold(host, a, pot);
        for (var i = 0; full && i < Content.Value.Containers!.CapacityItems; i++)
        {
            Do(host, a, PickUp, host.Objects.Spawn(Small, new Position(0.5, 0.1 * i)).Id);
        }

        if (dry)
        {
            host.Inhabitants.Lacks = (_, _, property) => property == "drinkable";
        }

        var had = a.Carried.Count;
        Do(host, a, PickUp, host.Objects.Spawn(Spring, new Position(0.5, 0)).Id);
        Assert.Equal(pot == TightPot, a.Carried.Count > had);
        Assert.False(a.Beliefs.TryGet(pot, Tight, out _));
        Assert.DoesNotContain(events, e => e.Kind == InhabitantsSystem.DidNotWork);
    }

    [Fact]
    public void ARealContainerIsSeenToBeOneInTheHandUnlessItsOwnTrySaidNo()
    {
        var (host, a, events) = World();
        Hold(host, a, Shell);
        var apple = host.Objects.Spawn(Small, new Position(0.5, 0));
        Assert.False(a.Beliefs.TryGet(Shell, Container, out _));
        Assert.True(host.Inhabitants.WouldTake(a, apple)); // without any belief: it sees it
        a.Beliefs.Set(Shell, Container, false, 0.4, KnowledgeSources.Heard, "inh-000002", 1);
        Assert.True(host.Inhabitants.WouldTake(a, apple)); // what others say does not blind it
        a.Beliefs.Set(Shell, Container, false, 0.9, KnowledgeSources.Experienced, null, 1);
        Assert.False(host.Inhabitants.WouldTake(a, apple)); // its own experience goes before
        a.Beliefs.Set(Shell, Container, true, 0.4, KnowledgeSources.Heard, "inh-000002", 1);
        Assert.True(host.Inhabitants.WouldTake(a, apple)); // from whom it has the belief does not matter
        Do(host, a, PickUp, apple.Id);
        Assert.Equal([apple.Id], a.Carried);
        Assert.DoesNotContain(events, e => e.Kind == InhabitantsSystem.DidNotWork);
    }

    [Fact]
    public void AFullContainerTeachesNothing()
    {
        var (host, a, events) = World();
        Hold(host, a, Shell);
        host.Inhabitants.Guess(host.World.Tick, a, null, Shell, Container, value: true);
        for (var i = 0; i <= Content.Value.Containers!.CapacityItems; i++)
        {
            Do(host, a, PickUp, host.Objects.Spawn(Small, new Position(0.5, 0.1 * i)).Id);
        }

        Assert.Equal(Content.Value.Containers.CapacityItems, a.Carried.Count);
        StillTakenForAContainer(a, Shell, events);
    }

    [Fact]
    public void ADrySourceTeachesNothing()
    {
        var (host, a, events) = World();
        Hold(host, a, FailedBowl);
        host.Inhabitants.Guess(host.World.Tick, a, null, FailedBowl, Container, value: true);
        host.Inhabitants.Lacks = (_, _, property) => property == "drinkable";
        Do(host, a, PickUp, host.Objects.Spawn("spring_water", new Position(0.5, 0)).Id);
        StillTakenForAContainer(a, FailedBowl, events);
    }

    [Fact]
    public void TooBigAThingTeachesNothing()
    {
        var (host, a, events) = World();
        Hold(host, a, FailedBowl);
        host.Inhabitants.Guess(host.World.Tick, a, null, FailedBowl, Container, value: true);
        var heavy = host.Objects.Spawn("earth", new Position(0.5, 0));
        Assert.False(host.Inhabitants.WouldTake(a, heavy));
        Do(host, a, PickUp, heavy.Id);
        StillTakenForAContainer(a, FailedBowl, events);
    }

    [Fact]
    public void LookingAtAFailedBowlDoesNotTellButTheTryDoes()
    {
        var (host, a, events) = World();
        var looking = Content.Value.Knowledge.Looking!;
        var bowl = host.Objects.Spawn(FailedBowl, new Position(0.3, 0));
        host.Inhabitants.Guess(host.World.Tick, a, null, FailedBowl, Container, value: true);
        Do(host, a, looking.Action, bowl.Id);
        StillTakenForAContainer(a, FailedBowl, events);
        Assert.True(a.Beliefs.TryGet(FailedBowl, "crafted", out var made) && made.Value); // it did look

        Do(host, a, PickUp, bowl.Id);
        StillTakenForAContainer(a, FailedBowl, events);
        Do(host, a, PickUp, host.Objects.Spawn(Small, new Position(0.5, 0)).Id);
        Assert.True(a.Beliefs.TryGet(FailedBowl, Container, out var after));
        Assert.Equal((false, KnowledgeSources.Experienced), (after.Value, after.Source));

        // Without a belief a stone is no container by its look, as before.
        Do(host, a, looking.Action, host.Objects.Spawn("flint", new Position(0.5, 0.5)).Id);
        Assert.True(a.Beliefs.TryGet("flint", Container, out var stone));
        Assert.Equal((false, KnowledgeSources.Seen), (stone.Value, stone.Source));
    }

    [Fact]
    public void LookingStillShowsARealContainerAndStillRefutesWhatElseIsToBeSeen()
    {
        // GWTL #57173: only a 'yes' about a felt_only_refutes property that is not true is left alone.
        var (host, a, _) = World();
        var looking = Content.Value.Knowledge.Looking!;
        a.Beliefs.Set(Shell, Container, true, 0.4, KnowledgeSources.Guessed, null, 1);
        a.Beliefs.Set(Shell, "fibrous", true, 0.4, KnowledgeSources.Guessed, null, 1);
        Do(host, a, looking.Action, host.Objects.Spawn(Shell, new Position(0.3, 0)).Id);
        Assert.True(a.Beliefs.TryGet(Shell, Container, out var container));
        Assert.Equal((true, looking.InspectConfidence, KnowledgeSources.Seen), (container.Value, container.Confidence, container.Source));
        Assert.True(a.Beliefs.TryGet(Shell, "fibrous", out var fibrous));
        Assert.Equal((false, looking.InspectConfidence, KnowledgeSources.Seen), (fibrous.Value, fibrous.Confidence, fibrous.Source));
    }

    [Fact]
    public void AFailedBowlNobodyTakesForOneIsNotOfferedAndTheAiReadsNothingOfIt()
    {
        // GWTL #57064 Nr. 2: silence must not tell. Beside a plain made thing of the same kind the request differs in no word.
        const string plain = "inv_plain_thing";
        var (host, a, _) = World();
        Hold(host, a, FailedBowl);
        var apple = host.Objects.Spawn(Small, new Position(0.5, 0));
        Assert.False(host.Inhabitants.WouldTake(a, apple));
        Assert.False(a.Beliefs.TryGet(FailedBowl, Container, out _)); // taking it into the hand wrote nothing down

        var failed = RequestHolding(FailedBowl);
        Assert.DoesNotContain(Container, failed, StringComparison.Ordinal);
        Assert.Equal(RequestHolding(plain), failed.Replace(FailedBowl, plain, StringComparison.Ordinal));
    }

    [Fact]
    public void ATriedNoIsInWhatTheAiReadsASeenNoIsNot()
    {
        var (_, a, _) = World();
        var knowledge = Content.Value.Knowledge;
        a.Beliefs.Set(FailedBowl, Container, false, 0.9, KnowledgeSources.Experienced, null, 1);
        a.Beliefs.Set(FailedBowl, "stone", false, 0.9, KnowledgeSources.Experienced, null, 1);
        a.Beliefs.Set("flint", Container, false, 0.8, KnowledgeSources.Seen, null, 1);
        foreach (var state in new[]
        {
            InhabitantStates.Of(a, knowledge, [FailedBowl, "flint"], []),
            InhabitantStates.Asking(a, knowledge, "flint"),
        })
        {
            var entry = Assert.Single(state.Knowledge, k => !k.Value);
            Assert.Equal((FailedBowl, Container), (entry.Subject.Id, entry.Property));
        }
    }

    [Fact]
    public void AnyActionThatCannotWorkOnAThingItWasWrongAboutIsReportedOnce()
    {
        var (host, a, events) = World();
        var flint = host.Objects.Spawn("flint", new Position(0.5, 0));
        a.Beliefs.Set("flint", "edible", true, 0.4, KnowledgeSources.Guessed, null, 1);
        Do(host, a, "eat", flint.Id);
        var vain = Assert.Single(events, e => e.Kind == InhabitantsSystem.DidNotWork);
        Assert.Equal(("eat", flint.Id, "edible"), (vain.Action, vain.TargetId, vain.Detail));

        // Remembered as what it tried and with what - the missing property is nowhere in it.
        var memory = Assert.Single(a.Memory.Events, m => m.Kind == InhabitantsSystem.DidNotWork);
        Assert.Equal("flint", memory.AboutId);
        Assert.DoesNotContain("edible", memory.ToString(), StringComparison.Ordinal);

        // It knows now: the same again is no surprise. Nor is a try without any belief.
        Do(host, a, "eat", flint.Id);
        Do(host, a, "eat", host.Objects.Spawn("dry_wood", new Position(0.5, 0.3)).Id);
        Assert.Single(events, e => e.Kind == InhabitantsSystem.DidNotWork);
    }

    [Fact]
    public void WhoWasRightAboutTheThingDidNotTryInVain()
    {
        // The rule of 'use' asks a made thing too (requires_also), so none fits the niche - but it does shelter.
        var (host, a, events) = World();
        a.Beliefs.Set("rock_niche", "sheltering", true, 0.9, KnowledgeSources.Experienced, null, 1);
        Do(host, a, "use", host.Objects.Spawn("rock_niche", new Position(0.5, 0)).Id);
        Assert.Contains(events, e => e.Kind == InhabitantsSystem.ActionFinished && e.Action == "use");
        Assert.DoesNotContain(events, e => e.Kind == InhabitantsSystem.DidNotWork);
    }

    [Fact]
    public void AGuessAboutTheOwnWorkGivesWayToTheFirstTryAndNeverReplacesOne()
    {
        var (host, a, _) = World();
        Assert.True(host.Inhabitants.Guess(host.World.Tick, a, null, FailedBowl, Container, value: true));
        Assert.True(a.Beliefs.TryGet(FailedBowl, Container, out var guess));
        Assert.Equal(KnowledgeSources.Guessed, guess.Source);
        host.Inhabitants.Experience(host.World.Tick, a, PickUp, FailedBowl, [Container]);
        Assert.False(host.Inhabitants.Guess(host.World.Tick, a, null, FailedBowl, Container, value: true));
        Assert.True(a.Beliefs.TryGet(FailedBowl, Container, out var known));
        Assert.Equal((false, KnowledgeSources.Experienced), (known.Value, known.Source));
    }

    [Theory]
    [InlineData("use", true)] // it went there for the shelter
    [InlineData("inspect", false)] // it only looks at it
    public void WhoGetsWetUnderASupposedShelterFindsOutThatItIsNone(string action, bool learns)
    {
        const string roof = "inv_failed_roof";
        var (host, a) = Island();
        host.Types.Register(roof, ["crafted"]);
        var thing = host.Objects.Spawn(roof, new Position(a.Position.X + 0.5, a.Position.Z));
        host.Inhabitants.Guess(host.World.Tick, a, null, roof, "sheltering", value: true);
        a.Activity = new Activity(action, thing.Id, a.Position, 100_000_000);
        Rain(host, a);
        Assert.True(a.Beliefs.TryGet(roof, "sheltering", out var belief));
        Assert.Equal((!learns, learns ? KnowledgeSources.Experienced : KnowledgeSources.Guessed), (belief.Value, belief.Source));
    }

    [Fact]
    public void ARealShelterItStandsTooFarFromIsStillOne()
    {
        var (host, a) = Island();
        var niche = host.Objects.Spawn("rock_niche", new Position(a.Position.X + 20, a.Position.Z));
        a.Beliefs.Set("rock_niche", "sheltering", true, 0.4, KnowledgeSources.Guessed, null, 1);
        a.Activity = new Activity("use", niche.Id, a.Position, 100_000_000);
        Rain(host, a);
        Assert.True(a.Beliefs.TryGet("rock_niche", "sheltering", out var belief) && belief.Value);
    }

    [Fact]
    public void OnlyVisiblePropertiesMayBeListed()
    {
        const string list = "felt_only_refutes";
        var directory = CopyContent();
        var path = Path.Combine(directory, "knowledge", "settings.json");
        var data = JsonNode.Parse(File.ReadAllText(path))!;
        data["looking"]![list] = new JsonArray("waterproof");
        File.WriteAllText(path, data.ToJsonString());
        Assert.Contains(list, Assert.Throws<InvalidDataException>(() => ContentSet.Load(directory)).Message, StringComparison.Ordinal);
    }

    private static void StillTakenForAContainer(Inhabitant who, string typeId, List<WorldEvent> events)
    {
        Assert.True(who.Beliefs.TryGet(typeId, Container, out var belief));
        Assert.True(belief.Value);
        Assert.NotEqual(KnowledgeSources.Experienced, belief.Source);
        Assert.DoesNotContain(events, e => e.Kind == InhabitantsSystem.DidNotWork);
    }

    private static void Rain(SimulationHost host, Inhabitant who)
    {
        host.WeatherSystem!.Force("rain", host.World.Tick);
        host.World.Run(host.World.Calendar.Settings.TicksPerHour);
        Assert.True(host.Body!.WetPermille(who.Id) >= (Content.Value.Body!.Wetness.WetFromPermille ?? 1), "it did not get wet");
    }

    /// <summary>The first question to the AI after the inhabitant took a thing of this type into its hand.</summary>
    private static string RequestHolding(string typeId)
    {
        var port = new CapturePort();
        var (host, a, _) = World(port);
        Hold(host, a, typeId);
        host.Objects.Spawn(Small, new Position(0.5, 0));
        host.Objects.Spawn("flint", new Position(1.5, 0));
        port.Requests.Clear();
        a.Activity = null;
        for (var i = 0; i < 5000 && port.Requests.Count == 0; i++)
        {
            host.World.Step();
        }

        return Assert.Single(port.Requests);
    }

    private static WorldObject Hold(SimulationHost host, Inhabitant who, string typeId)
    {
        var thing = host.Objects.Spawn(typeId, new Position(who.Position.X + 0.3, who.Position.Z));
        Do(host, who, PickUp, thing.Id);
        Assert.Equal(thing.Id, who.Held);
        return thing;
    }

    private static void Do(SimulationHost host, Inhabitant who, string action, string targetId)
    {
        Assert.True(host.Objects.TryGet(targetId, out var target));
        who.Activity = new Activity(action, targetId, target.Position, null);
        for (var i = 0; i < 2000 && who.Activity is { } doing && doing.Action == action; i++)
        {
            host.World.Step();
        }

        Busy(who);
    }

    private static void Busy(Inhabitant who) => who.Activity = new Activity("idle", null, who.Position, 100_000_000);

    private static (SimulationHost Host, Inhabitant A, List<WorldEvent> Events) World(IDecisionPort? port = null)
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 41, port ?? new MockDecisionPort(), "de");
        host.Inhabitants.Containers = ContainerTests.Rules(host, null); // a shell that counts by number (A3232: by its hollow no apple fits)
        host.Types.Register(FailedBowl, ["crafted", "portable"]);
        host.Types.Register("inv_plain_thing", ["crafted", "portable"]);
        host.Types.Register(LeakingPot, ["container", "crafted", "portable"]);
        host.Types.Register(OtherLeakingPot, ["container", "crafted", "portable"]);
        host.Types.Register(TightPot, ["container", "crafted", "portable", Tight]);
        var who = Someone("inh-000001", new Position(0, 0));
        host.Inhabitants.Add(who);
        Busy(who);
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        return (host, who, events);
    }

    /// <summary>A world with weather (as in BodyTests): one inhabitant of the start island, no real shelter near it.</summary>
    private static (SimulationHost Host, Inhabitant A) Island()
    {
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 23, new CapturePort(), "de", "start_island");
        host.World.Run(1);
        var who = host.Inhabitants.All.First();
        var near = new List<WorldObject>();
        host.Objects.Within(who.Position, 5, near);
        foreach (var thing in near.Where(t => host.Objects.Catalog.TrueProperties(t.TypeId).Contains("sheltering")))
        {
            host.Objects.Remove(thing.Id);
        }

        return (host, who);
    }

    private static Inhabitant Someone(string id, Position at)
    {
        var model = Content.Value.InhabitantModel;
        return new Inhabitant(
            id,
            "female",
            1,
            at,
            model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal),
            model.WillToLive.Start);
    }

    private string CopyContent()
    {
        var target = Path.Combine(Path.GetTempPath(), "glassworld-learn-" + Path.GetRandomFileName());
        _directories.Add(target);
        foreach (var file in Directory.EnumerateFiles(ContentDirectory, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(target, Path.GetRelativePath(ContentDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        return target;
    }

    /// <summary>Keeps the requests; the mock answers them (an open question would hold back the next).</summary>
    private sealed class CapturePort : IDecisionPort
    {
        private readonly MockDecisionPort _mock = new();

        public List<string> Requests { get; } = [];

        public void Send(string requestId, string requestJson)
        {
            Requests.Add(requestJson);
            _mock.Send(requestId, requestJson);
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => _mock.Receive(tick);
    }
}
