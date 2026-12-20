using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.View;

namespace GlassWorld.Presentation.World;

/// <summary>
/// A1394 part 5 (A3158, B2466): a closed door at a shelter, where the core's <c>retreated</c> ones are before a birth.
/// </summary>
/// <param name="ShelterId">The shelter the door closes.</param>
/// <param name="Hidden">The ones behind the door (drawn not at all while it is closed).</param>
/// <param name="AtX">Where the first of them stands (x): a free-standing door stands there.</param>
/// <param name="AtZ">Where the first of them stands (z).</param>
/// <param name="FacingX">The direction from the shelter to that place (x, unit; 0/0 when it stands on the shelter).</param>
/// <param name="FacingZ">The direction from the shelter to that place (z, unit).</param>
public sealed record ShelterDoor(string ShelterId, IReadOnlyList<string> Hidden, double AtX, double AtZ, double FacingX, double FacingZ);

/// <summary>
/// A1394 part 5 (A3158, B2466 12+): before a birth the two expecting it may retreat to a shelter (the core reports
/// <c>retreated</c> and keeps who did with the expectation). While one who retreated is within reach of a shelter, that shelter's
/// door is closed and the one is behind it - calm and suggestive, nothing else is shown. Presentation only: it reads who
/// retreated from the core and decides nothing; when the birth comes (the expectation ends) the door opens again.
/// </summary>
public static class ShelterDoors
{
    /// <summary>
    /// The doors now: for each one who retreated (<paramref name="retreated"/>, from the core's expectations), the nearest
    /// shelter (<paramref name="isShelter"/> by type) within <paramref name="reachM"/> of it; one door per shelter.
    /// </summary>
    public static IReadOnlyList<ShelterDoor> Plan(IEnumerable<string> retreated, IReadOnlyList<InhabitantSnapshot> all, IReadOnlyList<WorldObject> objects, Func<string, bool> isShelter, double reachM)
    {
        ArgumentNullException.ThrowIfNull(retreated);
        ArgumentNullException.ThrowIfNull(all);
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(isShelter);
        var doors = new List<ShelterDoor>();
        foreach (var id in retreated.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (all.FirstOrDefault(i => i.Id == id) is not { } who)
            {
                continue;
            }

            WorldObject? nearest = null;
            var best = reachM * reachM;
            foreach (var thing in objects)
            {
                var (dx, dz) = (who.Position.X - thing.Position.X, who.Position.Z - thing.Position.Z);
                var d = (dx * dx) + (dz * dz);
                if (d <= best && isShelter(thing.TypeId))
                {
                    (nearest, best) = (thing, d);
                }
            }

            if (nearest is null)
            {
                continue;
            }

            var index = doors.FindIndex(d => d.ShelterId == nearest.Id);
            if (index >= 0)
            {
                doors[index] = doors[index] with { Hidden = [.. doors[index].Hidden, id] };
                continue;
            }

            var (fx, fz) = (who.Position.X - nearest.Position.X, who.Position.Z - nearest.Position.Z);
            var length = Math.Sqrt((fx * fx) + (fz * fz));
            (fx, fz) = length > 1e-6 ? (fx / length, fz / length) : (0, 0);
            doors.Add(new ShelterDoor(nearest.Id, [id], who.Position.X, who.Position.Z, fx, fz));
        }

        return doors;
    }
}
