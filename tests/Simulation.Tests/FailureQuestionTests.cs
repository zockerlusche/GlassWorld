using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1778 (B2814, Marcel W2204): an action that fails at the core becomes an open question - the situation (action,
/// kind of target, reason) goes to the decider with the usual options, the action rests on that target, once per kind
/// of failure; reasons that pass by themselves and events without a reason ask nothing.
/// </summary>
public sealed class FailureQuestionTests
{
    private static readonly Lazy<string> ContentCopy = new(CopyContentWithoutLeisure);
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));
    private static readonly Lazy<DeciderSettings> Decider = new(() => ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json"))));

    [Fact]
    public void AFailedActionOpensOneQuestionWithItsSituationAndTheActionRestsOnThatTarget()
    {
        var (host, port, thing) = World();
        Fail(host, thing, InhabitantsSystem.TooHigh);
        host.World.Step();

        var question = Assert.Single(host.Decisions.Open, q => q.Kind == DecisionsSystem.ActionFailed);
        Assert.Equal((DecisionsSystem.ActionFailed, "failed:eat|apple|too_high"), (question.Kind, question.Subject));
        var (id, json) = Assert.Single(port.Sent, s => s.Id == question.RequestId);
        Assert.Equal(question.RequestId, id);
        Assert.Empty(ContractValidator.Validate("decision-request", json));
        var request = ContractSerializer.Deserialize<DecisionRequest>(json);
        Assert.Equal(DecisionsSystem.ActionFailed, request.Occasion);
        Assert.Equal(("eat", "apple", "too_high"), (request.Failure!.Action, request.Failure.TargetType, request.Failure.Reason));

        var joro = host.Inhabitants.Get("inh-000001");
        var rest = Assert.Single(joro.Resting);
        Assert.Equal(("eat", thing.Id), (rest.Action, rest.TargetId));
        Assert.Equal(host.World.Tick - 1 + (long)Math.Round(Decider.Value.Failures!.RestHours * host.World.Calendar.Settings.TicksPerHour), rest.Until);
    }

    [Fact]
    public void TheSameFailureAgainAsksNothingMoreAnotherReasonDoes()
    {
        var (host, _, thing) = World();
        Fail(host, thing, InhabitantsSystem.TooHigh);
        host.Inhabitants.Report(new WorldEvent(InhabitantsSystem.OutOfReach, host.World.Tick, "inh-000001", "eat", thing.Id) { TargetType = thing.TypeId, Detail = InhabitantsSystem.TooHigh });
        host.World.Step();
        Fail(host, thing, InhabitantsSystem.TooHigh);
        host.World.Step();
        Assert.Single(host.Decisions.Open, q => q.Kind == DecisionsSystem.ActionFailed);

        Fail(host, thing, InhabitantsSystem.TooSmooth);
        host.World.Step();
        Assert.Equal(2, host.Decisions.Open.Count(q => q.Kind == DecisionsSystem.ActionFailed));
    }

    [Theory]
    [InlineData(InhabitantsSystem.WokenRested)]
    [InlineData(InhabitantsSystem.KeptAwakeBy + "/hunger")]
    [InlineData(null)]
    public void AReasonThatPassesByItselfOrNoReasonAsksNothing(string? reason)
    {
        var (host, _, thing) = World();
        Fail(host, thing, reason);
        host.World.Step();

        Assert.DoesNotContain(host.Decisions.Open, q => q.Kind == DecisionsSystem.ActionFailed);
        Assert.Empty(host.Inhabitants.Get("inh-000001").Resting);
    }

    [Fact]
    public void AJammedWayRestsTheActionButAsksNothing()
    {
        // TL B2821: blocked rests (they turn to another target) but asks no question.
        var (host, _, thing) = World();
        Fail(host, thing, "blocked");
        host.World.Step();

        Assert.DoesNotContain(host.Decisions.Open, q => q.Kind == DecisionsSystem.ActionFailed);
        Assert.Single(host.Inhabitants.Get("inh-000001").Resting, r => r.Action == "eat" && r.TargetId == thing.Id);
    }

    [Fact]
    public void AJammedWayToSleepDoesNotForbidSleeping()
    {
        // A3293 (GWTL #57162): without a target there is nothing to turn to - only the way failed.
        var (host, _, _) = World();
        host.Decisions.ObserveFailure(new WorldEvent(InhabitantsSystem.ActionCancelled, host.World.Tick, "inh-000001", "sleep", null) { Detail = InhabitantsSystem.Blocked });
        host.World.Step();

        Assert.Empty(host.Inhabitants.Get("inh-000001").Resting);
        Assert.DoesNotContain(host.Decisions.Open, q => q.Kind == DecisionsSystem.ActionFailed);
    }

    [Fact]
    public void SomeoneWhoFellAsleepIsOfferedAgainOnceAwakeAndNothingIsAsked()
    {
        // A3297 (GWTL #57312): sleep passes by itself - the talk it ended neither rests nor asks a question.
        var (host, port, thing) = World();
        var joro = host.Inhabitants.Get("inh-000001");
        var other = NewInhabitant("inh-000002", new Position(3, 0));
        host.Inhabitants.Add(other);
        joro.Needs["company"] = 0.2;
        other.Needs["sleep"] = 0.1;
        var sleep = Content.Value.InhabitantModel.Togetherness!.SleepAction;
        other.Activity = new Activity(sleep, null, other.Position, 1_000);
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;

        joro.Activity = new Activity("talk_to", other.Id, other.Position, null);
        host.World.Step();
        var cancelled = Assert.Single(events, e => e.Kind == InhabitantsSystem.ActionCancelled && e.InhabitantId == joro.Id);
        Assert.Equal(("talk_to", other.Id, InhabitantsSystem.ListenerAsleep), (cancelled.Action, cancelled.TargetId, cancelled.Detail));
        Assert.DoesNotContain(host.Decisions.Open, q => q.Kind == DecisionsSystem.ActionFailed);
        Assert.Empty(joro.Resting);

        // Awake again: the next question, whatever it is about, offers the talk.
        other.Activity = new Activity("idle", null, other.Position, 1_000_000);
        joro.Activity = new Activity("idle", null, joro.Position, 1_000_000);
        Fail(host, thing, InhabitantsSystem.TooHigh);
        host.World.Step();
        var question = Assert.Single(host.Decisions.Open, q => q.Kind == DecisionsSystem.ActionFailed);
        var request = ContractSerializer.Deserialize<DecisionRequest>(Assert.Single(port.Sent, s => s.Id == question.RequestId).Json);
        Assert.Contains(request.Options, o => o.Action == "talk_to" && o.Target == other.Id);
    }

    [Fact]
    public void AFailureQuestionIsReadBackFromItsSubject()
    {
        var failure = DecisionsSystem.FailureOf("failed:talk_to|-|listener_asleep")!;
        Assert.Equal(("talk_to", (string?)null, "listener_asleep"), (failure.Action, failure.TargetType, failure.Reason));
        Assert.Null(DecisionsSystem.FailureOf("type:apple"));
    }

    [Theory]
    [InlineData("eat")] // needs a thing
    [InlineData("no_such_action")]
    public void WhatAFailureOffersBesidesMustBeAKnownActionWithoutATarget(string action)
    {
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        settings.Failures!.OptionsAfter!["no_pit"] = [action];
        var wrong = Assert.Throws<InvalidDataException>(() => SimulationHost.Assemble(Content.Value, settings, new World(3, Content.Value.Calendar), new RecordingPort(), "de"));
        Assert.Contains(action, wrong.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryReasonTheDataNameIsOneTheCoreGives()
    {
        // The reasons are constants of the core, no vocabulary: a reason nobody gives would silently do nothing.
        var given = typeof(DecisionsSystem).Assembly.GetTypes()
            .SelectMany(t => t.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static))
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).ToHashSet(StringComparer.Ordinal);
        var failures = Decider.Value.Failures!;
        Assert.All(failures.OptionsAfter!.Keys.Concat(failures.TransientReasons).Concat(failures.RestOnlyReasons ?? []), r => Assert.Contains(r, given));
    }

    private static void Fail(SimulationHost host, WorldObject thing, string? reason) =>
        host.Inhabitants.Report(new WorldEvent(InhabitantsSystem.ActionCancelled, host.World.Tick, "inh-000001", "eat", thing.Id) { Detail = reason });

    private static (SimulationHost Host, RecordingPort Port, WorldObject Thing) World()
    {
        var port = new RecordingPort();
        var host = SimulationHost.CreateEmpty(ContentCopy.Value, 21, port, "de");
        var joro = NewInhabitant("inh-000001", new Position(0, 0));
        host.Inhabitants.Add(joro);
        joro.Name = "Joro";
        joro.Activity = new Activity("idle", null, joro.Position, 1_000_000);
        var thing = host.Objects.Spawn("apple", new Position(1, 0));
        joro.Beliefs.Set("apple", "edible", true, 1.0);
        return (host, port, thing);
    }

    private static Inhabitant NewInhabitant(string id, Position at)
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

    /// <summary>The shipped content without the free-moment question, so only the failure asks (it would take the room and the decider).</summary>
    private static string CopyContentWithoutLeisure()
    {
        var target = Path.Combine(Path.GetTempPath(), "glassworld-failure-content-" + Path.GetRandomFileName());
        foreach (var file in Directory.EnumerateFiles(ContentDirectory, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(target, Path.GetRelativePath(ContentDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        var path = Path.Combine(target, "decider", "settings.json");
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(path));
        foreach (var trigger in settings.Triggers.Where(t => t.Kind == TriggerKind.Leisure))
        {
            trigger.Enabled = false;
        }

        File.WriteAllText(path, ContractSerializer.Serialize(settings));
        return target;
    }

    private sealed class RecordingPort : IDecisionPort
    {
        public List<(string Id, string Json)> Sent { get; } = [];

        public void Send(string requestId, string requestJson) => Sent.Add((requestId, requestJson));

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
