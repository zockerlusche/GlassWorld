using GlassWorld.Simulation.Inhabitants;
using GlassWorld.Simulation.Map;
using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.State;

namespace GlassWorld.Simulation.Exploration;

/// <summary>
/// A1393 PR2a2 (ADR-0010, review GWTL #52151): the seen cells of a reached region as a save game keeps them - its own bit field,
/// like the start island's: the player's view and one set per inhabitant who has looked there, with the last looks.
/// </summary>
/// <param name="Index">The region's index (its neighbour island).</param>
/// <param name="Width">Width of the region's grid in cells.</param>
/// <param name="Depth">Depth of the region's grid in cells.</param>
/// <param name="Player">The player's view of the region (<see cref="CellSet.ToBytes"/>).</param>
/// <param name="Seen">The cells each inhabitant has seen there, by inhabitant id in ordinal order.</param>
/// <param name="Looks">The last look there of each inhabitant (cell index in the region's grid), by inhabitant id.</param>
public sealed record RegionExplorationState(int Index, int Width, int Depth, byte[] Player, IReadOnlyList<KeyValuePair<string, byte[]>> Seen, IReadOnlyList<KeyValuePair<string, LastLook>> Looks);

public sealed partial class ExplorationSystem
{
    // A1393 PR2a2: per reached region its own sight state (only regions somebody has looked at; state, hashed and saved).
    private readonly SortedDictionary<int, RegionSight> _regionSight = [];

    private sealed class RegionSight(int width, int depth)
    {
        public int Width { get; } = width;

        public int Depth { get; } = depth;

        public CellSet Player { get; set; } = new(width, depth);

        public List<int> Revealed { get; } = [];

        public SortedDictionary<string, CellSet> Seen { get; } = new(StringComparer.Ordinal);

