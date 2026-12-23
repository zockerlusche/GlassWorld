using GlassWorld.Contracts;
using GlassWorld.Game.Prototype.Look;
using GlassWorld.Presentation.World;
using Godot;

namespace GlassWorld.Game.World;

/// <summary>
/// The simple low-poly shapes of the look prototype (D569) as single meshes with vertex colours, one per
/// object look (trees, bushes, stones, water sources, small finds). Sizes are in metres at size factor 1;
/// the colours come from the palette by role (<see cref="ObjectLook.Color"/>). No
/// new assets: primitives and the prototype's cone and rock builders; the rock niche comes as triangles
/// from <see cref="RockNiche"/>. Every vertex carries in CUSTOM2 the direction the ink outline pushes it
/// out along (TL #20750): its normal, or for the flat-shaded rocks the common direction of all corners at
/// its place (<see cref="OutlineHull"/>), so the outline stays one closed skin on the body.
/// Presentation only.
/// </summary>
public static class ObjectShapes
{
    /// <summary>
    /// Builds the mesh of a shape; <paramref name="paint"/> gives the linear colour of a role and
    /// <paramref name="tint"/> the shares of the movable palette colours in it (tint slots 0..3 and 4..7,
    /// each as r, g, b, a; B2-5 R24, R16), stored per vertex in CUSTOM0 and CUSTOM1 for the warm comic shader.
    /// A rock niche takes its measures from <paramref name="niche"/> and gets a second surface: its dark
    /// inside (<see cref="RockNiche.InsideRole"/>), which the view draws unlit.
    /// <paramref name="outlineMitreLimit"/> caps the outline directions of the flat-shaded rocks
    /// (<c>outline_mitre_limit</c> of the object look data); every other part is pushed out along its
    /// own normals by one outline width, exactly as before the directions were there.
    /// </summary>
    public static ArrayMesh Build(ObjectLookShape shape, Func<int, Color> paint, double outlineMitreLimit, Func<int, (Color First, Color More)>? tint = null, RockNicheShape? niche = null)
    {
        ArgumentNullException.ThrowIfNull(paint);
        var tool = new SurfaceTool();
        tool.Begin(Mesh.PrimitiveType.Triangles);
        tool.SetCustomFormat(0, SurfaceTool.CustomFormat.Rgba8Unorm);
        tool.SetCustomFormat(1, SurfaceTool.CustomFormat.Rgba8Unorm);
        tool.SetCustomFormat(2, SurfaceTool.CustomFormat.RgbFloat);
        var parts = new Parts(tool, paint, tint ?? (_ => (new Color(0, 0, 0, 0), new Color(0, 0, 0, 0))), outlineMitreLimit);
        IReadOnlyList<ShapeTriangle> inside = [];

        // The shapes below name a part by its colour role; Parts turns the role into colour and weights.
        Func<int, Color> color = role => new Color(role, 0, 0);
        switch (shape)
        {
            case ObjectLookShape.Conifer_tree:
                parts.Add(new CylinderMesh { TopRadius = 0.32f, BottomRadius = 0.38f, Height = 1.9f, RadialSegments = 6 }, At(0, 0.95f, 0), color(1));
                parts.Add(IslandPiece.Cone(2.0f, 2.3f, 7, Colors.White, 1.5f), Transform3D.Identity, color(0));
                parts.Add(IslandPiece.Cone(1.6f, 2.0f, 7, Colors.White, 2.7f), Transform3D.Identity, color(2));
                parts.Add(IslandPiece.Cone(1.1f, 1.7f, 7, Colors.White, 3.8f), Transform3D.Identity, color(0));
                break;
            case ObjectLookShape.Broadleaf_tree:
                parts.Add(new CylinderMesh { TopRadius = 0.24f, BottomRadius = 0.36f, Height = 2.3f, RadialSegments = 6 }, At(0, 1.15f, 0), color(1));
                parts.Add(Ball(1.7f), At(0, 3.3f, 0, 1, 0.85f, 1), color(0));
                parts.Add(Ball(1.15f), At(0.85f, 3.9f, 0.35f), color(2));
                parts.Add(Ball(1.05f), At(-0.8f, 3.7f, -0.5f), color(0));
                break;
            case ObjectLookShape.Fruit_tree:
                parts.Add(new CylinderMesh { TopRadius = 0.18f, BottomRadius = 0.27f, Height = 1.7f, RadialSegments = 6 }, At(0, 0.85f, 0), color(1));
                parts.Add(Ball(1.35f), At(0, 2.7f, 0, 1, 0.85f, 1), color(0));
                for (var i = 0; i < 8; i++)
                {
                    var a = i * 2.4f;
                    var r = 1.25f;
                    parts.Add(Ball(0.13f, 6, 3), At(Mathf.Cos(a) * r, 2.45f + (0.45f * Mathf.Sin(a * 1.7f)), Mathf.Sin(a) * r), color(2));
                }

                break;
            case ObjectLookShape.Palm_tree:
                for (var i = 0; i < 5; i++)
                {
                    // A gently bent trunk of five pieces.
                    parts.Add(new CylinderMesh { TopRadius = 0.2f - (0.015f * i), BottomRadius = 0.23f - (0.015f * i), Height = 1.0f, RadialSegments = 6 }, At(0.06f * i * i, 0.5f + (0.95f * i), 0), color(1));
                }

                for (var i = 0; i < 7; i++)
                {
                    var a = i * Mathf.Tau / 7;
                    var leaf = new Transform3D(new Basis(Vector3.Up, a) * new Basis(Vector3.Right, 0.35f) * Basis.FromScale(new Vector3(0.45f, 0.1f, 2.0f)), new Vector3(1.0f + (Mathf.Sin(a) * 1.0f), 4.75f, Mathf.Cos(a) * 1.0f));
                    parts.Add(Ball(0.5f), leaf, color(0));
                }

                break;
            case ObjectLookShape.Bush:
                parts.Add(Ball(0.9f), At(0, 0.45f, 0, 1, 0.7f, 1), color(0));
                parts.Add(Ball(0.55f), At(0.55f, 0.35f, 0.25f), color(0));
                break;
            case ObjectLookShape.Berry_bush:
                parts.Add(Ball(0.9f), At(0, 0.45f, 0, 1, 0.7f, 1), color(0));
                for (var i = 0; i < 9; i++)
                {
                    var a = i * 2.4f;
                    parts.Add(Ball(0.14f, 6, 3), At(Mathf.Cos(a) * 0.75f, 0.55f + (0.25f * Mathf.Sin(a * 1.7f)), Mathf.Sin(a) * 0.6f), color(1));
                }

                break;
            case ObjectLookShape.Rock:
                parts.Add(IslandPiece.Rock(7, new Vector3(1.4f, 0.9f, 1.2f), Colors.White), Transform3D.Identity, color(0), closedHull: true);
                break;
            case ObjectLookShape.Rock_niche:
                var triangles = RockNiche.Build(niche ?? throw new InvalidDataException("The shape rock_niche needs the niche measures of its visual."), outlineMitreLimit);
                foreach (var triangle in triangles.Where(t => t.Role != RockNiche.InsideRole))
                {
                    parts.Add(triangle);
                }

                inside = [.. triangles.Where(t => t.Role == RockNiche.InsideRole)];
                break;
            case ObjectLookShape.Stone:
                parts.Add(IslandPiece.Rock(13, new Vector3(0.38f, 0.24f, 0.32f), Colors.White), Transform3D.Identity, color(0), closedHull: true);
                break;
            case ObjectLookShape.Mound:
                // A3239 (GWTL #54985 (2)): a low mound of earth - an ellipsoid whose centre lies on the ground, so its upper half
                // shows (1 x 0.19 x 0.22 of the size; the grave's 1.6 m: 1.6 m long, 0.3 m high, 0.7 m wide - inside the ring of its
                // stones, grave_stones ring_m 0.8). Drawing only. GWTL #55085/#55206/#55313 (B2640): dark earth (role 0) turning
                // softly lighter towards the top (role 1) - no clods (they looked like holes), calm rather than rich.
                parts.Add(Ball(0.5f, 10, 5), At(0, 0, 0, 1f, 0.38f, 0.44f), color(0), closedHull: true, towardsTop: color(1));
                break;
            case ObjectLookShape.Tuft:
                Blades(parts, 0.32f, color(0));
                break;
            case ObjectLookShape.Flower:
                Blades(parts, 0.26f, color(0));
                for (var i = 0; i < 3; i++)
                {
                    var a = i * 2.1f;
                    parts.Add(Ball(0.075f, 6, 3), At(Mathf.Cos(a) * 0.08f, 0.32f + (0.04f * i), Mathf.Sin(a) * 0.08f), color(1));
                }

                break;
            case ObjectLookShape.Mushroom:
                parts.Add(new CylinderMesh { TopRadius = 0.045f, BottomRadius = 0.055f, Height = 0.16f, RadialSegments = 6 }, At(0, 0.08f, 0), color(1));
                parts.Add(new SphereMesh { Radius = 0.15f, Height = 0.15f, IsHemisphere = true, RadialSegments = 8, Rings = 3 }, At(0, 0.15f, 0), color(0));
                break;
            case ObjectLookShape.Pool:
                Pool(parts, color(0), color(1), color(2), color(3));
                break;
            case ObjectLookShape.Spring:
                Spring(parts, color(0), color(1), color(2));
                break;
            case ObjectLookShape.Log:
                var lying = new Basis(Vector3.Forward, Mathf.Pi / 2);
                parts.Add(new CylinderMesh { TopRadius = 0.12f, BottomRadius = 0.13f, Height = 1.0f, RadialSegments = 7 }, new Transform3D(lying, new Vector3(0, 0.12f, 0)), color(0));
                parts.Add(new CylinderMesh { TopRadius = 0.1f, BottomRadius = 0.1f, Height = 0.02f, RadialSegments = 7 }, new Transform3D(lying, new Vector3(0.5f, 0.12f, 0)), color(1));
                parts.Add(new CylinderMesh { TopRadius = 0.1f, BottomRadius = 0.1f, Height = 0.02f, RadialSegments = 7 }, new Transform3D(lying, new Vector3(-0.5f, 0.12f, 0)), color(1));
                break;
            case ObjectLookShape.Fruit:
                parts.Add(Ball(0.1f, 7, 4), At(0, 0.1f, 0), color(0));
                break;
            case ObjectLookShape.Shell:
                parts.Add(new SphereMesh { Radius = 0.11f, Height = 0.11f, IsHemisphere = true, RadialSegments = 8, Rings = 3 }, At(0, 0, 0, 1, 0.45f, 1.2f), color(0));
                break;
            case ObjectLookShape.Litter:
                // A1544 (B2640): a few fallen leaves lying flat, turned this way and that, in two colours. GWTL #56294: each leaf
                // is one flat diamond (a quad turned by 45 degrees and stretched, 2 triangles) instead of a squashed half ball
                // (about 20): from the game camera they read the same, and thousands lie in a forest.
                var flat = new PlaneMesh { Size = new Vector2(0.07f, 0.07f) };
                for (var i = 0; i < 5; i++)
                {
                    var a = i * 2.4f;
                    var r = 0.05f + (0.05f * (i % 3));
                    var basis = new Basis(Vector3.Up, a).Scaled(new Vector3(1, 1, 1.7f)) * new Basis(Vector3.Up, Mathf.Pi / 4);
                    parts.Add(flat, new Transform3D(basis, new Vector3(Mathf.Cos(a) * r, 0.01f, Mathf.Sin(a) * r)), color(i % 2));
                }

                break;
            case ObjectLookShape.Reeds:
                for (var i = 0; i < 6; i++)
                {
                    var a = i * 2.3f;
                    var tilt = new Basis(new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)), 0.12f);
                    var foot = new Vector3(Mathf.Cos(a) * 0.12f, 0, Mathf.Sin(a) * 0.12f);
                    var height = 1.0f + (0.15f * (i % 3));
                    parts.Add(new CylinderMesh { TopRadius = 0.015f, BottomRadius = 0.02f, Height = height, RadialSegments = 4 }, new Transform3D(tilt, foot + (tilt * new Vector3(0, height / 2, 0))), color(0));
                    parts.Add(new CylinderMesh { TopRadius = 0.035f, BottomRadius = 0.035f, Height = 0.18f, RadialSegments = 5 }, new Transform3D(tilt, foot + (tilt * new Vector3(0, height + 0.05f, 0))), color(1));
                }

