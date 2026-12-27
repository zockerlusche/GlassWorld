using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3148 (D4566, GWTL #52677): giving - an inhabitant hands a thing from its hand (or its held container) to someone near and
/// awake; it goes into the receiver's free hand, else into the container it holds while there is room. The receiver does not decide
/// again; joy and the relationship come only from the data. The thing is the option's partner, so which one, to whom, is the giver's
/// own choice; the routine has no line for it yet (measured: routine alone, 10 days).
/// </summary>
public sealed class GiveTests(ITestOutputHelper output)
{
    private const string Give = "give";
    private const string Drop = "drop";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));

    [Fact]
    public void AThingInTheHandGoesIntoTheReceiversFreeHandWithJoyAndBondFromTheData()
    {
        var (host, a, b) = Pair();
        var events = Events(host);
        var apple = Take(host, a, "apple");
        var joy = b.Moods["joy"];
        var affection = b.Relationships.Get(a.Id, default).Affection;

        Do(host, a, b, apple.Id);

        Assert.Null(a.Held);
        Assert.Equal(apple.Id, b.Held);
        Assert.Equal(b.Id, host.Objects.HeldBy(apple.Id));
        var given = Assert.Single(events, e => e.Kind == InhabitantsSystem.Given);
        Assert.Equal((a.Id, b.Id, apple.Id, "apple"), (given.InhabitantId, given.TargetId!, given.Detail!, given.TargetType!));
        Assert.True(b.Moods["joy"] > joy);
        Assert.True(b.Relationships.Get(a.Id, default).Affection > affection);

        // It is the receiver's now: it may put it down whenever it likes.
        b.Activity = new Activity("drop", apple.Id, b.Position, null);
        for (var i = 0; i < 200 && b.Held is not null; i++)
        {
            host.World.Step();
        }

        Assert.Null(b.Held);
    }

    [Fact]
    public void IntoTheReceiversContainerWhileThereIsRoomElseNothingMoves()
    {
        var (host, a, b) = Pair();
        var apple = Take(host, a, "apple");
        var shell = Take(host, b, "shell");
        Do(host, a, b, apple.Id);
        Assert.Equal(shell.Id, b.Held);
        Assert.Equal([apple.Id], b.Carried);

        // A hand full with no container: cancelled, nothing changes hands.
        var (host2, c, d) = Pair();
        var events = Events(host2);
        var pear = Take(host2, c, "apple");
        var stone = Take(host2, d, "flint");
        Do(host2, c, d, pear.Id);
        Assert.Equal(pear.Id, c.Held);
        Assert.Equal(stone.Id, d.Held);
        Assert.Contains(events, e => e.Kind == InhabitantsSystem.ActionCancelled && e.Action == Give && e.Detail == InhabitantsSystem.HandsFull);
    }

    [Fact]
    public void AContainerIsGivenWithWhatIsInItAndAThingFromItAlone()
    {
        var (host, a, b) = Pair();
        var shell = Take(host, a, "shell");
        var apple = host.Objects.Spawn("apple", a.Position);
        var berry = host.Objects.Spawn("apple", a.Position);
        DoAction(host, a, "pick_up", apple.Id);
        DoAction(host, a, "pick_up", berry.Id);

        Do(host, a, b, berry.Id); // one thing from the container
        Assert.Equal([apple.Id], a.Carried);
        Assert.Equal(berry.Id, b.Held);

        var (host2, c, d) = Pair();
        var basket = Take(host2, c, "shell");
        var fruit = host2.Objects.Spawn("apple", c.Position);
        DoAction(host2, c, "pick_up", fruit.Id);
        Do(host2, c, d, basket.Id); // the container with what is in it
        Assert.Null(c.Held);
        Assert.Empty(c.Carried);
        Assert.Equal(basket.Id, d.Held);
        Assert.Equal([fruit.Id], d.Carried);
        Assert.Equal(d.Id, host2.Objects.HeldBy(fruit.Id));
    }

    [Fact]
    public void NobodyHandsAThingToASleeperOrABaby()
    {
        var (host, a, b) = Pair();
        var apple = Take(host, a, "apple");
        b.Activity = new Activity(Content.Value.InhabitantModel.Togetherness!.SleepAction, null, b.Position, 100_000);
        Assert.Equal(InhabitantsSystem.ReceiverAsleep, host.Inhabitants.GiveRefusal(Give, a, b, apple.Id));
        b.Activity = new Activity("idle", null, b.Position, 100_000_000);
        b.LifeStage = "baby";
        Assert.Equal(InhabitantsSystem.ReceiverStage, host.Inhabitants.GiveRefusal(Give, a, b, apple.Id));
        b.LifeStage = "toddler";
        Assert.Null(host.Inhabitants.GiveRefusal(Give, a, b, apple.Id));
        Assert.Equal(InhabitantsSystem.NotInHand, host.Inhabitants.GiveRefusal(Give, a, b, "obj-999999"));
    }

    [Fact]
    public void TheDeciderIsOfferedGivePerThingAndPersonWithTheThingAsPartner()
    {
        var port = new HoldingPort();
        var (host, a, b) = Pair(port);
        var shell = Take(host, a, "shell");
        var apple = host.Objects.Spawn("apple", a.Position);
        DoAction(host, a, "pick_up", apple.Id);
        a.OwnPlace = a.Position; // at its own place nothing is put away meanwhile (A2396), so the hand stays full
        a.Activity = null;

        var before = port.Held.Count;
        host.Decisions.Submit(new PlayerCommand(DecisionsSystem.InhabitantClicked, a.Id));
        DecisionRequest? request = null;
        for (var i = 0; i < 200 && request is null; i++)
        {
            host.World.Step();
            request = port.Held.Skip(before).FirstOrDefault(r => r.Inhabitant.Id == a.Id);
        }

        Assert.NotNull(request);
        var gives = request!.Options.Where(o => o.Action == Give).ToList();
        Assert.Equal([(b.Id, shell.Id), (b.Id, apple.Id)], gives.Select(o => (o.Target!, o.Partners.Single())).OrderBy(g => g.Item2 == shell.Id ? 0 : 1));

        // The answer is carried out: the thing chosen goes to the one chosen.
        var option = gives.Single(o => o.Partners.Single() == apple.Id);
        var events = Events(host);
        port.Answer(request, option);
        for (var i = 0; i < 2000 && b.Held is null; i++)
        {
            host.World.Step();
        }

        Assert.True(apple.Id == b.Held, string.Join(" | ", events.Where(e => e.InhabitantId == a.Id).Take(12).Select(e => $"{e.Tick} {e.Kind} {e.Action} {e.TargetId} {e.Detail}")));
        Assert.Equal(shell.Id, a.Held);
        Assert.Empty(a.Carried);
    }

    [Fact]
    public void AThingInAnothersHandIsOfferedToNobodyElseAndTheOwnOneIsDescribedAtDistanceZero()
    {
        // A3276 (GWTL #56384, diagnosis L12318): the question about a thing it does not know may pick one another holds
        // (NearestUnknown looks at every thing in sight) - but what another holds is no thing for it (AK1a), so no option
        // aims at it and the request does not describe it.
        var port = new HoldingPort();
        var (host, a, b) = Pair(port);
        var flint = host.Objects.Spawn("flint", b.Position);
        b.Held = flint.Id; // in the other's hand from the start: it never lay there for the asker to see (no stepping)
        host.Objects.SetHeld(flint.Id, b.Id);
        a.OwnPlace = a.Position;
        a.Activity = null;
        for (var i = 0; i < 600; i++)
        {
            host.World.Step();
        }

        Assert.False(a.Beliefs.Knows("flint")); // it still does not know it, so the question had its reason all along
        Assert.Equal(b.Id, host.Objects.HeldBy(flint.Id));
        Assert.Contains(port.Held, r => r.Inhabitant.Id == a.Id); // it was asked something meanwhile
        foreach (var asked in port.Held.Where(r => r.Inhabitant.Id == a.Id))
        {
            Assert.DoesNotContain(asked.Options, o => o.Target == flint.Id || o.Partners.Contains(flint.Id));
            Assert.DoesNotContain(asked.Perception.Objects, o => o.Id == flint.Id);
        }

        // The same kind of thing in its OWN hand: told at distance 0 and offered (here: to give it to the other).
        var (host2, c, d) = Pair(port);
        var own = Take(host2, c, "flint");
        c.OwnPlace = c.Position;
        c.Activity = null;
        var before = port.Held.Count;
        host2.Decisions.Submit(new PlayerCommand(DecisionsSystem.InhabitantClicked, c.Id));
        DecisionRequest? request = null;
        for (var i = 0; i < 200 && request is null; i++)
        {
            host2.World.Step();
            request = port.Held.Skip(before).FirstOrDefault(r => r.Inhabitant.Id == c.Id);
        }

        Assert.NotNull(request);
        var told = Assert.Single(request!.Perception.Objects, o => o.Id == own.Id);
        Assert.Equal(0, told.DistanceM);
        Assert.Contains(request.Options, o => o.Action == Give && o.Target == d.Id && o.Partners.Contains(own.Id));
    }

    [Fact]
    public void WhatWasGivenSurvivesSavingAndLoadingWithTheSameHash()
    {
        var (host, a, b) = Pair();
        var apple = Take(host, a, "apple");
        Do(host, a, b, apple.Id);
        var path = Path.Combine(Path.GetTempPath(), "gw-give-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
            var loaded = StateCodec.Restore(new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
            loaded.ResendPendingAfterLoad(); // every loader does (GWTL #50680)
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
            Assert.Equal(apple.Id, loaded.Inhabitants.Get(b.Id).Held);
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".sha256");
        }
    }

    [Fact]
    public void TheRoutineSharesWhatItBelievesEdibleWithAHungryFamiliarOneOnly()
    {
        // A3156 (GWTL #52867): the data's line - a familiar, awake one near is hungry, and it holds what it believes edible.
        foreach (var (believes, hunger, expected) in new[] { (true, 0.1, true), (false, 0.1, false), (true, 0.9, false) })
        {
            var (host, a, b) = Pair(new HoldingPort()); // the routine alone: no answer from the decider
            var events = Events(host);
            var apple = Take(host, a, "apple");
            a.OwnPlace = a.Position; // nothing is put away meanwhile (A2396)
            a.Beliefs.Set("apple", "edible", believes, 1.0);
            b.Needs["hunger"] = hunger;
            a.Activity = null;
            for (var i = 0; i < 300 && b.Held is null; i++)
            {
                b.Needs["hunger"] = hunger;
                host.World.Step();
            }

            Assert.True(expected == (b.Held == apple.Id), $"believes {believes}, hunger {hunger}: {string.Join(" | ", events.Where(e => e.InhabitantId == a.Id).Take(8).Select(e => $"{e.Kind} {e.Action} {e.TargetId} {e.Detail}"))}");
        }
    }

    [Fact]
    public void HowOftenTheRoutineSharesInTenDays()
    {
        // GWTL #52677/#52867: a measurement, slow, with GW_MEASURE_GIVE=1. The routine's gives (no request id) apart from the
        // decider's, whether the receiver ate or drank the thing afterwards, the core's refusals (asleep, too far, hands full), and
        // whether a thing went back to the one who gave it (back and forth).
        if (Environment.GetEnvironmentVariable("GW_MEASURE_GIVE") != "1")
        {
            return;
        }

        // GWTL #52905: as well a world where all know each other as a family does (familiar from the start), for 30 days.
        foreach (var (seed, inhabitants, days, family) in new (ulong, int, int, bool)[] { (7, 8, 10, false), (7, 4, 10, false), (8, 4, 10, false), (9, 4, 10, false), (7, 4, 30, true), (9, 4, 30, true) })
        {
            var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, seed, new MockDecisionPort(), "de", "start_island", inhabitants: inhabitants);
            if (family)
            {
                foreach (var a in host.Inhabitants.All)
                {
                    foreach (var b in host.Inhabitants.All.Where(o => o.Id != a.Id))
                    {
                        a.Met.Add(b.Id);
                        a.Relationships.Set(b.Id, new Relation(0.6, 0.6, 0.5));
                    }
                }
            }

            var events = Events(host);
            var (holding, hungryNear, hungrierNear, familiarHungry, calmGiver) = (0, 0, 0, 0, 0);
            var familiarity = Familiarity.From(host.Content.InhabitantModel.Togetherness, host.Content.Knowledge.RelationshipStart)!;

            // A3162 (GWTL #52960): where all the line's conditions hold - what the giver does at the sample, and at each routine
            // choice then which line wins with what value, beside the share line's value (0: not offered).
            bool AllHold(Inhabitant who)
            {
                if (who.Needs.GetValueOrDefault("hunger", 1) <= 0.5 || who.Needs.GetValueOrDefault("thirst", 1) <= 0.5)
                {
                    return false;
                }

                var inHand = (who.Held is { } h ? who.Carried.Prepend(h) : who.Carried).Select(id => host.Objects.TryGet(id, out var o) ? o.TypeId : null).ToList();
                return host.Inhabitants.All.Any(o => o.Id != who.Id && !host.Inhabitants.IsAsleep(o) && familiarity.Familiar(who, o.Id)
                    && Math.Abs(o.Position.X - who.Position.X) + Math.Abs(o.Position.Z - who.Position.Z) < 30
                    && ((o.Needs.GetValueOrDefault("hunger", 1) < 0.5 && inHand.Exists(t => t is not null && Believes(who, t, "edible")))
                        || (o.Needs.GetValueOrDefault("thirst", 1) < 0.5 && inHand.Exists(t => t is not null && Believes(who, t, "drinkable")))));
            }

            var doing = new List<string>();
            var choices = new List<string>();
            host.Inhabitants.ChoiceSeen = (who, options, chosen) =>
            {
                if (!AllHold(who))
                {
                    return;
                }

                var give = options.Select((o, i) => (o, i)).Where(x => x.o.Action == Give).OrderBy(x => x.o.Score).LastOrDefault();
                var won = chosen < 0 ? "nothing" : $"{options[chosen].Action} {options[chosen].Score:0.000}";
                var kept = give.o.Action is not null && (chosen < 0 || UtilityBrain.Compare(give.o, give.i, options[chosen], chosen) < 0) ? $" (give kept out by a rule; the core's give check: {(give.o.TargetId is { } to && give.o.Partner is { } thing ? host.Inhabitants.GiveRefusal(Give, who, host.Inhabitants.Get(to), thing) ?? "lets it through" : "no thing or receiver")}, receiver holds {(give.o.TargetId is { } r ? host.Inhabitants.Get(r).Held ?? "nothing" : "-")})" : "";
                choices.Add($"t{host.World.Tick} {who.Id}: wins {won}, give {(give.o.Action is null ? "not offered" : give.o.Score.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture))}{kept}");
            };
            for (var tick = 0L; tick < host.World.Calendar.TicksPerDay * days; tick++)
            {
                host.World.Step();
                if (tick % 10 != 0)
                {
                    continue;
                }

                // Why the routine gives so rarely: how often one holds what it believes edible or drinkable, and how often a
                // familiar, awake one is near then whose hunger or thirst is below 0.5 (the line's curve) or 0.7.
                foreach (var who in host.Inhabitants.All)
                {
                    var inHand = (who.Held is { } h ? who.Carried.Prepend(h) : who.Carried).ToList();
                    if (!inHand.Any(id => host.Objects.TryGet(id, out var o) && (Believes(who, o.TypeId, "edible") || Believes(who, o.TypeId, "drinkable"))))
                    {
                        continue;
                    }

                    holding++;
                    var near = host.Inhabitants.All.Where(o => o.Id != who.Id && !host.Inhabitants.IsAsleep(o)
                        && Math.Abs(o.Position.X - who.Position.X) + Math.Abs(o.Position.Z - who.Position.Z) < 30).ToList();
                    hungryNear += near.Any(o => o.Needs.GetValueOrDefault("hunger", 1) < 0.5 || o.Needs.GetValueOrDefault("thirst", 1) < 0.5) ? 1 : 0;
                    hungrierNear += near.Any(o => o.Needs.GetValueOrDefault("hunger", 1) < 0.7 || o.Needs.GetValueOrDefault("thirst", 1) < 0.7) ? 1 : 0;
                    var familiarNeedy = near.Where(o => familiarity.Familiar(who, o.Id) && (o.Needs.GetValueOrDefault("hunger", 1) < 0.5 || o.Needs.GetValueOrDefault("thirst", 1) < 0.5)).ToList();
                    familiarHungry += familiarNeedy.Count > 0 ? 1 : 0;
                    calmGiver += familiarNeedy.Count > 0 && who.Needs.GetValueOrDefault("hunger", 1) > 0.5 && who.Needs.GetValueOrDefault("thirst", 1) > 0.5 ? 1 : 0;
                    if (AllHold(who))
                    {
                        doing.Add($"t{host.World.Tick} {who.Id}: {(who.Activity is { } a ? $"busy with {a.Action}{(a.RequestId is null ? "" : " (decider)")}" : "free")}");
                    }
                }
            }

            foreach (var line in doing)
            {
                output.WriteLine($"    sample {line}");
            }

            output.WriteLine($"    routine choices while all hold: {choices.Count}");
            foreach (var line in choices.Take(40))
            {
                output.WriteLine($"    choice {line}");
            }

            output.WriteLine($"  seed {seed}/{inhabitants}{(family ? " family" : "")}, {days} days, samples (every 10 ticks): holds something it believes edible/drinkable {holding}; then someone awake within 30 m below 0.5 {hungryNear}, below 0.7 {hungrierNear}; of them familiar {familiarHungry}; and the giver itself not hungry/thirsty {calmGiver}");
            var finished = events.Where(e => e.Kind == InhabitantsSystem.ActionFinished && e.Action == Give).ToList();
            var given = events.Where(e => e.Kind == InhabitantsSystem.Given).ToList();
            bool ByRoutine(WorldEvent g) => finished.Exists(f => f.Tick == g.Tick && f.InhabitantId == g.InhabitantId && f.RequestId is null);
            var routine = given.Where(ByRoutine).ToList();
            var used = routine.Count(g => events.Exists(e => e.Kind == InhabitantsSystem.ActionFinished && e.InhabitantId == g.TargetId && e.TargetId == g.Detail && e.Tick >= g.Tick));
            var back = given.Count(g => given.Exists(h => h.Tick > g.Tick && h.Detail == g.Detail && h.InhabitantId == g.TargetId && h.TargetId == g.InhabitantId));
            var routineBack = routine.Count(g => routine.Exists(h => h.Tick > g.Tick && h.Detail == g.Detail && h.InhabitantId == g.TargetId && h.TargetId == g.InhabitantId)); // A3162
            var refused = string.Join(", ", events.Where(e => e.Kind == InhabitantsSystem.ActionCancelled && e.Action == Give).GroupBy(e => e.Detail ?? "-").OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}"));
            var things = string.Join(", ", routine.GroupBy(g => g.TargetType ?? "-").OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}"));
            output.WriteLine($"seed {seed}, {inhabitants} inhabitants{(family ? ", all familiar" : "")}, {days} days: routine {routine.Count} gives [{things}], eaten/drunk by the receiver {used}; decider {given.Count - routine.Count}; back to the giver {back} (by the routine {routineBack}); refused [{refused}]");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ThatWaterSeepsAwayWhenItIsPutDownIsToldOnlyOfWaterInTheOwnJugAndOnlyWhenItIsSo(bool contentsStay)
    {
        // A3315 (GW2 #58456): told exactly when the hand would pour it out - not of a thing beside it in the jug, not of the source.
        var port = new HoldingPort();
        var (host, a, _) = Pair(port);
        host.Inhabitants.Containers = ContainerTests.Rules(host, 3000, contentsStay);
        var shell = Take(host, a, "shell");
        var apple = host.Objects.Spawn("apple", a.Position);
        DoAction(host, a, "pick_up", apple.Id);
        var spring = host.Objects.Spawn("spring_water", a.Position);
        DoAction(host, a, "pick_up", spring.Id);
        Assert.Equal(2, a.Carried.Count);
        var water = a.Carried[1];
        a.OwnPlace = a.Position;
        a.Activity = null;

        var request = Asked(host, port, a);
        Assert.Equal(contentsStay ? true : null, request.Perception.Objects.Single(o => o.Id == water).Seeps);
        Assert.Contains(request.Perception.Objects, o => o.Id == shell.Id);
        Assert.All(request.Perception.Objects.Where(o => o.Id != water), o => Assert.Null(o.Seeps));

        // GW2 #59009: the other half, of the jug itself - it keeps what is in it when it is put down.
        Assert.Equal(contentsStay ? true : null, request.Perception.Objects.Single(o => o.Id == shell.Id).KeepsContents);
        Assert.All(request.Perception.Objects.Where(o => o.Id != shell.Id), o => Assert.Null(o.KeepsContents));
        Assert.Equal(contentsStay, ContractSerializer.Serialize(request).Contains("\"keeps_contents\":", StringComparison.Ordinal)); // off: not a letter more
        Assert.Contains(request.Options, o => o.Action == Drop && o.Target == water);

        port.Answer(request, request.Options.Single(o => o.Action == Drop && o.Target == water));
        for (var i = 0; i < 2000 && a.Carried.Contains(water); i++)
        {
            host.World.Step();
        }

        Assert.Equal([apple.Id], a.Carried);
        Assert.Equal(!contentsStay, host.Objects.TryGet(water, out _)); // what was told is what happens
    }

    [Fact]
    public void OfAnEmptyJugNothingIsToldAboutWhatItKeeps()
    {
        var port = new HoldingPort();
        var (host, a, _) = Pair(port);
        host.Inhabitants.Containers = ContainerTests.Rules(host, 3000, contentsStay: true);
        var shell = Take(host, a, "shell");
        a.OwnPlace = a.Position;
        a.Activity = null;
        Assert.Null(Asked(host, port, a).Perception.Objects.Single(o => o.Id == shell.Id).KeepsContents);
    }

    [Fact]
    public void WhatItHasWithItIsToldAsHeldAndPuttingItDownIsOfferedHeldFirstThenTheLastPutIn()
    {
        // A3277 (GWTL #56582): the request says what is in its hand and what in its held container (distance 0 alone fits a
        // thing at its feet too), and a question without a subject offers putting it down - the held thing first, then
        // the last thing put in, at most the data's release_options_max (2). Only an offer; carried out as the core does.
        var port = new HoldingPort();
        var (host, a, b) = Pair(port);
        var shell = Take(host, a, "shell");
        var first = host.Objects.Spawn("apple", a.Position);
        var last = host.Objects.Spawn("apple", a.Position);
        DoAction(host, a, "pick_up", first.Id);
        DoAction(host, a, "pick_up", last.Id);
        var lying = host.Objects.Spawn("apple", a.Position); // at its feet, not with it
        a.OwnPlace = a.Position;
        a.Activity = null;

        var request = Asked(host, port, a);
        Assert.Equal(PerceivedObjectHeld.Hand, request.Perception.Objects.Single(o => o.Id == shell.Id).Held);
        Assert.Equal(PerceivedObjectHeld.Container, request.Perception.Objects.Single(o => o.Id == first.Id).Held);
        Assert.Equal(PerceivedObjectHeld.Container, request.Perception.Objects.Single(o => o.Id == last.Id).Held);
        Assert.All(request.Perception.Objects.Where(o => o.Id == lying.Id), o => Assert.Null(o.Held));
        // Which ones, not in which order: the options go out shuffled (OrderSeed). The first apple stays unoffered (two at most).
        Assert.Equal(new HashSet<string?> { shell.Id, last.Id }, request.Options.Where(o => o.Action == Drop).Select(o => o.Target).ToHashSet());

        var option = request.Options.Single(o => o.Action == Drop && o.Target == last.Id);
        port.Answer(request, option);
        for (var i = 0; i < 2000 && a.Carried.Contains(last.Id); i++)
        {
            host.World.Step();
        }

        Assert.Equal([first.Id], a.Carried);
        Assert.Equal(shell.Id, a.Held);
        Assert.Null(host.Objects.HeldBy(last.Id));
    }

    [Fact]
    public void WithEmptyHandsNothingIsOfferedToPutDown()
    {
        var port = new HoldingPort();
        var (host, a, _) = Pair(port);
        host.Objects.Spawn("apple", a.Position);
        a.OwnPlace = a.Position;
        a.Activity = null;

        var request = Asked(host, port, a);
        Assert.DoesNotContain(request.Options, o => o.Action == Drop);
        Assert.All(request.Perception.Objects, o => Assert.Null(o.Held));
    }

    private static DecisionRequest Asked(SimulationHost host, HoldingPort port, Inhabitant who)
    {
        var before = port.Held.Count;
        host.Decisions.Submit(new PlayerCommand(DecisionsSystem.InhabitantClicked, who.Id));
        DecisionRequest? request = null;
        for (var i = 0; i < 200 && request is null; i++)
        {
            host.World.Step();
            request = port.Held.Skip(before).FirstOrDefault(r => r.Inhabitant.Id == who.Id);
        }

        Assert.NotNull(request);
        return request!;
    }

    private static bool Believes(Inhabitant who, string type, string property) => who.Beliefs.TryGet(type, property, out var b) && b.Value;

    private static void Do(SimulationHost host, Inhabitant giver, Inhabitant receiver, string thingId)
    {
        giver.Activity = new Activity(Give, receiver.Id, receiver.Position, null, Partners: [thingId]);
        for (var i = 0; i < 400 && giver.Activity is { Action: Give }; i++)
        {
            host.World.Step();
        }

        Busy(giver);
    }

    private static void DoAction(SimulationHost host, Inhabitant who, string action, string targetId)
    {
        Assert.True(host.Objects.TryGet(targetId, out var target));
        who.Activity = new Activity(action, targetId, target.Position, null);
        for (var i = 0; i < 400 && who.Activity is { } doing && doing.Action == action; i++)
        {
            host.World.Step();
        }

        Busy(who);
    }

    private static WorldObject Take(SimulationHost host, Inhabitant who, string typeId)
    {
        var thing = host.Objects.Spawn(typeId, who.Position);
        DoAction(host, who, "pick_up", thing.Id);
        Assert.Equal(thing.Id, who.Held);
        return thing;
    }

    private static List<WorldEvent> Events(SimulationHost host)
    {
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        return events;
    }

    private static void Busy(Inhabitant who) => who.Activity = new Activity("idle", null, who.Position, 100_000_000);

    // Two adults 1 m apart who know each other.
    private static (SimulationHost Host, Inhabitant A, Inhabitant B) Pair(IDecisionPort? port = null)
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 43, port ?? new MockDecisionPort(), "de");
        host.Inhabitants.Containers = ContainerTests.Rules(host, null); // a shell that counts by number (A3232: by its hollow no apple fits)
        var model = Content.Value.InhabitantModel;
        Inhabitant Person(string id, double x)
        {
            var who = new Inhabitant(id, "female", 1, new Position(x, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
                model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
                model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), model.WillToLive.Start);
            host.Inhabitants.Add(who);
            Busy(who);
            return who;
        }

        var a = Person("inh-000001", 0);
        var b = Person("inh-000002", 1);
        a.Met.Add(b.Id);
        b.Met.Add(a.Id);
        a.Relationships.Set(b.Id, new Relation(0.5, 0.5, 0.5));
        b.Relationships.Set(a.Id, new Relation(0.5, 0.5, 0.5));
        return (host, a, b);
    }

    /// <summary>Holds every request unanswered until the test answers one of them.</summary>
    private sealed class HoldingPort : IDecisionPort
    {
        private readonly Queue<PortMessage> _ready = new();

        public List<DecisionRequest> Held { get; } = [];

        public void Answer(DecisionRequest request, Option option) =>
            _ready.Enqueue(new PortMessage(request.RequestId, ContractSerializer.Serialize(new DecisionResponse
            {
                ContractVersion = ContractInfo.Version,
                RequestId = request.RequestId,
                Tick = request.Tick,
                OptionId = option.OptionId,
                Rationale = "x",
                Meta = new ResponseMeta { Source = ResponseMetaSource.Mock, Model = "mock", LatencyMs = 0, Attempts = 1 },
            }), false));

        public void Send(string requestId, string requestJson) => Held.Add(ContractSerializer.Deserialize<DecisionRequest>(requestJson));

        public IReadOnlyList<PortMessage> Receive(long tick)
        {
            var messages = _ready.ToList();
            _ready.Clear();
            return messages;
        }
    }
}
