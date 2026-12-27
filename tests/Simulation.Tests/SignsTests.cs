using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3220 PR 2 (B2543, GWTL #55393/#55405): an inhabitant that lacks something shows a sign (aging data: signs per life phase) -
/// what others see or hear, never the cause. Whoever looks after it, routine and decider alike, goes by the sign.
/// </summary>
public sealed class SignsTests
{
    private const string Care = "care";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly ContentSet Content = ContentSet.Load(ContentDirectory);
    private static readonly DeciderSettings Shipped = ContractSerializer.Deserialize<DeciderSettings>(
        File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));

    private static readonly DeciderSettings Settings = WithSigns(false);
    private static readonly DeciderSettings Telling = WithSigns(true);

    [Theory]
    [InlineData("hunger", 0.9, false, "")]
    [InlineData("hunger", 0.5, false, "restless")]
    [InlineData("thirst", 0.5, false, "restless")]
    [InlineData("hunger", 0.1, false, "cries")]
    [InlineData("company", 0.1, false, "cries")]
    [InlineData("warmth", 0.55, false, "shivers")]
    [InlineData("warmth", 0.65, false, "")]
    [InlineData("warmth", 0.1, false, "shivers")]
    [InlineData("warmth", 0.3, true, "shivers")]
    [InlineData("warmth", 0.4, true, "")]
    [InlineData("hunger", 0.5, true, "")]
    [InlineData("hunger", 0.1, true, "restless")]
    [InlineData("cleanliness", 0.1, false, "")]
    public void ABabyShowsTheStrongestSignOfAGroupOfNeedsAndNeverWhichNeedItIs(string need, double value, bool asleep, string sign)
    {
        var baby = Someone("baby", (need, value));
        string[] expected = sign.Length == 0 ? [] : [sign];
        Assert.Equal(expected, new SignRules(Content.Aging!).Shown(baby, asleep));
    }

    /// <summary>The comfort zone never takes its need below its floor - a sign at or under it would never show (L12569).</summary>
    [Fact]
    public void EverySignOfTheComfortNeedLiesAboveTheFloorThatNeedNeverFallsBelow()
    {
        var zone = Content.InhabitantModel.ComfortZone!;
        var levels = Content.Aging!.Phases.SelectMany(p => p.Signs ?? []).Where(g => g.Needs.Contains(zone.Need)).SelectMany(g => g.Levels).ToList();
        Assert.NotEmpty(levels);
        Assert.All(levels, l => Assert.True(l.Below > zone.Floor, $"{l.Sign} below {l.Below} never shows: {zone.Need} stops at {zone.Floor}"));
    }

    [Fact]
    public void WhoeverShowsSignsIsReadByThemAndNotByItsTrueNeeds()
    {
        var rules = new SignRules(Content.Aging!);
        var baby = Someone("baby", ("hunger", 0.1));

        // Hungry, but the sign does not say so: every need of the group reads alike, and what shows nothing reads as fine.
        Assert.Equal(rules.Reading(baby, "hunger", false), rules.Reading(baby, "thirst", false));
        Assert.True(rules.Reading(baby, "thirst", false) < 1);
        Assert.Equal(1.0, rules.Reading(baby, "cleanliness", false));
        Assert.Equal(["cries", "shivers"], rules.Shown(Someone("baby", ("hunger", 0.1), ("warmth", 0.1)), false));
        Assert.Null(rules.Reading(Someone("adult", ("hunger", 0.1)), "hunger", false));
        Assert.Empty(rules.Shown(Someone("adult", ("hunger", 0.1), ("warmth", 0.1)), false));
    }

    [Fact]
    public void TheSignsAreDataSoAnAdultShiversWhenTheDataSaySo()
    {
        var rules = new SignRules(AgingWith("adult", new SignLevel { Sign = "shivers", Below = 0.4, ReadsAs = 0.3 }));
        Assert.Equal(["shivers"], rules.Shown(Someone("adult", ("warmth", 0.2)), false));
        Assert.Empty(rules.Shown(Someone("adult", ("warmth", 0.6)), false));
    }

    [Fact]
    public void TheRequestNamesTheSignOneSeesOnlyWithTheSwitchAndNothingWhenThereIsNone()
    {
        Assert.True(Shipped.SignsInRequest); // on with decide v38 (GWTL #58890)
        foreach (var (value, settings, sign) in new[] { (1.0, Telling, (string?)null), (0.1, Telling, "cries"), (0.1, Settings, null) })
        {
            var w = NewWorld(new SignRules(Content.Aging!), settings);
            var (asker, baby) = (w.Inhabitants.Get("inh-000001"), w.Inhabitants.Get("inh-000002"));
            Fill(baby);
            (baby.LifeStage, baby.Needs["thirst"]) = ("baby", value);
            w.Objects.Spawn("red_berry", new Position(-2, 2)); // unknown to the asker: it asks about it
            w.World.Step();

            var json = w.Decisions.Log.Entries.Where(e => e.Kind == DecisionLogKind.Request).Select(e => e.Json)
                .First(j => ContractSerializer.Deserialize<DecisionRequest>(j).Inhabitant.Id == asker.Id);
            var seen = ContractSerializer.Deserialize<DecisionRequest>(json).Perception.Inhabitants.Single(i => i.Id == baby.Id);
            string[]? expected = sign is null ? null : [sign];
            Assert.Equal(expected, seen.VisibleConditions);
            Assert.Equal(sign is not null, json.Contains("visible_conditions", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(1.0, true, false)]
    [InlineData(0.1, true, true)]
    [InlineData(0.1, false, false)]
    public void CareForASleepingBabyIsOfferedOnlyWhileItSleepsRestlessly(double hunger, bool told, bool offered)
    {
        var w = NewWorld(new SignRules(Content.Aging!), told ? Telling : Settings);
        w.Decisions.IsFamilyAction = action => action == Care;
        w.Decisions.FamilyOffers = (_, action, other) => action == Care && other.LifeStage == "baby";
        var (asker, baby) = (w.Inhabitants.Get("inh-000001"), w.Inhabitants.Get("inh-000002"));
        Fill(baby);
        (baby.LifeStage, baby.Needs["hunger"]) = ("baby", hunger);
        baby.Activity = new Activity("sleep", null, baby.Position, 1000);
        w.Objects.Spawn("red_berry", new Position(-2, 2));
        w.World.Step();

        var request = w.Decisions.Log.Entries.Where(e => e.Kind == DecisionLogKind.Request).Select(e => ContractSerializer.Deserialize<DecisionRequest>(e.Json))
            .First(r => r.Inhabitant.Id == asker.Id);
        Assert.Equal(offered, request.Options.Any(o => o.Action == Care && o.Target == baby.Id));
    }

    [Fact]
    public void CareThatRestsMayBeDoneAgainOnceOneSeesASignThatWasNotThereBefore()
    {
        var w = NewWorld(new SignRules(Content.Aging!));
        var (carer, baby) = (w.Inhabitants.Get("inh-000001"), w.Inhabitants.Get("inh-000002"));
        Fill(baby);
        (baby.LifeStage, baby.Needs["hunger"]) = ("baby", 0.5);
        carer.Resting.Add(new RestingAction(Care, baby.Id, carer.Position, 100_000) { Signs = "restless" });
        carer.Resting.Add(new RestingAction(Care, "inh-000003", carer.Position, 100_000)); // rests without signs kept: until its time
        w.World.Step();
        Assert.Equal(2, carer.Resting.Count); // still only restless, as when it began to rest

        baby.Needs["hunger"] = 0.1;
        baby.Position = new Position(5000, 5000);
        w.World.Step();
        Assert.Equal(2, carer.Resting.Count); // crying, but neither seen nor heard from there

        baby.Position = new Position(4, 0);
        w.World.Step();
        Assert.Equal("inh-000003", Assert.Single(carer.Resting).TargetId);
    }

    [Fact]
    public void CryingBeyondSightIsHeardWithoutSayingWhoCries()
    {
        var w = NewWorld(null, Telling);
        var sight = w.Inhabitants.SightRadiusMAt(new Position(0, 0));
        w.Inhabitants.Signs = new SignRules(AgingWith("baby", new SignLevel { Sign = "cries", Below = 0.4, ReadsAs = 0.3, HeardM = sight + 50 }));
        w.Decisions.Perception = Content.Perception;
        var (listener, baby) = (w.Inhabitants.Get("inh-000001"), w.Inhabitants.Get("inh-000002"));
        Fill(baby);
        baby.LifeStage = "baby";
        baby.Position = new Position(sight + 40, 0);
        Assert.DoesNotContain(w.Decisions.Outlines(w.World, listener)!, o => o.Sign is not null);

        baby.Needs["warmth"] = 0.1;
        var heard = Assert.Single(w.Decisions.Outlines(w.World, listener)!, o => o.Sign is not null);
        Assert.Equal("cries", heard.Sign);
        Assert.DoesNotContain(baby.Id, ContractSerializer.Serialize(heard, validate: false), StringComparison.Ordinal);

        baby.Position = new Position(sight + 60, 0);
        Assert.DoesNotContain(w.Decisions.Outlines(w.World, listener)!, o => o.Sign is not null);
    }

    [Fact]
    public void ASignThatLastsIsNotNewButOneThatWasGoneAndIsBackEndsWhatWasInVain()
    {
        // GWTL #56989: a child that goes on crying does not restart the tries (a loop); one that cries anew does.
        var w = NewWorld(new SignRules(Content.Aging!));
        var (carer, baby) = (w.Inhabitants.Get("inh-000001"), w.Inhabitants.Get("inh-000002"));
        Fill(baby);
        (baby.LifeStage, baby.Needs["hunger"]) = ("baby", 0.1);
        carer.Fruitless.Add(new FruitlessTarget(Care, baby.Id, 100_000) { Signs = "cries" });
        carer.Fruitless.Add(new FruitlessTarget(Care, "inh-000003", 100_000));
        w.World.Step();
        w.World.Step();
        Assert.Equal(["cries", null], carer.Fruitless.Select(f => f.Signs));

        baby.Needs["hunger"] = 1.0;
        w.World.Step();
        Assert.Equal([string.Empty, null], carer.Fruitless.Select(f => f.Signs));

        baby.Needs["hunger"] = 0.1;
        w.World.Step();
        Assert.Equal("inh-000003", Assert.Single(carer.Fruitless).TargetId);
    }

    private static DeciderSettings WithSigns(bool told)
    {
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        settings.SignsInRequest = told;
        return settings;
    }

    private static LifeAging AgingWith(string stage, SignLevel level)
    {
        var aging = ContractSerializer.Deserialize<LifeAging>(File.ReadAllText(Path.Combine(ContentDirectory, "life", "aging.json")));
        aging.Phases.Single(p => p.Id == stage).Signs = [new NeedSigns { Needs = ["warmth"], Levels = [level] }];
        return aging;
    }

    private static Inhabitant Someone(string stage, params (string Need, double Value)[] lacks)
    {
        var who = NewWorld(null).Inhabitants.Get("inh-000002");
        Fill(who);
        who.LifeStage = stage;
        foreach (var (need, value) in lacks)
        {
            who.Needs[need] = value;
        }

        return who;
    }

    private static void Fill(Inhabitant who)
    {
        foreach (var need in who.Needs.Keys.ToList())
        {
            who.Needs[need] = 1.0;
        }
    }

    private static (World World, WorldObjects Objects, InhabitantsSystem Inhabitants, DecisionsSystem Decisions) NewWorld(SignRules? signs, DeciderSettings? settings = null)
    {
        var knowledge = ContractSerializer.Deserialize<KnowledgeSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "knowledge", "settings.json")));
        knowledge.StartRelationships = null;
        knowledge.RelationshipChanges = null;
        var world = new World(1, Content.Calendar);
        var objects = new WorldObjects(Content.Objects);
        var inhabitants = new InhabitantsSystem(Content.InhabitantModel, Content.Actions, Content.Brain, Content.Gaits, objects, world.Calendar.Settings.TicksPerHour)
        {
            Knowledge = knowledge,
            EventKinds = Content.EventKinds,
            Signs = signs, // as SimulationHost wires it, the phase set by hand
        };
        var decisions = new DecisionsSystem(settings ?? Settings, inhabitants, objects, Content.Actions, Content.Brain, Content.Vocabularies[VocabularyKind.Action], new SilentPort(), Content.Inventions.Guard, "de")
        {
            Knowledge = knowledge,
        };
        inhabitants.QuestionOpen = decisions.IsAskingAbout;
        world.Add(objects).Add(decisions).Add(inhabitants);
        inhabitants.SpawnStartInhabitants(world, [new Position(0, 0), new Position(4, 0), new Position(1000, 0), new Position(0, 1000)]);
        return (world, objects, inhabitants, decisions);
    }

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
