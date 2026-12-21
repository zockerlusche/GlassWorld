using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Map;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1503 (F5291 = A, GWTL #53330): the beach reaches above the high-water line - a dry strip no tide covers - and land things
/// of the beach (rules with above_high_water: palms, flint, sand) stand only above that line; shells, driftwood and seaweed stay
/// in the swash zone. The line comes from the data (mean sea level plus the highest tide), never from a number in the code.
/// </summary>
public sealed class DryBeachTests
{
    private const string Preset = "start_island";
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(Path.Combine(TestData.Root, "content")));

    [Theory]
    [InlineData(7UL)]
    [InlineData(11UL)]
    [InlineData(42UL)]
    public void LandThingsOfTheBeachStandAboveTheHighWaterLineAndTheBeachHasADryStrip(ulong seed)
    {
        var content = Content.Value;
        var preset = content.WorldGen.Presets[Preset];
        var line = WorldGenerator.HighWaterLineTenths(preset);
        Assert.Equal((preset.Terrain.SeaLevel * 10) + new Tides(preset.Tides).HighestLevelTenths, line);

        var island = WorldGenerator.Generate(content.WorldGen, content.Objects, Preset, seed);
        var map = island.Map;
        bool Above(int x, int z) => map.Cell(x, z).Height * 10 > line;
        var landOnly = content.WorldGen.Spawns.Spawns.Where(r => r.AboveHighWater == true).Select(r => r.ObjectType).ToHashSet(StringComparer.Ordinal);
        var alsoBelow = content.WorldGen.Spawns.Spawns.Where(r => r.AboveHighWater != true).Select(r => r.ObjectType).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("palm_tree", landOnly);
        Assert.DoesNotContain("shell", landOnly);
        Assert.DoesNotContain("driftwood", landOnly);

        var beach = map.BiomeIds.ToList().IndexOf("beach_sea");
        var palms = island.Objects.Where(o => o.TypeId == "palm_tree").ToList();
        Assert.NotEmpty(palms);
        Assert.All(island.Objects.Where(o => landOnly.Contains(o.TypeId) && !alsoBelow.Contains(o.TypeId) && map.Cell(o.X, o.Z).Biome == beach),
            o => Assert.True(Above(o.X, o.Z), $"{o.TypeId} at {o.X},{o.Z} stands below the high-water line"));

        // A dry strip: beach cells above the line, and the swash zone below it keeps its shells and driftwood.
        var dryBeach = 0;
        for (var z = 0; z < map.DepthCells; z++)
        {
            for (var x = 0; x < map.WidthCells; x++)
            {
                if (map.Cell(x, z) is { Water: WaterKind.None } c && c.Biome == beach && Above(x, z))
                {
                    dryBeach++;
                }
            }
        }

        Assert.True(dryBeach > 0, "the beach has no strip above the high-water line");
        Assert.Contains(island.Objects, o => o.TypeId is "shell" or "driftwood" && map.Cell(o.X, o.Z).Biome == beach && !Above(o.X, o.Z));

        // The starts stay on dry ground above the highest tide (version 5 rule, unchanged).
        Assert.All(island.Starts, s => Assert.True(WorldGenerator.OnDryStartGround(preset, map, s.X, s.Z), $"start at {s.X},{s.Z} is not on dry ground"));
    }

    /// <summary>
    /// GWTL #53652/#53720: the dry beach acts from generator version 6 on - an island made by version 5 (an old world code, the
    /// smoke fixture) has no beach above the high-water line and its palms stand where version 5 put them.
    /// </summary>
    [Fact]
    public void AnIslandOfVersionFiveHasTheOldBeach()
    {
        var content = Content.Value;
        var preset = content.WorldGen.Presets[Preset];
        Assert.True(preset.GeneratorVersion >= WorldGenerator.DryBeachVersion);
        var line = WorldGenerator.HighWaterLineTenths(preset);
        int DryBeach(GeneratedIsland island)
        {
            var beach = island.Map.BiomeIds.ToList().IndexOf("beach_sea");
            var count = 0;
            for (var z = 0; z < island.Map.DepthCells; z++)
            {
                for (var x = 0; x < island.Map.WidthCells; x++)
                {
                    count += island.Map.Cell(x, z) is { Water: WaterKind.None } c && c.Biome == beach && c.Height * 10 > line ? 1 : 0;
                }
            }

            return count;
        }

        var old = WorldGenerator.Generate(content.WorldGen, content.Objects, Preset, 11, generatorVersion: 5);
        var now = WorldGenerator.Generate(content.WorldGen, content.Objects, Preset, 11);
        Assert.Equal(5, old.GeneratorVersion);
        Assert.Equal(0, DryBeach(old));
        Assert.True(DryBeach(now) > 0);
        Assert.NotEqual(old.Hash(), now.Hash());
        Assert.Equal(old.Hash(), WorldGenerator.Generate(content.WorldGen, content.Objects, Preset, 11, generatorVersion: 5).Hash());
    }

    /// <summary>
    /// GW3 #53780: the decor reads the line the generator placed by - none on an island before version 6, and with the
    /// world's running tides (a tide option moves it), not the preset's as written.
    /// </summary>
    [Fact]
    public void TheDrawnLineIsTheGeneratorsLineOfThatIsland()
    {
        var content = Content.Value;
        var preset = content.WorldGen.Presets[Preset];
        var tides = new Tides(preset.Tides);
        var old = WorldGenerator.Generate(content.WorldGen, content.Objects, Preset, 11, generatorVersion: 5);
        var now = WorldGenerator.Generate(content.WorldGen, content.Objects, Preset, 11);
        Assert.Null(WorldGenerator.DryBeachLineTenths(old, preset, tides));
        Assert.Equal(WorldGenerator.HighWaterLineTenths(preset), WorldGenerator.DryBeachLineTenths(now, preset, tides));

        var strong = System.Text.Json.JsonSerializer.Deserialize<GlassWorld.Contracts.WorldPresetTides>(System.Text.Json.JsonSerializer.Serialize(preset.Tides))!;
        strong.Amplitude *= 2;
        Assert.True(WorldGenerator.DryBeachLineTenths(now, preset, new Tides(strong)) > WorldGenerator.DryBeachLineTenths(now, preset, tides));
    }
}