                break;
            case ObjectLookShape.Flame:
                // A small fire, about 1 m at size factor 1: two crossed pieces of wood (role 2), a bed of
                // embers (role 1) and three flame tongues (role 0). The view draws it self-lit (glow data).
                var across = new Basis(Vector3.Forward, Mathf.Pi / 2);
                parts.Add(new CylinderMesh { TopRadius = 0.05f, BottomRadius = 0.05f, Height = 0.7f, RadialSegments = 6 }, new Transform3D(across.Rotated(Vector3.Up, 0.5f), new Vector3(0, 0.05f, 0)), color(2));
                parts.Add(new CylinderMesh { TopRadius = 0.05f, BottomRadius = 0.05f, Height = 0.7f, RadialSegments = 6 }, new Transform3D(across.Rotated(Vector3.Up, -0.6f), new Vector3(0, 0.09f, 0)), color(2));
                parts.Add(Ball(0.22f, 8, 4), At(0, 0.06f, 0, 1, 0.35f, 1), color(1));
                parts.Add(new CylinderMesh { TopRadius = 0, BottomRadius = 0.2f, Height = 0.75f, RadialSegments = 7 }, At(0, 0.45f, 0), color(0));
                parts.Add(new CylinderMesh { TopRadius = 0, BottomRadius = 0.13f, Height = 0.5f, RadialSegments = 6 }, At(0.12f, 0.33f, 0.06f), color(0));
                parts.Add(new CylinderMesh { TopRadius = 0, BottomRadius = 0.11f, Height = 0.42f, RadialSegments = 6 }, At(-0.1f, 0.29f, -0.08f), color(1));
                break;
            case ObjectLookShape.Cradle:
                // A1394 part 5 (L11190): a round woven basket (role 0) with bedding inside (role 1) - round, so a child lying in it
                // in any direction stays inside; 1 m across at size 1, the bedding's top 0.16 m high (figures.json cradle_rest bed_m,
                // times the size).
                parts.Add(new CylinderMesh { TopRadius = 0.5f, BottomRadius = 0.46f, Height = 0.1f, RadialSegments = 12 }, At(0, 0.05f, 0), color(0));
                parts.Add(new CylinderMesh { TopRadius = 0.44f, BottomRadius = 0.44f, Height = 0.06f, RadialSegments = 12 }, At(0, 0.13f, 0), color(1));
                parts.Add(new TorusMesh { InnerRadius = 0.44f, OuterRadius = 0.52f, Rings = 12, RingSegments = 5 }, At(0, 0.14f, 0, 1, 1.6f, 1), color(0));
                parts.Add(new TorusMesh { InnerRadius = 0.45f, OuterRadius = 0.53f, Rings = 12, RingSegments = 5 }, At(0, 0.24f, 0), color(0));
                break;
            case ObjectLookShape.Marker:
                // Calm and neutral: a low rounded post, nothing that looks like a warning.
                parts.Add(new CylinderMesh { TopRadius = 0.13f, BottomRadius = 0.16f, Height = 0.3f, RadialSegments = 8 }, At(0, 0.15f, 0), color(0));
                parts.Add(Ball(0.13f, 8, 4), At(0, 0.3f, 0), color(0));
                break;
            case ObjectLookShape.None:
                break;
            default:
                throw new InvalidDataException($"No builder for object shape {shape}.");
        }

        tool.Index();
        var mesh = tool.Commit();
        if (inside.Count > 0)
        {
            // The inside as a surface of its own: plain vertex colours, no weights, no outline direction.
            var dark = new SurfaceTool();
            dark.Begin(Mesh.PrimitiveType.Triangles);
            foreach (var triangle in inside)
            {
                // Godot treats clockwise triangles as front faces: a, c, b.
                foreach (var p in new[] { triangle.A, triangle.C, triangle.B })
                {
                    dark.SetColor(paint(triangle.Role));
                    dark.SetNormal(ToVector(triangle.Normal));
                    dark.AddVertex(ToVector(p));
                }
            }

            dark.Index();
            dark.Commit(mesh);
        }

        return mesh;
    }

    private static Vector3 ToVector(Point3 p) => new((float)p.X, (float)p.Y, (float)p.Z);

    /// <summary>Irregular outline of a spring pool: radius factor per corner.</summary>
    private static readonly float[] PoolOutline = [1.0f, 0.86f, 0.95f, 0.8f, 0.92f, 1.0f, 0.84f, 0.9f, 0.97f];

    /// <summary>
    /// A spring (W1724): a small heap of low-poly stones a stream comes out of, on the ground plane y = 0
    /// that the placement tilts to the slope and turns against the flow. The big stones stand in a
    /// horseshoe at the uphill side (local +x) with one more lying on top of them; the horseshoe opens
    /// downhill (local -x), where the water wells up between the stones and runs off into the stream band,
    /// which starts under the heap (the origin). Two pebbles lie beside the run. No pond, no rim.
    /// Colour roles: stone, darker stone, water.
    /// </summary>
    private static void Spring(Parts parts, Color stone, Color dark, Color water)
    {
        // The water between the stones: a low fan, wide under the heap and narrow where the band takes over.
        Vector3[] rim =
        [
            new(0.3f, 0.03f, -0.2f), new(0.36f, 0.03f, 0.02f), new(0.28f, 0.03f, 0.22f), new(0.02f, 0.025f, 0.24f),
            new(-0.42f, 0.015f, 0.13f), new(-0.42f, 0.015f, -0.13f), new(0f, 0.025f, -0.24f),
        ];
        var well = new Vector3(0.08f, 0.035f, 0);
        for (var i = 0; i < rim.Length; i++)
        {
            parts.Triangle(well, rim[i], rim[(i + 1) % rim.Length], water);
        }

        // Angle from uphill, distance from the origin, lift, size: the back of the horseshoe, its flanks
        // beside the run, one stone on top, two pebbles further down.
        (float Angle, float Radius, float Lift, Vector3 Size, bool Dark)[] stones =
        [
            (0.05f, 0.44f, 0f, new Vector3(0.5f, 0.36f, 0.42f), false), (0.95f, 0.46f, 0f, new Vector3(0.4f, 0.27f, 0.34f), true),
            (-0.9f, 0.45f, 0f, new Vector3(0.38f, 0.25f, 0.33f), false), (1.8f, 0.42f, 0f, new Vector3(0.3f, 0.19f, 0.26f), false),
            (-1.75f, 0.41f, 0f, new Vector3(0.29f, 0.18f, 0.25f), true), (0.35f, 0.3f, 0.2f, new Vector3(0.32f, 0.2f, 0.28f), true),
            (2.55f, 0.56f, 0f, new Vector3(0.16f, 0.09f, 0.13f), false), (-2.6f, 0.58f, 0f, new Vector3(0.14f, 0.08f, 0.12f), true),
        ];
        for (var i = 0; i < stones.Length; i++)
        {
            var (angle, radius, lift, size, darker) = stones[i];
            var place = new Vector3(Mathf.Cos(angle) * radius, lift - (size.Y * 0.3f), Mathf.Sin(angle) * radius);
            parts.Add(IslandPiece.Rock(51 + i, size, Colors.White), new Transform3D(new Basis(Vector3.Up, angle * 1.3f), place), darker ? dark : stone, closedHull: true);
        }
    }

    /// <summary>
    /// A small natural pond (D576, TL #20085: recognisable as water; a drinking place in a hollow or at a
    /// lake - a spring at the head of a stream is <see cref="Spring"/>), drawn on the ground plane y = 0
    /// that the placement tilts to the slope: an irregular low-poly water patch lying a little below a low
    /// rim in the colour of the bank (W1724: no ring of its own colour), uneven stones half sunk around the
    /// rim (larger at the uphill side, local +x) and two clumps of reeds at the downhill edge. Nothing
    /// reaches below the ground, no basin. Colour roles: water, stone, bank, reed.
    /// </summary>
    private static void Pool(Parts parts, Color water, Color stone, Color bank, Color reed)
    {
        const float Water = 0.018f, Lip = 0.026f, Rim = 0.004f, Inner = 0.5f, Outer = 0.64f;
        var n = PoolOutline.Length;
        static Vector3 Edge(int i, float radius, float y)
        {
            var n = PoolOutline.Length;
            var a = i % n * Mathf.Tau / n;
            return new Vector3(Mathf.Cos(a) * radius * PoolOutline[i % n] * 0.85f, y, Mathf.Sin(a) * radius * PoolOutline[i % n] * 1.1f);
        }

        for (var i = 0; i < n; i++)
        {
            // Water fan, its edge tucked under the lip; the rim slopes from the lip down to the ground.
            parts.Triangle(new Vector3(0, Water, 0), Edge(i, Inner * 1.02f, Water), Edge(i + 1, Inner * 1.02f, Water), water);
            parts.Triangle(Edge(i, Inner, Lip), Edge(i, Outer, Rim), Edge(i + 1, Outer, Rim), bank);
            parts.Triangle(Edge(i, Inner, Lip), Edge(i + 1, Outer, Rim), Edge(i + 1, Inner, Lip), bank);
            parts.Triangle(Edge(i, Inner, Water), Edge(i, Inner, Lip), Edge(i + 1, Inner, Lip), bank);
            parts.Triangle(Edge(i, Inner, Water), Edge(i + 1, Inner, Lip), Edge(i + 1, Inner, Water), bank);
        }

        // Uneven stones half sunk around the rim: the larger ones at the uphill side where the water rises.
        (float Angle, float Radius, Vector3 Size)[] stones =
        [
            (-0.55f, 0.6f, new Vector3(0.2f, 0.12f, 0.16f)), (0.05f, 0.66f, new Vector3(0.26f, 0.16f, 0.2f)), (0.6f, 0.58f, new Vector3(0.15f, 0.1f, 0.13f)),
            (1.35f, 0.66f, new Vector3(0.12f, 0.08f, 0.1f)), (2.2f, 0.64f, new Vector3(0.1f, 0.07f, 0.09f)), (3.6f, 0.66f, new Vector3(0.11f, 0.07f, 0.1f)),
            (4.5f, 0.62f, new Vector3(0.13f, 0.08f, 0.11f)), (5.2f, 0.64f, new Vector3(0.1f, 0.06f, 0.09f)),
        ];
        for (var i = 0; i < stones.Length; i++)
        {
            var (angle, radius, size) = stones[i];
            var place = new Vector3(Mathf.Cos(angle) * radius, -size.Y * 0.35f, Mathf.Sin(angle) * radius);
            parts.Add(IslandPiece.Rock(31 + i, size, Colors.White), new Transform3D(new Basis(Vector3.Up, angle * 1.7f), place), stone, closedHull: true);
        }

        // Two clumps of reeds at the downhill edge, so the pool reads as "water here" from afar.
        foreach (var (angle, count) in new[] { (2.75f, 5), (3.95f, 4) })
        {
            var centre = new Vector3(Mathf.Cos(angle) * 0.62f, 0, Mathf.Sin(angle) * 0.7f);
            for (var i = 0; i < count; i++)
            {
                var a = (i * 2.3f) + angle;
                var tilt = new Basis(new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)), 0.15f);
                var foot = centre + new Vector3(Mathf.Cos(a) * 0.07f, 0, Mathf.Sin(a) * 0.07f);
                var height = 0.45f + (0.1f * (i % 3));
                parts.Add(new CylinderMesh { TopRadius = 0.008f, BottomRadius = 0.014f, Height = height, RadialSegments = 4 }, new Transform3D(tilt, foot + (tilt * new Vector3(0, height / 2, 0))), reed);
            }
        }
    }

    /// <summary>
    /// A2806 PR4: one mesh from free pieces, each with its own colour (an animal of look/creatures.json), carrying the outline
    /// directions like every other shape, so the same ink hull draws around it.
    /// </summary>
    public static ArrayMesh BuildPieces(IReadOnlyList<(Mesh Mesh, Transform3D At, Color Color)> pieces, double outlineMitreLimit)
    {
        ArgumentNullException.ThrowIfNull(pieces);
        var tool = new SurfaceTool();
        tool.Begin(Mesh.PrimitiveType.Triangles);
        tool.SetCustomFormat(0, SurfaceTool.CustomFormat.Rgba8Unorm);
        tool.SetCustomFormat(1, SurfaceTool.CustomFormat.Rgba8Unorm);
        tool.SetCustomFormat(2, SurfaceTool.CustomFormat.RgbFloat);
        var parts = new Parts(tool, role => pieces[role].Color, _ => (new Color(0, 0, 0, 0), new Color(0, 0, 0, 0)), outlineMitreLimit);
        for (var i = 0; i < pieces.Count; i++)
        {
            parts.Add(pieces[i].Mesh, pieces[i].At, new Color(i, 0, 0));
        }

        tool.Index();
        return tool.Commit();
    }

    private static SphereMesh Ball(float radius, int segments = 8, int rings = 4) =>
        new() { Radius = radius, Height = radius * 2, RadialSegments = segments, Rings = rings };

    private static Transform3D At(float x, float y, float z, float sx = 1, float sy = 1, float sz = 1) =>
        new(Basis.FromScale(new Vector3(sx, sy, sz)), new Vector3(x, y, z));

    /// <summary>A small tuft of four blades (as the prototype's grass tufts).</summary>
    private static void Blades(Parts parts, float height, Color color)
    {
        for (var i = 0; i < 4; i++)
        {
            var a = (i * 1.3f) - 2f;
            var lean = new Vector3(Mathf.Sin(a) * 0.12f, 0, Mathf.Cos(a) * 0.05f);
            var side = new Vector3(Mathf.Cos(a), 0, -Mathf.Sin(a)) * 0.04f;
            var tip = new Vector3(0, height + (0.08f * (i % 2)), 0) + lean;
            parts.Triangle(-side, side, tip, color);
            parts.Triangle(side, -side, tip, color);
        }
    }

    /// <summary>
    /// Appends meshes with one colour each into one surface. The colour argument carries the colour role in
    /// its red channel; every vertex gets the role's colour, its seasonal weights and its outline direction.
    /// </summary>
    private sealed class Parts(SurfaceTool tool, Func<int, Color> paint, Func<int, (Color First, Color More)> tint, double outlineMitreLimit)
    {
        /// <summary>
        /// Appends a mesh. With <paramref name="closedHull"/> (a flat-shaded stone) the outline directions
        /// are the common ones of all corners at a place, so the ink hull does not fall apart into loose
        /// faces; otherwise every vertex is pushed out along its own normal. A3239: with <paramref name="towardsTop"/> its colour
        /// turns softly into that role's from the ground up to its highest point (the season's weights stay the first role's).
        /// </summary>
        public void Add(Mesh mesh, Transform3D transform, Color role, bool closedHull = false, Color? towardsTop = null)
        {
            var (color, weights) = Role(role);
            var arrays = mesh.SurfaceGetArrays(0);
            var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var normals = arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
            var indexArray = arrays[(int)Mesh.ArrayType.Index];
            var indices = indexArray.VariantType == Variant.Type.Nil ? [.. Enumerable.Range(0, vertices.Length)] : indexArray.AsInt32Array();
            var normalBasis = transform.Basis.Inverse().Transposed();
            var placed = new Vector3[indices.Length];
            var turned = new Vector3[indices.Length];
            for (var k = 0; k < indices.Length; k++)
            {
                var i = indices[k];
                placed[k] = transform * vertices[i];
                turned[k] = normals.Length > i ? (normalBasis * normals[i]).Normalized() : Vector3.Up;
            }

            var hull = closedHull
                ? OutlineHull.Directions([.. placed.Select(ToPoint)], [.. turned.Select(ToPoint)], outlineMitreLimit)
                : null;
            // L11974: the gradient over what shows above the ground (the mound's lower half lies under it), and only part way to
            // the top colour - the earth stays darkish (GWTL #55313: a clear step, no flat colour).
            var (low, high) = placed.Length == 0 ? (0f, 0f) : (Math.Max(0f, placed.Min(p => p.Y)), placed.Max(p => p.Y));
            var top = towardsTop is { } t ? Role(t).Color : color;
            for (var k = 0; k < indices.Length; k++)
            {
                var share = high > low ? 0.85f * Mathf.SmoothStep(0f, 1f, Math.Max(0f, placed[k].Y - low) / (high - low)) : 0f;
                Vertex(placed[k], turned[k], hull is null ? turned[k] : ToVector(hull[k]), color.Lerp(top, share), weights);
            }
        }

        /// <summary>Appends a triangle that was built without Godot (counter-clockwise seen from its normal), with its own outline directions.</summary>
        public void Add(ShapeTriangle triangle)
        {
            var (color, weights) = Role(new Color(triangle.Role, 0, 0));
            var normal = ToVector(triangle.Normal);

            // Godot treats clockwise triangles as front faces: a, c, b.
            Vertex(ToVector(triangle.A), normal, ToVector(triangle.HullA), color, weights);
            Vertex(ToVector(triangle.C), normal, ToVector(triangle.HullC), color, weights);
            Vertex(ToVector(triangle.B), normal, ToVector(triangle.HullB), color, weights);
        }

        public void Triangle(Vector3 a, Vector3 b, Vector3 c, Color role)
        {
            var (color, weights) = Role(role);
            var normal = (c - a).Cross(b - a).Normalized();
            foreach (var p in new[] { a, b, c })
            {
                Vertex(p, normal, normal, color, weights);
            }
        }

        private void Vertex(Vector3 position, Vector3 normal, Vector3 hull, Color color, (Color First, Color More) weights)
        {
            tool.SetColor(color);
            tool.SetCustom(0, weights.First);
            tool.SetCustom(1, weights.More);
            tool.SetCustom(2, new Color(hull.X, hull.Y, hull.Z));
            tool.SetNormal(normal);
            tool.AddVertex(position);
        }

        private static Point3 ToPoint(Vector3 v) => new(v.X, v.Y, v.Z);

        private (Color Color, (Color First, Color More) Weights) Role(Color role)
        {
            var index = (int)MathF.Round(role.R);
            return (paint(index), tint(index));
        }
    }
}
