using GlassWorld.Contracts;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation.View;
using Godot;

namespace GlassWorld.Game.World;

/// <summary>
/// A2805 PR4: the single animals of the core - one multimesh layer per species of content/look/creatures.json, placed each
/// frame by <see cref="CreatureMotion"/>: they glide between the core's cell steps and fade in and out (never a visible death,
/// B2536). A2806 PR4: a species with parts is drawn from its low-poly pieces with the ink outline (TH144, like the plants and
/// stones); one without keeps a plain body with a head. A kept animal wears its band (kept_mark) - a piece of its own, never a
/// floating symbol. Presentation only, no collision; it stands still while the world is paused.
/// </summary>
public partial class CreatureView : Node3D
{
    private static readonly Shader Comic = GD.Load<Shader>("res://shaders/warm_comic.gdshader");
    private static readonly Shader Ink = GD.Load<Shader>("res://shaders/outline_hull.gdshader");

    private readonly List<Layer> _layers = [];
    private readonly Dictionary<string, List<CreatureShown>> _bySpecies = new(StringComparer.Ordinal);
    private CreatureMotion _motion = null!;
    private LookCreatures _look = null!;
    private bool _lineup;
    private Func<double, double, double> _ground = null!;
    private double _seconds;

    /// <summary>Whether the world stands still (pause, speed 0): the animals do too (W1688).</summary>
    public bool Frozen { get; set; }

    /// <summary>How many animals were drawn in the last frame (checks).</summary>
    public int Shown { get; private set; }

    /// <summary>How many bands (kept animals) were drawn in the last frame (checks).</summary>
    public int BandsShown { get; private set; }

    /// <summary>Creates the view.</summary>
    public static CreatureView Create(LookCreatures look, Func<double, double, double> ground)
    {
        ArgumentNullException.ThrowIfNull(look);
        var view = new CreatureView { Name = "Creatures", _motion = new CreatureMotion(look), _look = look, _ground = ground };
        foreach (var kind in look.Species)
        {
            if (kind.Parts is { Count: > 0 } parts)
            {
                var color = Color.FromHtml(kind.Color);
                view.Add(kind.Id, "_shape", Pieces(parts, color), look.OutlineWidthM, _ => true);
                if (kind.KeptMark is { } band)
                {
                    var bandColor = band.Color ?? throw new InvalidDataException($"look/creatures.json: the kept_mark of '{kind.Id}' needs a colour.");
                    view.Add(kind.Id, "_band", Pieces([band], Color.FromHtml(bandColor)), look.OutlineWidthM, c => c.Kept);
                }

                continue;
            }

            // A species without parts: the plain placeholder body with a head (A2805 PR4).
            var material = new StandardMaterial3D { AlbedoColor = Color.FromHtml(kind.Color), Roughness = 0.9f };
            var (length, height) = ((float)kind.LengthM, (float)kind.HeightM);
            var body = new BoxMesh { Size = new Vector3(length * 0.4f, height * 0.6f, length * 0.75f), Material = material };
            var head = new BoxMesh { Size = new Vector3(length * 0.22f, height * 0.32f, length * 0.25f), Material = material };
            view.Add(kind.Id, "_body", body, null, _ => true, new Vector3(0, height * 0.55f, 0));
            view.Add(kind.Id, "_head", head, null, _ => true, new Vector3(0, height * 0.8f, length * 0.45f));
        }

        return view;
    }

    /// <summary>The core's animals after a tick (not while a check run's lineup stands).</summary>
    public void Show(IReadOnlyList<CreatureSnapshot> creatures)
    {
        if (!_lineup)
        {
            _motion.Update(creatures, _seconds);
        }
    }

