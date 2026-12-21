using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Map;

namespace GlassWorld.Presentation.Tests;

/// <summary>
/// A1503 (F5291 = A, GW3 #53332): decorative plants of a kind with above_high_water never stand in the strip the tide covers;
/// the dry strip of the beach still has plants of its own (it does not look bare).
/// </summary>
public sealed class DryBeachDecorTests
{
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(Path.Combine(TestPaths.Root, "content")));

    [Theory]
    [InlineData(7UL)]
    [InlineData(42UL)]
    public void DecorOfTheBeachStandsAboveTheHighWaterLine(ulong seed)
    {
        var data = ContractSerializer.Deserialize<LookObjects>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "look", "objects.json")));
        var preset = Content.Value.WorldGen.Presets["start_island"];
        var line = WorldGenerator.HighWaterLineTenths(preset);
        var island = WorldGenerator.Generate(Content.Value.WorldGen, Content.Value.Objects, "start_island", seed);
        var map = island.Map;
        var dryOnly = data.Decor!.Where(d => d.AboveHighWater == true).Select(d => d.Type).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("decor_grass", dryOnly);

        var plants = Decor.Plan(data.Decor, island, 1.0, line);
        var cell = (Simulation.Objects.WorldObject p) => map.Cell((int)Math.Floor(p.Position.X), (int)Math.Floor(p.Position.Z));
        Assert.All(plants.Where(p => dryOnly.Contains(p.TypeId)), p => Assert.True(cell(p).Height * 10 > line, $"{p.TypeId} at {p.Position} stands below the high-water line"));

        // Without the line (older callers) the same kinds also stand lower: the line is what keeps them out of the wet strip.
        var beach = map.BiomeIds.ToList().IndexOf("beach_sea");
        Assert.Contains(plants, p => dryOnly.Contains(p.TypeId) && cell(p).Biome == beach);
        Assert.Contains(Decor.Plan(data.Decor, island, 1.0), p => dryOnly.Contains(p.TypeId) && cell(p).Height * 10 <= line);
    }
}
