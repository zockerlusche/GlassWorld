using GlassWorld.Contracts;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation.View;
using Godot;

namespace GlassWorld.Game.World;

/// <summary>
/// A2805 PR4: the single animals of the core (deer, boar, fox, hare) - one multimesh per species of content/look/creatures.json,
/// a simple body with a head, placed each frame by <see cref="CreatureMotion"/>: they glide between the core's cell steps and
/// fade in and out (never a visible death, B2536). Presentation only, no collision; it stands still while the world is paused.
/// </summary>
public partial class CreatureView : Node3D
{
    private readonly Dictionary<string, (MultiMeshInstance3D Body, MultiMeshInstance3D Head, CreatureLook Look)> _kinds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<CreatureShown>> _bySpecies = new(StringComparer.Ordinal);
    private CreatureMotion _motion = null!;
    private Func<double, double, double> _ground = null!;
    private double _seconds;

    /// <summary>Whether the world stands still (pause, speed 0): the animals do too (W1688).</summary>
    public bool Frozen { get; set; }

    /// <summary>How many animals were drawn in the last frame (checks).</summary>
    public int Shown { get; private set; }

    /// <summary>Creates the view.</summary>
    public static CreatureView Create(LookCreatures look, Func<double, double, double> ground)
    {
        ArgumentNullException.ThrowIfNull(look);
        var view = new CreatureView { Name = "Creatures", _motion = new CreatureMotion(look), _ground = ground };
        foreach (var kind in look.Species)
        {
            var material = new StandardMaterial3D { AlbedoColor = Color.FromHtml(kind.Color), Roughness = 0.9f };
            var (length, height) = ((float)kind.LengthM, (float)kind.HeightM);
            var body = new BoxMesh { Size = new Vector3(length * 0.4f, height * 0.6f, length * 0.75f), Material = material };
            var head = new BoxMesh { Size = new Vector3(length * 0.22f, height * 0.32f, length * 0.25f), Material = material };
            var bodies = Instance(kind.Id + "_body", body);
            var heads = Instance(kind.Id + "_head", head);
            view.AddChild(bodies);
            view.AddChild(heads);
            view._kinds[kind.Id] = (bodies, heads, kind);
        }

        return view;
    }

    /// <summary>The core's animals after a tick.</summary>
    public void Show(IReadOnlyList<CreatureSnapshot> creatures) => _motion.Update(creatures, _seconds);

    /// <inheritdoc/>
    public override void _Process(double delta)
    {
        if (!Frozen)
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

        foreach (var (species, kind) in _kinds)
        {
            var list = _bySpecies.TryGetValue(species, out var found) ? found : [];
            kind.Body.Multimesh.InstanceCount = list.Count;
            kind.Head.Multimesh.InstanceCount = list.Count;
            var (length, height) = ((float)kind.Look.LengthM, (float)kind.Look.HeightM);
            for (var i = 0; i < list.Count; i++)
            {
                var c = list[i];
                var scale = (float)Math.Max(0.001, c.Scale);
                var basis = new Basis(Vector3.Up, (float)c.Yaw).Scaled(new Vector3(scale, scale, scale));
                var ground = (float)_ground(c.X, c.Z);
                var at = new Vector3((float)c.X, ground, (float)c.Z);
                var bodyAt = at + (basis * new Vector3(0, height * 0.55f, 0));
                var headAt = at + (basis * new Vector3(0, height * 0.8f, length * 0.45f));
                kind.Body.Multimesh.SetInstanceTransform(i, new Transform3D(basis, bodyAt));
                kind.Head.Multimesh.SetInstanceTransform(i, new Transform3D(basis, headAt));
            }
        }
    }

    private static MultiMeshInstance3D Instance(string name, Mesh mesh) => new()
    {
        Name = name,
        Multimesh = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = mesh, InstanceCount = 0 },
    };
}
