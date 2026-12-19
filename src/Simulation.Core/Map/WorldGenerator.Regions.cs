using GlassWorld.Simulation.Objects;

namespace GlassWorld.Simulation.Map;

/// <summary>
/// A1393 (B9 R22, ADR-0010): a neighbour island as a region map of its own - generated in world cells with its offset, so the
/// cell (x, z) of <see cref="Island"/> is the world cell (<see cref="OffsetX"/> + x, <see cref="OffsetZ"/> + z).
/// </summary>
/// <param name="Index">The neighbour island's index in the start island's <see cref="GeneratedIsland.Neighbours"/>.</param>
/// <param name="OffsetX">World cell of the region map's cell (0, 0), x.</param>
/// <param name="OffsetZ">World cell of the region map's cell (0, 0), z.</param>
/// <param name="Island">The generated region map; its start places are where its small group lives.</param>
public sealed record RegionIsland(int Index, int OffsetX, int OffsetZ, GeneratedIsland Island)
{
    /// <summary>Whether a world cell lies on this region's map.</summary>
    public bool Contains(int worldX, int worldZ) => Island.Map.Contains(worldX - OffsetX, worldZ - OffsetZ);

    /// <summary>The number of cells of the region's map.</summary>
    public long Cells => (long)Island.Map.WidthCells * Island.Map.DepthCells;
}

public static partial class WorldGenerator
{
    /// <summary>
    /// A1393 (B9 R22, ADR-0010): the region map of the neighbour island <paramref name="index"/> - the same generator as the start
    /// island with the preset's <c>neighbours.region_grid_cells</c>, from a seed derived from (world seed, index) only, start places
    /// for its small group (pairs for <c>GroupSize</c>), no neighbours of its own; centred on the neighbour island's point. A pure
    /// function: the same world gives the same region whenever it is first reached. Null when the preset has no region size or the
    /// index names no neighbour island.
    /// </summary>
    public static RegionIsland? GenerateRegion(WorldGenContent content, ObjectCatalog catalog, string presetId, GeneratedIsland start, int index)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(start);
        if (!content.Presets.TryGetValue(presetId, out var preset) || preset.Neighbours.RegionGridCells is not { } size
            || index < 0 || index >= start.Neighbours.Count)
        {
            return null;
        }

        var neighbour = start.Neighbours[index];
        var seed = Mix(start.Seed ^ Mix(0x5245_4749_4F4E_0000UL + (ulong)index)); // "REGION" + index: no other stream is touched
        var island = Generate(content, catalog, presetId, seed, size, startPairs: Math.Max(1, (neighbour.GroupSize + 1) / 2),
            tweaks: WorldTweaks.None with { NeighbourIslands = 0 });
        var (offsetX, offsetZ) = RegionOffset(start, size, index);
        return new RegionIsland(index, offsetX, offsetZ, island);
    }

    /// <summary>
    /// Review GWTL #52134: where the region map of neighbour <paramref name="index"/> lies - centred on its point, unless it would
    /// overlap the start map or the map of an earlier neighbour; then it moves outward, away from the start map's centre, cell by
    /// cell until it lies free. Depends only on the start island's neighbour list, so every region has its place whether or not the
    /// others were ever reached, and no world position lies on two maps (<see cref="WorldMapSystem.RegionAt"/>).
    /// </summary>
    public static (int X, int Z) RegionOffset(GeneratedIsland start, int size, int index)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, start.Neighbours.Count);
        var width = start.Map.WidthCells;
        var depth = start.Map.DepthCells;
        var placed = new List<(int X, int Z)>(index + 1);
        for (var i = 0; i <= index; i++)
        {
            var n = start.Neighbours[i];
            double dx = n.X - (width / 2.0), dz = n.Z - (depth / 2.0);
            var length = Math.Sqrt((dx * dx) + (dz * dz));
            (dx, dz) = length < 1e-9 ? (1.0, 0.0) : (dx / length, dz / length);
            int x0 = n.X - (size / 2), z0 = n.Z - (size / 2);
            var (x, z) = (x0, z0);
            for (var k = 1; Overlaps(x, z, size, 0, 0, width, depth) || placed.Exists(p => Overlaps(x, z, size, p.X, p.Z, size, size)); k++)
            {
                (x, z) = (x0 + (int)Math.Round(k * dx, MidpointRounding.AwayFromZero), z0 + (int)Math.Round(k * dz, MidpointRounding.AwayFromZero));
            }

            placed.Add((x, z));
        }

        return placed[index];

        static bool Overlaps(int x, int z, int size, int ox, int oz, int w, int d) => x < ox + w && ox < x + size && z < oz + d && oz < z + size;
    }
}
