using GlassWorld.Simulation.View;

namespace GlassWorld.Game;

/// <summary>
/// A3141 (B9 R23, A1393 PR2b): the crossing as it looks. The core moves an inhabitant and its craft across the water
/// (CrossingSystem); here a thing whose type floats (look/world.json <c>afloat</c>) lies on the water surface out on the
/// water, and an inhabitant whose action aims at such a thing there sits on it - the motion library's sit (the action's
/// clip), no boat model and no own motion: the craft is whatever was invented, drawn as its look says.
/// </summary>
public partial class WorldPresenter
{
    /// <summary>Whether a type floats (the data's property among its true properties).</summary>
    private bool Floats(string typeId) =>
        _look?.Afloat is { } afloat && _host is { } host && host.Types.Contains(typeId) && host.Types.TrueProperties(typeId).Contains(afloat.Property);

    /// <summary>Who of the snapshot rides a floating thing out on the water (its action's target, the ground below the sea).</summary>
    private void Afloat(WorldSnapshot snapshot)
    {
        _afloat.Clear();
        if (_look?.Afloat is null)
        {
            return;
        }

        foreach (var inhabitant in snapshot.Inhabitants)
        {
            if (inhabitant.TargetId is { } target && _ground(inhabitant.Position.X, inhabitant.Position.Z) < _seaLevelM
                && snapshot.Objects.FirstOrDefault(o => o.Id == target) is { } thing && Floats(thing.TypeId))
            {
                _afloat.Add(inhabitant.Id);
            }
        }
    }

    /// <summary>Photo mode only (A3141): a type is drawn with the look of another (the moment's craft borrows a log's).</summary>
    public void LookLike(string typeId, string lookType)
    {
        if (_objectsView is not { } view)
        {
            return;
        }

        var before = view.Looks.RootOf;
        view.Looks.RootOf = type => string.Equals(type, typeId, StringComparison.Ordinal) ? lookType : before?.Invoke(type);
    }

    /// <summary>The height a figure stands or sits on: its craft's deck above the water while it rides one, else the ground.</summary>
    private double RiderGround(string inhabitantId, double x, double z) =>
        _look?.Afloat is { } afloat && _afloat.Contains(inhabitantId)
            ? Math.Max(_ground(x, z), _seaLevelM + afloat.SeatAboveWaterM)
            : _ground(x, z);
}
