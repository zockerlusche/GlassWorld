using Godot;

namespace GlassWorld.Game.Prototype.Look;

/// <summary>
/// A3144 (B6 R18): bone and blend-shape indices by name, looked up once per skeleton or mesh and then kept. The figure
/// modifiers and the face asked by name every frame; each such call made a <see cref="StringName"/> (an object with a
/// finaliser) and with 100 figures that was about 180 KB a frame - a garbage collection every 0.8 s, each a 30-ms frame
/// (profile D4565, L11041). A new skeleton or mesh starts the lookups again.
/// </summary>
public sealed class NameIndices
{
    private readonly Dictionary<string, int> _indices = new(StringComparer.Ordinal);
    private ulong _owner;

    /// <summary>The index of a bone of <paramref name="skeleton"/>, or -1 if it has none of that name.</summary>
    /// <param name="skeleton">The skeleton.</param>
    /// <param name="name">The bone's name.</param>
    /// <returns>The bone index.</returns>
    public int Bone(Skeleton3D skeleton, string name)
    {
        Owner(skeleton.GetInstanceId());
        if (!_indices.TryGetValue(name, out var index))
        {
            index = skeleton.FindBone(name);
            _indices[name] = index;
        }

        return index;
    }

    /// <summary>The index of a blend shape of <paramref name="body"/>'s mesh, or -1 if it has none of that name.</summary>
    /// <param name="body">The mesh instance.</param>
    /// <param name="name">The blend shape's name.</param>
    /// <returns>The blend shape index.</returns>
    public int BlendShape(MeshInstance3D body, string name)
    {
        // The indices belong to the mesh: another mesh on the same instance (a new look) is looked up anew.
        Owner(body.Mesh?.GetInstanceId() ?? 0);
        if (!_indices.TryGetValue(name, out var index))
        {
            index = body.FindBlendShapeByName(name);
            _indices[name] = index;
        }

        return index;
    }

    private void Owner(ulong id)
    {
        if (id != _owner)
        {
            _indices.Clear();
            _owner = id;
        }
    }
}
