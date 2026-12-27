using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.View;

namespace GlassWorld.Presentation.World;

/// <summary>
/// A3352: which things lie in a container - the one an inhabitant holds (<see cref="InhabitantSnapshot.Carried"/>) or one that stands
/// there (<see cref="WorldObject.In"/>, A3315). They are not drawn as things of their own beside it and a click does not mean them; the
/// container's own look is all one sees. Without Godot.
/// </summary>
public static class InContainers
{
    /// <summary>The ids of the things that lie in a container now (empty most of the time).</summary>
    public static HashSet<string> Ids(IEnumerable<InhabitantSnapshot> inhabitants, IEnumerable<WorldObject> objects)
    {
        ArgumentNullException.ThrowIfNull(inhabitants);
        ArgumentNullException.ThrowIfNull(objects);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var inhabitant in inhabitants)
        {
            ids.UnionWith(inhabitant.Carried);
        }

        foreach (var thing in objects)
        {
            if (thing.In is not null)
            {
                ids.Add(thing.Id);
            }
        }

        return ids;
    }
}
