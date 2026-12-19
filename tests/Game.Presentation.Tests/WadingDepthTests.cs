using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Map;

namespace GlassWorld.Presentation.Tests;

/// <summary>
/// A3124 (finding D4498: an idle inhabitant stood hip-deep in a lake): where the core lets someone wade (water no deeper
/// than water.shallow_max_depth), the drawn water is as deep as the core's, measured from the drawn bed the figure
/// stands on (TerrainMesher.GroundHeight) up to the drawn surface (bed of the cell plus its water).
/// </summary>
public sealed class WadingDepthTests(ITestOutputHelper output)
{
    private static readonly string Content = Path.Combine(TestPaths.Root, "content");
    private static readonly Lazy<ContentSet> Set = new(() => ContentSet.Load(Content));

    private static T Read<T>(params string[] path)
        where T : class => ContractSerializer.Deserialize<T>(File.ReadAllText(Path.Combine([Content, .. path])));

    [Theory]
    [InlineData(7UL)]
    [InlineData(42UL)]
    [InlineData(2026UL)]
    public void WhereTheCoreLetsSomeoneWadeTheDrawnWaterIsAsDeepAsTheCores(ulong seed)
    {
        var preset = Set.Value.WorldGen.Presets["start_island"];
        var island = WorldGenerator.Generate(Set.Value.WorldGen, Set.Value.Objects, "start_island", seed);
        var map = island.Map;
        var look = TerrainLook.From(Read<LookTerrain>("look", "terrain.json"), Read<LookPalette>("look", "palette.json"), map, preset);
        var diffs = new List<(double Diff, int X, int Z, WaterKind Water, int Depth, double Drawn)>();
        for (var z = 0; z < map.DepthCells; z++)
        {
            for (var x = 0; x < map.WidthCells; x++)
            {
                var cell = map.Cell(x, z);
                if (cell.Water == WaterKind.None || cell.WaterDepth > preset.Water.ShallowMaxDepth || cell.WalkCost == MapCell.Blocked)
                {
                    continue;
                }

                var bed = TerrainMesher.GroundHeight(map, look, (x + 0.5) * look.CellM, (z + 0.5) * look.CellM);
                var drawn = ((cell.Height + cell.WaterDepth) * look.UnitM) - bed;
                var core = cell.WaterDepth * look.UnitM;
                diffs.Add((drawn - core, x, z, cell.Water, cell.WaterDepth, drawn));
            }
        }

        var sorted = diffs.OrderBy(d => d.Diff).ToList();
        double At(double share) => sorted[(int)Math.Min(sorted.Count - 1, share * sorted.Count)].Diff;
        output.WriteLine(FormattableString.Invariant($"seed {seed}: {sorted.Count} wading cells, unit {look.UnitM} m, shallow max {preset.Water.ShallowMaxDepth} units; drawn - core: min {At(0):0.00} p05 {At(0.05):0.00} median {At(0.5):0.00} p95 {At(0.95):0.00} max {At(1):0.00} m"));
        foreach (var worst in sorted.Take(3).Concat(sorted.TakeLast(3)))
        {
            output.WriteLine(FormattableString.Invariant($"  ({worst.X},{worst.Z}) {worst.Water} depth {worst.Depth} drawn {worst.Drawn:0.00} m diff {worst.Diff:0.00} m"));
        }

        // L10808: seeds 7, 42, 2026 - p05 -0.15, median 0.00, p95 +0.05, max +0.20 m. Never drawn noticeably deeper than the
        // core lets anyone wade; the shallower outliers (down to -0.6 m) are stream beds of depth 1-2 drawn as troughs.
        Assert.NotEmpty(sorted);
        Assert.InRange(At(0.5), -0.05, 0.05);
        Assert.InRange(At(0.05), -0.2, 0.2);
        Assert.InRange(At(0.95), -0.2, 0.2);
        Assert.True(At(1) <= 0.25, FormattableString.Invariant($"drawn up to {At(1):0.00} m deeper than the core's water"));
    }
}
