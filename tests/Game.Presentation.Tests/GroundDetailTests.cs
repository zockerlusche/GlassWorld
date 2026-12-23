using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Map;

namespace GlassWorld.Presentation.Tests;

/// <summary>
/// A1544 (B2640 point 1, GWTL #53433): ground detail per biome - patches of other colours on the ground (moss, dry grass, bare earth,
/// wet sand), pebbles, fallen leaves in the forest, flowers in islands; no land of one flat colour. Presentation only.
/// </summary>
public sealed class GroundDetailTests
{
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(Path.Combine(TestPaths.Root, "content")));

    private static T Read<T>(params string[] path)
        where T : class => ContractSerializer.Deserialize<T>(File.ReadAllText(Path.Combine([TestPaths.Root, "content", .. path])));

    private static (GeneratedIsland Island, TerrainLook Look) Island(ulong seed)
    {
        var island = WorldGenerator.Generate(Content.Value.WorldGen, Content.Value.Objects, "start_island", seed);
        var look = TerrainLook.From(Read<LookTerrain>("look", "terrain.json"), Read<LookPalette>("look", "palette.json"), island.Map, Content.Value.WorldGen.Presets["start_island"]);
        return (island, look);
    }

    [Fact]
    public void EveryLandBiomeHasGroundPatchesOfKnownColours()
    {
        var terrain = Read<LookTerrain>("look", "terrain.json");
        var colors = Read<LookPalette>("look", "palette.json").Colors.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var patched = terrain.GroundPatches!.ToDictionary(g => g.Biome, StringComparer.Ordinal);
        foreach (var biome in terrain.BiomeColors.Select(b => b.Biome))
        {
            Assert.True(patched.TryGetValue(biome, out var entry), $"biome {biome} has no ground patches");
            Assert.All(entry!.Patches, p => Assert.Contains(p.Color, colors));
            Assert.All(entry.Patches, p => Assert.NotEqual(terrain.BiomeColors.Single(b => b.Biome == biome).Color, p.Color));
        }
    }

    [Theory]
    [InlineData(7UL)]
    [InlineData(42UL)]
    public void NoLandOfABiomeIsOneFlatColour(ulong seed)
    {
        // The measure of B2640 (1): within every biome with enough land, a good part of the corners leans to a patch colour, and the
        // patches are patches - most of the land keeps the biome's own colour.
        var (island, look) = Island(seed);
        var map = island.Map;
        var counts = new Dictionary<int, (int All, int Patched)>();
        for (var z = 0; z < map.DepthCells; z++)
        {
            for (var x = 0; x < map.WidthCells; x++)
            {
                var cell = map.Cell(x, z);
                if (cell.Water != WaterKind.None)
                {
                    continue;
                }

                var basis = look.BiomeColors[cell.Biome];
                var shown = look.Patched(basis, cell.Biome, x, z);
                var differs = Math.Abs(shown.R - basis.R) + Math.Abs(shown.G - basis.G) + Math.Abs(shown.B - basis.B) > 0.02f;
                var (all, patched) = counts.GetValueOrDefault(cell.Biome);
                counts[cell.Biome] = (all + 1, patched + (differs ? 1 : 0));
            }
        }

        foreach (var (biome, (all, patched)) in counts.Where(c => c.Value.All >= 400))
        {
            var share = patched / (double)all;
            Assert.True(share is >= 0.08 and <= 0.7, $"seed {seed}, {map.BiomeIds[biome]}: {share:P0} of {all} land cells show a patch");
        }
    }

    [Fact]
    public void APatchFadesAtItsEdgeAndNeverLeansFurtherThanItsStrength()
    {
        var patch = new GroundPatch(new Rgb(1, 0, 0), 0.3f, 5, 0.5f, 7);
        var weights = Enumerable.Range(0, 4000).Select(i => patch.Weight(i % 80 * 0.37, i / 80 * 0.41)).ToList();
        Assert.All(weights, w => Assert.InRange(w, 0f, 0.5f));
        Assert.Contains(weights, w => w is > 0.05f and < 0.45f); // soft edges, no hard line
        Assert.Contains(weights, w => w == 0);
        Assert.Equal(0f, new GroundPatch(new Rgb(1, 0, 0), 0, 5, 0.5f, 7).Weight(3, 4));
        Assert.Equal(patch.Weight(12.5, 7.25), patch.Weight(12.5, 7.25)); // deterministic
    }

    [Fact]
    public void FarDetailLevelsDrawThePatchesWeakerOrNotAtAll()
    {
        // A patch of a few cells is no detail a merged block can carry: each level draws them with its own share (data), so far
        // blocks still merge; a palette change keeps the share.
        var (island, look) = Island(7);
        var levels = TerrainLevel.From(Read<LookTerrain>("look", "terrain.json").Detail, island.Map, look);
        Assert.Equal(1f, levels[0].Look.PatchShare);
        Assert.Equal(0f, levels[^1].Look.PatchShare);
        Assert.Equal(levels[1].Look.PatchShare, levels[1].Recolored(look).Look.PatchShare);

        // The beach has one kind of patch: half the share leans half as far.
        var beach = island.Map.BiomeIds.ToList().IndexOf("beach_sea");
        var basis = look.BiomeColors[beach];
        var none = look with { PatchShare = 0f };
        var half = look with { PatchShare = 0.5f };
        var leaned = 0;
        for (var x = 0; x < 400; x++)
        {
            var full = look.Patched(basis, beach, x * 0.37, 5.3);
            Assert.Equal(basis, none.Patched(basis, beach, x * 0.37, 5.3));
            var mid = half.Patched(basis, beach, x * 0.37, 5.3);
            Assert.InRange((2 * (mid.R - basis.R)) - (full.R - basis.R), -1e-4f, 1e-4f);
            leaned += full == basis ? 0 : 1;
        }

        Assert.True(leaned > 0, "the beach has patches at all");
    }

    [Theory]
    [InlineData(7UL)]
    [InlineData(1UL)]
    [InlineData(42UL)]
    public void ThePatchesCostTheFarTerrainAtMostTwoPercentMoreTriangles(ulong seed)
    {
        // GWTL #55033 (L11883: the day p95 cost sat only in the far view): a patch is a colour on the ground, no shape - a
        // merged block of a far level must stay merged with its patches. Per level the ground triangles of the whole island
        // with the level's patches against the same level without them. The season only moves the tint shares in the
        // shader (SeasonSlots), the mesh is the same in every season, so the count holds for day and winter alike.
        var (island, look) = Island(seed);
        var levels = TerrainLevel.From(Read<LookTerrain>("look", "terrain.json").Detail, island.Map, look);
        var map = island.Map;
        var chunks = Enumerable.Range(0, map.ChunksZ).SelectMany(z => Enumerable.Range(0, map.ChunksX).Select(x => (X: x, Z: z))).ToList();
        // GWTL #55286: every level in one table (with, without, percent, absolute), the check after all of them; with
        // GLASSWORLD_TRIANGLE_REPORT set the table is also appended to that file.
        var rows = new List<(string Line, bool Ok)>();
        foreach (var level in levels)
        {
            var plain = level with { Look = level.Look with { PatchShare = 0f } };
            var with = chunks.Sum(c => TerrainMesher.Ground(level, c.X, c.Z).TriangleCount);
            var without = chunks.Sum(c => TerrainMesher.Ground(plain, c.X, c.Z).TriangleCount);
            rows.Add(($"| {seed} | {level.CellStep} | {level.Look.PatchShare:P0} | {with} | {without} | {(with - without) * 100.0 / without:+0.0;-0.0;0.0} % | {with - without:+0;-0;0} |", with <= without * 1.02));
        }

        var table = string.Join(Environment.NewLine, ["| seed | step | patches | with | without | percent | absolute |", .. rows.Select(r => r.Line)]);
        TestContext.Current.TestOutputHelper?.WriteLine(table);
        if (Environment.GetEnvironmentVariable("GLASSWORLD_TRIANGLE_REPORT") is { Length: > 0 } report)
        {
            File.AppendAllText(report, table + Environment.NewLine);
        }

        Assert.True(rows.All(r => r.Ok), $"the patches cost a level more than 2 % triangles:{Environment.NewLine}{table}");
    }

    [Fact]
    public void APatchColourWithASeasonChangesWithTheSeason()
    {
        // The forest's dark patches lean to foliage_dark, its bare ones to ground; a patch keeps the seasonal shares of its colours.
        var (island, look) = Island(7);
        var forest = island.Map.BiomeIds.ToList().IndexOf("forest");
        var basis = look.BiomeColors[forest];
        Assert.True(basis.Tint.Sum > 0, "the forest floor changes with the season");

        // GWTL #55388: where a patch lies, every seasonal share is blended exactly like the colour - the floor's share gives way
        // to the patch colour's own shares by the patch weight (foliage_dark and ground have none, so the floor turns less there).
        var patches = look.Patches[forest];
        var leaning = 0;
        for (var x = 0; x < 400; x++)
        {
            var (gx, gz) = (x * 0.7, 3.1 + (x * 0.37));
            var shown = look.Patched(basis, forest, gx, gz);
            var expected = new float[8];
            for (var slot = 0; slot < 8; slot++)
            {
                expected[slot] = basis.Tint[slot];
            }

            foreach (var patch in patches)
            {
                var w = patch.Weight(gx, gz) * look.PatchShare;
                for (var slot = 0; slot < 8; slot++)
                {
                    expected[slot] = (expected[slot] * (1 - w)) + (patch.Color.Tint[slot] * w);
                }
            }

            for (var slot = 0; slot < 8; slot++)
            {
                Assert.True(Math.Abs(shown.Tint[slot] - expected[slot]) < 1e-5f, $"({gx:0.0}, {gz:0.0}) slot {slot}: share {shown.Tint[slot]:0.0000}, blended {expected[slot]:0.0000}");
            }

            if (Math.Abs(shown.Tint.Sum - basis.Tint.Sum) > 0.01f)
            {
                leaning++;
                Assert.NotEqual(basis with { Tint = default }, shown with { Tint = default });
            }
        }

        Assert.True(leaning >= 20, $"only {leaning} of 400 points lie in a patch whose seasonal share differs from the floor's");
    }

    [Theory]
    [InlineData(1UL)]
    [InlineData(7UL)]
    public void PebblesLieOnBeachRockAndFieldLeavesOnlyInTheForestAndFlowersGrowInIslands(ulong seed)
    {
        var data = Read<LookObjects>("look", "objects.json");
        var island = WorldGenerator.Generate(Content.Value.WorldGen, Content.Value.Objects, "start_island", seed);
        var objects = island.Objects.Select((o, i) => new Simulation.Objects.WorldObject($"o{i}", o.TypeId, new Simulation.Objects.Position(o.X + 0.5, o.Z + 0.5))).ToList();
        var decor = Decor.Plan(data.Decor, island.Map, seed, objects, 1.0);
        string BiomeOf(Simulation.Objects.WorldObject d) => island.Map.BiomeIds[island.Map.Cell((int)Math.Floor(d.Position.X), (int)Math.Floor(d.Position.Z)).Biome];

        var leaves = decor.Where(d => d.TypeId == "decor_leaves").ToList();
        var pebbles = decor.Where(d => d.TypeId == "decor_pebbles").ToList();
        Assert.NotEmpty(leaves);
        Assert.NotEmpty(pebbles);
        Assert.All(leaves, d => Assert.Equal("forest", BiomeOf(d)));
        Assert.All(pebbles, d => Assert.True(BiomeOf(d) is "beach_sea" or "rocks_hills" or "field", BiomeOf(d)));

        // Islands: a flower has, on average, more flowers of its kind within 1.5 m than the meadow's mean density would give.
        var flowers = decor.Where(d => d.TypeId == "decor_flower").ToList();
        Assert.True(flowers.Count > 50, $"only {flowers.Count} flowers");
        var near = flowers.Average(f => flowers.Count(o => o != f && Math.Abs(o.Position.X - f.Position.X) < 1.5 && Math.Abs(o.Position.Z - f.Position.Z) < 1.5));
        Assert.True(near >= 3, $"seed {seed}: a flower has {near:0.0} others near it - scattered, not in islands");
    }

    [Fact]
    public void PebblesAndLeavesAreDrawnLikeGrassWithTheQualityLevel()
    {
        // In the grass plan (instanced, thinned with the distance and the quality level), not as single objects.
        var nature = Read<LookNature>("look", "nature.json");
        Assert.Contains("decor_pebbles", nature.Grass.Types);
        Assert.Contains("decor_leaves", nature.Grass.Types);
        var leaves = Read<LookObjects>("look", "objects.json").Visuals.Single(v => v.Id == "decor_leaves");
        Assert.Equal(ObjectLookShape.Litter, leaves.Shape);
    }

    [Fact]
    public void LeavesAndPebblesDrawNoOutlineAndGoUnderAClosedSnowCover()
    {
        // GWTL #56304/#56307: the new small pieces (fallen leaves, pebbles) carry no ink outline (each would be drawn twice), the
        // plants main already had keep theirs; leaves and pebbles sink under a closed cover (snowfall), not under the thin winter cover.
        var data = Read<LookObjects>("look", "objects.json");
        var palette = Read<LookPalette>("look", "palette.json").Colors.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var looks = new ObjectLooks(data, palette);
        Assert.False(looks.For("decor_leaves").OutlinedFrom(0));
        Assert.False(looks.For("decor_pebbles").OutlinedFrom(0));
        Assert.True(looks.For("decor_grass").OutlinedFrom(0));
        Assert.True(looks.For("decor_flower").OutlinedFrom(500));
        var winter = Read<LookPalette>("look", "palette.json").Seasons.Single(s => s.Season == "winter").SnowCover;
        string[] sinking = ["decor_leaves", "decor_pebbles"];
        foreach (var type in sinking)
        {
            var snow = Assert.NotNull(looks.For(type).SnowHides);
            Assert.True(snow.From > winter && snow.Gone < 0.9, $"{type}: {snow}");
        }

        Assert.Null(looks.For("decor_grass").SnowHides);
    }

    [Fact]
    public void ASnowValueAloneIsRefused()
    {
        var data = Read<LookObjects>("look", "objects.json");
        data.Visuals.Single(v => v.Id == "decor_leaves").SnowGonePermille = null;
        var palette = Read<LookPalette>("look", "palette.json").Colors.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        Assert.Throws<InvalidDataException>(() => new ObjectLooks(data, palette));
    }
}
