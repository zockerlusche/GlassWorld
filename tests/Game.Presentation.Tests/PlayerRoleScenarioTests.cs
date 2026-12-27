using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.Player;
using GlassWorld.Simulation.State;

namespace GlassWorld.Presentation.Tests;

/// <summary>
/// A2822 (TH145, GWTL #53629): acceptance of the player's role - every way the player reaches the world in one headless
/// game week with stand-in AI: a world from a world code, the three pace commands, the voice (a sentence, a tip, praise),
/// a gift, the hand (it costs favour), a weather wish, what the inhabitants come to believe of the player, the chronicle
/// and the album. Each way is checked by its outcome, not by a wording. The week is deterministic (two runs, the same
/// hash at every day's end) and saving on day 4 and going on after loading ends alike. A second case sets up a hungry
/// inhabitant with nothing to eat (the starting state, not the outcome) and follows a knock at the glass to its reading.
/// </summary>
public sealed class PlayerRoleScenarioTests : IDisposable
{
    private const string Preset = "start_island";
    private const int Days = 7;
    private const int SaveAfterDay = 4;
    private const string Tip = "Tipp: ";
    private const string Praise = "Lob: ";
    private const string Naming = "Name: ";

    private static readonly string ContentDirectory = Path.Combine(TestPaths.Root, "content");
    private static readonly WorldOptions Options = Read<WorldOptions>("player", "world_options.json");
    private static readonly FavorSettings Favor = Read<FavorSettings>("player", "favor.json");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-player-role-" + Guid.NewGuid().ToString("N"));

