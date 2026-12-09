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
/// <param name="MoistureShifts">Shift of the moisture a biome needs, by biome id (permille; below 0 more of it); null = none. The data name the biome (review GWTL #634).</param>
/// <param name="TideFactor">Factor on the tide amplitude (0 = no tides) - also for the running world.</param>
/// <param name="NeighbourIslands">Number of neighbour islands (min = max); null = the preset's range.</param>
/// <param name="ResourceFactors">A1773 part 3: factor on the spawn rules of a resource group (content/world/resource_groups.json), by group id; null = none.</param>
/// <param name="AnimalFactor">Factor on every animal species' stock limit per biome - also for the running world.</param>
public sealed record WorldTweaks(
    double SpringFactor = 1.0,
    double LakeFactor = 1.0,
    int SwampMoistureShift = 0,
    IReadOnlyDictionary<string, int>? MoistureShifts = null,
    double TideFactor = 1.0,
    int? NeighbourIslands = null,
    double AnimalFactor = 1.0,
    IReadOnlyDictionary<string, double>? ResourceFactors = null)
{
    /// <summary>No change.</summary>
    public static readonly WorldTweaks None = new();

    /// <summary>Whether nothing is changed (not saved with the world specification, review GW1 #634).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsNone => Math.Abs(SpringFactor - 1.0) < 1e-9 && Math.Abs(LakeFactor - 1.0) < 1e-9 && SwampMoistureShift == 0
        && (MoistureShifts is null || MoistureShifts.Values.All(v => v == 0)) && Math.Abs(TideFactor - 1.0) < 1e-9 && NeighbourIslands is null
        && Math.Abs(AnimalFactor - 1.0) < 1e-9 && !Factors(ResourceFactors).Any();

    /// <inheritdoc/>
    public bool Equals(WorldTweaks? other) =>
        other is not null && SpringFactor.Equals(other.SpringFactor) && LakeFactor.Equals(other.LakeFactor) && SwampMoistureShift == other.SwampMoistureShift
        && Shifts(MoistureShifts).SequenceEqual(Shifts(other.MoistureShifts)) && TideFactor.Equals(other.TideFactor)
        && NeighbourIslands == other.NeighbourIslands && AnimalFactor.Equals(other.AnimalFactor)
        && Factors(ResourceFactors).SequenceEqual(Factors(other.ResourceFactors));

    /// <inheritdoc/>
    public override int GetHashCode() =>
        // Deterministic (the core bans the per-process HashCode): only what equality reads, combined by hand.
        unchecked((((SwampMoistureShift * 31) + (NeighbourIslands ?? -1)) * 31) + Shifts(MoistureShifts).Count()
            + (int)(SpringFactor * 1000) + (int)(LakeFactor * 1000) + (int)(TideFactor * 1000) + (int)(AnimalFactor * 1000) + Factors(ResourceFactors).Count());

    private static IEnumerable<KeyValuePair<string, int>> Shifts(IReadOnlyDictionary<string, int>? shifts) =>
        (shifts ?? new Dictionary<string, int>()).Where(s => s.Value != 0).OrderBy(s => s.Key, StringComparer.Ordinal);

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

    /// <summary>The biome rules with the named biomes' moisture moved (a copy), or the table itself when nothing changes.</summary>
    public Contracts.BiomeTable Apply(Contracts.BiomeTable biomes)
    {
        ArgumentNullException.ThrowIfNull(biomes);
        if (!Shifts(MoistureShifts).Any())
        {
            return biomes;
        }

        var copy = System.Text.Json.JsonSerializer.Deserialize<Contracts.BiomeTable>(System.Text.Json.JsonSerializer.Serialize(biomes))!;
        foreach (var (biome, shift) in Shifts(MoistureShifts))
        {
            foreach (var rule in copy.Rules.Where(r => string.Equals(r.Biome, biome, StringComparison.Ordinal)))
            {
                rule.MinMoisturePermille = Math.Clamp(rule.MinMoisturePermille + shift, 0, rule.MaxMoisturePermille);
            }
        }

        return copy;
    }

    /// <summary>The animal data with every species' stock limit times <see cref="AnimalFactor"/> (a copy), or the data themselves.</summary>
    public Contracts.NatureAnimals Apply(Contracts.NatureAnimals animals)
    {
        ArgumentNullException.ThrowIfNull(animals);
        if (Math.Abs(AnimalFactor - 1.0) < 1e-9)
        {
            return animals;
        }

        var copy = System.Text.Json.JsonSerializer.Deserialize<Contracts.NatureAnimals>(System.Text.Json.JsonSerializer.Serialize(animals))!;
        foreach (var species in copy.Species)
        {
            species.CapPerBiome = Math.Max(1, (int)Math.Round(species.CapPerBiome * AnimalFactor));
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
                MoistureShifts = o.MoistureShifts is { Count: > 0 } shifts ? Merge(tweaks.MoistureShifts, shifts) : tweaks.MoistureShifts,
                TideFactor = o.TideFactor ?? tweaks.TideFactor,
                NeighbourIslands = o.NeighbourIslands ?? tweaks.NeighbourIslands,
                AnimalFactor = o.AnimalFactor ?? tweaks.AnimalFactor,
                ResourceFactors = o.ResourceFactors is { Count: > 0 } factors ? MergeFactors(tweaks.ResourceFactors, factors) : tweaks.ResourceFactors,
            };
        }

        return tweaks;
    }

    /// <summary>The spawn rules with each resource group's factor on density and limit (a copy), or the table itself.</summary>
    public Contracts.SpawnTable Apply(Contracts.SpawnTable spawns, IReadOnlyDictionary<string, string> groupOfType)
    {
        ArgumentNullException.ThrowIfNull(spawns);
        ArgumentNullException.ThrowIfNull(groupOfType);
        var factors = Factors(ResourceFactors).ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
        if (factors.Count == 0)
        {
            return spawns;
        }

        var copy = System.Text.Json.JsonSerializer.Deserialize<Contracts.SpawnTable>(System.Text.Json.JsonSerializer.Serialize(spawns))!;
        foreach (var rule in copy.Spawns)
        {
            if (groupOfType.TryGetValue(rule.ObjectType, out var group) && factors.TryGetValue(group, out var factor))
            {
                rule.Per1000Cells = rule.Per1000Cells > 0 ? Math.Max(1, (int)Math.Round(rule.Per1000Cells * factor)) : 0;
                rule.MaxTotal = rule.MaxTotal > 0 ? Math.Max(1, (int)Math.Round(rule.MaxTotal * factor)) : 0;
            }
        }

        return copy;
    }

    private static IEnumerable<KeyValuePair<string, double>> Factors(IReadOnlyDictionary<string, double>? factors) =>
        (factors ?? new Dictionary<string, double>()).Where(f => Math.Abs(f.Value - 1.0) >= 1e-9).OrderBy(f => f.Key, StringComparer.Ordinal);

    private static Dictionary<string, double> MergeFactors(IReadOnlyDictionary<string, double>? have, IEnumerable<Contracts.ResourceFactor> factors)
    {
        var merged = new Dictionary<string, double>(have ?? new Dictionary<string, double>(), StringComparer.Ordinal);
        foreach (var f in factors)
        {
            merged[f.Group] = f.Factor;
        }

        return merged;
    }

    private static Dictionary<string, int> Merge(IReadOnlyDictionary<string, int>? have, IEnumerable<Contracts.MoistureShift> shifts)
    {
        var merged = new Dictionary<string, int>(have ?? new Dictionary<string, int>(), StringComparer.Ordinal);
        foreach (var s in shifts)
        {
            merged[s.Biome] = s.Permille;
        }

        return merged;
    }
}
