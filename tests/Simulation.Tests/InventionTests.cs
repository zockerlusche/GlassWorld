using System.Collections.Frozen;
using System.Text.Json;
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
/// D471 D5 part 1: wish → invention job → final check → runtime type → chronicle; save, load, replay.
/// Every invention here is test data (built from the contract example), never product code.
/// </summary>
public sealed class InventionTests : IDisposable
{
    private const string Need = "thirst";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));

    // Things near the inhabitant that cannot satisfy the need (test data from the start catalogue).
    private static readonly string[] NearbyTypes = ["flint", "dry_grass", "pyrite"];

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "glassworld-tests-" + Path.GetRandomFileName());

    public InventionTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void SomeoneWhoDiedAndAGraveAreNeverAMaterialForTheInventor()
    {
        // A3217 (B2472): both lie in sight, nearest of all, and are still never offered as a material.
        var port = new ScriptedJobPort(Keep);
        var host = World(port, 11);
        Assert.NotNull(host.LifeEnd);
        host.Objects.Spawn("departed", new Position(0.3, 0.3));
        host.Objects.Spawn("grave", new Position(-0.3, 0.3));
        RunUntilJob(host, port);
        var materials = Assert.Single(port.Submitted).Payload.Invention!.Materials.Select(m => m.Type).ToList();
        Assert.DoesNotContain("departed", materials);
        Assert.DoesNotContain("grave", materials);
        Assert.Equal(NearbyTypes.Order(StringComparer.Ordinal), materials.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ALastingLackBecomesAnInventionJobWithTheInhabitantsViewOfTheMaterials()
    {
        var port = new ScriptedJobPort(Keep);
        var host = World(port, 11);
        var inhabitant = host.Inhabitants.All.Single();

        // A belief that differs from the truth: the job must carry the belief, never the truth.
        inhabitant.Beliefs.Set("flint", "burnable", true, 0.6);
        RunUntilJob(host, port);

        var job = Assert.Single(port.Submitted);
        Assert.Equal(JobKind.Invention, job.Kind);

        // The contract test of this request form (ADR-0009): the job as it left the core fits its schema.
        Assert.Empty(ContractValidator.Validate("generation-job", port.Json[job.RequestId]));
        Assert.Equal(inhabitant.Id, job.Inhabitant);
        var payload = job.Payload.Invention!;
        Assert.Equal(Need, payload.Want);
        Assert.Equal(Content.Value.Inventions.Settings.TechLevel, payload.TechLevel);
        Assert.Equal(NearbyTypes.Order(StringComparer.Ordinal), payload.Materials.Select(m => m.Type).Order(StringComparer.Ordinal));
        Assert.Equal(["burnable"], payload.Materials.Single(m => m.Type == "flint").Observed);
        Assert.Empty(payload.Materials.Single(m => m.Type == "pyrite").Observed);

        // R8 (A1582): the inventor knows what it believes about what it sees - its own beliefs, never the truth.
        Assert.Contains(payload.Inhabitant.Knowledge, k => k.Subject.Id == "flint" && k.Property == "burnable");
        Assert.All(payload.Inhabitant.Knowledge, k => Assert.True(inhabitant.Beliefs.TryGet(k.Subject.Id, k.Property, out var b) && b.Value == k.Value));
        Assert.Contains(host.Inhabitants.EventsSince(0), e => e.Event.Kind == InventionSystem.Wanted && e.Event.Action == Need);
        Assert.Single(host.Inventions.Wants);
    }

    [Fact]
    public void OneWhoseLifePhaseDoesNotBuildHasNoWish()
    {
        // A3175 (fixture trial 5): a newborn with a lasting lack became an inventor and worked its own cradle into a boat - a wish
        // leads to building, so a life phase that does not build (content/life/aging.json) has none.
        var port = new ScriptedJobPort(Keep);
        var host = World(port, 11);
        var inhabitant = host.Inhabitants.All.Single();
        var phase = Content.Value.Aging!.Phases.First(p => !p.Actions.Contains("*") && !p.Actions.Contains(Content.Value.Inventions.Build.Settings.StepAction));
        inhabitant.BornTick = host.World.Tick;
        var limit = (Content.Value.Inventions.Settings.Trigger.HoursBelow + 2) * host.World.Calendar.Settings.TicksPerHour;
        for (var i = 0; i < limit; i++)
        {
            inhabitant.LifeStage = phase.Id;
            host.World.Step();
        }

        Assert.DoesNotContain(port.Submitted, j => j.Kind == JobKind.Invention);
        Assert.Empty(host.Inventions.Wants);
    }

    [Fact]
    public void AComfortLowForLongBecomesAWishLikeAnyOtherLack()
    {
        // A3083 (B5 R48 rest, GWTL #50848): resting badly for long is a lack like any other - the trigger looks at every
        // need, comfort among them; what would help is the inventor's idea, never the core's.
        var port = new ScriptedJobPort(Keep);
        var host = World(port, 11);
        var inhabitant = host.Inhabitants.All.Single();
        inhabitant.Needs[Need] = 1.0;
        inhabitant.Needs["comfort"] = 0.0;
        var limit = (Content.Value.Inventions.Settings.Trigger.HoursBelow + 2) * host.World.Calendar.Settings.TicksPerHour;
        for (var i = 0; i < limit && !port.Submitted.Any(j => j.Kind == JobKind.Invention); i++)
        {
            host.World.Step();
        }

        var job = port.Submitted.FirstOrDefault(j => j.Kind == JobKind.Invention);
        Assert.True(job is not null, "jobs: " + string.Join(", ", port.Submitted.Select(j => j.Kind)));
        Assert.Equal("comfort", job!.Payload.Invention!.Want);
    }

    [Theory]
    [InlineData(0.0, 1, true)] // as cold as the world lets it get
    [InlineData(0.14, 1, true)] // just inside the threshold, as a share of what warmth can reach
    [InlineData(0.16, 1, false)] // just outside
    [InlineData(0.0, -1, false)] // not long enough
    public void FreezingForLongBecomesAWishThoughWarmthNeverFallsToTheThreshold(double share, int hoursMore, bool wishes)
    {
        // A3238 (GWTL #57548): the air never pushes warmth below the data's floor, so the threshold counts on the range above it.
        var port = new ScriptedJobPort(Keep);
        var host = World(port, 11);
        var floor = host.Content.InhabitantModel.ComfortZone!.Floor!.Value;
        var trigger = Content.Value.Inventions.Settings.Trigger;
        Assert.True(floor > trigger.NeedBelow, "the plain value never gets below the threshold");
        Hold(host, trigger.HoursBelow + hoursMore, ("warmth", floor + (share * (1 - floor))));
        Hold(host, 2);
        Assert.Equal(wishes ? ["warmth"] : [], Wishes(port));
    }

    [Fact]
    public void AnotherNeedKeepsItsThresholdAndTheFloorIsTheDatas()
    {
        var trigger = Content.Value.Inventions.Settings.Trigger;
        foreach (var (need, value, floor, wishes) in new[]
        {
            ("hunger", trigger.NeedBelow + 0.01, 0.3, false),
            ("hunger", trigger.NeedBelow - 0.01, 0.3, true),
            ("warmth", 0.3, 0.1, false),
            ("warmth", 0.1, 0.1, true),
            ("warmth", 0.3, 0.0, false),
        })
        {
            var port = new ScriptedJobPort(Keep);
            var host = World(port, 11);
            host.Content.InhabitantModel.ComfortZone!.Floor = floor;
            Hold(host, trigger.HoursBelow + 1, (need, value));
            Assert.Equal(wishes ? [need] : [], Wishes(port));
        }
    }

    [Theory]
    [InlineData(0.0, 0.05, false, "warmth")] // at its floor it lacks more than a need just above 0
    [InlineData(0.1, 0.05, false, "hunger")]
    [InlineData(0.0, 0.0, false, "warmth")] // equally deep: the one that lasts longer
    [InlineData(0.0, 0.0, true, "hunger")]
    public void OfSeveralLacksTheDeepestInItsReachCountsThenTheLongest(double coldShare, double hunger, bool hungerFirst, string want)
    {
        var port = new ScriptedJobPort(Keep);
        var host = World(port, 11);
        var floor = host.Content.InhabitantModel.ComfortZone!.Floor!.Value;
        var cold = ("warmth", floor + (coldShare * (1 - floor)));
        var hungry = ("hunger", hunger);

        // Nothing to build with yet: both lacks last long enough before one of them can become the wish.
        foreach (var thing in host.Objects.All.ToList())
        {
            host.Objects.Remove(thing.Id);
        }

        var hours = Content.Value.Inventions.Settings.Trigger.HoursBelow;
        Hold(host, 3, hungerFirst ? hungry : cold);
        Hold(host, hours + 1, cold, hungry);
        Assert.Empty(Wishes(port));
        var at = host.Inhabitants.All.Single().Position;
        host.Objects.Spawn("flint", new Position(at.X + 1, at.Z));
        Hold(host, 1, cold, hungry);
        Assert.Equal([want], Wishes(port));
    }

    [Fact]
    public void AfterAWishTheSameNeedRestsAndAnotherMayBecomeOne()
    {
        // A3238 (GWTL #57599): one who freezes all winter would else wish for nothing but warmth.
        var trigger = Content.Value.Inventions.Settings.Trigger;
        var port = new ScriptedJobPort(Keep);
        var host = World(port, 11);
        RefusedWish(host, port, "cleanliness");
        Hold(host, trigger.HoursBelow + 1, ("cleanliness", 0.0), ("company", 0.1));
        Assert.Equal(["cleanliness", "company"], Wishes(port));
        Refuse(host, port);

        // The first wish closed in hour 26: until then plus the cooldown cleanliness rests, though it lacks more than all.
        Hold(host, trigger.CooldownHours - trigger.HoursBelow - 3, ("cleanliness", 0.0));
        Assert.Equal(2, Wishes(port).Count);
        Provide(host);
        Hold(host, 4, ("cleanliness", 0.0));
        Assert.Equal(["cleanliness", "company", "cleanliness"], Wishes(port));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // a save from before A3238: its running cooldown holds for every need until it is over
    public void ARunningRestOutlivesSavingAndLoading(bool oldSave)
    {
        var trigger = Content.Value.Inventions.Settings.Trigger;
        var port = new ScriptedJobPort(Keep);
        var host = World(port, 11);
        RefusedWish(host, port, "cleanliness");
        var path = Path.Combine(_directory, "rest.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var state = SaveGameStore.Load(path);
        var rest = Assert.Single(state.Inventions!.Cooldowns);
        var id = host.Inhabitants.All.Single().Id;
        Assert.Equal(id + "|cleanliness", rest.Key);
        if (oldSave)
        {
            state = state with { Inventions = state.Inventions with { Cooldowns = [new(id, rest.Value)] } };
        }

        var later = new ScriptedJobPort(Keep);
        var loaded = StateCodec.Restore(Factory(later, new MockDecisionPort()), state);
        Provide(loaded);
        Hold(loaded, trigger.HoursBelow + 1, ("cleanliness", 0.0), ("company", 0.1));
        Assert.Equal(oldSave ? [] : ["company"], Wishes(later));
        Hold(loaded, trigger.CooldownHours - trigger.HoursBelow - 4, ("cleanliness", 0.0), ("company", 0.1));
        Provide(loaded);
        Hold(loaded, 5, ("cleanliness", 0.0), ("company", 0.1));
        Assert.Equal(oldSave ? ["cleanliness"] : ["company"], Wishes(later)); // without an answer the one open wish stays the only one
    }

    [Fact]
    public void ARipeIdeaIsNotHeldUpByTheRestOfFreezingOnlyByThatOfAnotherIdea()
    {
        // GWTL #57607: with one rest for all, the winter would lock every idea.
        var trigger = Content.Value.Inventions.Settings.Trigger;
        var port = new ScriptedJobPort(Keep);
        var host = World(port, 11);
        var cold = ("warmth", host.Content.InhabitantModel.ComfortZone!.Floor!.Value);
        Provide(host);
        Hold(host, trigger.HoursBelow + 1, cold);
        Refuse(host, port);
        var inhabitant = host.Inhabitants.All.Single();
        void Idea(string text) => inhabitant.Ideas.Take(null, text, [new IdeaRoot(IdeaRootKinds.Type, "flint")], host.World.Tick, trigger.IdeaRipeAt!.Value, 0.2, 8);
        inhabitant.Beliefs.Set("flint", "sharp", true, 0.8);
        Idea("The sharp stone might cut grass.");
        Hold(host, 1, cold);
        Assert.Equal([InventionPayloadTrigger.Need, InventionPayloadTrigger.Idea], Occasions(port));
        Refuse(host, port);

        inhabitant.Beliefs.Set("flint", "sharp", true, 0.8);
        Idea("The sharp stone might scrape bark.");
        Hold(host, 2, cold);
        Assert.Equal(2, Occasions(port).Count);
    }

    [Fact]
    public void WithoutALackARipeIdeaWhoseRootsItStillBelievesBecomesAWishOnce()
    {
        // B2687 step 2 (R28): nothing lacks, but an own idea grew ripe - it becomes the wish (trigger idea) with the
        // idea in the job; an unripe idea, or one built on something no longer believed, does not. Tried once only.
        var port = new ScriptedJobPort(Keep);
        var host = World(port, 13);
        var inhabitant = host.Inhabitants.All.Single();
        foreach (var need in inhabitant.Needs.Keys.ToList())
        {
            inhabitant.Needs[need] = 1.0;
        }

        var ripe = Content.Value.Inventions.Settings.Trigger.IdeaRipeAt!.Value;
        var roots = new[] { new IdeaRoot(IdeaRootKinds.Type, "flint") };
        inhabitant.Ideas.Take(null, "The sharp stone might cut grass.", roots, 0, ripe, 0.2, 8);
        host.World.Step();
        Assert.Empty(port.Submitted);

        inhabitant.Beliefs.Set("flint", "sharp", true, 0.8);
        host.World.Step();

        var job = Assert.Single(port.Submitted);
        Assert.Empty(ContractValidator.Validate("generation-job", port.Json[job.RequestId]));
        var payload = job.Payload.Invention!;
        Assert.Equal(InventionPayloadTrigger.Idea, payload.Trigger);
        Assert.Equal(("idea-0001", "The sharp stone might cut grass.", "flint"), (payload.Idea!.Id, payload.Idea.Text, payload.Idea.Roots.Single().Id));
        Assert.True(inhabitant.Ideas.Ideas.Single().Tried);
        Assert.Equal("idea-0001", host.Inventions.Wants.Single().IdeaId);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ATriedIdeaOfTheVoiceMovesTheTrustInItAnOwnIdeaDoesNot(bool fromVoice, bool works)
    {
        // A1805 (B2830 point 5): the voice suggested it; the inhabitant tried it when the idea ripened. An invention
        // proves the tip (trust rises by the data), a refused one does not (it falls) - on the voice_tested way.
        var port = new ScriptedJobPort(Keep);
        var host = World(port, 13);
        var inhabitant = host.Inhabitants.All.Single();
        foreach (var need in inhabitant.Needs.Keys.ToList())
        {
            inhabitant.Needs[need] = 1.0;
        }

        inhabitant.Relationships.Set(GlassWorld.Simulation.Player.ConversationSystem.PlayerId, new Relation(0.5, 0.5, 0.3));
        inhabitant.Beliefs.Set("flint", "sharp", true, 0.8);
        var ripe = Content.Value.Inventions.Settings.Trigger.IdeaRipeAt!.Value;
        List<IdeaRoot> roots = [new(IdeaRootKinds.Type, "flint")];
        if (fromVoice)
        {
            roots.Add(new(IdeaRootKinds.Voice, GlassWorld.Simulation.Player.ConversationSystem.PlayerId));
        }

        inhabitant.Ideas.Take(null, "What if I combine the flint? It might become sharp (the voice said so).", roots, 0, ripe, 0, 8);
        host.World.Step();
        var job = Assert.Single(port.Submitted);
        Assert.DoesNotContain(job.Payload.Invention!.Idea!.Roots, r => r.Id == GlassWorld.Simulation.Player.ConversationSystem.PlayerId);
        var status = Approved(job, ["container"]);
        if (!works)
        {
            status.Result!.Invention!.Invention!.Materials = ["not_perceived_thing"];
        }

        port.Answer(job, status);
        host.World.Step();

        var tested = host.Inhabitants.EventsSince(0).Where(e => e.Event.Kind == InhabitantsSystem.VoiceTested).ToList();
        var trust = inhabitant.Relationships.Get(GlassWorld.Simulation.Player.ConversationSystem.PlayerId, default).Trust;
        if (!fromVoice)
        {
            Assert.Empty(tested);
            Assert.Equal(0.5, trust, 9);
            return;
        }

        var e = Assert.Single(tested).Event;
        Assert.Equal(("flint", works), (e.TargetId, e.Detail!.EndsWith("/" + InhabitantsSystem.VoiceProven, StringComparison.Ordinal)));
        Assert.True(works ? trust > 0.5 : trust < 0.5, $"trust {trust:0.000}");
    }

    [Fact]
    public void WithoutAJobPortTheSystemIsDormantAndStaysOutOfTheHash()
    {
        var host = World(null, 11);
        host.World.Run(Content.Value.Inventions.Settings.Trigger.HoursBelow * host.World.Calendar.Settings.TicksPerHour * 2);
        Assert.False(host.Inventions.HasState);
        Assert.False(host.Chronicle.HasState);
        Assert.Empty(host.Inventions.Log.Entries);
    }

    [Fact]
    public void AnApprovedInventionBecomesARuntimeTypeThatRulesJudgeByItsProperties()
    {
        var port = new ScriptedJobPort(Keep);
        var host = World(port, 12);
        RunUntilJob(host, port);
        var job = port.Submitted.Single();
        // Nothing only materials can bring (no_new: drinkable ...), D1096 #1 - that is refused unless a material has it.
        var introduces = new[] { "container", "portable" };
        port.Answer(job, Approved(job, introduces));
        host.World.Step();

        var typeId = InventionSystem.TypeIdFor(job.RequestId);
        Assert.True(host.Types.Contains(typeId));
        // What the core derives (D1097): implied, its base function, what its materials pass on - never just the claim.
        var approved = Approved(job, introduces).Result!.Invention!.Invention!;
        var expected = Content.Value.Inventions.PropertiesOf(approved, t => host.Types.Contains(t) ? host.Types.TrueProperties(t) : []).Order(StringComparer.Ordinal);
        Assert.Equal(expected, host.Types.TrueProperties(typeId).Order(StringComparer.Ordinal));
        var info = Assert.IsType<InventionInfo>(host.Inventions.Invention(typeId));
        Assert.Equal(host.Inhabitants.All.Single().Id, info.InhabitantId);
        Assert.Empty(host.Inventions.Wants);

        var record = Assert.Single(host.Chronicle.All);
        Assert.Equal("invented", record.Kind);
        Assert.Equal(typeId, record.TargetId);
        Assert.Equal(record, Assert.Single(host.Chronicle.Since(0)));
        Assert.Equal(record, Assert.Single(host.Chronicle.Page(long.MaxValue, 10)));

        // Its name is known to the inventor and to whoever believes anything about the thing, whatever the
        // source (labels of remembered events, GW2 #227 and #245), to nobody else; a content type has no
        // such name.
        var inventor = host.Inhabitants.All.Single();
        var stranger = new Inhabitant("inh-000002", "male", 2, new Position(500, 0), new Dictionary<string, double>(), new Dictionary<string, double>(), new Dictionary<string, double>(), 0.8);
        var remembered = new MemoryEntry(1, host.World.Tick, InventionSystem.Invented, InhabitantsSystem.AboutType, typeId, true);
        Assert.Equal(info.Name.En, host.Inhabitants.LabelOf(inventor, remembered)!.En);
        Assert.Equal(info.Name.De, host.Inventions.NameKnownTo(inventor, typeId)!.De);
        Assert.Null(host.Inhabitants.LabelOf(stranger, remembered));
        stranger.Beliefs.Set("flint", "hard", true, 0.8, KnowledgeSources.Seen, null, host.World.Tick);
        Assert.Null(host.Inhabitants.LabelOf(stranger, remembered));
        foreach (var source in new[] { KnowledgeSources.Experienced, KnowledgeSources.Guessed, KnowledgeSources.Seen, KnowledgeSources.Heard, KnowledgeSources.Read })
        {
            var knowing = new Inhabitant("inh-000003", "male", 2, new Position(500, 0), new Dictionary<string, double>(), new Dictionary<string, double>(), new Dictionary<string, double>(), 0.8);
            knowing.Beliefs.Set(typeId, "container", true, 0.5, source, source == KnowledgeSources.Heard ? inventor.Id : null, host.World.Tick);
            Assert.Equal(info.Name.En, host.Inhabitants.LabelOf(knowing, remembered)!.En);
        }

        Assert.Null(host.Inhabitants.LabelOf(inventor, remembered with { AboutId = "flint" }));

        // The rules know the new type by its true properties only.
        var obj = host.Objects.Spawn(typeId, host.Inhabitants.All.Single().Position);
        Assert.Equal(typeId, obj.TypeId);
        // Drinkable it is not (none of its materials is, D1096 #1): the drink rules for drinkable things do not apply to it.
        var drinkable = Content.Value.Actions.WithTruth(host.Types).Applying("drink", typeId);
        Assert.DoesNotContain(drinkable, r => r.RequiresProperty == "drinkable");
        Assert.DoesNotContain(drinkable, r => r.RequiresProperty == "salty");
        Assert.Throws<KeyNotFoundException>(() => Content.Value.Actions.Applying("drink", typeId));
    }

    /// <summary>
    /// Youth protection (B2466; PR2 check D763 v2, TL #21181): the inventor's thought is AI text the
    /// player sees. It went out as a visible event without the content guard, while the invention's names
    /// passed it. A thought the guard does not allow is not shown; the invention is judged by its own checks.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheInventorsThoughtIsShownOnlyIfTheContentGuardAllowsIt(bool blocked)
    {
        var port = new ScriptedJobPort(Keep);
        var host = World(port, 12);
        RunUntilJob(host, port);
        var job = port.Submitted.Single();
        var text = blocked ? $"Dafür ein {BlockedWord()} bauen." : "Das könnte gehen.";
        Assert.Equal(!blocked, Content.Value.Inventions.Guard.Check(text).Allowed);
        var status = Approved(job, ["container"]);
        status.Result!.Invention!.Thought = new Thought { Locale = Locale.De, Text = text };
        port.Answer(job, status);
        host.World.Step();

        var shown = host.Inhabitants.EventsSince(0).Any(e => e.Event.Kind == "thought" && e.Event.Text == text);
        Assert.Equal(!blocked, shown);
        Assert.True(host.Types.Contains(InventionSystem.TypeIdFor(job.RequestId)));
    }

    [Fact]
    public void HowTheStepsStandByWhatTheInventorBelievedWhenItAskedIsCountedNotJudged()
    {
        // A3262 (GWTL #55594, count only): the inventor's beliefs of its materials are kept with the wish when it is sent;
        // at the answer each step is judged by them (D4746) and the counts reported. What it learns in between does not
        // count, and nothing is refused for it.
        var port = new ScriptedJobPort(Keep);
        var host = World(port, 12);
        RunUntilJob(host, port);
        var job = port.Submitted.Single();
        var inventor = host.Inhabitants.All.Single();
        var want = Assert.Single(host.Inventions.Wants);
        var believed = Assert.IsAssignableFrom<IReadOnlyList<WantBelief>>(want.Believed);
        var materials = job.Payload.Invention!.Materials.Select(m => m.Type).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(materials, believed.Select(b => b.Type));
        foreach (var b in believed)
        {
            Assert.Equal(inventor.Beliefs.About(b.Type).Where(x => x.Belief.Value).Select(x => x.PropertyId).Order(StringComparer.Ordinal), b.True);
            Assert.Equal(inventor.Beliefs.About(b.Type).Where(x => !x.Belief.Value).Select(x => x.PropertyId).Order(StringComparer.Ordinal), b.False);
        }

        // Kept through a save, as the store writes a wish.
        Assert.Equal(JsonSerializer.Serialize(want.Believed), JsonSerializer.Serialize(JsonSerializer.Deserialize<OpenWant>(JsonSerializer.Serialize(want))!.Believed));

        // Learned after asking: not counted.
        var first = believed[0].Type;
        inventor.Beliefs.Set(first, "malleable", true, 0.9, KnowledgeSources.Experienced, null, host.World.Tick);
        var status = Approved(job, ["container"]);
        var invention = status.Result!.Invention!.Invention!;
        port.Answer(job, status);
        host.World.Step();

        var typeId = InventionSystem.TypeIdFor(job.RequestId);
        var counted = Assert.Single(host.Inhabitants.EventsSince(0), e => e.Event.Kind == InventionSystem.StepsBelieved).Event;
        Assert.Equal(inventor.Id, counted.InhabitantId);
        Assert.Equal(typeId, counted.TargetId);
        var kept = believed.ToDictionary(b => b.Type, b => new BelievedMaterial(b.True.ToFrozenSet(StringComparer.Ordinal), b.False.ToFrozenSet(StringComparer.Ordinal)), StringComparer.Ordinal);
        var fits = Content.Value.Processes!.BelievedPossible(
            [.. invention.Steps.Select(s => (s.Process, (IReadOnlyList<string>)[.. s.Materials]))],
            type => kept.TryGetValue(type, out var m) ? m : BelievedMaterial.Nothing,
            Content.Value.Inventions.TechLevels.ToList().IndexOf(invention.TechLevel));
        var expected = string.Join(';', Enum.GetValues<BeliefFit>().Select(f => fits.Count(x => x == f)));
        Assert.Equal(expected, counted.Detail);
        Assert.Equal(invention.Steps.Count, counted.Detail!.Split(';').Sum(int.Parse));
        Assert.True(host.Types.Contains(typeId), "counting refuses nothing");
    }

    [Fact]
    public void ARefusedInventionLeavesNoTypeClosesTheWishAndWaitsForTheCooldown()
    {
        var port = new ScriptedJobPort(Keep);
        var host = World(port, 13);
        RunUntilJob(host, port);
        var job = port.Submitted.Single();
        var status = Approved(job, ["container"]);
        status.Result!.Invention!.Invention!.Materials = ["not_perceived_thing"];
        port.Answer(job, status);
        host.World.Step();

        Assert.False(host.Types.Contains(InventionSystem.TypeIdFor(job.RequestId)));
        Assert.Empty(host.Inventions.Wants);
        Assert.Contains(host.Inhabitants.EventsSince(0), e => e.Event.Kind == InventionSystem.Rejected);
        Assert.Contains(host.Inventions.Log.Entries, e => e.Kind == DecisionLogKind.JobResult && e.Note == "rejected:" + InventionCheck.MaterialNotPerceived);
        Assert.Empty(host.Chronicle.All);

        host.World.Run(host.World.Calendar.Settings.TicksPerHour);
        Assert.Single(port.Submitted);
    }

    [Fact]
    public void ARetryableErrorKeepsTheWishAndSendsItAgainWithANewRequestId()
    {
        var port = new ScriptedJobPort(Keep);
        var host = World(port, 14);
        RunUntilJob(host, port);
        var first = port.Submitted.Single();
        var error = new ServiceError { ContractVersion = ContractInfo.Version, RequestId = first.RequestId, Tick = first.Tick, Code = ServiceErrorCode.Model_unavailable, Message = "test", Retryable = true };
        port.AnswerError(first.RequestId, ContractSerializer.Serialize(error));
        host.World.Step();
        Assert.NotNull(Assert.Single(host.Inventions.Wants).RetryAtTick);

        host.World.Run((long)Content.Value.Inventions.Settings.RetryAfterMinutes * host.World.Calendar.Settings.TicksPerHour / 60);
        Assert.Equal(2, port.Submitted.Count);
        Assert.NotEqual(first.RequestId, port.Submitted[1].RequestId);
        Assert.Equal(port.Submitted[1].RequestId, Assert.Single(host.Inventions.Wants).RequestId);
    }

    [Fact]
    public void SaveAndLoadKeepInventionsRuntimeTypesWishesAndChronicle()
    {
        var port = new ScriptedJobPort(Keep);
        var host = World(port, 15);
        RunUntilJob(host, port);
        var job = port.Submitted.Single();
        port.Answer(job, Approved(job, ["container"]));
        host.World.Run(5);
        var typeId = InventionSystem.TypeIdFor(job.RequestId);
        host.Objects.Spawn(typeId, host.Inhabitants.All.Single().Position);
        var path = Path.Combine(_directory, "inventions.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));

        var state = SaveGameStore.Load(path);
        var loaded = StateCodec.Restore(Factory(new ReplayJobPort(host.Inventions.Log), new ReplayDecisionPort(host.Decisions.Log)), state);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        Assert.True(loaded.Types.Contains(typeId));
        Assert.Equal(host.Chronicle.All, loaded.Chronicle.All);
        Assert.Equal(host.Inventions.Log.Entries, loaded.Inventions.Log.Entries);
        Assert.NotNull(loaded.Inventions.Invention(typeId));
    }

    [Fact]
    public void ASaveGameOfVersionOneIsMigratedOnLoadWithoutChangingTheFile()
    {
        var host = SimulationHost.CreatePlaceholderWorld(ContentDirectory, 9, new MockDecisionPort(), "de");
        host.World.Run(120);

        // A B1 build knew beliefs without source or time (B4a-S5): what it saved loads as experienced at tick 0.
        foreach (var inhabitant in host.Inhabitants.All)
        {
            foreach (var (typeId, propertyId, belief) in inhabitant.Beliefs.All.ToList())
            {
                inhabitant.Beliefs.Set(typeId, propertyId, belief.Value, belief.Confidence);
            }

            // ... and no relationships (B4a R7/R8 sets them at the start).
            foreach (var (other, _) in inhabitant.Relationships.All.ToList())
            {
                inhabitant.Relationships.Remove(other);
            }

            // ... and its start pairs had met at the start (the rule before B2937), which the migration to schema 10 restores
            // for such a file - so this world stands for one of that build (A3096).
            foreach (var partner in host.Inhabitants.All.Where(o => o != inhabitant && o.Group == inhabitant.Group))
            {
                inhabitant.Met.Add(partner.Id);
            }
        }

        var path = Path.Combine(_directory, "v1.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));

        // Turn the file back into schema 1 (as written by the B1 build).
        File.Delete(path + ".sha256"); // edited like a save from before B2712: such saves have no checksum
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DROP TABLE inventions; DROP TABLE wants; DROP TABLE invention_timers; DROP TABLE job_log; DROP TABLE chronicle; DROP TABLE island; DROP TABLE relationships; DROP TABLE exploration; ALTER TABLE beliefs DROP COLUMN source; ALTER TABLE beliefs DROP COLUMN told_by; ALTER TABLE beliefs DROP COLUMN tick;
                DELETE FROM meta WHERE key = 'invention_counter';
                PRAGMA user_version = 1;
                """;
            command.ExecuteNonQuery();
        }

        var loaded = StateCodec.Restore(Factory(new ReplayJobPort(new DecisionLog()), new MockDecisionPort()), SaveGameStore.Load(path));
        // A B1 build kept no chronicle (its table is dropped above); since B2937 (A3096) the start pairs' first meeting is in the
        // chronicle of this run, so the chronicle is the one part a schema-1 file cannot carry - every other part loads alike.
        Assert.Equal(["chronicle"], Simulation.World.DifferentParts(host.World.StateHashes(), loaded.World.StateHashes()));
        Assert.Equal(1, SaveGameStore.VersionOf(path));
    }

    [Fact]
    public void AReplayFromSeedAndLogsGivesTheSameHash()
    {
        var port = new ScriptedJobPort(Keep);
        var original = World(port, 16);
        RunUntilJob(original, port);
        var job = port.Submitted.Single();
        port.Answer(job, Approved(job, ["container"]));
        original.World.Run(30);

        var replay = World(new ReplayJobPort(original.Inventions.Log), 16, new ReplayDecisionPort(original.Decisions.Log));
        replay.World.Run(original.World.Tick);
        Assert.Equal(original.World.StateHash(), replay.World.StateHash());
        Assert.True(replay.Types.Contains(InventionSystem.TypeIdFor(job.RequestId)));
    }

    [Fact]
    public void ABaseFunctionGivesItsPropertiesToTheNewTypeAndNothingElse()
    {
        // D827 R31: the effect comes only through granted properties; a function without fitting properties is only recorded.
        var rules = Content.Value.Inventions;
        var invention = Result([]).Invention!;
        invention.BaseFunction = "shelter";
        Assert.Contains("sheltering", rules.PropertiesOf(invention));
        Assert.Superset(rules.Settings.ImpliedProperties.ToHashSet(StringComparer.Ordinal), rules.PropertiesOf(invention).ToHashSet(StringComparer.Ordinal));
        invention.BaseFunction = "tool";
        Assert.Equal(rules.Settings.ImpliedProperties.Order(StringComparer.Ordinal), rules.PropertiesOf(invention).Order(StringComparer.Ordinal));

        // Every function has its name in both languages.
        foreach (var language in new[] { "de", "en" })
        {
            var catalogue = File.ReadAllText(Path.Combine(TestData.Root, "content", "i18n", language + ".json"));
            Assert.All(rules.BaseFunctions.Keys, id => Assert.Contains($"\"vocab.base_function.{id}\"", catalogue, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void AnInventedDiggingToolCarriesWhatDiggingAsksFor()
    {
        // A1533 (D711 section 6, B3048): digging deeper needs a held thing with the digging data's tool property, but no
        // base function granted it and material_transfer does not carry it (it is form, not stuff) - nobody could dig past
        // what bare hands reach: no ore, no deep clay, no well. The base function dig grants exactly that property.
        var rules = Content.Value.Inventions;
        var invention = Result([]).Invention!;
        invention.BaseFunction = "dig";
        Assert.Contains(Content.Value.Digging!.ToolProperty, rules.PropertiesOf(invention));

        // No other function gives it (a plain tool stays a tool).
        Assert.All(rules.BaseFunctions.Where(f => f.Key != "dig"), f => Assert.False(f.Value.Contains(Content.Value.Digging!.ToolProperty), f.Key));
        Assert.DoesNotContain(Content.Value.Digging!.ToolProperty, rules.Settings.MaterialTransfer ?? []);
    }

    [Fact]
    public void FoodComesOnlyFromMaterialsAndPoisonStaysPoison()
    {
        // D1096 #1: the process physics' no_new / never_remove hold for inventions too - the world knows the truth.
        var rules = Content.Value.Inventions;
        var objects = Content.Value.Objects;
        IEnumerable<string> Truth(string type) => objects.Contains(type) ? objects.TrueProperties(type) : [];
        var food = rules.NoNew.First();
        var plain = NearbyTypes.Where(t => !objects.TrueProperties(t).Contains(food)).ToArray();
        var withFood = objects.TypeIds.First(t => objects.TrueProperties(t).Contains(food));
        Assert.Contains(InventionCheck.PropertyWithoutSource, InventionCheck.Check(Result([food], plain), plain.ToHashSet(StringComparer.Ordinal), rules, truth: Truth));
        string[] fed = [withFood, plain[0]];
        Assert.DoesNotContain(InventionCheck.PropertyWithoutSource, InventionCheck.Check(Result([food], fed), fed.ToHashSet(StringComparer.Ordinal), rules, truth: Truth));

        // A thing made with a poisonous material is poisonous too, whatever the AI said.
        var keep = rules.NeverRemove.First(p => !rules.NoNew.Contains(p) && objects.TypeIds.Any(t => objects.TrueProperties(t).Contains(p)));
        var source = objects.TypeIds.First(t => objects.TrueProperties(t).Contains(keep));
        var made = Result([], [source, plain[0]]).Invention!;
        Assert.Contains(keep, rules.PropertiesOf(made, Truth));
        Assert.DoesNotContain(keep, rules.PropertiesOf(made));
    }

    [Fact]
    public void AMadeThingIsWhatItsMaterialsAndStepsMakeItWhatTheInventorClaimsIsItsGuess()
    {
        // D1097 (D1096 #1, B2746): the truth comes from the core; introduces is only what the inventor expects.
        var rules = Content.Value.Inventions;
        Assert.True(rules.Derives);
        var objects = Content.Value.Objects;
        IEnumerable<string> Truth(string type) => objects.Contains(type) ? objects.TrueProperties(type) : [];
        var transfer = rules.Settings.MaterialTransfer!.ToHashSet(StringComparer.Ordinal);

        // A claim no material and no step backs is not the truth.
        var claim = transfer.First(p => !NearbyTypes.Any(t => objects.TrueProperties(t).Contains(p)));
        var invention = Result([claim]).Invention!;
        invention.Steps.Clear();
        Assert.DoesNotContain(claim, rules.PropertiesOf(invention, Truth));

        // What a material has and the list passes on, the thing has; what the list does not pass on, it has not.
        var material = objects.TypeIds.First(t => objects.TrueProperties(t).Any(transfer.Contains));
        var made = Result([], [material, material]).Invention!;
        made.Steps.Clear();
        var expected = objects.TrueProperties(material).Where(transfer.Contains);
        Assert.Superset(expected.ToHashSet(StringComparer.Ordinal), rules.PropertiesOf(made, Truth).ToHashSet(StringComparer.Ordinal));
        Assert.DoesNotContain(rules.PropertiesOf(made, Truth), p => objects.TrueProperties(material).Contains(p) && !transfer.Contains(p) && !rules.NeverRemove.Contains(p) && !rules.Settings.ImpliedProperties.Contains(p));
    }

    [Fact]
    public void AStepChangesItsTargetAndWhatItUsesUpTheToolStaysAsItIs()
    {
        // Review GW2 #424: a tool a step works with is not worked on - its properties count as they are.
        var objects = Content.Value.Objects;
        var steps = Content.Value.Processes!;
        var types = objects.TypeIds.Select(t => (Id: t, Properties: objects.TrueProperties(t))).ToList();
        foreach (var process in Content.Value.Vocabularies[VocabularyKind.Process].Entries.Select(e => e.Id))
        {
            foreach (var a in types)
            {
                foreach (var b in types.Where(b => b.Id != a.Id))
                {
                    if (steps.StepResult(process, [a.Properties, b.Properties], null) is { } result && result.Worked.Count == 1)
                    {
                        // The other material is not worked on: its properties are not replaced by the step's result.
                        Assert.DoesNotContain(1 - result.Worked[0], result.Worked);
                        return;
                    }
                }
            }
        }

        Assert.Fail("the data have no step with a material that is not worked on (a tool)");
    }

    [Fact]
    public void AFunctionTheGuardNamesSheltersOnlyInAWorldOfTheOldLaws()
    {
        // A3206 (D4694 Nr. 2): in a world of the new laws a named function makes nothing true - the plan's measures do; a
        // world from before (laws version 0) keeps what the function granted.
        foreach (var laws in new[] { SimulationHost.CurrentLawsVersion, 0 })
        {
            var port = new ScriptedJobPort(Keep);
            var host = World(port, 16);
            host.UseLaws(laws);
            RunUntilJob(host, port);
            var job = port.Submitted.Single();
            var answer = Approved(job, []);
            answer.Result!.Invention!.Invention!.BaseFunction = "shelter";
            port.Answer(job, answer);
            host.World.Run(30);
            var type = InventionSystem.TypeIdFor(job.RequestId);
            Assert.Equal(laws == 0, host.Types.HasProperty(type, "sheltering"));
            Assert.Equal("shelter", host.Inventions.Invention(type)?.BaseFunction);
        }
    }

    [Fact]
    public void TheFinalCheckRefusesWhatTheDataForbid()
    {
        var rules = Content.Value.Inventions;
        var perceived = NearbyTypes.ToHashSet(StringComparer.Ordinal);
        Assert.Empty(InventionCheck.Check(Result(["container"]), perceived, rules));

        Assert.Equal([InventionCheck.NotApproved], InventionCheck.Check(Mutate(r => r.Decision = InventionResultDecision.Reject), perceived, rules));
        Assert.Equal([InventionCheck.NotApproved], InventionCheck.Check(Mutate(r => r.Rounds.Last().Decision = GuardVerdictDecision.Revise), perceived, rules));
        Assert.Contains(InventionCheck.MaterialNotPerceived, InventionCheck.Check(Mutate(r => r.Invention!.Steps.First().Materials = ["not_perceived_thing"]), perceived, rules));
        Assert.Contains(InventionCheck.UnknownProperty, InventionCheck.Check(Mutate(r => r.Invention!.Introduces = ["no_such_property"]), perceived, rules));
        Assert.Contains(InventionCheck.UnknownPurpose, InventionCheck.Check(Mutate(r => r.Invention!.Purpose = "no_such_action"), perceived, rules));
        // A1390 PR2 (B2732): a partnership word exists in the world, but nothing is made for it (no_invention).
        Assert.Contains(InventionCheck.UnknownPurpose, InventionCheck.Check(Mutate(r => r.Invention!.Purpose = "propose_partnership"), perceived, rules));
        Assert.Contains(InventionCheck.UnknownProcess, InventionCheck.Check(Mutate(r => r.Invention!.Steps.First().Process = "no_such_process"), perceived, rules));
        Assert.Contains(InventionCheck.TechLevel, InventionCheck.Check(Mutate(r => r.Invention!.TechLevel = rules.TechLevels[^1]), perceived, rules));
        Assert.Contains(InventionCheck.TooLarge, InventionCheck.Check(Mutate(r => r.Invention!.SizeM.X = rules.Settings.Limits.MaxSizeM * 2), perceived, rules));
        Assert.Contains(InventionCheck.NameNotAllowed, InventionCheck.Check(Mutate(r => r.Invention!.Name.En = BlockedWord()), perceived, rules));

        // "downsize" in the last round is an approval of the smaller version.
        Assert.Empty(InventionCheck.Check(Mutate(r => r.Rounds.Last().Decision = GuardVerdictDecision.Downsize), perceived, rules));

        // New needs and abilities: actions from the vocabulary, names through the content guard.
        var action = rules.Actions.Order(StringComparer.Ordinal).First();
        Assert.Empty(InventionCheck.Check(Mutate(r => r.Invention!.IntroducesNeeds = [new NewNeed { Id = "test_need", NameDe = "Ruhe", NameEn = "calm", DecayPerDay = 0.1, Actions = [action] }]), perceived, rules));
        Assert.Contains(InventionCheck.UnknownAction, InventionCheck.Check(Mutate(r => r.Invention!.IntroducesAbilities = [new NewAbility { Id = "test_ability", NameDe = "Flechten", NameEn = "braiding", StartLevel = 0.1, Actions = ["no_such_action"] }]), perceived, rules));
        Assert.Contains(InventionCheck.NameNotAllowed, InventionCheck.Check(Mutate(r => r.Invention!.IntroducesNeeds = [new NewNeed { Id = "test_need", NameDe = "Ruhe", NameEn = BlockedWord(), DecayPerDay = 0.1, Actions = [action] }]), perceived, rules));

        // B2531: a property the data mark as one of living beings is refused.
        var living = rules with { Settings = Copy(rules.Settings, s => s.LivingProperties = ["container"]) };
        Assert.Contains(InventionCheck.LivingProperty, InventionCheck.Check(Result(["container"]), perceived, living));

        // Point 11 (D827 R31): a base function from the list passes, one outside it never; a missing one only while the data allow it.
        Assert.Empty(InventionCheck.Check(Mutate(r => r.Invention!.BaseFunction = "container"), perceived, rules));
        Assert.Contains(InventionCheck.UnknownBaseFunction, InventionCheck.Check(Mutate(r => r.Invention!.BaseFunction = "no_such_function"), perceived, rules));
        var strict = rules with { Settings = Copy(rules.Settings, s => s.RequireBaseFunction = true) };
        Assert.Contains(InventionCheck.MissingBaseFunction, InventionCheck.Check(Result(["container"]), perceived, strict));
        Assert.Empty(InventionCheck.Check(Mutate(r => r.Invention!.BaseFunction = "container"), perceived, strict));

        InventionResult Mutate(Action<InventionResult> change)
        {
            var result = Result(["container"]);
            change(result);
            return result;
        }
    }

    [Fact]
    public void AnApprovedInventionBringsItsNewSkillIntoTheRegister()
    {
        // A1372 (B4b R11): introduces_abilities -> skill register, saved with the world; a duplicate is dropped.
        var port = new ScriptedJobPort(Keep);
        var host = World(port, 12);
        RunUntilJob(host, port);
        var job = port.Submitted.Single();
        var status = Approved(job, ["container"]);
        status.Result!.Invention!.Invention!.IntroducesAbilities =
        [
            new NewAbility { Id = "braiding", NameDe = "Flechten", NameEn = "braiding", StartLevel = 0.1, Actions = ["combine", "use"] },
            new NewAbility { Id = "building", NameDe = "Bauen", NameEn = "building", StartLevel = 0.1, Actions = ["use"] },
        ];
        var before = host.World.StateHash();
        port.Answer(job, status);
        host.World.Step();

        var typeId = InventionSystem.TypeIdFor(job.RequestId);
        var added = Assert.Single(host.Skills.Added);
        Assert.Equal(("braiding", "Flechten", typeId), (added.Id, added.NameDe, added.SourceTypeId));
        Assert.Contains(host.Skills.PractisedBy("combine"), p => p.Skill == "braiding");
        Assert.Contains(host.Inhabitants.Events, e => e.Kind == SkillRegister.SkillRefused && e.TargetId == typeId && e.Detail == SkillRegister.ReasonTaken);
        Assert.NotEqual(before, host.World.StateHash());

        var path = Path.Combine(Path.GetTempPath(), "gw-skills-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var loaded = StateCodec.Restore(Factory(new ReplayJobPort(host.Inventions.Log), new ReplayDecisionPort(host.Decisions.Log)), SaveGameStore.Load(path));
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
            Assert.Equal(["combine", "use"], Assert.Single(loaded.Skills.Added).Actions);
        }
        finally
        {
            File.Delete(path);
        }
    }

    internal static SimulationHost World(IJobPort? port, ulong seed, IDecisionPort? decisions = null)
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, seed, decisions ?? new MockDecisionPort(), "de", port);
        var model = Content.Value.InhabitantModel;
        var needs = model.Needs.ToDictionary(n => n.Id, n => n.Id == Need ? 0.0 : 1.0, StringComparer.Ordinal);
        var moods = model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal);
        var traits = model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal);
        host.Inhabitants.Add(new Inhabitant("inh-000001", "female", 1, new Position(0, 0), needs, moods, traits, model.WillToLive.Start));
        for (var i = 0; i < NearbyTypes.Length; i++)
        {
            host.Objects.Spawn(NearbyTypes[i], new Position(1 + i, 0));
        }

        return host;
    }

    private static SimulationHostFactory Factory(IJobPort jobs, IDecisionPort decisions)
    {
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        return new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, decisions, "de", jobs);
    }

    /// <summary>Runs game hours with the given needs held at their values and every other satisfied.</summary>
    private static void Hold(SimulationHost host, int hours, params (string Need, double Value)[] held)
    {
        var inhabitant = host.Inhabitants.All.Single();
        for (var i = 0; i < hours * host.World.Calendar.Settings.TicksPerHour; i++)
        {
            foreach (var need in inhabitant.Needs.Keys.ToList())
            {
                inhabitant.Needs[need] = 1.0;
            }

            foreach (var (need, value) in held)
            {
                inhabitant.Needs[need] = value;
            }

            host.World.Step();
        }
    }

    // Something to build with beside the inhabitant, wherever it walked.
    private static void Provide(SimulationHost host)
    {
        var at = host.Inhabitants.All.Single().Position;
        host.Objects.Spawn("flint", new Position(at.X + 1, at.Z));
    }

    /// <summary>A lasting lack becomes a wish that is refused: from here its need rests.</summary>
    private static void RefusedWish(SimulationHost host, ScriptedJobPort port, string need)
    {
        Provide(host);
        Hold(host, Content.Value.Inventions.Settings.Trigger.HoursBelow + 1, (need, 0.0));
        Assert.Equal([need], Wishes(port));
        Refuse(host, port);
    }

    private static void Refuse(SimulationHost host, ScriptedJobPort port)
    {
        var job = port.Submitted.Last(j => j.Kind == JobKind.Invention);
        var status = Approved(job, ["container"]);
        status.Result!.Invention!.Invention!.Materials = ["not_perceived_thing"];
        port.Answer(job, status);
        host.World.Step();
        Assert.Empty(host.Inventions.Wants);
        Provide(host);
    }

    private static List<InventionPayloadTrigger> Occasions(ScriptedJobPort port) =>
        [.. port.Submitted.Where(j => j.Kind == JobKind.Invention).Select(j => j.Payload.Invention!.Trigger)];

    private static List<string> Wishes(ScriptedJobPort port) =>
        [.. port.Submitted.Where(j => j.Kind == JobKind.Invention).Select(j => j.Payload.Invention!.Want)];

    internal static void RunUntilJob(SimulationHost host, ScriptedJobPort port)
    {
        var limit = (Content.Value.Inventions.Settings.Trigger.HoursBelow + 2) * host.World.Calendar.Settings.TicksPerHour;
        for (var i = 0; i < limit && port.Submitted.Count == 0; i++)
        {
            host.World.Step();
        }

        Assert.NotEmpty(port.Submitted);
    }

    /// <summary>The contract example of an approved invention, fitted to the job (test data).</summary>
    internal static JobStatus Approved(GenerationJob job, string[] introduces)
    {
        var example = File.ReadAllText(Path.Combine(TestData.Root, "contracts", "examples", "valid", "job-status.invention-approved.json"));
        var status = ContractSerializer.Deserialize<JobStatus>(example);
        status.JobId = job.RequestId;
        status.Tick = job.Tick;
        status.Result!.Invention = Result(introduces, [.. job.Payload.Invention!.Materials.Select(m => m.Type)]);
        return status;
    }

    private static InventionResult Result(string[] introduces, string[]? materials = null)
    {
        var example = File.ReadAllText(Path.Combine(TestData.Root, "contracts", "examples", "valid", "job-status.invention-approved.json"));
        var result = ContractSerializer.Deserialize<JobStatus>(example).Result!.Invention!;
        var used = materials ?? NearbyTypes;
        var invention = result.Invention!;
        invention.Materials = [used[0]];
        foreach (var step in invention.Steps)
        {
            step.Materials = [used[^1]];
        }

        invention.Introduces = introduces;
        invention.TechLevel = Content.Value.Inventions.Settings.TechLevel;
        invention.SizeM.X = invention.SizeM.Y = invention.SizeM.Z = Content.Value.Inventions.Settings.Limits.MaxSizeM / 2;
        return result;
    }

    private static InventionSettings Copy(InventionSettings settings, Action<InventionSettings> change)
    {
        var copy = ContractSerializer.Deserialize<InventionSettings>(ContractSerializer.Serialize(settings));
        change(copy);
        return copy;
    }

    /// <summary>A term the content guard blocks, taken from the safety data (no literal here).</summary>
    private static string BlockedWord()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(ContentDirectory, "safety", "rules.json")));
        return doc.RootElement.GetProperty("categories")[0].GetProperty("terms_en")[0].GetString()!;
    }

    /// <summary>
    /// The night's memory and dream jobs of the thirsty test inhabitant are not what these tests are about (B2681:
    /// kept awake by thirst it sleeps later and remembers more, so they can come first).
    /// </summary>
    internal static bool Keep(GenerationJob job) => job.Kind is not (JobKind.Memory or JobKind.Dream or JobKind.Review);
}
