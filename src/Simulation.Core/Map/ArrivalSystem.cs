using GlassWorld.Contracts;
using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Map;

/// <summary>
/// A1393 PR3 (B9 R24, B3101): newcomers from across the water. Only over a connection the inhabitants made themselves - a neighbour
/// island reached by crossing on a craft of their own (B2921: nothing drifts ashore) - never before, and only while the population
/// with them stays within the cap (R25). Once a day at the data's hour one draw from the stream world/arrival decides by the chance
/// for the population (content/world/population.json arrival) whether some arrive, how many, and over which connection; they land on
/// the start island's dry shore on the side of that island (event arrival each: detail = origin, target = the sector they came from).
/// They are strangers of their own group with a little knowledge of the land they came from. No script, nothing about anyone's
/// family. Holds no state of its own (the draw is the world's stream), so the hash does not change by it.
/// </summary>
public sealed class ArrivalSystem : IWorldSystem, IOptionalWorldState
{
    /// <summary>Event: inhabitants arrived from across the water (vocabulary arrival) - detail = origin, target = sector/k they came from.</summary>
    public const string Arrival = "arrival";

    /// <summary>The prefix of an origin: region/&lt;index of the neighbour island&gt;.</summary>
    public const string OriginPrefix = "region/";

    private readonly PopulationSettings _data;
    private readonly WorldMapSystem _map;
    private readonly InhabitantsSystem _inhabitants;
    private readonly CrossingSystem _crossing;

    /// <summary>Creates the system; the data must have an arrival block.</summary>
    public ArrivalSystem(PopulationSettings data, WorldMapSystem map, InhabitantsSystem inhabitants, CrossingSystem crossing)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Arrival is null)
        {
            throw new ArgumentException("population.json has no arrival block.", nameof(data));
        }

        _data = data;
        _map = map ?? throw new ArgumentNullException(nameof(map));
        _inhabitants = inhabitants ?? throw new ArgumentNullException(nameof(inhabitants));
        _crossing = crossing ?? throw new ArgumentNullException(nameof(crossing));
    }

    /// <summary>The next free inhabitant id (the family's numbering); null: ids from the tick.</summary>
    public Func<string>? NextId { get; set; }

    /// <summary>What a newcomer knows from home (the biome it came from, or null); null: nothing.</summary>
    public Action<World, Inhabitant, string?>? KnowFromHome { get; set; }

    /// <inheritdoc />
    public string Name => "arrival";

    /// <inheritdoc />
    public bool HasState => false;

    /// <summary>The origin of the group of a neighbour island and of the newcomers over it.</summary>
    public static string OriginOf(int region) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{OriginPrefix}{region}");

    /// <summary>The biome where a region's small group lives (its first start place), the land its people know; null without one.</summary>
    public static string? HomeBiome(WorldMapSystem map, RegionIsland region)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(region);
        return region.Island.Starts.Count == 0 ? null : map.BiomeAtCell(region.OffsetX + region.Island.Starts[0].X, region.OffsetZ + region.Island.Starts[0].Z);
    }

    /// <inheritdoc />
    public void Advance(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        var arrival = _data.Arrival!;
        if (world.Now.Hour != arrival.Hour || world.Now.Minute != 0 || _map.Regions.Count == 0)
        {
            return;
        }

        // One draw a day: whether, how many, over which connection, who - all from the one stream, before the cap is looked at,
        // so the same world draws the same whatever the cap.
        var rng = world.Random.Get("world/arrival");
        var population = _inhabitants.All.Count();
        var roll = rng.NextInt(0, 1000);
        var size = rng.NextInt(arrival.GroupSize.Min, Math.Max(arrival.GroupSize.Min, arrival.GroupSize.Max) + 1);
        var connections = _map.Regions.ToList();
        var over = connections[rng.NextInt(0, connections.Count)].Region;
        var sexes = Enumerable.Range(0, size).Select(_ => rng.NextInt(0, 2) == 0 ? "female" : "male").ToList();
        if (roll >= ChancePermille(population))
        {
            return;
        }

        size = Math.Min(size, (_data.Cap ?? int.MaxValue) - population);
        var from = _map.CentreOf(over.OffsetX + (over.Island.Map.WidthCells / 2), over.OffsetZ + (over.Island.Map.DepthCells / 2));
        if (size <= 0 || _crossing.LandingOn(-1, from) is not { } shore)
        {
            return;
        }

        var origin = OriginOf(over.Index);
        var biome = HomeBiome(_map, over);
        var group = _inhabitants.All.Select(i => i.Group).DefaultIfEmpty(0).Max() + 1;
        var direction = CrossingSystem.SectorKey(CrossingSystem.SectorTowards(shore, from));
        var members = new List<Inhabitant>();
        for (var n = 0; n < size; n++)
        {
            var id = NextId?.Invoke() ?? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"inh-a{world.Tick}-{n}");
            var who = _inhabitants.AddNewcomer(world, id, sexes[n], group, shore);
            who.Origin = origin;
            KnowFromHome?.Invoke(world, who, biome);
            members.Add(who);
        }

        // They came together: partners to each other like a start group, strangers to all else.
        _inhabitants.BondNewGroup(members);
        foreach (var who in members)
        {
            _inhabitants.Report(new WorldEvent(Arrival, world.Tick, who.Id, null, direction) { Detail = origin });
        }
    }

    /// <summary>The chance per day in permille for a population (linear between the data's points, flat beyond them).</summary>
    public int ChancePermille(int population) => (int)Math.Round(new Behaviour.Curve(_data.Arrival!.ChancePerDayPermille).At(population));

    /// <inheritdoc />
    public void WriteState(StateHasher hasher)
    {
        // No state of its own.
    }
}
