using GlassWorld.Contracts;

namespace GlassWorld.Simulation.Inventions;

/// <summary>
/// A building plan laid into a coarse raster once, when the core accepts it (A3206, D4694 Nr. 2): the core measures what
/// the built thing is - how much it holds, whether there is covered room in it, which spaces it encloses - from geometry,
/// never from shape names. Integer millimetres throughout; a part's turn about y is rounded to whole degrees and taken from
/// a fixed integer table, so the raster is the same on every platform. Each part is rastered the way the presentation
/// draws it (BuildPlanNode.MeshFor): round shapes use the larger of x and z as diameter, a ring lies flat with a band of at
/// most half its radius, an open hemisphere is a bowl open at the top. A part thinner than a cell still fills one cell.
/// </summary>
public sealed class PlanGeometry
{
    private const long Micro = 1_000_000;

    // sin(0..90 degrees) in millionths, rounded once - a table instead of Math.Sin, whose last bit may differ by platform.
    private static readonly int[] SinTable =
    [
        0, 17452, 34899, 52336, 69756, 87156, 104528, 121869, 139173, 156434, 173648, 190809, 207912, 224951, 241922,
        258819, 275637, 292372, 309017, 325568, 342020, 358368, 374607, 390731, 406737, 422618, 438371, 453990,
        469472, 484810, 500000, 515038, 529919, 544639, 559193, 573576, 587785, 601815, 615661, 629320, 642788,
        656059, 669131, 681998, 694658, 707107, 719340, 731354, 743145, 754710, 766044, 777146, 788011, 798636,
        809017, 819152, 829038, 838671, 848048, 857167, 866025, 874620, 882948, 891007, 898794, 906308, 913545,
        920505, 927184, 933580, 939693, 945519, 951057, 956305, 961262, 965926, 970296, 974370, 978148, 981627,
        984808, 987688, 990268, 992546, 994522, 996195, 997564, 998630, 999391, 999848, 1000000,
    ];

    private readonly short[] _owner;
    private readonly long[] _alone;
    private readonly long[] _volumes;

    private PlanGeometry(int cellMm, int nx, int ny, int nz, short[] owner, long[] alone, long[] volumes, long minYMm = 0)
    {
        CellMm = cellMm;
        MinYMm = minYMm;
        Nx = nx;
        Ny = ny;
        Nz = nz;
        _owner = owner;
        _alone = alone;
        _volumes = volumes;
        var cells = new long[alone.Length];
        foreach (var o in owner)
        {
            if (o > 0)
            {
                cells[o - 1]++;
                SolidCells++;
            }
        }

        PartCells = cells;

        // GWTL #54287 (4): a part thinner than a cell fills whole cells; its cells count with the factor true volume over the
        // cells it fills alone, so a 1 cm plate is not a cell thick in mass and in displacement (overlaps still count once).
        var solid = new long[alone.Length];
        for (var i = 0; i < alone.Length; i++)
        {
            solid[i] = alone[i] == 0 ? 0 : (long)((Int128)cells[i] * CellVolumeMm3 * volumes[i] / ((Int128)alone[i] * CellVolumeMm3));
        }

        PartSolidMm3 = solid;
        SolidMm3 = solid.Sum();
    }

    /// <summary>Edge of one cell in millimetres.</summary>
    public int CellMm { get; }

    /// <summary>Height of the raster's bottom against the plan's ground (y = 0), in millimetres.</summary>
    public long MinYMm { get; }

    /// <summary>Cells along x.</summary>
    public int Nx { get; }

    /// <summary>Cells along y (up).</summary>
    public int Ny { get; }

    /// <summary>Cells along z.</summary>
    public int Nz { get; }

    /// <summary>Filled cells (each counted once, whatever overlaps).</summary>
    public long SolidCells { get; }

    /// <summary>Filled cells per part (plan order); a cell two parts share belongs to the first.</summary>
    public IReadOnlyList<long> PartCells { get; }

    /// <summary>
    /// The filled volume per part in mm³ (plan order): its own cells times the factor of its true shape volume over the cells
    /// it fills alone - what its mass and displacement count.
    /// </summary>
    public IReadOnlyList<long> PartSolidMm3 { get; }

    /// <summary>The filled volume of the whole thing in mm³ (the sum of <see cref="PartSolidMm3"/>).</summary>
    public long SolidMm3 { get; }

    /// <summary>Volume of one cell in cubic millimetres.</summary>
    public long CellVolumeMm3 => (long)CellMm * CellMm * CellMm;

    /// <summary>Lays <paramref name="plan"/> into the raster of <paramref name="settings"/>.</summary>
    public static PlanGeometry Of(BuildPlan plan, DeriveSettings settings)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(settings);
        var parts = plan.Parts.Select(Part.Of).ToList();
        if (parts.Count == 0)
        {
            return new PlanGeometry(settings.CellMm, 1, 1, 1, new short[1], [], []);
        }

