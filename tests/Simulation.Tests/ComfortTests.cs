using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1690 (B5-14, R48; acceptance 17): while it sleeps, the core rates the place from the true properties of the things near
/// it, whether it lies dry and whether the air is in its comfort zone - a soft, sheltered place fills the comfort need and
/// the sleep recovers better than on bare ground, and a good place is felt (rested_well). No rule what is comfortable.
/// </summary>
public sealed class ComfortTests
{
    private const string Comfort = "comfort";
    private const string Sleep = "sleep";
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));

    [Fact]
    public void SleepingOnSoftShelteredGroundRestsBetterThanOnBareGround()
    {
        var (bare, bareWho) = World();
        var (soft, softWho) = World();
        soft.Objects.Spawn("dry_grass", softWho.Position);
        soft.Objects.Spawn("wool", new Position(softWho.Position.X + 0.3, softWho.Position.Z));

        var bareRating = bare.Inhabitants.RestRating(bare.World, bareWho);
        var softRating = soft.Inhabitants.RestRating(soft.World, softWho);
        Assert.True(softRating > bareRating, $"soft {softRating}, bare {bareRating}");

        Sleep2Hours(bare, bareWho);
        Sleep2Hours(soft, softWho);
        Assert.True(softWho.Needs[Sleep] > bareWho.Needs[Sleep], $"slept on soft {softWho.Needs[Sleep]:0.000}, on bare {bareWho.Needs[Sleep]:0.000}");
        Assert.True(softWho.Needs[Comfort] > bareWho.Needs[Comfort], $"comfort soft {softWho.Needs[Comfort]:0.000}, bare {bareWho.Needs[Comfort]:0.000}");
    }

    [Fact]
    public void AGoodPlaceIsFeltOnlyWhileResting()
    {
        var rest = Content.Value.Body!.RestPlace!;
        var (host, who) = World();
        host.Objects.Spawn("dry_grass", who.Position);
        host.Objects.Spawn("wool", who.Position);
        Assert.True(host.Inhabitants.RestRating(host.World, who) >= rest.WellFromPermille, "dry grass and wool, dry, make a good place");
        Assert.False(host.Inhabitants.RestsWell(host.World, who, rest.SensationWell), "awake it feels nothing of it");

        who.Activity = new Activity(Sleep, null, who.Position, null);
        host.World.Run(2);
        Assert.True(host.Inhabitants.RestsWell(host.World, who, rest.SensationWell));
    }

    [Fact]
    public void WithoutTheRestDataNoPlaceIsRated()
    {
        var (host, who) = World();
        host.Inhabitants.RestPlace = null;
        host.Objects.Spawn("dry_grass", who.Position);
        Assert.Equal(0, host.Inhabitants.RestRating(host.World, who));
    }

    private static (SimulationHost Host, Inhabitant Who) World()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 5, new MockDecisionPort(), "de");
        var model = host.Content.InhabitantModel;
        var who = new Inhabitant("inh-000001", "female", 1, new Position(0, 0), model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal), model.WillToLive.Start);
        host.Inhabitants.Add(who);
        who.Needs[Sleep] = 0.2;
        who.Needs[Comfort] = 0.2;
        return (host, who);
    }

    private static void Sleep2Hours(SimulationHost host, Inhabitant who)
    {
        who.Activity = new Activity(Sleep, null, who.Position, null);
        for (var t = 0; t < 2 * host.World.Calendar.Settings.TicksPerHour && who.Activity is { Action: Sleep }; t++)
        {
            host.World.Step();
        }
    }
}
