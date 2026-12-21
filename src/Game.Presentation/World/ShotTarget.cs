using GlassWorld.Simulation.Objects;

namespace GlassWorld.Presentation.World;

/// <summary>A1524: where a shot point with an object type looks - at the thing of that type nearest its target.</summary>
public static class ShotTarget
{
    /// <summary>
    /// The position (grid units, as the objects keep it) of the thing of <paramref name="typeId"/> nearest (x, z); on equal
    /// distance the smaller id, so the same world gives the same picture. Null when the world holds none of that type.
    /// </summary>
    public static Position? Nearest(IEnumerable<WorldObject> objects, string typeId, double x, double z)
    {
        ArgumentNullException.ThrowIfNull(objects);
        WorldObject? best = null;
        var bestDistance = double.MaxValue;
        foreach (var thing in objects.Where(o => string.Equals(o.TypeId, typeId, StringComparison.Ordinal)))
        {
            var (dx, dz) = (thing.Position.X - x, thing.Position.Z - z);
            var distance = (dx * dx) + (dz * dz);
            if (distance < bestDistance || (distance == bestDistance && string.CompareOrdinal(thing.Id, best!.Id) < 0))
            {
                (best, bestDistance) = (thing, distance);
            }
        }

        return best?.Position;
    }
}
