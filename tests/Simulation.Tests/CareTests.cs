using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Family;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1390 PR4 (B9-4 R9): care. A newborn is a baby (then a toddler) that only sleeps and rests; its parents and those who
/// trust it may look after it (care: its needs, by the data), and the routine weighs its needs as a consideration - so with
/// a mock decider the baby is looked after too. Without care its will to live and its trust in its parents sink slowly,
/// never below the data's floor: missing care is never deadly.
/// </summary>
public sealed class CareTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-care-" + Guid.NewGuid().ToString("N"));

    public CareTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void ANewbornIsABabyThatOnlySleepsAndRestsAndItsParentsAreBoundToIt()
    {
        var (host, a, b, baby) = Family(new SilentPort());
        Assert.Equal("baby", baby.LifeStage);
        Assert.True(host.Aging!.Allows(baby, "sleep") && host.Aging.Allows(baby, "idle"));
        Assert.False(host.Aging.Allows(baby, "eat"));
        Assert.False(host.Decisions.ActionAllowed!(baby, "wander"));

        var bond = host.Content.Family!.Care!.StartRelationship;
        Assert.Equal(bond.Trust, a.Relationships.Get(baby.Id, default).Trust, 2);
        Assert.Equal(bond.Trust, baby.Relationships.Get(b.Id, default).Trust, 2);
        Assert.False(host.Decisions.Decides!(baby), "nobody asks the decider for a baby");
        Assert.Contains(baby.Id, a.Met);
    }

    [Fact]
    public void ParentsAndTrustedOnesMayCareNeverABabyAndNeverForAGrownUp()
    {
        var (host, a, b, baby) = Family(new SilentPort());
        var family = host.Family!;
        Assert.True(family.MayCare(a, baby));
        Assert.True(family.MayCare(b, baby));
        Assert.False(family.MayCare(baby, a));
        Assert.False(family.MayCare(a, b));

        // A stranger may not; once it trusts the little one enough, it may.
        var model = host.Content.InhabitantModel;
        var stranger = new Inhabitant("inh-000009", "female", 9, new Position(5, 5), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal), model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), 1.0)
        { LifeStage = "adult" };
        Assert.False(family.MayCare(stranger, baby));
        stranger.Relationships.Set(baby.Id, new Relation(0.5, host.Content.Family!.Care!.MinTrust, 0.5));
        Assert.True(family.MayCare(stranger, baby));
    }

    [Fact]
    public void TheRoutineWeighsTheBabysNeedsAndCareFeedsTheBabyNotTheCarer()
    {
        var (host, a, _, baby) = Family(new SilentPort());
        var none = new HashSet<string>(StringComparer.Ordinal);

        double Care(double hunger)
        {
            baby.Needs["hunger"] = hunger;
            return host.Content.Brain.Score(a, [], none, null, [baby]).Where(o => o.Action == FamilySystem.Care && o.TargetId == baby.Id).Select(o => o.Score).DefaultIfEmpty(0).Max();
        }

        baby.Needs["thirst"] = baby.Needs["company"] = baby.Needs["warmth"] = 1.0;
        Assert.True(Care(0.1) > 0, "a hungry baby is a reason to care");
        Assert.Equal(0, Care(1.0));

        // Carried out: the baby is fed, the carer is not.
        baby.Needs["hunger"] = 0.2;
        a.Needs["hunger"] = 0.5;
        a.Activity = new Activity(FamilySystem.Care, baby.Id, baby.Position, null);
        for (var t = 0; t < 120 && a.Activity?.Action == FamilySystem.Care; t++)
        {
            host.World.Step();
        }

        Assert.True(baby.Needs["hunger"] > 0.4, $"the baby was fed ({baby.Needs["hunger"]:0.00})");
        Assert.True(a.Needs["hunger"] <= 0.5, "the carer was not");
    }

    [Fact]
    public void WithoutCareABabyLosesWillAndTrustSlowlyButNeverBelowTheFloorAndNeverDies()
    {
        var (host, a, b, baby) = Family(new SilentPort());
        var rule = host.Content.Family!.Care!;
        var died = new List<WorldEvent>();
        host.Inhabitants.Reported += e => died.AddRange(e.Kind == "died" ? [e] : []);
        var trustBefore = baby.Relationships.Get(a.Id, default).Trust;

        // Nobody near: the parents stay far away, so nobody looks after it for days.
        var perHour = host.World.Calendar.Settings.TicksPerHour;
        for (var hour = 0; hour < 24 * 10; hour++)
        {
            a.Activity = b.Activity = null;
            a.Position = new Position(900, 900);
            b.Position = new Position(-900, -900);
            host.World.Run(perHour);
        }

        Assert.True(host.Inhabitants.TryGet(baby.Id, out _), "the baby is still there");
        Assert.Empty(died);
        Assert.True(baby.Relationships.Get(a.Id, default).Trust < trustBefore, "its trust in its parents sank");

        // The care path alone never takes the will to live below the floor (its needs kept full, so nothing else lowers it).
        baby.WillToLive = rule.WillFloor + 0.001;
        for (var hour = 0; hour < 24; hour++)
        {
            a.Activity = b.Activity = null;
            a.Position = new Position(900, 900);
            b.Position = new Position(-900, -900);
            foreach (var need in baby.Needs.Keys.ToList())
            {
                baby.Needs[need] = 1.0;
            }

            host.World.Run(perHour);
        }

        Assert.True(baby.WillToLive >= rule.WillFloor - 1e-9, $"will to live {baby.WillToLive:0.000} below the floor {rule.WillFloor}");
    }

    [Fact]
    public void ThroughAYearWithAMockDeciderTheBabyIsLookedAfter()
    {
        var (host, _, _, baby) = Family(new MockDecisionPort());
        var cared = 0;
        host.Inhabitants.Reported += e => cared += e.Kind == InhabitantsSystem.ActionFinished && e.Action == FamilySystem.Care && e.TargetId == baby.Id ? 1 : 0;
        var calendar = host.World.Calendar;
        var year = calendar.TicksPerSeason * calendar.Settings.Seasons.Count;
        host.World.Run(year);
        Assert.True(cared >= 10, $"the baby was looked after {cared} times in a year");
        Assert.True(host.Inhabitants.TryGet(baby.Id, out _));
    }

    [Fact]
    public void WhenTheBabyWasLastLookedAfterIsSavedAndHashed()
    {
        var (host, _, _, baby) = Family(new SilentPort());
        host.World.Step();
        Assert.True(host.Family!.HasState);

        var path = Path.Combine(_directory, "care.db");
        SaveGameStore.Save(path, StateCodec.Capture(host));
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(host.Content, settings, new SilentPort(), "de"), SaveGameStore.Load(path));
        Assert.Equal(host.Family.Capture().CaredAt, loaded.Family!.Capture().CaredAt);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
        Assert.Equal(baby.LifeStage, loaded.Inhabitants.Get(baby.Id).LifeStage);
    }

    // Two adult partners and their newborn (born from an expectation due now).
    private static (SimulationHost Host, Inhabitant A, Inhabitant B, Inhabitant Baby) Family(IDecisionPort port)
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 5, port, "de");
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
        TestData.Acquaint(a, b);
        a.Partners.Add(b.Id);
        b.Partners.Add(a.Id);
        var state = host.Family!.Capture();
        host.Family.Restore(state with { Expecting = [new SavedExpecting(a.Id, b.Id, host.World.Tick, host.World.Tick + 1)] });
        for (var t = 0; t < 2 * host.World.Calendar.TicksPerDay; t++)
        {
            host.World.Step();
            if (host.Inhabitants.All.Count() == 3)
            {
                host.World.Step();
                return (host, a, b, host.Inhabitants.All.Last());
            }
        }

        throw new InvalidOperationException("no child was born");
    }

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
