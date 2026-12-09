using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Map;

namespace GlassWorld.Presentation.Tests;

public sealed class IslandPreviewTests
{
    private static readonly string Content = Path.Combine(TestPaths.Root, "content");
    private static readonly Lazy<ContentSet> Set = new(() => ContentSet.Load(Content));

    private static T Read<T>(params string[] path)
        where T : class => ContractSerializer.Deserialize<T>(File.ReadAllText(Path.Combine([Content, .. path])));

    private static (GeneratedIsland Island, TerrainLook Look, PreviewLook Preview) Island(ulong seed)
    {
        var island = WorldGenerator.Generate(Set.Value.WorldGen, Set.Value.Objects, "start_island", seed);
        var terrain = Read<LookTerrain>("look", "terrain.json");
        var look = TerrainLook.From(terrain, Read<LookPalette>("look", "palette.json"), island.Map, Set.Value.WorldGen.Presets["start_island"]);
        return (island, look, PreviewLook.From(terrain));
    }

    private static float Luma((byte R, byte G, byte B) c) => (0.299f * c.R) + (0.587f * c.G) + (0.114f * c.B);

    [Fact]
    public void ThePreviewIsSmallFixedAndTheSameForTheSameIsland()
    {
        // A1769 (B2805): the picture's longest side comes from the data; the same island gives the same picture.
        var (island, look, preview) = Island(42);
        var a = IslandPreview.Draw(island.Map, look, preview);
        var b = IslandPreview.Draw(island.Map, look, preview);
        Assert.True(Math.Max(a.Width, a.Height) <= preview.MaxSidePx);
        Assert.True(Math.Max(a.Width, a.Height) >= preview.MaxSidePx / 2);
        Assert.Equal(a.Width * a.Height * 3, a.Rgb.Length);
        Assert.Equal(a.Rgb, b.Rgb);
    }

    [Fact]
    public void SeaAndLandDifferInBrightnessNotOnlyInHue()
    {
        // Marcel is colour-blind: the open sea at the corner and the land at the start places must differ in brightness.
        var (island, look, preview) = Island(7);
        var image = IslandPreview.Draw(island.Map, look, preview);
        var step = (double)island.Map.WidthCells / image.Width;
        var sea = Luma(image.At(0, 0));
        Assert.Equal(WaterKind.Salt, island.Map.Cell(0, 0).Water);
        foreach (var start in island.Starts)
        {
            var land = Luma(image.At((int)(start.X / step), (int)(start.Z / step)));
            Assert.True(Math.Abs(land - sea) >= 30, $"sea {sea} vs land {land} at {start.X},{start.Z}");
        }
    }

    [Fact]
    public void ThePreviewGeneratesTheIslandTheStartWouldAndKnowsWhenItStillFits()
    {
        // A1771 (B2805): same generator, seed and specification - the same island, and it fits that choice; climate and
        // favour do not change it, another seed, size, resources or pair count do.
        var maker = new NewWorldPreview(Set.Value.WorldGen, Set.Value.Objects, "start_island", Read<LookTerrain>("look", "terrain.json"), Read<LookPalette>("look", "palette.json"));
        var spec = new Simulation.State.WorldSpec("small", null, "temperate", 50, "rich", 1.5, 3);
        var (island, image) = maker.Make(5, spec);
        Assert.Equal(WorldGenerator.Generate(Set.Value.WorldGen, Set.Value.Objects, "start_island", 5, null, 1.5, 3).Hash(), island.Island.Hash());
        Assert.True(image.Width > 0);
        Assert.True(island.Fits(5, "start_island", null, 1.5, 3));
        Assert.False(island.Fits(6, "start_island", null, 1.5, 3));
        Assert.False(island.Fits(5, "start_island", 256, 1.5, 3));
        Assert.False(island.Fits(5, "start_island", null, 0.6, 3));
        Assert.False(island.Fits(5, "start_island", null, 1.5, 2));
    }

    [Fact]
    public async Task OnlyTheLatestRunCounts()
    {
        // A slider moved again while the generator ran: the older island is stale and not shown.
        var latest = new LatestOnly<int>();
        using var gate = new ManualResetEventSlim();
        var first = latest.RunAsync(() =>
        {
            gate.Wait(TimeSpan.FromSeconds(10));
            return 1;
        });
        var second = latest.RunAsync(() => 2);
        gate.Set();
        Assert.False((await first).Latest);
        Assert.Equal((true, 2), await second);
    }

    [Theory]
    [InlineData(1UL)]
    [InlineData(7UL)]
    [InlineData(2026UL)]
    public void EveryLandPixelIsBrighterThanAnyWaterByTheDataContrast(ulong seed)
    {
        // A2418 (Marcel is colour-blind): not only the start places - all land, forest and swamp too, reads apart from water.
        var (island, look, preview) = Island(seed);
        Assert.True(preview.MinLandContrast > 0);
        var image = IslandPreview.Draw(island.Map, look, preview);
        var step = Math.Max(1, (int)Math.Ceiling(Math.Max(island.Map.WidthCells, island.Map.DepthCells) / (double)preview.MaxSidePx));
        float brightestWater = 0, darkestLand = 255;
        for (var y = 0; y < image.Height; y++)
        {
            for (var x = 0; x < image.Width; x++)
            {
                var cell = island.Map.Cell(Math.Min(island.Map.WidthCells - 1, (x * step) + (step / 2)), Math.Min(island.Map.DepthCells - 1, (y * step) + (step / 2)));
                var luma = Luma(image.At(x, y));
                if (cell.Water == WaterKind.None)
                {
                    darkestLand = Math.Min(darkestLand, luma);
                }
                else
                {
                    brightestWater = Math.Max(brightestWater, luma);
                }
            }
        }

        Assert.True(darkestLand - brightestWater >= preview.MinLandContrast - 1, $"darkest land {darkestLand} vs brightest water {brightestWater}");
    }

    [Fact]
    public void ALiftKeepsTheHueAndLeavesBrightColoursAlone()
    {
        var forest = new Rgb(0x5f / 255f, 0x9a / 255f, 0x52 / 255f);
        var lifted = IslandPreview.AtLeast(forest, 150);
        Assert.True(IslandPreview.Luma(lifted) >= 149.9f);
        Assert.True(lifted.G > lifted.R && lifted.G > lifted.B, "still green");
        Assert.Equal(forest, IslandPreview.AtLeast(forest, 50));
        Assert.Equal(forest, IslandPreview.AtLeast(forest, 0));
        Assert.True(IslandPreview.Luma(IslandPreview.AtLeast(new Rgb(0, 1, 0), 200)) >= 199.9f, "a full channel mixes towards white");
    }
}
