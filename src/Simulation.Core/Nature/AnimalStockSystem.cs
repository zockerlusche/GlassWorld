using GlassWorld.Contracts;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Nature;

/// <summary>The animal stocks as saved (B4b K4): "species|biome" → stock in thousandths of an animal.</summary>
/// <param name="Stock">Stock per species and biome, in thousandths (integers only, deterministic).</param>
public sealed record AnimalStockState(IReadOnlyDictionary<string, long> Stock);

/// <summary>
/// B4b K4 (A1577, D711 §2, B2645): animals as a stock per species and biome - one number that grows towards a limit
/// and shrinks again, no animal of its own and no killing (B2481). Once per game day each stock grows logistically by the
/// data's rate and season factor and loses the season's share (A1533: a hard winter thins it, spring fills it again). How full the stocks of a species are scales the growth groups of what it leaves behind (egg, wool,
/// feather, dung) through <see cref="FactorOf"/> (GW4's hook in the nature takt). A2803 (TH138, GWTL #48127): stocks wander -
/// in a season with <c>gathers_in</c> a share of the stock in the species' other biomes moves there each day (only up to
/// the limits there), without one the biomes even out slowly towards the species' mean fullness; the species' sum stays
/// the same, in whole thousandths. The system runs after the nature
/// takt in a tick, so the takt always reads the stock as it was at its start (a run, a replay and a load agree).
/// </summary>
public sealed class AnimalStockSystem : IWorldSystem, IOptionalWorldState
{
    private const long Milli = 1000;
    private readonly NatureAnimals _data;
    private readonly long _ticksPerDay;
    private readonly SortedDictionary<string, long> _stock = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, long> _cap = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<string>> _keysOfGroup = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SortedDictionary<string, List<string>>> _keysOfGroupByBiome = new(StringComparer.Ordinal);
    private long _lastDay = -1;

