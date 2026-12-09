namespace GlassWorld.Simulation.Map;

/// <summary>
/// A1773 (B2805 'Erweitert'): the generator values the further controls of the new-world window set (springs, lakes and
/// swamp, forest and meadow, tides, neighbour islands) - from the options of content/player/world_options.json, combined
/// over all controls. Every value is applied to a copy of the preset and the biome rules; the content stays as written.
/// The defaults change nothing, so a world without these controls (every save from before) is generated as before.
/// </summary>
/// <param name="SpringFactor">Factor on the preset's highest number of springs.</param>
/// <param name="LakeFactor">Factor on the lake area per inflow.</param>
/// <param name="SwampMoistureShift">Shift of the moisture a swamp needs (permille; below 0 more swamp).</param>
/// <param name="ForestMoistureShift">Shift of the moisture the forest biome needs (permille; below 0 more forest).</param>
/// <param name="TideFactor">Factor on the tide amplitude (0 = no tides) - also for the running world.</param>
/// <param name="NeighbourIslands">Number of neighbour islands (min = max); null = the preset's range.</param>
public sealed record WorldTweaks(
    double SpringFactor = 1.0,
    double LakeFactor = 1.0,
    int SwampMoistureShift = 0,
    int ForestMoistureShift = 0,
    double TideFactor = 1.0,
    int? NeighbourIslands = null)
{
    /// <summary>No change.</summary>
    public static readonly WorldTweaks None = new();

    /// <summary>The biome whose moisture rule <see cref="ForestMoistureShift"/> moves.</summary>
    public const string ForestBiome = "forest";

    /// <summary>Whether nothing is changed (not saved with the world specification, review GW1 #634).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsNone => Equals(None);

    /// <summary>The preset with these values (a copy), or the preset itself when nothing changes.</summary>
    public Contracts.WorldPreset Apply(Contracts.WorldPreset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        if (Math.Abs(SpringFactor - 1.0) < 1e-9 && Math.Abs(LakeFactor - 1.0) < 1e-9 && SwampMoistureShift == 0
            && Math.Abs(TideFactor - 1.0) < 1e-9 && NeighbourIslands is null)
        {
            return preset;
        }

        var copy = System.Text.Json.JsonSerializer.Deserialize<Contracts.WorldPreset>(System.Text.Json.JsonSerializer.Serialize(preset))!;
        copy.Water.Springs.MaxCount = Math.Max(0, (int)Math.Round(copy.Water.Springs.MaxCount * SpringFactor));
        copy.Water.LakeAreaPerInflowPermille = Math.Max(0, (int)Math.Round(copy.Water.LakeAreaPerInflowPermille * LakeFactor));
        copy.Water.SwampMinMoisturePermille = Math.Clamp(copy.Water.SwampMinMoisturePermille + SwampMoistureShift, 0, 1000);
        copy.Tides.Amplitude = Math.Max(0, (int)Math.Round(copy.Tides.Amplitude * TideFactor));
        if (NeighbourIslands is { } islands)
        {
            copy.Neighbours.Islands.Min = islands;
            copy.Neighbours.Islands.Max = islands;
        }

        return copy;
    }

    /// <summary>The biome rules with the forest's moisture moved (a copy), or the table itself when nothing changes.</summary>
    public Contracts.BiomeTable Apply(Contracts.BiomeTable biomes)
    {
        ArgumentNullException.ThrowIfNull(biomes);
        if (ForestMoistureShift == 0)
        {
            return biomes;
        }

        var copy = System.Text.Json.JsonSerializer.Deserialize<Contracts.BiomeTable>(System.Text.Json.JsonSerializer.Serialize(biomes))!;
        foreach (var rule in copy.Rules.Where(r => string.Equals(r.Biome, ForestBiome, StringComparison.Ordinal)))
        {
            rule.MinMoisturePermille = Math.Clamp(rule.MinMoisturePermille + ForestMoistureShift, 0, rule.MaxMoisturePermille);
        }

        return copy;
    }

    /// <summary>The combined values of the chosen options (one per control; an option without a value leaves it).</summary>
    public static WorldTweaks Of(IEnumerable<Contracts.ExtendedOption> chosen)
    {
        ArgumentNullException.ThrowIfNull(chosen);
        var tweaks = None;
        foreach (var o in chosen)
        {
            tweaks = tweaks with
            {
                SpringFactor = o.SpringFactor ?? tweaks.SpringFactor,
                LakeFactor = o.LakeFactor ?? tweaks.LakeFactor,
                SwampMoistureShift = o.SwampMoistureShift ?? tweaks.SwampMoistureShift,
                ForestMoistureShift = o.ForestMoistureShift ?? tweaks.ForestMoistureShift,
                TideFactor = o.TideFactor ?? tweaks.TideFactor,
                NeighbourIslands = o.NeighbourIslands ?? tweaks.NeighbourIslands,
            };
        }

        return tweaks;
    }
}
