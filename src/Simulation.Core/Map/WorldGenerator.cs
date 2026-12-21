using GlassWorld.Contracts;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.Random;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Map;

/// <summary>An object instance the generator places (type id from the catalogue, cell position).</summary>
public sealed record IslandObject(string TypeId, int X, int Z);

/// <summary>A start position of one inhabitant; pair members share the pair index.</summary>
public sealed record StartPosition(int Pair, int X, int Z);

/// <summary>A neighbour island behind the cloud cover with a small group (B2520; contact is B9).</summary>
public sealed record NeighbourIsland(int X, int Z, int GroupSize);

/// <summary>Result of one mandatory category of the start-island check (R7).</summary>
public sealed record MandatoryResult(string Id, int Reachable, int Total, int Min, int Max)
{
    /// <summary>Id prefix of lines that only report (such as the start supply) and do not decide whether the island passes.</summary>
    public const string ReportPrefix = "report/";

    /// <summary>Whether this line only reports (its id starts with <see cref="ReportPrefix"/>); kept in the id, so saved islands keep it.</summary>
    public bool ReportOnly => Id.StartsWith(ReportPrefix, StringComparison.Ordinal);

    /// <summary>Whether the category is satisfied: enough reachable from every start, not too many in total.</summary>
    public bool Passed => Reachable >= Min && Total <= Max;
}

/// <summary>A generated start island (B2 R2–R9, R11).</summary>
public sealed record GeneratedIsland(
    string PresetId,
    int GeneratorVersion,
    ulong Seed,
    int Attempts,
    bool Passed,
    WorldMap Map,
    IReadOnlyList<IslandObject> Objects,
    IReadOnlyList<StartPosition> Starts,
    IReadOnlyList<NeighbourIsland> Neighbours,
    IReadOnlyList<MandatoryResult> Check,
    int CliffCells)
{
    /// <summary>World hash over the generated data only (B2 acceptance 1).</summary>
    public string Hash()
    {
        using var hasher = new StateHasher();
        WriteTo(hasher);
        return hasher.Finish();
    }

    /// <summary>Writes the generated data in a fixed order.</summary>
    public void WriteTo(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        hasher.Section("worldmap").Write(PresetId).Write(GeneratorVersion).Write(Seed).Write(Attempts).Write(Passed);
        Map.WriteTo(hasher);
        hasher.Write(Objects.Count);
        foreach (var o in Objects)
        {
            hasher.Write(o.TypeId).Write(o.X).Write(o.Z);
        }

        hasher.Write(Starts.Count);
        foreach (var s in Starts)
        {
            hasher.Write(s.Pair).Write(s.X).Write(s.Z);
        }

        hasher.Write(Neighbours.Count);
        foreach (var n in Neighbours)
        {
            hasher.Write(n.X).Write(n.Z).Write(n.GroupSize);
        }
    }
}

/// <summary>
/// The world generator (B2 R2–R9): a pure function of (world seed, preset, generator version). Integer
/// arithmetic only (ADR-0002); randomness from its own deterministic streams derived from the seed and a
/// name (<c>worldgen/height</c>, <c>worldgen/water</c>, …), so no other stream is touched. Height noise
/// depends only on (seed, cell), so chunks can be generated on their own later (B9). If the mandatory
/// check fails, it retries with derived sub-seeds and reports the attempts; after the last attempt the
/// failed result is returned (never silently passed).
/// </summary>
public static partial class WorldGenerator
{
    private static readonly (int Dx, int Dz)[] Neighbours8 = [.. FlowDirections.All];
    private static readonly (int Dx, int Dz)[] Neighbours4 = [(1, 0), (0, -1), (-1, 0), (0, 1)];

    /// <summary>Generates the start island; retries with derived seeds until the check passes.</summary>
    /// <param name="content">World generation content.</param>
    /// <param name="catalog">Object catalog.</param>
    /// <param name="presetId">The world preset.</param>
    /// <param name="seed">World seed.</param>
    /// <param name="gridCells">
    /// A1768 (B2805): width and depth of the island's grid in cells, the size the player chose (content/player/world_options.json);
    /// null = the preset's grid. Everything else stays the preset's - noise, coast and rules scale with the area.
    /// </param>
    /// <exception cref="ArgumentException">Unknown preset, or a grid size that is not a multiple of the preset's chunk size.</exception>
    /// <param name="resourceFactor">A1770 (B2805 'Einfach'): factor on every spawn rule's density and upper limit (poor/normal/rich).</param>
    /// <param name="startPairs">A1770 (B2805): pairs of start places; null = the preset's.</param>
    /// <param name="terrainFactor">A1833 (B2805 'Erweitert'): factor on the height noise (flat below 1, mountainous above).</param>
    /// <param name="clusterFactor">A1833 (B2805 'Erweitert'): factor on every spawn rule's group size (scattered below 1, clustered above).</param>
    /// <param name="tweaks">A1773 (B2805 'Erweitert'): springs, lakes and swamp, forest and meadow, tides, neighbours; null = none.</param>
    /// <param name="generatorVersion">A1503: the generator version to make the island by instead of the preset's (an older one gives its old island); null = the preset's.</param>
    public static GeneratedIsland Generate(WorldGenContent content, ObjectCatalog catalog, string presetId, ulong seed, int? gridCells = null, double resourceFactor = 1.0, int? startPairs = null, double terrainFactor = 1.0, double clusterFactor = 1.0, WorldTweaks? tweaks = null, int? generatorVersion = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(catalog);
        if (!content.Presets.TryGetValue(presetId, out var preset))
        {
            throw new ArgumentException($"unknown world preset '{presetId}'", nameof(presetId));
        }

        tweaks ??= WorldTweaks.None;
        preset = Versioned(tweaks.Apply(Shaped(Paired(Sized(preset, gridCells), startPairs), terrainFactor)), generatorVersion);
        var spawns = Grouped(Rich(content.Spawns, resourceFactor), clusterFactor);
        var biomes = DryBeach(preset, tweaks.Apply(content.Biomes));

        GeneratedIsland? last = null;
        for (var attempt = 1; attempt <= preset.Start.MaxAttempts; attempt++)
        {
            var attemptSeed = attempt == 1 ? seed : Mix(seed ^ Mix((ulong)attempt));
            last = Attempt(content, biomes, spawns, catalog, preset, seed, attemptSeed, attempt);
            if (last.Passed)
            {
                return last;
            }
        }

        return last!;
    }

    /// <summary>The preset with another grid size (a copy; the content's preset stays as it is), or the preset itself.</summary>
    /// <exception cref="ArgumentException">The size is not a positive multiple of the preset's chunk size.</exception>
    public static WorldPreset Sized(WorldPreset preset, int? gridCells)
    {
        ArgumentNullException.ThrowIfNull(preset);
        if (gridCells is not { } cells || (cells == preset.Grid.WidthCells && cells == preset.Grid.DepthCells))
        {
            return preset;
        }

        if (cells <= 0 || cells % preset.Grid.ChunkCells != 0)
        {
            throw new ArgumentException($"grid size {cells} is not a multiple of the preset's chunk size {preset.Grid.ChunkCells}", nameof(gridCells));
        }

        // A deep copy of loaded content, not a message: plain System.Text.Json (ContractSerializer.Serialize in the core
        // stands for a request to the AI and goes through the switch of ADR-0009, RequestValidationTests).
        var copy = System.Text.Json.JsonSerializer.Deserialize<WorldPreset>(System.Text.Json.JsonSerializer.Serialize(preset))!;
        copy.Grid.WidthCells = cells;
        copy.Grid.DepthCells = cells;
        return copy;
    }

    /// <summary>
    /// A1833 (B2805 'Erweitert', terrain flat/hilly/mountainous): the preset with every height-noise amplitude times the
    /// factor (a copy); the sea level and the highest height stay, so a mountainous island is cut at the same top.
    /// </summary>
    public static WorldPreset Shaped(WorldPreset preset, double factor)
    {
        ArgumentNullException.ThrowIfNull(preset);
        if (Math.Abs(factor - 1.0) < 1e-9)
        {
            return preset;
        }

        var copy = System.Text.Json.JsonSerializer.Deserialize<WorldPreset>(System.Text.Json.JsonSerializer.Serialize(preset))!;
        foreach (var octave in copy.Terrain.Noise)
        {
            octave.Amplitude = (int)Math.Round(octave.Amplitude * factor);
        }

        return copy;
    }

    /// <summary>
    /// A1833 (B2805 'Erweitert', distribution scattered/clustered): every spawn rule's group size times the factor (a
    /// copy; at least one per group). The density and upper limit stay, so the same amount lies in fewer or more places.
    /// </summary>
    public static SpawnTable Grouped(SpawnTable spawns, double factor)
    {
        ArgumentNullException.ThrowIfNull(spawns);
        if (Math.Abs(factor - 1.0) < 1e-9)
        {
            return spawns;
        }

        var copy = System.Text.Json.JsonSerializer.Deserialize<SpawnTable>(System.Text.Json.JsonSerializer.Serialize(spawns))!;
        foreach (var rule in copy.Spawns)
        {
            rule.Cluster.Min = Math.Max(1, (int)Math.Round(rule.Cluster.Min * factor));
            rule.Cluster.Max = Math.Max(rule.Cluster.Min, (int)Math.Round(rule.Cluster.Max * factor));
        }

        return copy;
    }

    /// <summary>A1770: the preset with another number of start pairs (a copy), or the preset itself.</summary>
    public static WorldPreset Paired(WorldPreset preset, int? startPairs)
    {
        ArgumentNullException.ThrowIfNull(preset);
        if (startPairs is not { } pairs || pairs == preset.Start.Pairs)
        {
            return preset;
        }

        var copy = System.Text.Json.JsonSerializer.Deserialize<WorldPreset>(System.Text.Json.JsonSerializer.Serialize(preset))!;
        copy.Start.Pairs = Math.Max(1, pairs);
        return copy;
    }

    /// <summary>
    /// A1770 (B2805 'Einfach', resources poor/normal/rich): the spawn table with every rule's density and upper limit times the
    /// factor (a copy; at least one where the data has one). The start supplies and the mandatory checks stay as they are,
    /// so a poor island still gives every start what it needs (B2808).
    /// </summary>
    public static SpawnTable Rich(SpawnTable spawns, double factor)
    {
        ArgumentNullException.ThrowIfNull(spawns);
        if (Math.Abs(factor - 1.0) < 1e-9)
        {
            return spawns;
        }

        var copy = System.Text.Json.JsonSerializer.Deserialize<SpawnTable>(System.Text.Json.JsonSerializer.Serialize(spawns))!;
        foreach (var rule in copy.Spawns)
        {
            rule.Per1000Cells = rule.Per1000Cells > 0 ? Math.Max(1, (int)Math.Round(rule.Per1000Cells * factor)) : 0;
            rule.MaxTotal = rule.MaxTotal > 0 ? Math.Max(1, (int)Math.Round(rule.MaxTotal * factor)) : 0;
        }

        return copy;
    }

