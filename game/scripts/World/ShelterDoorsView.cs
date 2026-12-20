using GlassWorld.Contracts;
using GlassWorld.Presentation.World;
using Godot;

namespace GlassWorld.Game.World;

/// <summary>
/// A1394 part 5 (A3158, B2466 12+): the closed doors of <see cref="ShelterDoors"/> - a woven mat of the data's colour in a
/// rock niche's opening, or a free-standing one where the one who retreated stood, facing away from its shelter. Calm and
/// suggestive: a mat with a few darker bands, nothing else.
/// </summary>
public partial class ShelterDoorsView : Node3D
{
    private readonly Dictionary<string, Node3D> _doors = new(StringComparer.Ordinal);
    private ObjectShelterDoor? _data;
    private StandardMaterial3D? _mat;
    private StandardMaterial3D? _band;

    /// <summary>How many doors are shown.</summary>
    public int Shown => _doors.Count;

    /// <summary>The data's door and its colour.</summary>
    public void Setup(ObjectShelterDoor data, Color color)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _mat = new StandardMaterial3D { AlbedoColor = color, Roughness = 1 };
        _band = new StandardMaterial3D { AlbedoColor = color.Darkened(0.25f), Roughness = 1 };
    }

    /// <summary>
    /// Shows exactly <paramref name="doors"/>: in a niche's opening when <paramref name="nicheOf"/> knows the shelter,
    /// else free-standing on the ground (<paramref name="ground"/>).
    /// </summary>
    public void Show(IReadOnlyList<ShelterDoor> doors, Func<string, (Transform3D Placed, RockNicheShape Niche)?> nicheOf, Func<double, double, float> ground)
    {
        ArgumentNullException.ThrowIfNull(doors);
        foreach (var id in _doors.Keys.Where(k => doors.All(d => d.ShelterId != k)).ToList())
        {
            _doors.Remove(id, out var gone);
            gone?.QueueFree();
        }

        if (_data is null)
        {
            return;
        }

        foreach (var door in doors)
        {
            if (_doors.ContainsKey(door.ShelterId))
            {
                continue;
            }

            Node3D node;
            if (nicheOf(door.ShelterId) is { } niche)
            {
                // Local +x lies in the wall, the opening at local -x: the mat hangs across the opening (along z), a little behind its foot.
                var (w, h) = (niche.Niche.OpeningWidthM * _data.Fill, niche.Niche.OpeningHeightM * _data.Fill);
                node = Mat(w, h);
                node.Transform = niche.Placed * new Transform3D(Basis.Identity, new Vector3((float)(niche.Niche.LipX + _data.InsetM), 0, 0));
            }
            else
            {
                node = Mat(_data.FreeWidthM, _data.FreeHeightM);
                var yaw = door.FacingX == 0 && door.FacingZ == 0 ? 0 : Mathf.Atan2((float)-door.FacingZ, (float)door.FacingX);
                node.Transform = new Transform3D(new Basis(Vector3.Up, yaw), new Vector3((float)door.AtX, ground(door.AtX, door.AtZ), (float)door.AtZ));
            }

            node.Name = $"Door_{door.ShelterId}";
            AddChild(node);
            _doors[door.ShelterId] = node;
        }
    }

    /// <summary>All doors away (the island is undone).</summary>
    public void Clear()
    {
        foreach (var node in _doors.Values)
        {
            node.QueueFree();
        }

        _doors.Clear();
    }

    // A mat standing on y = 0 across local z, thin along local x, with three darker woven bands.
    private Node3D Mat(double width, double height)
    {
        var root = new Node3D();
        var thick = (float)_data!.ThicknessM;
        root.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(thick, (float)height, (float)width) },
            MaterialOverride = _mat,
            Position = new Vector3(0, (float)height / 2, 0),
        });
        for (var i = 1; i <= 3; i++)
        {
            root.AddChild(new MeshInstance3D
            {
                Mesh = new BoxMesh { Size = new Vector3(thick * 1.4f, (float)height * 0.05f, (float)width * 1.02f) },
                MaterialOverride = _band,
                Position = new Vector3(0, (float)height * i / 4f, 0),
            });
        }

        return root;
    }
}