        public SortedDictionary<string, LastLook> Looks { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, (int Seen, int Area)> NothingLeft { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// A1393 PR2a2: version of the player's view of a reached region - the number of its cells revealed so far (0 while nobody has
    /// looked there). It only grows; the presentation asks <see cref="RegionRevealedSince"/> for what came after.
    /// </summary>
    public int RegionVersion(int index) => _regionSight.TryGetValue(index, out var sight) ? sight.Player.Count : 0;

    /// <summary>
    /// A1393 PR2a2: the cells of a reached region (index <c>z × width + x</c> in the region's grid) revealed after its view had
    /// <paramref name="version"/> cells, as a copy; version 0 gives the whole view. Asked on the simulation thread.
    /// </summary>
    public int[] RegionRevealedSince(int index, int version)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(version);
        return _regionSight.TryGetValue(index, out var sight) && version < sight.Revealed.Count ? [.. sight.Revealed.Skip(version)] : [];
    }

    /// <summary>A1393 PR2a2: whether an inhabitant has seen the cell (x, z) of a reached region itself.</summary>
    public bool HasSeenInRegion(string inhabitantId, int index, int x, int z) =>
        _regionSight.TryGetValue(index, out var sight) && sight.Seen.TryGetValue(inhabitantId, out var seen) && seen.Contains(x, z);

    // Looking around on a region's grid: the same rule as on the start island, with the region's own heights.
    private void LookOnRegion(Inhabitant inhabitant)
    {
        if (_map.RegionAt(inhabitant.Position) is not { } at)
        {
            return;
        }

        var map = at.Region.Island.Map;
        var sight = RegionSightOf(at.Region);
        var look = new LastLook((at.Z * sight.Width) + at.X, Sight.Cells(_rangeCells + HeightBonusCells(map, at.X, at.Z)));
        var looked = sight.Looks.TryGetValue(inhabitant.Id, out var last);
        if (looked && last == look)
        {
            return;
        }

        sight.Looks[inhabitant.Id] = look;
        if (!sight.Seen.TryGetValue(inhabitant.Id, out var own))
        {
            own = new CellSet(sight.Width, sight.Depth);
            sight.Seen.Add(inhabitant.Id, own);
        }

        var range = look.RangeCells;
        if (looked && last.Cell == look.Cell && range < last.RangeCells)
        {
            return;
        }

        var half = Circle(range);
        for (var dz = -range; dz <= range; dz++)
        {
            var z = at.Z + dz;
            if (z < 0 || z >= sight.Depth)
            {
                continue;
            }

            var reach = half[Math.Abs(dz)];
            var from = Math.Max(0, at.X - reach);
            var to = Math.Min(sight.Width - 1, at.X + reach);
            own.AddRow(z, from, to);
            sight.Player.AddRow(z, from, to, sight.Revealed);
        }
    }

    private RegionSight RegionSightOf(RegionIsland region)
    {
        if (!_regionSight.TryGetValue(region.Index, out var sight))
        {
            _regionSight[region.Index] = sight = new RegionSight(region.Island.Map.WidthCells, region.Island.Map.DepthCells);
        }

        return sight;
    }

    // The frontier on a region's grid: the nearest seen dry cell of the walker's own area next to an unseen one (as on the start island).
    private Position? RegionFrontier(Inhabitant inhabitant)
    {
        if (_map.RegionAt(inhabitant.Position) is not { } at || !_regionSight.TryGetValue(at.Region.Index, out var sight)
            || !sight.Seen.TryGetValue(inhabitant.Id, out var seen))
        {
            return null;
        }

        var region = at.Region;
        var map = region.Island.Map;
        var area = _map.RegionArea(region.Index, at.X, at.Z);
        if (area == 0 || (sight.NothingLeft.TryGetValue(inhabitant.Id, out var known) && known == (seen.Count, area)))
        {
            return null;
        }

        int w = sight.Width, d = sight.Depth;
        var stamp = new bool[w * d];
        var queue = new Queue<int>();
        var first = (at.Z * w) + at.X;
        stamp[first] = true;
        queue.Enqueue(first);
        while (queue.TryDequeue(out var index))
        {
            int x = index % w, z = index / w;
            if (seen.Contains(index) && map.Cell(x, z).Water == WaterKind.None && AtEdgeOf(seen, x, z, w, d))
            {
                return _map.CentreOf(region.OffsetX + x, region.OffsetZ + z);
            }

            foreach (var (dx, dz) in FlowDirections.All)
            {
                int nx = x + dx, nz = z + dz;
                if (nx < 0 || nz < 0 || nx >= w || nz >= d)
                {
                    continue;
                }

                var next = (nz * w) + nx;
                if (!stamp[next] && seen.Contains(next) && _map.RegionArea(region.Index, nx, nz) == area)
                {
                    stamp[next] = true;
                    queue.Enqueue(next);
                }
            }
        }

        sight.NothingLeft[inhabitant.Id] = (seen.Count, area);
        return null;
    }

    private static bool AtEdgeOf(CellSet seen, int x, int z, int width, int depth)
    {
        foreach (var (dx, dz) in Sides)
        {
            int nx = x + dx, nz = z + dz;
            if (nx >= 0 && nz >= 0 && nx < width && nz < depth && !seen.Contains((nz * width) + nx))
            {
                return true;
            }
        }

        return false;
    }

    // Hashed only once somebody has looked at a region: worlds without a crossing keep their hashes.
    private void WriteRegionState(StateHasher hasher)
    {
        if (_regionSight.Count == 0)
        {
            return;
        }

        hasher.Section("exploration/regions").Write(_regionSight.Count);
        foreach (var (index, sight) in _regionSight)
        {
            hasher.Write(index);
            sight.Player.WriteTo(hasher);
            hasher.Write(sight.Seen.Count);
            foreach (var (id, seen) in sight.Seen)
            {
                hasher.Write(id);
                seen.WriteTo(hasher);
            }

            hasher.Write(sight.Looks.Count);
            foreach (var (id, look) in sight.Looks)
            {
                hasher.Write(id).Write(look.Cell).Write(look.RangeCells);
            }
        }
    }

    private List<RegionExplorationState>? CaptureRegions() =>
        _regionSight.Count == 0
            ? null
            : [.. _regionSight.Select(r => new RegionExplorationState(
                r.Key,
                r.Value.Width,
                r.Value.Depth,
                r.Value.Player.ToBytes(),
                [.. r.Value.Seen.Select(s => new KeyValuePair<string, byte[]>(s.Key, s.Value.ToBytes()))],
                [.. r.Value.Looks]))];

    // The regions must be reached (restored) before; a region's saved grid must fit its map.
    private void RestoreRegions(IReadOnlyList<RegionExplorationState>? regions)
    {
        _regionSight.Clear();
        foreach (var saved in regions ?? [])
        {
            if (_map.Regions.FirstOrDefault(r => r.Region.Index == saved.Index) is not { } reached)
            {
                throw new InvalidDataException($"Save game seen cells for region {saved.Index}, which nobody reached.");
            }

            var map = reached.Region.Island.Map;
            if (saved.Width != map.WidthCells || saved.Depth != map.DepthCells)
            {
                throw new InvalidDataException($"Save game seen cells of region {saved.Index} are for {saved.Width} x {saved.Depth} cells, the region has {map.WidthCells} x {map.DepthCells}.");
            }

            var sight = new RegionSight(saved.Width, saved.Depth) { Player = CellSet.FromBytes(saved.Width, saved.Depth, saved.Player) };
            foreach (var (id, bytes) in saved.Seen)
            {
                sight.Seen.Add(id, CellSet.FromBytes(saved.Width, saved.Depth, bytes));
            }

            foreach (var (id, look) in saved.Looks)
            {
                if (look.Cell < 0 || look.Cell >= saved.Width * saved.Depth || look.RangeCells < 1)
                {
                    throw new InvalidDataException($"Save game last look of '{id}' on region {saved.Index} does not fit the region.");
                }

                sight.Looks.Add(id, look);
            }

            sight.Player.CopyTo(sight.Revealed);
            _regionSight.Add(saved.Index, sight);
        }
    }
}