    private static GeneratedIsland Attempt(WorldGenContent content, BiomeTable biomes, SpawnTable spawns, ObjectCatalog catalog, WorldPreset preset, ulong seed, ulong attemptSeed, int attempt)
    {
        var grid = preset.Grid;
        int w = grid.WidthCells, d = grid.DepthCells;
        var sea = preset.Terrain.SeaLevel;
        var heights = Heights(preset, attemptSeed);
        var cliffs = Terraces(preset, heights, w, d, attemptSeed, RockHeight(biomes, preset.Caves.CliffBiome));
        Rocks(preset, heights, w, d, Stream(attemptSeed, "worldgen/rocks"));

        var water = new WaterKind[w * d];
        var depth = new int[w * d];
        var flow = new sbyte[w * d];
        Array.Fill(flow, (sbyte)-1);
        Sea(sea, heights, water, depth, w, d);

        // The groundwater table comes first: springs rise where it meets the ground (TL #19717, #19722).
        var table = GroundwaterTable(preset, heights, water, w, d, attemptSeed);
        var groundwater = new int[w * d];
        for (var i = 0; i < w * d; i++)
        {
            groundwater[i] = heights[i] - table[i];
        }

        var drainage = Hydrology(preset, heights, groundwater, water, depth, flow, w, d, attemptSeed);
        var moisture = Moisture(preset, heights, water, w, d, attemptSeed);
        Swamp(preset, heights, water, depth, moisture, w, d);

        var biomeIds = content.BiomeIds;
        var builder = new WorldMapBuilder(grid.ChunkCells, w / grid.ChunkCells, d / grid.ChunkCells, biomeIds);
        var biomeOf = new byte[w * d];
        var walk = new int[w * d];
        for (var z = 0; z < d; z++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = (z * w) + x;
                var temperature = preset.Climate.BaseTemperatureTenthC - (preset.Climate.TemperatureDropPer100Height * Math.Max(0, heights[i] - sea) / 100);
                biomeOf[i] = Biome(biomes, biomeIds, heights[i] - sea, Slope(heights, w, d, x, z), water[i], depth[i], moisture[i], temperature);
                walk[i] = WalkCost(preset, biomes, biomeIds[biomeOf[i]], heights, water, depth, w, d, x, z);
                builder.Set(x, z, new MapCell(heights[i], water[i], depth[i], flow[i], moisture[i], temperature, biomeOf[i], walk[i]));
            }
        }

        builder.Hydrology = new HydrologyLayer(w, d, drainage.Accumulation, drainage.WidthCm, drainage.Features);
        builder.Underground = Underground(preset, heights, water, moisture, table, w, d, attemptSeed);
        var map = builder.Build();
        var objects = new List<IslandObject>();
        Caves(preset, map, objects, Stream(attemptSeed, "worldgen/caves"));
        DrinkSpots(preset, map, objects, Stream(attemptSeed, "worldgen/drink"));
        // A1503: land things only above the highest tide (rules with above_high_water) - from version 6 on, older versions ignore it.
        int? highWater = preset.GeneratorVersion >= DryBeachVersion ? HighWaterLineTenths(preset) : null;
        Spawn(spawns, catalog, map, objects, Stream(attemptSeed, "worldgen/spawns"), Stream(attemptSeed, "worldgen/outcrops"), Stream(attemptSeed, "worldgen/shallows"), highWater);
        var supply = preset.Start.Supply;
        var feasible = SupplyFeasible(supply, spawns, catalog, map, objects, highWater);

        // Close to the springs first (TL #19722): the mandatory resources within the smaller radius.
        var near = supply.PreferRadiusCells is { } prefer
            ? SupplyFeasible(new StartSupply { RadiusCells = prefer, Resources = [.. supply.Resources.Where(r => r.Mandatory == true)] }, spawns, catalog, map, objects, highWater)
            : null;
        var starts = Starts(preset, map, feasible, near, content.StartSeparationCm, Stream(attemptSeed, "worldgen/start"));
        StartSupply(preset.Start.Supply, spawns, catalog, map, objects, starts, Stream(attemptSeed, "worldgen/supply"), preset.Water.DrinkSpots, highWater);
        QuietStarts(preset, catalog, spawns.Spawns.Where(r => r.GrowsOn is not null).SelectMany(r => WorldGenContent.PlantsOf(r.GrowsOn!, catalog)).ToHashSet(StringComparer.Ordinal), objects, starts, Stream(attemptSeed, "worldgen/quiet"));
        var neighbours = Neighbour(preset, w, d, Stream(attemptSeed, "worldgen/neighbours"));
        var check = Check(spawns, catalog, map, objects, starts);
        var present = new bool[biomeIds.Count];
        foreach (var b in biomeOf)
        {
            present[b] = true;
        }

        // The start supply joins the check: a mandatory resource (drink) that a start misses fails the
        // attempt, so the next derived sub-seed is tried; the others only report (TL #19553, GW3 #120).
        check.AddRange(SupplyCheck(preset.Start.Supply, catalog, map, objects, starts));
        if (StartGroundCheck(preset, map, starts) is { } dryGround)
        {
            // Dry ground above the highest tide (version 5, TL #20750): a start the tide reaches fails the attempt.
            check.Add(dryGround);
        }

