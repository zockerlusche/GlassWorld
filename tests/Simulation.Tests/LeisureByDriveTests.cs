using System.Globalization;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Behaviour;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A2398 (regression): the free moment and its need threshold by drive, as decided. B2920: the free moment comes every
/// 4 / 3 / 2 game hours at drive 0.2 / 0.55 / 0.9 (base every_hours 3, B2841, times the drive factor of B2733). B2733:
/// the need threshold is needs_at_least x 1.15 / 1 / 0.85. The decided values stand here as constants; everything else
/// comes from the data (content/decider/settings.json leisure). If this turns red, the data or the core moved away from
/// a decision - report it, do not adjust the test to the code.
/// </summary>
public sealed class LeisureByDriveTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(ContentDirectory));
    private static readonly Lazy<DeciderSettings> Settings = new(() => ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json"))));

    private static LeisureSettings Leisure => Settings.Value.Leisure!;

    private static string Drive => Leisure.EveryHoursByTrait!.Trait;

    private static long TicksPerHour => (long)Content.Value.Calendar.Settings.TicksPerHour;

    /// <summary>B2920: drive -> game hours between two free moments.</summary>
    public static TheoryData<double, double> FreeMomentHours() => new() { { 0.2, 4.0 }, { 0.55, 3.0 }, { 0.9, 2.0 } };

    /// <summary>B2733: drive -> factor on the need threshold.</summary>
    public static TheoryData<double, double> ThresholdFactor() => new() { { 0.2, 1.15 }, { 0.55, 1.0 }, { 0.9, 0.85 } };

    [Theory]
    [MemberData(nameof(FreeMomentHours))]
    public void TheDataGiveTheDecidedHoursBetweenFreeMoments(double drive, double hours)
    {
        // The core's rule (DecisionsSystem.AskAtLeisure): every_hours / the drive factor of every_hours_by_trait.
        var factor = TraitFactor.Of(Leisure.EveryHoursByTrait, new Dictionary<string, double> { [Drive] = drive });
        Assert.Equal(hours, Leisure.EveryHours / factor, precision: 6);
    }

    [Theory]
    [MemberData(nameof(FreeMomentHours))]
    public void TheSecondFreeMomentComesThatManyGameHoursAfterTheFirst(double drive, double hours)
    {
        var (first, second) = FirstTwoAsks(drive, (long)Math.Ceiling(3 * hours * TicksPerHour));
        Assert.True(second > first, string.Create(CultureInfo.InvariantCulture, $"drive {drive}: second free moment not reached ({first}, {second})"));
        var gap = second - first;
        var expected = (long)(hours * TicksPerHour);

        // Asked in the first tick the cool-down allows (one tick of step order at most).
        Assert.InRange(gap, expected, expected + 1);
    }

    [Theory]
    [MemberData(nameof(ThresholdFactor))]
    public void TheDataGiveTheDecidedNeedThreshold(double drive, double factor)
    {
        var threshold = Leisure.NeedsAtLeast * TraitFactor.Of(Leisure.NeedsAtLeastByTrait, new Dictionary<string, double> { [Drive] = drive });
        Assert.Equal(Leisure.NeedsAtLeast * factor, threshold, precision: 6);
    }

    [Fact]
    public void ANeedBetweenTwoThresholdsDecidesWhoFindsAFreeMoment()
    {
        // A pressing need just below one drive's threshold and just above the next one's: the keener inhabitant finds a
        // free moment, the other does not.
        var need = Content.Value.InhabitantModel.Needs.First(n => n.NeglectBelow > 0).Id;
        double Threshold(double drive) => Leisure.NeedsAtLeast * TraitFactor.Of(Leisure.NeedsAtLeastByTrait, new Dictionary<string, double> { [Drive] = drive });

        var betweenMiddleAndKeen = (Threshold(0.9) + Threshold(0.55)) / 2;
        Assert.Equal(1, AskedWith(0.9, need, betweenMiddleAndKeen));
        Assert.Equal(0, AskedWith(0.55, need, betweenMiddleAndKeen));

        var betweenSlowAndMiddle = (Threshold(0.55) + Threshold(0.2)) / 2;
        Assert.Equal(1, AskedWith(0.55, need, betweenSlowAndMiddle));
        Assert.Equal(0, AskedWith(0.2, need, betweenSlowAndMiddle));
    }

    private static (long First, long Second) FirstTwoAsks(double drive, long limit)
    {
        var (host, port, a) = Alone(drive);
        long first = -1;
        while (port.Sent < 2 && host.World.Tick < limit)
        {
            // Only the cool-down holds it back: the answer's action is not carried out, the inhabitant stays bored.
            Bored(a);
            a.Activity = null;
            a.Planned = null;
            var tick = host.World.Tick;
            host.World.Step();
            if (port.Sent == 1 && first < 0)
            {
                first = tick;
            }
        }

        return (first, port.Sent >= 2 ? host.World.Tick - 1 : -1);
    }

    private static int AskedWith(double drive, string need, double value)
    {
        var (host, port, a) = Alone(drive);
        a.Needs[need] = value;
        host.World.Step();
        return port.Sent;
    }

    private static (SimulationHost Host, CountingPort Port, Inhabitant A) Alone(double drive)
    {
        var port = new CountingPort();
        var host = SimulationHost.Assemble(Content.Value, Settings.Value, new World(17, Content.Value.Calendar), port, "de");
        var model = Content.Value.InhabitantModel;
        var traits = model.Start.Traits.ToDictionary(t => t.Id, t => (t.Min + t.Max) / 2, StringComparer.Ordinal);
        traits[Drive] = drive;
        var a = new Inhabitant(
            "inh-000001",
            "female",
            1,
            new Position(0, 0),
            model.Needs.ToDictionary(n => n.Id, _ => 1.0, StringComparer.Ordinal),
            model.Moods.ToDictionary(m => m.Id, m => m.Baseline, StringComparer.Ordinal),
            traits,
            model.WillToLive.Start);
        Bored(a);
        host.Inhabitants.Add(a);
        return (host, port, a);
    }

    private static void Bored(Inhabitant a)
    {
        foreach (var need in a.Needs.Keys.ToList())
        {
            a.Needs[need] = 1.0;
        }

        // Bored enough for a free moment: a little above the data's mood threshold (review GWTL #612).
        if (Leisure.Mood is { } mood)
        {
            a.Moods[mood] = Math.Min(1.0, (Leisure.MoodAtLeast ?? 0) + 0.1);
        }
    }

    /// <summary>Counts the requests and answers each like the mock decider.</summary>
    private sealed class CountingPort : IDecisionPort
    {
        private readonly MockDecisionPort _mock = new();

        public int Sent { get; private set; }

        public void Send(string requestId, string requestJson)
        {
            Sent++;
            _mock.Send(requestId, requestJson);
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => _mock.Receive(tick);
    }
}