        long minX = parts.Min(p => p.X - p.ReachX), maxX = parts.Max(p => p.X + p.ReachX);
        long minY = parts.Min(p => p.Y - p.Hy), maxY = parts.Max(p => p.Y + p.Hy);
        long minZ = parts.Min(p => p.Z - p.ReachZ), maxZ = parts.Max(p => p.Z + p.ReachZ);
        var longest = Math.Max(maxX - minX, Math.Max(maxY - minY, maxZ - minZ));
        var cell = (int)Math.Max(settings.CellMm, (longest + settings.MaxCellsPerEdge - 1) / settings.MaxCellsPerEdge);
        int Cells(long extent) => (int)Math.Max(1, (extent + cell - 1) / cell);
        int nx = Cells(maxX - minX), ny = Cells(maxY - minY), nz = Cells(maxZ - minZ);
        var owner = new short[(long)nx * ny * nz];
        var alone = new long[parts.Count];
        // An open shell's wall is at least two cells, so the raster leaves no hole in a curved wall.
        var wall = Math.Max(settings.OpenWallMm, 2 * cell);
        for (var i = parts.Count - 1; i >= 0; i--)
        {
            // Backwards, so the first part in plan order owns a shared cell.
            var p = parts[i];
            int x0 = (int)Math.Max(0, (p.X - p.ReachX - minX) / cell), x1 = (int)Math.Min(nx - 1, (p.X + p.ReachX - minX) / cell);
            int y0 = (int)Math.Max(0, (p.Y - p.Hy - minY) / cell), y1 = (int)Math.Min(ny - 1, (p.Y + p.Hy - minY) / cell);
            int z0 = (int)Math.Max(0, (p.Z - p.ReachZ - minZ) / cell), z1 = (int)Math.Min(nz - 1, (p.Z + p.ReachZ - minZ) / cell);
            for (var y = y0; y <= y1; y++)
            {
                for (var z = z0; z <= z1; z++)
                {
                    for (var x = x0; x <= x1; x++)
                    {
                        long cx = minX + ((long)x * cell) + (cell / 2), cy = minY + ((long)y * cell) + (cell / 2), cz = minZ + ((long)z * cell) + (cell / 2);
                        if (p.Contains(cx, cy, cz, cell, wall))
                        {
                            owner[(((long)y * nz) + z) * nx + x] = (short)(i + 1);
                            alone[i]++;
                        }
                    }
                }
            }
        }

