using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Simulation.Content;
using GlassWorld.Simulation.Data;
using GlassWorld.Simulation.Decisions;
using GlassWorld.Simulation.Nature;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1380 N1 (plan D989, review GW1 #23580, values B2700): the nature takt keeps integer growth sums per group by
/// season (and drought), so a used-up place grows back once the sum since then reaches regrow_hours x 1000; a
/// group with 1000 everywhere grows exactly by the clock and keeps nothing.
/// </summary>
public sealed class NatureTests
{
    private static readonly string ContentDirectory = Path.Combine(TestData.Root, "content");
    private static readonly System.Text.Json.JsonSerializerOptions PlainJson = new() { IncludeFields = true }; // as the save store writes it

    [Fact]
    public void AGroupThatGrowsAtFullSpeedGrowsByTheClockAndKeepsNothing()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 3, new MockDecisionPort(), "de");
        var nature = new NatureSystem(Settings(1000), host.World.Calendar.Settings.TicksPerHour, null);
        Step(host, nature, 5 * nature.TaktTicks);

        Assert.False(nature.HasState);
        Assert.True(nature.Grown("apple", 10, 10 + 48, 48));
        Assert.False(nature.Grown("apple", 10, 10 + 47, 48));
    }

    [Fact]
    public void AFactorFromOutsideMultipliesTheSeasonFactor()
    {
        // GW3 K4 (#25247): e.g. how full an animal stock is - half full, half the growth.
        var host = SimulationHost.CreateEmpty(ContentDirectory, 3, new MockDecisionPort(), "de");
        var nature = new NatureSystem(Settings(1000), host.World.Calendar.Settings.TicksPerHour, null) { FactorOf = (_, _) => 500 };
        var regrow = 3 * nature.TaktTicks;
        Step(host, nature, (2 * regrow) + nature.TaktTicks);

        Assert.True(nature.HasState);
        Assert.False(nature.Grown("apple", 0, (2 * regrow) - 1, regrow));
        Assert.True(nature.Grown("apple", 0, 2 * regrow, regrow));
    }

    [Fact]
    public void SnowInFrostBuildsACoverAndWarmthMeltsIt()
    {
        // TL #25357: always frost and precipitation as the only change - snow builds up, at most the data's most.
        var climate = ContractSerializer.Deserialize<ClimateSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "climate", "temperate.json")));
        climate.Weather.Extremes = null;
        foreach (var row in climate.Weather.Seasons.SelectMany(s => s.Transitions))
        {
            row.To = [new ClimateTransitionTarget { Weather = "rain", Weight = 1 }];
        }

        var data = ContractSerializer.Deserialize<NatureSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "nature", "settings.json")));
        var snow = data.Snow!;
        var (world, nature) = WithWeather(climate, data, heightOffsetTenthC: -2000);
        // Two days: the weather turns to precipitation (snow in this cold) and every such takt adds to the cover.
        world.Run(2 * world.Calendar.TicksPerDay);
        Assert.InRange(nature.SnowMm, snow.PerTaktMm, snow.MaxMm);
        Assert.True(nature.HasState);

        // In a warm world the same cover melts away.
        var (warm, thawing) = WithWeather(climate, data, heightOffsetTenthC: 2000);
        thawing.Restore(nature.Capture() with { SnowMm = nature.SnowMm });
        warm.Run(20 * thawing.TaktTicks + 1);
        Assert.Equal(0, thawing.SnowMm);
    }

    [Fact]
    public void StillWaterCarriesIceOnlyAfterFrostTaktsInARow()
    {
        // A1380 N4 (R11: ice only in frost; GWTL #47750: a state for the look and the senses, no effect yet).
        var climate = ContractSerializer.Deserialize<ClimateSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "climate", "temperate.json")));
        climate.Weather.Extremes = null;
        var data = ContractSerializer.Deserialize<NatureSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "nature", "settings.json")));
        var ice = data.Ice!;
        var (cold, frozen) = WithWeather(climate, data, heightOffsetTenthC: -2000);

        // One takt short of the data's frost takts in a row: no ice yet; then there is.
        cold.Run(ice.AfterFrostTakts * frozen.TaktTicks);
        Assert.False(frozen.IceOnStillWater(cold.Tick), "one takt short");
        cold.Run((2 * frozen.TaktTicks) + 1);
        Assert.True(frozen.IceOnStillWater(cold.Tick));

        // A pure function of the series: asking at an earlier tick gives what held then.
        Assert.False(frozen.IceOnStillWater(frozen.TaktTicks));

        // In a warm world never.
        var (warm, open) = WithWeather(climate, data, heightOffsetTenthC: 2000);
        warm.Run((ice.AfterFrostTakts + 4) * open.TaktTicks);
        Assert.False(open.IceOnStillWater(warm.Tick));
    }

    [Fact]
    public void NoSnowLiesWhereAFireWarms()
    {
        // TL #25397: the island-wide cover melts locally in the warmth of a heat source.
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 23, new MockDecisionPort(), "de", "start_island");
        host.World.Run(1);
        host.Nature!.Restore(host.Nature.Capture() with { SnowMm = 100 });
        var at = host.Inhabitants.All.First().Position;
        var far = new Position(at.X + 50, at.Z);
        host.Objects.Spawn("fire", at);

        Assert.Equal(0, host.SnowMmAt(at));
        Assert.Equal(100, host.SnowMmAt(far));
    }

    [Fact]
    public void AtHalfSpeedAPlaceNeedsTwiceAsLong()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 3, new MockDecisionPort(), "de");
        var nature = new NatureSystem(Settings(500), host.World.Calendar.Settings.TicksPerHour, null);
        var regrow = 3 * nature.TaktTicks;
        Step(host, nature, (2 * regrow) + nature.TaktTicks);

        Assert.True(nature.HasState);
        Assert.False(nature.Grown("apple", 0, regrow, regrow));
        Assert.False(nature.Grown("apple", 0, (2 * regrow) - 1, regrow));
        Assert.True(nature.Grown("apple", 0, 2 * regrow, regrow));

        // A type without a group grows by the clock.
        Assert.True(nature.Grown("dry_wood", 0, regrow, regrow));
    }

    [Fact]
    public void TheAnswerDoesNotDependOnWhenItIsAsked()
    {
        var host = SimulationHost.CreateEmpty(ContentDirectory, 3, new MockDecisionPort(), "de");
        var nature = new NatureSystem(Settings(300), host.World.Calendar.Settings.TicksPerHour, null);
        var regrow = 2 * nature.TaktTicks;
        Step(host, nature, 4 * nature.TaktTicks);
        var early = nature.Grown("apple", 5, 5 + (regrow * 3), regrow);
        Step(host, nature, 6 * nature.TaktTicks);
        Assert.Equal(early, nature.Grown("apple", 5, 5 + (regrow * 3), regrow));
    }

    [Fact]
    public void AYearOfSumsStaysSmallInTheSave()
    {
        // Review GW1 #23580 (C): the series grow with time - one year of the shipped groups stays small.
        var host = SimulationHost.CreateEmpty(ContentDirectory, 3, new MockDecisionPort(), "de");
        var data = ContentSet.Load(ContentDirectory).Nature!;
        var nature = new NatureSystem(data, host.World.Calendar.Settings.TicksPerHour, null);
        var year = host.World.Calendar.TicksPerSeason * host.World.Calendar.Settings.Seasons.Count;
        Step(host, nature, year);

        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(nature.Capture());
        Assert.True(bytes.Length < 100_000, $"{bytes.Length} bytes for a year");
    }

    [Fact]
    public void TheSumsSurviveSavingAndLoading()
    {
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 7, new MockDecisionPort(), "de", "start_island");
        host.World.Run(host.World.Calendar.TicksPerDay / 2);
        Assert.NotNull(host.Nature);
        Assert.True(host.Nature!.HasState);

        var path = Path.Combine(Path.GetTempPath(), "gw-nature-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
            var loaded = StateCodec.Restore(new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, new MockDecisionPort(), "de"), SaveGameStore.Load(path));
            Assert.Equal(host.World.StateHash(), loaded.World.StateHash());
            Assert.Equal(host.Nature.Grown("apple", 0, host.World.Tick, 72), loaded.Nature!.Grown("apple", 0, loaded.World.Tick, 72));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(new long[0])]
    [InlineData(new long[] { 5 })]
    [InlineData(new long[] { 0, 60000, 120000, 180000, 216000, 252000, 252000, 252000, 312000 })]
    [InlineData(new long[] { -4, -10, 7, 7, long.MaxValue / 2, 3 })]
    public void APackedSeriesComesBackAsItWas(long[] series)
    {
        // A1508: runs of equal steps, lossless - the world and its answers do not change.
        var packed = NatureSeriesCodec.Pack(series);
        Assert.Equal(series, NatureSeriesCodec.Unpack(packed));
    }

    [Fact]
    public void ABrokenPackedSeriesIsRefused()
    {
        Assert.Throws<InvalidDataException>(() => NatureSeriesCodec.Unpack([3, 0, 1, 1]));
        Assert.Throws<InvalidDataException>(() => NatureSeriesCodec.Unpack([2, 0, 1]));
        Assert.Throws<InvalidDataException>(() => NatureSeriesCodec.Unpack([2, 0, 1, 0]));
    }

    [Fact]
    public void TheSavedSumsAreSmallAndASaveFromBeforeWithThePlainFormStillLoads()
    {
        // A1508 (save growth): the series grow by one value per takt for ever; saved as runs they stay small.
        var host = SimulationHost.CreateGeneratedWorld(ContentDirectory, 7, new MockDecisionPort(), "de", "start_island");
        host.World.Run(host.World.Calendar.TicksPerDay * 2);
        var state = host.Nature!.Capture();
        var plain = System.Text.Json.JsonSerializer.Serialize(state, PlainJson);
        var packed = System.Text.Json.JsonSerializer.Serialize(NatureSeriesCodec.Pack(state));
        Assert.True(packed.Length * 5 < plain.Length, $"packed {packed.Length} vs plain {plain.Length} chars");

        var path = Path.Combine(Path.GetTempPath(), "gw-nature-old-" + Guid.NewGuid().ToString("N") + ".sqlite");
        try
        {
            SaveGameStore.Save(path, StateCodec.Capture(host));
            var settings = ContractSerializer.Deserialize<DeciderSettings>(File.ReadAllText(Path.Combine(ContentDirectory, "decider", "settings.json")));
            var factory = new SimulationHostFactory(ContentSet.Load(ContentDirectory), settings, new MockDecisionPort(), "de");
            Assert.Equal(host.World.StateHash(), StateCodec.Restore(factory, SaveGameStore.Load(path)).World.StateHash());

            // As a save from before A1508: the plain form under "nature", no packed entry, no checksum.
            File.Delete(path + ".sha256");
            using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "DELETE FROM meta WHERE key = 'nature_packed'; INSERT INTO meta VALUES('nature', $plain);";
                command.Parameters.AddWithValue("$plain", plain);
                command.ExecuteNonQuery();
            }

            var old = StateCodec.Restore(factory, SaveGameStore.Load(path));
            old.ResendPendingAfterLoad(); // every loader does (GWTL #50680): a question out at the save goes out again (A3148: one is now)
            Assert.Equal(host.World.StateHash(), old.World.StateHash());
            host.World.Run(120);
            old.World.Run(120);
            Assert.Equal(host.World.StateHash(), old.World.StateHash());
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".sha256");
        }
    }

    private static NatureSettings Settings(int permille) => new()
    {
        ContractVersion = "0.2",
        TaktMinutes = 60,
        Groups = [new NatureGroup { Id = "fruit", Seasons = [new SeasonGrowth { Season = "spring", Permille = permille }] }],
        Types = [new NatureType { Type = "apple", Group = "fruit" }],
    };

    private static void Step(SimulationHost host, NatureSystem nature, long ticks)
    {
        for (var i = 0; i < ticks; i++)
        {
            nature.Advance(host.World);
            host.World.Run(1);
        }

        nature.Advance(host.World);
    }

    private static (World World, NatureSystem Nature) WithWeather(ClimateSettings climate, NatureSettings data, int heightOffsetTenthC)
    {
        var content = ContentSet.Load(ContentDirectory);
        var world = new World(9, content.Calendar);
        var settings = world.Calendar.Settings;
        var weather = new Weather.WeatherSystem(climate, heightOffsetTenthC, settings.TicksPerHour, settings.HoursPerDay, 9);
        world.Add(weather);
        var nature = new NatureSystem(data, settings.TicksPerHour, weather);
        world.Add(nature);
        return (world, nature);
    }
}
