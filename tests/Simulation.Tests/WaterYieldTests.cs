using System.Text.Json.Nodes;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Map;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1380 N4 (B5 R11: "die Wassermenge von Quellen und Baechen ist ein Zustand, der Niederschlag und Duerre folgt"): after the
/// data's dry hours without rain a spring or a stream bank gives no water - drinking there brings nothing - while a drinking
/// place beside a lake keeps its water. A pure function of the takts since the last rain.
/// </summary>
public sealed class WaterYieldTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-wateryield-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void ASpringRunsDryAfterTheDryHoursAndALakeEdgeKeepsItsWater()
    {
        const int DryHours = 24;
        var host = SimulationHost.CreateGeneratedWorld(DryContent(DryHours), 7, new SilentPort(), "de", "start_island");
        host.World.Run(1);
        var map = host.Map!;
        var hydrology = map.Map.Hydrology!;
        bool BesideLake(WorldObject o) => map.CellOf(o.Position) is { } c && new[] { (1, 0), (-1, 0), (0, 1), (0, -1), (0, 0) }
            .Any(d => map.Map.Contains(c.X + d.Item1, c.Z + d.Item2) && (hydrology.Feature(c.X + d.Item1, c.Z + d.Item2) & WaterFeature.Lake) != 0);
        var springs = host.Objects.All.Where(o => o.TypeId == "spring_water").OrderBy(o => o.Id, StringComparer.Ordinal).ToList();
        var spring = springs.First(o => !BesideLake(o));
        var lake = springs.FirstOrDefault(BesideLake);
        var nature = host.Nature!;

        // Fresh: water everywhere.
        Assert.False(nature.RunDry("spring_water", host.World.Tick));
        var ticksPerHour = host.World.Calendar.Settings.TicksPerHour;
        host.World.Run((DryHours + 1) * ticksPerHour);
        Assert.True(nature.RunDry("spring_water", host.World.Tick), "dry hours without rain have passed");
        Assert.False(nature.RunDry("dry_grass", host.World.Tick), "only the data's drinking places run dry");

        // Drinking at the dry spring brings nothing; beside a lake it still quenches.
        Assert.True(Drink(host, spring) <= 1e-9, "a dry spring gives no water");
        if (lake is not null)
        {
            Assert.True(Drink(host, lake) > 0.1, "a lake edge keeps its water");
        }
    }

    [Theory]
    [InlineData(1UL)]
    [InlineData(3UL)]
    [InlineData(7UL)]
    public void TwelveDaysWithoutRainNobodyDiesOfThirstBesideTheLake(ulong seed)
    {
        // Review GWTL #660 (calm world, the 30-day goal): when springs and streams run dry, a thirsty inhabitant must not go
        // back to the dry spring again and again and die beside the lake - after the fruitless drink it goes elsewhere.
        // Twelve days without any rain, the springs dry after one day; the routine and the mock decider only.
        var host = SimulationHost.CreateGeneratedWorld(DryContent(24), seed, new MockDecisionPort(), "de", "start_island");
        var ticksPerHour = host.World.Calendar.Settings.TicksPerHour;
        var start = host.Inhabitants.All.Select(i => i.Id).ToList();
        var parched = start.ToDictionary(id => id, _ => 0L, StringComparer.Ordinal);
        var longest = start.ToDictionary(id => id, _ => 0L, StringComparer.Ordinal);
        for (var hour = 0; hour < 12 * 24; hour++)
        {
            host.World.Run(ticksPerHour);
            foreach (var who in host.Inhabitants.All)
            {
                parched[who.Id] = who.Needs["thirst"] <= 0.05 ? parched[who.Id] + 1 : 0;
                longest[who.Id] = Math.Max(longest[who.Id], parched[who.Id]);
            }
        }

        Assert.True(host.Nature!.RunDry("spring_water", host.World.Tick), "the springs are dry");
        var alive = host.Inhabitants.All.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        Assert.True(start.All(alive.Contains), $"seed {seed}: someone died - " + string.Join(", ", start.Where(id => !alive.Contains(id))));
        Assert.All(longest, l => Assert.True(l.Value < 48, $"seed {seed}: {l.Key} was parched {l.Value} h in a row"));
    }

    /// <summary>How much thirst the first inhabitant gains by drinking at the place (its decay over the action left out).</summary>
    private static double Drink(SimulationHost host, WorldObject place)
    {
        var who = host.Inhabitants.All.OrderBy(i => i.Id, StringComparer.Ordinal).First();
        who.Position = new Position(place.Position.X + 0.3, place.Position.Z);
        who.Needs["thirst"] = 0.2;
        who.Resting.Clear();
        who.Repeat = null;
        who.Activity = new Activity("drink", place.Id, place.Position, null);
        var before = who.Needs["thirst"];
        double? after = null;
        void Seen(WorldEvent e)
        {
            if (e.InhabitantId == who.Id && e.Kind == InhabitantsSystem.ActionFinished && e.Action == "drink" && e.TargetId == place.Id)
            {
                after ??= who.Needs["thirst"];
            }
        }

        host.Inhabitants.Reported += Seen;
        for (var i = 0; i < 2000 && after is null; i++)
        {
            host.World.Run(1);
        }

        host.Inhabitants.Reported -= Seen;
        Assert.True(after is not null, "the drink did not end");
        return Math.Max(0, after!.Value - before);
    }

    /// <summary>The repository's content with a climate that never rains and the data's dry hours.</summary>
    private string DryContent(int dryHours)
    {
        foreach (var file in Directory.GetFiles(ContentDirectory, "*.json", SearchOption.AllDirectories))
        {
            var copy = Path.Combine(_directory, Path.GetRelativePath(ContentDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }

        foreach (var climate in Directory.GetFiles(Path.Combine(_directory, "climate"), "*.json"))
        {
            var node = JsonNode.Parse(File.ReadAllText(climate))!;
            foreach (var state in node["weather"]!["states"]!.AsArray())
            {
                state!["precipitation_permille"] = 0;
            }

            File.WriteAllText(climate, node.ToJsonString());
        }

        var nature = Path.Combine(_directory, "nature", "settings.json");
        var settings = JsonNode.Parse(File.ReadAllText(nature))!;
        settings["water_yield"]!["dry_after_hours"] = dryHours;
        File.WriteAllText(nature, settings.ToJsonString());
        return _directory;
    }

    private sealed class SilentPort : IDecisionPort
    {
        public void Send(string requestId, string requestJson)
        {
        }

        public IReadOnlyList<PortMessage> Receive(long tick) => [];
    }
}
