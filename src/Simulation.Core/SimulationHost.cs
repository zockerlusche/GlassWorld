using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Inventions;
using GlassWorld.Simulation.Map;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.View;

namespace GlassWorld.Simulation;

/// <summary>Switches of a host that are not world data (B2-5): they come from the program that runs the world.</summary>
/// <param name="DebugCommands">
/// Whether debug commands are accepted (default off): only then the core takes commands that go around a
/// rule of the world, e.g. <see cref="Look.LookEpochSystem.DebugSetLookEpoch"/>. Not part of the world state.
/// </param>
public sealed record SimulationHostOptions(bool DebugCommands = false)
{
    /// <summary>
    /// Whether the requests the core sends (decisions, conversations, night jobs, inventions, build plans,
    /// sounds) are validated against their schema before they leave (ADR-0009). On unless the host says
    /// otherwise, so every test and every check run validates without having to ask for it; the running
    /// game turns it off, because validating a request costs more than the rest of a step. What comes back
    /// from the AI is validated in any case. Not part of the world state: the same requests leave either way.
    /// </summary>
    public bool ValidateRequests { get; init; } = true;

    /// <summary>
    /// The climate the player chose for a new world (B5 R1, B2676; an id of content/climate), in place of the
    /// preset's climate. Null = the preset's climate (also every save from before the choice). Part of the
    /// world: the host keeps it and the save game carries it.
    /// </summary>
    public string? Climate { get; init; }

    /// <summary>
    /// A1768 (B2805): the island's grid size the player chose (cells per side, content/player/world_options.json); null = the
    /// preset's grid. Only a new world is generated with it - a save game carries its island.
    /// </summary>
    public int? GridCells { get; init; }

    /// <summary>A1770 (B2805): factor on spawn density and limits (resources poor/normal/rich); null = the data as written.</summary>
    public double? ResourceFactor { get; init; }

    /// <summary>A1770 (B2805): pairs of start inhabitants (each pair its start place); null = the preset's pairs.</summary>
    public int? StartPairs { get; init; }

    /// <summary>
    /// A1503 (GWTL #53720): the island is made by this generator version instead of the preset's - a world that must not
    /// change with the next generator change (the smoke fixture keeps version 5); null = the preset's version.
    /// </summary>
    public int? GeneratorVersion { get; init; }

    /// <summary>A1833 (B2805): factor on the height noise (terrain flat/hilly/mountainous); null = the preset as written.</summary>
    public double? TerrainFactor { get; init; }

    /// <summary>A1833 (B2805): factor on the spawn group sizes (scattered/clustered); null = the data as written.</summary>
    public double? ClusterFactor { get; init; }

    /// <summary>
    /// A1773 (B2805 'Erweitert'): springs, lakes and swamp, forest and meadow, tides, neighbours. Null = those of
    /// <see cref="Spec"/> (a save game carries them there), else none. The tides act on the running world too.
    /// </summary>
    public Map.WorldTweaks? Tweaks { get; init; }

    /// <summary>
    /// A1769 (B2805): the island the new-world window's preview generated, taken over as it is instead of generating it
    /// again (the start shows exactly the island the player saw) - but only when seed, preset, grid, resource factor and
    /// pairs are this world's (review GW2 #584); otherwise, or null, the island is generated.
    /// </summary>
    public Map.PreviewIsland? Island { get; init; }

    /// <summary>A1768 (B2805): the world specification of the new-world form, kept in the save game; null = none (older saves, tests).</summary>
    public State.WorldSpec? Spec { get; init; }
}

/// <summary>
/// A complete simulation: content, world and its systems in their fixed order (objects → decisions →
/// inhabitants). Used by the headless runner, the game and save games, so everybody builds the world the
/// same way.
/// </summary>
public sealed class SimulationHost
{
    private SimulationHost(ContentSet content, World world, WorldMapSystem? map, WorldTypeCatalog types, WorldObjects objects, DecisionsSystem decisions, InhabitantsSystem inhabitants, Player.PlayerSystem player, InventionSystem inventions, ChronicleSystem chronicle, DeciderSettings deciderSettings, Writing.WritingSystem writing, SkillRegister skills, Player.MailboxSystem mailbox)
    {
        Writing = writing;
        Skills = skills;
        Needs = inhabitants.RuntimeNeeds!;
        Mailbox = mailbox;
        Map = map;
        Player = player;
        Types = types;
        Inventions = inventions;
        Chronicle = chronicle;
        Content = content;
        World = world;
        Objects = objects;
        Decisions = decisions;
        Inhabitants = inhabitants;
        DeciderSettings = deciderSettings;
    }

    /// <summary>Loaded content.</summary>
    public ContentSet Content { get; }

    /// <summary>The world (tick, time, random streams, hash).</summary>
    public World World { get; }

    /// <summary>The generated island, or null on the placeholder world (B0/B1).</summary>
    public WorldMapSystem? Map { get; }

    /// <summary>The type truth of this world: content types plus runtime types (inventions).</summary>
    public WorldTypeCatalog Types { get; }

    /// <summary>Wishes to invent, invention jobs and the inventions of this world (D471 D5).</summary>
    public InventionSystem Inventions { get; }

    /// <summary>The chronicle (core state, D471 D8).</summary>
    public ChronicleSystem Chronicle { get; }

    /// <summary>
    /// Each inhabitant's diary of started actions (TL #20472): saved with the game, outside the world hash
    /// (the simulation never reads it).
    /// </summary>
    public InhabitantDiary Diary { get; private init; } = null!;

    /// <summary>The learning log per game day (A1620), or null when the data switch it off.</summary>
    public LearningLog? LearningLog { get; private init; }

    /// <summary>Writing on objects and how it wears away (B8 R13-R15).</summary>
    public Writing.WritingSystem Writing { get; }

    /// <summary>The weather (B2 R13), or null while the world has no weather system.</summary>
    public Weather.IWeather? Weather { get; private init; }

    /// <summary>Skills the world knows (B4b R11, B5 R18).</summary>
    public SkillRegister Skills { get; }

    /// <summary>Needs inventions brought (A1372).</summary>
    public NeedRegister Needs { get; }

    /// <summary>Objects.</summary>
    public WorldObjects Objects { get; }

    /// <summary>Questions to the decider and player commands.</summary>
    public DecisionsSystem Decisions { get; }

    /// <summary>The player's mailbox (B6 R10/R11).</summary>
    public Player.MailboxSystem Mailbox { get; }

    /// <summary>The player's part: favour, calls for help, gifts (B6).</summary>
    public Player.PlayerSystem Player { get; }

    /// <summary>Inhabitants.</summary>
    public InhabitantsSystem Inhabitants { get; }

    /// <summary>Decider settings in use.</summary>
    public DeciderSettings DeciderSettings { get; }

