using System.Collections.Frozen;
using GlassWorld.Contracts;

namespace GlassWorld.Simulation.Inventions;

/// <summary>
/// What a built thing can do, measured from its accepted plan (A3206, D4694 Nr. 2): each base function of the data may
/// say, in its <c>derive</c> entries, which measures of the plan (held water, covered room, enclosed space, mass against
/// the displaced water, the tip, the materials) give which of its properties. Nothing here names a shape or a thing; the AI's
/// intention makes nothing true. The result is fixed when the plan is accepted and saved with the invention, so changed
/// limits in the data never change a loaded world.
/// </summary>
public sealed class FunctionDerivation
{
    private const long MicroLitre = 1_000_000;

    private readonly IReadOnlyList<(string Function, FunctionDerive Derive)> _entries;

    private FunctionDerivation(DeriveSettings settings, IReadOnlyList<(string Function, FunctionDerive Derive)> entries)
    {
        Settings = settings;
        _entries = entries;
    }

    /// <summary>The raster settings.</summary>
    public DeriveSettings Settings { get; }

    /// <summary>
    /// The derivation of the base-function data, or null when they have no <c>derive</c> settings. Every derived property
    /// must be among its function's grants and in the vocabulary.
    /// </summary>
    public static FunctionDerivation? Of(InventionBaseFunctions data, FrozenSet<string> vocabulary)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(vocabulary);
        if (data.Derive is not { } settings)
        {
            return null;
        }

        var problems = new List<string>();
        var entries = new List<(string, FunctionDerive)>();
        foreach (var function in data.Functions)
        {
            foreach (var derive in function.Derive ?? [])
            {
                problems.AddRange(derive.Grants.Where(p => !function.GrantsProperties.Contains(p, StringComparer.Ordinal))
                    .Select(p => $"base function '{function.Id}' derives '{p}', which it does not grant"));
                var named = (derive.WallsNone ?? []).Concat(derive.TipPropertiesAll ?? []).Concat(derive.TipPropertiesNone ?? []).Concat(derive.MaterialsAny ?? []);
                problems.AddRange(named.Where(p => !vocabulary.Contains(p)).Select(p => $"base function '{function.Id}' measures unknown property '{p}'"));
                entries.Add((function.Id, derive));
            }
        }

        // GWTL #54287 (3): a room the opening does not fit into can never be reached - a data error, not a quiet 'never'.
        var entrance = settings.EntranceMm.ToList();
        foreach (var (name, room) in new[] { ("room_sitting_mm", settings.RoomSittingMm.ToList()), ("room_lying_mm", settings.RoomLyingMm.ToList()) })
        {
            if (Math.Min(room[0], room[2]) < entrance[0] || room[1] < entrance[1])
            {
                problems.Add($"{name} is smaller than entrance_mm");
            }
        }

        if (problems.Count > 0)
        {
            throw new InvalidDataException("Base function derivation: " + string.Join("; ", problems) + ".");
        }

