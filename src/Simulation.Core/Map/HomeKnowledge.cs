using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Map;

/// <summary>
/// A1393 PR3 (B9 R24, B3101; content/world/population.json origin_knowledge): what one brings from home - up to a number of kinds of
/// thing that grow or lie in the biome one came from (content/world/spawns.json), each with the data's properties as the world has
/// them, believed with the data's confidence, source origin. Drawn from the inhabitant's own stream.
/// </summary>
public sealed class HomeKnowledge
{
    private readonly int _types;
    private readonly List<string> _properties;
    private readonly double _confidence;
    private readonly Dictionary<string, List<string>> _byBiome;
    private readonly Func<string, string, bool> _hasProperty;

    /// <summary>Creates it from the data, the spawns (biome to kinds) and the world's truth (type, property).</summary>
    public HomeKnowledge(int types, IEnumerable<string> properties, double confidence, IEnumerable<(string Biome, string Type)> spawns, Func<string, string, bool> hasProperty)
    {
        ArgumentNullException.ThrowIfNull(properties);
        ArgumentNullException.ThrowIfNull(spawns);
        _types = types;
        _properties = [.. properties];
        _confidence = confidence;
        _hasProperty = hasProperty ?? throw new ArgumentNullException(nameof(hasProperty));
        _byBiome = spawns.GroupBy(s => s.Biome, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(s => s.Type).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
    }

    /// <summary>Gives the inhabitant what it knows from the biome it came from (nothing for null or a biome without kinds).</summary>
    public void Teach(World world, Inhabitant who, string? biome)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(who);
        if (biome is null || !_byBiome.TryGetValue(biome, out var kinds) || kinds.Count == 0)
        {
            return;
        }

        var rng = world.Random.Get($"world/origin/{who.Id}");
        var pool = kinds.ToList();
        for (var n = 0; n < Math.Min(_types, pool.Count); n++)
        {
            var pick = n + rng.NextInt(0, pool.Count - n);
            (pool[n], pool[pick]) = (pool[pick], pool[n]);
            foreach (var property in _properties)
            {
                who.Beliefs.Set(pool[n], property, _hasProperty(pool[n], property), _confidence, KnowledgeSources.Origin, null, world.Tick);
            }
        }
    }
}
