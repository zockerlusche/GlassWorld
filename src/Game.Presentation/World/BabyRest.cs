using GlassWorld.Simulation.Objects;
using GlassWorld.Simulation.View;

namespace GlassWorld.Presentation.World;

/// <summary>Where a little child rests, as the core says (A3157).</summary>
public enum BabyRestKind
{
    /// <summary>Not a resting child: shown like everyone else.</summary>
    None,

    /// <summary>Lying in its cradle (InhabitantSnapshot.Cradle).</summary>
    Cradle,

    /// <summary>On the lap of whoever carries it (InhabitantSnapshot.CarriedBy).</summary>
    Carried,

    /// <summary>A child of a cradle stage with neither: it lies where it is (GWTL #52962).</summary>
    Here,
}

/// <summary>Where a resting child is drawn: the kind, the place and, when carried, by whom.</summary>
/// <param name="Kind">How it rests.</param>
/// <param name="X">Where it lies, x (m).</param>
/// <param name="Z">Where it lies, z (m).</param>
/// <param name="CarrierId">Who carries it, for <see cref="BabyRestKind.Carried"/>.</param>
public readonly record struct BabyRestPlace(BabyRestKind Kind, double X, double Z, string? CarrierId = null);

/// <summary>
/// A1394 part 5 (B9 R28, A3157): how a little child is shown - from the core's view only, never decided here. Carried
/// wins over the cradle (the core says so too); a child of a cradle stage with neither lies where it is; every other
/// inhabitant is shown as it is. Without Godot, so it can be tested.
/// </summary>
public static class BabyRest
{
    /// <summary>Where the child rests; <see cref="BabyRestKind.None"/> for everyone not resting.</summary>
    /// <param name="child">The inhabitant as the core shows it.</param>
    /// <param name="cradleStages">The life stages that lie in a cradle (family/settings.json).</param>
    /// <param name="all">All inhabitants of the view (the carrier among them).</param>
    /// <param name="objects">The objects of the view (the cradle among them).</param>
    public static BabyRestPlace For(InhabitantSnapshot child, IReadOnlyCollection<string> cradleStages, IReadOnlyList<InhabitantSnapshot> all, IReadOnlyList<WorldObject> objects)
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(cradleStages);
        ArgumentNullException.ThrowIfNull(all);
        ArgumentNullException.ThrowIfNull(objects);
        if (child.CarriedBy is { } carrierId && all.FirstOrDefault(i => i.Id == carrierId) is { } carrier)
        {
            return new BabyRestPlace(BabyRestKind.Carried, carrier.Position.X, carrier.Position.Z, carrier.Id);
        }

        if (child.Cradle is { } cradleId && objects.FirstOrDefault(o => o.Id == cradleId) is { } cradle)
        {
            return new BabyRestPlace(BabyRestKind.Cradle, cradle.Position.X, cradle.Position.Z);
        }

        return child.LifeStage is { } stage && cradleStages.Contains(stage)
            ? new BabyRestPlace(BabyRestKind.Here, child.Position.X, child.Position.Z)
            : default;
    }
}
