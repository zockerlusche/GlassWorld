using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.Player;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// The player part of the core (A1340, F5238): futile effort, the check "really missing", calls for
/// help, favour and gifts; all values from content/player.
/// </summary>
public sealed class PlayerTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-player-" + Guid.NewGuid().ToString("N"));

    public PlayerTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void FutileEffortOpensACallWhenTheNeededThingIsReallyMissing()
    {
        var host = WorldWithThirsty(out var inhabitant);
        var call = RunUntil(host, PlayerSystem.HelpNeeded, days: 2, detail: "thirst");

        Assert.NotNull(call);
        Assert.Equal(inhabitant.Id, call.InhabitantId);
        Assert.Equal("thirst", call.Detail);
        Assert.Single(host.Player.Open, c => c.InhabitantId == inhabitant.Id && c.Need == "thirst");
    }

    [Fact]
    public void NoCallWhileTheNeededThingIsReachable()
    {
        // Out of sight (perception 60 m) but within the search distance of the data: search on, no help.
        var host = WorldWithThirsty(out _);
        host.Objects.Spawn("spring_water", new Position(80, 0));
        // (Hunger becomes pressing after about a day and food is really missing here: that call is right.)
        Assert.Null(RunUntil(host, PlayerSystem.HelpNeeded, days: 2, detail: "thirst"));
        Assert.DoesNotContain(host.Player.Open, c => c.Need == "thirst");
    }

    [Fact]
    public void SaltWaterDoesNotCountAsHelp()
    {
        // The truth check respects what to avoid: sea water nearby does not quench thirst.
        var host = WorldWithThirsty(out _);
        host.Objects.Spawn("sea_water", new Position(80, 0));
        Assert.NotNull(RunUntil(host, PlayerSystem.HelpNeeded, days: 2, detail: "thirst"));
    }

    [Fact]
    public void AGiftCostsFavourAndAnyoneCanTakeIt()
    {
        var host = WorldWithThirsty(out _);
        var before = host.Player.Favor;
        var command = new PlayerCommand(PlayerSystem.PlaceGift, null) { TypeId = "spring_water", X = 5, Z = 0 };
        Assert.True(host.Decisions.Submit(command).Accepted);
        host.World.Step();

        var placed = Assert.Single(host.Inhabitants.Events, e => e.Kind == PlayerSystem.GiftPlaced);
        Assert.Equal("spring_water", placed.Detail);
        Assert.True(host.Objects.TryGet(placed.TargetId!, out var gift));
        Assert.Equal("spring_water", gift.TypeId);
        var regrow = host.Content.Favor.RegrowPerHour / (double)host.World.Calendar.Settings.TicksPerHour;
        Assert.Equal(before - host.Player.CostOf("gift") + regrow, host.Player.Favor, 9);
    }

    [Theory]
    [InlineData("spring_water", 0.5, PlayerSystem.ReasonTooClose)]
    [InlineData("dragon_egg", 5.0, PlayerSystem.ReasonUnknownType)]
    public void GiftsAreCheckedByTheCore(string type, double x, string reason)
    {
        var host = WorldWithThirsty(out _);
        var result = host.Decisions.Submit(new PlayerCommand(PlayerSystem.PlaceGift, null) { TypeId = type, X = x, Z = 0 });
        Assert.False(result.Accepted);
        Assert.Equal(reason, result.ReasonKey);
    }

    [Fact]
    public void WithoutEnoughFavourNoGift()
    {
        var host = WorldWithThirsty(out _);
        host.Player.SetStartFavor(host.Content.Favor.StartOptions.Min());
        var gifts = 0;
        for (var i = 0; i < 20; i++)
        {
            if (host.Decisions.Submit(new PlayerCommand(PlayerSystem.PlaceGift, null) { TypeId = "apple", X = 5 + i, Z = 0 }).Accepted)
            {
                host.World.Step();
                gifts++;
            }
        }

        Assert.Equal((int)(host.Content.Favor.StartOptions.Min() / host.Player.CostOf("gift")), gifts);
        Assert.Equal(PlayerSystem.ReasonNoFavor, host.Decisions.Submit(new PlayerCommand(PlayerSystem.PlaceGift, null) { TypeId = "apple", X = 30, Z = 0 }).ReasonKey);
    }

    [Fact]
    public void FavourGrowsBackToTheMaximum()
    {
        var host = WorldWithThirsty(out _);
        host.Player.SetStartFavor(host.Content.Favor.StartOptions.Min());
        host.World.Run(host.World.Calendar.TicksPerDay * 10);
        Assert.Equal(host.Content.Favor.Maximum, host.Player.Favor);
    }

    [Fact]
    public void SaveAndLoadKeepThePlayerState()
    {
        var host = WorldWithThirsty(out _);
        host.Decisions.Submit(new PlayerCommand(PlayerSystem.PlaceGift, null) { TypeId = "apple", X = 5, Z = 0 });
        Assert.NotNull(RunUntil(host, PlayerSystem.HelpNeeded, days: 2));
        var path = Path.Combine(_directory, "world.sqlite");
        SaveGameStore.Save(path, StateCodec.Capture(host));

        var settings = Contracts.Validation.ContractSerializer.Deserialize<Contracts.DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, new ReplayDecisionPort(host.Decisions.Log), "de"), SaveGameStore.Load(path));
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        Assert.Equal(host.Player.Favor, loaded.Player.Favor);
        Assert.Equal(host.Player.Open, loaded.Player.Open);
    }

    [Fact]
    public void EffortThenCallThenGiftThenSomeoneUsesIt()
    {
        // A1340 criterion 1: futile effort -> call for help -> the player places a gift -> an inhabitant
        // perceives and uses it. A second, curious inhabitant may take it first (F5238).
        var host = WorldWithThirsty(out var thirsty);
        var needs = host.Content.InhabitantModel.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal);
        host.Inhabitants.Add(new Inhabitant("inh-000002", "male", 1, new Position(3, 0), needs, new Dictionary<string, double>(StringComparer.Ordinal), new Dictionary<string, double>(StringComparer.Ordinal), 0.8));
        var call = RunUntil(host, PlayerSystem.HelpNeeded, days: 2, detail: "thirst");
        Assert.NotNull(call);

        var at = thirsty.Position;
        var result = host.Decisions.Submit(new PlayerCommand(PlayerSystem.PlaceGift, null) { TypeId = "spring_water", X = at.X, Z = at.Z + 4 });
        Assert.True(result.Accepted, $"{result.ReasonKey} at {at}, other at {host.Inhabitants.Get("inh-000002").Position}, favour {host.Player.Favor}");
        var placed = RunUntil(host, PlayerSystem.GiftPlaced, days: 0.01);
        Assert.NotNull(placed);

        var used = RunUntil(host, InhabitantsSystem.ActionStarted, days: 1, target: placed.TargetId);
        Assert.NotNull(used);
        Assert.True(used.InhabitantId is "inh-000001" or "inh-000002");
    }

    [Fact]
    public void StartFavourIsPartOfTheStartState()
    {
        // GW1 review #67 S1: the same world code with another favour is another start state.
        var low = WorldWithThirsty(out _);
        var high = WorldWithThirsty(out _);
        low.Player.SetStartFavor(low.Content.Favor.StartOptions.Min());
        high.Player.SetStartFavor(high.Content.Favor.StartOptions.Max());
        Assert.NotEqual(low.World.StateHash(), high.World.StateHash());
    }

    [Fact]
    public void StartFavourComesBackFromTheLog()
    {
        // GW1 review #67 N1: a replay from seed and log alone starts with the chosen favour.
        var original = WorldWithThirsty(out _);
        var low = original.Content.Favor.StartOptions.Min();
        Assert.True(original.Decisions.Submit(new PlayerCommand(PlayerSystem.StartFavorCommand, null) { Amount = low }).Accepted);
        original.World.Run(100);

        var replay = WorldWithThirsty(out _);
        replay.Decisions.LoadReplay(original.Decisions.Log);
        replay.World.Run(100);
        Assert.Equal(original.World.StateHash(), replay.World.StateHash());
        Assert.Equal(PlayerSystem.ReasonAlreadyStarted, original.Decisions.Submit(new PlayerCommand(PlayerSystem.StartFavorCommand, null) { Amount = low }).ReasonKey);
    }

    [Fact]
    public void StartFavourIsInTheLogOfASaveMadeBeforeTheFirstTick()
    {
        // GW1 #73 F1: the world is saved right after creation; its log must already hold the favour.
        var original = WorldWithThirsty(out _);
        var low = original.Content.Favor.StartOptions.Min();
        Assert.True(original.Decisions.ApplySetup(original.World, new PlayerCommand(PlayerSystem.StartFavorCommand, null) { Amount = low }).Accepted);
        Assert.Equal(low, original.Player.Favor);
        Assert.Single(original.Decisions.Log.Entries, e => e.Kind == DecisionLogKind.Command && e.Tick == 0);
        original.World.Run(100);

        var replay = WorldWithThirsty(out _);
        replay.Decisions.LoadReplay(original.Decisions.Log);
        replay.World.Run(100);
        Assert.Equal(original.World.StateHash(), replay.World.StateHash());
    }

    [Fact]
    public void AReplayedGiftGivesTheSameWorld()
    {
        // GW1 review #67 T1: the command comes back from the log at the same tick.
        var original = WorldWithThirsty(out _);
        original.World.Run(10);
        original.Decisions.Submit(new PlayerCommand(PlayerSystem.PlaceGift, null) { TypeId = "apple", X = 6, Z = 2 });
        original.World.Run(500);

        var replay = WorldWithThirsty(out _);
        replay.Decisions.LoadReplay(original.Decisions.Log);

        // The gift appears right after the command takes effect (it may be eaten later).
        var apples = replay.Objects.All.Count(o => o.TypeId == "apple");
        replay.World.Run(12);
        Assert.Equal(apples + 1, replay.Objects.All.Count(o => o.TypeId == "apple"));
        replay.World.Run(510 - 12);
        Assert.Equal(original.World.StateHash(), replay.World.StateHash());
    }

    [Fact]
    public void TheDataDecidesWhenEffortCounts()
    {
        // GW1 review #67 T1: with a lower threshold for "pressing", the same thirst never counts.
        var host = WorldWithThirsty(out var inhabitant);
        inhabitant.Needs["thirst"] = host.Content.GiftRules.UrgentBelow + 0.01;
        Assert.Null(RunUntil(host, PlayerSystem.HelpNeeded, days: 0.1, detail: "thirst"));
    }

    [Fact]
    public void ACallForHelpIsAKnockInTheMailboxThatComesBackUntilRead()
    {
        // A1341 criterion 1: unacknowledged messages repeat with rising urgency; read ones move to history.
        var host = WorldWithThirsty(out var thirsty);
        var arrived = RunUntil(host, MailboxSystem.MailArrived, days: 2);
        Assert.NotNull(arrived);
        var knock = host.Mailbox.Open.First(m => m.Detail == "thirst");
        Assert.Equal((MailboxSystem.KnockKind, thirsty.Id, 0), (knock.Kind, knock.InhabitantId, knock.Urgency));

        var kind = host.Content.MessageKinds.Kinds.Single(k => k.Id == MailboxSystem.KnockKind);
        var repeat = (long)kind.RepeatAfterHours * host.World.Calendar.Settings.TicksPerHour;
        Assert.Contains(host.Player.Open, c => c.InhabitantId == thirsty.Id && c.Need == "thirst");
        // Within the call's lifetime (suggestion_expiry_hours) the urgency climbs to the kind's limit.
        StayThirsty(host, thirsty, (repeat * kind.MaxUrgency) + 1);
        var later = host.Mailbox.Open.Single(m => m.Id == knock.Id);
        Assert.Equal(kind.MaxUrgency, later.Urgency);
        Assert.True(later.Repeats >= kind.MaxUrgency);

        Assert.True(host.Decisions.Submit(new PlayerCommand(MailboxSystem.Acknowledge, null) { MessageId = knock.Id }).Accepted);
        host.World.Step();
        Assert.DoesNotContain(host.Mailbox.Open, m => m.Id == knock.Id);
        Assert.Equal(knock.Id, host.Mailbox.History[0].Id);
        var repeats = host.Mailbox.History[0].Repeats;
        host.World.Run(repeat * 2);
        Assert.Equal(repeats, host.Mailbox.History[0].Repeats);
        Assert.Equal(MailboxSystem.ReasonNoMessage, host.Decisions.Submit(new PlayerCommand(MailboxSystem.Acknowledge, null) { MessageId = knock.Id }).ReasonKey);
    }

    [Fact]
    public void AKnockWhoseCallIsOverCalmsDownAndStopsRepeating()
    {
        // Review #86 (B2466): no rising pressure once the need is met.
        var host = WorldWithThirsty(out var thirsty);
        Assert.NotNull(RunUntil(host, MailboxSystem.MailArrived, days: 2));
        var knock = host.Mailbox.Open.First(m => m.Detail == "thirst");
        var kind = host.Content.MessageKinds.Kinds.Single(k => k.Id == MailboxSystem.KnockKind);
        var repeat = (long)kind.RepeatAfterHours * host.World.Calendar.Settings.TicksPerHour;
        StayThirsty(host, thirsty, repeat + 1);
        Assert.True(host.Mailbox.Open.Single(m => m.Id == knock.Id).Urgency > 0);

        thirsty.Needs["thirst"] = 1.0;
        host.World.Run(repeat * 3);
        var calm = host.Mailbox.Open.Single(m => m.Id == knock.Id);
        Assert.Equal(0, calm.Urgency);
        Assert.True(calm.Settled);

        // Thirsty again later: a new call brings a new knock that replaces the calm, unread one.
        StayThirsty(host, thirsty, repeat * 3);
        var current = Assert.Single(host.Mailbox.Open, m => m.InhabitantId == thirsty.Id && m.Detail == "thirst");
        Assert.NotEqual(knock.Id, current.Id);
        Assert.False(current.Settled);
    }

    [Fact]
    public void AnUnmetNeedDoesNotPileUpKnocks()
    {
        // Review #86: calls expire and open again; each new knock replaces the unread one before it.
        var host = WorldWithThirsty(out var thirsty);
        StayThirsty(host, thirsty, host.World.Calendar.TicksPerDay * 4);
        Assert.True(host.Mailbox.Open.Count(m => m.InhabitantId == thirsty.Id && m.Detail == "thirst") <= 1);
    }

    [Fact]
    public void AnEmptyMailboxStaysOutOfTheHashAndBrokenSavesAreRefused()
    {
        // Review #86: the agreed rule "hash only with content"; Restore checks kinds and ids.
        var host = WorldWithThirsty(out _);
        Assert.False(host.Mailbox.HasState);
        Assert.NotNull(RunUntil(host, MailboxSystem.MailArrived, days: 2));
        Assert.True(host.Mailbox.HasState);
        var state = host.Mailbox.Capture();
        var message = state.Messages[0];
        Assert.Throws<InvalidDataException>(() => host.Mailbox.Restore(state with { Messages = [message with { Kind = "letter" }] }));
        Assert.Throws<InvalidDataException>(() => host.Mailbox.Restore(state with { Messages = [message, message] }));
        Assert.Throws<InvalidDataException>(() => host.Mailbox.Restore(state with { Counter = 0 }));
        host.Mailbox.Restore(state);
        Assert.Equal(state.Messages.Count, host.Mailbox.Open.Count + host.Mailbox.History.Count);
    }

    [Fact]
    public void TheMailboxSurvivesSaveAndLoad()
    {
        var host = WorldWithThirsty(out _);
        Assert.NotNull(RunUntil(host, MailboxSystem.MailArrived, days: 2));
        var path = Path.Combine(_directory, "mail.sqlite");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = Contracts.Validation.ContractSerializer.Deserialize<Contracts.DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, new ReplayDecisionPort(host.Decisions.Log), "de"), SaveGameStore.Load(path));
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        Assert.Equal(host.Mailbox.Open, loaded.Mailbox.Open);
    }

    /// <summary>Runs while keeping the inhabitant thirsty, so the call for help stays open.</summary>
    private static void StayThirsty(SimulationHost host, Inhabitant inhabitant, long ticks)
    {
        for (long t = 0; t < ticks; t++)
        {
            inhabitant.Needs["thirst"] = 0.05;
            host.World.Step();
        }
    }

    [Fact]
    public void TheHandMovesAMovableThingAndItCostsFavour()
    {
        // B6 R22, spec 31 acceptance 17 (A1539): moving a movable thing works and costs favour; it is a command of the log.
        var host = WorldWithThirsty(out _);
        var stone = host.Objects.Spawn("fieldstone", new Position(6, 0));
        var before = host.Player.Favor;
        var command = new PlayerCommand(PlayerSystem.MoveObject, null) { ObjectId = stone.Id, X = 9, Z = 2 };
        Assert.True(host.Decisions.Submit(command).Accepted);
        host.World.Step();

        Assert.True(host.Objects.TryGet(stone.Id, out var moved));
        Assert.Equal(new Position(9, 2), moved.Position);
        var e = Assert.Single(host.Inhabitants.Events, x => x.Kind == PlayerSystem.ObjectMoved);
        Assert.Equal((stone.Id, "fieldstone"), (e.TargetId, e.Detail));
        var regrow = host.Content.Favor.RegrowPerHour / (double)host.World.Calendar.Settings.TicksPerHour;
        Assert.Equal(before - host.Player.CostOf("move") + regrow, host.Player.Favor, 9);
        Assert.Contains(host.Decisions.Log.Entries, x => x.Kind == DecisionLogKind.Command && x.Json.Contains(stone.Id, StringComparison.Ordinal));
    }

    [Fact]
    public void TheHandMovesNoInhabitantAndNothingThatIsNotMovable()
    {
        // Spec 31 acceptance 17: an inhabitant or a thing that is not movable is refused - and so is a move too far, onto a
        // taken place or next to an inhabitant, or a thing in someone's hand.
        var host = WorldWithThirsty(out var inhabitant);
        var hand = host.Content.GiftRules.Hand!;
        var stone = host.Objects.Spawn("fieldstone", new Position(6, 0));
        var other = host.Objects.Spawn("fieldstone", new Position(8, 0));
        var unmovable = host.Content.Objects.TypeIds.First(t => !host.Objects.Catalog.HasProperty(t, hand.MovableProperty));
        var tree = host.Objects.Spawn(unmovable, new Position(10, 0));
        CommandResult Move(string id, double x, double z) => host.Decisions.Submit(new PlayerCommand(PlayerSystem.MoveObject, null) { ObjectId = id, X = x, Z = z });

        Assert.Equal(PlayerSystem.ReasonNotMovable, Move(inhabitant.Id, 5, 5).ReasonKey);
        Assert.Equal(PlayerSystem.ReasonNotMovable, Move(tree.Id, 12, 0).ReasonKey);
        Assert.Equal(PlayerSystem.ReasonTooFar, Move(stone.Id, 6 + hand.MaxMoveM + 1, 0).ReasonKey);
        Assert.Equal(PlayerSystem.ReasonPlaceTaken, Move(stone.Id, 8, 0).ReasonKey);
        Assert.Equal(PlayerSystem.ReasonTooClose, Move(stone.Id, 0.5, 0).ReasonKey);
        host.Objects.SetHeld(other.Id, inhabitant.Id);
        Assert.Equal(PlayerSystem.ReasonNotMovable, Move(other.Id, 12, 3).ReasonKey);
        Assert.Equal(new Position(6, 0), host.Objects.TryGet(stone.Id, out var still) ? still.Position : default);
    }

    [Fact]
    public void NeitherAGiftNorAMovedThingLandsWhereNobodyCanWalk()
    {
        // Review GW3 #577: on an island the sea (or a cliff top) is no place for a gift or a moved stone.
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 23, new MockDecisionPort(), "de", "start_island");
        var map = host.Map!;
        var who = host.Inhabitants.All.First();
        Position? sea = null;
        for (var z = 0; z < map.Map.DepthCells && sea is null; z += 4)
        {
            for (var x = 0; x < map.Map.WidthCells && sea is null; x += 4)
            {
                if (map.Map.Cell(x, z).Water == Map.WaterKind.Salt && map.AreaOf(x, z) == 0)
                {
                    sea = map.CentreOf(x, z);
                }
            }
        }

        Assert.NotNull(sea);
        var gift = host.Decisions.Submit(new PlayerCommand(PlayerSystem.PlaceGift, null) { TypeId = "apple", X = sea!.Value.X, Z = sea.Value.Z });
        // A2841: the open sea is water first (the more telling reason); a dry spot nobody reaches stays 'unreachable'.
        Assert.Equal(PlayerSystem.ReasonOnWater, gift.ReasonKey);
        var stone = host.Objects.Spawn("fieldstone", new Position(who.Position.X + 3, who.Position.Z));
        Assert.True(host.Player.Reachable!(stone.Position));
    }

    private static SimulationHost WorldWithThirsty(out Inhabitant inhabitant)
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 1, new MockDecisionPort(), "de");
        var needs = host.Content.InhabitantModel.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal);
        needs["thirst"] = 0.05;
        inhabitant = new Inhabitant("inh-000001", "female", 1, new Position(0, 0), needs, new Dictionary<string, double>(StringComparer.Ordinal), new Dictionary<string, double>(StringComparer.Ordinal), 0.8);
        host.Inhabitants.Add(inhabitant);
        return host;
    }

    private static WorldEvent? RunUntil(SimulationHost host, string kind, double days, string? detail = null, string? target = null)
    {
        var seq = host.Inhabitants.LastEventSeq;
        for (long t = 0; t < (long)(host.World.Calendar.TicksPerDay * days); t++)
        {
            host.World.Step();
            var found = host.Inhabitants.EventsSince(seq).Select(e => e.Event).FirstOrDefault(e => e.Kind == kind && (detail is null || e.Detail == detail) && (target is null || e.TargetId == target));
            if (found is not null)
            {
                return found;
            }

            seq = host.Inhabitants.LastEventSeq;
        }

        return null;
    }

    [Fact]
    public void AGiftInShallowWaterIsRefusedByTheCoreAndOnLandTaken()
    {
        // A2841 (D3723 B8): the core refuses a gift on water - a lake, a stream, the sea while the tide covers it - and off
        // the map; the screen only asks it. A scenario on a generated island: a water cell and a land cell near the start.
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 7, new MockDecisionPort(), "de", "start_island");
        var map = host.Map!;
        var start = host.Inhabitants.All.First().Position;
        (int X, int Z)? Find(Func<GlassWorld.Simulation.Map.MapCell, bool> wanted, double far)
        {
            for (var r = 3; r < 400; r++)
            {
                for (var k = 0; k < 16; k++)
                {
                    var a = k * Math.PI / 8;
                    if (map.CellOf(new Position(start.X + (r * Math.Cos(a)), start.Z + (r * Math.Sin(a)))) is { } c && wanted(map.Map.Cell(c.X, c.Z)) && r >= far)
                    {
                        return c;
                    }
                }
            }

            return null;
        }

        var wet = Find(c => c.Water is GlassWorld.Simulation.Map.WaterKind.Fresh || (c.Water is GlassWorld.Simulation.Map.WaterKind.Salt && c.WaterDepth > 2), 3)!.Value;
        var gift = host.Content.Objects.TypeIds.First();
        CommandResult At(double x, double z) => host.Decisions.Submit(new PlayerCommand(PlayerSystem.PlaceGift, null) { TypeId = gift, X = x, Z = z });
        var water = map.CentreOf(wet.X, wet.Z);
        Assert.Equal(PlayerSystem.ReasonOnWater, At(water.X, water.Z).ReasonKey);
        Assert.Equal(PlayerSystem.ReasonOffIsland, At(-50, -50).ReasonKey);
        Assert.Equal(PlayerSystem.ReasonOnWater, host.Player.GroundRefusal(water));
    }
}