        // The biomes an island must have are data (D763 Z9, TL #22107; today every biome of the table).
        var presentIds = biomeIds.Where((_, k) => present[k]).ToHashSet(StringComparer.Ordinal);
        var required = biomes.RequiredBiomes.All(presentIds.Contains);
        var passed = starts.Count == preset.Start.Pairs * 2 && check.All(c => c.Passed || c.ReportOnly) && Connected(map, starts) && required;
        objects.Sort((a, b) => (a.Z, a.X, string.CompareOrdinal(a.TypeId, b.TypeId)).CompareTo((b.Z, b.X, 0)));
        return new GeneratedIsland(preset.Id, preset.GeneratorVersion, seed, attempt, passed, map, objects, starts, neighbours, check, cliffs);
    }

    // ---------------------------------------------------------------- terrain

    private static int[] Heights(WorldPreset preset, ulong seed)
    {
        int w = preset.Grid.WidthCells, d = preset.Grid.DepthCells;
        var terrain = preset.Terrain;
        var octaves = terrain.Noise.ToList();
        var heights = new int[w * d];
        for (var z = 0; z < d; z++)
        {
            for (var x = 0; x < w; x++)
            {
                var falloff = CoastFalloff(terrain, seed, x, z);
                var raw = 0;
                for (var o = 0; o < octaves.Count; o++)
                {
                    raw += Octave(octaves[o], ValueNoise(seed, o, x, z, octaves[o].WavelengthCells));
                }

                // Distance from the centre in permille of the half size (0 centre, 1000 at the edge midpoints).
                var dx = Math.Abs((2 * x) + 1 - w) * 1000 / w;
                var dz = Math.Abs((2 * z) + 1 - d) * 1000 / d;
                var r = Isqrt((dx * dx) + (dz * dz));
                // The coast wanders by the data (D763 Z4): x * a / 500 is the old x * 2 / 5 for a = 200, same truncation.
                r += (ValueNoise(seed ^ 0xC0A57, 9, x, z, terrain.CoastWobble.WavelengthCells) - 500) * terrain.CoastWobble.AmplitudePermille / 500;
                var fall = falloff == 0 ? (r >= 1000 ? 1000 : 0) : Math.Clamp((r - (1000 - falloff)) * 1000 / falloff, 0, 1000);
                var h = (raw + terrain.SeaLevel) * (1000 - fall) / 1000;

                // The map edge is always sea, so every stream finds the sea as its outlet.
                var edge = x == 0 || z == 0 || x == w - 1 || z == d - 1;
                heights[(z * w) + x] = Math.Clamp(edge ? Math.Min(h, terrain.SeaLevel - 1) : h, 0, terrain.MaxHeight);
            }
        }

        return heights;
    }

    /// <summary>
    /// The coast falloff band at a cell (permille of the half width): the preset's, narrowed towards the
    /// steep coast's where the coast noise lies above its threshold (TL #19990: cliffs at the coast),
    /// blended over the data range so the coast changes gradually.
    /// </summary>
    private static int CoastFalloff(WorldPresetTerrain terrain, ulong seed, int x, int z)
    {
        if (terrain.CoastCliffs is not { } cliffs)
        {
            return terrain.CoastFalloffPermille;
        }

        var noise = ValueNoise(seed ^ 0xC11FF5, 10, x, z, cliffs.NoiseWavelengthCells);
        var steep = Math.Clamp((noise - cliffs.ThresholdPermille) * 1000 / cliffs.BlendPermille, 0, 1000);
        return terrain.CoastFalloffPermille + ((cliffs.FalloffPermille - terrain.CoastFalloffPermille) * steep / 1000);
    }

    /// <summary>
    /// One octave's contribution: plain 0..amplitude; signed around zero (digs hollows as well as raising
    /// hills); ridged folds the noise at its middle and squares it, so it adds sharp crests.
    /// </summary>
    private static int Octave(WorldPresetNoiseOctave octave, int noise)
    {
        if (octave.Ridged == true)
        {
            var fold = 1000 - Math.Abs((2 * noise) - 1000);
            return octave.Amplitude * (fold * fold / 1000) / 1000;
        }

        return octave.Signed == true ? octave.Amplitude * (noise - 500) / 1000 : octave.Amplitude * noise / 1000;
    }

    /// <summary>
    /// The height above sea from which the cliff biome takes ground by height alone (its rule without a
    /// slope condition); null if the table has none.
    /// </summary>
    private static int? RockHeight(BiomeTable table, string cliffBiome) =>
        table.Rules.Where(r => r.Biome == cliffBiome && r.Water == BiomeRuleWater.None && (r.MinSlope ?? 0) == 0)
            .Select(r => (int?)r.MinHeight).Min();

    /// <summary>
    /// Rock ground becomes terraces of cliff height, so the rocky hills get cliffs (R3, D576). Only where
    /// the cliff biome takes the ground by its height (TL #19722: no terrace rings on meadow hills; without
    /// such a rule, from two fifths of the height range) and where a coarse mask is high; elsewhere the
    /// hills keep smooth walkable slopes, so every terrace can be reached over a ramp. Returns cliff cells.
    /// </summary>
    private static int Terraces(WorldPreset preset, int[] heights, int w, int d, ulong seed, int? rockHeight)
    {
        var step = preset.Terrain.CliffMinDrop;
        var terraces = preset.Terrain.Terraces;
        var from = preset.Terrain.SeaLevel + (rockHeight ?? ((preset.Terrain.MaxHeight - preset.Terrain.SeaLevel) * terraces.DefaultFromSharePermille / 1000));
        var tread = new int[w * d];
        var terraced = new bool[w * d];
        for (var z = 0; z < d; z++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = (z * w) + x;
                if (heights[i] > from && ValueNoise(seed ^ 0x7E44AC, 7, x, z, terraces.MaskWavelengthCells) > terraces.MaskThresholdPermille)
                {
                    tread[i] = (heights[i] - from) % step;
                    heights[i] -= tread[i];
                    terraced[i] = true;
                }
            }
        }

        SmoothShortCliffs(heights, w, d, step, preset.Terrain.CliffMinRunCells, preset.Terrain.CliffSmoothingRounds);
        // Rock faces (version 4): the walls to keep are chosen on the terraces as they stand (a stack counts
        // with all its steps, as in version 3); then the stacks sink into one face each.
        var faces = preset.Terrain.RockFaces;
        bool[]? chosen = null;
        if (faces is not null)
        {
            chosen = preset.Terrain.RockSlopes is { } keep ? LongestWalls(heights, terraced, w, d, step, keep.WallsKept) : null;
            SinkLedges(heights, terraced, w, d, step, faces);
        }

        if (preset.Terrain.RockSlopes is { } slopes)
        {
            NaturalRock(heights, tread, terraced, w, d, step, slopes, faces, chosen, preset.Terrain.SeaLevel);
        }

        var cliffs = 0;
        for (var z = 0; z < d; z++)
        {
            for (var x = 0; x < w; x++)
            {
                if (IsCliffTop(heights, w, d, x, z, step))
                {
                    cliffs++;
                }
            }
        }

        return cliffs;
    }

    /// <summary>
    /// Cliff steps shorter than the data run (4-connected cliff-top cells) become walkable slopes: their
    /// cells come down to one below the cliff drop above their lowest neighbour, for the data's rounds, so the walls
    /// that stay follow the terrace edges instead of standing as isolated teeth (TL #19722 polish).
    /// </summary>
    private static void SmoothShortCliffs(int[] heights, int w, int d, int step, int minRun, int rounds)
    {
        for (var round = 0; round < rounds; round++)
        {
            var top = new bool[w * d];
            for (var z = 0; z < d; z++)
            {
                for (var x = 0; x < w; x++)
                {
                    top[(z * w) + x] = IsCliffTop(heights, w, d, x, z, step);
                }
            }

            var changed = false;
            foreach (var run in Components4(top, w, d).Where(r => r.Count < minRun))
            {
                foreach (var c in run)
                {
                    var lowest = LowestNeighbour(heights, w, d, c % w, c / w);
                    if (heights[c] - lowest >= step)
                    {
                        heights[c] = lowest + step - 1;
                        changed = true;
                    }
                }
            }

            if (!changed)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Natural rock (TL #19984, #19990): the longest terrace walls (cliff-top runs) stay sheer with their foot, so
    /// caves keep their place; every other terrace tread gets back the data share of its original relief
    /// (no flat plateau), and every step steeper than the talus settles into a scree slope. With rock faces
    /// (version 4) the walls kept are those that touch the cells chosen before the stacks sank (filled up with
    /// the longest others to the data's number), and the foot
    /// level stays level for the data distance in front of them.
    /// </summary>
    private static void NaturalRock(int[] heights, int[] tread, bool[] terraced, int w, int d, int step, WorldPresetRockSlopes slopes, WorldPresetRockFaces? faces, bool[]? chosen, int sea)
    {
        var runs = Components4(WallTops(heights, terraced, w, d, step), w, d);
        var keptRuns = runs.OrderByDescending(r => r.Count).ThenBy(r => r[0]).Take(slopes.WallsKept);
        if (chosen is not null)
        {
            // Version 4: the walls that touch the chosen cells; where stacks sank away entirely, the longest
            // others fill up to the data's number, so an island keeps its rock walls (and caves).
            var touching = runs.Where(r => r.Exists(c => chosen[c])).ToList();
            keptRuns = [.. touching, .. runs.Except(touching).OrderByDescending(r => r.Count).ThenBy(r => r[0]).Take(Math.Max(0, slopes.WallsKept - touching.Count))];
        }
        var kept = new bool[w * d];
        var feet = new List<int>();
        foreach (var run in keptRuns)
        {
            foreach (var c in run)
            {
                kept[c] = true;
                foreach (var (dx, dz) in Neighbours4)
                {
                    int nx = (c % w) + dx, nz = (c / w) + dz;
                    if (nx >= 0 && nz >= 0 && nx < w && nz < d && heights[c] - heights[(nz * w) + nx] >= step)
                    {
                        kept[(nz * w) + nx] = true;
                        feet.Add((nz * w) + nx);
                    }
                }
            }
        }

        if (faces is not null)
        {
            KeepLevelFoot(heights, terraced, kept, feet, w, d, faces.FootCells);
        }

        for (var i = 0; i < heights.Length; i++)
        {
            if (!kept[i])
            {
                heights[i] += tread[i] * slopes.TreadReliefPermille / 1000;
            }
        }

        Settle(heights, kept, w, d, slopes.Talus, slopes.SharePermille, slopes.Rounds);
        if (faces is not null)
        {
            ScreeBelowCliff(heights, kept, w, d, step, sea, faces.ScreeRounds);
        }
    }

    /// <summary>
    /// Scree slopes (thermal erosion, TL #19984): for the given rounds, every pair of 4-neighbours steeper
    /// than the talus passes the data share of the excess (rounded up, at least 1) from the higher to the lower cell, all
    /// pairs of a round at once (order-free, integer). Fixed cells (the kept walls) and the map edge keep
    /// their height.
    /// </summary>
    private static void Settle(int[] heights, bool[] fixedCells, int w, int d, int talus, int sharePermille, int rounds)
    {
        var delta = new int[w * d];
        for (var round = 0; round < rounds; round++)
        {
            Array.Clear(delta);
            var changed = false;
            for (var z = 1; z < d - 1; z++)
            {
                for (var x = 1; x < w - 1; x++)
                {
                    var i = (z * w) + x;
                    if (fixedCells[i])
                    {
                        continue;
                    }

                    foreach (var j in (ReadOnlySpan<int>)[i + 1, i + w])
                    {
                        var jx = j % w;
                        if (fixedCells[j] || jx == w - 1 || j / w == d - 1)
                        {
                            continue;
                        }

                        var excess = Math.Abs(heights[i] - heights[j]) - talus;
                        if (excess <= 0)
                        {
                            continue;
                        }

                        var move = ((excess * sharePermille) + 999) / 1000;
                        var (high, low) = heights[i] > heights[j] ? (i, j) : (j, i);
                        delta[high] -= move;
                        delta[low] += move;
                        changed = true;
                    }
                }
            }

            if (!changed)
            {
                return;
            }

            for (var i = 0; i < delta.Length; i++)
            {
                heights[i] += delta[i];
            }
        }
    }

    /// <summary>Connected groups (4 neighbours) of marked cells.</summary>
    private static List<List<int>> Components4(bool[] marked, int w, int d)
    {
        var seen = new bool[marked.Length];
        var groups = new List<List<int>>();
        for (var i = 0; i < marked.Length; i++)
        {
            if (!marked[i] || seen[i])
            {
                continue;
            }

            var group = new List<int>();
            var queue = new Queue<int>([i]);
            seen[i] = true;
            while (queue.Count > 0)
            {
                var c = queue.Dequeue();
                group.Add(c);
                foreach (var (dx, dz) in Neighbours4)
                {
                    int nx = (c % w) + dx, nz = (c / w) + dz;
                    if (nx >= 0 && nz >= 0 && nx < w && nz < d && marked[(nz * w) + nx] && !seen[(nz * w) + nx])
                    {
                        seen[(nz * w) + nx] = true;
                        queue.Enqueue((nz * w) + nx);
                    }
                }
            }

            groups.Add(group);
        }

        return groups;
    }

    private static bool IsCliffTop(int[] heights, int w, int d, int x, int z, int drop)
    {
        foreach (var (dx, dz) in Neighbours4)
        {
            int nx = x + dx, nz = z + dz;
            if (nx >= 0 && nz >= 0 && nx < w && nz < d && heights[(z * w) + x] - heights[(nz * w) + nx] >= drop)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Single rocks: small round bumps on land (R3). With rock faces (version 4) a rock does not lie where
    /// its bump would make a one-step wall on a steep slope (TL #20548); the draws stay the same.
    /// </summary>
    private static void Rocks(WorldPreset preset, int[] heights, int w, int d, Pcg32 rng)
    {
        var sea = preset.Terrain.SeaLevel;
        var count = rng.NextInt(preset.Terrain.Rocks.Min, preset.Terrain.Rocks.Max + 1);
        for (var k = 0; k < count; k++)
        {
            int x = rng.NextInt(2, w - 2), z = rng.NextInt(2, d - 2);
            var bump = preset.Terrain.RockBumps;
            if (heights[(z * w) + x] <= sea + bump.MinHeightAboveSea || (preset.Terrain.RockFaces is not null && BumpMakesWall(heights, w, x, z, preset.Terrain.CliffMinDrop)))
            {
                continue;
            }

            for (var dz = -1; dz <= 1; dz++)
            {
                for (var dx = -1; dx <= 1; dx++)
                {
                    heights[((z + dz) * w) + x + dx] += dx == 0 && dz == 0 ? bump.PeakUnits : bump.RimUnits;
                }
            }
        }
    }

    // ---------------------------------------------------------------- water

    private static int[] Moisture(WorldPreset preset, int[] heights, WaterKind[] water, int w, int d, ulong seed)
    {
        var climate = preset.Climate;
        var radius = climate.MoistureWaterRadiusCells;
        var distance = new int[w * d];
        Array.Fill(distance, int.MaxValue);
        var queue = new Queue<int>();
        for (var i = 0; i < w * d; i++)
        {
            if (water[i] == WaterKind.Fresh)
            {
                distance[i] = 0;
                queue.Enqueue(i);
            }
        }

        while (queue.Count > 0)
        {
            var c = queue.Dequeue();
            if (distance[c] >= radius)
            {
                continue;
            }

            int cx = c % w, cz = c / w;
            foreach (var (dx, dz) in Neighbours4)
            {
                int nx = cx + dx, nz = cz + dz;
                if (nx >= 0 && nz >= 0 && nx < w && nz < d && distance[(nz * w) + nx] == int.MaxValue)
                {
                    distance[(nz * w) + nx] = distance[c] + 1;
                    queue.Enqueue((nz * w) + nx);
                }
            }
        }

        var moisture = new int[w * d];
        for (var z = 0; z < d; z++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = (z * w) + x;
                if (water[i] != WaterKind.None)
                {
                    moisture[i] = 1000;
                    continue;
                }

                var nearSea = heights[i] < preset.Terrain.SeaLevel + climate.SeaMoisture.HeightAboveSea ? climate.SeaMoisture.BonusPermille : 0;

                var near = distance[i] == int.MaxValue || radius == 0 ? 0 : Math.Max(0, radius - distance[i]) * (1000 - climate.MoistureBasePermille) / radius;
                var valley = heights[i] + climate.ValleyDepthUnits < LocalMean(heights, w, d, x, z, climate.ValleyRadiusCells) ? climate.ValleyMoistureBonusPermille : 0;
                // Noise gives wet zones natural edges instead of even rings around the water.
                var noise = (ValueNoise(seed ^ 0x3015E, 11, x, z, climate.MoistureNoiseWavelengthCells) - 500) * climate.MoistureNoisePermille / 500;
                // near * w / 1000 is the old near * 4 / 5 for w = 800 (near >= 0, same truncation).
                moisture[i] = Math.Clamp(climate.MoistureBasePermille + (near * climate.NearWaterWeightPermille / 1000) + valley + nearSea + noise, 0, 1000);
            }
        }

        return moisture;
    }

    /// <summary>Flat wet hollows next to fresh water become swamp (shallow fresh water, R4).</summary>
    private static void Swamp(WorldPreset preset, int[] heights, WaterKind[] water, int[] depth, int[] moisture, int w, int d)
    {
        var sea = preset.Terrain.SeaLevel;
        var band = preset.Water.SwampBand;
        var fallback = preset.Water.SwampFallback;
        var marked = new List<int>();
        for (var z = 1; z < d - 1; z++)
        {
            for (var x = 1; x < w - 1; x++)
            {
                var i = (z * w) + x;
                if (water[i] == WaterKind.None
                    && heights[i] > sea + band.MinHeightAboveSea && heights[i] <= sea + band.MaxHeightAboveSea
                    && Slope(heights, w, d, x, z) <= preset.Water.SwampMaxSlope
                    && moisture[i] >= preset.Water.SwampMinMoisturePermille
                    && heights[i] < LocalMean(heights, w, d, x, z, band.HollowRadiusCells))
                {
                    marked.Add(i);
                }
            }
        }

        // Too few flat wet hollows: the lowest flat cell next to fresh water grows into a small swamp.
        if (marked.Count < fallback.MinCells)
        {
            var best = -1;
            for (var z = 2; z < d - 2; z++)
            {
                for (var x = 2; x < w - 2; x++)
                {
                    var i = (z * w) + x;
                    if (water[i] == WaterKind.None && heights[i] > sea + fallback.MinHeightAboveSea && heights[i] <= sea + band.MaxHeightAboveSea
                        && Slope(heights, w, d, x, z) <= fallback.MaxSlope && NearFresh(water, w, d, x, z, fallback.NearFreshCells) && !NearFresh(water, w, d, x, z, fallback.NotNearFreshCells)
                        && (best < 0 || heights[i] < heights[best]))
                    {
                        best = i;
                    }
                }
            }

            if (best >= 0)
            {
                int bx = best % w, bz = best / w;
                // A flat hollow: cells around the point up to a little higher are levelled to its height.
                var radius = fallback.RadiusCells;
                for (var dz = -radius; dz <= radius; dz++)
                {
                    for (var dx = -radius; dx <= radius; dx++)
                    {
                        int px = bx + dx, pz = bz + dz;
                        if (px < 0 || pz < 0 || px >= w || pz >= d)
                        {
                            continue;
                        }

                        var i = (pz * w) + px;
                        if ((dx * dx) + (dz * dz) <= radius * radius && water[i] == WaterKind.None && heights[i] <= heights[best] + fallback.LevelUpToUnits)
                        {
                            heights[i] = heights[best];
                            marked.Add(i);
                        }
                    }
                }
            }
        }

        foreach (var i in marked)
        {
            water[i] = WaterKind.Fresh;
            depth[i] = 1;
            moisture[i] = 1000;
        }
    }

    // ---------------------------------------------------------------- cells

    private static byte Biome(BiomeTable table, IReadOnlyList<string> ids, int heightAboveSea, int slope, WaterKind water, int depth, int moisture, int temperature)
    {
        foreach (var rule in table.Rules)
        {
            var waterOk = rule.Water switch
            {
                BiomeRuleWater.None => water == WaterKind.None,
                BiomeRuleWater.Fresh => water == WaterKind.Fresh,
                BiomeRuleWater.Salt => water == WaterKind.Salt,
                _ => true,
            };
            if (waterOk && (water == WaterKind.None || depth <= rule.MaxWaterDepth)
                && heightAboveSea >= rule.MinHeight && heightAboveSea <= rule.MaxHeight && slope >= (rule.MinSlope ?? 0)
                && moisture >= rule.MinMoisturePermille && moisture <= rule.MaxMoisturePermille
                && temperature >= rule.MinTemperatureTenthC && temperature <= rule.MaxTemperatureTenthC)
            {
                return (byte)IndexOf(ids, rule.Biome);
            }
        }

        return (byte)IndexOf(ids, table.FallbackBiome);
    }

    private static int WalkCost(WorldPreset preset, BiomeTable table, string biome, int[] heights, WaterKind[] water, int[] depth, int w, int d, int x, int z)
    {
        var i = (z * w) + x;
        // A cell is an obstacle where it stands on a steep edge: higher than its lowest neighbour by more
        // than the walkable slope. The foot of a cliff stays walkable (caves are there), the top edge not.
        var slope = Slope(heights, w, d, x, z);
        var drop = heights[i] - LowestNeighbour(heights, w, d, x, z);
        if (drop > preset.Terrain.WalkableSlope || (water[i] != WaterKind.None && depth[i] > preset.Water.ShallowMaxDepth))
        {
            return MapCell.Blocked;
        }

        var cost = table.Biomes.First(b => string.Equals(b.Id, biome, StringComparison.Ordinal)).WalkCostPermille;
        cost += slope * preset.Pathfinding.CostPerSlopeUnit * 100 / Math.Max(1, preset.Pathfinding.CostFlat);
        if (water[i] != WaterKind.None)
        {
            cost += WaterCost(preset.Pathfinding.CostShallowWater, preset.Pathfinding);
        }

        return cost;
    }

    /// <summary>
    /// A water cost of the preset's pathfinding (cost_shallow_water, cost_flooded_water) in walk cost units
    /// (1000 = flat meadow): the part a water cell's walk cost carries for it. The tide layer uses the same
    /// conversion (B2-5 R15).
    /// </summary>
    public static int WaterCost(int cost, WorldPresetPathfinding pathfinding)
    {
        ArgumentNullException.ThrowIfNull(pathfinding);
        return cost * 100 / Math.Max(1, pathfinding.CostFlat);
    }

    // ---------------------------------------------------------------- objects and starts

    /// <summary>
    /// Start supply (TL #19280): every start position finds the listed resources within the radius and
    /// within its walkable area. Missing ones are placed there by the island's own spawn rules whose type
    /// has the wanted true properties (never by type id): only on the cells where that rule spawns (its
    /// biome), only while the rule stays within its max_total, preferably on cells the start can walk
    /// to, chosen by the generator stream. Where nothing fits within the radius it stays missing and the
    /// mandatory check reports it.
    /// </summary>
    private static void StartSupply(StartSupply supply, SpawnTable spawns, ObjectCatalog catalog, WorldMap map, List<IslandObject> objects, List<StartPosition> starts, Pcg32 rng, IEnumerable<WorldPresetDrinkSpot>? drinkSpots = null, int? highWater = null)
    {
        var areas = PathFinder.WalkableAreas(map);
        var w = map.WidthCells;
        var cellsOf = SpawnCells(map, out var waterOf);
        // A1842: a rule in the shallow water places only on its biome's water cells; A1503: above the highest tide if it says so.
        List<(int X, int Z)>? CellsFor(SpawnRule rule) => AboveHighWater(rule, (rule.InWater is not null ? waterOf : cellsOf).GetValueOrDefault(rule.Biome), map, highWater);
        var rules = spawns.Spawns.ToList();

        // Room left in each rule: its max_total minus the objects of its type already on its cells.
        var room = rules.Select(rule =>
        {
            var cells = CellsFor(rule) ?? [];
            var on = cells.ToHashSet();
            return rule.MaxTotal - objects.Count(o => o.TypeId == rule.ObjectType && on.Contains((o.X, o.Z)));
        }).ToArray();
        var r2 = supply.RadiusCells * supply.RadiusCells;
        foreach (var start in starts)
        {
            var area = areas[(start.Z * w) + start.X];
            bool Near(int x, int z) => ((x - start.X) * (x - start.X)) + ((z - start.Z) * (z - start.Z)) <= r2;
            bool Reachable(int x, int z) => area != 0 && areas[(z * w) + x] == area;
            foreach (var resource in supply.Resources)
            {
                bool Matches(string type) =>
                    resource.PropertiesAll.All(p => catalog.HasProperty(type, p)) && !resource.PropertiesNone.Any(p => catalog.HasProperty(type, p));

                var have = objects.Count(o => Near(o.X, o.Z) && Reachable(o.X, o.Z) && Matches(o.TypeId));
                if (have >= resource.Min)
                {
                    continue;
                }

                // Options: (rule, cell) for every matching rule with room, on its cells within the radius.
                var taken = objects.Select(o => (o.X, o.Z)).ToHashSet();
                var options = new List<(int Rule, int X, int Z)>();
                for (var r = 0; r < rules.Count; r++)
                {
                    if (room[r] <= 0 || !Matches(rules[r].ObjectType) || CellsFor(rules[r]) is not { } cells)
                    {
                        continue;
                    }

                    // W1936: a fruit only within reach of one of its plants.
                    var grows = rules[r].GrowsOn;
                    var kinds = grows is null ? null : WorldGenContent.PlantsOf(grows, catalog);
                    var plants = kinds is null ? null : objects.Where(o => kinds.Contains(o.TypeId)).Select(o => (o.X, o.Z)).ToList();
                    options.AddRange(cells
                        .Where(c => Near(c.X, c.Z) && !taken.Contains(c) && c != (start.X, start.Z)
                            && (plants is null || plants.Any(p => Math.Abs(p.X - c.X) <= grows!.WithinCells && Math.Abs(p.Z - c.Z) <= grows.WithinCells)))
                        .Select(c => (r, c.X, c.Z)));
                }

                // Cells the start can walk to come first; others within sight only if there are none.
                var pool = options.Where(o => Reachable(o.X, o.Z)).ToList();
                if (pool.Count == 0)
                {
                    pool = options;
                }

                for (var k = have; k < resource.Min && pool.Count > 0; k++)
                {
                    var (rule, x, z) = pool[rng.NextInt(0, pool.Count)];
                    objects.Add(new IslandObject(rules[rule].ObjectType, x, z));
                    room[rule]--;
                    pool.RemoveAll(o => (o.X == x && o.Z == z) || room[o.Rule] <= 0);
                }

                // W1936: still short and a fruit would serve - set a plant and its fruit together (both rules with room).
                have = objects.Count(o => Near(o.X, o.Z) && Reachable(o.X, o.Z) && Matches(o.TypeId));
                for (var k = have; k < resource.Min; k++)
                {
                    var pairs = PlantAndFruit(rules, room, CellsFor, objects, (start.X, start.Z), Near, Reachable, Matches, g => WorldGenContent.PlantsOf(g, catalog));
                    if (pairs.Count == 0)
                    {
                        break;
                    }

                    var (fruitRule, plantRule, plant, fruit) = pairs[rng.NextInt(0, pairs.Count)];
                    objects.Add(new IslandObject(rules[plantRule].ObjectType, plant.X, plant.Z));
                    objects.Add(new IslandObject(rules[fruitRule].ObjectType, fruit.X, fruit.Z));
                    room[plantRule]--;
                    room[fruitRule]--;
                }

                // A1833 (B2808 step 4, the generator always builds): still short and a drink-spot type would serve (the
                // drink spots have fixed upper limits, so many starts on a large island can run dry) - a spring in reach,
                // beside fresh water where there is any, else on dry walkable ground. Only islands that would fail change.
                have = objects.Count(o => Near(o.X, o.Z) && Reachable(o.X, o.Z) && Matches(o.TypeId));
                if (have < resource.Min && drinkSpots?.FirstOrDefault(d => Matches(d.ObjectType)) is { } spring)
                {
                    var used = objects.Select(o => (o.X, o.Z)).ToHashSet();
                    var dry = new List<(int X, int Z)>();
                    var shore = new List<(int X, int Z)>();
                    var reach = supply.RadiusCells;
                    for (var z = Math.Max(0, start.Z - reach); z <= Math.Min(map.DepthCells - 1, start.Z + reach); z++)
                    {
                        for (var x = Math.Max(0, start.X - reach); x <= Math.Min(w - 1, start.X + reach); x++)
                        {
                            if (!Near(x, z) || !Reachable(x, z) || (x, z) == (start.X, start.Z) || used.Contains((x, z)) || map.Cell(x, z).Water != WaterKind.None)
                            {
                                continue;
                            }

                            dry.Add((x, z));
                            if (Neighbours4.Any(n => map.Contains(x + n.Dx, z + n.Dz) && map.Cell(x + n.Dx, z + n.Dz).Water == WaterKind.Fresh))
                            {
                                shore.Add((x, z));
                            }
                        }
                    }

                    // On dry ground a spring wells up low, not on a hill (review GW2 #590): the lowest quarter of the cells.
                    var place = shore.Count > 0
                        ? shore
                        : [.. dry.OrderBy(c => map.Cell(c.X, c.Z).Height).ThenBy(c => c.Z).ThenBy(c => c.X).Take(Math.Max(1, dry.Count / 4))];
                    for (var k = have; k < resource.Min && place.Count > 0; k++)
                    {
                        var at = place[rng.NextInt(0, place.Count)];
                        objects.Add(new IslandObject(spring.ObjectType, at.X, at.Z));
                        place.Remove(at);
                    }
                }
            }
        }
    }

    /// <summary>
    /// W1936: places for a plant and its fruit near a start - the plant on a free cell of its own rule's biome within
    /// the supply radius, the fruit on a free cell of its rule's biome within the rule's reach of that plant and within
    /// the radius; reachable pairs first, then any. Data order of rules and cells (deterministic).
    /// </summary>
    private static List<(int FruitRule, int PlantRule, (int X, int Z) Plant, (int X, int Z) Fruit)> PlantAndFruit(
        List<SpawnRule> rules, int[] room, Func<SpawnRule, List<(int X, int Z)>?> cellsOf, List<IslandObject> objects, (int X, int Z) start,
        Func<int, int, bool> near, Func<int, int, bool> reachable, Func<string, bool> matches, Func<SpawnGrowsOn, IReadOnlySet<string>> plantsOf)
    {
        var taken = objects.Select(o => (o.X, o.Z)).ToHashSet();
        var all = new List<(int, int, (int X, int Z), (int X, int Z))>();
        for (var r = 0; r < rules.Count; r++)
        {
            if (room[r] <= 0 || rules[r].GrowsOn is not { } grows || !matches(rules[r].ObjectType) || cellsOf(rules[r]) is not { } fruitCells)
            {
                continue;
            }

            var fruitAllowed = fruitCells.ToHashSet();
            for (var pr = 0; pr < rules.Count; pr++)
            {
                if (room[pr] <= 0 || rules[pr].GrowsOn is not null || !plantsOf(grows).Contains(rules[pr].ObjectType) || cellsOf(rules[pr]) is not { } plantCells)
                {
                    continue;
                }

                foreach (var plant in plantCells.Where(c => near(c.X, c.Z) && !taken.Contains(c) && c != start))
                {
                    for (var dz = -grows.WithinCells; dz <= grows.WithinCells; dz++)
                    {
                        for (var dx = -grows.WithinCells; dx <= grows.WithinCells; dx++)
                        {
                            var fruit = (X: plant.X + dx, Z: plant.Z + dz);
                            if ((dx != 0 || dz != 0) && fruit != start && fruitAllowed.Contains(fruit) && !taken.Contains(fruit) && near(fruit.X, fruit.Z))
                            {
                                all.Add((r, pr, plant, fruit));
                            }
                        }
                    }
                }
            }
        }

        var walkable = all.Where(p => reachable(p.Item3.X, p.Item3.Z) && reachable(p.Item4.X, p.Item4.Z)).ToList();
        return walkable.Count > 0 ? walkable : all;
    }

    /// <summary>
    /// A quieter start (data, TL #19722 polish): within the quiet radius of a start only the data share of
    /// the objects that serve no start supply resource stays (chosen by the generator stream); caves and
    /// drinking water stay. The inhabitants meet fewer unknown things at once; the rest keeps the plenty.
    /// </summary>
    private static void QuietStarts(WorldPreset preset, ObjectCatalog catalog, IReadOnlySet<string> spawnPlants, List<IslandObject> objects, List<StartPosition> starts, Pcg32 rng)
    {
        var supply = preset.Start.Supply;
        if (supply.QuietRadiusCells is not { } radius || starts.Count == 0)
        {
            return;
        }

        var keep = supply.QuietKeepPermille ?? 1000;
        var kept = preset.Water.DrinkSpots.Select(s => s.ObjectType).Append(preset.Caves.ObjectType).ToHashSet(StringComparer.Ordinal);

        // W1936: plants that something grows on stay, so no fruit is left without its plant.
        kept.UnionWith(spawnPlants);
        bool Serves(string type) => supply.Resources.Any(r => r.PropertiesAll.All(p => catalog.HasProperty(type, p)) && !r.PropertiesNone.Any(p => catalog.HasProperty(type, p)));
        objects.RemoveAll(o =>
            !kept.Contains(o.TypeId) && !Serves(o.TypeId)
            && starts.Any(s => Sq(s.X - o.X) + Sq(s.Z - o.Z) <= radius * radius)
            && rng.NextInt(0, 1000) >= keep);
    }

    /// <summary>
    /// Caves: rock niches at the foot of cliffs in rocky hills (R6, B2514 T3). With rock faces (version 4)
    /// only at the foot of faces on the island's largest walkable ground, so a cave can be walked to from
    /// the level ground in front (TL #20548); where there is none there, anywhere as before.
    /// </summary>
    private static void Caves(WorldPreset preset, WorldMap map, List<IslandObject> objects, Pcg32 rng)
    {
        var candidates = new List<(int X, int Z)>();
        for (var z = 1; z < map.DepthCells - 1; z++)
        {
            for (var x = 1; x < map.WidthCells - 1; x++)
            {
                var c = map.Cell(x, z);
                if (c.WalkCost == MapCell.Blocked || c.Water != WaterKind.None)
                {
                    continue;
                }

                foreach (var (dx, dz) in Neighbours4)
                {
                    var n = map.Cell(x + dx, z + dz);
                    if (n.Height - c.Height >= preset.Terrain.CliffMinDrop && map.BiomeIds[n.Biome] == preset.Caves.CliffBiome)
                    {
                        candidates.Add((x, z));
                        break;
                    }
                }
            }
        }

        if (preset.Terrain.RockFaces is not null)
        {
            var main = LargestWalkableArea(map);
            var onMain = candidates.Where(c => main[(c.Z * map.WidthCells) + c.X]).ToList();
            if (onMain.Count > 0)
            {
                candidates = onMain;
            }
        }

        var count = Math.Min(candidates.Count, rng.NextInt(preset.Caves.Min, preset.Caves.Max + 1));
        for (var k = 0; k < count; k++)
        {
            var pick = rng.NextInt(0, candidates.Count);
            objects.Add(new IslandObject(preset.Caves.ObjectType, candidates[pick].X, candidates[pick].Z));
            candidates.RemoveAt(pick);
        }
    }

    /// <summary>
    /// Drinkable water where the hydrology put it (TL #19722): an object exactly on every spring cell,
    /// and as the data says along pond and lake edges and stream banks (dry walkable cells next to that
    /// water, in an order from the generator stream). Each entry keeps its spacing to every drink spot
    /// placed before and, if the data asks, a distance from running streams (no pool on a stream mouth).
    /// </summary>
    private static void DrinkSpots(WorldPreset preset, WorldMap map, List<IslandObject> objects, Pcg32 rng)
    {
        if (map.Hydrology is not { } hydrology)
        {
            return;
        }

        int w = map.WidthCells, d = map.DepthCells;
        var taken = objects.Select(o => (o.X, o.Z)).ToHashSet();
        var placed = new List<(int X, int Z)>();
        bool Walkable(int x, int z) => map.Cell(x, z).WalkCost != MapCell.Blocked;
        bool Beside(int x, int z, WaterFeature feature) =>
            map.Cell(x, z).Water == WaterKind.None && Neighbours4.Any(n => map.Contains(x + n.Dx, z + n.Dz) && (hydrology.Feature(x + n.Dx, z + n.Dz) & feature) != 0);
        bool NearStream(int x, int z, int radius)
        {
            for (var dz = -radius; dz <= radius; dz++)
            {
                for (var dx = -radius; dx <= radius; dx++)
                {
                    if ((dx * dx) + (dz * dz) <= radius * radius && map.Contains(x + dx, z + dz) && hydrology.Feature(x + dx, z + dz) == WaterFeature.Stream)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        foreach (var spot in preset.Water.DrinkSpots)
        {
            var candidates = new List<(int X, int Z)>();
            if (spot.At == WorldPresetDrinkSpotAt.Spring)
            {
                candidates.AddRange(hydrology.Springs().Where(c => Walkable(c.X, c.Z)));
            }
            else
            {
                var feature = spot.At == WorldPresetDrinkSpotAt.Lake_edge ? WaterFeature.Lake : WaterFeature.Stream;
                for (var z = 1; z < d - 1; z++)
                {
                    for (var x = 1; x < w - 1; x++)
                    {
                        // A stream bank with a minimum stream distance lies one step beyond it (the pool keeps
                        // off the cut bed); otherwise right beside the water. A hollow is any dry cell; the
                        // depression test below decides.
                        var bank = spot.At == WorldPresetDrinkSpotAt.Hollow
                            ? map.Cell(x, z).Water == WaterKind.None
                            : feature == WaterFeature.Stream && spot.MinStreamDistanceCells > 0
                            ? map.Cell(x, z).Water == WaterKind.None && NearStream(x, z, spot.MinStreamDistanceCells + 1)
                            : Beside(x, z, feature);
                        if (Walkable(x, z) && bank && (spot.MinHollowDepth is not { } hollow || InHollow(map, x, z, spot.HollowRadiusCells ?? 1, hollow)))
                        {
                            candidates.Add((x, z));
                        }
                    }
                }

                for (var k = candidates.Count - 1; k > 0; k--)
                {
                    var j = rng.NextInt(0, k + 1);
                    (candidates[k], candidates[j]) = (candidates[j], candidates[k]);
                }
            }

            var spacing2 = spot.SpacingCells * spot.SpacingCells;
            var count = 0;
            foreach (var (x, z) in candidates)
            {
                if (count >= spot.MaxTotal)
                {
                    break;
                }

                if (taken.Contains((x, z)) || placed.Any(p => Sq(p.X - x) + Sq(p.Z - z) < spacing2)
                    || (spot.MinStreamDistanceCells > 0 && NearStream(x, z, spot.MinStreamDistanceCells)))
                {
                    continue;
                }

                objects.Add(new IslandObject(spot.ObjectType, x, z));
                taken.Add((x, z));
                placed.Add((x, z));
                count++;
            }
        }
    }

    /// <summary>
    /// Whether a cell lies in a depression (TL #19990): at least the depth below the mean ground of the
    /// square radius around it (map cells only, water included at its bed).
    /// </summary>
    private static bool InHollow(WorldMap map, int x, int z, int radius, int depth)
    {
        long sum = 0;
        var count = 0;
        for (var dz = -radius; dz <= radius; dz++)
        {
            for (var dx = -radius; dx <= radius; dx++)
            {
                if (map.Contains(x + dx, z + dz))
                {
                    sum += map.Cell(x + dx, z + dz).Height;
                    count++;
                }
            }
        }

        return (map.Cell(x, z).Height + depth) * (long)count <= sum;
    }

    /// <summary>
    /// Objects by biome × type with densities, clusters and upper limits (R8). Candidate cells of a biome
    /// are its dry walkable cells; a water biome (stream, lake, swamp) uses its banks, and if it has
    /// none, its shallow water (reed in the swamp, clay at the stream).
    /// </summary>
    private static void Spawn(SpawnTable spawns, ObjectCatalog catalog, WorldMap map, List<IslandObject> objects, Pcg32 rng, Pcg32 outcrops, Pcg32 shallows, int? highWater = null)
    {
        var byBiome = SpawnCells(map, out var waterOf);
        var taken = new HashSet<(int, int)>(objects.Select(o => (o.X, o.Z)));

        // W1936: what grows on a plant comes after all plants, each in data order. A1578 (B2827): outcrops (rules with
        // min_ore_permille) come last with their own random stream, so adding one moves nothing else on the island.
        // A1842 (R43): rules in the shallow water come after those with their own stream too.
        var main = spawns.Spawns.Where(r => r.MinOrePermille is null && r.InWater is null).ToList();
        var ordered = main.Where(r => r.GrowsOn is null).Concat(main.Where(r => r.GrowsOn is not null)).Select(r => (Rule: r, Draw: rng))
            .Concat(spawns.Spawns.Where(r => r.MinOrePermille is not null && r.InWater is null).Select(r => (Rule: r, Draw: outcrops)))
            .Concat(spawns.Spawns.Where(r => r.InWater is not null).Select(r => (Rule: r, Draw: shallows)));
        foreach (var (rule, draw) in ordered)
        {
            var source = rule.InWater is not null ? waterOf : byBiome;
            if (!source.TryGetValue(rule.Biome, out var biomeCells) || AboveHighWater(rule, biomeCells, map, highWater) is not { Count: > 0 } above)
            {
                continue;
            }

            biomeCells = above;

            // A1578 (B2827): an outcrop rule only takes cells whose underground holds enough ore (none without an underground).
            if (rule.MinOrePermille is { } least)
            {
                var underground = map.Underground;
                biomeCells = underground is null ? [] : [.. biomeCells.Where(c => underground.Cell(c.X, c.Z).OrePermille >= least)];
                if (biomeCells.Count == 0)
                {
                    continue;
                }
            }

            // A fruit's centres are the cells of its plants (cluster around one plant, within its reach). Review GW1 #674:
            // only plants with a cell of the rule's biome within reach - a swamp egg does not throw at the forest's trees.
            var allowed = biomeCells.ToHashSet();
            var kinds = rule.GrowsOn is { } grows ? WorldGenContent.PlantsOf(grows, catalog) : null;
            var scatter = rule.GrowsOn?.WithinCells ?? spawns.ScatterCells;
            var plants = kinds is null ? null : objects.Where(o => kinds.Contains(o.TypeId) && InReach(o.X, o.Z, scatter, allowed)).Select(o => (o.X, o.Z)).ToList();
            var cells = plants ?? biomeCells;
            if (cells.Count == 0)
            {
                continue;
            }

            var target = Math.Min(rule.MaxTotal, Math.Max(rule.Per1000Cells > 0 ? spawns.MinPerRule : 0, biomeCells.Count * rule.Per1000Cells / 1000));
            var placed = 0;
            for (var guard = 0; placed < target && guard < target * 20; guard++)
            {
                var (cx, cz) = cells[draw.NextInt(0, cells.Count)];
                var size = draw.NextInt(rule.Cluster.Min, rule.Cluster.Max + 1);
                for (var k = 0; k < size && placed < target; k++)
                {
                    int x = cx + draw.NextInt(-scatter, scatter + 1), z = cz + draw.NextInt(-scatter, scatter + 1);
                    if (!map.Contains(x, z) || taken.Contains((x, z)))
                    {
                        continue;
                    }

                    if (!allowed.Contains((x, z)))
                    {
                        continue;
                    }

                    taken.Add((x, z));
                    objects.Add(new IslandObject(rule.ObjectType, x, z));
                    placed++;
                }
            }
        }
    }

    /// <summary>A1503: the preset with another generator version (a copy), or the preset itself.</summary>
    private static WorldPreset Versioned(WorldPreset preset, int? version)
    {
        if (version is not { } v || v == preset.GeneratorVersion)
        {
            return preset;
        }

        var copy = System.Text.Json.JsonSerializer.Deserialize<WorldPreset>(System.Text.Json.JsonSerializer.Serialize(preset))!;
        copy.GeneratorVersion = v;
        return copy;
    }

    /// <summary>A1503 (GWTL #53652): the first generator version with the dry beach; older world codes give their old island.</summary>
    public const int DryBeachVersion = 6;

    /// <summary>
    /// A1503: from <see cref="DryBeachVersion"/> on, the beach's land rule reaches up to the preset's <c>terrain.dry_beach</c>
    /// height (a copy of the table); before, or without the data, the table itself.
    /// </summary>
    private static BiomeTable DryBeach(WorldPreset preset, BiomeTable biomes)
    {
        if (preset.GeneratorVersion < DryBeachVersion || preset.Terrain.DryBeach is not { } dry)
        {
            return biomes;
        }

        var copy = System.Text.Json.JsonSerializer.Deserialize<BiomeTable>(System.Text.Json.JsonSerializer.Serialize(biomes))!;
        foreach (var rule in copy.Rules.Where(r => r.Water == BiomeRuleWater.None && string.Equals(r.Biome, dry.Biome, StringComparison.Ordinal)))
        {
            rule.MaxHeight = Math.Max(rule.MaxHeight, dry.MaxHeight);
        }

        return copy;
    }

    /// <summary>
    /// A1503 (F5291 = A): the high-water line in tenths of a height unit - the mean sea level plus the highest tide of the
    /// preset, both from the data. A cell lies above it when its ground (height x 10) is higher.
    /// </summary>
    public static int HighWaterLineTenths(WorldPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        return (preset.Terrain.SeaLevel * 10) + new Tides(preset.Tides).HighestLevelTenths;
    }

    /// <summary>
    /// A1503 (GW3 #53780): the high-water line this island's beach things were placed by, for whoever draws on it (the
    /// presentation's decor) - sea level plus the highest level of the running tides (<paramref name="tides"/>, the world's
    /// options applied, as the generator read them) - or null for an island made before <see cref="DryBeachVersion"/>,
    /// which knows no such line (an old save, the smoke fixture).
    /// </summary>
    public static int? DryBeachLineTenths(GeneratedIsland island, WorldPreset preset, Tides tides)
    {
        ArgumentNullException.ThrowIfNull(island);
        ArgumentNullException.ThrowIfNull(preset);
        ArgumentNullException.ThrowIfNull(tides);
        return island.GeneratorVersion >= DryBeachVersion ? (preset.Terrain.SeaLevel * 10) + tides.HighestLevelTenths : null;
    }

    /// <summary>A1503: the cells of a rule with <c>above_high_water</c> that lie above the line; other rules keep all their cells.</summary>
    private static List<(int X, int Z)>? AboveHighWater(SpawnRule rule, List<(int X, int Z)>? cells, WorldMap map, int? highWater) =>
        cells is null || rule.AboveHighWater != true || highWater is not { } line ? cells : [.. cells.Where(c => map.Cell(c.X, c.Z).Height * 10 > line)];

    /// <summary>Whether a cell of <paramref name="allowed"/> lies within <paramref name="reach"/> cells (each axis) of a plant.</summary>
    private static bool InReach(int x, int z, int reach, HashSet<(int X, int Z)> allowed)
    {
        for (var dz = -reach; dz <= reach; dz++)
        {
            for (var dx = -reach; dx <= reach; dx++)
            {
                if (allowed.Contains((x + dx, z + dz)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The cells each biome spawns on: a land biome its dry walkable cells; a water biome (stream, lake,
    /// swamp) its banks, and if it has none, its shallow water. <paramref name="water"/>: each biome's walkable
    /// water cells (A1842, rules with in_water).
    /// </summary>
    private static Dictionary<string, List<(int X, int Z)>> SpawnCells(WorldMap map, out Dictionary<string, List<(int X, int Z)>> water)
    {
        var dry = new Dictionary<string, List<(int X, int Z)>>(StringComparer.Ordinal);
        var bank = new Dictionary<string, List<(int X, int Z)>>(StringComparer.Ordinal);
        var shallow = new Dictionary<string, List<(int X, int Z)>>(StringComparer.Ordinal);
        static void Add(Dictionary<string, List<(int X, int Z)>> into, string biome, (int X, int Z) cell)
        {
            if (!into.TryGetValue(biome, out var list))
            {
                into[biome] = list = [];
            }

            if (list.Count == 0 || list[^1] != cell)
            {
                list.Add(cell);
            }
        }

        for (var z = 0; z < map.DepthCells; z++)
        {
            for (var x = 0; x < map.WidthCells; x++)
            {
                var c = map.Cell(x, z);
                if (c.WalkCost == MapCell.Blocked)
                {
                    continue;
                }

                var biome = map.BiomeIds[c.Biome];
                if (c.Water == WaterKind.None)
                {
                    Add(dry, biome, (x, z));
                    foreach (var (dx, dz) in Neighbours4)
                    {
                        if (map.Contains(x + dx, z + dz) && map.Cell(x + dx, z + dz).Water != WaterKind.None)
                        {
                            Add(bank, map.BiomeIds[map.Cell(x + dx, z + dz).Biome], (x, z));
                        }
                    }
                }
                else
                {
                    Add(shallow, biome, (x, z));
                }
            }
        }

        // A1842 (R43): every biome's walkable water cells, for rules in the shallow water.
        water = shallow;
        var byBiome = new Dictionary<string, List<(int X, int Z)>>(StringComparer.Ordinal);
        foreach (var biome in map.BiomeIds)
        {
            byBiome[biome] = dry.GetValueOrDefault(biome) is { Count: > 0 } d ? d
                : bank.GetValueOrDefault(biome) is { Count: > 0 } b ? b
                : shallow.GetValueOrDefault(biome) ?? [];
        }

        return byBiome;
    }

    /// <summary>
    /// Pairs (woman and man) on different beaches, far enough apart not to see each other (R9, B2517). With
    /// <c>start.dry_ground</c> (version 5, TL #20750) the start cells are the dry ground just above the
    /// beach that no tide reaches (<see cref="StartGround"/>), and the two of a pair stand at least the
    /// personal space of the inhabitants apart (<paramref name="separationCm"/>, the spacing rule of
    /// W1695). Without it the rule is exactly that of version 4: cells of the start biome within three
    /// cells of the sea, the partner on any other such cell within two cells (the personal space is not
    /// read on that path, so those worlds never change with the spacing data).
    /// </summary>
    internal static List<StartPosition> Starts(WorldPreset preset, WorldMap map, Func<(int X, int Z), bool> feasible, Func<(int X, int Z), bool>? near, int separationCm, Pcg32 rng)
    {
        var ground = preset.Start.DryGround is { } dry ? StartGround(preset, map, dry) : null;
        var beach = new List<(int X, int Z)>();
        for (var z = 1; z < map.DepthCells - 1; z++)
        {
            for (var x = 1; x < map.WidthCells - 1; x++)
            {
                if (ground is not null ? ground[(z * map.WidthCells) + x] : IsStartBeach(preset, map, x, z))
                {
                    beach.Add((x, z));
                }
            }
        }

        // Version 5 only: the partner stands within two cells, or as far as the personal space needs on a
        // finer grid, and at least the personal space away.
        var cellCm = preset.Grid.CellSizeCm;
        var partnerReach = Math.Max(preset.Start.PartnerWithinCells, ((separationCm + cellCm - 1) / cellCm) + 1);
        bool Apart((int X, int Z) a, (int X, int Z) b) =>
            a != b && (long)(Sq(a.X - b.X) + Sq(a.Z - b.Z)) * cellCm * cellCm >= (long)separationCm * separationCm;

        var starts = new List<StartPosition>();
        var anchors = new List<(int X, int Z)>();
        for (var pair = 0; pair < preset.Start.Pairs && beach.Count > 0; pair++)
        {
            var options = beach.Where(b => anchors.All(a => Within(a, b, preset.Start.MinPairDistanceCells, preset.Start.MaxPairDistanceCells))).ToList();
            if (ground is not null)
            {
                // Version 5: only cells with room for the partner beside them, so a pair is never lost to
                // a lone dry cell (up to version 4 such a pick left the island without that pair). Room is
                // enough, whether or not the start supply is possible there: Feasible below only prefers
                // and falls back to all the cells it is given when none is feasible, so the partner list
                // of a chosen cell is never empty.
                options = [.. options.Where(o => Partners(o).Any())];
            }

            if (options.Count == 0)
            {
                break;
            }

            // Beaches where the start supply is possible come first (TL F5263 A), of those the ones with
            // the mandatory resources within the preferred radius (TL #19722); others only without one.
            options = Feasible(options);
            var anchor = options[rng.NextInt(0, options.Count)];
            var partner = Feasible(ground is not null
                ? [.. Partners(anchor)]
                : beach.Where(b => b != anchor && Math.Abs(b.X - anchor.X) <= preset.Start.PartnerWithinCells && Math.Abs(b.Z - anchor.Z) <= preset.Start.PartnerWithinCells).ToList());
            if (partner.Count == 0)
            {
                continue;
            }

            anchors.Add(anchor);
            var second = partner[rng.NextInt(0, partner.Count)];
            starts.Add(new StartPosition(pair, anchor.X, anchor.Z));
            starts.Add(new StartPosition(pair, second.X, second.Z));
        }

        return starts;

        // Version 5: the start cells around a cell where its partner may stand, in row order (as the list of all start cells).
        IEnumerable<(int X, int Z)> Partners((int X, int Z) of)
        {
            for (var z = of.Z - partnerReach; z <= of.Z + partnerReach; z++)
            {
                for (var x = of.X - partnerReach; x <= of.X + partnerReach; x++)
                {
                    if (map.Contains(x, z) && ground![(z * map.WidthCells) + x] && Apart((x, z), of))
                    {
                        yield return (x, z);
                    }
                }
            }
        }

        // A preference, never a filter: the cells where the start supply is possible (of those the ones
        // with the mandatory resources close by), and all the cells given when it is possible on none.
        List<(int X, int Z)> Feasible(List<(int X, int Z)> cells)
        {
            var good = cells.Where(feasible).ToList();
            if (good.Count == 0)
            {
                return cells;
            }

            return near is not null && good.Where(near).ToList() is { Count: > 0 } close ? close : good;
        }
    }

    /// <summary>
    /// Whether the start supply is possible at a cell (TL F5263 A): for every resource, the matching
    /// objects already there plus the free cells where a matching spawn rule with room left may place
    /// one (its biome cells, within its max_total) reach the minimum, all within the radius and in the
    /// cell's walkable area - the same rules <see cref="StartSupply"/> places by. Answers are cached.
    /// </summary>
    private static Func<(int X, int Z), bool> SupplyFeasible(StartSupply supply, SpawnTable spawns, ObjectCatalog catalog, WorldMap map, List<IslandObject> objects, int? highWater = null)
    {
        int w = map.WidthCells, d = map.DepthCells;
        var areas = PathFinder.WalkableAreas(map);
        var cellsOf = SpawnCells(map, out var waterOf);
        // A1842: a rule in the shallow water places only on its biome's water cells; A1503: above the highest tide if it says so.
        List<(int X, int Z)>? CellsFor(SpawnRule rule) => AboveHighWater(rule, (rule.InWater is not null ? waterOf : cellsOf).GetValueOrDefault(rule.Biome), map, highWater);
        var taken = objects.Select(o => (o.X, o.Z)).ToHashSet();
        var rules = spawns.Spawns.ToList();

        // Per resource: how much each cell offers (matching objects on it, or 1 if a rule may place there).
        var offers = supply.Resources.Select(resource =>
        {
            bool Matches(string type) =>
                resource.PropertiesAll.All(p => catalog.HasProperty(type, p)) && !resource.PropertiesNone.Any(p => catalog.HasProperty(type, p));
            var offer = new int[w * d];
            foreach (var o in objects.Where(o => Matches(o.TypeId)))
            {
                offer[(o.Z * w) + o.X]++;
            }

            foreach (var rule in rules.Where(r => Matches(r.ObjectType) && CellsFor(r) is not null))
            {
                var cells = CellsFor(rule)!;
                var on = cells.ToHashSet();
                if (rule.MaxTotal - objects.Count(o => o.TypeId == rule.ObjectType && on.Contains((o.X, o.Z))) <= 0)
                {
                    continue;
                }

                foreach (var (x, z) in cells.Where(c => !taken.Contains(c)))
                {
                    offer[(z * w) + x] = Math.Max(offer[(z * w) + x], 1);
                }
            }

            return (resource.Min, Offer: offer);
        }).ToList();

        var radius = supply.RadiusCells;
        var cache = new Dictionary<(int X, int Z), bool>();
        return cell =>
        {
            if (cache.TryGetValue(cell, out var known))
            {
                return known;
            }

            var area = areas[(cell.Z * w) + cell.X];
            var ok = area != 0 && offers.All(r =>
            {
                var sum = 0;
                for (var z = Math.Max(0, cell.Z - radius); z <= Math.Min(d - 1, cell.Z + radius) && sum < r.Min; z++)
                {
                    for (var x = Math.Max(0, cell.X - radius); x <= Math.Min(w - 1, cell.X + radius) && sum < r.Min; x++)
                    {
                        var i = (z * w) + x;
                        if (r.Offer[i] > 0 && areas[i] == area && ((x - cell.X) * (x - cell.X)) + ((z - cell.Z) * (z - cell.Z)) <= radius * radius && (x, z) != cell)
                        {
                            sum += r.Offer[i];
                        }
                    }
                }

                return sum >= r.Min;
            });
            cache[cell] = ok;
            return ok;
        };
    }

    private static List<NeighbourIsland> Neighbour(WorldPreset preset, int w, int d, Pcg32 rng)
    {
        var count = rng.NextInt(preset.Neighbours.Islands.Min, preset.Neighbours.Islands.Max + 1);
        var list = new List<NeighbourIsland>();
        for (var k = 0; k < count; k++)
        {
            // Placed on a ring around the start island, beyond the cloud cover (contact and boats: B9).
            var side = rng.NextInt(0, 4);
            var along = rng.NextInt(0, Math.Max(w, d));
            var away = preset.Neighbours.MinDistanceCells;
            var (x, z) = side switch
            {
                0 => (-away, along),
                1 => (w + away, along),
                2 => (along, -away),
                _ => (along, d + away),
            };
            list.Add(new NeighbourIsland(x, z, rng.NextInt(preset.Neighbours.GroupSize.Min, preset.Neighbours.GroupSize.Max + 1)));
        }

        return list;
    }

    // ---------------------------------------------------------------- mandatory check (R7)

    private static List<MandatoryResult> Check(SpawnTable spawns, ObjectCatalog catalog, WorldMap map, List<IslandObject> objects, List<StartPosition> starts)
    {
        var reach = starts.Count == 0 ? new bool[map.WidthCells * map.DepthCells] : Reachable(map, starts[0].X, starts[0].Z);
        var results = new List<MandatoryResult>();
        foreach (var m in spawns.Mandatory)
        {
            int reachable = 0, total = 0;
            if (m.Source == MandatoryResourceSource.Fresh_water)
            {
                for (var z = 0; z < map.DepthCells; z++)
                {
                    for (var x = 0; x < map.WidthCells; x++)
                    {
                        if (map.Cell(x, z).Water != WaterKind.Fresh)
                        {
                            continue;
                        }

                        total++;
                        if (reach[(z * map.WidthCells) + x] || NextToReachable(map, reach, x, z))
                        {
                            reachable++;
                        }
                    }
                }
            }
            else
            {
                foreach (var o in objects)
                {
                    if (!m.PropertiesAll.All(p => catalog.HasProperty(o.TypeId, p)) || m.PropertiesNone.Any(p => catalog.HasProperty(o.TypeId, p)))
                    {
                        continue;
                    }

                    total++;
                    if (reach[(o.Z * map.WidthCells) + o.X])
                    {
                        reachable++;
                    }
                }
            }

            results.Add(new MandatoryResult(m.Id, reachable, total, m.Min, m.Max));
        }

        return results;
    }

    /// <summary>
    /// The start supply as check lines: reachable is what the poorest start finds within the radius and
    /// its walkable area, so a start the supply could not serve shows as a failed line instead of passing
    /// silently. A mandatory resource's line (<c>start_supply/&lt;id&gt;</c>) decides whether the attempt
    /// passes; the others only report (<c>report/start_supply/&lt;id&gt;</c>).
    /// </summary>
    private static IEnumerable<MandatoryResult> SupplyCheck(StartSupply supply, ObjectCatalog catalog, WorldMap map, List<IslandObject> objects, List<StartPosition> starts)
    {
        var areas = PathFinder.WalkableAreas(map);
        var w = map.WidthCells;
        var r2 = supply.RadiusCells * supply.RadiusCells;
        foreach (var resource in supply.Resources)
        {
            var fewest = starts.Count == 0 ? 0 : starts.Min(start =>
            {
                var area = areas[(start.Z * w) + start.X];
                return objects.Count(o =>
                    ((o.X - start.X) * (o.X - start.X)) + ((o.Z - start.Z) * (o.Z - start.Z)) <= r2
                    && area != 0 && areas[(o.Z * w) + o.X] == area
                    && resource.PropertiesAll.All(p => catalog.HasProperty(o.TypeId, p))
                    && !resource.PropertiesNone.Any(p => catalog.HasProperty(o.TypeId, p)));
            });
            var prefix = resource.Mandatory == true ? string.Empty : MandatoryResult.ReportPrefix;
            yield return new MandatoryResult($"{prefix}start_supply/{resource.Id}", fewest, fewest, resource.Min, int.MaxValue);
        }
    }

    /// <summary>Cells reachable on foot (no deep water, no steep slopes) from (x, z).</summary>
    public static bool[] Reachable(WorldMap map, int x, int z)
    {
        ArgumentNullException.ThrowIfNull(map);
        var reach = new bool[map.WidthCells * map.DepthCells];
        if (!map.Contains(x, z) || map.Cell(x, z).WalkCost == MapCell.Blocked)
        {
            return reach;
        }

        var queue = new Queue<(int X, int Z)>();
        queue.Enqueue((x, z));
        reach[(z * map.WidthCells) + x] = true;
        while (queue.Count > 0)
        {
            var (cx, cz) = queue.Dequeue();
            foreach (var (dx, dz) in Neighbours4)
            {
                int nx = cx + dx, nz = cz + dz;
                if (map.Contains(nx, nz) && !reach[(nz * map.WidthCells) + nx] && map.Cell(nx, nz).WalkCost != MapCell.Blocked)
                {
                    reach[(nz * map.WidthCells) + nx] = true;
                    queue.Enqueue((nx, nz));
                }
            }
        }

        return reach;
    }

    private static bool Connected(WorldMap map, List<StartPosition> starts)
    {
        if (starts.Count == 0)
        {
            return false;
        }

        var reach = Reachable(map, starts[0].X, starts[0].Z);
        return starts.All(s => reach[(s.Z * map.WidthCells) + s.X]);
    }

    private static bool NextToReachable(WorldMap map, bool[] reach, int x, int z)
    {
        foreach (var (dx, dz) in Neighbours4)
        {
            if (map.Contains(x + dx, z + dz) && reach[((z + dz) * map.WidthCells) + x + dx])
            {
                return true;
            }
        }

        return false;
    }

    // ---------------------------------------------------------------- helpers

    private static bool NearSalt(WorldMap map, int x, int z, int radius)
    {
        for (var dz = -radius; dz <= radius; dz++)
        {
            for (var dx = -radius; dx <= radius; dx++)
            {
                if (map.Contains(x + dx, z + dz) && map.Cell(x + dx, z + dz).Water == WaterKind.Salt)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool Within((int X, int Z) a, (int X, int Z) b, int min, int max)
    {
        var d2 = ((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z));
        return d2 >= min * min && d2 <= max * max;
    }

    private static int Slope(int[] heights, int w, int d, int x, int z)
    {
        var h = heights[(z * w) + x];
        var slope = 0;
        foreach (var (dx, dz) in Neighbours4)
        {
            int nx = x + dx, nz = z + dz;
            if (nx >= 0 && nz >= 0 && nx < w && nz < d)
            {
                slope = Math.Max(slope, Math.Abs(heights[(nz * w) + nx] - h));
            }
        }

        return slope;
    }

    private static bool NearFresh(WaterKind[] water, int w, int d, int x, int z, int radius)
    {
        for (var dz = -radius; dz <= radius; dz++)
        {
            for (var dx = -radius; dx <= radius; dx++)
            {
                int nx = x + dx, nz = z + dz;
                if (nx >= 0 && nz >= 0 && nx < w && nz < d && water[(nz * w) + nx] == WaterKind.Fresh)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static int LowestNeighbour(int[] heights, int w, int d, int x, int z)
    {
        var lowest = heights[(z * w) + x];
        foreach (var (dx, dz) in Neighbours4)
        {
            int nx = x + dx, nz = z + dz;
            if (nx >= 0 && nz >= 0 && nx < w && nz < d)
            {
                lowest = Math.Min(lowest, heights[(nz * w) + nx]);
            }
        }

        return lowest;
    }

    private static int LocalMean(int[] heights, int w, int d, int x, int z, int radius)
    {
        long sum = 0;
        var n = 0;
        for (var dz = -radius; dz <= radius; dz++)
        {
            for (var dx = -radius; dx <= radius; dx++)
            {
                int nx = x + dx, nz = z + dz;
                if (nx >= 0 && nz >= 0 && nx < w && nz < d)
                {
                    sum += heights[(nz * w) + nx];
                    n++;
                }
            }
        }

        return (int)(sum / Math.Max(1, n));
    }

    private static int IndexOf(IReadOnlyList<string> ids, string id)
    {
        for (var i = 0; i < ids.Count; i++)
        {
            if (string.Equals(ids[i], id, StringComparison.Ordinal))
            {
                return i;
            }
        }

        throw new InvalidDataException($"biome '{id}' not in the biome list");
    }

    /// <summary>Integer value noise in 0..1000 with smoothstep interpolation between lattice points.</summary>
    private static int ValueNoise(ulong seed, int octave, int x, int z, int wavelength)
    {
        int ix = x / wavelength, iz = z / wavelength;
        var fx = (x % wavelength) * 1000 / wavelength;
        var fz = (z % wavelength) * 1000 / wavelength;
        var sx = fx * fx * (3000 - (2 * fx)) / 1_000_000;
        var sz = fz * fz * (3000 - (2 * fz)) / 1_000_000;
        int a = Lattice(seed, octave, ix, iz), b = Lattice(seed, octave, ix + 1, iz);
        int c = Lattice(seed, octave, ix, iz + 1), e = Lattice(seed, octave, ix + 1, iz + 1);
        var top = a + ((b - a) * sx / 1000);
        var bottom = c + ((e - c) * sx / 1000);
        return top + ((bottom - top) * sz / 1000);
    }

    private static int Lattice(ulong seed, int octave, int ix, int iz) =>
        (int)(Mix(seed ^ Mix(((ulong)(uint)octave << 48) ^ ((ulong)(uint)ix << 24) ^ (ulong)(uint)iz)) % 1001);

    private static Pcg32 Stream(ulong seed, string name)
    {
        ulong h = 14695981039346656037;
        foreach (var ch in name)
        {
            h = (h ^ ch) * 1099511628211;
        }

        return new Pcg32(Mix(seed ^ h), Mix(h));
    }

    private static ulong Mix(ulong z)
    {
        z += 0x9E3779B97F4A7C15;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
        return z ^ (z >> 31);
    }

    private static int Isqrt(int n)
    {
        if (n <= 0)
        {
            return 0;
        }

        var r = n;
        var y = (r + 1) / 2;
        while (y < r)
        {
            r = y;
            y = (r + (n / r)) / 2;
        }

        return r;
    }

}
