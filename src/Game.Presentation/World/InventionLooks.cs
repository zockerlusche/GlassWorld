using System.Globalization;
using System.Text;
using GlassWorld.Simulation.Inventions;
using GlassWorld.Simulation.Objects;

namespace GlassWorld.Presentation.World;

/// <summary>An invention to draw from its building plan: a finished thing or a building site.</summary>
/// <param name="Key">Stable key of the drawing: the object's id, or <c>site:</c> and the type for a building site.</param>
/// <param name="TypeId">The invented type.</param>
/// <param name="PlanJson">The checked building plan as the core keeps it.</param>
/// <param name="X">Position x (m).</param>
/// <param name="Z">Position z (m).</param>
/// <param name="Step">Building steps shown (all of them for a finished thing).</param>
/// <param name="Finished">True for a finished thing, false for a building site.</param>
public sealed record InventionShown(string Key, string TypeId, string PlanJson, double X, double Z, int Step, bool Finished);

/// <summary>
/// What of the inventions is drawn from its building plan (B4b R14, A1375): every object of an invented type
/// whose plan was accepted and built, with all its parts, and every building site while the inventor builds,
/// with the parts of the finished steps. The plans come from the core, which checked them; this only says what
/// to draw where. Without Godot, so it can be tested.
/// </summary>
public static class InventionLooks
{
    /// <summary>Everything to draw, objects first (by id), then the building sites (by type).</summary>
    public static IReadOnlyList<InventionShown> Shown(IEnumerable<BuildTask> builds, IEnumerable<WorldObject> objects)
    {
        ArgumentNullException.ThrowIfNull(builds);
        ArgumentNullException.ThrowIfNull(objects);
        var tasks = builds.Where(b => b.PlanJson is not null).ToList();
        // One building task per type (the core keeps them by type): a second build of a built type would need its own key here.
        var finished = tasks.Where(b => b.BuiltObjectId is not null).ToDictionary(b => b.TypeId, b => b, StringComparer.Ordinal);
        var shown = new List<InventionShown>();
        foreach (var obj in objects.Where(o => finished.ContainsKey(o.TypeId)).OrderBy(o => o.Id, StringComparer.Ordinal))
        {
            // A thing finished smaller (A1373 step 2) stands as far as it was built.
            var task = finished[obj.TypeId];
            shown.Add(new InventionShown(obj.Id, obj.TypeId, task.PlanJson!, obj.Position.X, obj.Position.Z, task.Smaller ? task.StepsDone : int.MaxValue, true));
        }

        // A site shows once its first step is done: before that there is nothing built to see.
        foreach (var site in tasks.Where(b => b.BuiltObjectId is null && !b.GaveUp && b.StepsDone > 0).OrderBy(b => b.TypeId, StringComparer.Ordinal))
        {
            shown.Add(new InventionShown("site:" + site.TypeId, site.TypeId, site.PlanJson!, site.SiteX, site.SiteZ, site.StepsDone, false));
        }

        return shown;
    }

    /// <summary>
    /// A1394 part 6c (B9 R23): the plan a finished thing of an invented type is drawn from, and up to which step (a thing
    /// finished smaller as far as it was built) - so a craft ridden out on the water is the thing that was invented under
    /// its rider, not a neutral marker; null for a type without a finished plan.
    /// </summary>
    public static (string PlanJson, int Step)? PlanFor(IEnumerable<BuildTask> builds, string typeId)
    {
        ArgumentNullException.ThrowIfNull(builds);
        var task = builds.FirstOrDefault(b => b.PlanJson is not null && b.BuiltObjectId is not null && string.Equals(b.TypeId, typeId, StringComparison.Ordinal));
        return task is null ? null : (task.PlanJson!, task.Smaller ? task.StepsDone : int.MaxValue);
    }

    /// <summary>The invented types drawn from a plan: the object view leaves their objects out (no neutral marker).</summary>
    public static IReadOnlySet<string> DrawnTypes(IEnumerable<BuildTask> builds)
    {
        ArgumentNullException.ThrowIfNull(builds);
        return builds.Where(b => b.PlanJson is not null && b.BuiltObjectId is not null).Select(b => b.TypeId).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// A1715 (D1112 #6, D1114): the uniform scale a built thing is drawn with - 1, or larger so its largest extent
    /// reaches <paramref name="minShownM"/> (look data); never smaller. The core keeps the true size.
    /// </summary>
    public static double ShownScale(double largestExtentM, double? minShownM) =>
        minShownM is { } least && largestExtentM > 0 && largestExtentM < least ? least / largestExtentM : 1.0;

    /// <summary>
    /// A1684: the radius of the focus ring around a thing - the data's least radius, or half the drawn extent plus the
    /// margin when that is more (a drawn invention; 0 = not drawn from a plan).
    /// </summary>
    public static double FocusRadiusM(double drawnExtentM, double radiusM, double marginM) =>
        Math.Max(radiusM, (Math.Max(0, drawnExtentM) / 2) + marginM);

    /// <summary>
    /// A1577 (K4): the colour a worn invention gives the figure - the kit colour (#rrggbb) of its plan's largest part
    /// (by volume; equal ones by their order), or null when the plan or the colour is unknown.
    /// </summary>
    public static string? MainColor(string planJson, GlassWorld.Contracts.BuildKit kit)
    {
        ArgumentNullException.ThrowIfNull(planJson);
        ArgumentNullException.ThrowIfNull(kit);
        var largest = InventionSystem.PlanOf(planJson).Parts
            .Select((part, index) => (part, index, volume: part.SizeM.X * part.SizeM.Y * part.SizeM.Z))
            .OrderByDescending(p => p.volume)
            .ThenBy(p => p.index)
            .Select(p => p.part)
            .FirstOrDefault();
        return largest is null ? null : kit.Colors.FirstOrDefault(c => c.Id == largest.Color)?.Color;
    }

    /// <summary>A short text that changes whenever what is drawn changes (so the drawing is redone only then).</summary>
    public static string Signature(IReadOnlyList<InventionShown> shown)
    {
        ArgumentNullException.ThrowIfNull(shown);
        var text = new StringBuilder();
        foreach (var s in shown)
        {
            // The plan too (review GW3 #280): a replaced plan at the same step and place is drawn anew.
            text.Append(s.Key).Append('|').Append(s.Step.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(s.PlanJson)))[..16]).Append('|')
                .Append(s.X.ToString("R", CultureInfo.InvariantCulture)).Append('|').Append(s.Z.ToString("R", CultureInfo.InvariantCulture)).Append(';');
        }

        return text.ToString();
    }
}
