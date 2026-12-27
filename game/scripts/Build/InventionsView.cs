using GlassWorld.Contracts;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation.Inventions;
using Godot;

namespace GlassWorld.Game.Build;

/// <summary>
/// The inventions in the running world (B4b R14, A1375): every built thing drawn from its building plan, and
/// every building site with the parts of the finished steps, on the drawn ground. What to draw where comes
/// from <see cref="InventionLooks"/>; a drawing is made once per thing and kept while it stays the same.
/// </summary>
public partial class InventionsView : Node3D
{
    private readonly Dictionary<string, (BuildPlanNode Node, string PlanJson)> _drawn = new(StringComparer.Ordinal);
    private BuildKit _kit = null!;
    private Func<double, double, double> _ground = null!;
    private string _signature = string.Empty;
    private double? _minShownM;

    /// <summary>Things and sites drawn now.</summary>
    public int Drawn => _drawn.Count;

    /// <summary>A3141 (B9 R23): whether a type floats - such a thing lies on the water surface (<see cref="WaterLevel"/>) out on the water.</summary>
    public Func<string, bool>? Floats { get; set; }

    /// <summary>A3141: height of the water surface in metres; null = no water.</summary>
    public double? WaterLevel { get; set; }

    /// <summary>Parts visible now, over all drawings.</summary>
    public int VisibleParts => _drawn.Values.Sum(d => d.Node.VisibleParts);

    /// <summary>
    /// Creates the view with the construction kit and the drawn ground height (x, z) in metres; a finished thing smaller
    /// than <paramref name="minShownM"/> is drawn larger (A1715, look data; null = true size).
    /// </summary>
    public static InventionsView Create(BuildKit kit, Func<double, double, double> ground, double? minShownM = null) =>
        new() { Name = "Inventions", _kit = kit ?? throw new ArgumentNullException(nameof(kit)), _ground = ground ?? throw new ArgumentNullException(nameof(ground)), _minShownM = minShownM };

    /// <summary>
    /// A1394 part 6c: a new drawing of a finished thing from its plan, up to a step, and the scale the view would draw it
    /// with - for a figure that rides it out on the water (it places the drawing under itself every frame).
    /// </summary>
    public (Node3D Node, double Scale) Drawing(string planJson, int step)
    {
        var node = BuildPlanNode.Create(InventionSystem.PlanOf(planJson), _kit);
        node.ShowUpToStep(Math.Min(step, node.LastStep));
        return (node, InventionLooks.ShownScale(LargestExtent(node), _minShownM));
    }

    /// <summary>A3352: as <see cref="Drawing"/>, but with the middle of the thing at the origin - for one held in the hands.</summary>
    public (Node3D Node, double Scale) CentredDrawing(string planJson, int step)
    {
        var (node, scale) = Drawing(planJson, step);
        var holder = new Node3D();
        holder.AddChild(node);
        node.Position = Box((BuildPlanNode)node) is { } box ? -box.GetCenter() : Vector3.Zero;
        return (holder, scale);
    }

    /// <summary>Redraws when what is shown changed since the last call; returns whether it did.</summary>
    public bool Refresh(IReadOnlyList<InventionShown> shown)
    {
        ArgumentNullException.ThrowIfNull(shown);
        var signature = InventionLooks.Signature(shown);
        if (signature == _signature)
        {
            return false;
        }

        _signature = signature;
        var keep = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in shown)
        {
            keep.Add(s.Key);
            if (!_drawn.TryGetValue(s.Key, out var drawn) || drawn.PlanJson != s.PlanJson)
            {
                if (drawn.Node is not null)
                {
                    RemoveChild(drawn.Node);
                    drawn.Node.QueueFree();
                }

                var node = BuildPlanNode.Create(InventionSystem.PlanOf(s.PlanJson), _kit);
                node.Name = "Invention_" + s.Key.Replace(':', '_');
                AddChild(node);
                drawn = (node, s.PlanJson);
                _drawn[s.Key] = drawn;
            }

            var y = _ground(s.X, s.Z);
            if (WaterLevel is { } water && Floats?.Invoke(s.TypeId) == true)
            {
                y = Math.Max(y, water);
            }

            drawn.Node.Position = new Vector3((float)s.X, (float)y, (float)s.Z);
            // A1715: a tiny finished thing is drawn larger so it can be seen at all (from its ground point up).
            drawn.Node.Scale = Vector3.One * (float)(s.Finished ? InventionLooks.ShownScale(LargestExtent(drawn.Node), _minShownM) : 1.0);
            // Up to the step the model says: a whole thing says int.MaxValue, one finished smaller its last step (review GW3 #295).
            drawn.Node.ShowUpToStep(Math.Min(s.Step, drawn.Node.LastStep));
        }

        foreach (var key in _drawn.Keys.Where(k => !keep.Contains(k)).ToList())
        {
            var node = _drawn[key].Node;
            RemoveChild(node);
            node.QueueFree();
            _drawn.Remove(key);
        }

        if (OS.IsDebugBuild())
        {
            GD.Print($"INVENTIONS_DRAWN things={shown.Count(s => s.Finished)} sites={shown.Count(s => !s.Finished)} parts={VisibleParts}");
        }

        return true;
    }

    /// <summary>A1684: the largest extent of a drawn thing as shown (with its scale), or 0 when it is not drawn here.</summary>
    public double ShownExtent(string objectId) =>
        _drawn.TryGetValue(objectId, out var drawn) ? LargestExtent(drawn.Node) * drawn.Node.Scale.X : 0;

    /// <summary>The largest extent of all parts of a drawing in its own space (not its scale), in metres.</summary>
    private static double LargestExtent(BuildPlanNode node) =>
        Box(node) is { } all ? Math.Max(all.Size.X, Math.Max(all.Size.Y, all.Size.Z)) : 0;

    /// <summary>The box around all parts of a drawing in its own space (not its scale), or null without parts.</summary>
    private static Aabb? Box(BuildPlanNode node)
    {
        Aabb? box = null;
        foreach (var mesh in node.FindChildren("*", nameof(MeshInstance3D), true, false).OfType<MeshInstance3D>())
        {
            var place = mesh.Transform;
            for (var parent = mesh.GetParent(); parent is Node3D up && parent != node; parent = parent.GetParent())
            {
                place = up.Transform * place;
            }

            var part = place * mesh.GetAabb();
            box = box is { } known ? known.Merge(part) : part;
        }

        return box;
    }
}