        return new PlanGeometry(cell, nx, ny, nz, owner, alone, [.. parts.Select(p => p.VolumeMm3(settings.OpenWallMm))], minY);
    }

    /// <summary>
    /// A3206 2b (GWTL #54907 Nr. 3, #54910, #54915): the raster with only the parts that bear - those that do not flow and
    /// that touching parts join to the ground. The ground is the plan's own (y = 0, where the builder is told the thing
    /// stands) - or, where everything in the plan, flowing parts too, lies higher (a flat ring drawn with a thinner band,
    /// a thing planned above the ground), its lowest cell: the thing rests on it. Two parts touch where at most
    /// <paramref name="contactMm"/> of empty space (or flowing stuff) lies between their cells along an axis; a part
    /// touches the ground when its lowest cell starts at most that high above it. Where the cell is coarser, one cell is
    /// bridged - the raster cannot tell a smaller gap. A part hanging in the air and a flowing part are left out (their
    /// cells empty, no mass); the plan itself stays as it is.
    /// </summary>
    /// <param name="fluid">Whether a part (plan index) is of a flowing material.</param>
    /// <param name="contactMm">The largest gap that still counts as touching, in millimetres.</param>
    /// <returns>
    /// The bearing raster, the number of solid parts left hanging, the number of flowing parts left out, and per part
    /// (plan index) whether it was left out - a part inside another one (no cell of its own) is not.
    /// </returns>
    public (PlanGeometry Bearing, int Loose, int Fluid, IReadOnlyList<bool> LeftOut) Bearing(Func<int, bool> fluid, int contactMm)
    {
        ArgumentNullException.ThrowIfNull(fluid);
        var count = _alone.Length;
        var bears = new bool[count];
        var left = new bool[count];
        int fluids = 0, open = 0;
        for (var i = 0; i < count; i++)
        {
            var flows = fluid(i);
            left[i] = flows;
            bears[i] = !flows && PartCells[i] > 0;
            fluids += flows ? 1 : 0;
            open += bears[i] ? 1 : 0;
        }

        // Union of touching parts; index count is the ground. 'open' counts bearing parts not yet joined to the ground,
        // so the scan stops as soon as all are.
        var parent = Enumerable.Range(0, count + 1).ToArray();
        int Find(int a)
        {
            while (parent[a] != a)
            {
                a = parent[a] = parent[parent[a]];
            }

            return a;
        }

        var grounded = new bool[count];
        void Join(int a, int b)
        {
            int ra = Find(a), rb = Find(b);
            if (ra == rb)
            {
                return;
            }

            parent[ra] = rb;
            if (Find(count) == rb)
            {
                for (var i = 0; i < count; i++)
                {
                    if (bears[i] && !grounded[i] && Find(i) == rb)
                    {
                        grounded[i] = true;
                        open--;
                    }
                }
            }
        }

        var gap = contactMm <= 0 ? 0 : Math.Max(1, (contactMm + CellMm - 1) / CellMm);
        long strideZ = Nx, strideY = (long)Nx * Nz;
        var lowest = 0;
        while (lowest < Ny - 1 && Array.FindIndex(_owner, (int)(lowest * strideY), (int)strideY, o => o > 0) < 0)
        {
            lowest++;
        }

        var reach = Math.Max(0, MinYMm + ((long)lowest * CellMm)) + ((long)gap * CellMm);
        for (var y = 0; y < Ny && open > 0; y++)
        {
            var onGround = MinYMm + ((long)y * CellMm) <= reach;
            for (var z = 0; z < Nz; z++)
            {
                for (var x = 0; x < Nx; x++)
                {
                    var at = (y * strideY) + (z * strideZ) + x;
                    var part = _owner[at] - 1;
                    if (part < 0 || !bears[part])
                    {
                        continue;
                    }

                    if (onGround)
                    {
                        Join(part, count);
                    }

                    for (var step = 1; step <= gap + 1 && x + step < Nx; step++)
                    {
                        var other = _owner[at + step] - 1;
                        if (other >= 0 && bears[other])
                        {
                            Join(part, other);
                            break;
                        }
                    }

                    for (var step = 1; step <= gap + 1 && z + step < Nz; step++)
                    {
                        var other = _owner[at + (step * strideZ)] - 1;
                        if (other >= 0 && bears[other])
                        {
                            Join(part, other);
                            break;
                        }
                    }

                    for (var step = 1; step <= gap + 1 && y + step < Ny; step++)
                    {
                        var other = _owner[at + (step * strideY)] - 1;
                        if (other >= 0 && bears[other])
                        {
                            Join(part, other);
                            break;
                        }
                    }
                }
            }
        }

        var loose = 0;
        for (var i = 0; i < count; i++)
        {
            if (bears[i] && !grounded[i])
            {
                loose++;
                left[i] = true;
            }
        }

        if (loose == 0 && fluids == 0)
        {
            return (this, 0, 0, left);
        }

        var owner = new short[_owner.Length];
        for (var c = 0; c < owner.Length; c++)
        {
            owner[c] = _owner[c] > 0 && grounded[_owner[c] - 1] ? _owner[c] : (short)0;
        }

        return (new PlanGeometry(CellMm, Nx, Ny, Nz, owner, _alone, _volumes, MinYMm), loose, fluids, left);
    }

    /// <summary>The part (plan index) that fills a cell, or -1 when it is empty or outside the raster.</summary>
    public int OwnerAt(int x, int y, int z) =>
        x < 0 || y < 0 || z < 0 || x >= Nx || y >= Ny || z >= Nz ? -1 : _owner[Index(x, y, z)] - 1;

    private long Index(int x, int y, int z) => ((((long)y * Nz) + z) * Nx) + x;

    private bool Solid(int x, int y, int z) => OwnerAt(x, y, z) >= 0;

    /// <summary>
    /// The space water could not run out of: empty cells from which no way leads into the open going only sideways or down
    /// (below the raster is open too - a ring without a bottom holds nothing). One region per connected hollow, with whether
    /// all its walls are of waterproof parts and whether it is open at the top (one can put something in) or closed all round.
    /// </summary>
    /// <param name="waterproof">Whether a part (plan index) is of a waterproof material.</param>
    public IReadOnlyList<Hollow> Held(Func<int, bool> waterproof)
    {
        ArgumentNullException.ThrowIfNull(waterproof);

        // Flooded from outside against the way water flows: from a cell that drains, a neighbour at the same height or
        // higher drains too (its water runs down or sideways into it).
        int px = Nx + 2, py = Ny + 2, pz = Nz + 2;
        var drains = new bool[(long)px * py * pz];
        long P(int x, int y, int z) => ((((long)(y + 1) * pz) + z + 1) * px) + x + 1;
        var queue = new Queue<(int X, int Y, int Z)>();
        for (var y = -1; y <= Ny; y++)
        {
            for (var z = -1; z <= Nz; z++)
            {
                for (var x = -1; x <= Nx; x++)
                {
                    if (x == -1 || y == -1 || z == -1 || x == Nx || y == Ny || z == Nz)
                    {
                        drains[P(x, y, z)] = true;
                        queue.Enqueue((x, y, z));
                    }
                }
            }
        }

        while (queue.Count > 0)
        {
            var (x, y, z) = queue.Dequeue();
            foreach (var (dx, dy, dz) in Neighbours)
            {
                int nx = x + dx, ny = y + dy, nz = z + dz;
                if (dy < 0 || nx < -1 || ny < -1 || nz < -1 || nx > Nx || ny > Ny || nz > Nz || drains[P(nx, ny, nz)] || Solid(nx, ny, nz))
                {
                    continue;
                }

                drains[P(nx, ny, nz)] = true;
                queue.Enqueue((nx, ny, nz));
            }
        }

        return Regions((x, y, z) => !Solid(x, y, z) && !drains[P(x, y, z)], waterproof, sides: false);
    }

    /// <summary>
    /// Spaces enclosed at the sides: empty cells that, in their own layer, are not connected to the open (four neighbours).
    /// One region per connected space, with its height, whether it is open at the top and at the bottom (an empty cell below
    /// that is not enclosed; the ground under the raster closes it) and whether all parts around it pass <paramref name="wallOk"/>.
    /// </summary>
    public IReadOnlyList<Hollow> Enclosed(Func<int, bool> wallOk)
    {
        ArgumentNullException.ThrowIfNull(wallOk);
        var enclosed = new bool[(long)Nx * Ny * Nz];
        int px = Nx + 2, pz = Nz + 2;
        var open = new bool[(long)px * pz];
        var queue = new Queue<(int X, int Z)>();
        for (var y = 0; y < Ny; y++)
        {
            Array.Clear(open);
            for (var z = -1; z <= Nz; z++)
            {
                for (var x = -1; x <= Nx; x++)
                {
                    if (x == -1 || z == -1 || x == Nx || z == Nz)
                    {
                        open[((long)(z + 1) * px) + x + 1] = true;
                        queue.Enqueue((x, z));
                    }
                }
            }

            while (queue.Count > 0)
            {
                var (x, z) = queue.Dequeue();
                foreach (var (dx, dz) in Flat)
                {
                    int nx = x + dx, nz = z + dz;
                    if (nx < -1 || nz < -1 || nx > Nx || nz > Nz || open[((long)(nz + 1) * px) + nx + 1] || Solid(nx, y, nz))
                    {
                        continue;
                    }

                    open[((long)(nz + 1) * px) + nx + 1] = true;
                    queue.Enqueue((nx, nz));
                }
            }

            for (var z = 0; z < Nz; z++)
            {
                for (var x = 0; x < Nx; x++)
                {
                    enclosed[Index(x, y, z)] = !Solid(x, y, z) && !open[((long)(z + 1) * px) + x + 1];
                }
            }
        }

        return Regions((x, y, z) => enclosed[Index(x, y, z)], wallOk, sides: true);
    }

    /// <summary>
    /// Whether there is covered free room for a box of one of <paramref name="rooms"/> (x y z in mm; x and z may swap): every
    /// cell of it empty with something above it in its column, and an opening of <paramref name="entrance"/> (width, height in
    /// mm) leads into it from outside - a box of that size can move from the open into the room (the ground under the raster
    /// is closed). A gap smaller than the opening is no way in.
    /// </summary>
    public bool RoomFits(IReadOnlyList<IReadOnlyList<int>> rooms, IReadOnlyList<int> entrance)
    {
        ArgumentNullException.ThrowIfNull(rooms);
        ArgumentNullException.ThrowIfNull(entrance);
        int C(int mm) => Math.Max(1, (mm + CellMm - 1) / CellMm);
        int ew = C(entrance[0]), eh = C(entrance[1]);

        // The crawling box moves in a raster widened by its size at the sides and on top (no way below the ground).
        int m = ew, wx = Nx + (2 * m), wy = Ny + eh, wz = Nz + (2 * m);
        var blocked = new Prefix(wx, wy, wz, (x, y, z) => Solid(x - m, y, z - m));
        int ax = wx - ew + 1, ay = wy - eh + 1, az = wz - ew + 1;
        var reach = new bool[(long)ax * ay * az];
        long A(int x, int y, int z) => ((((long)y * az) + z) * ax) + x;
        bool Free(int x, int y, int z) => blocked.Sum(x, y, z, x + ew, y + eh, z + ew) == 0;
        var queue = new Queue<(int X, int Y, int Z)>();
        for (var y = 0; y < ay; y++)
        {
            for (var z = 0; z < az; z++)
            {
                for (var x = 0; x < ax; x++)
                {
                    if ((x == 0 || z == 0 || x == ax - 1 || z == az - 1 || y == ay - 1) && Free(x, y, z))
                    {
                        reach[A(x, y, z)] = true;
                        queue.Enqueue((x, y, z));
                    }
                }
            }
        }

        while (queue.Count > 0)
        {
            var (x, y, z) = queue.Dequeue();
            foreach (var (dx, dy, dz) in Neighbours)
            {
                int nx = x + dx, ny = y + dy, nz = z + dz;
                if (nx < 0 || ny < 0 || nz < 0 || nx >= ax || ny >= ay || nz >= az || reach[A(nx, ny, nz)] || !Free(nx, ny, nz))
                {
                    continue;
                }

                reach[A(nx, ny, nz)] = true;
                queue.Enqueue((nx, ny, nz));
            }
        }

        var reached = new Prefix(ax, ay, az, (x, y, z) => reach[A(x, y, z)]);
        var covered = new bool[(long)Nx * Ny * Nz];
        for (var z = 0; z < Nz; z++)
        {
            for (var x = 0; x < Nx; x++)
            {
                var roof = false;
                for (var y = Ny - 1; y >= 0; y--)
                {
                    var solid = Solid(x, y, z);
                    covered[Index(x, y, z)] = !solid && roof;
                    roof |= solid;
                }
            }
        }

        var notCovered = new Prefix(Nx, Ny, Nz, (x, y, z) => !covered[Index(x, y, z)]);
        foreach (var (rx, ry, rz) in rooms.SelectMany(room => new[] { (C(room[0]), C(room[1]), C(room[2])), (C(room[2]), C(room[1]), C(room[0])) }))
        {
            if (rx < ew || rz < ew || ry < eh || rx > Nx || ry > Ny || rz > Nz)
            {
                continue;
            }

            for (var y = 0; y + ry <= Ny; y++)
            {
                for (var z = 0; z + rz <= Nz; z++)
                {
                    for (var x = 0; x + rx <= Nx; x++)
                    {
                        // A crawling box fully inside the room box that the way from outside reaches.
                        if (notCovered.Sum(x, y, z, x + rx, y + ry, z + rz) == 0
                            && reached.Sum(x + m, y, z + m, x + m + rx - ew + 1, y + ry - eh + 1, z + m + rz - ew + 1) > 0)
                        {
                            return true;
                        }
                    }
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The thing along its longest axis: its length in mm and, for each end, the cross-section there (mm², filled cells of
    /// the last layer) with the parts it is made of.
    /// </summary>
    public (long LengthMm, IReadOnlyList<(long AreaMm2, IReadOnlySet<int> Parts)> Ends) Tips()
    {
        int[] lo = [int.MaxValue, int.MaxValue, int.MaxValue], hi = [-1, -1, -1];
        for (var y = 0; y < Ny; y++)
        {
            for (var z = 0; z < Nz; z++)
            {
                for (var x = 0; x < Nx; x++)
                {
                    if (Solid(x, y, z))
                    {
                        int[] c = [x, y, z];
                        for (var a = 0; a < 3; a++)
                        {
                            lo[a] = Math.Min(lo[a], c[a]);
                            hi[a] = Math.Max(hi[a], c[a]);
                        }
                    }
                }
            }
        }

        if (hi[0] < 0)
        {
            return (0, []);
        }

        var axis = 0;
        for (var a = 1; a < 3; a++)
        {
            if (hi[a] - lo[a] > hi[axis] - lo[axis])
            {
                axis = a;
            }
        }

        var ends = new List<(long, IReadOnlySet<int>)>();
        foreach (var layer in new[] { lo[axis], hi[axis] }.Distinct())
        {
            var parts = new SortedSet<int>();
            long cells = 0;
            for (var y = 0; y < Ny; y++)
            {
                for (var z = 0; z < Nz; z++)
                {
                    for (var x = 0; x < Nx; x++)
                    {
                        int[] c = [x, y, z];
                        if (c[axis] == layer && OwnerAt(x, y, z) is var o && o >= 0)
                        {
                            cells++;
                            parts.Add(o);
                        }
                    }
                }
            }

            ends.Add((cells * CellMm * CellMm, parts));
        }

        return ((long)(hi[axis] - lo[axis] + 1) * CellMm, ends);
    }

    /// <summary>The longest edge of the filled cells' box in mm.</summary>
    public long LongestEdgeMm => Tips().LengthMm;

    private static readonly (int, int, int)[] Neighbours = [(1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1)];

    private static readonly (int, int)[] Flat = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    private List<Hollow> Regions(Func<int, int, int, bool> member, Func<int, bool> wallOk, bool sides)
    {
        var seen = new bool[(long)Nx * Ny * Nz];
        var regions = new List<Hollow>();
        var queue = new Queue<(int X, int Y, int Z)>();
        for (var y = 0; y < Ny; y++)
        {
            for (var z = 0; z < Nz; z++)
            {
                for (var x = 0; x < Nx; x++)
                {
                    if (seen[Index(x, y, z)] || !member(x, y, z))
                    {
                        continue;
                    }

                    long cells = 0;
                    int low = y, high = y;
                    bool top = false, bottom = false, walls = true;
                    seen[Index(x, y, z)] = true;
                    queue.Enqueue((x, y, z));
                    while (queue.Count > 0)
                    {
                        var (cx, cy, cz) = queue.Dequeue();
                        cells++;
                        low = Math.Min(low, cy);
                        high = Math.Max(high, cy);
                        foreach (var (dx, dy, dz) in Neighbours)
                        {
                            int nx = cx + dx, ny = cy + dy, nz = cz + dz;
                            if (OwnerAt(nx, ny, nz) is var o && o >= 0)
                            {
                                walls &= wallOk(o);
                                continue;
                            }

                            var inside = nx >= 0 && ny >= 0 && nz >= 0 && nx < Nx && ny < Ny && nz < Nz;
                            if (inside && member(nx, ny, nz))
                            {
                                if (!seen[Index(nx, ny, nz)])
                                {
                                    seen[Index(nx, ny, nz)] = true;
                                    queue.Enqueue((nx, ny, nz));
                                }

                                continue;
                            }

                            if (dy > 0)
                            {
                                top = true;
                            }
                            else if (sides && dy < 0 && ny >= 0)
                            {
                                bottom = true;
                            }
                        }
                    }

                    regions.Add(new Hollow(cells, (long)(high - low + 1) * CellMm, top, bottom, walls));
                }
            }
        }

        return regions;
    }

    /// <summary>One connected space of the raster.</summary>
    /// <param name="Cells">Its cells.</param>
    /// <param name="HeightMm">How high it reaches (its layers times the cell).</param>
    /// <param name="OpenTop">Open at the top: an empty cell above it that is not part of it (for held water: one can pour in).</param>
    /// <param name="OpenBottom">Open at the bottom: an empty, not enclosed cell below it - the ground is no opening.</param>
    /// <param name="WallsOk">Whether every part around it passed the wall check.</param>
    public sealed record Hollow(long Cells, long HeightMm, bool OpenTop, bool OpenBottom, bool WallsOk);

    /// <summary>A 3D prefix sum of a predicate, for box counts in constant time.</summary>
    private sealed class Prefix
    {
        private readonly int[] _sum;
        private readonly int _x;
        private readonly int _z;

        public Prefix(int nx, int ny, int nz, Func<int, int, int, bool> at)
        {
            _x = nx + 1;
            _z = nz + 1;
            _sum = new int[(long)_x * (ny + 1) * _z];
            for (var y = 1; y <= ny; y++)
            {
                for (var z = 1; z <= nz; z++)
                {
                    for (var x = 1; x <= nx; x++)
                    {
                        _sum[I(x, y, z)] = (at(x - 1, y - 1, z - 1) ? 1 : 0)
                            + _sum[I(x - 1, y, z)] + _sum[I(x, y - 1, z)] + _sum[I(x, y, z - 1)]
                            - _sum[I(x - 1, y - 1, z)] - _sum[I(x - 1, y, z - 1)] - _sum[I(x, y - 1, z - 1)]
                            + _sum[I(x - 1, y - 1, z - 1)];
                    }
                }
            }
        }

        private long I(int x, int y, int z) => ((((long)y * _z) + z) * _x) + x;

        /// <summary>Count in the box [x0, x1) × [y0, y1) × [z0, z1).</summary>
        public int Sum(int x0, int y0, int z0, int x1, int y1, int z1) =>
            _sum[I(x1, y1, z1)] - _sum[I(x0, y1, z1)] - _sum[I(x1, y0, z1)] - _sum[I(x1, y1, z0)]
            + _sum[I(x0, y0, z1)] + _sum[I(x0, y1, z0)] + _sum[I(x1, y0, z0)] - _sum[I(x0, y0, z0)];
    }

    /// <summary>
    /// A3267 (GWTL #55667): a part's centre and how far it reaches from it in x, y and z, in whole millimetres - exactly as it
    /// is rastered and drawn (the turn table; a turned box reaches |cos|*x/2 + |sin|*z/2, round shapes the larger of x and z).
    /// The building-plan check measures with it; the AI service has the same rule (contracts/testvectors/plan-extent.json).
    /// </summary>
    public static (long X, long Y, long Z, long ReachX, long ReachY, long ReachZ) ReachMm(BuildPart part)
    {
        ArgumentNullException.ThrowIfNull(part);
        var p = Part.Of(part);
        return (p.X, p.Y, p.Z, p.ReachX, p.Hy, p.ReachZ);
    }

    /// <summary>One part in integer millimetres, with its turn from the table and how far it reaches at the sides.</summary>
    private readonly record struct Part(string Shape, long X, long Y, long Z, long Hx, long Hy, long Hz, long Sin, long Cos, long ReachX, long ReachZ, long? WallMm = null, BuildPartOpenTo OpenTo = BuildPartOpenTo.Up)
    {
        /// <summary>The open shapes (A3206): a shell with a wall, open on one side.</summary>
        public bool Open => Shape is "hemisphere_open" or "tube_open" or "box_open";

        public static Part Of(BuildPart part)
        {
            static long Mm(double m) => (long)Math.Round(m * 1000, MidpointRounding.AwayFromZero);
            long hx = Math.Max(1, Mm(part.SizeM.X) / 2), hy = Math.Max(1, Mm(part.SizeM.Y) / 2), hz = Math.Max(1, Mm(part.SizeM.Z) / 2);
            var degrees = (int)(((long)Math.Round(part.RotationYDeg, MidpointRounding.AwayFromZero) % 360 + 360) % 360);
            var (sin, cos) = Turn(degrees);
            var round = part.Shape is "cylinder" or "cone" or "ring";
            var r = Math.Max(hx, hz);
            long reachX = round ? r : ((Math.Abs(cos) * hx) + (Math.Abs(sin) * hz) + Micro - 1) / Micro;
            long reachZ = round ? r : ((Math.Abs(sin) * hx) + (Math.Abs(cos) * hz) + Micro - 1) / Micro;
            // A3206: an open shape's own wall and open side (no side given = open at the top).
            long? wallMm = (double?)part.WallM is { } w && w > 0 ? Math.Max(1, Mm(w)) : null;
            var openTo = part.OpenTo ?? BuildPartOpenTo.Up;
            return new Part(part.Shape, Mm(part.PositionM.X), Mm(part.PositionM.Y), Mm(part.PositionM.Z), hx, hy, hz, sin, cos, reachX, reachZ, wallMm, openTo);
        }

        /// <summary>
        /// The part's true volume in mm³ as the presentation draws it (pi as 355/113, integers only); an open shell with the
        /// data's wall <paramref name="wallMm"/>.
        /// </summary>
        public long VolumeMm3(long wallMm)
        {
            const long PiN = 355, PiD = 113;
            wallMm = WallMm ?? wallMm;
            var r = (Int128)Math.Max(Hx, Hz);
            // The open frame (A3206): open to the side turns the part's own z into its up.
            long ax = Hx, ay = OpenTo == BuildPartOpenTo.Side ? Hz : Hy, az = OpenTo == BuildPartOpenTo.Side ? Hy : Hz;
            Int128 v = Shape switch
            {
                "cylinder" => PiN * r * r * 2 * Hy / PiD,
                "cone" => PiN * r * r * 2 * Hy / (3 * PiD),
                "sphere" => 4 * PiN * (Int128)Hx * Hy * Hz / (3 * PiD),
                "wedge" => 4 * (Int128)Hx * Hy * Hz,
                "ring" => Ring(Hx, Hy, Hz),
                "hemisphere_open" => 2 * PiN * (((Int128)ax * 2 * ay * az) - ((Int128)Math.Max(1, ax - wallMm) * Math.Max(1, (2 * ay) - wallMm) * Math.Max(1, az - wallMm))) / (3 * PiD),
                // An elliptic tube with a floor: outer minus the inner space above the floor.
                "tube_open" => PiN * (((Int128)ax * az * 2 * ay) - ((Int128)Math.Max(0, ax - wallMm) * Math.Max(0, az - wallMm) * Math.Max(0, (2 * ay) - wallMm))) / PiD,
                "box_open" => (8 * (Int128)ax * ay * az) - (4 * (Int128)Math.Max(0, ax - wallMm) * Math.Max(0, az - wallMm) * Math.Max(0, (2 * ay) - wallMm)),
                _ => 8 * (Int128)Hx * Hy * Hz,
            };
            return (long)Int128.Max(1, v);

            static Int128 Ring(long hx, long hy, long hz)
            {
                // A torus: 2 pi^2 times the band's centre radius times its half thickness squared.
                var outer = Math.Max(hx, hz);
                var band = Math.Min(2 * hy, outer / 2);
                var centre = outer - (band / 2);
                var tube = (Int128)(band / 2);
                return 2 * PiN * PiN * centre * tube * tube / (PiD * PiD);
            }
        }

        private static (long Sin, long Cos) Turn(int degrees)
        {
            int Sin(int d) => d switch
            {
                <= 90 => SinTable[d],
                <= 180 => SinTable[180 - d],
                <= 270 => -SinTable[d - 180],
                _ => -SinTable[360 - d],
            };
            return (Sin(degrees), Sin((degrees + 90) % 360));
        }

        /// <summary>Whether the point (mm) is inside the part; a part thinner than a cell is widened to one cell.</summary>
        public bool Contains(long px, long py, long pz, int cell, int wall)
        {
            // Into the part's own frame (the inverse of its turn about y).
            long dx = px - X, dz = pz - Z;
            var lx = ((dx * Cos) - (dz * Sin)) / Micro;
            var lz = ((dx * Sin) + (dz * Cos)) / Micro;
            var ly = py - Y;
            if (Open)
            {
                // A3206: the open side - down mirrors the part, side turns its own z into up (only a swap of axes).
                (ly, lz) = OpenTo switch { BuildPartOpenTo.Down => (-ly, lz), BuildPartOpenTo.Side => (lz, ly), _ => (ly, lz) };
                wall = WallMm is { } own ? (int)Math.Max(own, 2L * cell) : wall;
            }

            long half = cell / 2;
            long hx = Math.Max(Hx, half), hy = Math.Max(Hy, half), hz = Math.Max(Hz, half);
            if (Open && OpenTo == BuildPartOpenTo.Side)
            {
                (hy, hz) = (hz, hy);
            }

            var r = Math.Max(Math.Max(Hx, Hz), half);
            switch (Shape)
            {
                case "cylinder":
                    return Math.Abs(ly) <= hy && (lx * lx) + (lz * lz) <= r * r;
                case "cone":
                    {
                        // Radius r at the bottom, a point at the top.
                        if (Math.Abs(ly) > hy)
                        {
                            return false;
                        }

                        var reach = r * (hy - ly);
                        var span = 2 * hy;
                        return ((lx * lx) + (lz * lz)) * span * span <= reach * reach;
                    }

                case "sphere":
                    return InEllipsoid(lx, ly, lz, hx, hy, hz);
                case "wedge":
                    // The presentation's prism: the high edge on the left (-x), the slope down to the right.
                    return Math.Abs(lz) <= hz && lx >= -hx && ly >= -hy && ((lx + hx) * hy) + ((ly + hy) * hx) <= 2 * hx * hy;
                case "ring":
                    {
                        // Flat on the ground plane; its band is as thick as the part is high, at most half the radius.
                        var outer = Math.Max(Hx, Hz);
                        var band = Math.Min(2 * Hy, outer / 2);
                        var centre = outer - (band / 2);
                        var tube = Math.Max(band / 2, half);
                        var d = ISqrt((lx * lx) + (lz * lz)) - centre;
                        return (d * d) + (ly * ly) <= tube * tube;
                    }

                case "hemisphere_open":
                    {
                        // A bowl: the lower half of an ellipsoid whose centre is at the top of the part, a wall thick.
                        if (Math.Abs(ly) > hy)
                        {
                            return false;
                        }

                        var y = ly - hy;
                        return InEllipsoid(lx, y, lz, hx, 2 * hy, hz)
                            && !InEllipsoid(lx, y, lz, Math.Max(1, hx - wall), Math.Max(1, (2 * hy) - wall), Math.Max(1, hz - wall));
                    }

                case "tube_open":
                    {
                        // An elliptic tube fitting the part's box, a floor below, open above; the wall at least two cells.
                        if (Math.Abs(ly) > hy || !InEllipsoid(lx, 0, lz, hx, 1, hz))
                        {
                            return false;
                        }

                        return ly <= -hy + wall || !InEllipsoid(lx, 0, lz, Math.Max(1, hx - wall), 1, Math.Max(1, hz - wall));
                    }

                case "box_open":
                    // Four walls and a floor, open above.
                    return Math.Abs(lx) <= hx && Math.Abs(ly) <= hy && Math.Abs(lz) <= hz
                        && (ly <= -hy + wall || Math.Abs(lx) > hx - wall || Math.Abs(lz) > hz - wall);
                default:
                    // box, plank and any shape the kit adds later: its box.
                    return Math.Abs(lx) <= hx && Math.Abs(ly) <= hy && Math.Abs(lz) <= hz;
            }
        }

        private static bool InEllipsoid(long x, long y, long z, long a, long b, long c)
        {
            Int128 aa = (Int128)a * a, bb = (Int128)b * b, cc = (Int128)c * c;
            return ((Int128)x * x * bb * cc) + ((Int128)y * y * aa * cc) + ((Int128)z * z * aa * bb) <= aa * bb * cc;
        }

        private static long ISqrt(long n)
        {
            var r = (long)Math.Sqrt(n);
            while (r * r > n)
            {
                r--;
            }

            while ((r + 1) * (r + 1) <= n)
            {
                r++;
            }

            return r;
        }
    }
}