    /// <summary>Creates an empty simulation (no inhabitants, no objects) – the base for new worlds and save games.</summary>
    public static SimulationHost CreateEmpty(string contentDirectory, ulong seed, IDecisionPort port, string displayLocale, IJobPort? jobPort = null, SimulationHostOptions? options = null)
    {
        var content = ContentSet.Load(contentDirectory);
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(contentDirectory, "decider", "settings.json")));
        return Assemble(content, settings, new World(seed, content.Calendar), port, displayLocale, null, jobPort, null, options);
    }

    /// <summary>A1830: the catalog's leaves_behind per type (a felled tree leaves its stump).</summary>
    /// <summary>A1380 (R14): the stage each type grows back through (catalog grows_through).</summary>
    private static Dictionary<string, (string Stage, int AtPermille)> GrowsThroughOf(ContentSet content) =>
        content.Objects.TypeIds
            .Where(t => content.Objects.Params(t).GrowsThrough is not null)
            .ToDictionary(t => t, t => (content.Objects.Params(t).GrowsThrough!.Type, content.Objects.Params(t).GrowsThrough!.AtPermille), StringComparer.Ordinal);

    private static Dictionary<string, string> LeavesBehindOf(ContentSet content) =>
        content.Objects.TypeIds
            .Where(t => content.Objects.Params(t).LeavesBehind is not null)
            .ToDictionary(t => t, t => content.Objects.Params(t).LeavesBehind!, StringComparer.Ordinal);

    /// <summary>Assembles the systems around a given world (new or restored) in the fixed order.</summary>
    public static SimulationHost Assemble(ContentSet content, DeciderSettings settings, World world, IDecisionPort port, string displayLocale) =>
        Assemble(content, settings, world, port, displayLocale, null, null);

    /// <summary>
    /// Assembles the systems around a given world in the fixed order (worldmap → objects → decisions →
    /// inhabitants → inventions → night jobs → chronicle); with a preset the island is generated from the
    /// world seed (also when loading).
    /// </summary>
    /// <remarks>
    /// Rules judge targets by the world's type truth (content types plus runtime types). Without a job port
    /// the invention system and the night jobs are dormant; invention, night jobs and chronicle stay out of
    /// the world hash while empty, so worlds without them keep their hashes.
    /// </remarks>
    /// <param name="content">Content.</param>
    /// <param name="settings">Decider settings.</param>
    /// <param name="world">New or restored world.</param>
    /// <param name="port">Decider port.</param>
    /// <param name="displayLocale">Player language.</param>
    /// <param name="worldPreset">Preset of the island, or null for the placeholder world.</param>
    /// <param name="jobPort">Job port, or null (inventions dormant).</param>
    /// <param name="savedIsland">The island as a save game kept it (B2 R11); null = generate from seed and preset.</param>
    /// <param name="options">Switches of the host (debug commands); null = all off.</param>
    public static SimulationHost Assemble(ContentSet content, DeciderSettings settings, World world, IDecisionPort port, string displayLocale, string? worldPreset, IJobPort? jobPort = null, (GeneratedIsland Island, int CellSizeCm)? savedIsland = null, SimulationHostOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(world);
        options ??= new SimulationHostOptions();

        // A2843 (D3723 B10): the data switches of this world, before anything reads the content - on a copy, so the
        // content passed in (shared by tests, kept by the game for the next world) stays as it was.
        if (options.Spec?.Switches is { Count: > 0 } switches)
        {
            content = ContentSwitches.With(content, switches);
        }

        // A1773 (B2805 'Erweitert'): the further controls - for the island and, for tides and animals, the running world.
        var tweaks = options.Tweaks ?? options.Spec?.Tweaks ?? GlassWorld.Simulation.Map.WorldTweaks.None;
        var types = new WorldTypeCatalog(content.Objects);
        var actions = content.Actions.WithTruth(types);
        var objects = new WorldObjects(types);
        WorldMapSystem? map = null;
        var heightUnitMm = 100;
        Weather.WeatherSystem? weather = null;
        string? climate = null;
        var seaLevel = 0;
        var wadingDepth = 0;
        var dropPer100Height = 0;
        var startDropTenthC = 0;
        WorldPresetExploration? sight = null;
        if (worldPreset is not null)
        {
            if (!content.WorldGen.Presets.TryGetValue(worldPreset, out var preset))
            {
                throw new InvalidDataException($"Unknown world preset '{worldPreset}'.");
            }

            // A saved island is used as it is, so later changes of generator or data keep existing worlds.
            var shown = options.Island is { } preview && preview.Fits(world.Seed, worldPreset, options.GridCells, options.ResourceFactor ?? 1.0, options.StartPairs, options.TerrainFactor ?? 1.0, options.ClusterFactor ?? 1.0, tweaks) ? preview.Island : null;
            var island = savedIsland?.Island ?? shown ?? WorldGenerator.Generate(content.WorldGen, content.Objects, worldPreset, world.Seed, options.GridCells, options.ResourceFactor ?? 1.0, options.StartPairs, options.TerrainFactor ?? 1.0, options.ClusterFactor ?? 1.0, tweaks, options.GeneratorVersion);
            if (!island.Passed)
            {
                throw new InvalidDataException($"World preset '{worldPreset}' with seed {world.Seed} gives no island that passes the check after {island.Attempts} attempts.");
            }

            var ticksPerHour = world.Calendar.Settings.TicksPerHour;
            // Regrowth by type from the spawn rules and the preset's drink spots (they agree, checked at load).
            var regrow = content.WorldGen.Spawns.Spawns.Select(r => (Type: r.ObjectType, Hours: r.RegrowHours))
                .Concat(preset.Water.DrinkSpots.Select(s => (Type: s.ObjectType, Hours: s.RegrowHours)))
                .Where(r => r.Hours is not null)
                .GroupBy(r => r.Type, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => (long)g.First().Hours!.Value * ticksPerHour, StringComparer.Ordinal);
            // Tides (B2-5 R15): the level follows from the tick; with amplitude 0 no layer exists and walking
            // reads the base grid as before.
            var tides = new Tides(tweaks.Apply(preset).Tides);
            heightUnitMm = preset.Grid.HeightUnitMm;
            map = new WorldMapSystem(island, savedIsland?.CellSizeCm ?? preset.Grid.CellSizeCm, objects, regrow)
            {
                // D1105 H3b: the plant a hanging thing grows on (for climbing towards it).
                GrowsOn = content.WorldGen.Spawns.Spawns
                    .Where(r => r.GrowsOn?.Hangs is not null)
                    .GroupBy(r => r.ObjectType, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => (WorldGenContent.PlantsOf(g.First().GrowsOn!, content.Objects), g.First().GrowsOn!.WithinCells), StringComparer.Ordinal),

                // A3184: every plant a thing grows on (all its rules, by reach), so a thing whose plant is gone leaves its place.
                PlantRules = content.WorldGen.Spawns.Spawns
                    .Where(r => r.GrowsOn is not null)
                    .GroupBy(r => r.ObjectType, StringComparer.Ordinal)
                    .ToDictionary(
                        g => g.Key,
                        g => (IReadOnlyList<(IReadOnlySet<string>, int)>)[.. g.GroupBy(r => r.GrowsOn!.WithinCells)
                            .OrderBy(w => w.Key)
                            .Select(w => ((IReadOnlySet<string>)w.SelectMany(r => WorldGenContent.PlantsOf(r.GrowsOn!, content.Objects)).ToHashSet(StringComparer.Ordinal), w.Key))],
                        StringComparer.Ordinal),

                // D1105 H2: what hangs in a crown, from the spawn data and the plant's height.
                // A1380 N2: overuse of field cells (nature data).
                Overuse = content.Nature?.Overuse,

                // A1380 N2b (R15): the types that spread - a group's spread from the nature data, the biomes that list
                // the type in the spawn table as a regrowing place of its own (never a fruit on a plant).
                Spreads = content.Nature is { } spreading
                    ? spreading.Types
                        .Where(t => spreading.Groups.FirstOrDefault(g => g.Id == t.Group)?.Spread is { } s && s.ChancePerDayPermille > 0)
                        .ToDictionary(
                            t => t.Type,
                            t =>
                            {
                                var s = spreading.Groups.First(g => g.Id == t.Group).Spread!;
                                IReadOnlySet<int> biomes = content.WorldGen.Spawns.Spawns
                                    .Where(r => r.ObjectType == t.Type && r.RegrowHours is not null && r.GrowsOn is null)
                                    .Select(r => island.Map.BiomeIds.ToList().IndexOf(r.Biome))
                                    .Where(i => i >= 0)
                                    .ToHashSet();
                                return (s.ChancePerDayPermille, s.MaxPerCell, biomes);
                            },
                            StringComparer.Ordinal)
                        .Where(kv => kv.Value.biomes.Count > 0)
                        .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal)
                    : new Dictionary<string, (int, int, IReadOnlySet<int>)>(StringComparer.Ordinal),

                Hangs = content.WorldGen.Spawns.Spawns
                    .Where(r => r.GrowsOn?.Hangs is not null)
                    .GroupBy(r => r.ObjectType, StringComparer.Ordinal)
                    .ToDictionary(
                        g => g.Key,
                        g =>
                        {
                            var grows = g.First().GrowsOn!;
                            // A2804: each plant its own height (an egg hangs in the crown of the tree it grows on).
                            IReadOnlyDictionary<string, int> heights = WorldGenContent.PlantsOf(grows, content.Objects)
                                .Where(content.Objects.Contains)
                                .ToDictionary(p => p, p => content.Objects.Params(p).ShadeHeightCm ?? 0, StringComparer.Ordinal);
                            return (grows.Hangs!.MinPermille, grows.Hangs.MaxPermille, grows.Hangs.FallsPerDayPermille, heights);
                        },
                        StringComparer.Ordinal),
                NodeBudget = preset.Pathfinding.NodeBudget,

                // A1830: what a used-up thing leaves behind (a stump) goes again when it grows back there.
                LeavesBehind = LeavesBehindOf(content),
                GrowsThrough = GrowsThroughOf(content),

                // A1790: trunks and rocks nobody walks through, from the catalogue; a walker keeps half the spacing from them.
                ObstacleRadiusCm = content.Objects.TypeIds
                    .Where(t => content.Objects.Params(t).ObstacleRadiusCm is > 0)
                    .ToDictionary(t => t, t => content.Objects.Params(t).ObstacleRadiusCm!.Value, StringComparer.Ordinal),
                BodyRadiusM = (content.Gaits.Data.Spacing?.MinSeparationM ?? 0) / 2,
                Tides = tides,
                TideWalk = tides.Active
                    ? new TideWalkLayer(
                        island.Map,
                        tides,
                        preset.Water.ShallowMaxDepth,
                        WorldGenerator.WaterCost(preset.Pathfinding.CostShallowWater, preset.Pathfinding),
                        WorldGenerator.WaterCost(preset.Pathfinding.CostFloodedWater ?? 0, preset.Pathfinding))
                    : null,
                Clock = () => world.Tick,
            };
            world.Add(map);

            climate = options.Climate ?? preset.Climate.ClimateId;
            if (!content.WorldGen.Climates.ContainsKey(climate))
            {
                throw new InvalidDataException($"Unknown climate '{climate}' (content/climate).");
            }

            seaLevel = preset.Terrain.SeaLevel;
            wadingDepth = preset.Water.ShallowMaxDepth;
            sight = preset.Exploration;

            // Weather of the world's climate (B2 R13; the chosen one, else the preset's); worlds without a preset (placeholder) have none.
            // The weather is island-wide for now; its height drop stands for the mean height of the start cells.
            var startHeight = island.Starts.Count == 0 ? 0 : island.Starts.Sum(s => Math.Max(0, island.Map.Cell(s.X, s.Z).Height - preset.Terrain.SeaLevel)) / island.Starts.Count;
            dropPer100Height = preset.Climate.TemperatureDropPer100Height;
            startDropTenthC = -(dropPer100Height * startHeight / 100);
            weather = new Weather.WeatherSystem(
                content.WorldGen.Climates[climate],
                startDropTenthC,
                world.Calendar.Settings.TicksPerHour,
                world.Calendar.Settings.HoursPerDay,
                world.Seed)
            {
                ChosenClimate = options.Climate,
            };
            world.Add(weather);
        }

        // A1380 N1: the nature takt - growth by season and drought, influence sums for durability (R51).
        Nature.NatureSystem? nature = null;
        if (content.Nature is { } natureData && map is not null)
        {
            nature = new Nature.NatureSystem(natureData, world.Calendar.Settings.TicksPerHour, weather);
            map.Grown = nature.Grown;
            map.GrowthBetween = nature.GrowthBetween;
            world.Add(nature);
        }

        // B4b K4: the animal stocks scale what the animals leave behind; after the takt, so it reads them at its start.
        Nature.AnimalStockSystem? animals = null;
        if (content.Animals is { } animalData && nature is not null && map is not null)
        {
            animals = new Nature.AnimalStockSystem(tweaks.Apply(animalData), world.Calendar.TicksPerDay, BiomesOn(map.Map));
            nature.FactorOf = animals.FactorOf;
            nature.FactorsByBiome = animals.FactorsByBiome;
            world.Add(animals);
        }

        // A3091 (D4421): single animals as the visible representatives of the stocks near the inhabitants. Only when the data
        // name species; the watchers are set once the inhabitants exist (below).
        Nature.CreatureSystem? creatures = null;
        Func<IReadOnlyList<Nature.Watcher>> watchers = () => [];
        if (content.Creatures is { Species.Count: > 0 } creatureData && animals is not null && content.Animals is { } stockData && map is not null)
        {
            var onIsland = BiomesOn(map.Map);
            var biomesOf = stockData.Species.ToDictionary(
                s => s.Id,
                s => (IReadOnlyList<string>)[.. s.Biomes.Where(onIsland.Contains)],
                StringComparer.Ordinal);
            creatures = new Nature.CreatureSystem(creatureData, biomesOf, animals.StockOf, map.Map, map.CellSizeCm, world.Calendar.TicksPerDay, () => watchers())
            {
                TicksPerHour = world.Calendar.Settings.TicksPerHour,
            };
            world.Add(creatures);
        }

        // The air where an inhabitant stands (B2582, comfort zone): the island-wide weather's temperature, with
        // the height drop of the inhabitant's own cell in place of the one of the start cells. Integers only.
        // Worlds without a climate (placeholder) have no air temperature.
        // The weather's part of it is the same for everybody within a tick, so it is worked out once per
        // tick and main weather, not once per inhabitant.
        (long Tick, string Weather, int TemperatureTenthC)? islandAir = null;

        // With biome offsets (B5 R28) the air also depends on the cell's biome: one value per biome and tick.
        var biomeAir = new Dictionary<string, int>(StringComparer.Ordinal);
        (long Tick, string Weather) biomeAirAt = (-1, string.Empty);
        Air? AirAt(World w, Position at)
        {
            if (weather is null || map is null)
            {
                return null;
            }

            // A1393 PR2a: on the grid the position lies on - the start island or a reached region.
            var cellAt = map.GridAt(at);
            var cellDropTenthC = cellAt is { } cell
                ? -(dropPer100Height * Math.Max(0, cell.Grid.Cell(cell.X, cell.Z).Height - seaLevel) / 100)
                : startDropTenthC;

            // Biome offsets of the climate (B5 R28): then the temperature depends on the cell's biome as well.
            if (weather.HasBiomeTemperatures && cellAt is { } biomeCell)
            {
                if (biomeAirAt.Tick != w.Tick || !string.Equals(biomeAirAt.Weather, weather.Current, StringComparison.Ordinal))
                {
                    biomeAir.Clear();
                    biomeAirAt = (w.Tick, weather.Current);
                }

                var biome = biomeCell.Grid.BiomeAt(biomeCell.X, biomeCell.Z);
                if (!biomeAir.TryGetValue(biome, out var biomeTenthC))
                {
                    biomeTenthC = weather.TemperatureAt(w.Now, weather.Current, biome);
                    biomeAir[biome] = biomeTenthC;
                }

                return new Air(biomeTenthC - startDropTenthC + cellDropTenthC, weather.PrecipitationPermille > 0);
            }

            if (islandAir is not { } known || known.Tick != w.Tick || !string.Equals(known.Weather, weather.Current, StringComparison.Ordinal))
            {
                islandAir = known = (w.Tick, weather.Current, weather.TemperatureAt(w.Now, weather.Current));
            }

            return new Air(known.TemperatureTenthC - startDropTenthC + cellDropTenthC, weather.PrecipitationPermille > 0);
        }

        // A1625: the clothing reads the reached tech level; the milestones come a little later.
        MilestoneSystem? milestonesRef = null;
        var inhabitants = new InhabitantsSystem(content.InhabitantModel, actions, content.Brain, content.Gaits, objects, world.Calendar.Settings.TicksPerHour)
        {
            AirAt = AirAt,
            Looks = content.Appearance,
            Names = content.InhabitantNames,
            NamesBySex = content.InhabitantNamesBySex,
            Routes = map,

            // B2594: the weather lowers how far the inhabitants see (exploring and perceiving alike).
            Sight = new Sight(weather, content.Light, world),
            Knowledge = content.Knowledge,
            EventKinds = content.EventKinds,

            // B2687: using things together, judged by the world's truth (runtime types included).
            Combinations = content.Combinations.WithTruth(types),

            // Start clothing fits the season, the climate, the biome at the place and the tech level (F4).
            ClothingAt = (w, at) => new ClothingContext(
                w.Now.SeasonId,
                climate,
                map?.GridAt(at) is { } cell ? cell.Grid.BiomeAt(cell.X, cell.Z) : null,
                milestonesRef?.TechLevel ?? content.Inventions.Settings.TechLevel),
        };
        CheckNightTriggers(settings, content.Knowledge);

        // A1587 (B2804, D1161): the game's speed, the followed inhabitant and the AI's job time (logged commands) and
        // the day requests they allow per game hour (data: decider throughput), shared by the decider and the talks.
        var pace = new AiPace(world.Calendar.Settings.FastForwardFactors);
        var budget = new AiBudget(settings.Throughput, pace, world.Calendar);
        var decisions = new DecisionsSystem(settings, inhabitants, objects, actions, content.Brain, content.Vocabularies[VocabularyKind.Action], port, content.Inventions.Guard, displayLocale)
        {
            WeatherSource = weather,
            Perception = content.Perception, // A1691 (B5 R34/R35): outlines and where others were last seen
            Content = content.Objects,
            Knowledge = content.Knowledge,

            // A1487: questions wait for the night only where the night can answer them (a job port).
            NightAnswers = jobPort is not null && content.Knowledge.NightQuestions is not null,
            ValidateRequests = options.ValidateRequests,
            Budget = budget,
        };
        inhabitants.QuestionOpen = decisions.IsAskingAbout;

        // Cloud cover and exploring (B2-6 R14): islands only, the placeholder world has no cells to see.
        // The sight range is the preset's (its exploration section, the same values the start check uses).
        var exploration = map is null || sight is null ? null : new Simulation.Exploration.ExplorationSystem(sight, map, inhabitants, seaLevel);
        if (exploration is not null)
        {
            // The search is a step part of its own (IStepProbe), whoever asks: the routine or a request.
            inhabitants.FrontierOf = inhabitant =>
            {
                world.Probe?.Enter(Simulation.Exploration.ExplorationSystem.PartFrontier);
                var frontier = exploration.Frontier(inhabitant);
                world.Probe?.Leave(Simulation.Exploration.ExplorationSystem.PartFrontier);
                return frontier;
            };
        }

        var player = new Simulation.Player.PlayerSystem(content.GiftRules, content.Favor, content.Brain.Weights, content.Brain, inhabitants, objects, world.Calendar.Settings.TicksPerHour);
        decisions.RegisterCommand(Simulation.Player.PlayerSystem.PlaceGift, player.Check, player.Apply);
        // B3057 (A2812): the help counts towards the player like the voice, and frequent help weakens the own search.
        player.Clock = () => world.Tick;
        player.RelationStart = new Relation(content.Knowledge.RelationshipStart.Affection, content.Knowledge.RelationshipStart.Trust, content.Knowledge.RelationshipStart.Respect);
        if (content.GiftRules.Help is not null)
        {
            inhabitants.SearchFactor = player.SearchFactor;
        }
        decisions.RegisterCommand(Simulation.Player.PlayerSystem.MoveObject, player.CheckMove, player.ApplyMove);

        // Review GW3 #577: gifts and moved things land only where some inhabitant can walk.
        if (map is not null)
        {
            player.Reachable = to => inhabitants.All.Any(i => map.Connected(i.Position, to));
        }
        decisions.RegisterCommand(Simulation.Player.PlayerSystem.StartFavorCommand, player.CheckStartFavor, player.ApplyStartFavor);

        // The player's weather (B2-5 R13): a logged command that costs favour; start and end of storm and
        // drought go to the world's events.
        if (weather is not null)
        {
            weather.Report = inhabitants.Report;
        }

        var weatherIntervention = new Simulation.Player.WeatherIntervention(weather, player, inhabitants.Report);
        decisions.RegisterCommand(Simulation.Player.WeatherIntervention.SetWeather, weatherIntervention.Check, weatherIntervention.Apply);

        // The look epoch (B2-5 R16): the epochs count tech levels as numbers, the vocabulary gives their order.
        var lookEpoch = new Look.LookEpochSystem(content.LookEpochs, content.Inventions.ReachedTechLevel, options.DebugCommands, inhabitants.Report);
        decisions.RegisterCommand(Look.LookEpochSystem.SetLookEpoch, lookEpoch.Check, lookEpoch.Apply);
        decisions.RegisterCommand(Look.LookEpochSystem.DebugSetLookEpoch, lookEpoch.CheckDebug, lookEpoch.ApplyDebug);

        // One job port for all job systems: each receives only the outcomes of its own jobs (the invention
        // system takes the rest), and all write the world's one job log.
        var jobs = jobPort is null ? null : new JobRouter(jobPort);
        var inventions = new InventionSystem(content.Inventions, inhabitants, objects, types, content.Brain.Weights.PerceptionRadiusM, jobs?.Rest, displayLocale) { ValidateRequests = options.ValidateRequests, Knowledge = content.Knowledge };
        decisions.InventedName = typeId => inventions.Invention(typeId)?.Name;
        if (settings.OwnWorkInRequest == true)
        {
            // A3322 (D4921): whoever built a thing knows that it did, what for and whether it has tried it.
            inventions.KeepsMakers = true;
            decisions.OwnWorkOf = inventions.OwnWorkOf;
        }

        // A1750 (B2768): an old request keeps only its fingerprint (the save and the memory stay small).
        var fullRequestTicks = settings.RequestLogFullHours is { } fullHours ? (long)fullHours * world.Calendar.Settings.TicksPerHour : (long?)null;
        decisions.Log.FullRequestTicks = fullRequestTicks;
        inventions.Log.FullRequestTicks = fullRequestTicks;
        inhabitants.InventionNameKnownTo = inventions.NameKnownTo;

        // Memory (B4a R5): what the inhabitants remember comes from the core's events, by data; the compute
        // night condenses it and guesses at open questions (dormant without a job port).
        var memory = new MemoryRecorder(content.Knowledge.Memory, inhabitants, objects, actions);
        inhabitants.Reported += memory.Observe;
        // B2687 K2: what comes of things put together beyond the combination rules; its jobs go through the
        // same router and into the same job log as the inventions'.
        var processes = content.Processes is { } processRules
            ? new ProcessSystem(processRules, types, objects, inhabitants, jobs, inventions.Log, content.Inventions.Settings.JobPriority, displayLocale)
            {
                ValidateRequests = options.ValidateRequests,
                Implied = [.. content.Inventions.Settings.ImpliedProperties],
                LeavesBehind = LeavesBehindOf(content),
            }
            : null;
        if (processes is not null)
        {
            inhabitants.Processing = processes.Try;
        }

        // B2598, A1583/A1625: the world's milestones, recognised from what is made; the tech level rises with them.
        var milestones = new MilestoneSystem(content.Milestones, content.Inventions.TechLevels, content.Inventions.Settings.TechLevel, types, objects, inhabitants, content.Processes is null ? null : rule => content.Processes.ProcessOf(rule));
        milestonesRef = milestones;
        inventions.Milestones = milestones;
        inventions.RootOf = typeId => processes?.RootOf(typeId);
        if (processes is not null)
        {
            processes.Milestones = milestones;
        }

        milestones.TechLevelRaised += level => lookEpoch.ReachedTechLevel = level;

        // B2687 K3: burning things burn down or go out in the rain, and warm the air around them.
        // B5-10: wet things do not burn, fire takes hold of dry fuel near it, ash remains (island worlds: drying needs the nature takt).
        var fire = new FireSystem(content.Objects, objects, typeId => processes?.RootOf(typeId), world.Calendar.Settings.TicksPerHour)
        {
            AirAt = AirAt,
            Settings = map is null ? null : content.Fire,
            Nature = nature,
            WindAt = weather is null ? null : weather.WindAt,
            WeatherNow = weather is null ? null : () => weather.Current,
            HeatRaise = content.Processes?.HeatRaise is { Count: > 0 } raise ? [.. raise] : null,
        };
        inhabitants.HeatAt = fire.HeatAt;
        // A3231 (GWTL #55389): a sleep place by a fire only while it burns - not gone out, not only embers.
        inhabitants.WarmsNow = thing => !fire.IsEmbers(thing.Id) && fire.HeatFrom(thing.Position).Any(p => p.Thing.Id == thing.Id && p.TenthC > 0);

        // D711 section 5 (plan D1008 H1): things wear away by material class; the island's things are there
        // already, so they get their seeded age; what comes later is watched from its spawn.
        // Only on islands, like the nature takt: a placeholder world has no regrowth to make up for what spoils.
        var durability = content.Durability is { } durabilityData && map is not null
            ? new DurabilitySystem(durabilityData, objects, world.Calendar.Settings.TicksPerHour, world.Seed, nature) { GrowsInPlace = map is null ? null : map.GrowsInPlace }
            : null;
        if (durability is not null && map is not null)
        {
            // AK1a: a picked fruit ages from the pick, the same in a loaded world.
            map.LeftPlace += durability.LeftPlace;

            // A1576 (D1008 H2): use wears things, quality stretches a made thing's life, its end is told.
            durability.QualityOf = inventions.QualityOfBuilt;

            // A1382 S2: a storm wears what was built.
            durability.WeatherNow = weather is null ? null : () => weather.Current;
            durability.MakerOf = typeId => inventions.Builds.FirstOrDefault(b => string.Equals(b.TypeId, typeId, StringComparison.Ordinal))?.InhabitantId ?? inventions.Invention(typeId)?.InhabitantId;
            durability.Report = inhabitants.Report;
            inhabitants.Reported += durability.Observe;
        }

        // B2700: a burning thing's heat level for processing - put together with it, or within the action's partner reach.
        if (processes is not null && content.Processes is { } heatTable)
        {
            processes.HeatOf = thing => fire.HeatLevelOf(thing, heatTable.HeatLevels);
            processes.HeatNear = (at, action) => fire.HeatLevelNear(at, actions.HasTiming(action) ? actions.Timing(action).PartnerReachM : 0, heatTable.HeatLevels);
        }

        // A1379: fuel into a fire; how warm it feels goes into the request; a fire's end is seen by those near.
        decisions.TakesFuel = fire.TakesFuel;
        decisions.SleepPlacesFor = who => inhabitants.SleepPlaceTargets(world, who); // A3231: the routine's sleep places, for the decider
        decisions.RememberedPlacesFor = (who, below, most) => inhabitants.RememberedTargets(world, who, below, most); // A3266: the routine's, for the decider
        decisions.StillRemembered = (who, thingId) => inhabitants.StillRemembered(world, who, thingId);
        decisions.HelpInSight = (who, things, needs, below, possible) => inhabitants.HelpInSight(world, who, things, needs, below, possible); // A3327
        inhabitants.Feeding = (w, _, fireId, fuelId) => fire.Feed(w, fireId, fuelId);
        inhabitants.ComfortLevels = content.Vocabularies.TryGetValue(VocabularyKind.Comfort_level, out var comfortLevels)
            ? [.. comfortLevels.Entries.Select(e => e.Id)]
            : null;
        fire.Ended = (w, thing, how) =>
        {
            foreach (var seer in inhabitants.All.ToList())
            {
                var sight = inhabitants.SightRadiusMAt(seer.Position); // A1689: the light where the seer stands
                var dx = seer.Position.X - thing.Position.X;
                var dz = seer.Position.Z - thing.Position.Z;
                if ((dx * dx) + (dz * dz) <= sight * sight)
                {
                    inhabitants.Report(new WorldEvent(how, w.Tick, seer.Id, null, thing.Id) { TargetType = thing.TypeId });
                }
            }
        };

        // B5 R45: wet fuel does not burn in a combination either (spark and wet grass).
        inhabitants.Lacks = fire.Lacks;
        if (nature is not null && map?.Map.Hydrology is { } hydrology)
        {
            // A1380 N4 (R11): a spring or stream bank that ran dry lacks its water (drinking brings nothing); one beside a lake
            // keeps it when the data say so. Wet fuel still lacks its burning (B5 R45).
            var water = content.Objects.PropertyVocabulary.Contains("drinkable") ? "drinkable" : null;
            // A1393 PR2a: on a reached region by its own waters.
            bool BesideLake(Position at) => map.GridAt(at) is { } c && (c.Region < 0 ? hydrology : c.Grid.Hydrology) is { } waters && new[] { (1, 0), (-1, 0), (0, 1), (0, -1), (0, 0) }
                .Any(d => c.Grid.Contains(c.X + d.Item1, c.Z + d.Item2) && (waters.Feature(c.X + d.Item1, c.Z + d.Item2) & GlassWorld.Simulation.Map.WaterFeature.Lake) != 0);
            inhabitants.Lacks = (w, thing, property) => fire.Lacks(w, thing, property)
                || (string.Equals(property, water, StringComparison.Ordinal) && nature.RunDry(thing.TypeId, w.Tick) && !(nature.LakeEdgesLast && BesideLake(thing.Position)));
        }

        // B5 R47: what the inhabitants feel near fire (a big fire close by) drives their mood by the data.
        // B5 R31: too cold / too warm from the comfort level, by the data.
        inhabitants.RestPlace = content.Body?.RestPlace; // A1690 (R48): resting places are rated
        inhabitants.Feels = (inhabitant, sensation) => fire.Feels(inhabitant.Position, sensation) || inhabitants.FeelsComfort(world, inhabitant, sensation)
            || inhabitants.RestsWell(world, inhabitant, sensation)
            || creatures?.Feels(inhabitant.Position, sensation) == true // A3091: near an animal, by the data
            || creatures?.FeelsAfterContact(inhabitant.Id, sensation, world.Tick) == true // A2805: after a push
            || (sensation == "dark" && inhabitants.Sight.DarkAt(inhabitant.Position)); // A1689 (R36): dark where it is
        inhabitants.Sight.SourcesAt = fire.LightAt; // A1689 (R44): fires light the place around them

        // A3091: the animals appear and go only where no inhabitant sees (the light where it stands, A1689).
        watchers = () => [.. inhabitants.All.Select(i => new Nature.Watcher(i.Position, inhabitants.SightRadiusMAt(i.Position), i.Id, inhabitants.IsAsleep(i)))];
        if (creatures is not null)
        {
            creatures.Pushed = inhabitants.Report; // A2805: the body's complaints may take a push up (on_events)
            var seenBy = creatures;
            decisions.AnimalsWithin = (at, radius) => [.. seenBy.All // A2805 PR3: what the asker sees goes into its request
                .Select(c => (c.Id, c.Species, At: seenBy.PositionOf(c), c.Fleeing))
                .Where(c => Math.Sqrt(((c.At.X - at.X) * (c.At.X - at.X)) + ((c.At.Z - at.Z) * (c.At.Z - at.Z))) <= radius)];
            // A2806: an action aimed at an animal (feed) finds it by its id while it is here.
            inhabitants.CreatureAt = id => seenBy.Find(id) is { } animal ? (seenBy.PositionOf(animal), animal.Species, animal.Fleeing) : null;
            inhabitants.AnimalActed = seenBy.Acted; // A2806: feeding makes a tameable species trusting, collect takes what is ready
            decisions.AnimalAccepts = (action, asker, id) => seenBy.Accepts(action, asker.Id, id, property => inhabitants.HoldsWith(asker, property));
            seenBy.ProductNear = (type, at, radius) => objects.All.Any(o => o.TypeId == type && Math.Abs(o.Position.X - at.X) <= radius && Math.Abs(o.Position.Z - at.Z) <= radius
                && (((o.Position.X - at.X) * (o.Position.X - at.X)) + ((o.Position.Z - at.Z) * (o.Position.Z - at.Z))) <= radius * radius);
            seenBy.LayProduct = (type, at) => objects.Spawn(type, at).Id; // A2806 PR3: eggs, wool, dung beside the animal
            seenBy.ClearProduct = (id, at) => objects.TryGet(id, out var thing) && objects.HeldBy(id) is null
                && Math.Abs(thing.Position.X - at.X) < 1e-9 && Math.Abs(thing.Position.Z - at.Z) < 1e-9 && objects.Remove(id); // PR3b: untouched, it goes
            var groupOf = (content.Nature?.Types ?? []).GroupBy(t => t.Type, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Group, StringComparer.Ordinal);
            var growth = (content.Nature?.Groups ?? []).ToDictionary(g => g.Id, StringComparer.Ordinal);
            seenBy.InSeason = (type, season) => !groupOf.TryGetValue(type, out var group) || !growth.TryGetValue(group, out var g)
                || g.Seasons.FirstOrDefault(s => s.Season == season) is not { } inSeason || inSeason.Permille > 0; // PR3b: no eggs in winter
        }
        fire.Caught = (w, thing, burning) =>
        {
            foreach (var seer in inhabitants.All.ToList())
            {
                var sight = inhabitants.SightRadiusMAt(seer.Position); // A1689: the light where the seer stands
                var dx = seer.Position.X - burning.Position.X;
                var dz = seer.Position.Z - burning.Position.Z;
                if ((dx * dx) + (dz * dz) <= sight * sight)
                {
                    inhabitants.Report(new WorldEvent(FireSystem.CaughtFire, w.Tick, seer.Id, null, burning.Id) { TargetType = burning.TypeId, Detail = thing.TypeId });
                }
            }
        };

        var nightJobs = new Night.NightJobsSystem(content.Knowledge, content.Inventions.Build.NightPhases, types.PropertyVocabulary, content.Inventions.Guard, inhabitants, decisions, jobs, inventions.Log, displayLocale) { ValidateRequests = options.ValidateRequests, Truth = types };

        // A1766 (B2789): the night queue of the day mode night_only - holds the data's job kinds by day at the job
        // router and sends them when the compute night begins.
        var nightQueue = new Night.NightQueueSystem(content.NightQueue, jobs, world, nightJobs.IsNightNow, nightJobs.NightBegins);
        var chronicle = new ChronicleSystem(content.Chronicle);
        inhabitants.Reported += chronicle.Observe;

        // The day's narrative in the computing night (B8 R10, A1355): names as the chronicle shows them.
        var chronicleNight = new Night.ChronicleNightSystem(content.Chronicle, chronicle, inhabitants, nightJobs.NightBegins, content.Inventions.Guard, jobs, inventions.Log, displayLocale)
        {
            ValidateRequests = options.ValidateRequests,
            TargetName = (id, locale) => (inventions.Invention(id) ?? (objects.TryGet(id, out var thing) ? inventions.Invention(thing.TypeId) : null)) is { } invention
                ? (locale.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? invention.Name.En : invention.Name.De)
                : null,
        };

        // Each inhabitant's diary (TL #20472): presentation-only history, saved but not a world system (not hashed).
        var diary = new InhabitantDiary(content.InhabitantModel.Diary, inhabitants, objects);
        inhabitants.Reported += diary.Observe;

        // The learning log per game day (A1620, B2685): reads along like the diary; no world state.
        var learningLog = content.LearningLog is { Enabled: true } log ? new LearningLog(log.Kinds.Select(k => k.Event), inhabitants, objects) : null;
        if (learningLog is not null)
        {
            inhabitants.Reported += learningLog.Observe;
        }
        var skills = new SkillRegister(content.InhabitantModel.Skills, content.InhabitantModel.SkillRules, content.SkillPractice);

        // Skill levels per inhabitant (B5 part): finished actions practise their skills.
        var skillLevels = new SkillLevelsSystem(content.SkillLevels, skills, world.Seed, world.Calendar.TicksPerDay);

        // A built thing's quality comes from the builder's skill (A1376, D827 R19).
        inventions.SkillOf = skillLevels.Level;
        // A1384 (R38): the tool value of a catalog type (params.tool_value_permille).
        inventions.ToolValueOf = t => content.Objects.Contains(t) ? content.Objects.Params(t).ToolValuePermille : null;
        inventions.WorldSeed = world.Seed;
        inhabitants.SkillLevel = skillLevels.Level; // A1533: fire by friction works by the actor's skill
        inhabitants.Reported += skillLevels.Observe;
        inhabitants.Practise = skillLevels.Practise; // A1384: a rule's try practises its skill (fire by friction)

        // A stuck building asks the decider what to do (A1373 step 2, D850): the core offers, the decider chooses.
        inventions.Escalate = (w, inhabitantId, typeId, _) => decisions.AskBuildStuck(w, inhabitantId, typeId);

        // A1373 (D827 R15): where to build - the map finds free places, the decider chooses among them.
        if (map is not null)
        {
            inventions.FindSites = map.FreeSites;
        }

        inventions.AskSite = decisions.AskBuildSite;
        decisions.SiteOptions = inventions.SiteOptionsOf;
        decisions.SitePlaces = inventions.SitePlacesOf;
        decisions.SiteAnswered = inventions.SiteAnswered;

        // A1498 (B2828): nobody lies down in the water - the map knows where dry ground is.
        if (map is not null)
        {
            inhabitants.DryGroundNear = map.DryGroundNear;
        }

        inventions.EscalationOpen = decisions.IsAskingAboutBuilding;
        decisions.StuckOptions = inventions.EscalationOptionsOf;
        decisions.StuckContext = inventions.StuckOf;
        decisions.StuckAnswered = inventions.EscalationAnswered;

        // A leisure question needs none of the pressing needs below the data's value (B2663).
        decisions.PressingNeeds = content.InhabitantModel.Needs.Where(n => n.NeglectBelow > 0).Select(n => n.Id).ToHashSet(StringComparer.Ordinal);

        // New needs of an approved invention (A1372, TL B2658): bound to its type, gained on first use.
        var needs = new NeedRegister(content.InhabitantModel.Needs, content.InhabitantModel.NeedRules, world.Calendar.TicksPerDay);
        inhabitants.RuntimeNeeds = needs;

        // New skills of an approved invention enter the register right away (refused ones are dropped, the invention stays).
        inhabitants.Reported += e =>
        {
            if (e.Kind == InventionSystem.Invented && e.TargetId is { } typeId)
            {
                foreach (var need in inventions.NeedsOf(typeId))
                {
                    if (needs.Add(need, typeId) is { } refused)
                    {
                        inhabitants.Report(new WorldEvent(NeedRegister.NeedRefused, e.Tick, e.InhabitantId, null, typeId) { Detail = refused });
                    }
                }

                foreach (var ability in inventions.AbilitiesOf(typeId))
                {
                    if (skills.Add(ability, typeId) is { } reason)
                    {
                        inhabitants.Report(new WorldEvent(SkillRegister.SkillRefused, e.Tick, e.InhabitantId, null, typeId) { Detail = reason });
                    }
                }
            }
        };
        // Texts wear by the weather (GW1 #95 wires the weather system before writing).
        var writing = new Writing.WritingSystem(content.Writing, objects, weather, world.Calendar.Settings.TicksPerHour, world.Calendar.TicksPerDay)
        {
            Inhabitants = inhabitants,
            PerceptionRadiusM = content.Brain.Weights.PerceptionRadiusM,

            // A1357: who can read learns in passing; an author it keeps no relationship with counts as the knowledge start.
            Skills = skillLevels,
            Held = new Writing.HeldByInhabitants(inhabitants, objects),
            AuthorStart = new Relation(content.Knowledge.RelationshipStart.Affection, content.Knowledge.RelationshipStart.Trust, content.Knowledge.RelationshipStart.Respect),
        };

        // A1357 part 2: write and read are offered where they can work, show what would be written, and end in the
        // writing system (after the inhabitants, in the same tick).
        inhabitants.Reported += writing.Observe;
        decisions.OffersFor = writing.Offers;
        decisions.WriteTopic = (asker, action) => action == writing.WriteAction ? writing.BeliefToWrite(asker) : null;
        var mailbox = new Simulation.Player.MailboxSystem(content.MessageKinds, inhabitants, player, world.Calendar.Settings.TicksPerHour)
        {
            // A builder's knock calms down once it is no longer stuck (A1602).
            StillStuck = (who, type) => inventions.Builds.Any(b => b.InhabitantId == who && b.TypeId == type && b.NeedsHelp),
        };
        decisions.RegisterCommand(Simulation.Player.MailboxSystem.Acknowledge, mailbox.Check, mailbox.Apply);

        // The player's favourites (B6 R19): the player's own marks, never part of a request to the AI.
        var favourites = new Simulation.Player.FavouritesSystem(inhabitants)
        {
            // One who has died may be marked from its memory page as long as the chronicle names it (A1565) - as the
            // inhabitant of an entry, which is always an inhabitant (its own death at least); a target may be a thing
            // or a type and must not count (review GW1 #291).
            Remembered = id => chronicle.Since(0).Any(r => r.InhabitantId == id),
        };
        decisions.RegisterCommand(Simulation.Player.FavouritesSystem.Mark, favourites.Check, favourites.Apply);
        decisions.RegisterCommand(Simulation.Player.FavouritesSystem.Unmark, favourites.Check, favourites.Apply);

        // Talking with an inhabitant (B6 R13): the AI port is set by the game, the core decides.
        var expressions = content.Vocabularies[VocabularyKind.Expression].Entries.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        var conversation = new Simulation.Player.ConversationSystem(content.Conversation, content.Knowledge, inhabitants, player, decisions, content.Inventions.Guard, expressions, displayLocale, world.Calendar.Settings.TicksPerHour) { Diary = diary, ValidateRequests = options.ValidateRequests };
        conversation.PropertyKnown = objects.Catalog.PropertyVocabulary.Contains;
        // A1805: an action of the world (a reserved word does not exist yet, B9 R26).
        var worldActions = content.Vocabularies[VocabularyKind.Action].Entries.Where(e => e.Reserved != true).Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        conversation.ActionKnown = worldActions.Contains;
        inhabitants.Reported += conversation.Observe;
        decisions.RegisterCommand(Simulation.Player.ConversationSystem.SendText, conversation.Check, conversation.Apply);

        // A1735 (B2782): a talk between two inhabitants - one dialogue job when a talking action starts, its turns
        // become said events; no effect on the world. Dormant without a job port or without the data's block.
        // A1568 (B2757): by day in night_only the decider is asked nothing either - the day runs on the core alone.
        decisions.Quiet = () => nightQueue.HoldsNow;

        var dialogue = new DialogueSystem(content.Conversation.Dialogue, content.Knowledge, inhabitants, content.Inventions.Guard, expressions, jobs, inventions.Log, world.Seed, world.Calendar.Settings.TicksPerHour, displayLocale)
        {
            ValidateRequests = options.ValidateRequests,
            PerceivedTypes = decisions.PerceivedTypes,
            Budget = budget,
            // D1119 §5: by day in night_only a talk has no words (it belongs to its moment, it is not queued).
            Quiet = () => nightQueue.HoldsNow,
        };

        // The mailbox after the chronicle (agreed order): help_needed is reported by the player system earlier in the tick.
        // The look epoch last: it stays out of the hash while the world is in its first epoch.
        // Exploration right after the inhabitants: who has moved in a tick looks around in the same tick.
        world.Add(objects).Add(budget).Add(decisions).Add(inhabitants);
        if (exploration is not null)
        {
            world.Add(exploration);
        }

        // The night jobs right after the inventions: both stay out of the hash while they hold nothing.
        world.Add(player).Add(inventions).Add(nightJobs).Add(nightQueue);
        if (processes is not null)
        {
            // Out of the hash while it holds nothing (worlds that never process keep their hashes).
            world.Add(processes);
        }

        // Out of the hash while nothing burns.
        world.Add(fire);

        // A1578 (B4b K5): digging into the island's underground; after the inhabitants, so a dig ends and applies in one tick.
        DiggingSystem? digging = null;
        if (content.Digging is { } diggingData && map is not null)
        {
            digging = new DiggingSystem(diggingData, objects, map, heightUnitMm, world.Seed,
                id => inhabitants.TryGet(id, out var who) ? (who.Position, who.Held is { } held && objects.TryGet(held, out var thing) ? thing.TypeId : null) : null,
                inhabitants.Report);
            inhabitants.Reported += digging.Observe;
            var ground = digging;
            decisions.HereRefusal = (who, action) => string.Equals(action, diggingData.Action, StringComparison.Ordinal) ? ground.Refusal(who.Id) : null; // A3221
            digging.TicksPerHour = world.Calendar.Settings.TicksPerHour; // A1460: overgrowing on the full hour
            world.Add(digging);
        }

        // A1393 PR2b (B9 R23): crossing the water; after the inhabitants, so the end of setting out and the first stretch fall in
        // one tick. The core's rule holds for the routine, the decider's options and the doing alike.
        Map.CrossingSystem? crossing = null;
        if (content.Crossing is { } crossingData && map is not null)
        {
            var regionSize = content.WorldGen.Presets.TryGetValue(map.Island.PresetId, out var crossingPreset) ? crossingPreset.Neighbours.RegionGridCells : null;
            crossing = new Map.CrossingSystem(crossingData, objects, types.HasProperty, map, inhabitants, () => weather?.Current, regionSize, world.Calendar.Settings.TicksPerHour, content.Gaits.Data.WalkMPerTick);
            inhabitants.Reported += crossing.Observe;
            inhabitants.Aboard = crossing.Aboard;
            inhabitants.Refusal = (_, who, action, thing, at) => crossing.Refusal(who, action, thing, at);
            inhabitants.FruitlessKey = crossing.FruitlessKey;
            decisions.ThingRefusal = (who, action, thing) => crossing.Refusal(who, action, thing, thing?.Position ?? who.Position);
            world.Add(crossing);
        }

        // A1393 PR3 (B9 R24, B3101): what newcomers and island groups know from home, strangers' start, and newcomers over a
        // connection the inhabitants made (only with the population data's blocks).
        var origins = content.Population?.OriginKnowledge is { } fromHome
            ? new HomeKnowledge(fromHome.Types, fromHome.Properties, fromHome.Confidence, content.WorldGen.Spawns.Spawns.Select(s => (s.Biome, s.ObjectType)), types.HasProperty)
            : null;
        if (content.Population?.Strangers is { } strangers)
        {
            inhabitants.StrangerStart = new Relation(strangers.Affection, strangers.Trust, strangers.Respect);
        }

        ArrivalSystem? arrival = null;
        if (content.Population is { Arrival: not null } populationData && crossing is not null && map is not null)
        {
            arrival = new ArrivalSystem(populationData, map, inhabitants, crossing) { KnowFromHome = origins is null ? null : origins.Teach };
            world.Add(arrival);
        }

        // A1393 PR4 (B9 R21): settlements - founded and joined by the inhabitants' own choice; the core's rule for the routine,
        // the decider's options and the doing (only with the data and a map).
        SettlementSystem? settlements = null;
        if (content.Settlements is { } settlementData && map is not null)
        {
            settlements = new SettlementSystem(settlementData, map, inhabitants, objects, world) { Aboard = crossing is null ? null : crossing.Aboard };
            inhabitants.Reported += settlements.Observe;
            inhabitants.TargetRefusal = settlements.Refusal;
            var thingRefusal = decisions.ThingRefusal;
            decisions.ThingRefusal = (who, action, thing) => thingRefusal?.Invoke(who, action, thing) ?? (thing is null ? settlements.Refusal(who, action, null) : null);
            decisions.SettlementOf = settlements.SettlementOf;
            world.Add(settlements);
        }

        // B5-11 (R29/R30): rain wets, wet cools, the sun warms where no shade falls - islands only (weather and map).
        BodySystem? body = null;
        if (content.Body is { } bodyData && map is not null && weather is not null)
        {
            var bodyWeather = weather;

            // A1793: a cell with water wets who stands in it - a sea cell only while the tide covers it (review GW2
            // #518: the flats the ebb leaves dry do not wet; the same rule as the tide's walk layer). The depth in height
            // units now, null out of the water.
            int? WaterOver(Position at)
            {
                if (map.GridAt(at) is not { } on || on.Grid.Cell(on.X, on.Z) is not { Water: not WaterKind.None } cell)
                {
                    return null;
                }

                if (cell.Water != WaterKind.Salt || map.Tides is not { Active: true } tides)
                {
                    return cell.WaterDepth;
                }

                var depth = cell.WaterDepth + tides.LevelUnitsAt(world.Tick);
                return depth > 0 ? depth : null;
            }

            body = new BodySystem(bodyData, inhabitants, objects, content.Objects, world.Calendar.Settings.TicksPerHour)
            {
                AirAt = AirAt,
                CloudPermille = w => bodyWeather.Read(w).CloudPermille,
                WindAt = bodyWeather.WindAt,
                HeatFrom = fire.HeatFrom,

                // A1731: the reflex steps back only where one can walk - A1502: and not into a trunk or a rock.
                Walkable = (from, to) => map.Connected(from, to) && map.KeepsOut(from, to),

                InWater = at => WaterOver(at) is not null,
            };

            // A2839 (D3723 B14): the place memory is read by the decider - its request lists the places it remembers.
            decisions.FeltPlacesNear = body.FeltPlacesNear;
            inhabitants.FeltPlacesOf = body.FeltPlacesNear; // A3231: a place it slept well at as a place to sleep (its own experience)
            decisions.FeltRoundToM = bodyData.FeltPlaces?.InRequest?.RoundToM ?? 1;

            // A2403: a hot thing lying in water cools fast - the same water as for the body.
            if (processes is not null)
            {
                processes.InWater = body.InWater;
            }
            inhabitants.BodyTenthC = body.FeltTenthC;
            inhabitants.Sheltered = inhabitant => body.ShelteredNow(inhabitant.Position); // A1690: the things as they are now (asked before the body's step)
            inhabitants.WetPermilleOf = body.WetPermille; // A1690 (R48): a resting place is rated dry only when one is dry
            if (bodyData.Climbing is { } climbing)
            {
                // D1105 H3b: climbing what gives grip; the decider is offered it only where it can mean something.
                body.AboveCm = map.AboveCm;
                body.PlantOf = map.PlantOf;
                body.ReachCmOf = inhabitants.HandReachCm;
                inhabitants.ClimbRefusal = body.ClimbRefusal;
                inhabitants.UpCm = body.UpCm;
                decisions.OffersOn = (action, thing) => !string.Equals(action, climbing.Action, StringComparison.Ordinal) || body.CarrierOf(thing) is not null;
            }

            inhabitants.ShelteredAt = body.Sheltered;
            inhabitants.StaySheltered = bodyData.StaySheltered;
            inhabitants.ShelterProperty = bodyData.Wetness.ShelterProperty;
            var wetFrom = bodyData.Wetness.WetFromPermille ?? 1;
            var wetBody = body;
            decisions.IsWet = inhabitant => wetBody.WetPermille(inhabitant.Id) >= wetFrom;

            // A3316: how deep it stands in water - deep above the depth of the map one wades in; nobody aboard stands in it.
            decisions.WaterDepthOf = inhabitant => inhabitants.Aboard?.Invoke(inhabitant.Id) == true || WaterOver(inhabitant.Position) is not { } depth ? null
                : depth > wadingDepth ? DecisionsSystem.DeepWater : DecisionsSystem.ShallowWater;
            world.Add(body);
        }

        if (map is not null)
        {
            // D1105 H2: the decider sees how high a thing hangs (a fruit in the crown); H3: the core checks the reach.
            decisions.AboveCm = map.AboveCm;
            inhabitants.AboveCm = map.AboveCm;

            // A3321: with a long stiff thing in the hand one gets further up; what it gets at falls.
            inhabitants.Fell = map.Fell;
            inhabitants.LengthCmOf = typeId => inventions.LongestCmOf(typeId)
                ?? ((content.Objects.Contains(typeId) ? typeId : processes?.RootOf(typeId)) is not { } root ? null
                    : content.Objects.Contains(root) ? content.Objects.Params(root).LengthCm : inventions.LongestCmOf(root));
        }

        // D1017 G1: knowledge fades when it is not used (data: knowledge forgetting); out of the hash while nothing faded.
        var forgetting = new ForgettingSystem(content.Knowledge.Forgetting, inhabitants, objects, world.Calendar.TicksPerDay);
        world.Add(forgetting);

        // A1343 8c: the daily census for the statistics tab (data: world/population.json census).
        Inhabitants.CensusSystem? census = null;
        if (content.Population?.Census is { } censusData)
        {
            census = new Inhabitants.CensusSystem(inhabitants, () => inventions.Inventions.Count, world.Calendar.TicksPerDay, censusData.DaysKept, types.HasProperty);
            inhabitants.Departing += census.NoteDeparting;
            world.Add(census);
        }

        // A2405 (D1077 G3): what each inhabitant does, counted per field and day; the life record and callings (data: skills/fields.json career).
        ActivitiesSystem? activities = null;
        if (content.ActivityFields is { Career: not null } fieldsData)
        {
            var processTable = content.Processes;
            activities = new ActivitiesSystem(fieldsData, inhabitants, world.Calendar.TicksPerDay)
            {
                ProcessOfRule = rule => processTable?.ProcessOf(rule),
            };
            world.Add(activities);
            var counted = activities;
            decisions.LifeOf = id => (counted.CallingsOf(id), counted.LifeOf(id));
            nightJobs.Activities = counted;

            // A2410: what a calling does - in the skill its field names: a base level, learning faster, and a master near
            // lets others learn faster (positions as the core has them now).
            skillLevels.CallingEffect = counted.Effect;
            skillLevels.HasCalling = counted.HasCallingFor;
            skillLevels.MasterNear = (learner, skill, radius) => inhabitants.TryGet(learner, out var who)
                && inhabitants.All.Any(o => o.Id != learner && counted.HasCallingFor(o.Id, skill)
                    && ((o.Position.X - who.Position.X) * (o.Position.X - who.Position.X)) + ((o.Position.Z - who.Position.Z) * (o.Position.Z - who.Position.Z)) <= radius * radius);
        }

        AgingSystem? agingSystem = null;
        Family.FamilySystem? familySystem = null;
        // B9 R1: inhabitants age (data: life/aging.json) - after the core systems; the phase decides which actions the
        // decider may offer.
        if (content.Aging is { } agingData)
        {
            var aging = new AgingSystem(agingData, inhabitants, world.Seed, world.Calendar.TicksPerDay, world.Calendar.TicksPerSeason * world.Calendar.Settings.Seasons.Count / (double)world.Calendar.TicksPerDay);
            world.Add(aging);
            agingSystem = aging;
            decisions.ActionAllowed = aging.Allows;
            inhabitants.PhaseAllows = aging.Allows; // A1390 PR4: the routine keeps to the life phase as well (a baby sleeps and rests)
            inhabitants.LearnsFromWords = aging.LearnsFromWords; // A3220: no knowledge from words in the phases the data say so
            decisions.Decides = aging.Decides; // A1390 PR4: nobody asks the decider for a baby
            inhabitants.Signs = new SignRules(agingData) is { Any: true } signs ? signs : null; // A3220: what others see of who lacks something
            inhabitants.Crying = agingData.Crying is { } crying ? new CryingRules(crying) : null; // A3324: need in the sleep of the small ones
        }

        // A1390 (B9 R7, R25): the family frame - romantic actions only between those who may court and are not close kin,
        // a wish for a child not offered at the population cap.
        inhabitants.NicknameRules = content.Family?.Nicknames; // A3176 (B2572, R11.3): feature nicknames for strangers
        if (content.Family is { } familyData)
        {
            var tree = new Family.FamilyTreeView(inhabitants, world.Calendar.TicksPerDay, () => familySystem?.Births ?? []);
            var family = new Family.FamilyRules(familyData, content.Population, tree);
            var stageAllows = decisions.ActionAllowed;
            decisions.ActionAllowed = (who, action) => stageAllows?.Invoke(who, action) != false && family.MayOffer(who, action, inhabitants.All.Count());
            decisions.Refusal = family.RefusalOf;
            familySystem = new Family.FamilySystem(family, inhabitants, decisions, world.Calendar.Settings.TicksPerHour, world.Calendar.TicksPerDay)
            {
                FreeToLie = inhabitants.FreeToLie, // A3173/A3185: the newborn on a free spot, never in a rock
                Sheltered = body is null ? null : body.Sheltered, // A3185: a sheltered parent's newborn keeps the shelter
                BiomeAt = at => map?.GridAt(at) is { } cell ? cell.Grid.BiomeAt(cell.X, cell.Z) : null, // A3213: soft ground preferred

                // A3213 (GWTL #54822): never in water - above the high-water line (sea level plus the highest tide, as world
                // generation's dry beach) and no fresh water. Without a map (placeholder world) everywhere is dry.
                Dry = map is { } dryMap ? at => dryMap.GridAt(at) is { } dry && dry.Grid.Cell(dry.X, dry.Z) is { Water: WaterKind.None } ground
                    && ground.Height * 10 > (seaLevel * 10) + (dryMap.Tides is { Active: true } high ? high.HighestLevelTenths : 0) : null,
            };
            world.Add(familySystem);
            if (familyData.Child?.RetreatHours is not null)
            {
                // A3158 (B9 R28): before a birth the two may retreat to a shelter (routine lines with when_expecting) - retreated.
                var expecting = familySystem;
                expecting.IsShelter = id => inhabitants.ShelterProperty is { } shelter && objects.TryGet(id, out var thing) && objects.Catalog.HasProperty(thing.TypeId, shelter);
                inhabitants.ExpectsSoon = who => expecting.ExpectsSoon(who.Id, world.Tick);
            }
        }
        // A1392 PR1 (B9 R15): the one place where a life ends - after long fading (or old age), never otherwise.
        Inhabitants.LifeEndSystem? lifeEnd = null;
        if (content.Death is { } deathData)
        {
            lifeEnd = new Inhabitants.LifeEndSystem(deathData, inhabitants, agingSystem, world.Calendar.Settings.TicksPerHour, world.Calendar.TicksPerDay)
            {
                LayDown = (type, at) => objects.Spawn(type, at),
                TakeAway = id => objects.Remove(id),
                Near = (at, m) =>
                {
                    var near = new List<Objects.WorldObject>();
                    objects.Within(at, m, near);
                    return near;
                },
            };

            // A3223 PR A2: who knew a dead one's name keeps calling it so (remembered inhabitants).
            var deaths = lifeEnd;
            decisions.DeathOf = id => deaths.DeathOf(id);

            // A3251 (GWTL #56240): the request says a death only as far as one knows of it; the world's rules keep the truth.
            decisions.KnowsDeath = deaths.KnowsDeath;
            inhabitants.KnowsDeath = deaths.KnowsDeath; // A3261 (GWTL #56512): a search goes to a dead one's spot until it knows
            decisions.PartnersLost = deaths.PartnersLost;
            decisions.DepartedOf = deaths.Departed;

            // A1392 PR3: grief - who knew the dead, the family relation, the line it never crosses.
            lifeEnd.FadingBelow = content.InhabitantModel.WillToLive.FadingBelow;
            lifeEnd.Lookup = id => objects.TryGet(id, out var thing) ? thing : null;
            var kin = new Family.FamilyTreeView(inhabitants, world.Calendar.TicksPerDay, () => familySystem?.Births ?? []);
            lifeEnd.RelationOf = (who, other) => kin.FamilyOf(who).FirstOrDefault(t => t.Other == other)?.Relation;

            // A1392 PR2 (B2472): bodies and graves are touched by the remains actions alone - at the offer, the answer and the doing.
            var remains = lifeEnd;
            decisions.RemainsAllow = remains.Allows;
            decisions.RemainsAction = remains.IsRemainsAction;
            decisions.IsRemains = remains.IsRemains;
            decisions.BodyAt = remains.BodyAt;
            inhabitants.RemainsAllow = remains.Allows;
            inhabitants.RemainsAction = remains.IsRemainsAction;
            inhabitants.IsRemains = remains.IsRemains;

            // A3217: never a material - not for the inventor, the planner, the builder or a process.
            inventions.IsRemains = remains.IsRemains;
            if (processes is not null)
            {
                processes.IsRemains = remains.IsRemains;
            }

            inhabitants.RemainsDone = remains.Done;
            lifeEnd.Leaving = (w, who) =>
            {
                decisions.DropQuestionsOf(w, who.Id);
                inventions.Leave(w, who.Id); // A3237: its wish, waiting times and open buildings end with it
                foreach (var partner in who.Partners.ToList())
                {
                    if (inhabitants.TryGet(partner, out var other))
                    {
                        other.Partners.Remove(who.Id);
                    }
                }
            };
            world.Add(lifeEnd);
            if (familySystem is not null)
            {
                var ended = lifeEnd;
                familySystem.FormerIds = () => ended.Dead.Select(d => d.Id); // a dead one's id is never given to a newborn
            }
        }

        // A3146: what a held container can do - only with its data; without, a hand holds one thing as before.
        if (content.Containers is { } containerData)
        {
            ObjectParams? ParamsOf(string typeId)
            {
                var source = content.Objects.Contains(typeId) ? typeId : processes?.RootOf(typeId);
                return source is not null && content.Objects.Contains(source) ? content.Objects.Params(source) : null;
            }

            static int? Ml(double? litres) => litres is { } l ? (int)Math.Round(l * 1000, MidpointRounding.AwayFromZero) : null;
            var rules = new ContainerRules(containerData, objects.Catalog, typeId => ParamsOf(typeId)?.WeightKg)
            {
                // A3232: an invented thing's hollow as measured, a changed thing's that of what it was made from, else the catalog's.
                HoldMlOf = typeId => inventions.HoldMlOf(typeId) ?? (processes?.RootOf(typeId) is { } root ? inventions.HoldMlOf(root) : null) ?? Ml(ParamsOf(typeId)?.HoldL),
                PortionMlOf = typeId => Ml(ParamsOf(typeId)?.PortionL),
                VolumeMlOf = typeId => ParamsOf(typeId) is not { } p ? null
                    : p.VolumeL is { } litres ? Ml(litres)
                    : p.WeightKg is { } kg && p.DensityPermille is > 0 and var density ? Ml(kg * 1000 / density) : null,
            };
            inhabitants.Containers = rules;
            objects.LeftAfterUse = thing => rules.AmountMl(thing) is { } ml && rules.SipMl is { } sip ? ml - sip : null;
            if (content.Body?.Stores is { } bodyMeasures)
            {
                // The strength is a measure of the body, whether its stores are switched on or not.
                var strength = new CarryStrength(bodyMeasures, objects, content.Objects) { RootOf = typeId => processes?.RootOf(typeId), ShareOf = rules.ShareOf };
                inhabitants.CarriesMl = (who, portion) => rules.PortionMlOf(portion) is { } whole ? strength.CarriesMl(who, portion, whole) : null;

                // A3315: a standing container is lifted with what is in it.
                inhabitants.LiftRefusal = (who, action, thing) => inhabitants.Containers?.ContentsStay == true && objects.InsideOf(thing.Id).Count > 0
                    && content.Actions.HasTiming(action) && content.Actions.Timing(action).Holds && !strength.Lifts(who, thing) ? StoresSystem.TooHeavy : null;
            }
        }

        // A1816 (D1203 v3 layer 2): the body's stores - only with the switch on; off, the world and its hashes stay as they were.
        StoresSystem? stores = null;
        ConditionsSystem? conditions = null;
        if (content.Body?.Stores is { Enabled: true } storesData)
        {
            stores = new StoresSystem(storesData, inhabitants, objects, content.Objects, content.Gaits, world.Calendar.Settings.TicksPerHour)
            {
                RootOf = typeId => processes?.RootOf(typeId),
                ShareOf = inhabitants.Containers is { } portions ? portions.ShareOf : null,
                Holds = action => content.Actions.HasTiming(action) && content.Actions.Timing(action).Holds,
            };
            world.Add(stores);
            var withContents = inhabitants.LiftRefusal;
            inhabitants.LiftRefusal = (who, action, thing) => stores.LiftRefusal(who, action, thing) ?? withContents?.Invoke(who, action, thing);
            if (familySystem is not null)
            {
                familySystem.HealthOf = stores.Health; // A1390 PR3: a wish for a child needs health (only measured with the stores)
            }

            // A1816 step 2 (R23): complaints of the data, after the stores (they cost health there).
            if (storesData.Conditions is { Count: > 0 } conditionRules)
            {
                conditions = new ConditionsSystem([.. conditionRules], inhabitants, objects, stores, world.Seed, world.Calendar.Settings.TicksPerHour)
                {
                    HasProperty = objects.Catalog.HasProperty,
                };
                world.Add(conditions);
                var felt = conditions;
                decisions.FeltOf = felt.Felt;
                stores.Ill = id => felt.Of(id).Count > 0;
            }
        }

        // A1392 PR4 (B9 R14): pain from the data's events - only with content/life/pain.json (without it nothing hurts and the
        // world keeps its hashes). Health lost through others keeps the data's floor in the stores (B2472).
        PainSystem? pain = null;
        if (content.Pain is { } painData)
        {
            pain = new PainSystem(painData, inhabitants, world.Calendar.Settings.TicksPerHour)
            {
                Remembers = who => who.Memory.Firsts.Any(f => f.StartsWith(PainSystem.PainFelt + "|", StringComparison.Ordinal)),
            };
            world.Add(pain);
            var hurts = pain;
            inhabitants.CarefulFactor = hurts.CarefulFactor;
            inhabitants.PainsOf = hurts.Of; // A3176 (R11.3): a limp one can see names a stranger
            var felt = decisions.FeltOf;
            decisions.FeltOf = felt is null ? hurts.Felt : id => [.. felt(id), .. hurts.Felt(id)];

            // A3118 (TH171): the first, unknown pain becomes a question (trigger unknown_feeling in the decider data).
            decisions.UnknownFeelingOf = id => hurts.WonderOf(id) is { } wonder ? (wonder.Condition, wonder.Place) : null;
            decisions.FeelingAsked = hurts.Asked;

            var byOther = hurts.ByOtherEvents;
            var floor = hurts.OthersHealthFloor;
            if (stores is not null)
            {
                stores.OthersFloor = kind => byOther.Contains(kind) ? floor : null;
            }

            if (conditions is not null)
            {
                // A complaint only harm through others begins (a bruise after a bump) keeps the floor too.
                conditions.OthersFloor = rule => rule.OnEvents is { Count: > 0 } on && on.All(e => byOther.Contains(e.Event))
                    && rule.OnNeed is not { Count: > 0 } && rule.GrowsFrom is null && rule.Contagion is null ? floor : null;
            }
        }

        memory.Remembered = forgetting.Remembered;
        nightJobs.Consolidated = forgetting.Consolidated; // A1652: the night consolidates
        inhabitants.UnsureOf = forgetting.IsUnsure;
        if (durability is not null)
        {
            // Out of the hash while only things of the world start exist.
            world.Add(durability);
        }

        // A3161: marks on things (carve - carved ...), only when an effect rule names one; out of the hash while there is none.
        var markOf = content.Actions.Actions.SelectMany(a => content.Actions.Rules(a)).Where(r => r.Marks is not null)
            .GroupBy(r => r.Action, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Marks!, StringComparer.Ordinal);
        var thingMarks = markOf.Count > 0 ? new ThingMarksSystem(markOf, objects, inhabitants) : null;
        if (thingMarks is not null)
        {
            inhabitants.Reported += thingMarks.Observe;
            world.Add(thingMarks);
        }

        // Out of the hash while no milestone is reached.
        world.Add(milestones);

        // The chronicle's night right after the chronicle; out of the hash while it has told nothing.
        world.Add(chronicle).Add(chronicleNight).Add(writing).Add(skills).Add(needs).Add(skillLevels).Add(mailbox).Add(favourites).Add(conversation).Add(dialogue).Add(lookEpoch);

        // A1581 (Marcel W2243): material handled by day may let an idea sprout, in the inhabitant's own ideas.
        if (content.Knowledge.MaterialIdeas is { } materialData && content.Knowledge.Review is { } review)
        {
            var materialIdeas = new MaterialIdeasSystem(materialData, review, inhabitants, objects);
            inhabitants.Reported += materialIdeas.Observe;
            world.Add(materialIdeas);
        }

        // A1778 (B2814): every failed action becomes an open question - collected from the events, asked at the end of the
        // tick by the last system, so nothing waits across a save.
        inhabitants.Reported += decisions.ObserveFailure;
        world.Add(new FailureQuestionsSystem(decisions));
        // A1391 PR2 (B9 R4, R10): the family view for the host and for the decider's request (a child's people).
        Family.IFamilyView familyView = familySystem is { } births
            ? new Family.FamilyTreeView(inhabitants, world.Calendar.TicksPerDay, () => births.Births, id => lifeEnd?.IsDead(id) == true, settlements is null ? null : settlements.SettlementOf)
            : new Family.FirstGenerationView(inhabitants, world.Calendar.TicksPerDay, settlements is null ? null : settlements.SettlementOf);
        decisions.FamilyOf = familyView.FamilyOf;
        inhabitants.FamilyOf = familyView.FamilyOf; // A3218: whom an inhabitant looks after (own children, orphaned kin)
        decisions.Missed = inhabitants.MissedFor;
        if (crossing is not null)
        {
            crossing.FamilyOf = familyView.FamilyOf; // A1393 PR2c: small children come along, family aboard for a child

            // Aboard (waiting at the shore or on the water) nobody asks the decider: it does nothing else until it is back on land.
            var decides = decisions.Decides;
            decisions.Decides = who => !crossing.Aboard(who.Id) && decides?.Invoke(who) != false;
        }

        if (settlements is not null)
        {
            // A1393 PR4: a child or youth joins where its family lives, a small child goes along with its parent; the decider's
            // answer on a member is refused like the family rules' (on top of them).
            settlements.FamilyOf = familyView.FamilyOf;
            var familyRefusal = decisions.Refusal;
            decisions.Refusal = (who, action, other) => familyRefusal?.Invoke(who, action, other) ?? settlements.Refusal(who, action, other?.Id);
        }
        else
        {
            // Without the core's rule (no data or no map) the decider is offered nothing only that rule may allow (core_rule).
            var coreRuled = content.Brain.Weights.Considerations.Where(c => c.CoreRule == true).Select(c => c.Action).ToHashSet(StringComparer.Ordinal);
            var allows = decisions.ActionAllowed;
            decisions.ActionAllowed = coreRuled.Count == 0 ? allows : (who, action) => !coreRuled.Contains(action) && allows?.Invoke(who, action) != false;
        }

        // A3219 (D4866): small children in the arms of others - only with the data switched on; off, the world stays as it was.
        Family.CarrySystem? carry = null;
        if (content.Carry is { Enabled: true } carryData && familySystem is { } laying)
        {
            var apart = content.Gaits.Data.Spacing?.MinSeparationM ?? 0;
            carry = new Family.CarrySystem(carryData, inhabitants)
            {
                StrengthKg = stores is null ? null : stores.CarryKg,
                LoadKg = stores is null ? null : stores.LoadKg,
                Aboard = crossing is null ? null : crossing.Aboard,
                PlaceBeside = at => laying.SetDownSpot(at, spot => inhabitants.HasRoomAt(spot, apart)),
                SleepAction = content.InhabitantModel.Togetherness?.SleepAction,
            };
            var carrying = carry;
            inhabitants.Reported += carry.Observe;
            inhabitants.InArms = id => carrying.CarrierOf(id) is not null;
            inhabitants.CarryRefusal = carry.Refusal;
            if (crossing is not null)
            {
                crossing.InArmsOf = carry.CarrierOf;
            }

            inhabitants.FreeArms = carry.FreeArms;
            inhabitants.HandsOn = new HashSet<string>([carryData.TakeAction, carryData.SetDownAction], StringComparer.Ordinal);
            var otherRefusal = decisions.Refusal;
            decisions.Refusal = (who, action, other) => otherRefusal?.Invoke(who, action, other) ?? carrying.Refusal(who, action, other?.Id)
                ?? (other is null ? null : inhabitants.ArmsRefusal(who, action, other.Id));
            var thingRefusal = decisions.ThingRefusal;
            decisions.ThingRefusal = (who, action, thing) => thingRefusal?.Invoke(who, action, thing) ?? inhabitants.ArmsRefusal(who, action, thing?.Id);
            world.Add(carry);
        }

        if (arrival is not null && familySystem is not null)
        {
            arrival.NextId = familySystem.NextInhabitantId; // A1393 PR3: newcomers numbered like the born
        }

        inhabitants.GenerationOf = familySystem is { } generations ? generations.GenerationOf : null; // A1391 PR5 (B9 R20)
        var host = new SimulationHost(content, world, map, types, objects, decisions, inhabitants, player, inventions, chronicle, settings, writing, skills, mailbox)
        {
            WeatherSystem = weather,
            Weather = weather,
            LookEpoch = lookEpoch,
            Exploration = exploration,
            LifeEnd = lifeEnd,
            Family = familySystem,
            Options = options,
            SkillLevels = skillLevels,
            NightJobs = nightJobs,
            Processes = processes,
            Fire = fire,
            Digging = digging,
            Crossing = crossing,
            Arrival = arrival,
            Settlements = settlements,
            Carry = carry,
            Origins = origins,
            Aging = agingSystem,
            Activities = activities,
            Census = census,
            FamilyView = familyView,
            Forgetting = forgetting,
            Durability = durability,
            ThingMarks = thingMarks,
            Body = body,
            Stores = stores,
            Conditions = conditions,
            Pain = pain,
            Milestones = milestones,
            Nature = nature,
            Animals = animals,
            Creatures = creatures,
            ChronicleNight = chronicleNight,
            Conversation = conversation,
            Dialogue = dialogue,
            NightQueue = nightQueue,
            Diary = diary,
            LearningLog = learningLog,
            Favourites = favourites,
            Pace = pace,
            Budget = budget,
        };

        // The player's language (#20043): a logged command, so replays ask in the same language at the same tick.
        host.UseLaws(CurrentLawsVersion); // A3206: a new world; Restore sets the saved version
        decisions.RegisterCommand(DecisionsSystem.SetDisplayLocale, CheckDisplayLocale, (_, command) => host.UseDisplayLocale(command.Text!));

        // Learning by day as well (B2652, A1568): a logged command, so a replay switches at the same tick.
        decisions.RegisterCommand(DecisionsSystem.SetLearnByDay, CheckLearnByDay, (_, command) => decisions.LearnByDay = command.Text == DecisionsSystem.LearnByDayOn);

        // The game's speed, whom the camera follows and how long an AI job takes (A1587, B2804): logged commands,
        // so a replay paces the AI the same way at the same ticks.
        decisions.RegisterCommand(AiPace.SetSpeed, host.Pace.CheckSpeed, (_, command) => host.Pace.Apply(command));
        decisions.RegisterCommand(AiPace.SetFollowed, command => CheckFollowed(inhabitants, command), (_, command) => host.Pace.Apply(command));
        decisions.RegisterCommand(AiPace.SetAiRate, AiPace.CheckAiRate, (_, command) => host.Pace.Apply(command));

        // The day mode (A1568, A1766): a logged command, so a replay holds and sends at the same ticks.
        decisions.RegisterCommand(Night.NightQueueSystem.DayModeCommand, CheckDayMode, (_, command) => nightQueue.NightOnly = command.Text == Night.NightQueueSystem.DayModeNightOnly);

        // A1393 PR2b: reaching an island's map edge reaches the island (its region comes into being under the new land rule).
        if (crossing is not null)
        {
            crossing.Reach = host.ReachRegion;
        }

        return host;
    }

    /// <summary>Language of the texts the AI writes for this world from now on (display_locale of all requests).</summary>
    public string DisplayLocale => Decisions.DisplayLocale;

    /// <summary>
    /// After a restore: the player's settings the saved log ends with - the language (the last <see cref="DecisionsSystem.SetDisplayLocale"/>,
    /// else <see cref="DecisionsSystem.DefaultDisplayLocale"/>), so the world goes on as it was saved. A
    /// different player language then follows as a logged command. The same for the switch 'learn by day as well'
    /// (the last <see cref="DecisionsSystem.SetLearnByDay"/>, off without one).
    /// </summary>
    /// <remarks>Relies on the full command log: trimming or compacting the decision log must keep the
    /// <see cref="DecisionsSystem.SetDisplayLocale"/> commands (SaveGameTests pin this through a save file).</remarks>
    internal void UseLoggedPlayerSettings()
    {
        var locale = DecisionsSystem.DefaultDisplayLocale;
        foreach (var entry in Decisions.Log.Entries)
        {
            if (entry.Kind == DecisionLogKind.Command && entry.Json.Contains(DecisionsSystem.SetDisplayLocale, StringComparison.Ordinal)
                && System.Text.Json.JsonSerializer.Deserialize<PlayerCommand>(entry.Json) is { Kind: DecisionsSystem.SetDisplayLocale, Text: { } text })
            {
                locale = text;
            }
        }

        UseDisplayLocale(locale);

        // The switch 'learn by day as well' the same way (A1568): the last logged one counts, off without any.
        var learnByDay = false;
        foreach (var entry in Decisions.Log.Entries)
        {
            if (entry.Kind == DecisionLogKind.Command && entry.Json.Contains(DecisionsSystem.SetLearnByDay, StringComparison.Ordinal)
                && System.Text.Json.JsonSerializer.Deserialize<PlayerCommand>(entry.Json) is { Kind: DecisionsSystem.SetLearnByDay, Text: { } text })
            {
                learnByDay = text == DecisionsSystem.LearnByDayOn;
            }
        }

        Decisions.LearnByDay = learnByDay;

        // Speed, followed inhabitant and AI job time the same way (A1587): the last logged one of each.
        Pace.FromLog(Decisions.Log);

        // The day mode the same way (A1766): the last logged one counts, ai without any.
        var nightOnly = false;
        foreach (var entry in Decisions.Log.Entries)
        {
            if (entry.Kind == DecisionLogKind.Command && entry.Json.Contains(Night.NightQueueSystem.DayModeCommand, StringComparison.Ordinal)
                && System.Text.Json.JsonSerializer.Deserialize<PlayerCommand>(entry.Json) is { Kind: Night.NightQueueSystem.DayModeCommand, Text: { } text })
            {
                nightOnly = text == Night.NightQueueSystem.DayModeNightOnly;
            }
        }

        NightQueue.NightOnly = nightOnly;
    }

    /// <summary>
    /// A trigger that asks at night (decider settings, A1487) needs a night that can answer it: its questions
    /// are about an object type and the knowledge data list it under night_questions. Otherwise its questions
    /// would stay open for good.
    /// </summary>
    private static void CheckNightTriggers(DeciderSettings settings, KnowledgeSettings knowledge)
    {
        ArgumentNullException.ThrowIfNull(settings);
        foreach (var trigger in settings.Triggers.Where(t => t.Ask == TriggerAsk.Night))
        {
            var kind = trigger.Kind.ToString().ToLowerInvariant();
            if (!DecisionsSystem.NightCanAnswer(kind)
                || knowledge?.NightQuestions?.Questions.Any(q => string.Equals(q.Trigger.ToString(), kind, StringComparison.OrdinalIgnoreCase)) != true)
            {
                throw new InvalidDataException($"Decider settings: trigger '{kind}' asks at night, but the night cannot answer it (only questions about an object type that knowledge night_questions lists).");
            }
        }
    }

    /// <summary>A <see cref="AiPace.SetFollowed"/> names nobody or an inhabitant of the world.</summary>
    private static CommandResult CheckFollowed(InhabitantsSystem inhabitants, PlayerCommand command) =>
        command.InhabitantId is null || inhabitants.TryGet(command.InhabitantId, out _)
            ? new CommandResult(true, null)
            : new CommandResult(false, DecisionsSystem.ReasonNoInhabitant);

    private static CommandResult CheckDayMode(PlayerCommand command) =>
        command.Text is Night.NightQueueSystem.DayModeAi or Night.NightQueueSystem.DayModeNightOnly
            ? new CommandResult(true, null)
            : new CommandResult(false, DecisionsSystem.ReasonUnknownCommand);

    private static CommandResult CheckLearnByDay(PlayerCommand command) =>
        command.Text is DecisionsSystem.LearnByDayOn or DecisionsSystem.LearnByDayOff
            ? new CommandResult(true, null)
            : new CommandResult(false, DecisionsSystem.ReasonUnknownCommand);

    private static CommandResult CheckDisplayLocale(PlayerCommand command) =>
        Enum.GetValues<Locale>().Any(l => string.Equals(l.ToString().ToLowerInvariant(), command.Text, StringComparison.Ordinal))
            ? new CommandResult(true, null)
            : new CommandResult(false, DecisionsSystem.ReasonUnknownCommand);

    private void UseDisplayLocale(string locale)
    {
        Decisions.DisplayLocale = locale;
        Inventions.DisplayLocale = locale;
        NightJobs.DisplayLocale = locale;
        ChronicleNight.DisplayLocale = locale;
        Conversation.DisplayLocale = locale;
        Dialogue.DisplayLocale = locale;
    }

    /// <summary>
    /// A new world in another language than <see cref="DecisionsSystem.DefaultDisplayLocale"/> logs its
    /// language at the start (like the start favour), so the replay, which starts in the default, follows.
    /// </summary>
    private static void LogStartLocale(SimulationHost host, string displayLocale)
    {
        if (string.Equals(displayLocale, DecisionsSystem.DefaultDisplayLocale, StringComparison.Ordinal))
        {
            return;
        }

        var result = host.Decisions.ApplySetup(host.World, new PlayerCommand(DecisionsSystem.SetDisplayLocale, null) { Text = displayLocale });
        if (!result.Accepted)
        {
            throw new ArgumentException($"Unsupported display locale '{displayLocale}'.", nameof(displayLocale));
        }
    }

    /// <summary>
    /// Creates a new world on the flat placeholder start (content/world/placeholder-start.json) until B2
    /// generates the island: start inhabitants by group, objects scattered from the world seed.
    /// </summary>
    public static SimulationHost CreatePlaceholderWorld(string contentDirectory, ulong seed, IDecisionPort port, string displayLocale, IJobPort? jobPort = null, SimulationHostOptions? options = null)
    {
        var host = CreateEmpty(contentDirectory, seed, port, displayLocale, jobPort, options);
        var start = ContractSerializer.Deserialize<PlaceholderStart>(File.ReadAllText(Path.Combine(contentDirectory, "world", "placeholder-start.json")));
        var centres = start.Groups.ToDictionary(g => g.Group, g => new Position(g.X, g.Z));
        var rng = host.World.Random.Get("placeholder/start");
        var positions = new List<Position>();
        foreach (var starter in host.Content.InhabitantModel.Start.Inhabitants)
        {
            if (!centres.TryGetValue(starter.Group, out var centre))
            {
                throw new InvalidDataException($"Placeholder start has no centre for group {starter.Group}.");
            }

            positions.Add(Scatter(rng, centre, start.MemberSpreadM));
        }

        host.Inhabitants.SpawnStartInhabitants(host.World, positions);
        foreach (var group in start.Groups.OrderBy(g => g.Group))
        {
            foreach (var placement in start.Objects)
            {
                for (var i = 0; i < placement.CountPerGroup; i++)
                {
                    host.Objects.Spawn(placement.Type, Scatter(rng, centres[group.Group], placement.RadiusM));
                }
            }
        }

        LogStartLocale(host, displayLocale);
        return host;
    }

    /// <summary>
    /// Creates a new world on the island generated from the seed and preset (B2-2): start inhabitants
    /// at the start positions of their pair (group n = pair n − 1, members in start order), objects
    /// at the centres of their cells.
    /// </summary>
    /// <remarks>
    /// With <paramref name="inhabitants"/> the world starts with that many instead of those the data lists
    /// (<see cref="InhabitantsSystem.StartersFor"/>: the data's start inhabitants, repeated as further
    /// groups). A group the island has no start positions for wakes up around the start place of the group it
    /// repeats, on the nearest free dry cells of the same walkable area (<see cref="FurtherStartCells"/>).
    /// For measurements with many inhabitants (B2 acceptance: the step with 100 inhabitants); the game and
    /// the save games start with the data's inhabitants.
    /// </remarks>
    public static SimulationHost CreateGeneratedWorld(string contentDirectory, ulong seed, IDecisionPort port, string displayLocale, string worldPreset, IJobPort? jobPort = null, SimulationHostOptions? options = null, int? inhabitants = null)
    {
        var content = ContentSet.Load(contentDirectory);
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(contentDirectory, "decider", "settings.json")));
        var host = Assemble(content, settings, new World(seed, content.Calendar), port, displayLocale, worldPreset, jobPort, null, options);
        var map = host.Map!;

        // A1770 (B2805): the chosen pairs bring two inhabitants each (a measurement's own count wins).
        inhabitants ??= options?.StartPairs * 2;
        var free = map.Island.Starts.GroupBy(s => s.Pair).ToDictionary(g => g.Key + 1, g => new Queue<StartPosition>(g));
        var listedGroups = content.InhabitantModel.Start.Inhabitants.Select(s => s.Group).DefaultIfEmpty(0).Max();
        var further = new Dictionary<int, IEnumerator<(int X, int Z)>>();
        var positions = new List<Position>();
        foreach (var starter in InhabitantsSystem.StartersFor(content.InhabitantModel.Start, inhabitants))
        {
            if (free.TryGetValue(starter.Group, out var queue) && queue.Count > 0)
            {
                var start = queue.Dequeue();
                positions.Add(map.CentreOf(start.X, start.Z));
                continue;
            }

            // A repeated group (see the remarks): around the start place of the listed group it repeats.
            var home = listedGroups == 0 ? starter.Group : ((starter.Group - 1) % listedGroups) + 1;
            if (starter.Group <= listedGroups || map.Island.Starts.FirstOrDefault(s => s.Pair + 1 == home) is not { } anchor)
            {
                throw new InvalidDataException($"The island has no free start position for group {starter.Group}.");
            }

            if (!further.TryGetValue(home, out var cells))
            {
                further[home] = cells = FurtherStartCells(map, anchor).GetEnumerator();
            }

            if (!cells.MoveNext())
            {
                throw new InvalidDataException($"The island has no free place left around the start position of group {home} (for group {starter.Group}).");
            }

            positions.Add(map.CentreOf(cells.Current.X, cells.Current.Z));
        }

        host.Inhabitants.SpawnStartInhabitants(host.World, positions, inhabitants, options?.Spec?.Inhabitants);
        host.Exploration?.Look();
        foreach (var obj in map.Island.Objects)
        {
            map.Track(host.Objects.Spawn(obj.TypeId, map.CentreOf(obj.X, obj.Z)), obj.X, obj.Z);
        }

        LogStartLocale(host, displayLocale);
        return host;
    }

    /// <summary>How far apart further start inhabitants wake up, in cells (every second cell: nobody stands in another's way).</summary>
    private const int FurtherStartSpacingCells = 2;

    /// <summary>
    /// Free places around a start position for groups the island has no start positions for: dry cells of the
    /// start's walkable area without a start position or an object on them, every second cell, nearest ring
    /// first (rings of the square around the start; within a ring by z, then x). Deterministic, no random draw.
    /// </summary>
    private static IEnumerable<(int X, int Z)> FurtherStartCells(WorldMapSystem map, StartPosition anchor)
    {
        var area = map.AreaOf(anchor.X, anchor.Z);
        var taken = map.Island.Starts.Select(s => (s.X, s.Z)).Concat(map.Island.Objects.Select(o => (o.X, o.Z))).ToHashSet();
        var reach = Math.Max(map.Map.WidthCells, map.Map.DepthCells);
        for (var ring = FurtherStartSpacingCells; area != 0 && ring <= reach; ring += FurtherStartSpacingCells)
        {
            for (var dz = -ring; dz <= ring; dz += FurtherStartSpacingCells)
            {
                for (var dx = -ring; dx <= ring; dx += FurtherStartSpacingCells)
                {
                    var (x, z) = (anchor.X + dx, anchor.Z + dz);
                    if (Math.Max(Math.Abs(dx), Math.Abs(dz)) == ring && map.AreaOf(x, z) == area
                        && map.Map.Cell(x, z).Water == WaterKind.None && !taken.Contains((x, z)))
                    {
                        yield return (x, z);
                    }
                }
            }
        }
    }

    /// <summary>
    /// How many requests of this world the AI service has refused as invalid so far (ADR-0009): the entries
    /// <see cref="ReplayNotes.RequestRejected"/> of the decision log and of the job log, and the refused
    /// conversation requests. It should stay 0: every request form has a contract test; a number here
    /// means the core and the service disagree about the contract. Read from the logs, so it survives a load.
    /// </summary>
    public int RejectedRequests =>
        Decisions.Log.CountOf(ReplayNotes.RequestRejected) + Inventions.Log.CountOf(ReplayNotes.RequestRejected)
        + Conversation.Log.Count(e => e.Kind == Simulation.Player.ConversationLogKind.Error && ReplayNotes.IsRejection(e.Json));

    /// <summary>
    /// The requests the service refused, oldest first: the request, the tick the refusal took effect and
    /// what the service said was wrong (read from the log entries, which keep the service's whole message).
    /// </summary>
    public IReadOnlyList<(string RequestId, long Tick, string? Message)> Rejections =>
        [.. Decisions.Log.Entries.Concat(Inventions.Log.Entries)
            .Where(e => string.Equals(e.Note, ReplayNotes.RequestRejected, StringComparison.Ordinal))
            .Select(e => (e.RequestId, e.Tick, ReplayNotes.MessageOf(e.Json)))
            .Concat(Conversation.Log
                .Where(e => e.Kind == Simulation.Player.ConversationLogKind.Error && ReplayNotes.IsRejection(e.Json))
                .Select(e => (e.RequestId, e.Tick, ReplayNotes.MessageOf(e.Json))))
            .OrderBy(r => r.Tick)];

    /// <summary>Read-only snapshot for the UI.</summary>
    public WorldSnapshot Snapshot() => WithBabies(WithPains(WorldView.Snapshot(World, Inhabitants, Objects, Decisions, Body) with { Weather = WeatherSystem?.Read(World), LookEpoch = LookEpoch.Current, Tide = Map?.TideAt(World.Tick), ExploredVersion = Exploration?.Version, ExploredRegionVersions = ExploredRegionVersions(), ComputeNight = Inventions.IsComputeNight, Creatures = CreatureSnapshots(), Remains = RemainsSnapshots(), Marks = MarkSnapshots() }));

    /// <summary>A3160: copies of the bodies and graves for the presentation (empty without any).</summary>
    private IReadOnlyList<RemainsSnapshot> RemainsSnapshots() => LifeEnd is not { Remains.Count: > 0 } lifeEnd
        ? []
        : [.. lifeEnd.Remains.Select(r => new RemainsSnapshot(r.Thing, r.Who, r.Name, r.Covered, r.Stones))];

    /// <summary>A3161: copies of the marks on things for the presentation (empty without any).</summary>
    private IReadOnlyList<MarkSnapshot> MarkSnapshots() => ThingMarks is not { Marks.Count: > 0 } marks
        ? []
        : [.. marks.Marks.Select(m => new MarkSnapshot(m.Thing, m.Mark, m.By))];

    /// <summary>A3161 (B9 R28): the marks actions leave on things (effect rules with marks); null when no rule names one.</summary>
    public ThingMarksSystem? ThingMarks { get; private init; }

    // A3157 (B9 R28): where a small child is for the presentation - carried on a craft, else in its cradle; neither: where it is.
    private WorldSnapshot WithBabies(WorldSnapshot snapshot)
    {
        if (Family is not { Births.Count: > 0 } && Crossing is not { Voyages.Count: > 0 } && Carry is not { HasState: true })
        {
            return snapshot;
        }

        // One answer to who carries a child: on the water the crossing's, else whose arms it is in (A3219).
        string? Carrier(Inhabitant who) => (Crossing is { Voyages.Count: > 0 } aboard ? aboard.CarrierOf(who) : null) ?? Carry?.CarrierOf(who.Id);
        return snapshot with
        {
            Inhabitants = [.. snapshot.Inhabitants.Select(i => !Inhabitants.TryGet(i.Id, out var who) ? i
                : Carrier(who) is { } carrier ? i with { CarriedBy = carrier }
                : Family?.CradleOf(who, Objects) is { } cradle ? i with { Cradle = cradle }
                : i)],
        };
    }

    // A1393 PR2a2 (GW3 #52278): the view versions of the reached regions, by index (null on worlds without an island).
    private IReadOnlyList<int>? ExploredRegionVersions() =>
        Exploration is not { } exploration || Map is not { } map ? null : [.. map.RegionViews.Select(r => exploration.RegionVersion(r.Index))];

    // A1392 PR4: the pains for the presentation (stars, an ouch bubble, limping; R14, B2501) - only with pain data.
    private WorldSnapshot WithPains(WorldSnapshot snapshot) =>
        Pain is not { } pain ? snapshot : snapshot with { Inhabitants = [.. snapshot.Inhabitants.Select(i => pain.ForView(i.Id) is { Count: > 0 } pains ? i with { Pains = pains } : i)] };

    /// <summary>A2805 PR4: copies of the single animals for the presentation (empty without any).</summary>
    private IReadOnlyList<CreatureSnapshot> CreatureSnapshots() => Creatures is not { } creatures || creatures.All.Count == 0
        ? []
        : [.. creatures.All.Select(c => new CreatureSnapshot(c.Id, c.Species, creatures.PositionOf(c), c.Fleeing, GlassWorld.Simulation.Nature.CreatureSystem.AgeTicks(c, World.Tick) / World.Calendar.TicksPerDay, c.KeptBy))];

    /// <summary>
    /// Cloud cover and exploring (B2-6 R14): the cells every inhabitant has seen and the player's view, the
    /// union of them that is never covered again. Null on worlds without an island.
    /// </summary>
    public Exploration.ExplorationSystem? Exploration { get; private init; }

    /// <summary>A1392 PR1: the one place where a life ends (content/life/death.json); null without the file.</summary>
    public Inhabitants.LifeEndSystem? LifeEnd { get; private init; }

    /// <summary>A1390 PR2: proposals and partnerships (content/family/settings.json); null without the file.</summary>
    public Family.FamilySystem? Family { get; private init; }

    /// <summary>The look epoch of the world (B2-5 R16).</summary>
    public Look.LookEpochSystem LookEpoch { get; private init; } = null!;

    /// <summary>The switches this host runs with (debug commands; all off by default).</summary>
    public SimulationHostOptions Options { get; private init; } = new();

    /// <summary>The weather system itself (save games, debug jumps, player intervention); null without weather.</summary>
    public Weather.WeatherSystem? WeatherSystem { get; private init; }

    /// <summary>Talking with inhabitants (B6 R13, A1342).</summary>
    public Player.ConversationSystem Conversation { get; private init; } = null!;

    /// <summary>The player's favourites (B6 R19, B2518).</summary>
    public Player.FavouritesSystem Favourites { get; private init; } = null!;

    /// <summary>The game's speed, whom the camera follows and how long an AI job takes, from logged commands (A1587, B2804).</summary>
    public AiPace Pace { get; private init; } = null!;

    /// <summary>How many day requests may go to the AI per game hour (A1587; data: decider throughput).</summary>
    public AiBudget Budget { get; private init; } = null!;

    /// <summary>Skill levels per inhabitant (start level, talent, practice; B5 part).</summary>
    public SkillLevelsSystem SkillLevels { get; private init; } = null!;

    /// <summary>The inhabitants' work of the compute night: memory jobs, then question jobs (B4a R5, B7).</summary>
    public Night.NightJobsSystem NightJobs { get; private init; } = null!;

    /// <summary>
    /// A3066 (D3723 B10 equation b): right after a save game is loaded, before the first step - what was out with the AI
    /// when the world was saved goes out again: the open questions of the decisions, the night's memory, question and
    /// chronicle jobs, and (A3222) the inventions' jobs (invention, plan, picture, sound), processing tries and talks, as
    /// they were sent (same request id and line; through the same port, so a job held for the night is held again). So a loaded world goes on like one that was never
    /// saved. Every loader calls this one method (game, headless run, tests).
    /// </summary>
    public void ResendPendingAfterLoad()
    {
        Decisions.ResendPendingAfterLoad(World);
        NightJobs.ResendPendingAfterLoad();
        ChronicleNight.ResendPendingAfterLoad();
        Inventions.ResendPendingAfterLoad(World);
        Processes?.ResendPendingAfterLoad();
        Dialogue.ResendPendingAfterLoad();
    }

    /// <summary>Processing of things put together (B2687 K2); null without processing rules.</summary>
    public ProcessSystem? Processes { get; private init; }

    /// <summary>
    /// The laws version a new world starts with (A3206): 1 = laws of nature depend on heat, stuff and tool only, not on
    /// the world's tech level (D4694 Nr. 5).
    /// </summary>
    public const int CurrentLawsVersion = 1;

    /// <summary>
    /// The world's laws version (A3206): <see cref="CurrentLawsVersion"/> for a new world; a loaded world keeps the one it
    /// was saved with (0 = from before, rules apply from their tech level on), so an old world does not change its truth.
    /// </summary>
    public int LawsVersion { get; private set; } = CurrentLawsVersion;

    /// <summary>Sets the world's laws version (on load, before runtime types are restored; A3206).</summary>
    /// <param name="version">The saved version (0 = a world from before A3206).</param>
    public void UseLaws(int version)
    {
        LawsVersion = version;
        var gated = version < 1;
        Inventions.TechGated = gated;
        if (Processes is { } processes)
        {
            processes.TechGated = gated;
        }
    }

    /// <summary>Digging into the underground (A1578, B4b K5); null without the data or on a world without a map.</summary>
    public DiggingSystem? Digging { get; private init; }

    /// <summary>A1393 PR2b (B9 R23): crossing the water; null without content/world/crossing.json or without a map.</summary>
    public Map.CrossingSystem? Crossing { get; private init; }

    /// <summary>A1393 PR3 (B9 R24): newcomers over a connection; null without the population data's arrival block or the crossing.</summary>
    public ArrivalSystem? Arrival { get; private init; }

    /// <summary>A3219: who carries which small child in the arms, or null without the data (or switched off in it).</summary>
    public Family.CarrySystem? Carry { get; private init; }

    /// <summary>A1393 PR4 (B9 R21): the settlements (founded and joined by the inhabitants), or null without the data.</summary>
    public SettlementSystem? Settlements { get; private init; }

    /// <summary>A1393 PR3 (B9 R24): what newcomers and island groups know from home; null without origin_knowledge.</summary>
    public HomeKnowledge? Origins { get; private init; }

    /// <summary>Burning things and the warmth around them (B2687 K3).</summary>
    public FireSystem Fire { get; private init; } = null!;

    /// <summary>The read-only family view (B9 R29): kinship, tree, reputation, settlement, culture.</summary>
    public Family.IFamilyView FamilyView { get; private init; } = null!;

    /// <summary>How inhabitants age (B9 R1), or null without aging data.</summary>
    public AgingSystem? Aging { get; private init; }

    /// <summary>
    /// The snow on the ground at a place in millimetres (TL #25357, #25397): the island's cover of the nature
    /// takt, none where a heat source warms the place (it melts there, B2700). 0 without a nature takt.
    /// </summary>
    public long SnowMmAt(Position at) => Nature is not { SnowMm: > 0 } nature || Fire.HeatAt(at) > 0 ? 0 : nature.SnowMm;

    /// <summary>Knowledge that fades when not used (D1017 G1).</summary>
    public ForgettingSystem Forgetting { get; private init; } = null!;

    /// <summary>How things wear away (D711 section 5); null without durability data.</summary>
    public DurabilitySystem? Durability { get; private init; }

    /// <summary>Rain, drying and sun on the inhabitants' bodies (B5-11); null without body data or off islands.</summary>
    public BodySystem? Body { get; private init; }

    /// <summary>A1343 8c: the daily census for the statistics tab; null without its data.</summary>
    public Inhabitants.CensusSystem? Census { get; private init; }

    /// <summary>A1393: event when a neighbour island's region map came into being (target = the region's index).</summary>
    public const string LandRevealed = "land_revealed";

    /// <summary>
    /// A1393 (B9 R22, ADR-0010): an inhabitant reached the neighbour island <paramref name="index"/> - its region map and its small
    /// group come into being now, never before, from the world seed alone (<see cref="WorldGenerator.GenerateRegion"/>), unless the
    /// population does not yet reach so much new land (population data new_land, review GWTL #52275: the land already lived on - the
    /// start island and all reached regions - and this one within the living times area_per_inhabitant_cells; new land only once
    /// the people grow beyond what their land is for). Event land_revealed. False when nothing came into being: no
    /// map, no such island, no region size in the preset, already reached, or beyond the new land the population reaches.
    /// </summary>
    public bool ReachRegion(string inhabitantId, int index)
    {
        ArgumentException.ThrowIfNullOrEmpty(inhabitantId);
        if (Map is not { } map || map.Reached(index)
            || WorldGenerator.GenerateRegion(Content.WorldGen, Content.Objects, map.Island.PresetId, map.Island, index) is not { } region)
        {
            return false;
        }

        if (Content.Population?.NewLand is { } newLand
            && ((long)map.Map.WidthCells * map.Map.DepthCells) + map.RegionCells + region.Cells > (long)Inhabitants.All.Count() * newLand.AreaPerInhabitantCells)
        {
            return false;
        }

        map.Reach(region, World.Tick);
        foreach (var obj in region.Island.Objects)
        {
            // A1393 PR2a (review GWTL #52151): its things grow back like the start island's (places in world cells).
            map.Track(Objects.Spawn(obj.TypeId, map.CentreOf(region.OffsetX + obj.X, region.OffsetZ + obj.Z)), region.OffsetX + obj.X, region.OffsetZ + obj.Z);
        }

        // The small group of the seed (T3 via B3101): strangers at the region's start places, a group of their own; the sex of each
        // from the region's own stream, so the same world gives the same people whenever the island is first reached.
        var group = Inhabitants.All.Select(i => i.Group).DefaultIfEmpty(0).Max() + 1;
        var sexes = World.Random.Get(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"world/region/{index}/group"));
        var members = new List<Inhabitants.Inhabitant>();
        foreach (var start in region.Island.Starts.Take(map.Island.Neighbours[index].GroupSize))
        {
            var id = Family?.NextInhabitantId() ?? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"inh-r{index}-{start.X}-{start.Z}");
            members.Add(Inhabitants.AddNewcomer(World, id, sexes.NextInt(0, 2) == 0 ? "female" : "male", group, map.CentreOf(region.OffsetX + start.X, region.OffsetZ + start.Z)));
        }

        // A1393 PR2a: the group lived together on its island - partners to each other like a start group, strangers to all else.
        // A1393 PR3 (B9 R24): of that island's origin, with a little knowledge of its land.
        var biome = ArrivalSystem.HomeBiome(map, region);
        foreach (var member in members)
        {
            member.Origin = ArrivalSystem.OriginOf(index);
            Origins?.Teach(World, member, biome);
        }

        Inhabitants.BondNewGroup(members);

        Inhabitants.Report(new Inhabitants.WorldEvent(LandRevealed, World.Tick, inhabitantId, null, index.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return true;
    }

    /// <summary>A2405: counting activities, the life record and callings; null without the fields data's career block.</summary>
    public ActivitiesSystem? Activities { get; private init; }

    /// <summary>A1816: the body's stores (stamina, health); null while the switch body.stores.enabled is off.</summary>
    public StoresSystem? Stores { get; private init; }

    /// <summary>A1816 step 2: complaints (R23); null while the switch is off or the data name none.</summary>
    public ConditionsSystem? Conditions { get; private init; }

    /// <summary>A1392 PR4 (R14): pain; null without content/life/pain.json.</summary>
    public PainSystem? Pain { get; private init; }

    /// <summary>The world's milestones and reached tech level (B2598, A1625).</summary>
    public MilestoneSystem Milestones { get; private init; } = null!;

    /// <summary>The nature takt (A1380); null on worlds without an island or nature data.</summary>
    public Nature.NatureSystem? Nature { get; private init; }

    /// <summary>The animal stocks (B4b K4); null without animal data or nature takt.</summary>
    public Nature.AnimalStockSystem? Animals { get; private init; }

    /// <summary>A3091: the single animals near the inhabitants (null when the data name no species).</summary>
    public Nature.CreatureSystem? Creatures { get; private init; }


    /// <summary>The biomes the island really has (a stock of a species lives only there).</summary>
    private static HashSet<string> BiomesOn(Map.WorldMap map)
    {
        var present = new HashSet<string>(StringComparer.Ordinal);
        for (var z = 0; z < map.DepthCells; z++)
        {
            for (var x = 0; x < map.WidthCells; x++)
            {
                present.Add(map.BiomeAt(x, z));
            }
        }

        return present;
    }

    /// <summary>The chronicle's day narratives (B8 R10, A1355).</summary>
    public Night.ChronicleNightSystem ChronicleNight { get; private init; } = null!;

    /// <summary>Talks between two inhabitants (A1735): open dialogue jobs and the last talk per pair.</summary>
    public DialogueSystem Dialogue { get; private init; } = null!;

    /// <summary>The night queue of the day mode night_only (A1766): jobs held by day, sent at night.</summary>
    public Night.NightQueueSystem NightQueue { get; private init; } = null!;

    private static Position Scatter(Random.Pcg32 rng, Position centre, double radius) =>
        new(centre.X + (((rng.NextDouble() * 2.0) - 1.0) * radius), centre.Z + (((rng.NextDouble() * 2.0) - 1.0) * radius));
}