    /// <summary>Sets up the stocks of the biomes the island has (<paramref name="biomesOnIsland"/>), each at its start share.</summary>
    public AnimalStockSystem(NatureAnimals data, long ticksPerDay, IReadOnlySet<string> biomesOnIsland)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        ArgumentNullException.ThrowIfNull(biomesOnIsland);
        _ticksPerDay = Math.Max(1, ticksPerDay);
        foreach (var species in data.Species)
        {
            foreach (var biome in species.Biomes.Where(biomesOnIsland.Contains))
            {
                var key = Key(species.Id, biome);
                var cap = species.CapPerBiome * Milli;
                _cap[key] = cap;
                _stock[key] = cap * species.StartPermille / 1000;
                foreach (var group in species.Groups)
                {
                    if (!_keysOfGroup.TryGetValue(group, out var keys))
                    {
                        _keysOfGroup[group] = keys = [];
                    }

                    keys.Add(key);
                    if (!_keysOfGroupByBiome.TryGetValue(group, out var byBiome))
                    {
                        _keysOfGroupByBiome[group] = byBiome = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
                    }

                    if (!byBiome.TryGetValue(biome, out var inBiome))
                    {
                        byBiome[biome] = inBiome = [];
                    }

                    inBiome.Add(key);
                }
            }
        }
    }

    /// <inheritdoc/>
    public string Name => "animals";

    /// <inheritdoc/>
    public bool HasState => _stock.Count > 0;

    /// <summary>The stock of a species in a biome in whole animals (rounded down), 0 when it does not live there.</summary>
    public long StockOf(string species, string biome) => _stock.TryGetValue(Key(species, biome), out var stock) ? stock / Milli : 0;

    /// <summary>
    /// The factor (permille) by which the stocks scale a growth group: their sum over their limits; null when no stock
    /// feeds the group (it grows by season alone). Hook for <see cref="NatureSystem.FactorOf"/>; the takt is not needed,
    /// the stock changes only after the nature takt has opened in a tick.
    /// </summary>
    public int? FactorOf(string group, long takt)
    {
        if (!_keysOfGroup.TryGetValue(group, out var keys) || keys.Count == 0)
        {
            return null;
        }

        long stock = 0;
        long cap = 0;
        foreach (var key in keys)
        {
            stock += _stock[key];
            cap += _cap[key];
        }

        return cap <= 0 ? 0 : (int)(stock * 1000 / cap);
    }

    /// <summary>
    /// A2968: the factor (permille) of a group in each biome where a stock feeds it - the stocks there over their limits, so
    /// eggs, feathers and wool follow the animals when they wander (A2803). Null when no stock feeds the group; a biome
    /// without such a stock is left out (it grows by the island's factor). In ordinal biome order.
    /// </summary>
    public IReadOnlyList<(string Biome, int Permille)>? FactorsByBiome(string group, long takt)
    {
        if (!_keysOfGroupByBiome.TryGetValue(group, out var byBiome) || byBiome.Count == 0)
        {
            return null;
        }

        var factors = new List<(string Biome, int Permille)>(byBiome.Count);
        foreach (var (biome, keys) in byBiome)
        {
            long stock = 0;
            long cap = 0;
            foreach (var key in keys)
            {
                stock += _stock[key];
                cap += _cap[key];
            }

            factors.Add((biome, cap <= 0 ? 0 : (int)(stock * 1000 / cap)));
        }

        return factors;
    }

    /// <inheritdoc/>
    public void Advance(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        var day = world.Tick / _ticksPerDay;
        if (world.Tick % _ticksPerDay != 0 || day == _lastDay)
        {
            return;
        }

        _lastDay = day;
        if (world.Tick == 0)
        {
            return;
        }

        var season = world.Now.SeasonId;
        foreach (var species in _data.Species)
        {
            var inSeason = species.Seasons?.FirstOrDefault(s => string.Equals(s.Season, season, StringComparison.Ordinal));
            var factor = inSeason?.Permille ?? 1000;
            var lossPermille = inSeason?.LossPerDayPermille ?? 0;
            foreach (var biome in species.Biomes)
            {
                var key = Key(species.Id, biome);
                if (!_stock.TryGetValue(key, out var stock))
                {
                    continue;
                }

                // Logistic: the stock grows by its rate and the season, slower the nearer it is to the limit; never past it.
                var cap = _cap[key];
                // One division at the end (review GW4 #422): rounding in each step let a small stock stop growing. Int128
                // keeps the product exact (stock and limit in thousandths x rate x season x room).
                var growth = (long)((Int128)stock * species.GrowthPerDayPermille * factor * (cap - stock) / ((Int128)1_000_000 * cap));
                // A1533: the season's loss, a share of the stock (it thins, it never empties in one day).
                var loss = stock * lossPermille / 1000;
                _stock[key] = Math.Clamp(stock + growth - loss, 0, cap);
            }

            Wander(species, inSeason);
        }
    }

    /// <summary>
    /// A2803: the stocks of a species move between its biomes on the island - to the season's <c>gathers_in</c>, or, without
    /// a preference, slowly towards the mean fullness. Whole thousandths only; what leaves one biome arrives in another.
    /// </summary>
    private void Wander(AnimalSpecies species, AnimalSeasonFactor? inSeason)
    {
        var keys = species.Biomes.Select(b => (Biome: b, Key: Key(species.Id, b))).Where(k => _stock.ContainsKey(k.Key)).ToList();
        if (keys.Count < 2)
        {
            return;
        }

        if (inSeason?.GathersIn is { Count: > 0 } gathers && (inSeason.WanderPerDayPermille ?? 0) > 0)
        {
            var into = keys.Where(k => gathers.Contains(k.Biome, StringComparer.Ordinal)).Select(k => k.Key).ToList();
            var from = keys.Where(k => !gathers.Contains(k.Biome, StringComparer.Ordinal)).Select(k => k.Key).ToList();
            if (into.Count == 0 || from.Count == 0)
            {
                return;
            }

            var wanted = from.Select(k => _stock[k] * inSeason.WanderPerDayPermille!.Value / 1000).ToList();
            var rooms = into.Select(k => _cap[k] - _stock[k]).ToList();
            Move(from, wanted, into, rooms);
            return;
        }

        if ((species.EvenOutPerDayPermille ?? 0) <= 0)
        {
            return;
        }

        // The mean fullness of the species: every biome's share of the sum by its limit.
        var all = keys.Select(k => k.Key).ToList();
        long sum = 0;
        long caps = 0;
        foreach (var key in all)
        {
            sum += _stock[key];
            caps += _cap[key];
        }

        if (caps <= 0)
        {
            return;
        }

        var targets = all.Select(k => (long)((Int128)_cap[k] * sum / caps)).ToList();
        var givers = new List<string>();
        var gives = new List<long>();
        var takers = new List<string>();
        var needs = new List<long>();
        for (var i = 0; i < all.Count; i++)
        {
            var distance = _stock[all[i]] - targets[i];
            if (distance > 0)
            {
                givers.Add(all[i]);
                gives.Add(distance * species.EvenOutPerDayPermille!.Value / 1000);
            }
            else if (distance < 0)
            {
                takers.Add(all[i]);
                needs.Add(-distance);
            }
        }

        Move(givers, gives, takers, needs);
    }

    /// <summary>
    /// Moves what the givers want to give to the takers, at most what the takers can take (each by its share of the room,
    /// the rest one thousandth at a time in their order - the biome order of the species' data, so the front takers get the
    /// rounding rest; review GW1 #667). The sum of all stocks stays the same.
    /// </summary>
    private void Move(List<string> givers, List<long> gives, List<string> takers, List<long> rooms)
    {
        long wanted = gives.Sum();
        long room = rooms.Sum();
        var moving = Math.Min(wanted, room);
        if (moving <= 0)
        {
            return;
        }

        long given = 0;
        for (var i = 0; i < givers.Count; i++)
        {
            // Each giver gives its share of what can move (rounded down), so no stock goes below what it had to give.
            var part = (long)((Int128)gives[i] * moving / wanted);
            _stock[givers[i]] -= part;
            given += part;
        }

        long arrived = 0;
        var parts = new long[takers.Count];
        for (var i = 0; i < takers.Count; i++)
        {
            parts[i] = (long)((Int128)rooms[i] * given / room);
            arrived += parts[i];
        }

        // What rounding left over goes to the takers in their order, never past their room.
        for (var i = 0; arrived < given && i < takers.Count; i++)
        {
            var more = Math.Min(given - arrived, rooms[i] - parts[i]);
            parts[i] += more;
            arrived += more;
        }

        for (var i = 0; i < takers.Count; i++)
        {
            _stock[takers[i]] += parts[i];
        }
    }

    /// <inheritdoc/>
    public void WriteState(StateHasher hasher)
    {
        ArgumentNullException.ThrowIfNull(hasher);
        hasher.Write(_stock.Count);
        foreach (var (key, stock) in _stock)
        {
            hasher.Write(key).Write(stock);
        }
    }

    /// <summary>The state to save.</summary>
    public AnimalStockState Capture() => new(new SortedDictionary<string, long>(_stock, StringComparer.Ordinal));

    /// <summary>Takes a saved state; stocks of biomes the island does not have (or no longer in the data) are left out.</summary>
    public void Restore(AnimalStockState? state)
    {
        if (state is null)
        {
            return;
        }

        foreach (var (key, stock) in state.Stock)
        {
            if (_cap.TryGetValue(key, out var cap))
            {
                _stock[key] = Math.Clamp(stock, 0, cap);
            }
        }
    }

    private static string Key(string species, string biome) => species + "|" + biome;
}
