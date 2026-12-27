using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3367 (GWTL #59062, D5035): the AI guessed whether the dead were women or men, wrong in 8 of 12 thoughts. A request can say it of the others, but
/// only as far as the asker saw them itself (B2543) - a child never saw the father who died before its birth.
/// </summary>
public sealed class SexInRequestTests
{
    private const string Actor = "inh-000001";
    private const string InSight = "inh-000002";
    private const string Away = "inh-000003";
    private const string DeadMother = "inh-000004";
    private const string NeverSeenFather = "inh-000005";
    private const string DeadFriend = "inh-000006";
    private const string DeadFromAnOldSave = "inh-000007";
    private const string DeadUnknowingly = "inh-000008";
    private const string AwayNeverSeenSister = "inh-000009";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void TheShippedDataHasItSwitchedOff() => Assert.False(Settings(null).SexInRequest); // on with a decide version that reads it (after v39)

    [Fact]
    public void OnARequestSaysItOfEverybodyTheAskerSawItselfAndOfNobodyElse()
    {
        var request = Ask(on: true);
        var family = request.Inhabitant.Family!.ToDictionary(t => t.Other, t => t.Sex, StringComparer.Ordinal);
        Assert.Equal("male", family[InSight]);
        Assert.Equal("female", family[DeadMother]);
        Assert.Null(family[NeverSeenFather]);
        Assert.Null(family[AwayNeverSeenSister]); // alive, but never met
        Assert.Equal(4, family.Count);
        Assert.Equal((InSight, "male"), Of(Assert.Single(request.Perception.Inhabitants)));

        var departed = request.Departed!.ToDictionary(d => d.Id, d => d.Sex, StringComparer.Ordinal);
        Assert.Equal("male", departed[DeadFriend]);
        Assert.Null(departed[DeadFromAnOldSave]); // not kept: said is nothing, never a guess

        var remembered = request.Perception.RememberedInhabitants!.ToDictionary(r => r.Id, r => r.Sex, StringComparer.Ordinal);
        Assert.Equal("female", remembered[Away]);
        Assert.Equal("female", remembered[DeadUnknowingly]); // it does not know of the death, and nothing here tells it

        var body = Assert.Single(request.Perception.Objects, o => o.LyingStill == true);
        Assert.Equal((DeadFriend, "male"), (body.Who, body.Sex));

        static (string, string?) Of(PerceivedInhabitant other) => (other.Id, other.Sex);
    }

    [Fact]
    public void ABodyNobodyRecognisesSaysNothing()
    {
        var body = Assert.Single(Ask(on: true, knowsTheDead: false).Perception.Objects, o => o.LyingStill == true);
        Assert.Null(body.Who);
        Assert.Null(body.Sex);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)] // data from before
    public void OffTheRequestIsTheSameLetterForLetterButForThisField(bool? off)
    {
        var without = ContractSerializer.Serialize(Ask(off));
        var with = Ask(on: true);
        Assert.NotEqual(without, ContractSerializer.Serialize(with));
        foreach (var tie in with.Inhabitant.Family!)
        {
            tie.Sex = null;
        }

        foreach (var dead in with.Departed!)
        {
            dead.Sex = null;
        }

        foreach (var other in with.Perception.Inhabitants)
        {
            other.Sex = null;
        }

        foreach (var other in with.Perception.RememberedInhabitants!)
        {
            other.Sex = null;
        }

        foreach (var thing in with.Perception.Objects)
        {
            thing.Sex = null;
        }

        Assert.Equal(without, ContractSerializer.Serialize(with));
    }

    private static DeciderSettings Settings(Action<DeciderSettings>? change)
    {
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        change?.Invoke(settings);
        return settings;
    }

    /// <summary>One in sight, one away, and the dead as the life end system would tell of them; runs until the asker's first question went out.</summary>
    private static DecisionRequest Ask(bool? on, bool knowsTheDead = true)
    {
        var port = new Port();
        var settings = Settings(s => (s.SexInRequest, s.RemainsInRequest) = (on, true));
        var factory = new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, port, "de");
        var host = factory.Assemble(new World(11, factory.Content.Calendar));
        var asker = Add(host, Actor, "female", new Position(0, 0));
        var near = Add(host, InSight, "male", new Position(4, 0));
        Add(host, Away, "female", new Position(700, 0));
        Add(host, AwayNeverSeenSister, "female", new Position(-700, 0));
        foreach (var seen in new[] { Away, DeadMother, DeadFriend, DeadFromAnOldSave, DeadUnknowingly })
        {
            asker.LastSeen[seen] = new SeenAt(new Position(30, 5), 0);
        }

        if (knowsTheDead)
        {
            asker.Relationships.Set(DeadFriend, new Relation(0.5, 0.5, 0.5));
        }

        var dead = new Dictionary<string, SavedDeath>(StringComparer.Ordinal)
        {
            [DeadMother] = new(DeadMother, null, 0, "age") { Sex = "female" },
            [NeverSeenFather] = new(NeverSeenFather, null, 0, "age") { Sex = "male" },
            [DeadFriend] = new(DeadFriend, null, 0, "age") { Sex = "male" },
            [DeadFromAnOldSave] = new(DeadFromAnOldSave, null, 0, "age"),
            [DeadUnknowingly] = new(DeadUnknowingly, null, 0, "age") { Sex = "female" },
        };
        var body = host.Objects.Spawn("fieldstone", new Position(3, 1)); // any thing: whose body it is the life end system says
        host.Decisions.DeathOf = id => dead.GetValueOrDefault(id);
        host.Decisions.KnowsDeath = (_, who) => dead.ContainsKey(who) && who != DeadUnknowingly;
        host.Decisions.PartnersLost = _ => [];
        host.Decisions.DepartedOf = (_, _) => [DeadFriend, DeadFromAnOldSave];
        host.Decisions.BodyAt = thing => thing.Id == body.Id ? new SavedRemains(body.Id, DeadFriend, null, null, false, 0) : null;
        host.Decisions.FamilyOf = _ =>
        [
            Tie(InSight, "partner", false), Tie(DeadMother, "parent", true), Tie(NeverSeenFather, "parent", true), Tie(AwayNeverSeenSister, "sibling", false),
        ];

        for (var i = 0; i < 600 && port.Request is null; i++)
        {
            foreach (var (who, x) in new[] { (asker, 0.0), (near, 4.0) })
            {
                (who.Position, who.Activity, who.Planned) = (new Position(x, 0), null, null);
                foreach (var need in who.Needs.Keys.ToList())
                {
                    who.Needs[need] = 1.0;
                }
            }

            host.World.Run(1);
        }

        Assert.NotNull(port.Request);
        return port.Request;

        static FamilyTie Tie(string other, string relation, bool deceased) => new() { Other = other, Relation = relation, Deceased = deceased };
    }

    private static Inhabitant Add(SimulationHost host, string id, string sex, Position at)
    {
        var model = host.Content.InhabitantModel;
        var who = new Inhabitant(id, sex, 1, at, model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal), model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal), model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0)
        {
            LifeStage = "adult",
        };
        host.Inhabitants.Add(who);
        return who;
    }

    /// <summary>Keeps the first question of the asker.</summary>
    private sealed class Port : IDecisionPort
    {
        public DecisionRequest? Request { get; private set; }

        public void Send(string requestId, string requestJson)
        {
            var request = ContractSerializer.Deserialize<DecisionRequest>(requestJson);
            if (Request is null && request.Inhabitant.Id == Actor)
            {
                Request = request;
            }
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