        return new FunctionDerivation(settings, entries);
    }

    /// <summary>
    /// A3206 2b (GWTL #54915): whether a material flows - the object data's <c>fluid</c>, a changed thing's that of what it
    /// was made from, an invented material's only when all it is made of flows; anything else is solid.
    /// </summary>
    /// <param name="typeId">The material type.</param>
    /// <param name="madeOf">What an invented type is made of, or null for a type that is not invented.</param>
    /// <param name="data">The object data's value for a type in the data (omitted = false), or null for a type not in it.</param>
    /// <param name="rootOf">What a changed thing was made from, or null.</param>
    public static bool Flows(string typeId, Func<string, IReadOnlyCollection<string>?> madeOf, Func<string, bool?> data, Func<string, string?>? rootOf) =>
        Flows(typeId, madeOf, data, rootOf, 0);

    private static bool Flows(string typeId, Func<string, IReadOnlyCollection<string>?> madeOf, Func<string, bool?> data, Func<string, string?>? rootOf, int depth)
    {
        ArgumentNullException.ThrowIfNull(madeOf);
        ArgumentNullException.ThrowIfNull(data);
        for (var i = 0; i < 8 && typeId is not null && depth < 8; i++)
        {
            if (madeOf(typeId) is { } materials)
            {
                return materials.Count > 0 && materials.All(m => Flows(m, madeOf, data, rootOf, depth + 1));
            }

            if (data(typeId) is { } flows)
            {
                return flows;
            }

            typeId = rootOf?.Invoke(typeId)!;
        }

        return false;
    }

    /// <summary>
    /// Measures <paramref name="plan"/> and gives the properties of every entry whose measures all hold.
    /// </summary>
    /// <param name="plan">The accepted plan.</param>
    /// <param name="truth">The true properties of a material type.</param>
    /// <param name="density">The density of a material type in permille of water's unit (1 g/cm³), or null when unknown.</param>
    /// <param name="fluid">
    /// Whether a material type flows (A3206 2b); a flowing part bears nothing and is left out. Without it nothing flows.
    /// </param>
    public Derived Derive(BuildPlan plan, Func<string, FrozenSet<string>> truth, Func<string, int?> density, Func<string, bool>? fluid = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(truth);
        ArgumentNullException.ThrowIfNull(density);
        var parts = plan.Parts.ToList();

        // A3206 2b: only what touching parts join to the ground counts, and nothing that flows (GWTL #54907, #54915).
        var (geometry, loose, flowing, leftOut) = PlanGeometry.Of(plan, Settings).Bearing(i => fluid?.Invoke(parts[i].Material) == true, Settings.ContactMm);
        var notes = new List<string>();
        if (loose > 0)
        {
            notes.Add("parts:loose=" + loose.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (flowing > 0)
        {
            notes.Add("parts:fluid=" + flowing.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (geometry.SolidCells == 0)
        {
            return new Derived([], null, notes, 0);
        }

        var materials = parts.Select(p => truth(p.Material)).ToList();
        bool Has(int part, string property) => materials[part].Contains(property);
        bool Kept(int part) => !leftOut[part];
        var cell = geometry.CellVolumeMm3;

        // Mass and displacement on the same basis (GWTL #54204): each part's filled volume - its cells, each counted once,
        // with the factor of its true shape volume (GWTL #54287 (4)).
        long? massMg = 0;
        for (var i = 0; i < parts.Count; i++)
        {
            if (geometry.PartCells[i] == 0)
            {
                continue;
            }

            massMg = density(parts[i].Material) is { } d && massMg is { } m ? m + (long)((Int128)geometry.PartSolidMm3[i] * d / 1000) : null;
        }

        int? wholeDensity = massMg is { } total && geometry.SolidMm3 > 0 ? (int)(total * 1000 / geometry.SolidMm3) : null;
        IReadOnlyList<PlanGeometry.Hollow>? held = null;
        IReadOnlyList<PlanGeometry.Hollow> Held() => held ??= geometry.Held(i => Has(i, "waterproof"));
        bool? room = null;
        var enclosed = new Dictionary<string, IReadOnlyList<PlanGeometry.Hollow>>(StringComparer.Ordinal);
        var (length, ends) = geometry.Tips();

        var granted = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (function, derive) in _entries)
        {
            var holds = true;
            if (derive.BuoyantExtraKg is { } extra)
            {
                if (massMg is not { } mass)
                {
                    if (!notes.Contains(function + ":no_density", StringComparer.Ordinal))
                    {
                        notes.Add(function + ":no_density");
                    }

                    holds = false;
                }
                else
                {
                    // Its own volume and a held hollow, but that only with waterproof walls - else it fills.
                    var displaced = geometry.SolidMm3 + (Held().Where(h => h.WallsOk).Sum(h => h.Cells) * cell);
                    var lift = displaced * Settings.WaterDensityPermille / 1000;
                    holds &= mass + (long)Math.Round(extra * MicroLitre, MidpointRounding.AwayFromZero) < lift;
                }
            }

            if (derive.MinHoldL is { } litres)
            {
                // The largest single hollow one can put something into (GWTL #54287 (5)): a box closed all round holds
                // nothing one can reach - it still floats by its hollow above.
                holds &= Largest(Held()) * cell >= Litres(litres);
            }

            if (derive.Room == true)
            {
                room ??= geometry.RoomFits([[.. Settings.RoomSittingMm], [.. Settings.RoomLyingMm]], [.. Settings.EntranceMm]);
                holds &= room.Value;
            }

            if (derive.MinEnclosedL is not null || derive.EnclosedOpenTop is not null || derive.EnclosedOpenBottom is not null || derive.MinEnclosedHeightM is not null)
            {
                var walls = derive.WallsNone ?? [];
                var minCells = derive.MinEnclosedL is { } l ? Litres(l) : 1;
                var minHeight = derive.MinEnclosedHeightM is { } h ? (long)Math.Round(h * 1000, MidpointRounding.AwayFromZero) : 0;
                var key = string.Join(',', walls.Order(StringComparer.Ordinal));
                if (!enclosed.TryGetValue(key, out var spaces))
                {
                    spaces = enclosed[key] = geometry.Enclosed(i => !walls.Any(p => Has(i, p)));
                }

                holds &= spaces.Any(e =>
                    e.Cells * cell >= minCells && e.HeightMm >= minHeight && e.WallsOk
                    && (derive.EnclosedOpenTop != true || e.OpenTop) && (derive.EnclosedOpenBottom != true || e.OpenBottom));
            }

            if (derive.TipMaxMm2 is { } tip)
            {
                var all = derive.TipPropertiesAll ?? [];
                var none = derive.TipPropertiesNone ?? [];
                holds &= ends.Any(e => e.AreaMm2 <= tip && e.Parts.All(i => all.All(p => Has(i, p)) && !none.Any(p => Has(i, p))));
            }

            if (derive.MinLengthM is { } min)
            {
                holds &= length >= (long)Math.Round(min * 1000, MidpointRounding.AwayFromZero);
            }

            if (derive.MaxEdgeM is { } max)
            {
                holds &= length <= (long)Math.Round(max * 1000, MidpointRounding.AwayFromZero);
            }

            if (derive.MaterialsAny is { Count: > 0 } any)
            {
                holds &= Enumerable.Range(0, parts.Count).Where(Kept).All(i => any.Any(p => Has(i, p)));
            }

            if (holds)
            {
                granted.UnionWith(derive.Grants);
            }
        }

        return new Derived([.. granted], wholeDensity, notes, Millilitres(Largest(Held()) * cell));

        long Litres(double l) => (long)Math.Round(l * MicroLitre, MidpointRounding.AwayFromZero);
    }

    /// <summary>A3232: how much the largest hollow of a plan holds that one can put something into, in millilitres (0 = none).</summary>
    /// <param name="plan">The accepted plan.</param>
    /// <param name="fluid">Whether a material type flows; a flowing part is left out as in <see cref="Derive"/>.</param>
    public int HoldMl(BuildPlan plan, Func<string, bool>? fluid = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var parts = plan.Parts.ToList();
        var geometry = PlanGeometry.Of(plan, Settings).Bearing(i => fluid?.Invoke(parts[i].Material) == true, Settings.ContactMm).Bearing;
        return geometry.SolidCells == 0 ? 0 : Millilitres(Largest(geometry.Held(_ => true)) * geometry.CellVolumeMm3);
    }

    // The cells of the largest hollow open at the top; whether its walls keep water in does not matter here.
    private static long Largest(IEnumerable<PlanGeometry.Hollow> held) => held.Where(h => h.OpenTop).Select(h => h.Cells).DefaultIfEmpty(0).Max();

    private static int Millilitres(long mm3) => (int)Math.Min(int.MaxValue, mm3 / 1000);
}

/// <summary>What the core measured of a built thing (A3206): kept with the invention, never measured again.</summary>
/// <param name="Granted">Properties its measures gave, in ordinal order.</param>
/// <param name="DensityPermille">The thing's density as a whole (mass over its filled volume), or null when a material had none.</param>
/// <param name="Notes">
/// Why a measure made no statement (<c>function:no_density</c>) and which parts were left out (<c>parts:loose=n</c>: hanging
/// in the air, <c>parts:fluid=n</c>: flowing).
/// </param>
/// <param name="HoldMl">
/// A3232: what its largest hollow open at the top holds, in millilitres (0 = none); null in a save from before, measured from
/// the kept plan when it is loaded.
/// </param>
public sealed record Derived(IReadOnlyList<string> Granted, int? DensityPermille, IReadOnlyList<string> Notes, int? HoldMl = null);
