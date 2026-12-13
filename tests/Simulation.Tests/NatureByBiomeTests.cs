using GlassWorld.Contracts;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Nature;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A2968 (TH138, GWTL #48196): what animals leave behind grows where the animals are - the nature takt keeps the growth of a
/// group per biome by the stocks there, so the wandering of A2803 shows in the finds.
/// </summary>
public sealed class NatureByBiomeTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");

    [Fact]
    public void InWinterMoreFeathersGrowAtTheWaterThanInTheForestAndAPlaceWithoutBirdsGrowsByTheIsland()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 3, new MockDecisionPort(), "de");
        var calendar = host.World.Calendar;
        var day = calendar.TicksPerDay;
        var nature = new NatureSystem(Settings(), calendar.Settings.TicksPerHour, null);
        var stock = new AnimalStockSystem(Birds(), day, new HashSet<string>(["forest", "freshwater", "swamp"], StringComparer.Ordinal));
        nature.FactorOf = stock.FactorOf;
        nature.FactorsByBiome = stock.FactorsByBiome;

        var winterStart = Enumerable.Range(1, 4 * calendar.Settings.DaysPerSeason).Select(d => d * day).First(t => calendar.At(t).SeasonId == "winter");
        var winterEnd = winterStart + (calendar.Settings.DaysPerSeason * day);

        // As in the host: the takt reads the stocks at its start, the stocks step after it.
        while (host.World.Tick < winterEnd)
        {
            nature.Advance(host.World);
            stock.Advance(host.World);
            host.World.Run(1);
        }

        nature.Advance(host.World);

        // The birds gathered at the water in winter (A2803): from the second winter day on more feathers grow there.
        var from = winterStart + day;
        var water = nature.GrowthBetween("feather", "freshwater", from, winterEnd);
        var forest = nature.GrowthBetween("feather", "forest", from, winterEnd);
        var island = nature.GrowthBetween("feather", null, from, winterEnd);
        Assert.True(water > forest, $"more feathers at the water ({water}) than in the forest ({forest})");
        Assert.InRange(island, forest, water);

        // A biome no bird lives in grows by the island's factor, as before A2968.
        Assert.Equal(island, nature.GrowthBetween("feather", "meadow", from, winterEnd));

        // Grown answers by the same sums: a place at the water is back before one in the forest.
        var regrow = (water + forest) / 2 / 1000;
        Assert.True(nature.Grown("feather", "freshwater", from, winterEnd, regrow));
        Assert.False(nature.Grown("feather", "forest", from, winterEnd, regrow));

        // A save keeps the sums per biome: a restored takt answers the same.
        var restored = new NatureSystem(Settings(), calendar.Settings.TicksPerHour, null);
        restored.Restore(nature.Capture());
        Assert.Equal(water, restored.GrowthBetween("feather", "freshwater", from, winterEnd));
        Assert.Equal(Hash(nature), Hash(restored));
    }

    [Fact]
    public void WithoutAStockPerBiomeEveryBiomeGrowsByTheGroup()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 3, new MockDecisionPort(), "de");
        var nature = new NatureSystem(Settings(), host.World.Calendar.Settings.TicksPerHour, null) { FactorOf = (_, _) => 500 };
        for (var i = 0; i < 5 * nature.TaktTicks; i++)
        {
            nature.Advance(host.World);
            host.World.Run(1);
        }

        nature.Advance(host.World);
        var now = host.World.Tick;
        Assert.Equal(nature.GrowthBetween("feather", 0, now), nature.GrowthBetween("feather", "freshwater", 0, now));
        Assert.Equal(nature.GrowthBetween("feather", 0, now), nature.GrowthBetween("feather", "forest", 0, now));
    }

    private static string Hash(NatureSystem nature)
    {
        using var hasher = new GlassWorld.Simulation.State.StateHasher();
        nature.WriteState(hasher);
        return hasher.Finish();
    }

    private static NatureSettings Settings() => new()
    {
        ContractVersion = "0.2",
        TaktMinutes = 60,
        Groups = [new NatureGroup { Id = "plumage", Seasons = [new SeasonGrowth { Season = "spring", Permille = 1000 }] }],
        Types = [new NatureType { Type = "feather", Group = "plumage" }],
    };

    private static NatureAnimals Birds() => new()
    {
        ContractVersion = "0.2",
        Species =
        [
            new AnimalSpecies
            {
                Id = "birds",
                Groups = ["plumage"],
                Biomes = ["forest", "freshwater", "swamp"],
                CapPerBiome = 40,
                StartPermille = 500,
                GrowthPerDayPermille = 0,
                EvenOutPerDayPermille = 100,
                Seasons = [new AnimalSeasonFactor { Season = "winter", Permille = 1000, GathersIn = ["freshwater"], WanderPerDayPermille = 200 }],
            },
        ],
    };
}
