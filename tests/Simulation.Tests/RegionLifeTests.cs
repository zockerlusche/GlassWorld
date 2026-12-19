using System.Globalization;
using GlassWorld.Simulation.Decisions;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1393 PR2a (B9 R22, review GWTL #52151): the systems know the reached regions - a neighbour island's small group lives on its
/// own island like the start inhabitants on theirs: the air there has its height and biome, its water is water, its things grow
/// back. Before the crossing is unlocked (PR2b).
/// </summary>
public sealed class RegionLifeTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    [Trait("Category", "Acceptance")]
    public void TheIslandGroupLivesThirtyDaysOnItsRegionWithoutNeed()
    {
        // Eight inhabitants: a population grown beyond its start island's land reaches new land (review GWTL #52275).
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 7, new MockDecisionPort(), "de", "start_island", inhabitants: 8);
        var before = host.Inhabitants.All.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        Assert.True(host.ReachRegion(host.Inhabitants.All.First().Id, 0));
        var group = host.Inhabitants.All.Where(i => !before.Contains(i.Id)).Select(i => i.Id).ToList();
        Assert.NotEmpty(group);

        var limit = (long)host.Content.InhabitantModel.WillToLive.NeglectHoursBeforeDecline * host.World.Calendar.Settings.TicksPerHour;
        var longest = new Dictionary<string, long>(StringComparer.Ordinal);
        var worst = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var day = 0; day < 30; day++)
        {
            for (var t = 0; t < host.World.Calendar.TicksPerDay; t++)
            {
                host.World.Step();
                foreach (var member in host.Inhabitants.All)
                {
                    if (member.NeglectTicks > longest.GetValueOrDefault(member.Id))
                    {
                        longest[member.Id] = member.NeglectTicks;
                        worst[member.Id] = string.Join(',', member.Needs.Where(n => n.Value < 0.15).Select(n => string.Create(CultureInfo.InvariantCulture, $"{n.Key}={n.Value:F2}")));
                    }
                }
            }
        }

        var living = host.Inhabitants.All.Where(i => group.Contains(i.Id)).ToList();
        var all = string.Join("; ", host.Inhabitants.All.Select(i => string.Create(CultureInfo.InvariantCulture, $"{i.Id} {(group.Contains(i.Id) ? "G" : "S")} longest {longest.GetValueOrDefault(i.Id)} low then [{worst.GetValueOrDefault(i.Id)}]")));
        var report = string.Join("; ", living.Select(i => string.Create(CultureInfo.InvariantCulture,
            $"{i.Id} neglect {longest.GetValueOrDefault(i.Id)} will {i.WillToLive:F2} on region {host.Map!.RegionAt(i.Position)?.Region.Index} needs {string.Join(',', i.Needs.Select(n => $"{n.Key}={n.Value:F2}"))}")));
        Assert.True(living.Count == group.Count, $"of {group.Count} {living.Count} live: {report}");
        Assert.All(living, i => Assert.True(longest.GetValueOrDefault(i.Id) <= limit, $"a need was neglected too long (limit {limit}): {report} || {all}"));
        Assert.All(living, i => Assert.False(host.Inhabitants.IsFading(i), report));
        Assert.All(living, i => Assert.NotNull(host.Map!.RegionAt(i.Position))); // they stay on their island
    }
}
