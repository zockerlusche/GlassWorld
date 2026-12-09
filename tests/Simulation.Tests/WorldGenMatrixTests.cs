using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Map;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1833 (B2808, the generator always builds): every combination of the new-world controls gives an island that passes,
/// with its start places. The seeds are ones that failed before the start supply could place springs (medium, 4 pairs).
/// A1773: so does every option of the further 'Erweitert' controls, and each acts as it is named.
/// </summary>
public sealed class WorldGenMatrixTests
{
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(Path.Combine(TestData.Root, "content")));

    public static TheoryData<int?, double, int, ulong> Combinations()
    {
        var data = new TheoryData<int?, double, int, ulong>();
        // The seeds that failed before springs could be placed (medium, 4 pairs), and the small island once each.
        foreach (var factor in new[] { 0.6, 1.5 })
        {
            foreach (var seed in new ulong[] { 4, 5, 7 })
            {
                data.Add(256, factor, 4, seed);
            }

            data.Add(null, factor, 4, 1);
            data.Add(null, factor, 1, 1);
        }

        return data;
    }

    /// <summary>The B2808 matrix: every terrain x distribution x resources option of the data, on both sizes.</summary>
    public static TheoryData<int?, double, double, double, ulong> TerrainCombinations()
    {
        var options = Contracts.Validation.ContractSerializer.Deserialize<Contracts.WorldOptions>(
            File.ReadAllText(Path.Combine(TestData.Root, "content", "player", "world_options.json")));
        var data = new TheoryData<int?, double, double, double, ulong>();
        foreach (var grid in new int?[] { null, 256 })
        {
            foreach (var terrain in options.Terrains!)
            {
                foreach (var distribution in options.Distributions!.Where(d => d.Id != "normal"))
                {
                    foreach (var resources in options.Resources!.Where(r => r.Id != "normal"))
                    {
                        data.Add(grid, terrain.HeightFactor, distribution.ClusterFactor, resources.Factor, grid is null ? 1UL : 2UL);
                    }
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(TerrainCombinations))]
    public void EveryTerrainDistributionAndResourceChoiceBuilds(int? grid, double terrain, double cluster, double resources, ulong seed)
    {
        // A1833 (B2808): the generator always builds - flat, hilly or mountainous, scattered or clustered, sparse or rich.
        var island = WorldGenerator.Generate(Content.Value.WorldGen, Content.Value.Objects, "start_island", seed, grid, resources, 2, terrain, cluster);
        Assert.True(island.Passed, string.Join(", ", island.Check.Where(c => !c.Passed && !c.ReportOnly).Select(c => $"{c.Id} {c.Reachable}/{c.Min}")));
        Assert.Equal(4, island.Starts.Count);
    }

    private static Contracts.WorldOptions Options() => Contracts.Validation.ContractSerializer.Deserialize<Contracts.WorldOptions>(
        File.ReadAllText(Path.Combine(TestData.Root, "content", "player", "world_options.json")));

    /// <summary>A1773: every option of every further 'Erweitert' control of the data (one seed each, both sizes for the extremes).</summary>
    public static TheoryData<string, string, int?> ExtendedOptions()
    {
        var data = new TheoryData<string, string, int?>();
        foreach (var control in Options().Extended!)
        {
            foreach (var option in control.Options.Where(o => o.Id != control.Default))
            {
                data.Add(control.Id, option.Id, null);
                data.Add(control.Id, option.Id, 256);
            }
        }

        return data;
    }

    private static WorldTweaks TweaksOf(string control, string option) =>
        WorldTweaks.Of([Options().Extended!.Single(c => c.Id == control).Options.Single(o => o.Id == option)]);

    private static GeneratedIsland Island(WorldTweaks tweaks, ulong seed = 1, int? grid = null) =>
        WorldGenerator.Generate(Content.Value.WorldGen, Content.Value.Objects, "start_island", seed, grid, tweaks: tweaks);

    [Theory]
    [MemberData(nameof(ExtendedOptions))]
    public void EveryFurtherControlOptionBuilds(string control, string option, int? grid)
    {
        // A1773 (B2808): the generator always builds - few or many springs, less or more water, meadow or forest, ...
        var island = Island(TweaksOf(control, option), 1, grid);
        Assert.True(island.Passed, $"{control}={option}: " + string.Join(", ", island.Check.Where(c => !c.Passed && !c.ReportOnly).Select(c => $"{c.Id} {c.Reachable}/{c.Min}")));
        Assert.Equal(4, island.Starts.Count);
    }

    [Fact]
    public void NoFurtherControlChangesNothingAndTheDefaultsAreNone()
    {
        // A world without the controls (every save from before) is generated as before; the defaults set nothing.
        Assert.Equal(Island(WorldTweaks.None).Hash(), WorldGenerator.Generate(Content.Value.WorldGen, Content.Value.Objects, "start_island", 1).Hash());
        var defaults = Options().Extended!.Select(c => c.Options.Single(o => o.Id == c.Default));
        Assert.True(WorldTweaks.Of(defaults).IsNone);
    }

    [Fact]
    public void TheOptionsActAsTheyAreNamed()
    {
        var preset = Content.Value.WorldGen.Presets["start_island"];
        Share(Island(WorldTweaks.None), out var forest, out var wet);
        Share(Island(TweaksOf("vegetation", "forest")), out var moreForest, out _);
        Share(Island(TweaksOf("vegetation", "meadow")), out var lessForest, out _);
        Share(Island(TweaksOf("waters", "more")), out _, out var moreWet);
        Share(Island(TweaksOf("waters", "less")), out _, out var lessWet);
        Assert.True(moreForest > forest && forest > lessForest, $"forest {lessForest} < {forest} < {moreForest}");
        Assert.True(moreWet > wet && wet > lessWet, $"lakes and swamp {lessWet} < {wet} < {moreWet}");

        Assert.Empty(Island(TweaksOf("neighbours", "none")).Neighbours);
        Assert.Equal(4, Island(TweaksOf("neighbours", "more")).Neighbours.Count);
        Assert.Equal(0, TweaksOf("tides", "none").Apply(preset).Tides.Amplitude);
        Assert.True(TweaksOf("tides", "strong").Apply(preset).Tides.Amplitude > preset.Tides.Amplitude);
        Assert.True(TweaksOf("springs", "many").Apply(preset).Water.Springs.MaxCount > preset.Water.Springs.MaxCount);
        Assert.True(TweaksOf("springs", "few").Apply(preset).Water.Springs.MaxCount < preset.Water.Springs.MaxCount);
        Assert.Equal(preset.Water.Springs.MaxCount, Content.Value.WorldGen.Presets["start_island"].Water.Springs.MaxCount); // the content stays as written
    }

    [Fact]
    public void ALoadedWorldKeepsItsTides()
    {
        // The tides act on the running world: a world without tides keeps none after loading (from its specification).
        var content = Path.Combine(TestData.Root, "content");
        var calm = TweaksOf("tides", "none");
        var spec = new State.WorldSpec(Extended: new Dictionary<string, string> { ["tides"] = "none" }, Tweaks: calm);
        var host = SimulationHost.CreateGeneratedWorld(content, 1, new Decisions.MockDecisionPort(), "de", "start_island", options: new SimulationHostOptions { Tweaks = calm, Spec = spec });
        Assert.False(host.Map!.Tides!.Active);

        var settings = Contracts.Validation.ContractSerializer.Deserialize<Contracts.DeciderSettings>(File.ReadAllText(Path.Combine(content, "decider", "settings.json")));
        var loaded = State.StateCodec.Restore(new State.SimulationHostFactory(Content.Value, settings, new Decisions.MockDecisionPort(), "de"), State.StateCodec.Capture(host));
        Assert.False(loaded.Map!.Tides!.Active);
        Assert.Equal(calm, loaded.Options.Spec?.Tweaks);
        Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
    }

    [Fact]
    public void TheMoistureShiftActsOnTheBiomeTheDataName()
    {
        // A1773 part 2 (review GWTL #634): the option names its biome; no biome id stands in the code.
        var biomes = Content.Value.WorldGen.Biomes;
        var forest = biomes.Rules.First(r => r.Biome == "forest");
        var shifted = new WorldTweaks(MoistureShifts: new Dictionary<string, int> { ["forest"] = 50 }).Apply(biomes);
        Assert.Equal(forest.MinMoisturePermille + 50, shifted.Rules.First(r => r.Biome == "forest").MinMoisturePermille);
        Assert.Equal(biomes.Rules.First(r => r.Biome == "field").MinMoisturePermille, shifted.Rules.First(r => r.Biome == "field").MinMoisturePermille);
        Assert.Equal("forest", Assert.Single(Options().Extended!.Single(c => c.Id == "vegetation").Options.First(o => o.Id == "forest").MoistureShifts!).Biome);
        Assert.Same(biomes, new WorldTweaks(MoistureShifts: new Dictionary<string, int> { ["forest"] = 0 }).Apply(biomes));
    }

    [Fact]
    public void TheAnimalsControlScalesTheStocksAndALoadedWorldKeepsIt()
    {
        // A1773 part 2: few or many animals - the stock limit per biome (and so the start stock), also after loading.
        var content = Path.Combine(TestData.Root, "content");
        WorldTweaks Of(string option) => TweaksOf("animals", option);
        SimulationHost Host(WorldTweaks tweaks) => SimulationHost.CreateGeneratedWorld(content, 1, new Decisions.MockDecisionPort(), "de", "start_island",
            options: new SimulationHostOptions { Tweaks = tweaks, Spec = new State.WorldSpec(Tweaks: tweaks) });
        long Stock(SimulationHost h) => Content.Value.Animals!.Species.Sum(s => s.Biomes.Sum(b => h.Animals!.StockOf(s.Id, b)));

        var normal = Stock(Host(WorldTweaks.None));
        var many = Host(Of("many"));
        Assert.True(Stock(Host(Of("few"))) < normal && normal < Stock(many), $"few < {normal} < many");

        var settings = Contracts.Validation.ContractSerializer.Deserialize<Contracts.DeciderSettings>(File.ReadAllText(Path.Combine(content, "decider", "settings.json")));
        many.World.Run(many.World.Calendar.TicksPerDay);
        var loaded = State.StateCodec.Restore(new State.SimulationHostFactory(Content.Value, settings, new Decisions.MockDecisionPort(), "de"), State.StateCodec.Capture(many));
        Assert.Equal(many.World.StateHash(), loaded.World.StateHash());
        Assert.Equal(Stock(many), Stock(loaded));
    }

    [Fact]
    public void EverySpawnedTypeHasExactlyOneResourceGroupAndABrokenFileIsRefused()
    {
        // A1773 part 3: the group file covers the spawn rules exactly (checked at load).
        var worldGen = Content.Value.WorldGen;
        Assert.Equal(worldGen.Spawns.Spawns.Select(s => s.ObjectType).Distinct().Order(StringComparer.Ordinal), worldGen.GroupOfType.Keys.Order(StringComparer.Ordinal));

        var problems = new List<string>();
        var broken = new Contracts.ResourceGroups { Groups = [new() { Id = "food", Types = ["apple", "bicycle"] }] };
        WorldGenContent.CheckResourceGroups(broken, worldGen.Spawns, problems);
        Assert.Contains(problems, p => p.Contains("'bicycle' is no spawned type", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("spawned type 'clay' has no resource group", StringComparison.Ordinal));
    }

    [Fact]
    public void AResourceGroupControlChangesOnlyItsGroup()
    {
        // A1773 part 3: poor or rich food changes the food on the island, not the stones.
        var groupOf = Content.Value.WorldGen.GroupOfType;
        (int Food, int Stone) Count(GeneratedIsland island) =>
            (island.Objects.Count(o => groupOf.GetValueOrDefault(o.TypeId) == "food"), island.Objects.Count(o => groupOf.GetValueOrDefault(o.TypeId) == "stone"));
        var normal = Count(Island(WorldTweaks.None));
        var poor = Count(Island(TweaksOf("res_food", "poor")));
        var rich = Count(Island(TweaksOf("res_food", "rich")));
        Assert.True(poor.Food < normal.Food && normal.Food < rich.Food, $"food {poor.Food} < {normal.Food} < {rich.Food}");
        var spawns = Content.Value.WorldGen.Spawns;
        var richSpawns = TweaksOf("res_food", "rich").Apply(spawns, groupOf);
        Assert.All(spawns.Spawns.Zip(richSpawns.Spawns).Where(p => groupOf[p.First.ObjectType] != "food"), p => Assert.Equal(p.First.Per1000Cells, p.Second.Per1000Cells));
    }

    /// <summary>Shares of the land: forest, and lakes plus swamp.</summary>
    private static void Share(GeneratedIsland island, out double forest, out double wet)
    {
        var map = island.Map;
        int land = 0, trees = 0, water = 0;
        for (var z = 0; z < map.DepthCells; z++)
        {
            for (var x = 0; x < map.WidthCells; x++)
            {
                var cell = map.Cell(x, z);
                if (cell.Water == WaterKind.Salt)
                {
                    continue;
                }

                land++;
                var biome = map.BiomeAt(x, z);
                trees += biome == "forest" ? 1 : 0;
                water += cell.Water == WaterKind.Fresh || biome == "swamp" ? 1 : 0;
            }
        }

        forest = (double)trees / land;
        wet = (double)water / land;
    }

    [Theory]
    [MemberData(nameof(Combinations))]
    public void EveryCombinationBuildsAnIslandThatPasses(int? grid, double factor, int pairs, ulong seed)
    {
        var island = WorldGenerator.Generate(Content.Value.WorldGen, Content.Value.Objects, "start_island", seed, grid, factor, pairs);
        Assert.True(island.Passed, string.Join(", ", island.Check.Where(c => !c.Passed && !c.ReportOnly).Select(c => $"{c.Id} {c.Reachable}/{c.Min}")));
        Assert.Equal(pairs * 2, island.Starts.Count);
    }
}
