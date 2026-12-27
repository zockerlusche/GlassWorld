using System.Text.Json;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Night;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.Player;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1585 (B7 R18-R22, B2592, B2687): with the review data enabled the compute night sends one look back per
/// inhabitant instead of the memory job, and the core checks the answer again (GW1 #22713): ideas only on what the
/// inhabitant believes, intentions only with the data's actions; ideas and intentions are saved and hashed.
/// The shipped data keep it off (memory jobs as before, NightJobsTests). A1651: the look back carries the callings and
/// the life record (A2405) and may name a calling; the core takes a checked name once.
/// </summary>
public sealed class NightReviewTests
{
    private static readonly string ShippedContent = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<string> OwnContent = new(CopyContentWithReviewOn);
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(OwnContent.Value));

    [Fact]
    public void TheShippedDataHaveTheLookBackOn()
    {
        // B2698 (TL, D971): switched on with the night questions that ask without a notice.
        Assert.True(ContentSet.Load(ShippedContent).Knowledge.Review!.Enabled);
    }

    [Fact]
    public void WithTheDataOnTheNightSendsALookBackWithTheFundbuchInsteadOfTheMemoryJob()
    {
        var (host, a, port) = World();

        RunIntoTheNight(host);

        var job = Assert.Single(port.Submitted);
        Assert.Empty(ContractValidator.Validate("generation-job", port.Json[job.RequestId]));
        Assert.Equal(JobKind.Review, job.Kind);
        var review = job.Payload.Review!;
        var settings = Content.Value.Knowledge.Review!;
        Assert.Equal(settings.IntentionActions, review.Actions);
        Assert.Contains(review.Knowledge, k => k.Subject.Id == "flint" && k.Property == "sharp");
        Assert.Equal(Content.Value.Knowledge.Memory!.CondenseAt, review.Events.Count);
        Assert.True(Assert.Single(host.NightJobs.MemoryJobs).Review);
    }

    [Fact]
    public void OnlyWithTheDataTheLookBackSaysHowFarTheWarmthCanFallAndNothingElseChanges()
    {
        // A3308 (GWTL #57608): the air never pushes warmth below the data's floor; with floor_told the job says it.
        static string Sent(bool? told, out GenerationJob job)
        {
            var (host, _, port) = World();
            host.Content.InhabitantModel.ComfortZone!.FloorTold = told;
            RunIntoTheNight(host);
            job = Assert.Single(port.Submitted);
            Assert.Empty(ContractValidator.Validate("generation-job", port.Json[job.RequestId]));
            return port.Json[job.RequestId];
        }

        var off = Sent(false, out _);
        var on = Sent(true, out var job);
        var zone = Content.Value.InhabitantModel.ComfortZone!;
        Assert.Equal((zone.Need, zone.Floor), Assert.Single(job.Payload.Review!.Needs.Where(n => n.Floor is not null).Select(n => (n.Id, n.Floor))));
        Assert.DoesNotContain("\"floor\"", off, StringComparison.Ordinal);
        Assert.Equal(off, Sent(null, out _));
        foreach (var need in job.Payload.Review!.Needs)
        {
            need.Floor = null;
        }

        Assert.NotEqual(off, on);
        Assert.Equal(off, ContractSerializer.Serialize(job));
    }

    [Fact]
    public void TheLookBackGetsWhatTheVoiceSaidAsItWasSaidAndNothingElseCarriesWords()
    {
        // A2809 (B2932, B2585): the remembered utterance keeps the player's words for the night's look back; other events
        // carry none. Only what was said - the job says nothing about whether it is true.
        var (host, a, port) = World();
        var memory = Content.Value.Knowledge.Memory!;
        var entries = new List<MemoryEntry> { new(1, 90, ConversationSystem.VoiceSpoke, null, null, true, Said: "Am Abend wird es kalt.") };
        entries.AddRange(a.Memory.Events.Take(memory.CondenseAt - 1).Select((e, i) => e with { Seq = i + 2 }));
        a.Memory.Restore(a.Memory.Summary, entries.Count, entries, []);

        RunIntoTheNight(host);

        var job = Assert.Single(port.Submitted);
        Assert.Empty(ContractValidator.Validate("generation-job", port.Json[job.RequestId]));
        var said = Assert.Single(job.Payload.Review!.Events, e => e.Said is not null);
        Assert.Equal((ConversationSystem.VoiceSpoke, "Am Abend wird es kalt."), (said.Kind, said.Said));
    }

    [Fact]
    public void AGoodLookBackKeepsTheMemoryAnIdeaAnIntentionAndDropsWhatItDoesNotKnow()
    {
        var (host, a, port) = World();
        RunIntoTheNight(host);
        var job = Assert.Single(port.Submitted);
        var formative = job.Payload.Review!.Events.Where(e => e.Formative).Select(e => e.Tick).ToList();

        var answer = Status(job, new ReviewResult
        {
            Summary = "Found a sharp stone. Hazelnuts are good.",
            Kept = formative,
            Dream = new DreamResult { Text = new GeneratedText { Locale = Locale.De, Text = "Ich träume vom Strand." }, Tone = "calm", About = null },
            Ideas =
            [
                new ReviewIdeaResult { Id = null, Text = "The sharp stone might open a nut.", Roots = [Type("flint"), Type("hazelnut")], Thought = new GeneratedText { Locale = Locale.De, Text = "Was, wenn ich die Nuss mit dem Stein öffne?" } },
                new ReviewIdeaResult { Id = null, Text = "Fire from nothing.", Roots = [Type("fire")], Thought = null },
                new ReviewIdeaResult { Id = null, Text = "A known type posing as someone.", Roots = [new Subject { Kind = SubjectKind.Inhabitant, Id = "flint" }], Thought = null }, // review GW1 #328: roots by kind
            ],
            Intentions =
            [
                new ReviewIntention { Action = "show", About = Type("hazelnut"), Thought = new GeneratedText { Locale = Locale.De, Text = "Heute zeige ich die Nüsse." } },
                new ReviewIntention { Action = "fly", About = null, Thought = null },
            ],
            MorningMood = "joy",
        });
        port.Answer(job, answer);
        host.World.Step();

        Assert.Equal("Found a sharp stone. Hazelnuts are good.", a.Memory.Summary);
        var idea = Assert.Single(a.Ideas.Ideas);
        Assert.Equal([new IdeaRoot("type", "flint"), new IdeaRoot("type", "hazelnut")], idea.Roots);
        Assert.Equal(Content.Value.Knowledge.Review!.IdeaStart, idea.Strength);
        var intention = Assert.Single(a.Ideas.Intentions);
        Assert.Equal(("show", "type", "hazelnut"), (intention.Action, intention.AboutKind, intention.AboutId));
        Assert.Contains(host.Inventions.Log.Entries, e => e.RequestId == job.RequestId && e.Note is { } n && n.Contains("idea", StringComparison.Ordinal) && n.Contains("intention", StringComparison.Ordinal));
    }

    [Fact]
    public void ACheckedDreamIsReportedOnceAndOnlyWhenTheLookBackIsApplied()
    {
        // A3042 (rest of A2785, B2776): the core reports `dreamed` only from the applied look back - not while the job
        // is out (the game holds the world through the dream scene, so the first step after the answer is the end of
        // that held night) - with the dream's text and tone, and never a second time.
        var (host, a, port) = World();
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        RunIntoTheNight(host);
        var job = Assert.Single(port.Submitted);

        host.World.Run(30);
        Assert.DoesNotContain(events, e => e.Kind == NightJobsSystem.DreamEvent);

        port.Answer(job, Status(job, new ReviewResult
        {
            Summary = "Found a sharp stone.",
            Kept = [.. job.Payload.Review!.Events.Where(e => e.Formative).Select(e => e.Tick)],
            Dream = new DreamResult { Text = new GeneratedText { Locale = Locale.De, Text = "Ich träume vom Strand." }, Tone = "calm", About = null },
        }));
        var tick = host.World.Tick;
        host.World.Step();

        var dream = Assert.Single(events, e => e.Kind == NightJobsSystem.DreamEvent);
        Assert.Equal((tick, a.Id, "Ich träume vom Strand.", "calm"), (dream.Tick, dream.InhabitantId, dream.Text, dream.Detail));
        Assert.Equal("Found a sharp stone.", a.Memory.Summary);

        host.World.Run(host.World.Calendar.TicksPerDay);
        Assert.Single(events, e => e.Kind == NightJobsSystem.DreamEvent);
    }

    [Fact]
    public void ADreamTheContentGuardRefusesIsNotReportedAndTheRestOfTheLookBackStands()
    {
        // A3042: the core checks the dream again (the service did already); a refused dream leaves no `dreamed`, while
        // the memory and an idea of the same look back still hold.
        var (host, a, port) = World();
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        RunIntoTheNight(host);
        var job = Assert.Single(port.Submitted);

        port.Answer(job, Status(job, new ReviewResult
        {
            Summary = "Found a sharp stone.",
            Kept = [.. job.Payload.Review!.Events.Where(e => e.Formative).Select(e => e.Tick)],
            Dream = new DreamResult { Text = new GeneratedText { Locale = Locale.En, Text = "I dream of " + BlockedWord() + "." }, Tone = "calm", About = null },
            Ideas = [new ReviewIdeaResult { Id = null, Text = "The sharp stone might open a nut.", Roots = [Type("flint"), Type("hazelnut")], Thought = null }],
        }));
        host.World.Step();
        host.World.Run(host.World.Calendar.TicksPerDay);

        Assert.DoesNotContain(events, e => e.Kind == NightJobsSystem.DreamEvent);
        Assert.Equal("Found a sharp stone.", a.Memory.Summary);
        Assert.Equal([new IdeaRoot("type", "flint"), new IdeaRoot("type", "hazelnut")], Assert.Single(a.Ideas.Ideas).Roots);
    }

    [Fact]
    public void TheNightConsolidatesOnlyWhatTheLookBackWorksOnNotEverythingInTheFundbuch()
    {
        // A1652 (review GWTL #622): an idea's roots count as used tonight; a belief that only stood in the Fundbuch does not.
        var (host, a, port) = World();
        RunIntoTheNight(host);
        var job = Assert.Single(port.Submitted);
        var types = job.Payload.Review!.Knowledge.Select(k => k.Subject.Id).Distinct(StringComparer.Ordinal).ToList();
        Assert.True(types.Count >= 2, "the Fundbuch names at least two kinds of thing");
        var (worked, untouched) = (types[0], types[1]);
        var consolidated = new List<string>();
        var forward = host.NightJobs.Consolidated;
        host.NightJobs.Consolidated = (who, type, property, tick) =>
        {
            consolidated.Add(type);
            forward?.Invoke(who, type, property, tick);
        };

        port.Answer(job, Status(job, new ReviewResult
        {
            Summary = "A day by the shore.",
            Kept = [.. job.Payload.Review.Events.Where(e => e.Formative).Select(e => e.Tick)],
            Ideas = [new ReviewIdeaResult { Id = null, Text = "Something could be done with it.", Roots = [Type(worked)], Thought = null }],
            Intentions = [],
            MorningMood = "joy",
        }));
        host.World.Step();

        Assert.Single(a.Ideas.Ideas);
        Assert.Contains(worked, consolidated);
        Assert.DoesNotContain(untouched, consolidated);
        Assert.All(a.Beliefs.About(worked), b => Assert.True(host.Forgetting.DaysUsed(a.Id, worked, b.PropertyId) >= 1));
    }

    [Fact]
    public void WithMoreDriveAnIdeaRipensFaster()
    {
        // A1694 (D1086): idea_grow x the data's drive factor - how fast, never which idea.
        var review = Content.Value.Knowledge.Review!;
        var curve = review.IdeaGrowByTrait!;
        var (host, a, port) = World();
        a.Traits[curve.Trait] = 0.9;
        var idea = a.Ideas.Take(null, "The sharp stone might open a nut.", [new IdeaRoot("type", "flint")], 10, review.IdeaStart, review.IdeaGrow, review.MaxIdeas);
        RunIntoTheNight(host);
        var job = Assert.Single(port.Submitted);
        var formative = job.Payload.Review!.Events.Where(e => e.Formative).Select(e => e.Tick).ToList();
        port.Answer(job, Status(job, new ReviewResult
        {
            Summary = "A day by the stones.",
            Kept = formative,
            Dream = new DreamResult { Text = new GeneratedText { Locale = Locale.De, Text = "Ich träume von Steinen." }, Tone = "calm", About = null },
            Ideas = [new ReviewIdeaResult { Id = idea.Id, Text = "The sharp stone might open a nut.", Roots = [Type("flint")], Thought = null }],
            Intentions = [],
            MorningMood = "joy",
        }));
        host.World.Step();

        var factor = TraitFactor.Of(curve, a.Traits);
        Assert.True(factor > 1);
        Assert.Equal(review.IdeaStart + (review.IdeaGrow * factor), a.Ideas.Ideas.Single(i => i.Id == idea.Id).Strength, 9);
    }

    [Fact]
    public void IdeasAndIntentionsAreSavedAndHashedOnlyWhenThereAreAny()
    {
        var (host, a, _) = World();
        var before = host.World.StateHash();
        a.Ideas.Take(null, "A thought.", [new IdeaRoot("type", "flint")], 10, 0.3, 0.2, 8);
        a.Ideas.Intend([new Intention("show", "type", "flint", 10)]);
        Assert.NotEqual(before, host.World.StateHash());

        var restored = StateCodec.Restore(new SimulationHostFactory(host.Content, host.DeciderSettings, new SilentDecisionPort(), "de"), StateCodec.Capture(host));
        Assert.Equal(host.World.StateHash(), restored.World.StateHash());
        Assert.Equal(a.Ideas.Ideas, restored.Inhabitants.All.Single().Ideas.Ideas);
    }

    [Fact]
    public void TheLookBackSeesTheCallingsAndTheLifeRecordAndAnUnnamedCallingKeepsTheFirstCheckedName()
    {
        // A1651 (B2707): the core found the callings (A2405); the inhabitant names them in its look back, the core checks.
        var (host, a, port) = World();
        var activities = host.Activities!;
        activities.Restore([Counted(a.Id, ["gathering", "fire"])]);
        RunIntoTheNight(host);
        var job = Assert.Single(port.Submitted);
        Assert.Empty(ContractValidator.Validate("generation-job", port.Json[job.RequestId]));
        var review = job.Payload.Review!;
        Assert.Equal([("gathering", (string?)null), ("fire", null)], review.Callings!.Select(c => (c.Field, c.Name)));
        Assert.Equal([3L, 4L], review.RecentDays!.Select(d => (long)d.Day));
        Assert.Equal(["gathering", "fire"], review.RecentDays!.Last().Fields);

        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        var formative = review.Events.Where(e => e.Formative).Select(e => e.Tick).ToList();
        port.Answer(job, Status(job, new ReviewResult
        {
            Summary = "Another day of gathering.",
            Kept = formative,
            Dream = null,
            Ideas = [],
            Intentions = [],
            MorningMood = null,
            CallingNames =
            [
                new CallingName { Field = "gathering", Name = new Thought { Locale = Locale.De, Text = "Sammlerin" } },
                new CallingName { Field = "exploring", Name = new Thought { Locale = Locale.De, Text = "Wanderin" } }, // not its calling
            ],
        }));
        host.World.Step();

        Assert.Equal("Sammlerin", activities.NameOf(a.Id, "gathering"));
        Assert.Null(activities.NameOf(a.Id, "fire"));
        Assert.Null(activities.NameOf(a.Id, "exploring"));
        var named = Assert.Single(events, e => e.Kind == ActivitiesSystem.CallingNamed);
        Assert.Equal(("gathering", "Sammlerin"), (named.Detail, named.Text));
        Assert.Contains(host.Inventions.Log.Entries, e => e.RequestId == job.RequestId && e.Note is { } n && n.Contains("calling_name", StringComparison.Ordinal));

        // Too long for the contract: not taken. The first name stays.
        Assert.False(activities.NameCalling(host.World, a.Id, "fire", new string('x', ActivitiesSystem.NameMaxLength + 1)));
        Assert.False(activities.NameCalling(host.World, a.Id, "gathering", "Pflückerin"));
        Assert.Equal("Sammlerin", activities.NameOf(a.Id, "gathering"));
    }

    [Fact]
    public void ANameOfACallingIsSavedAndHashedOnlyOnceThereIsOne()
    {
        var (host, a, _) = World();
        var activities = host.Activities!;
        activities.Restore([Counted(a.Id, ["gathering"])]);
        var before = host.World.StateHash();
        Assert.Equal(before, StateCodec.Restore(new SimulationHostFactory(host.Content, host.DeciderSettings, new SilentDecisionPort(), "de"), StateCodec.Capture(host)).World.StateHash());

        Assert.True(activities.NameCalling(host.World, a.Id, "gathering", "  Sammlerin  "));
        Assert.NotEqual(before, host.World.StateHash());
        var restored = StateCodec.Restore(new SimulationHostFactory(host.Content, host.DeciderSettings, new SilentDecisionPort(), "de"), StateCodec.Capture(host));
        Assert.Equal(host.World.StateHash(), restored.World.StateHash());
        Assert.Equal("Sammlerin", restored.Activities!.NameOf(a.Id, "gathering"));
    }

    /// <summary>A counting with the given callings and two days of record (days 3 and 4).</summary>
    private static CountedLife Counted(string id, string[] callings) => new(
        id,
        new Dictionary<string, int[]>(StringComparer.Ordinal),
        new Dictionary<string, double>(StringComparer.Ordinal) { ["gathering"] = 4.0 },
        [],
        [new LifeDay(3, ["fire", "gathering"]), new LifeDay(4, ["gathering", "fire"])],
        callings);

    private static Subject Type(string id) => new() { Kind = SubjectKind.Type, Id = id };

    private static string BlockedWord()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(ShippedContent, "safety", "rules.json")));
        return doc.RootElement.GetProperty("categories")[0].GetProperty("terms_en")[0].GetString()!;
    }

    private static JobStatus Status(GenerationJob job, ReviewResult result) => new()
    {
        ContractVersion = ContractInfo.Version,
        JobId = job.RequestId,
        Tick = job.Tick,
        Kind = JobKind.Review,
        State = JobState.Done,
        Result = new JobResult { Review = result },
        Error = null,
        Provenance = new JobProvenance { Source = JobProvenanceSource.Mock, Model = "mock", PromptVersion = null, Seed = job.Seed, LatencyMs = 0, Attempts = 1 },
    };

    private static (SimulationHost Host, Inhabitant A, ScriptedJobPort Port) World()
    {
        var port = new ScriptedJobPort(Keep);
        var host = SimulationHost.CreateEmpty(OwnContent.Value, 21, new SilentDecisionPort(), "de", port);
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
        a.Activity = new Activity("idle", null, new Position(0, 0), 1_000_000);
        a.Beliefs.Set("flint", "sharp", true, 0.8, KnowledgeSources.Seen, null, 5);
        a.Beliefs.Set("hazelnut", "edible", true, 1.0, KnowledgeSources.Experienced, null, 6);
        var memory = Content.Value.Knowledge.Memory!;
        for (var i = 0; i < memory.CondenseAt; i++)
        {
            a.Memory.Remember(100 + (i * 3), "eat", InhabitantsSystem.AboutType, "hazelnut", formative: i == 0, memory.MaxEvents);
        }

        return (host, a, port);
    }

    private static void RunIntoTheNight(SimulationHost host)
    {
        var limit = host.World.Tick + (2 * host.World.Calendar.TicksPerDay);
        while (!host.NightJobs.NightBegins(host.World))
        {
            Assert.True(host.World.Tick < limit, "no night began within two days");
            host.World.Step();
        }

        host.World.Step();
    }

    private static string CopyContentWithReviewOn()
    {
        var target = Path.Combine(Path.GetTempPath(), "glassworld-review-content-" + Path.GetRandomFileName());
        foreach (var file in Directory.EnumerateFiles(ShippedContent, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(target, Path.GetRelativePath(ShippedContent, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        var path = Path.Combine(target, "knowledge", "settings.json");
        var settings = ContractSerializer.Deserialize<KnowledgeSettings>(File.ReadAllText(path));
        settings.Review!.Enabled = true;
        File.WriteAllText(path, ContractSerializer.Serialize(settings));
        return target;
    }

    private sealed class SilentDecisionPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }

    /// <summary>Night jobs (memory, review, question) count as submitted here; other kinds are left out.</summary>
    private static bool Keep(GenerationJob job) => job.Kind is JobKind.Memory or JobKind.Review or JobKind.Question;
}
