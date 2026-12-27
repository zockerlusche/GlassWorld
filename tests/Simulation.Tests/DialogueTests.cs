using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1735 (B2782, D1119 step 3): when one inhabitant starts talking to another, the core sends one dialogue
/// job; the turns that pass the core's checks become said events of both, with target, the talk's id, turn
/// and turns. At most one job per pair and the data's hours, a job without an answer in time is dropped, and
/// nothing of it changes the world. Saved, loaded and hashed like the other job state.
/// </summary>
public sealed class DialogueTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-dialogue-" + Guid.NewGuid().ToString("N"));

    public DialogueTests() => Directory.CreateDirectory(_directory);

    private static DialogueSettings Settings => Content.Value.Conversation.Dialogue!;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void StartingToTalkSendsOneDialogueJobWithBothSpeakersTheOneWhoBeganFirst()
    {
        var (host, port) = World();
        host.Inhabitants.Get("inh-000001").KnownNames.Add("inh-000002");

        Talk(host, "inh-000001", "inh-000002");

        var job = Assert.Single(port.Submitted);
        Assert.Empty(ContractValidator.Validate("generation-job", port.Json[job.RequestId]));
        Assert.Equal((JobKind.Dialogue, Settings.JobPriority, Locale.De), (job.Kind, job.Priority, job.DisplayLocale));
        var payload = job.Payload.Dialogue!;
        Assert.Equal((Settings.MaxTurns, Settings.MaxWords), (payload.MaxTurns, payload.MaxWords));
        Assert.Collection(
            payload.Speakers,
            s => Assert.Equal(("inh-000001", "Rena"), (s.Inhabitant.Id, s.CallsOther?.De)),
            s => Assert.Equal(("inh-000002", (string?)null), (s.Inhabitant.Id, s.CallsOther?.De)));
        Assert.Contains(host.Inventions.Log.Entries, e => e.Kind == DecisionLogKind.JobRequest && e.RequestId == job.RequestId);
        Assert.Single(host.Dialogue.Jobs);
    }

    [Fact]
    public void ASpeakerCarriesWhatItKnowsAboutWhatItSeesAsTheDeciderSeesIt()
    {
        // Review GW2 #483: without its knowledge the two would have nothing they learned to talk about.
        var (host, port) = World();
        var joro = host.Inhabitants.Get("inh-000001");
        host.Objects.Spawn("red_berry", new Position(joro.Position.X + 1, joro.Position.Z));
        joro.Beliefs.Set("red_berry", "edible", true, 0.8, KnowledgeSources.Experienced, null, host.World.Tick);

        Talk(host, "inh-000001", "inh-000002");

        var job = Assert.Single(port.Submitted);
        var joroState = job.Payload.Dialogue!.Speakers.First().Inhabitant;
        Assert.Contains(joroState.Knowledge, k => k.Subject.Id == "red_berry" && k.Property == "edible");
        Assert.Empty(ContractValidator.Validate("generation-job", port.Json[job.RequestId]));
    }

    [Fact]
    public void OnlyWithTheDataATalkSaysHowFarTheWarmthCanFallAndNothingElseChanges()
    {
        // A3308 (GWTL #57608): the air never pushes warmth below the data's floor; with floor_told the job says it.
        static string Sent(bool? told, out GenerationJob job)
        {
            var (host, port) = World();
            host.Content.InhabitantModel.ComfortZone!.FloorTold = told;
            Talk(host, "inh-000001", "inh-000002");
            job = Assert.Single(port.Submitted);
            Assert.Empty(ContractValidator.Validate("generation-job", port.Json[job.RequestId]));
            return port.Json[job.RequestId];
        }

        Assert.False(Content.Value.InhabitantModel.ComfortZone!.FloorTold); // switched on with the measured prompts
        var off = Sent(false, out _);
        var on = Sent(true, out var job);
        var zone = Content.Value.InhabitantModel.ComfortZone!;
        Assert.All(job.Payload.Dialogue!.Speakers, s => Assert.Equal((zone.Need, zone.Floor), Assert.Single(s.Inhabitant.Needs.Where(n => n.Floor is not null).Select(n => (n.Id, n.Floor)))));
        Assert.DoesNotContain("\"floor\"", off, StringComparison.Ordinal);
        Assert.Equal(off, Sent(null, out _));
        foreach (var need in job.Payload.Dialogue!.Speakers.SelectMany(s => s.Inhabitant.Needs))
        {
            need.Floor = null;
        }

        Assert.NotEqual(off, on);
        Assert.Equal(off, ContractSerializer.Serialize(job));
    }

    [Fact]
    public void OnlyOneTalkWithWordsPerPairWithinTheDataHours()
    {
        var (host, port) = World();
        Talk(host, "inh-000001", "inh-000002");
        host.World.Step();

        // The other one begins, within the hour: the same pair, no second job.
        Talk(host, "inh-000002", "inh-000001");
        Assert.Single(port.Submitted);

        host.World.Run((int)Math.Ceiling(Settings.PerPairHours * host.World.Calendar.Settings.TicksPerHour));
        Talk(host, "inh-000002", "inh-000001");
        Assert.Equal(2, port.Submitted.Count);
        Assert.Equal("inh-000002", port.Submitted[1].Payload.Dialogue!.Speakers.First().Inhabitant.Id);
    }

    [Fact]
    public void OverTheHoursBudgetForDayRequestsTheTwoTalkWithoutWords()
    {
        // A1587 (B7 R24): at the fastest speed one day request per game hour; the decider has used it.
        var (host, port) = World();
        host.Decisions.Submit(new PlayerCommand(AiPace.SetSpeed, null) { Amount = host.World.Calendar.Settings.FastForwardFactors.Max() });
        host.Decisions.Submit(new PlayerCommand(AiPace.SetFollowed, "inh-000001"));
        host.World.Step();
        Assert.Equal(1, host.Budget.PerHour);
        host.Budget.Note(host.World.Tick);

        Talk(host, "inh-000001", "inh-000002");
        Assert.Empty(port.Submitted);

        // An hour later there is room again, and the talk counts.
        host.World.Run(host.World.Calendar.Settings.TicksPerHour);
        Talk(host, "inh-000001", "inh-000002");
        Assert.Single(port.Submitted);
        Assert.False(host.Budget.HasRoom(host.World.Tick));
    }

    [Fact]
    public void AtTheFastestSpeedOnlyTheFollowedOnesTalkHasWords()
    {
        // A1587 S3 (B2804): at the fastest speed the AI is for the followed inhabitant (and the player). A fast AI leaves
        // the hour's budget open, so only the rank decides here.
        var (host, port) = World();
        host.Decisions.Submit(new PlayerCommand(AiPace.SetSpeed, null) { Amount = host.World.Calendar.Settings.FastForwardFactors.Max() });
        host.Decisions.Submit(new PlayerCommand(AiPace.SetAiRate, null) { Amount = 100 });
        host.World.Step();
        Assert.True(host.Budget.HasRoom(host.World.Tick));
        Talk(host, "inh-000001", "inh-000002");
        Assert.Empty(port.Submitted);

        host.Decisions.Submit(new PlayerCommand(AiPace.SetFollowed, "inh-000002"));
        host.World.Step();
        Talk(host, "inh-000001", "inh-000002");
        Assert.Single(port.Submitted);
    }

    [Theory]
    [InlineData("idle", "inh-000002")]
    [InlineData("talk_to", "obj-000001")]
    [InlineData("talk_to", null)]
    public void OtherActionsAndTargetsThatAreNoInhabitantSendNothing(string action, string? target)
    {
        var (host, port) = World();
        host.Inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionStarted, host.World.Tick, "inh-000001", action, target));

        Assert.Empty(port.Submitted);
        Assert.False(host.Dialogue.HasState);
    }

    [Fact]
    public void TheTurnsBecomeSaidEventsInOrderWithTargetTalkTurnAndTurns()
    {
        var (host, port) = World();
        var said = Said(host);
        Talk(host, "inh-000001", "inh-000002");
        var job = Assert.Single(port.Submitted);

        port.Answer(job, Turns(job, ("inh-000001", "Rena, hast du das gesehen?"), ("inh-000002", "Ja! Schön, nicht?"), ("inh-000001", "Morgen schauen wir zusammen.")));
        host.World.Step();

        Assert.Collection(
            said,
            e => Assert.Equal(("inh-000001", "inh-000002", "Rena, hast du das gesehen?", 1, 3), (e.InhabitantId, e.TargetId, e.Text, e.Turn, e.Turns)),
            e => Assert.Equal(("inh-000002", "inh-000001", "Ja! Schön, nicht?", 2, 3), (e.InhabitantId, e.TargetId, e.Text, e.Turn, e.Turns)),
            e => Assert.Equal(("inh-000001", "inh-000002", "Morgen schauen wir zusammen.", 3, 3), (e.InhabitantId, e.TargetId, e.Text, e.Turn, e.Turns)));
        Assert.All(said, e => Assert.Equal((job.RequestId, "talk_to"), (e.Conversation, e.Action)));
        Assert.Empty(host.Dialogue.Jobs);
        Assert.Contains(host.Inventions.Log.Entries, e => e.Kind == DecisionLogKind.JobResult && e.RequestId == job.RequestId && e.Note is null);
    }

    [Theory]
    [InlineData("out_of_turn", DialogueSystem.OutOfTurn)]
    [InlineData("stranger", DialogueSystem.OutOfTurn)]
    [InlineData("too_long", DialogueSystem.TooLong)]
    [InlineData("wrong_language", DialogueSystem.WrongLanguage)]
    public void ATurnThatDoesNotPassEndsTheTalkThereTheTurnsBeforeStay(string fault, string reason)
    {
        var (host, port) = World();
        var said = Said(host);
        Talk(host, "inh-000001", "inh-000002");
        var job = Assert.Single(port.Submitted);

        var second = fault switch
        {
            "out_of_turn" => ("inh-000001", "Und noch etwas."),
            "stranger" => ("inh-000003", "Ich bin auch da."),
            "too_long" => ("inh-000002", string.Join(' ', Enumerable.Repeat("Wort", Settings.MaxWords + 1))),
            _ => ("inh-000002", "Yes, I saw it."),
        };
        var status = Turns(job, ("inh-000001", "Hallo Rena!"), second, ("inh-000001", "Schön."));
        if (fault == "wrong_language")
        {
            status.Result!.Dialogue!.Turns.ElementAt(1).Text.Locale = Locale.En;
        }

        port.AnswerUnchecked(job, status);
        host.World.Step();

        var only = Assert.Single(said);
        Assert.Equal(("inh-000001", "Hallo Rena!", 1, 1), (only.InhabitantId, only.Text, only.Turn, only.Turns));
        Assert.Contains(host.Inventions.Log.Entries, e => e.Kind == DecisionLogKind.JobResult && e.RequestId == job.RequestId && e.Note == "rejected:" + reason);
    }

    [Fact]
    public void AnExpressionOutsideTheVocabularyIsLeftOutTheWordsStay()
    {
        var (host, port) = World();
        var said = Said(host);
        Talk(host, "inh-000001", "inh-000002");
        var job = Assert.Single(port.Submitted);
        var status = Turns(job, ("inh-000001", "Hallo!"), ("inh-000002", "Hallo!"));
        status.Result!.Dialogue!.Turns.ElementAt(0).Expression = "no_such_expression";
        status.Result.Dialogue.Turns.ElementAt(1).Expression = job.Payload.Dialogue!.Expressions.First();

        port.AnswerUnchecked(job, status);
        host.World.Step();

        Assert.Collection(said, e => Assert.Null(e.Detail), e => Assert.Equal(job.Payload.Dialogue.Expressions.First(), e.Detail));
    }

    [Fact]
    public void AJobWithoutAnAnswerInTimeIsDroppedAndALateAnswerChangesNothing()
    {
        var (host, port) = World();
        var said = Said(host);
        Talk(host, "inh-000001", "inh-000002");
        var job = Assert.Single(port.Submitted);

        // The systems see the tick before it rises: the job is older than the window in the second tick after it.
        host.World.Run((int)Math.Ceiling(Settings.AnswerWithinHours * host.World.Calendar.Settings.TicksPerHour) + 2);
        Assert.Empty(host.Dialogue.Jobs);
        Assert.Contains(host.Inventions.Log.Entries, e => e.Kind == DecisionLogKind.JobDiscarded && e.RequestId == job.RequestId && e.Note == DialogueSystem.TooLate);

        port.Answer(job, Turns(job, ("inh-000001", "Hallo!"), ("inh-000002", "Hallo!")));
        host.World.Step();
        Assert.Empty(said);
    }

    [Fact]
    public void AReplayOfATalkDroppedForLatenessWritesTheSameJobLog()
    {
        // B4b night run 15./16.11. (REPLAY_DIFF tick=242): the core's own 'too late' line went back in as a message, found
        // no open talk and fell to the inventions as a contract violation - a line the live run never had.
        var (host, port) = World();
        Talk(host, "inh-000001", "inh-000002");
        Assert.Single(port.Submitted);
        var ticks = (int)Math.Ceiling(Settings.AnswerWithinHours * host.World.Calendar.Settings.TicksPerHour) + 5;
        host.World.Run(ticks);

        var replay = SimulationHost.CreateEmpty(ContentDirectory, 21, new SilentDecisionPort(), "de", new ReplayJobPort(host.Inventions.Log));
        Name(replay);
        Talk(replay, "inh-000001", "inh-000002");
        replay.World.Run(ticks);

        static string Line(DecisionLogEntry e) => $"{e.Kind} {e.RequestId} {e.Tick} {e.Note}";
        Assert.Equal(host.Inventions.Log.Entries.Select(Line), replay.Inventions.Log.Entries.Select(Line));
        Assert.Contains(replay.Inventions.Log.Entries, e => e.Note == DialogueSystem.TooLate);
    }

    [Fact]
    public void ATalkChangesNothingInTheWorldButTheEvents()
    {
        var (host, port) = World();
        Talk(host, "inh-000001", "inh-000002");
        var job = Assert.Single(port.Submitted);
        var (silentHost, _) = World();
        Talk(silentHost, "inh-000001", "inh-000002");

        port.Answer(job, Turns(job, ("inh-000001", "Hallo!"), ("inh-000002", "Hallo!")));
        host.World.Step();
        silentHost.World.Run(1);

        // The same world without the answer, apart from the open job the other one still waits for.
        var a = host.Inhabitants.Get("inh-000002");
        var b = silentHost.Inhabitants.Get("inh-000002");
        Assert.Equal(a.Needs, b.Needs);
        Assert.Equal(a.Moods, b.Moods);
        Assert.Equal(a.Beliefs.Count, b.Beliefs.Count);
    }

    [Fact]
    public void AnOpenTalkSurvivesSaveAndLoadAndItsAnswerStillComes()
    {
        var (host, port) = World();
        Talk(host, "inh-000001", "inh-000002");
        var job = Assert.Single(port.Submitted);
        host.World.Run(3);

        var path = Path.Combine(_directory, "dialogue.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var loadedPort = new ScriptedJobPort(Keep);
        var loaded = StateCodec.Restore(Factory(loadedPort), SaveGameStore.Load(path));
        Assert.Equal(host.Dialogue.Jobs, loaded.Dialogue.Jobs);
        Assert.Equal(host.Dialogue.Capture().LastTalk, loaded.Dialogue.Capture().LastTalk);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());

        var said = Said(loaded);
        loadedPort.Answer(job, Turns(job, ("inh-000001", "Hallo!"), ("inh-000002", "Hallo!")));
        loaded.World.Step();
        Assert.Equal(2, said.Count);
    }

    [Fact]
    public void WithoutTheAiNothingIsSentAndTheHashStaysAsBefore()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 21, new SilentDecisionPort(), "de");
        Name(host);
        Talk(host, "inh-000001", "inh-000002");
        host.World.Step();

        Assert.False(host.Dialogue.HasState);
    }

    [Fact]
    public void ATalkOutWhenSavedGoesOutOnceAsBeforeAfterLoading()
    {
        // A3222 (GWTL #54551): the words of a talk out with the AI at the save go out again as they were sent.
        var (host, port) = World();
        Talk(host, "inh-000001", "inh-000002");
        var job = Assert.Single(port.Submitted, j => j.Kind == JobKind.Dialogue);

        var again = new ScriptedJobPort(Keep);
        var loaded = JobsAfterLoad.Reload(host, ContentDirectory, again, new SilentDecisionPort());
        JobsAfterLoad.SentOnceAsBefore(port, again, job.RequestId);
        Assert.Equal(job.RequestId, Assert.Single(loaded.Dialogue.Jobs).RequestId);
    }

    private static void Talk(SimulationHost host, string speaker, string listener) =>
        host.Inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionStarted, host.World.Tick, speaker, "talk_to", listener));

    private static List<WorldEvent> Said(SimulationHost host)
    {
        var said = new List<WorldEvent>();
        host.Inhabitants.Reported += e =>
        {
            if (e.Kind == DialogueSystem.SaidKind)
            {
                said.Add(e);
            }
        };
        return said;
    }

    private static (SimulationHost Host, ScriptedJobPort Port) World()
    {
        var port = new ScriptedJobPort(Keep);
        var host = SimulationHost.CreateEmpty(ContentDirectory, 21, new SilentDecisionPort(), "de", port);
        Name(host);
        return (host, port);
    }

    private static void Name(SimulationHost host)
    {
        foreach (var (id, name) in new[] { ("inh-000001", "Joro"), ("inh-000002", "Rena") })
        {
            var model = Content.Value.InhabitantModel;
            var inhabitant = new Inhabitant(
                id,
                "female",
                1,
                new Position(id == "inh-000001" ? 0 : 100, 0),
                model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
                model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
                model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal),
                model.WillToLive.Start);
            host.Inhabitants.Add(inhabitant);
            inhabitant.Name = name;
            inhabitant.Activity = new Activity("idle", null, inhabitant.Position, 1_000_000);
        }

        // One start group: they have met, as the core has it after loading too (RememberStartGroups).
        host.Inhabitants.Get("inh-000001").Met.Add("inh-000002");
        host.Inhabitants.Get("inh-000002").Met.Add("inh-000001");
    }

    private static SimulationHostFactory Factory(IJobPort jobs)
    {
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        return new SimulationHostFactory(Content.Value, settings, new SilentDecisionPort(), "de", jobs);
    }

    /// <summary>The contract example of a talk, with the given turns (test data).</summary>
    private static JobStatus Turns(GenerationJob job, params (string Speaker, string Text)[] turns)
    {
        var status = ContractSerializer.Deserialize<JobStatus>(File.ReadAllText(Path.Combine(TestData.Root, "contracts", "examples", "valid", "job-status.dialogue-elin-joro.json")));
        status.JobId = job.RequestId;
        status.Tick = job.Tick;
        var list = status.Result!.Dialogue!.Turns;
        list.Clear();
        foreach (var (speaker, text) in turns)
        {
            list.Add(new DialogueTurn { Speaker = speaker, Text = new GeneratedText { Locale = Locale.De, Text = text }, Act = DialogueTurnAct.Tell, Expression = null });
        }

        return status;
    }

    private sealed class SilentDecisionPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }

    /// <summary>Only dialogue jobs count as submitted here.</summary>
    private static bool Keep(GenerationJob job) => job.Kind == JobKind.Dialogue;
}
