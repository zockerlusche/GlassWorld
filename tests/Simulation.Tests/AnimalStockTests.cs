using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Nature;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>B4b K4 part 1b: animals as a stock per species and biome that scales what they leave behind.</summary>
public sealed class AnimalStockTests : IDisposable
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-animals-" + Guid.NewGuid().ToString("N"));

    public AnimalStockTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static NatureAnimals Data(int growthPermille, int winterPermille = 0, int? winterLoss = null) => new()
    {
        ContractVersion = "0.2",
        Species =
        [
            new AnimalSpecies
            {
                Id = "birds",
                Groups = ["nesting"],
                Biomes = ["forest", "swamp"],
                CapPerBiome = 40,
                StartPermille = 500,
                GrowthPerDayPermille = growthPermille,
                Seasons = [new AnimalSeasonFactor { Season = "winter", Permille = winterPermille, LossPerDayPermille = winterLoss }],
            },
        ],
    };

    [Fact]
    public void AStockGrowsTowardsItsLimitAndNeverPastItOnlyWhereTheIslandHasTheBiome()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 3, new MockDecisionPort(), "de");
        var day = host.World.Calendar.TicksPerDay;
        var stock = new AnimalStockSystem(Data(200), day, new HashSet<string>(["forest"], StringComparer.Ordinal));

        Assert.Equal(20, stock.StockOf("birds", "forest"));
        Assert.Equal(0, stock.StockOf("birds", "swamp")); // the island has no swamp: no stock there
        Assert.Equal(500, stock.FactorOf("nesting", 0));
        Assert.Null(stock.FactorOf("grazing", 0)); // no species feeds it: the group grows by season alone

        var previous = 20L;
        for (var tick = day; tick <= 60 * day; tick += day)
        {
            Step(host, stock, tick);
            var now = stock.StockOf("birds", "forest");
            Assert.InRange(now, previous, 40);
            previous = now;
        }

        Assert.InRange(stock.FactorOf("nesting", 0)!.Value, 900, 1000);
    }

    [Fact]
    public void InASeasonWithoutYoungTheStockStaysAsItIs()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 3, new MockDecisionPort(), "de");
        var calendar = host.World.Calendar;
        var stock = new AnimalStockSystem(Data(500, winterPermille: 0), calendar.TicksPerDay, new HashSet<string>(["forest"], StringComparer.Ordinal));
        var winter = Enumerable.Range(1, 4 * calendar.Settings.DaysPerSeason).Select(d => d * calendar.TicksPerDay)
            .First(t => calendar.At(t).SeasonId == "winter");
        Step(host, stock, winter);
        Assert.Equal(20, stock.StockOf("birds", "forest"));
    }

    [Fact]
    public void AHardWinterThinsTheStockAndSpringFillsItAgain()
    {
        // A1533 (D711 section 2): a stock grows and shrinks - the winter's loss takes a share each day, never all at once.
        var host = SimulationHost.CreateEmpty(ContentDirectory, 3, new MockDecisionPort(), "de");
        var calendar = host.World.Calendar;
        var day = calendar.TicksPerDay;
        var stock = new AnimalStockSystem(Data(500, winterPermille: 0, winterLoss: 100), day, new HashSet<string>(["forest"], StringComparer.Ordinal));
        var firstWinter = Enumerable.Range(1, 4 * calendar.Settings.DaysPerSeason).Select(d => d * day).First(t => calendar.At(t).SeasonId == "winter");
        var before = stock.StockOf("birds", "forest");
        var tick = firstWinter;
        for (; calendar.At(tick).SeasonId == "winter"; tick += day)
        {
            var was = stock.StockOf("birds", "forest");
            Step(host, stock, tick);
            Assert.True(stock.StockOf("birds", "forest") <= was, "winter only takes");
        }

        var thinned = stock.StockOf("birds", "forest");
        Assert.True(thinned < before, $"winter thinned the stock: {before} -> {thinned}");
        Assert.True(thinned > 0, "but never emptied it");

        // The next seasons grow it again.
        for (var end = tick + (3 * calendar.Settings.DaysPerSeason * day); tick < end; tick += day)
        {
            Step(host, stock, tick);
        }

        Assert.True(stock.StockOf("birds", "forest") > thinned);
    }

    [Fact]
    public void AnIslandStartsWithHalfFullStocksAndSavesAndLoadsThemWithTheSameHash()
    {
        var original = SimulationHost.CreateGeneratedWorld(ContentDirectory, 7, new MockDecisionPort(), "de", "start_island");
        Assert.NotNull(original.Animals);
        Assert.Equal(500, original.Animals!.FactorOf("nesting", 0));

        original.World.Run((3 * original.World.Calendar.TicksPerDay) + 17);
        var path = Path.Combine(_directory, "world.db");
        SaveGameStore.Save(path, StateCodec.Capture(original));
        var content = ContentSet.Load(ContentDirectory);
        var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
        var loaded = StateCodec.Restore(new SimulationHostFactory(content, settings, new ReplayDecisionPort(original.Decisions.Log), "de"), SaveGameStore.Load(path));

        Assert.Equal(original.World.StateHash(), loaded.World.StateHash());
        Assert.Equal(original.Animals.FactorOf("grazing", 0), loaded.Animals!.FactorOf("grazing", 0));

        // A2805: the wild animals near the inhabitants come back as they were (meta 'creatures').
        Assert.NotEmpty(original.Creatures!.All);
        Assert.Equal(original.Creatures.All, loaded.Creatures!.All);
    }

    private static NatureAnimals Wandering(int wanderPermille, int evenOutPermille) => new()
    {
        ContractVersion = "0.2",
        Species =
        [
            new AnimalSpecies
            {
                Id = "birds",
                Groups = ["nesting"],
                Biomes = ["forest", "freshwater", "swamp"],
                CapPerBiome = 40,
                StartPermille = 500,
                GrowthPerDayPermille = 0,
                EvenOutPerDayPermille = evenOutPermille,
                Seasons = [new AnimalSeasonFactor { Season = "winter", Permille = 1000, GathersIn = ["freshwater"], WanderPerDayPermille = wanderPermille }],
            },
        ],
    };

    [Fact]
    public void InWinterTheBirdsGatherAtTheWaterTheSumStaysTheSameAndInSpringTheyEvenOutAgain()
    {
        // A2803 (TH138 'stocks wander', GWTL #48127): the season's gathers_in draws the stock, never past the limit there.
        var host = SimulationHost.CreateEmpty(ContentDirectory, 3, new MockDecisionPort(), "de");
        var calendar = host.World.Calendar;
        var day = calendar.TicksPerDay;
        var stock = new AnimalStockSystem(Wandering(200, 100), day, new HashSet<string>(["forest", "freshwater", "swamp"], StringComparer.Ordinal));
        var sum = Sum(stock);
        var tick = Enumerable.Range(1, 4 * calendar.Settings.DaysPerSeason).Select(d => d * day).First(t => calendar.At(t).SeasonId == "winter");
        var forest = stock.StockOf("birds", "forest");
        for (; calendar.At(tick).SeasonId == "winter"; tick += day)
        {
            var water = stock.StockOf("birds", "freshwater");
            Step(host, stock, tick);
            Assert.Equal(sum, Sum(stock));
            Assert.InRange(stock.StockOf("birds", "freshwater"), water, 40);
        }

        Assert.Equal(40, stock.StockOf("birds", "freshwater"));
        Assert.True(stock.StockOf("birds", "forest") < forest, "the forest gave");
        Assert.True(stock.StockOf("birds", "swamp") < forest, "the swamp gave as well");

        // Spring has no preference: the stocks even out towards the mean again, still with the same sum.
        var thinnest = stock.StockOf("birds", "forest");
        for (var end = tick + (calendar.Settings.DaysPerSeason * day); tick < end; tick += day)
        {
            Step(host, stock, tick);
            Assert.Equal(sum, Sum(stock));
        }

        Assert.True(stock.StockOf("birds", "forest") > thinnest, "spring evened out");
        Assert.True(stock.StockOf("birds", "freshwater") < 40, "the water gave back");
    }

    [Fact]
    public void WithoutAPreferenceAndAllEquallyFullNothingMoves()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 3, new MockDecisionPort(), "de");
        var day = host.World.Calendar.TicksPerDay;
        var stock = new AnimalStockSystem(Wandering(0, 500), day, new HashSet<string>(["forest", "freshwater", "swamp"], StringComparer.Ordinal));
        var before = stock.Capture().Stock.ToDictionary();
        Step(host, stock, day);
        Assert.Equal(before, stock.Capture().Stock.ToDictionary());
    }

    [Fact]
    public void ASpeciesThatGathersWhereItDoesNotLiveIsRefusedOnLoad()
    {
        var copy = Path.Combine(_directory, "content");
        foreach (var file in Directory.GetFiles(ContentDirectory, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(copy, Path.GetRelativePath(ContentDirectory, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        var path = Path.Combine(copy, "nature", "animals.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        json["species"]![0]!["seasons"]![0]!["gathers_in"] = new System.Text.Json.Nodes.JsonArray("desert_of_nowhere");
        File.WriteAllText(path, json.ToJsonString());
        var error = Assert.Throws<InvalidDataException>(() => ContentSet.Load(copy));
        Assert.Contains("gathers in 'desert_of_nowhere'", error.Message, StringComparison.Ordinal);
    }

    private static long Sum(AnimalStockSystem stock) => stock.Capture().Stock.Values.Sum();

    /// <summary>Steps the stock alone at <paramref name="tick"/> (the world's clock moved there first).</summary>
    private static void Step(SimulationHost host, AnimalStockSystem stock, long tick)
    {
        while (host.World.Tick < tick)
        {
            host.World.Step();
        }

        stock.Advance(host.World);
    }

    [Fact]
    public void AnimalDataThatSpeakOfKillingOrDeadAnimalsAreRefusedAtLoad()
    {
        // A2802 (B2481, B2536): no killing, no dead animals' products - checked with the one word list of the content guard.
        var content = Path.Combine(TestData.Root, "content");
        var guard = GlassWorld.Simulation.Safety.TextGuard.FromJson(File.ReadAllText(Path.Combine(content, "safety", "rules.json")));
        var bad = System.Text.Json.Nodes.JsonNode.Parse("""{ "species": [ { "id": "deer", "yields": "kadaver" }, { "id": "goat", "kill_chance": 1 } ] }""");
        var problems = GlassWorld.Simulation.Content.ContentSet.AnimalDataProblems(bad, guard, "test.json");
        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, p => p.Contains("kadaver", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("kill_chance", StringComparison.Ordinal));

        // The real animal data pass, and with them the whole content loads.
        foreach (var file in new[] { "nature/animals.json", "nature/settings.json", "fauna/ambient.json", "sound/animals.json" })
        {
            var data = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(content, file)));
            Assert.Empty(GlassWorld.Simulation.Content.ContentSet.AnimalDataProblems(data, guard, file));
        }
    }
}