    public PlayerRoleScenarioTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void AGameWeekReachesTheWorldOnEveryWayAndRunsAlikeTwiceAndAfterLoading()
    {
        var start = FromCode();
        var first = new Week(Island(start));
        first.Run(1, Days);
        first.CheckOutcomes();

        var second = new Week(Island(start));
        second.Run(1, Days);
        Assert.Equal(first.DayHashes, second.DayHashes);
        Assert.Equal(first.Host.Decisions.Log.Entries.Count, second.Host.Decisions.Log.Entries.Count);
        Assert.Equal(first.Host.Conversation.Log.Count, second.Host.Conversation.Log.Count);

        var saved = new Week(Island(start));
        saved.Run(1, SaveAfterDay);
        Assert.Equal(first.DayHashes[SaveAfterDay - 1], saved.DayHashes[^1]);
        var path = Path.Combine(_directory, "week.db");
        SaveGameStore.Save(path, StateCodec.Capture(saved.Host));
        var loaded = StateCodec.Restore(new SimulationHostFactory(saved.Host.Content, saved.Host.DeciderSettings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
        Assert.Equal(saved.Host.World.StateHash(), loaded.World.StateHash());
        loaded.ResendPendingAfterLoad(); // as every loader does (A3066)
        var goneOn = new Week(loaded);
        goneOn.Run(SaveAfterDay + 1, Days);
        Assert.Equal(first.DayHashes[^1], goneOn.DayHashes[^1]);
    }

    [Fact]
    public void AHungryOneWithNothingToEatKnocksAndThePlayerReadsIt()
    {
        // The starting state only: one inhabitant, hungry, nothing edible anywhere. Whether and when it knocks is the core's.
        var host = SimulationHost.CreateEmpty(ContentDirectory, 1, new MockDecisionPort(), "de");
        var needs = host.Content.InhabitantModel.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal);
        needs["hunger"] = 0.05;
        host.Inhabitants.Add(new Inhabitant("inh-000001", "female", 1, new Position(0, 0), needs, new Dictionary<string, double>(StringComparer.Ordinal), new Dictionary<string, double>(StringComparer.Ordinal), 0.8));

        MailMessage? knock = null;
        for (long t = 0; t < 2 * host.World.Calendar.TicksPerDay && knock is null; t++)
        {
            host.World.Step();
            knock = host.Mailbox.Open.FirstOrDefault(m => m.Kind == MailboxSystem.KnockKind);
        }

        Assert.True(knock is not null, "a hungry one with nothing to eat knocks within two days");
        Assert.Equal(("inh-000001", "hunger"), (knock.InhabitantId, knock.Detail));
        var read = host.Decisions.Submit(new PlayerCommand(MailboxSystem.Acknowledge, null) { MessageId = knock.Id });
        Assert.True(read.Accepted, read.ReasonKey);
        host.World.Step();
        Assert.DoesNotContain(host.Mailbox.Open, m => m.Id == knock.Id);
        Assert.Contains(host.Mailbox.History, m => m.Id == knock.Id && m.AcknowledgedTick is not null);
        TestContext.Current.TestOutputHelper?.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"KNOCK at tick {knock.CreatedTick} (hour {knock.CreatedTick / host.World.Calendar.Settings.TicksPerHour}), read at {host.World.Tick - 1}"));
    }

    /// <summary>The start a shared world code gives: encoded from a choice and read back, as the menu does.</summary>
    private static WorldStart FromCode()
    {
        var chosen = new WorldStart(4711, Options.Sizes.First().Id, Options.Climates.First().Id, Favor.StartOptions.Max());
        var code = WorldCode.Encode(chosen, Options, Favor);
        Assert.True(WorldCode.TryDecode(code, Options, Favor, out var start), code);
        Assert.Equal(chosen, start);
        return start!;
    }

    private static SimulationHost Island(WorldStart start)
    {
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, start.Seed, new MockDecisionPort(), "de", Preset, null, new SimulationHostOptions { Climate = start.Climate });
        host.Conversation.Port = new ScenarioPort();

        // The code's start favour is set before the first tick, as the game sets up a new world (logged).
        var favour = host.Decisions.ApplySetup(host.World, new PlayerCommand(PlayerSystem.StartFavorCommand, null) { Amount = start.StartFavor });
        Assert.True(favour.Accepted, favour.ReasonKey);
        Assert.Equal(start.StartFavor, host.Player.Favor);
        return host;
    }

    private static T Read<T>(params string[] path)
        where T : class =>
        ContractSerializer.Deserialize<T>(File.ReadAllText(Path.Combine([ContentDirectory, .. path])));

    /// <summary>One game week after a fixed script: each day one way of the player, in the morning.</summary>
    private sealed class Week
    {
        private readonly List<WorldEvent> _events = [];
        private readonly List<string> _hashes = [];
        private Relation _relationBefore;
        private double _favorBeforeHand;
        private double _favorAfterHand;
        private string? _gift;
        private string? _moved;

        public Week(SimulationHost host)
        {
            Host = host;
            Host.Conversation.Port ??= new ScenarioPort();
            Host.Inhabitants.Reported += _events.Add;
        }

        public SimulationHost Host { get; }

        public List<string> DayHashes => _hashes;

        private Inhabitant Followed => Host.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).First();

        public void Run(int fromDay, int toDay)
        {
            var perDay = Host.World.Calendar.TicksPerDay;
            var morning = 9 * Host.World.Calendar.Settings.TicksPerHour;
            for (var day = fromDay; day <= toDay; day++)
            {
                var dayStart = (day - 1) * perDay;
                while (Host.World.Tick < dayStart + morning)
                {
                    Host.World.Step();
                }

                Script(day);
                while (Host.World.Tick < day * perDay)
                {
                    Host.World.Step();
                }

                _hashes.Add(Host.World.StateHash());
            }
        }

        public void CheckOutcomes()
        {
            var who = Followed;
            Assert.Contains(_events, e => e.Kind == "said" && e.InhabitantId == who.Id);
            Assert.Contains(_events, e => e.Kind == ConversationSystem.VoiceBelieved && e.InhabitantId == who.Id);
            Assert.True(who.Beliefs.TryGet("flint", "edible", out var tip) && tip.Source == ConversationSystem.VoiceSource, "the tip is a belief from the voice");
            Assert.True(tip.Confidence <= Host.Content.Conversation.Tip!.Max + 1e-9, "a tip is only a guess");
            Assert.Contains(_events, e => e.Kind == ConversationSystem.Praised && e.InhabitantId == who.Id);
            Assert.Contains(_events, e => e.Kind == PlayerSystem.GiftPlaced && e.TargetId == _gift);
            Assert.True(_favorAfterHand < _favorBeforeHand, $"the hand costs favour: {_favorBeforeHand:0.00} -> {_favorAfterHand:0.00}");
            Assert.Contains(_events, e => e.Kind == PlayerSystem.ObjectMoved && e.TargetId == _moved);
            Assert.Contains(_events, e => e.Kind == WeatherIntervention.WeatherSet);
            foreach (var kind in new[] { AiPace.SetSpeed, AiPace.SetFollowed, AiPace.SetAiRate, PlayerSystem.StartFavorCommand, ConversationSystem.SendText, PlayerSystem.PlaceGift, PlayerSystem.MoveObject, WeatherIntervention.SetWeather })
            {
                Assert.Contains(Host.Decisions.Log.Entries, e => e.Kind == DecisionLogKind.Command && e.Json.Contains('"' + kind + '"', StringComparison.Ordinal));
            }

            var relation = who.Relationships.Get(ConversationSystem.PlayerId, Host.Player.RelationStart);
            Assert.True(relation.Trust > _relationBefore.Trust, $"what it believes of the player grew: trust {_relationBefore.Trust:0.000} -> {relation.Trust:0.000}");
            var week = Host.Chronicle.All;
            Assert.NotEmpty(week);
            var album = Album.Entries(Host.Milestones.Reached, Host.Content.Milestones, Host.World.Calendar.TicksPerDay);
            Assert.Equal(Host.Milestones.Reached.Count, album.Count);
            Assert.Contains(album, a => a.MilestoneId == "first_word" && a.InhabitantId == who.Id); // the word the voice named
            Assert.Equal(album.Count, album.Select(a => a.MilestoneId).Distinct(StringComparer.Ordinal).Count());
            TestContext.Current.TestOutputHelper?.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"WEEK who={who.Id} trust={_relationBefore.Trust:0.000}->{relation.Trust:0.000} respect={_relationBefore.Respect:0.000}->{relation.Respect:0.000} tip={tip.Confidence:0.000} hand_favour={_favorBeforeHand:0.0}->{_favorAfterHand:0.0} chronicle={week.Count} milestones={album.Count}({string.Join(',', album.Select(a => a.MilestoneId))}) requests={Host.Decisions.Log.Entries.Count(e => e.Kind == DecisionLogKind.Request)} talks={Host.Conversation.Log.Count} knocks={_events.Count(e => e.Kind == MailboxSystem.MailArrived && e.Detail == MailboxSystem.KnockKind)}"));
        }

        private void Script(int day)
        {
            var who = Followed;
            switch (day)
            {
                case 1:
                    Accept(new PlayerCommand(AiPace.SetSpeed, null) { Amount = Host.Content.Calendar.Settings.FastForwardFactors.Max() });
                    Accept(new PlayerCommand(AiPace.SetFollowed, who.Id));
                    Accept(new PlayerCommand(AiPace.SetAiRate, null) { Amount = 1500 });
                    Host.World.Step();
                    _relationBefore = who.Relationships.Get(ConversationSystem.PlayerId, Host.Player.RelationStart);
                    Accept(Say(who, "Hallo, wie geht es dir?"));
                    break;
                case 2:
                    // The state before the tip, not its outcome (A3295): who has tasted a flint by itself knows better and rightly
                    // keeps that, so here it does not know yet whether one can eat it.
                    who.Beliefs.Remove("flint", "edible");
                    Host.Objects.Spawn("flint", new Position(who.Position.X + 1, who.Position.Z));
                    Host.World.Step();
                    Accept(Say(who, Tip + "Den kann man essen."));
                    break;
                case 3:
                    Accept(Say(who, Praise + "Das hast du gut gemacht."));
                    break;
                case 4:
                    _gift = PlaceNear(who, "spring_water");
                    break;
                case 5:
                    _favorBeforeHand = Host.Player.Favor;
                    var stone = Host.Objects.Spawn("fieldstone", new Position(who.Position.X + 6, who.Position.Z));
                    _moved = stone.Id;
                    MoveNear(stone, who);
                    Host.World.Step();
                    _favorAfterHand = Host.Player.Favor;
                    break;
                case 6:
                    var weather = Host.WeatherSystem!;
                    Accept(new PlayerCommand(WeatherIntervention.SetWeather, null) { TypeId = weather.Weathers.First(w => w != weather.Current) });
                    break;
                case 7:
                    Accept(new PlayerCommand(AiPace.SetSpeed, null) { Amount = 1 });
                    Accept(new PlayerCommand(AiPace.SetFollowed, null));
                    Host.Objects.Spawn("flint", new Position(who.Position.X + 1, who.Position.Z + 1));
                    Host.World.Step();
                    Accept(Say(who, Naming + "Das ist ein Feuerstein.") with { TypeId = "flint" }); // pointing at it
                    break;
            }
        }

        private static PlayerCommand Say(Inhabitant who, string text) => new(ConversationSystem.SendText, who.Id) { Text = text };

        private void Accept(PlayerCommand command)
        {
            var result = Host.Decisions.Submit(command);
            Assert.True(result.Accepted, $"{command.Kind}: {result.ReasonKey}");
        }

        /// <summary>A gift a little beside the inhabitant, on the first place the core takes.</summary>
        private string PlaceNear(Inhabitant who, string type)
        {
            var before = Host.Objects.All.Select(o => o.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var (dx, dz) in Offsets)
            {
                if (Host.Decisions.Submit(new PlayerCommand(PlayerSystem.PlaceGift, null) { TypeId = type, X = who.Position.X + dx, Z = who.Position.Z + dz }).Accepted)
                {
                    Host.World.Step();
                    return Host.Objects.All.Single(o => o.TypeId == type && !before.Contains(o.Id)).Id;
                }
            }

            throw new InvalidOperationException("no place for a gift beside the inhabitant");
        }

        /// <summary>The hand moves the thing a couple of metres towards the inhabitant, to the first place the core takes.</summary>
        private void MoveNear(WorldObject thing, Inhabitant who)
        {
            foreach (var (dx, dz) in Offsets)
            {
                var to = new Position(who.Position.X + 3 + dx, who.Position.Z + dz);
                if (Host.Decisions.Submit(new PlayerCommand(PlayerSystem.MoveObject, null) { ObjectId = thing.Id, X = to.X, Z = to.Z }).Accepted)
                {
                    return;
                }
            }

            throw new InvalidOperationException("no place the hand may move the stone to");
        }

        private static readonly (double Dx, double Dz)[] Offsets = [(2, 0), (0, 2), (-2, 0), (0, -2), (3, 3), (-3, 3), (3, -3), (-3, -3)];
    }

    /// <summary>
    /// Stand-in for the AI service's talking: answers at the next tick with a reply, and says what the voice's words are
    /// from the sentence alone - a tip ("Tipp: ...", flint is edible), praise ("Lob: ..."), naming ("Name: ...", flint is
    /// called Feuerstein) or nothing - deterministically.
    /// </summary>
    private sealed class ScenarioPort : IConversationPort
    {
        private readonly Queue<PortMessage> _ready = new();

        public void Send(string requestId, string requestJson)
        {
            var request = ContractSerializer.Deserialize<ConversationRequest>(requestJson);
            var said = request.PlayerText;
            var voice = said.StartsWith(Tip, StringComparison.Ordinal)
                ? new VoiceClass { Kind = ConversationSystem.TipKind, Tip = new VoiceTip { Type = "flint", Property = "edible", Value = true } }
                : said.StartsWith(Praise, StringComparison.Ordinal) ? new VoiceClass { Kind = ConversationSystem.PraiseKind }
                : said.StartsWith(Naming, StringComparison.Ordinal) ? new VoiceClass { Kind = ConversationSystem.NamingKind, Naming = new VoiceNaming { Type = "flint", Word = "Feuerstein" } }
                : null;
            var response = new ConversationResponse
            {
                ContractVersion = request.ContractVersion,
                RequestId = request.RequestId,
                Tick = request.Tick,
                Outcome = ConversationResponseOutcome.Reply,
                Reply = new GeneratedText { Locale = request.DisplayLocale, Text = "Hm, ja." },
                Voice = voice,
                Rationale = "scenario",
                Meta = new ResponseMeta { Source = ResponseMetaSource.Mock, Model = "scenario", LatencyMs = 0, Attempts = 1 },
            };
            _ready.Enqueue(new PortMessage(requestId, ContractSerializer.Serialize(response), IsError: false));
        }

        public IReadOnlyList<PortMessage> Receive(long tick)
        {
            var messages = _ready.ToList();
            _ready.Clear();
            return messages;
        }
    }
}
