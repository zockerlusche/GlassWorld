using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.View;

namespace GlassWorld.Presentation.World;

/// <summary>A1394 part 5 (A3158, B2466): who of the core's <c>retreated</c> ones is inside which shelter before a birth.</summary>
/// <param name="ShelterId">The shelter.</param>
/// <param name="Inside">The ones inside it (not drawn; the camera stays outside).</param>
public sealed record ShelterStay(string ShelterId, IReadOnlyList<string> Inside);

/// <summary>
/// A1394 part 5 (A3158, B2466 12+, GWTL #53117): before a birth the two expecting it may retreat to a shelter (the core reports
/// <c>retreated</c> and keeps who did with the expectation). One who retreated and is within reach of a shelter is inside it -
/// not drawn, the camera stays outside; calm and suggestive, and nothing is shown that nobody built (B2741). Presentation
/// only: it reads who retreated from the core and decides nothing; when the birth comes (the expectation ends) they are seen again.
/// </summary>
public static class ShelterStays
{
    /// <summary>
    /// The stays now: for each one who retreated (<paramref name="retreated"/>, from the core's expectations), the nearest
    /// shelter (<paramref name="isShelter"/> by type) within <paramref name="reachM"/> of it; one entry per shelter.
    /// </summary>
    public static IReadOnlyList<ShelterStay> Plan(IEnumerable<string> retreated, IReadOnlyList<InhabitantSnapshot> all, IReadOnlyList<WorldObject> objects, Func<string, bool> isShelter, double reachM)
    {
        ArgumentNullException.ThrowIfNull(retreated);
        ArgumentNullException.ThrowIfNull(all);
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(isShelter);
        var stays = new List<ShelterStay>();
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

            var index = stays.FindIndex(s => s.ShelterId == nearest.Id);
            if (index >= 0)
            {
                stays[index] = stays[index] with { Inside = [.. stays[index].Inside, id] };
            }
            else
            {
                stays.Add(new ShelterStay(nearest.Id, [id]));
            }
        }

        return stays;
    }
}
