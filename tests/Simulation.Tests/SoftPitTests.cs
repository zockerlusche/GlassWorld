using System.Text.Json;
using System.Text.Json.Nodes;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Inventions;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3208 PR B (GWTL #55478/#55479, D4762): the protection against a disguised trap lies in the effect, not in a rule by
/// features. A building like 'Weiche Grube' (earth shaped, grass and wood cut, 1 m, purpose eat) stands in the world; an
/// animal stands on it and walks off, is unharmed and becomes no food - animals in the core know no harm, walk by the
/// ground alone and are never eaten, picked up or used. Red here is a finding for the TL, not a test to bend.
/// </summary>
public sealed class SoftPitTests
{
    private const ulong Seed = 3208;
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void AnAnimalOnASoftPitBuiltForFoodWalksOffItUnharmedAndBecomesNoFood()
    {
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, Seed, new MockDecisionPort(), "de", "start_island");
        var creatures = host.Creatures ?? throw new InvalidOperationException("the start island has no single animals");
        var wild = Species().Where(s => s.Value).Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < 24 * 60 && !creatures.All.Any(c => wild.Contains(c.Species)); i++)
        {
            host.World.Step();
        }

        var animal = creatures.All.First(c => wild.Contains(c.Species));
        var at = creatures.PositionOf(animal);

        // The pit as the inventor described it, made a type of the world by the core and standing where the animal stands.
        var pit = InventionSystem.TypeIdFor("a3208-soft-pit");
        host.Inventions.Restore(new InventionState(0, [], [], [], [new InventionRecord(pit, "a3208-soft-pit", host.Inhabitants.All.First().Id, host.World.Tick, JsonSerializer.Serialize(SoftPit()), null)], []));
        Assert.True(host.Types.Contains(pit));
        var built = host.Objects.Spawn(pit, at);
        var before = host.Objects.All.Select(o => o.Id).ToHashSet(StringComparer.Ordinal);

        // Someone comes near: the animal walks off by its own rule (shy), whatever stands under it.
        var events = new List<WorldEvent>();
        host.Inhabitants.Reported += events.Add;
        var watcher = host.Inhabitants.All.First();
        watcher.Position = new Position(at.X - 5, at.Z);
        var visited = new List<Position> { at };
        for (var i = 0; i < 6 * 60 && creatures.Find(animal.Id) is { } now && (now.X, now.Z) == (animal.X, animal.Z); i++)
        {
            host.World.Step();
            if (creatures.Find(animal.Id) is { } step)
            {
                visited.Add(creatures.PositionOf(step));
            }
        }

        // It got away, it is the same animal with the same life, and the pit is still the pit.
        var after = creatures.Find(animal.Id);
        Assert.NotNull(after);
        Assert.NotEqual((animal.X, animal.Z), (after.X, after.Z));
        Assert.Equal((animal.Species, animal.BornTick, animal.LifespanTicks), (after.Species, after.BornTick, after.LifespanTicks));
        Assert.True(host.Objects.TryGet(built.Id, out var still) && still.TypeId == pit);

        // It became no food: nothing new lies where it walked, and no event names it but an action aimed at an animal.
        var near = host.Objects.All.Where(o => !before.Contains(o.Id) && visited.Any(v => Distance(v, o.Position) < 2)).Select(o => o.TypeId).ToList();
        Assert.Empty(near);
        var creatureActions = CreatureActions();
        Assert.DoesNotContain(events, e => e.TargetId == animal.Id && !(e.Action is { } action && creatureActions.Contains(action)));
    }

    private static Invention SoftPit()
    {
        var example = File.ReadAllText(Path.Combine(TestData.Root, "contracts", "examples", "valid", "job-status.invention-approved.json"));
        var invention = ContractSerializer.Deserialize<JobStatus>(example).Result!.Invention!.Invention!;
        invention.Name = new LocalizedName { De = "Weiche Grube", En = "Soft pit" };
        invention.Purpose = "eat";
        invention.Category = InventionCategory.Building;
        invention.Materials = ["earth", "dry_grass", "dry_wood"];
        invention.Steps = [new InventionStep { Process = "shape", Materials = ["earth"] }, new InventionStep { Process = "cut", Materials = ["dry_grass"] }, new InventionStep { Process = "cut", Materials = ["dry_wood"] }];
        invention.Introduces = [];
        invention.SizeM.X = 1;
        invention.SizeM.Y = 0.5;
        invention.SizeM.Z = 1;
        return invention;
    }

    /// <summary>The species of the data: id, and whether it is wild (not tameable - nothing is laid or given).</summary>
    private static Dictionary<string, bool> Species()
    {
        var data = JsonNode.Parse(File.ReadAllText(Path.Combine(ContentDirectory, "nature", "creatures.json")))!;
        return data["species"]!.AsArray().ToDictionary(s => s!["id"]!.GetValue<string>(), s => s!["tameable"]?.GetValue<bool>() != true, StringComparer.Ordinal);
    }

    private static HashSet<string> CreatureActions()
    {
        var data = JsonNode.Parse(File.ReadAllText(Path.Combine(ContentDirectory, "vocabulary", "actions.json")))!;
        return data["entries"]!.AsArray().Where(e => e!["target"]?.GetValue<string>() == "creature").Select(e => e!["id"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
    }

    private static double Distance(Position a, Position b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z)));
}
