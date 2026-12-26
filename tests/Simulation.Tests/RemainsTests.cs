using System.Text.Json.Nodes;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;
using GlassWorld.Simulation.View;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1392 PR2 (B9 R16, B2472, GWTL #51471): the one who died leaves a resting body; only the remains actions of the data touch it
/// (wake, cover, bury at a body; set a stone, visit at a grave) - at the offer, the answer and the doing - and nothing else in
/// the world does. Waking brings no answer, burying needs a pit and makes a grave that stays, an untended body fades gently.
/// The body and grave types here are test types; the shipped ones come from GW3 (A3104).
/// </summary>
public sealed class RemainsTests : IDisposable
{
    private const string Body = "test_body";
    private const string Grave = "test_grave";
    private static readonly Lazy<string> Content = new(() => CopyContentWithRemains());
    private static readonly Lazy<string> ContentWithoutLeisure = new(() => CopyContentWithRemains(leisure: false));
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-remains-" + Guid.NewGuid().ToString("N"));

    public RemainsTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void TheOneWhoDiedLeavesARestingBodyThatFadesGentlyWhenNobodyTendsIt()
    {
        var (host, _, _, body) = Died();
        var faded = new List<WorldEvent>();
        host.Inhabitants.Reported += e => faded.AddRange(e.Kind == LifeEndSystem.Faded ? [e] : []);
        var remains = Assert.Single(host.LifeEnd!.Remains);
        Assert.Equal((body.Id, "inh-000001", false), (remains.Thing, remains.Who, remains.Covered));
        Assert.Equal(new RemainsSnapshot(body.Id, "inh-000001", remains.Name, false, 0), Assert.Single(host.Snapshot().Remains)); // A3160

        host.World.Run((host.Content.Death!.BodyFadesAfterDays * host.World.Calendar.TicksPerDay) + host.World.Calendar.Settings.TicksPerHour);
        Assert.False(host.Objects.TryGet(body.Id, out _));
        Assert.Equal(body.Id, Assert.Single(faded).TargetId);
        Assert.Empty(host.LifeEnd.Remains);
        Assert.Empty(host.Snapshot().Remains);
    }

    [Fact]
    public void NoOtherActionIsCarriedOutOnABodyWhateverPathItCameOn()
    {
        // The hard rule at the doing: every action on a thing other than the body's own is cancelled before it has any effect.
        var (host, _, b, body) = Died();
        var cancelled = new List<WorldEvent>();
        host.Inhabitants.Reported += e => cancelled.AddRange(e.Kind == InhabitantsSystem.ActionCancelled && e.Detail == LifeEndSystem.RemainsProtected ? [e] : []);
        var own = host.Content.Death!.RemainsActions!.Body.Concat(host.Content.Death.RemainsActions.Grave).ToHashSet(StringComparer.Ordinal);
        var others = host.Content.Vocabularies[VocabularyKind.Action].Entries
            .Where(e => e.Target == VocabularyEntryTarget.Object && e.Reserved != true && !own.Contains(e.Id) && host.Content.Actions.HasTiming(e.Id))
            .Select(e => e.Id).ToList();
        Assert.Contains("pick_up", others);
        Assert.Contains("eat", others);

        foreach (var action in others)
        {
            Do(host, b, action, body);
            Assert.True(host.Objects.TryGet(body.Id, out var still) && still.Position == body.Position, $"{action} moved or took the body");
        }

        Assert.Equal(others.Count, cancelled.Count);
        Assert.Equal(others.Order(StringComparer.Ordinal), cancelled.Select(e => e.Action!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void TheRemainsActionsTouchNothingElseAndABodyIsNeverASecondThing()
    {
        var (host, _, b, body) = Died();
        var stone = host.Objects.Spawn("sandstone", new Position(b.Position.X + 0.5, b.Position.Z));
        var cancelled = new List<WorldEvent>();
        host.Inhabitants.Reported += e => cancelled.AddRange(e.Kind == InhabitantsSystem.ActionCancelled && e.Detail == LifeEndSystem.RemainsProtected ? [e] : []);

        Do(host, b, "cover", stone);
        Do(host, b, "set_stone", body); // a grave action at a body
        Do(host, b, "combine", stone, partners: [body.Id]);
        Assert.Equal(["cover", "set_stone", "combine"], cancelled.Select(e => e.Action!));
        Assert.True(host.Objects.TryGet(body.Id, out _));
    }

    [Fact]
    public void WakingBringsNoAnswerCoveringCoversAndBuryingNeedsAPitAndMakesAGraveThatStays()
    {
        var (host, _, b, body) = Died();
        var seen = new List<WorldEvent>();
        host.Inhabitants.Reported += e => seen.Add(e);

        Do(host, b, "wake", body);
        Assert.Contains(seen, e => e.Kind == LifeEndSystem.WokeNone && e.TargetId == body.Id && e.Detail == "inh-000001");

        Do(host, b, "cover", body);
        Assert.True(Assert.Single(host.LifeEnd!.Remains).Covered);

        Do(host, b, "bury", body);
        Assert.Contains(seen, e => e.Kind == InhabitantsSystem.ActionCancelled && e.Detail == LifeEndSystem.NoPit);
        Assert.True(host.Objects.TryGet(body.Id, out _), "no pit, no grave");

        var pit = host.Objects.Spawn(host.Content.Death!.BuryNeeds!, new Position(body.Position.X + 1, body.Position.Z));
        Do(host, b, "bury", body);
        Assert.False(host.Objects.TryGet(body.Id, out _));
        Assert.False(host.Objects.TryGet(pit.Id, out _), "the pit is filled");
        var grave = Assert.Single(host.Objects.All, o => o.TypeId == Grave);
        var remains = Assert.Single(host.LifeEnd.Remains);
        Assert.Equal((grave.Id, "inh-000001", (long?)null), (remains.Thing, remains.Who, remains.FadesAt));

        Do(host, b, "set_stone", grave);
        Do(host, b, "visit_grave", grave);
        Assert.Equal(1, Assert.Single(host.LifeEnd.Remains).Stones);

        // A3160 (B9 R28): the view reads the grave with its stones - a second stone, two stones at the grave.
        Do(host, b, "set_stone", grave);
        var shown = Assert.Single(host.Snapshot().Remains);
        Assert.Equal((grave.Id, "inh-000001", 2), (shown.Thing, shown.Who, shown.Stones));
        Assert.Contains(host.Snapshot().Objects, o => o.Id == shown.Thing);

        host.World.Run((host.Content.Death.BodyFadesAfterDays + 1) * host.World.Calendar.TicksPerDay);
        Assert.True(host.Objects.TryGet(grave.Id, out _), "a grave stays");

        // Saved and hashed with the rest.
        var path = Path.Combine(_directory, "remains.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(Content.Value, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        Assert.Equal(2, Assert.Single(loaded.LifeEnd!.Remains).Stones);
    }

    [Fact]
    public void AtABodyTheDeciderIsOfferedOnlyItsActionsAndAnAnswerForAnotherIsDropped()
    {
        var port = new HoldingPort();
        var (host, _, b, body) = Died(port);
        DecisionRequest? asked = null;
        for (var tick = 0; tick < 24 * host.World.Calendar.Settings.TicksPerHour && asked is null; tick++)
        {
            if (tick % 30 == 0)
            {
                host.Decisions.Submit(new PlayerCommand(DecisionsSystem.InhabitantClicked, b.Id));
            }

            host.World.Step();
            asked = port.Held.FirstOrDefault(r => r.Options.Any(o => o.Target == body.Id));
        }

        Assert.True(asked is not null, "no option at the body: " + string.Join(" | ", port.Held.TakeLast(5).Select(r => r.Occasion + ": " + string.Join(",", r.Options.Select(o => o.Action + ">" + o.Target)))));
        var atBody = asked.Options.Where(o => o.Target == body.Id).Select(o => o.Action).ToList();
        Assert.All(atBody, a => Assert.Contains(a, host.Content.Death!.RemainsActions!.Body));
        Assert.DoesNotContain(port.Held.SelectMany(r => r.Options), o => o.Target != body.Id && host.LifeEnd!.IsRemainsAction(o.Action));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // the core would refuse digging right there (stone soil, no tool)
    public void AfterABurialWithoutAPitDiggingIsOfferedBesidesWhereTheGroundGivesWay(bool diggable)
    {
        // A3221 (GWTL #57461): in three worlds with the real AI digging and burying were never options of the same question. An offer
        // only: what the pit is good for the inhabitant finds out itself.
        var port = new HoldingPort();
        var (host, _, b, body) = Died(port, ContentWithoutLeisure.Value);
        host.Decisions.HereRefusal = (_, action) => action == "dig" && !diggable ? "no_tool" : null;

        // Nothing else asked in the same step - no free moment, and it already believes something about a body: a question that is
        // held back (A1487) goes out later without its thing.
        b.Beliefs.Set(Body, "edible", false, 1.0);
        for (var t = 0; t < 2000 && host.Decisions.Open.Any(q => q.InhabitantId == b.Id); t++)
        {
            host.World.Step();
        }

        Assert.DoesNotContain(host.Decisions.Open, q => q.InhabitantId == b.Id);
        b.Planned = null;
        port.Held.Clear();
        Do(host, b, "bury", body);

        var asked = Assert.Single(port.Held, r => r.Occasion == DecisionsSystem.ActionFailed);
        Assert.Equal(("bury", LifeEndSystem.NoPit), (asked.Failure!.Action, asked.Failure.Reason));
        Assert.Equal(diggable ? 1 : 0, asked.Options.Count(o => o.Action == "dig" && o.Target is null));
        Assert.Contains(asked.Options, o => o.Action == "cover" && o.Target == body.Id); // the usual ones stay
        Assert.DoesNotContain(asked.Options, o => o.Action == "bury"); // it rests after the failure
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    public void WhoSeesABodySeesThatItLiesStillAndIsCoveredAndWhoKnewTheOneThereRecognisesIt(bool on, bool covered, bool knew)
    {
        // A3319 (GWTL #57634/#58392): in 110 of 116 logged questions at a covered body nothing said that it was covered. Off in the data.
        var port = new HoldingPort();
        var (host, dead, b, body) = Died(port, ContentWithoutLeisure.Value);
        Assert.NotEqual(true, host.DeciderSettings.RemainsInRequest);
        host.DeciderSettings.RemainsInRequest = on;
        if (covered)
        {
            Do(host, b, "cover", body);
        }

        b.Beliefs.Set(Body, "edible", false, 1.0);
        for (var t = 0; t < 2000 && host.Decisions.Open.Any(q => q.InhabitantId == b.Id); t++)
        {
            host.World.Step();
        }

        b.Planned = null;
        port.Held.Clear();
        var other = host.Objects.Spawn("flint", new Position(body.Position.X + 2, body.Position.Z));
        b.Nicknames[dead] = new HeldNickname("top_blue", false, 0);
        if (knew)
        {
            b.Relationships.Set(dead, new Relation(0.6, 0.6, 0.5));
        }
        else
        {
            b.Relationships.Remove(dead);
        }

        Do(host, b, "bury", body); // no pit: it asks, whatever the occasion, with what it sees
        var asked = Assert.Single(port.Held, r => r.Inhabitant.Id == b.Id);
        var isCovered = Assert.Single(host.LifeEnd!.Remains).Covered;
        Assert.True(!covered || isCovered, "it stays covered");
        var seen = Assert.Single(asked.Perception.Objects, o => o.Id == body.Id);
        Assert.Equal<(bool?, bool?)>((on ? true : null, on && isCovered ? true : null), (seen.LyingStill, seen.Covered));
        Assert.Equal(on && knew ? dead : null, seen.Who); // GWTL #58461: only who knew it, and no word of a death
        Assert.Equal(on && knew ? "top_blue" : null, seen.Called?.Label);
        Assert.Null(seen.Called?.Name);
        var thing = Assert.Single(asked.Perception.Objects, o => o.Id == other.Id);
        Assert.Equal<(bool?, bool?)>((null, null), (thing.LyingStill, thing.Covered));
        Assert.Null(thing.Who);
        Assert.Null(thing.Called);
        Assert.Null(host.LifeEnd.BodyAt(other));
    }

    [Fact]
    public void CoveringKeepsABodyLongerButNeverBeyondTheLatestDay()
    {
        var (host, dead, b, body) = Died();
        var (days, ticks) = (host.Content.Death!, host.World.Calendar.TicksPerDay);
        var died = host.LifeEnd!.DeathOf(dead)!.Tick;
        long? gone = null;
        for (var day = 0; day < days.BodyFadesAtLatestAfterDays + 2 && gone is null; day++)
        {
            Do(host, b, "cover", body); // every day anew
            for (var t = 0; t < ticks - 2 && gone is null; t++)
            {
                b.WillToLive = 1.0;
                host.World.Step();
                gone = host.Objects.TryGet(body.Id, out _) ? null : host.World.Tick;
            }
        }

        var latest = died + (days.BodyFadesAtLatestAfterDays!.Value * ticks);
        Assert.True(latest > died + (days.BodyFadesAfterDays * ticks), "covering makes it longer at all");
        Assert.InRange(gone ?? 0, latest, latest + 2);
    }

    [Fact]
    public void ThePlayersHandCannotMoveABody()
    {
        var (host, _, _, body) = Died();
        var result = host.Decisions.Submit(new PlayerCommand(Player.PlayerSystem.MoveObject, null) { ObjectId = body.Id, X = body.Position.X + 1, Z = body.Position.Z });
        Assert.False(result.Accepted);
    }

    [Fact]
    public void TheShippedBodyAndGraveTypesHaveNoPropertyAnotherSystemCouldReadButTheGuard()
    {
        // GWTL #51471: no burnable, portable, edible, container, building_material ... - nothing another system reacts to.
        var content = Simulation.Content.ContentSet.Load(Path.Combine(TestData.Root, "content"));
        foreach (var type in new[] { content.Death?.BodyType, content.Death?.GraveType }.OfType<string>())
        {
            Assert.Empty(content.Objects.TrueProperties(type));
        }
    }

    [Fact]
    public void FireItsSpreadTheWearOfTimeAndDiggingBesideItNeverTouchABodyOrAGrave()
    {
        // GWTL #51471: on an island in clear weather with a sure spread - dry grass beside them burns, they do not; days of
        // wear and a hole dug where they lie leave them as they were.
        var host = SimulationHost.CreateGeneratedWorld(Content.Value, 23, new MockDecisionPort(), "de", "start_island");
        host.World.Run(1);
        host.WeatherSystem!.Force("clear", host.World.Tick);
        host.World.Run(1);
        var data = host.Content.Fire!;
        host.Fire.Settings = new FireSettings
        {
            ContractVersion = data.ContractVersion,
            FuelProperty = data.FuelProperty,
            Drying = [new FireDryingBand { BelowTenthC = null, Hours = 0 }],
            Spread = new FireSpread { EveryMinutes = 1, RadiusCm = 250, ChancePermille = 1000, WindPermille = 0, MaxNew = 1, MaxBurning = 3, Becomes = data.Spread!.Becomes, Spares = [] },
            Remains = data.Remains,
        };
        var first = host.Inhabitants.All.First();
        var at = new Position(first.Position.X + 40, first.Position.Z);
        var near = new List<WorldObject>();
        host.Objects.Within(at, 6, near);
        foreach (var thing in near)
        {
            host.Objects.Remove(thing.Id);
        }

        host.Objects.Spawn("fire", at);
        var grass = host.Objects.Spawn("dry_grass", new Position(at.X + 0.6, at.Z));
        var body = host.Objects.Spawn(Body, new Position(at.X + 0.8, at.Z + 0.4));
        var grave = host.Objects.Spawn(Grave, new Position(at.X - 0.8, at.Z));
        host.World.Run(host.World.Calendar.Settings.TicksPerHour);
        Assert.False(host.Objects.TryGet(grass.Id, out var g) && g.TypeId == "dry_grass", "the spread was sure");
        Assert.True(host.Objects.TryGet(body.Id, out _) && host.Objects.TryGet(grave.Id, out _), "fire took a body or a grave");

        host.World.Run(3 * host.World.Calendar.TicksPerDay);
        Assert.True(host.Objects.TryGet(body.Id, out _) && host.Objects.TryGet(grave.Id, out _), "time wore a body or a grave away");

        first.Position = body.Position;
        first.Activity = new Activity("dig", null, first.Position, 1);
        host.World.Run(2);
        Assert.True(host.Objects.TryGet(body.Id, out var still) && still.Position == body.Position, "digging moved or took the body");
    }

    // Carries out one action of an inhabitant on a thing to its end (here, at once), as any path would.
    private static void Do(SimulationHost host, Inhabitant who, string action, WorldObject thing, IReadOnlyList<string>? partners = null)
    {
        who.Position = new Position(thing.Position.X + 0.5, thing.Position.Z);
        who.Activity = new Activity(action, thing.Id, who.Position, 1, Partners: partners);
        host.World.Step();
        host.World.Step();
    }

    // Two adults; the first fades until it dies - the second is left with its body.
    private static (SimulationHost Host, string DeadId, Inhabitant Left, WorldObject Body) Died(IDecisionPort? port = null, string? content = null)
    {
        var host = SimulationHost.CreateEmpty(content ?? Content.Value, 5, port ?? new SilentPort(), "de");
        var model = host.Content.InhabitantModel;
        for (var i = 1; i <= 2; i++)
        {
            host.Inhabitants.Add(new Inhabitant($"inh-00000{i}", i == 1 ? "female" : "male", 25, new Position(i * 3, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
                model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
                model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0));
        }

        var a = host.Inhabitants.All.First();
        var b = host.Inhabitants.All.Last();
        a.LifeStage = b.LifeStage = "adult";
        var ticks = (host.Content.Death!.FadingDaysUntilDeath * host.World.Calendar.TicksPerDay) + (2 * host.World.Calendar.Settings.TicksPerHour);
        for (var t = 0; t < ticks && host.Inhabitants.TryGet(a.Id, out _); t++)
        {
            a.WillToLive = 0.05;
            b.WillToLive = 1.0;
            host.World.Step();
        }

        Assert.False(host.Inhabitants.TryGet(a.Id, out _));
        return (host, a.Id, b, Assert.Single(host.Objects.All, o => o.TypeId == Body));
    }

    // The shipped content with a body and a grave type of the test (no properties) named in the death data.
    private static string CopyContentWithRemains(bool leisure = true)
    {
        var source = Path.Combine(TestData.Root, "content");
        var target = Path.Combine(Path.GetTempPath(), "glassworld-remains-content-" + Path.GetRandomFileName());
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        var catalogPath = Path.Combine(target, "objects", "start-catalog.json");
        var catalog = JsonNode.Parse(File.ReadAllText(catalogPath))!.AsObject();
        foreach (var id in new[] { Body, Grave })
        {
            catalog["types"]!.AsArray().Add(new JsonObject { ["id"] = id, ["description"] = "A test type (A1392 PR2).", ["properties"] = new JsonArray(), ["params"] = new JsonObject { ["weight_kg"] = 60 } });
        }

        File.WriteAllText(catalogPath, catalog.ToJsonString());
        var deathPath = Path.Combine(target, "life", "death.json");
        var death = JsonNode.Parse(File.ReadAllText(deathPath))!.AsObject();
        death["body_type"] = Body;
        death["grave_type"] = Grave;
        death["neglect_ends_life"] = true; // F5767 = B: off in the shipped data, on for the test death
        File.WriteAllText(deathPath, death.ToJsonString());
        if (!leisure)
        {
            var settingsPath = Path.Combine(target, "decider", "settings.json");
            var settings = JsonNode.Parse(File.ReadAllText(settingsPath))!.AsObject();
            settings["triggers"]!.AsArray().Single(t => (string?)t!["kind"] == "leisure")!["enabled"] = false;
            File.WriteAllText(settingsPath, settings.ToJsonString());
        }

        return target;
    }

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }

    // Keeps every request and answers it at once with its first option, so the inhabitant goes on asking.
    private sealed class HoldingPort : IDecisionPort
    {
        private readonly Queue<PortMessage> _ready = new();

        public List<DecisionRequest> Held { get; } = [];

        public void Send(string requestId, string requestJson)
        {
            var request = ContractSerializer.Deserialize<DecisionRequest>(requestJson);
            Held.Add(request);
            _ready.Enqueue(new PortMessage(request.RequestId, ContractSerializer.Serialize(new DecisionResponse
            {
                ContractVersion = ContractInfo.Version,
                RequestId = request.RequestId,
                Tick = request.Tick,
                OptionId = request.Options.First().OptionId,
                Rationale = "x",
                Meta = new ResponseMeta { Source = ResponseMetaSource.Mock, Model = "mock", LatencyMs = 0, Attempts = 1 },
            }), false));
        }

        public IReadOnlyList<PortMessage> Receive(long tick)
        {
            var messages = _ready.ToList();
            _ready.Clear();
            return messages;
        }
    }
}