    /// <summary>
    /// Check runs only (A3125, the game never calls it): instead of the core's animals, these stand still facing east -
    /// every species once, for pictures of their looks; null gives the core's animals back. Presentation only.
    /// </summary>
    public void Lineup(IReadOnlyList<CreatureSnapshot>? lineup)
    {
        _motion = new CreatureMotion(_look);
        _lineup = lineup is not null;
        if (lineup is not null)
        {
            // A tiny step east first, so each faces east (sideways to a camera from the south).
            _motion.Update([.. lineup.Select(c => c with { Position = new GlassWorld.Simulation.Objects.Position(c.Position.X - 0.01, c.Position.Z) })], _seconds);
            _motion.Update(lineup, _seconds);
        }
    }

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        var begun = FrameProbe.Begin();
        FrameWork(delta);
        FrameProbe.End(FrameProbe.Section.Creatures, begun);
    }

    /// <summary>A3144: one frame's work, timed as a whole in the benchmark's profile (<see cref="FrameProbe"/>).</summary>
    private void FrameWork(double delta)
    {
        if (!Frozen || _lineup)
        {
            _seconds += delta;
        }

        var shown = _motion.Frame(_seconds);
        Shown = shown.Count;
        foreach (var list in _bySpecies.Values)
        {
            list.Clear();
        }

        foreach (var c in shown)
        {
            if (!_bySpecies.TryGetValue(c.Species, out var list))
            {
                _bySpecies[c.Species] = list = [];
            }

            list.Add(c);
        }

        var bands = 0;
        foreach (var layer in _layers)
        {
            var list = _bySpecies.TryGetValue(layer.Species, out var found) ? found : [];
            var drawn = list.Where(layer.Which).ToList();
            layer.Node.Multimesh.InstanceCount = drawn.Count;
            if (layer.Node.Name.ToString().EndsWith("_band", StringComparison.Ordinal))
            {
                bands += drawn.Count;
            }

            for (var i = 0; i < drawn.Count; i++)
            {
                var c = drawn[i];
                var scale = (float)Math.Max(0.001, c.Scale);
                var basis = new Basis(Vector3.Up, (float)c.Yaw).Scaled(new Vector3(scale, scale, scale));
                var at = new Vector3((float)c.X, (float)_ground(c.X, c.Z), (float)c.Z);
                layer.Node.Multimesh.SetInstanceTransform(i, new Transform3D(basis, at + (basis * layer.Offset)));
            }
        }

        BandsShown = bands;
    }

    /// <summary>One mesh of an animal's pieces (look/creatures.json), each in its own colour or the species' colour.</summary>
    private static ArrayMesh Pieces(IEnumerable<CreaturePart> parts, Color color)
    {
        var pieces = parts.Select(p => (PieceMesh(p), PieceAt(p), (p.Color is { } own ? Color.FromHtml(own) : color).SrgbToLinear())).ToList();

        // The mitre limit only matters for closed hulls (flat-shaded stones); the pieces of an animal have none.
        return ObjectShapes.BuildPieces(pieces, outlineMitreLimit: 2.0);
    }

    /// <summary>A unit-sized low-poly piece; <see cref="PieceAt"/> stretches it to the data's size.</summary>
    private static Mesh PieceMesh(CreaturePart part) => part.Shape switch
    {
        CreaturePartShape.Box => new BoxMesh { Size = Vector3.One },
        CreaturePartShape.Ball => new SphereMesh { Radius = 0.5f, Height = 1, RadialSegments = 8, Rings = 4 },
        CreaturePartShape.Cylinder => new CylinderMesh { TopRadius = 0.5f, BottomRadius = 0.5f, Height = 1, RadialSegments = 8 },
        CreaturePartShape.Cone => new CylinderMesh { TopRadius = 0, BottomRadius = 0.5f, Height = 1, RadialSegments = 8 },
        _ => throw new InvalidDataException($"No builder for creature part shape {part.Shape}."),
    };

    /// <summary>Where a piece sits: stretched to its size, turned about x, y, z (degrees, in that order), moved to its centre.</summary>
    private static Transform3D PieceAt(CreaturePart part)
    {
        var (s, a) = (part.SizeM.ToArray(), part.AtM.ToArray());
        var size = new Vector3((float)s[0], (float)s[1], (float)s[2]);
        var turn = part.TurnDeg?.ToArray() is { Length: 3 } t ? new Vector3((float)t[0], (float)t[1], (float)t[2]) : Vector3.Zero;
        var basis = new Basis(Vector3.Back, Mathf.DegToRad(turn.Z)) * new Basis(Vector3.Up, Mathf.DegToRad(turn.Y)) * new Basis(Vector3.Right, Mathf.DegToRad(turn.X));
        return new Transform3D(basis * Basis.FromScale(size), new Vector3((float)a[0], (float)a[1], (float)a[2]));
    }

    private void Add(string species, string suffix, Mesh mesh, double? outlineWidthM, Func<CreatureShown, bool> which, Vector3 offset = default)
    {
        Material? material = null;
        if (outlineWidthM is { } width)
        {
            var comic = new ShaderMaterial { Shader = Comic };
            comic.SetShaderParameter("use_vertex_color", true);
            if (width > 0)
            {
                var ink = new ShaderMaterial { Shader = Ink };
                ink.SetShaderParameter("width", (float)width);
                ink.SetShaderParameter("use_hull_directions", true);
                comic.NextPass = ink;
            }

            material = comic;
        }

        var node = new MultiMeshInstance3D
        {
            Name = species + suffix,
            Multimesh = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = mesh, InstanceCount = 0 },
            MaterialOverride = material,
        };
        AddChild(node);
        _layers.Add(new Layer(species, node, which, offset));
    }

    private sealed record Layer(string Species, MultiMeshInstance3D Node, Func<CreatureShown, bool> Which, Vector3 Offset);
}
