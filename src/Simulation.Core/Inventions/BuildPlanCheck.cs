using GlassWorld.Contracts;

namespace GlassWorld.Simulation.Inventions;

/// <summary>
/// The core's check of a building plan from the builder (B4b R14, D471 stage 5), deterministic and only
/// against data: the construction kit, the build settings and the approved invention. Returns the reasons
/// (sorted codes) why a plan is refused; empty when it may be built.
/// </summary>
public static class BuildPlanCheck
{
    /// <summary>Fewer than two or more parts than allowed.</summary>
    public const string PartCount = "part_count";

    /// <summary>A shape that is not in the construction kit.</summary>
    public const string UnknownShape = "unknown_shape";

    /// <summary>A colour that is not in the construction kit.</summary>
    public const string UnknownColor = "unknown_color";

    /// <summary>A part made of something the invention does not name as material.</summary>
    public const string MaterialNotInInvention = "material_not_in_invention";

    /// <summary>Steps are not numbered 1..n without gaps.</summary>
    public const string StepsNotContinuous = "steps_not_continuous";

    /// <summary>A3206: an open shape's wall is thinner than the kit's least wall or thicker than its share of the part.</summary>
    public const string WallOutOfLimits = "wall_out_of_limits";

    /// <summary>A part is larger than the kit allows.</summary>
    public const string PartTooLarge = "part_too_large";

    /// <summary>All parts together are larger than the invention's size allows.</summary>
    public const string OutOfBounds = "out_of_bounds";

    /// <summary>Checks <paramref name="plan"/> for <paramref name="invention"/>.</summary>
    public static IReadOnlyList<string> Check(BuildPlan plan, Invention invention, BuildKit kit, BuildSettings settings, int maxParts)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(invention);
        ArgumentNullException.ThrowIfNull(kit);
        ArgumentNullException.ThrowIfNull(settings);
        var reasons = new SortedSet<string>(StringComparer.Ordinal);
        var parts = plan.Parts.ToList();
        if (parts.Count < 2 || parts.Count > Math.Min(maxParts, kit.MaxParts))
        {
            reasons.Add(PartCount);
        }

        var colors = kit.Colors.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var materials = invention.Materials.Concat(invention.Steps.SelectMany(s => s.Materials)).ToHashSet(StringComparer.Ordinal);
        foreach (var part in parts)
        {
            if (!kit.Shapes.Contains(part.Shape, StringComparer.Ordinal))
            {
                reasons.Add(UnknownShape);
            }

            if (!colors.Contains(part.Color))
            {
                reasons.Add(UnknownColor);
            }

            if (!materials.Contains(part.Material))
            {
                reasons.Add(MaterialNotInInvention);
            }

            if (Math.Max(part.SizeM.X, Math.Max(part.SizeM.Y, part.SizeM.Z)) > kit.MaxPartSizeM)
            {
                reasons.Add(PartTooLarge);
            }

            // A3206: a wall only within the kit's limits; a part's own wall at most a share of its smallest edge.
            if ((double?)part.WallM is { } wall && wall > 0
                && (kit.OpenWallM is not { } limits || wall < limits.Min || wall > limits.MaxShare * Math.Min(part.SizeM.X, Math.Min(part.SizeM.Y, part.SizeM.Z))))
            {
                reasons.Add(WallOutOfLimits);
            }
        }

        var steps = parts.Select(p => p.Step).Distinct().Order().ToList();
        if (steps.Count == 0 || steps[0] != 1 || steps[^1] != steps.Count)
        {
            reasons.Add(StepsNotContinuous);
        }

        if (parts.Count > 0)
        {
            // Box around all parts, each reaching exactly as far as it is drawn (A3267, GWTL #55667: a turned part no longer
            // gets half its diagonal on both sides - turning a long part across is a repair that fits).
            long minX = long.MaxValue, maxX = long.MinValue, minY = long.MaxValue, maxY = long.MinValue, minZ = long.MaxValue, maxZ = long.MinValue;
            foreach (var part in parts)
            {
                var r = PlanGeometry.ReachMm(part);
                minX = Math.Min(minX, r.X - r.ReachX);
                maxX = Math.Max(maxX, r.X + r.ReachX);
                minY = Math.Min(minY, r.Y - r.ReachY);
                maxY = Math.Max(maxY, r.Y + r.ReachY);
                minZ = Math.Min(minZ, r.Z - r.ReachZ);
                maxZ = Math.Max(maxZ, r.Z + r.ReachZ);
            }

            var f = settings.BoundsTolerance * 1000;
            var size = invention.SizeM;
            if (maxX - minX > size.X * f || maxY - minY > size.Y * f || maxZ - minZ > size.Z * f)
            {
                reasons.Add(OutOfBounds);
            }
        }

        return [.. reasons];
    }
}
