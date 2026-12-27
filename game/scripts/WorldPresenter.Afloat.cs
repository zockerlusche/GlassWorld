using GlassWorld.Presentation.World;
using GlassWorld.Simulation.View;
using Godot;

namespace GlassWorld.Game;

/// <summary>
/// A3141 (B9 R23, A1393 PR2b): the crossing as it looks. The core moves an inhabitant and its craft across the water
/// (CrossingSystem); here a thing whose type floats (look/world.json <c>afloat</c>) lies on the water surface out on the
/// water, and an inhabitant whose action aims at such a thing there sits on it - the motion library's sit (the action's
/// clip), no boat model and no own motion: the craft is whatever was invented, drawn as its look says.
/// </summary>
public partial class WorldPresenter
{
    private readonly Dictionary<string, string> _craftPlansForShots = new(StringComparer.Ordinal);

    /// <summary>Whether a type floats (the data's property among its true properties).</summary>
    private bool Floats(string typeId) =>
        _look?.Afloat is { } afloat && _host is { } host && host.Types.Contains(typeId) && host.Types.TrueProperties(typeId).Contains(afloat.Property);

    /// <summary>Who of the snapshot rides a floating thing out on the water (its action's target, the ground below the sea).</summary>
    private void Afloat(WorldSnapshot snapshot)
    {
        _afloat.Clear();
        _riding.Clear();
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
                _riding[inhabitant.Id] = (thing.Id, thing.TypeId);
            }
        }
    }

    /// <summary>
    /// A3141 (L11078): the crafts ridden now - drawn under their riders by the figure, not by the object view, so the figure's
    /// smooth way across the water and the core's step per tick never pull rider and craft apart.
    /// </summary>
    private HashSet<string> Ridden() => _riding.Values.Select(r => r.CraftId).ToHashSet(StringComparer.Ordinal);

    /// <summary>The type of the craft an inhabitant rides now, or null.</summary>
    private string? RiddenType(string inhabitantId) => _riding.TryGetValue(inhabitantId, out var ride) ? ride.TypeId : null;

    /// <summary>
    /// A1394 part 6c: the drawing of a craft from its building plan (a finished invention; in photo mode the moment's plan),
    /// or null when the type was not built from a plan.
    /// </summary>
    private (Node3D Node, double Scale)? CraftDrawing(string typeId)
    {
        if (_inventionsView is not { } view || _host is not { } host)
        {
            return null;
        }

        var plan = InventionLooks.PlanFor(host.Inventions.Builds, typeId)
            ?? (_craftPlansForShots.TryGetValue(typeId, out var shot) ? (shot, int.MaxValue) : null);
        return plan is { } p ? view.Drawing(p.PlanJson, p.Step) : null;
    }

    /// <summary>A3352: the drawing of a held thing from its building plan, its middle at the origin, or null when its type was not built from a plan.</summary>
    private (Node3D Node, double Scale)? HeldDrawing(string typeId) =>
        _inventionsView is { } view && _host is { } host && InventionLooks.PlanFor(host.Inventions.Builds, typeId) is { } plan
            ? view.CentredDrawing(plan.PlanJson, plan.Step)
            : null;

    /// <summary>Photo mode only (A1394 part 6c): a type is drawn from this building plan under its rider, as an invented craft.</summary>
    public void CraftPlanForShots(string typeId, string planJson) => _craftPlansForShots[typeId] = planJson;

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

    /// <summary>Photo mode only (A3141): the camera follows the rider as the player's choice would, at the moment's distance.</summary>
    public void FollowInMoment(string inhabitantId, double distanceM) => _rig?.FollowFigure(inhabitantId, distanceM);

    /// <summary>Photo mode only (GWTL #54822 (4)): the mean sea level the island is drawn with, in metres.</summary>
    public double SeaLevelM => _seaLevelM;

    /// <summary>Photo mode only (GWTL #54759 (4)): whether the inhabitant's figure is shown and inside the picture now.</summary>
    public bool FigureOnScreen(string inhabitantId)
    {
        Node3D? node = _islandNodes.TryGetValue(inhabitantId, out var figure) ? figure : _figures.GetValueOrDefault(inhabitantId);
        var camera = GetViewport().GetCamera3D();
        return node is not null && IsInstanceValid(node) && node.IsVisibleInTree() && camera is not null && !camera.IsPositionBehind(node.GlobalPosition)
            && GetViewport().GetVisibleRect().HasPoint(camera.UnprojectPosition(node.GlobalPosition));
    }

    /// <summary>Photo mode only (A3239, GWTL #54985 (3)): whether a place on the ground (a grave) lies in the picture now.</summary>
    internal bool GroundOnScreen(double x, double z)
    {
        var camera = GetViewport().GetCamera3D();
        return camera is not null && camera.IsPositionInFrustum(new Vector3((float)x, GroundHeight(x, z) + 0.15f, (float)z));
    }

    /// <summary>Photo mode only (A3239, GWTL #55085 (6)): whether a point lies in front of the camera and inside the picture by at least the share given of its size.</summary>
    internal bool InsideFrame(Vector3 at, double margin)
    {
        var camera = GetViewport().GetCamera3D();
        if (camera is null || camera.IsPositionBehind(at))
        {
            return false;
        }

        var size = GetViewport().GetVisibleRect().Size;
        var px = camera.UnprojectPosition(at);
        return px.X >= size.X * margin && px.X <= size.X * (1 - margin) && px.Y >= size.Y * margin && px.Y <= size.Y * (1 - margin);
    }

    /// <summary>Photo mode only (A3239): where the inhabitant's head is drawn (its head anchor), null without a figure.</summary>
    internal Vector3? HeadForShots(string inhabitantId) =>
        _islandNodes.TryGetValue(inhabitantId, out var node) && node is Node3D figure
            ? figure.GetNodeOrNull<Node3D>("HeadAnchor")?.GlobalPosition ?? (figure.GlobalPosition + new Vector3(0, 1.6f, 0))
            : null;

    /// <summary>Photo mode only (A3239): half the picture's opening upwards and sideways now, in degrees (its shape counts).</summary>
    internal (double Up, double Side) HalfViewDeg()
    {
        var camera = GetViewport().GetCamera3D();
        var size = GetViewport().GetVisibleRect().Size;
        var up = (camera?.Fov ?? 25f) / 2.0;
        var aspect = size.Y > 0 ? size.X / (double)size.Y : 1;
        return (up, Math.Atan(Math.Tan(up * Math.PI / 180) * aspect) * 180 / Math.PI);
    }

    /// <summary>Photo mode only (A3141): where the figure is drawn, whether it is shown, and whether it rides afloat - the moment's log line.</summary>
    public string FigureAt(string inhabitantId)
    {
        Node3D? node = _islandNodes.TryGetValue(inhabitantId, out var figure) ? figure : _figures.GetValueOrDefault(inhabitantId);
        if (node is null || !IsInstanceValid(node))
        {
            return "figure=none";
        }

        var at = node.GlobalPosition;
        var camera = GetViewport().GetCamera3D();
        var seen = camera is not null && !camera.IsPositionBehind(at) && GetViewport().GetVisibleRect().HasPoint(camera.UnprojectPosition(at));
        return System.FormattableString.Invariant(
            $"figure=({at.X:0.0},{at.Y:0.00},{at.Z:0.0}) clip={(node as GlassWorld.Game.World.FigureView)?.CurrentClip} rides={(node as GlassWorld.Game.World.FigureView)?.RiddenType} shown={node.IsVisibleInTree()} on_screen={seen} afloat={_afloat.Contains(inhabitantId)} sea={_seaLevelM:0.00} ground_here={_ground(at.X, at.Z):0.00} cam=({camera?.GlobalPosition.X:0.0},{camera?.GlobalPosition.Y:0.0},{camera?.GlobalPosition.Z:0.0})");
    }

    /// <summary>
    /// The height a figure stands or sits on: its craft's deck above the water while it rides one, else the ground; a resting
    /// little child (A1394 part 5) lies on its cradle's bed or on its carrier's lap.
    /// </summary>
    private double RiderGround(string inhabitantId, double x, double z)
    {
        if (_figuresLook?.CradleRest is { } cradle && _rests.TryGetValue(inhabitantId, out var rest))
        {
            return rest.Kind switch
            {
                BabyRestKind.Cradle => _ground(x, z) + cradle.BedM,
                BabyRestKind.Carried when rest.CarrierId is { } carrier && carrier != inhabitantId => RiderGround(carrier, x, z) + cradle.LapM,
                _ => _ground(x, z), // A3213: on the ground itself, no blanket (GWTL #54248)
            };
        }

        return _look?.Afloat is { } afloat && _afloat.Contains(inhabitantId)
            ? Math.Max(_ground(x, z), _seaLevelM + afloat.SeatAboveWaterM)
            : _ground(x, z);
    }
}
