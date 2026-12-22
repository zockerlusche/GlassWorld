using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Game.Prototype.Look;
using GlassWorld.Game.World;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation.View;
using Godot;
using AnimationLibrary = GlassWorld.Contracts.AnimationLibrary;

namespace GlassWorld.Game;

/// <summary>
/// Island mode of the main game (TL decision #19505): the generated island (IslandView), one FigureView
/// per inhabitant (births and deaths followed from the snapshots), the core's objects (ObjectsView) and
/// the island camera (CameraRig) driven by the observer (ObserverFocus) until the player takes it. The UI
/// anchors to the figures' head anchors; the gift ray meets the drawn ground. Presentation only: it reads
/// snapshots and never writes core state. The placeholder look stays the fallback (content/look/world.json).
/// </summary>
public partial class WorldPresenter
{
    private const string HeadAnchorName = "HeadAnchor";

    /// <summary>Size of the plain ground under the placeholder world (centred at the origin); the camera stays over it.</summary>
    private static readonly (float Width, float Depth) PlaceholderGroundM = (400, 120);

    private readonly Dictionary<string, Node3D> _islandNodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FigureView> _islandFigures = new(StringComparer.Ordinal);
    private readonly HashSet<string> _islandReported = new(StringComparer.Ordinal);

    // A3141 (B9 R23): who rides a floating thing out on the water now - drawn sitting on it, above the surface.
    private readonly HashSet<string> _afloat = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string CraftId, string TypeId)> _riding = new(StringComparer.Ordinal);
    private string _contentDirectory = string.Empty;
    private LookWorld? _look;
    private IslandView? _islandView;
    private ObjectsView? _objectsView;
    private LookGraveStones? _graveLook; // A1394 part 6a
    private ICollection<LookThingMark>? _markLooks; // A1394 part 6b
    private Dictionary<string, Color>? _markColors;
    private static readonly Shader MarkShader = GD.Load<Shader>("res://shaders/thing_mark.gdshader");
    private readonly Dictionary<string, (MeshInstance3D Node, Transform3D Home)> _thingMarks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Node3D Node, int Shown)> _graveStones = new(StringComparer.Ordinal);

    // The inventions drawn from their building plans (A1375): built things and building sites.
    private Build.InventionsView? _inventionsView;
    private double _thingFocusM = 10;
    private Contracts.LookFocus? _focusLook;
    private Color _focusColor = Colors.White;
    private MeshInstance3D? _focusRing;
    // A1796: calm place marks at things just built, one per thing (the camera stays where it is).
    private readonly Dictionary<string, MeshInstance3D> _marks = new(StringComparer.Ordinal);
    private GrassView? _grassView;
    private AmbientFaunaView? _faunaView;
    private CreatureView? _creatureView;
    private Presentation.Audio.HourTime? _livingAt;
    private IReadOnlyList<SoundForAnimal>? _living;
    private CloudCover? _cover;
    private NatureLook? _nature;
    private string _seasonSeen = string.Empty;
    private Simulation.Weather.WeatherReading? _weatherSeen;
    private string? _epochSeen;
    private Simulation.Map.TideReading? _tideSeen;
    private CameraRig? _rig;
    private FigureShared? _figureShared;
    private LookFigures? _figuresLook;

    // A1394 part 5 (A3157): how the little children rest now (cradle, lap, where they are) and which stages lie in a cradle.
    private readonly Dictionary<string, BabyRestPlace> _rests = new(StringComparer.Ordinal);
    private string[] _cradleStages = [];
    private readonly Dictionary<string, MeshInstance3D> _blankets = new(StringComparer.Ordinal);
    private IReadOnlyList<ShelterStay> _stays = []; // A1394 part 5 (A3158): inside a shelter before a birth
    private readonly HashSet<string> _inside = new(StringComparer.Ordinal);
    private BirthNight? _birthNight; // A1394 part 5: the light turns towards the night at a birth
    private int _birthsSeen = -1;
    private readonly Dictionary<string, (Node3D Node, string Thing, double X, double Z)> _departed = new(StringComparer.Ordinal); // A1394 part 4
    private readonly Dictionary<string, (MeshInstance3D Disc, StandardMaterial3D Material, double Share, double? DiedAt)> _restLights = new(StringComparer.Ordinal);
    private LookAppearance? _appearanceLook;

    // A1394 (B9 R28): what each figure was built from - a new appearance (another life stage) builds it again, calmly.
    private FigureRebuild _rebuild = new(null);
    private ObserverFocus? _observer;
    private Func<double, double, double> _ground = (_, _) => 0;
    private double _seaLevelM = double.NegativeInfinity;

    /// <summary>A3144: the process frame nature last stepped in, and how often it stepped twice in one frame.</summary>
    private (ulong Frame, int Twice) _natureStep = (ulong.MaxValue, 0);
    private float _cellM = 1;
    private long _bareSeen = -1; // A1385: the core's BareVersion last shown
    private GlassWorld.Game.World.WritingView? _writingView; // A1356: marks above written things

    /// <summary>A1356: the look of written things (thresholds of the legibility words), null before an island.</summary>
    public LookWriting? WritingLookData { get; private set; }
    private Color _bareColor = Colors.Tan;
    private readonly List<int> _groups = [];
    private readonly Dictionary<int, List<Node3D>> _groupMembers = [];
    private int? _observedGroup;
    private bool _wasObserving;
    private double _speedSeen = double.NaN;
    private readonly PlaybackFreeze _freeze = new();
    private readonly List<Vector3> _fadeFor = [];
    private List<Seat>? _seats;
    private (Godot.Environment? Environment, DirectionalLight3D? Sun, Color SunColor, float SunEnergy, Vector3 SunRotation, bool SunShadow, float SunShadowOpacity, DirectionalLight3D.ShadowMode SunShadowMode, float SunShadowDistance, List<Node3D> Hidden)? _restore;
    private QualityPlan? _quality;
    private (LookDaylight Data, DirectionalLight3D Sun, Godot.Environment Environment, DaylightMix? Fixed)? _daylight;
    private DaylightMix? _daylightShown;
    private WeatherSky? _skyShown;

    /// <summary>How this world is drawn (island when it has an island map).</summary>
    public WorldLookMode Mode { get; private set; } = WorldLookMode.Placeholder;

    /// <summary>The island camera in island mode, else null.</summary>
    public CameraRig? Rig => _rig;

    /// <summary>Island mode: objects drawn now (0 in placeholder mode).</summary>
    public int ObjectsDrawn => _objectsView?.Drawn ?? 0;

    /// <summary>
    /// A1791 (review GW3 #527): how far a click may lie from a thing to mean it, or null when it cannot be picked - a type
    /// the island does not draw (sea water, shape none) or a thing carried in a hand (drawn by the figure). A drawn
    /// invention reaches to half its shown extent, at least <paramref name="leastM"/>.
    /// </summary>
    public double? PickRadius(GlassWorld.Simulation.Objects.WorldObject thing, double leastM, IReadOnlySet<string> carried)
    {
        ArgumentNullException.ThrowIfNull(thing);
        ArgumentNullException.ThrowIfNull(carried);
        if (carried.Contains(thing.Id))
        {
            return null;
        }

        if (_inventionsView?.ShownExtent(thing.Id) is > 0 and var extent)
        {
            return Math.Max(leastM, extent / 2);
        }

        return _objectsView is { } view && view.Looks.For(thing.TypeId).Shape == GlassWorld.Contracts.ObjectLookShape.None ? null : leastM;
    }

    /// <summary>
    /// Mesh and material of an object type as the world draws it (for the dream images of the night scene,
    /// B2579: "das vorhandene Symbol des Objekt-Typs"); null in the placeholder world or for a type without a shape.
    /// </summary>
    public (Mesh Mesh, Material Material)? ShapeOfType(string typeId) =>
        _objectsView is { } view ? view.LayerOf(view.Looks.For(typeId).VisualId) : null;

    /// <summary>The inhabitant the player chose (the camera follows it), or null - for the debug view's knowledge (A1402).</summary>
    public string? ChosenInhabitant => _observer?.Chosen;

    /// <summary>Island mode: number of figures with the real figure model.</summary>
    public int FigureViews => _islandFigures.Count;

    /// <summary>Island mode: grass and small plants drawn in detail levels (0 in placeholder mode).</summary>
    public int GrassPlants => _grassView?.Plants ?? 0;

    /// <summary>Island mode: ground chunks of the island view.</summary>
    public int GroundChunks => _islandView?.GroundChunks ?? 0;

    /// <summary>Ground height in metres at (x, z): the drawn island ground, 0 on the placeholder.</summary>
    public float GroundHeight(double x, double z) => (float)_ground(x, z);

    /// <summary>
    /// Island mode: why a gift may not lie at a ground point (water, off the island) as a reason key, or
    /// null if it may (always null on the placeholder). The screen shows the reason and sends nothing.
    /// </summary>
    public string? GiftRefusal(Vector3 point) =>
        Mode == WorldLookMode.Island && _host?.Map is { } map
            ? GiftSpot.Refusal(map.Map, _cellM, point.X, point.Z, _ground(point.X, point.Z), _seaLevelM)
            : null;

    /// <summary>
    /// Island mode: where the sound mix listens (the point the camera looks at, on the ground), how far out the
    /// camera is zoomed (0..1) and, while it follows an inhabitant, how far the picture reaches around it - beyond
    /// that nothing is heard (B2605, B8 R7); null on the placeholder (the camera itself listens there).
    /// </summary>
    public (Simulation.Objects.Position Listener, double Zoom, double? LimitM)? Hearing()
    {
        if (_rig is null)
        {
            return null;
        }

        var size = GetViewport().GetVisibleRect().Size;
        double? limit = _rig.Model.Following && size.Y > 0 ? _rig.Model.SeenRadiusM(size.X / size.Y) : null;
        return (new Simulation.Objects.Position(_rig.Model.Target.X, _rig.Model.Target.Z), _rig.Model.ZoomShare, limit);
    }

    /// <summary>
    /// Where the question marks of an inhabitant hang: below the head anchor at the island's label height,
    /// or on the placeholder figure at <paramref name="placeholderHeightM"/>. Null without a figure.
    /// </summary>
    public (Node3D Parent, float HeightM, float? PixelSizeM)? MarkAnchor(string inhabitantId, float placeholderHeightM)
    {
        if (GetNodeOrNull<Node3D>(inhabitantId) is not { } figure)
        {
            return null;
        }

        if (Mode == WorldLookMode.Island && _look is not null && figure.GetNodeOrNull<Node3D>(HeadAnchorName) is { } head)
        {
            return (head, (float)_look.Labels.QuestionAboveHeadM, (float)_look.Labels.PixelSizeM);
        }

        return (figure, placeholderHeightM, null);
    }

    /// <summary>
    /// Portrait only (A1682, D957 v4 step 1): a fresh copy of an inhabitant's figure as it looks now, built like the
    /// one in the world but never added to it (no motion, no seats), for a still picture rendered once. Null on the
    /// placeholder world, without an appearance, or when the figure cannot be built (the portrait then shows a letter).
    /// </summary>
    public Node3D? PortraitFigure(string inhabitantId)
    {
        if (Mode != WorldLookMode.Island || _host is null || _figuresLook is null || _appearanceLook is null)
        {
            return null;
        }

        var inhabitant = DrawnSnapshot().Inhabitants.FirstOrDefault(i => i.Id == inhabitantId);
        if (inhabitant?.Appearance is not { } appearance)
        {
            return null;
        }

        try
        {
            var spec = FigureSpec.From(appearance, inhabitant.Sex, _figuresLook, _appearanceLook);
            return FigureFactory.Build(FigureLook.From(spec), GD.Load<Shader>("res://shaders/figure_comic.gdshader"), null).Root;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            GD.PushWarning($"PORTRAIT_NO_FIGURE {inhabitantId}: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// The point of a figure a click is measured against: on the island between feet and head anchor (data
    /// share), on the placeholder the figure's centre. Null without a figure.
    /// </summary>
    public Vector3? PickPoint(string inhabitantId)
    {
        if (GetNodeOrNull<Node3D>(inhabitantId) is not { } figure || !figure.IsInsideTree())
        {
            return null;
        }

        if (Mode == WorldLookMode.Island && _look is not null && figure.GetNodeOrNull<Node3D>(HeadAnchorName) is { } head)
        {
            return figure.GlobalPosition.Lerp(head.GlobalPosition, (float)_look.PickHeightShare);
        }

        return figure.GlobalPosition;
    }

    /// <summary>
    /// The ground point under a screen position: on the island the first crossing with the drawn ground
    /// (TerrainMesher.GroundHeight), on the placeholder the plane y = 0. Null if the camera looks away.
    /// </summary>
    public Vector3? GroundPoint(Camera3D camera, Vector2 screen)
    {
        ArgumentNullException.ThrowIfNull(camera);
        var from = camera.ProjectRayOrigin(screen);
        var direction = camera.ProjectRayNormal(screen);
        if (Mode != WorldLookMode.Island || _look is null)
        {
            return Math.Abs(direction.Y) < 1e-6f ? null : from + (direction * (-from.Y / direction.Y));
        }

        var ray = _look.GroundRay;
        // The ray meets the sea surface where it lies above the ground, so a click on the sea lands where
        // the player sees it (the screen then refuses it, GiftRefusal).
        var hit = GroundRay.Hit(new Point3(from.X, from.Y, from.Z), new Point3(direction.X, direction.Y, direction.Z), GiftSpot.Surface(_ground, _seaLevelM), ray.StepM, ray.MaxDistanceM, ray.RefineSteps);
        return hit is { } p ? new Vector3((float)p.X, (float)p.Y, (float)p.Z) : null;
    }

    /// <summary>The player clicked a figure in the world: the camera follows it.</summary>
    public void ChooseFigure(string inhabitantId)
    {
        if (_rig is null || _observer is null || (!_islandNodes.ContainsKey(inhabitantId) && !_figures.ContainsKey(inhabitantId)))
        {
            return;
        }

        _observer.Choose(inhabitantId);
        _rig.FollowFigure(inhabitantId);
    }

    /// <summary>The player clicked into empty ground: the camera stops following and stays.</summary>
    public void ClickedGround()
    {
        if (_rig is null || _observer is null)
        {
            return;
        }

        _observer.PlayerTookCamera(_clock);
        _rig.Model.StopFollowing();
    }

    /// <summary>
    /// A1684 (D1114): the camera goes to a thing by its object id and a calm ring on the ground marks it, fading over
    /// the look's seconds. False when the thing is gone or there is no island camera.
    /// </summary>
    public bool FocusThing(string objectId)
    {
        if (_host is null || !_host.Objects.TryGet(objectId, out var thing) || !LookAtThing(thing.Position.X, thing.Position.Z))
        {
            return false;
        }

        _focusRing?.QueueFree();
        _focusRing = null;
        if (_focusLook is not { } look)
        {
            return true;
        }

        MeshInstance3D? ring = null;
        ring = Ring(objectId, thing.Position.X, thing.Position.Z, look, look.Seconds, () =>
        {
            if (_focusRing == ring)
            {
                _focusRing = null;
            }
        });
        _focusRing = ring;
        return true;
    }

    /// <summary>
    /// A1796 (D1114, Marcel 15a): an event of the look's mark kinds leaves the calm ring at its thing, where it is, for
    /// the look's mark seconds - the camera stays. False when the event is no such kind or its thing is not in the world.
    /// </summary>
    public bool MarkThing(Simulation.Inhabitants.WorldEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (_host is null || _focusLook is not { MarkEvents: { } kinds } look || !kinds.Contains(e.Kind)
            || e.TargetId is not { Length: > 0 } id || !_host.Objects.TryGet(id, out var thing))
        {
            return false;
        }

        if (_marks.Remove(id, out var old) && IsInstanceValid(old))
        {
            old.QueueFree();
        }

        MeshInstance3D? mark = null;
        mark = Ring(id, thing.Position.X, thing.Position.Z, look, look.MarkSeconds ?? look.Seconds, () =>
        {
            if (_marks.TryGetValue(id, out var now) && now == mark)
            {
                _marks.Remove(id);
            }
        });
        _marks[id] = mark;
        return true;
    }

    /// <summary>The calm ring on the ground around a thing, fading over <paramref name="seconds"/>; <paramref name="gone"/> runs when it is gone.</summary>
    private MeshInstance3D Ring(string objectId, double x, double z, Contracts.LookFocus look, double seconds, Action gone)
    {
        var radius = (float)InventionLooks.FocusRadiusM(_inventionsView?.ShownExtent(objectId) ?? 0, look.RadiusM, look.MarginM);
        var material = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = _focusColor,
        };
        var ring = new MeshInstance3D
        {
            Name = "FocusRing",
            Mesh = new TorusMesh { InnerRadius = Math.Max(0.01f, radius - (float)look.WidthM), OuterRadius = radius },
            MaterialOverride = material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Position = new Vector3((float)x, (float)_ground(x, z) + 0.05f, (float)z),
        };
        AddChild(ring);
        var fade = CreateTween();
        fade.TweenProperty(material, "albedo_color:a", 0f, seconds);
        fade.TweenCallback(Callable.From(() =>
        {
            if (IsInstanceValid(ring))
            {
                gone();
                ring.QueueFree();
            }
        }));
        return ring;
    }

    /// <summary>
    /// A1385 (A1380 N2): overused field cells show bare ground; rebuilt only when the core's BareVersion moved (review
    /// GW3 #533), so a world without overuse costs nothing here.
    /// </summary>
    private void ShowBareGround()
    {
        if (_host?.Map is not { Overuse: { } overuse } map || _islandView is null || _nature?.Data.Bare is not { } bare || map.BareVersion == _bareSeen)
        {
            return;
        }

        _bareSeen = map.BareVersion;
        var width = (int)Math.Ceiling(map.Map.WidthCells * _cellM / overuse.CellM);
        var depth = (int)Math.Ceiling(map.Map.DepthCells * _cellM / overuse.CellM);
        _islandView.ShowBare(BareGround.Mask(width, depth, map.BareCells), width, depth, overuse.CellM, _bareColor, bare.Strength);
    }

    /// <summary>A1356 (B8-11): the written things of the world, with their marks (redrawn only when they changed).</summary>
    private void ShowWriting()
    {
        if (_host is null || _writingView is null)
        {
            return;
        }

        var texts = new List<(string, string, double, double, double)>();
        foreach (var text in _host.Writing.Capture())
        {
            if (_host.Objects.TryGet(text.ObjectId, out var carrier))
            {
                texts.Add((text.ObjectId, text.MediumId, text.Legibility, carrier.Position.X, carrier.Position.Z));
            }
        }

        _writingView.Refresh(texts);
    }

    /// <summary>A1715: the camera goes to a thing at (x, z), at the look's distance for things.</summary>
    public bool LookAtThing(double x, double z) => LookAt(x, z, _thingFocusM);

    /// <summary>Check runs only (A1578): the cloud cover shows at least this share of the island as seen (permille).</summary>
    public void ShowCoverForShots(int permille) => _cover?.ShowShare(permille);

    /// <summary>
    /// Check runs (A1375): the camera looks at a spot of the island from <paramref name="distanceM"/>, as if the
    /// player had taken it (the observer stands back). False on the placeholder.
    /// </summary>
    public bool LookAt(double x, double z, double distanceM)
    {
        if (_rig is null || _observer is null)
        {
            return false;
        }

        _observer.PlayerTookCamera(_clock);
        _rig.Model.StopFollowing();
        _rig.Model.Set(x, z, _rig.Model.Yaw, distanceM);
        _rig.Apply();
        return true;
    }

    /// <summary>
    /// Check runs only (A1712; the game itself never calls it): the camera looks at a spot from a given direction, distance and pitch, as if the player had
    /// taken it - for pictures across a cover. False on the placeholder.
    /// </summary>
    public bool LookFrom(double x, double z, double yawDeg, double distanceM, double pitchDeg)
    {
        if (_rig is null || _observer is null)
        {
            return false;
        }

        _observer.PlayerTookCamera(_clock);
        _rig.Model.StopFollowing();
        _rig.Model.SetClose(x, z, yawDeg, distanceM, pitchDeg); // A19: a close picture may come nearer than the player
        _rig.Apply();
        return true;
    }

    /// <summary>
    /// Check runs only (A3128): the cloud cover over unexplored land shown or hidden - the animal lineup is a look at the
    /// shapes, not at what the inhabitants have seen (L10829: the row stood under the cover). Presentation only.
    /// </summary>
    public void CoverForShots(bool shown)
    {
        if (_cover is not null)
        {
            _cover.Visible = shown;
        }
    }

    /// <summary>Check runs only (A3125): every animal species standing in a row instead of the core's animals (null: back). False without animals.</summary>
    public bool CreatureLineup(IReadOnlyList<GlassWorld.Simulation.View.CreatureSnapshot>? lineup)
    {
        if (_creatureView is null)
        {
            return false;
        }

        _creatureView.Lineup(lineup);
        return true;
    }

    /// <summary>
    /// Check runs only (A1394, GWTL #52890): figures built from the given appearance records standing still at the given
    /// places, facing +z (the camera of the moment looks from there) - the age stages of one inhabitant side by side. Null
    /// clears the row. Never touches the core. False on the placeholder world or when a figure cannot be built.
    /// </summary>
    public bool FigureLineup(IReadOnlyList<(GlassWorld.Simulation.Inhabitants.Appearance Look, string Sex, double X, double Z)>? row)
    {
        foreach (var node in _lineup)
        {
            node.QueueFree();
        }

        _lineup.Clear();
        if (row is null)
        {
            return true;
        }

        if (_figuresLook is null || _appearanceLook is null)
        {
            return false;
        }

        var shader = GD.Load<Shader>("res://shaders/figure_comic.gdshader");
        foreach (var (look, sex, x, z) in row)
        {
            var root = FigureFactory.Build(FigureLook.From(FigureSpec.From(look, sex, _figuresLook, _appearanceLook)), shader, null).Root;
            root.Name = "Lineup" + _lineup.Count;
            root.Position = new Vector3((float)x, GroundHeight(x, z), (float)z);
            AddChild(root);
            _lineup.Add(root);
        }

        return true;
    }

    private readonly List<Node3D> _lineup = [];

    /// <summary>Check runs (A1542): hands an event straight to one figure's expression layer (presentation only); the shown expression's id, else null.</summary>
    public string? ExpressFor(string inhabitantId, string kind, string? detail, string? outcome = null) =>
        _islandFigures.TryGetValue(inhabitantId, out var figure) ? figure.Express(kind, detail, outcome)?.Id : null;

    /// <summary>Screenshot runs: a close view of one inhabitant (island: the rig follows it near). False on the placeholder.</summary>
    public bool CloseLook(string inhabitantId, double distanceM)
    {
        if (_rig is null || _observer is null || !_islandNodes.TryGetValue(inhabitantId, out var figure))
        {
            return false;
        }

        _observer.Choose(inhabitantId);
        _rig.Model.Set(figure.Position.X, figure.Position.Z, _rig.Model.Yaw, distanceM);
        _rig.FollowFigure(inhabitantId, distanceM);
        _rig.Apply();
        return true;
    }

    /// <summary>
    /// Smoke run only (island mode): every inhabitant has a figure with a head anchor and a thought bubble
    /// on it, the objects are drawn, the ground ray from the screen centre lands on the drawn ground.
    /// Empty if fine, otherwise the first problem.
    /// </summary>
    public string IslandSelfCheck()
    {
        if (Mode != WorldLookMode.Island || _host is null || _rig is null)
        {
            return "not in island mode";
        }

        foreach (var inhabitant in _host.Inhabitants.All)
        {
            if (GetNodeOrNull<FigureView>(inhabitant.Id) is not { } figure)
            {
                return $"no figure for {inhabitant.Id}";
            }

            if (_thoughts.TryGetValue(inhabitant.Id, out var bubble) && bubble.Label.GetParent() != figure.HeadAnchor)
            {
                return $"thought bubble of {inhabitant.Id} is not on its head anchor";
            }
        }

        if (_objectsView is null || _objectsView.Drawn == 0)
        {
            return "no objects drawn";
        }

        if (_natureStep.Twice > 0)
        {
            return $"nature stepped twice in one frame {_natureStep.Twice} times (wind, waves and weather at double speed, A3144)";
        }

        if (_natureStep.Frame == ulong.MaxValue)
        {
            return "nature never stepped";
        }

        if (GetViewport()?.GetCamera3D() != _rig.Camera)
        {
            return "the island camera is not the current camera";
        }

        var centre = GetViewport()!.GetVisibleRect().Size / 2;
        if (GroundPoint(_rig.Camera, centre) is not { } ground)
        {
            return "the ground ray from the screen centre finds no ground";
        }

        var height = Math.Max(GroundHeight(ground.X, ground.Z), (float)_seaLevelM);
        return Math.Abs(ground.Y - height) > 0.01f
            ? $"ground point {ground} is not on the drawn ground ({height:0.00} m)"
            : string.Empty;
    }

    /// <summary>A3120: the pain look (look/pain.json against the body parts and the figures' gestures); null and an error if broken.</summary>
    private PainLook? PainLookFor(string content, Simulation.SimulationHost host)
    {
        try
        {
            return new PainLook(
                Read<LookPain>(content, "look", "pain.json"),
                [.. host.Content.Vocabularies[VocabularyKind.Body_part].Entries.Select(e => e.Id)],
                [.. (_figuresLook!.Gestures ?? []).Select(g => g.Id)]);
        }
        catch (InvalidDataException e)
        {
            GD.PushError($"pain look: {e.Message}");
            return null;
        }
    }

    private static T Read<T>(string content, string folder, string file)
        where T : class => ContractSerializer.Deserialize<T>(System.IO.File.ReadAllText(System.IO.Path.Combine(content, folder, file)));

    /// <summary>A1748: the player's quality level (settings 'Grafik'), null = the data's default; read when a world is built.</summary>
    public static string? QualityChoice { get; set; }

    /// <summary>The plan of the player's quality level, else the data's default (content/look/quality.json).</summary>
    private static QualityPlan ReadQuality(string contentDirectory) => QualityPlan.From(Read<LookQuality>(contentDirectory, "look", "quality.json"), QualityChoice);

    /// <summary>Reads the world-look switch (content/look/world.json).</summary>
    private static LookWorld ReadLook(string contentDirectory) => Read<LookWorld>(contentDirectory, "look", "world.json");

    private void BeginIsland()
    {
        var host = _host!;
        var content = _contentDirectory;
        var map = host.Map ?? throw new InvalidOperationException("island mode needs a world with an island map");
        Mode = WorldLookMode.Island;
        _look = ReadLook(content);
        var preset = host.Content.WorldGen.Presets[map.Island.PresetId];
        _islandView = IslandView.Create(map, preset, content);
        _bareSeen = -1; // A1385 (review GW4 #541): each world counts BareVersion from 0 - a new ground shows its bare cells anew
        AddChild(_islandView);
        var terrain = _islandView.Look!;
        var ground = map.Map;
        _ground = (x, z) => IslandView.GroundHeight(ground, terrain, x, z);
        _seaLevelM = preset.Terrain.SeaLevel * terrain.UnitM;
        _cellM = terrain.CellM;

        // Living nature (B2-5 R21, R24): season colours, snow and wind as shader parameters; grass and
        // small plants in detail levels (density and distance from the quality level).
        var objectLooks = Read<LookObjects>(content, "look", "objects.json");
        var palette = Read<LookPalette>(content, "look", "palette.json");
        _nature = NatureLook.Create(content, palette);
        _nature.ReduceMotion = () => ReduceMotion();
        _writingView?.QueueFree();
        WritingLookData = Read<LookWriting>(content, "look", "writing.json");
        _writingView = GlassWorld.Game.World.WritingView.Create(WritingLookData, palette, _ground);
        AddChild(_writingView);
        if (_nature.Data.Bare is { } bareLook && palette.Colors.FirstOrDefault(c => c.Id == bareLook.Color) is { } bareColor)
        {
            _bareColor = Color.FromHtml(bareColor.Color);
        }

        var (grass, otherDecor) = GrassPlan.Split(Decor.Plan(objectLooks.Decor, map.Island, terrain.CellM, Simulation.Map.WorldGenerator.DryBeachLineTenths(map.Island, preset, map.Tides ?? new Simulation.Map.Tides(preset.Tides))), _nature.Data.Grass);

        // The default quality level (B2-7 R30; which level a hardware tier uses is decided in B7).
        var quality = _quality = ReadQuality(content);
        _graveLook = objectLooks.GraveStones;
        _markLooks = objectLooks.Marks;
        _markColors = palette.Colors.ToDictionary(c => c.Id, c => new Color(c.Color), StringComparer.Ordinal);
        _objectsView = ObjectsView.Create(objectLooks, palette, _ground, otherDecor, _nature.Season.Slots, TerrainMesher.StreamSources(ground, terrain), quality.HullOutline);
        _objectsView.Looks.RootOf = typeId => _host?.Processes?.RootOf(typeId);
        _objectsView.Looks.Floats = Floats;
        _objectsView.Looks.WaterLevel = _look.Afloat is null ? null : _seaLevelM;
        _objectsView.ReduceMotion = () => ReduceMotion();
        AddChild(_objectsView);
        _focusLook = objectLooks.Focus;
        if (_focusLook is { } focus && palette.Colors.FirstOrDefault(c => c.Id == focus.Color) is { } ringColor)
        {
            _focusColor = Color.FromHtml(ringColor.Color);
        }

        var kit = Read<BuildKit>(content, "build", "kit.json");
        _inventionsView = Build.InventionsView.Create(kit, _ground, objectLooks.InventionMinShownM);
        _inventionsView.Floats = Floats;
        _inventionsView.WaterLevel = _look.Afloat is null ? null : _seaLevelM;
        AddChild(_inventionsView);
        _grassView = GrassView.Create(_objectsView, grass, _ground, _nature.Data.Grass, quality.Level);
        AddChild(_grassView);
        // A1383 (B5-6 R16, B2608): ambient animals near the camera - the ones the sound map says live here now.
        var soundMap = Read<SoundMap>(content, "sound", "sound_map.json");
        var fauna = Read<FaunaAmbient>(content, "fauna", "ambient.json");
        var silent = Presentation.World.AmbientFauna.Silent(fauna); // A2835: mouse, rabbit, duck - seen, not heard
        _faunaView = AmbientFaunaView.Create(
            fauna,
            host.World.Seed,
            () => _rig is { } rig ? rig.Model.Target : null,
            () => _host is { } h ? LivingAnimals(soundMap, h, silent) : [],
            (x, z) => Presentation.Ui.DebugOverlayModel.BiomeAt(_host?.Map, x, z),
            SurfaceFor(terrain.UnitM));
        AddChild(_faunaView);
        // A2805 PR4: the single animals of the core (deer, boar, fox, hare) - glide, fade in and out.
        _creatureView = CreatureView.Create(Read<LookCreatures>(content, "look", "creatures.json"), SurfaceFor(terrain.UnitM));
        AddChild(_creatureView);
        AddChild(_nature);

        // Cloud cover over what the player has not seen yet (B2-6 R25); the land a new or loaded world
        // knows is clear at once, only land seen from now on clears slowly.
        if (host.Exploration is { } exploration)
        {
            var seaLevelM = _seaLevelM;
            bool IsLand(int x, int z) => IslandView.GroundHeight(ground, terrain, (x + 0.5) * terrain.CellM, (z + 0.5) * terrain.CellM) > seaLevelM;
            _cover = CloudCover.Create(exploration, IsLand, _nature.Data.Cover, palette, terrain.CellM, preset.Exploration?.RevealRealSeconds ?? 0, _nature.Wind.DirectionX, _nature.Wind.DirectionZ);
            AddChild(_cover);
        }

        _figuresLook = Read<LookFigures>(content, "look", "figures.json");
        _cradleStages = [.. Read<FamilySettings>(content, "family", "settings.json").Child?.CradleStages ?? []];
        _rebuild = new FigureRebuild(_figuresLook.StageChange);
        _objectsView.SetupCrownFade(_figuresLook.CrownFade);
        _appearanceLook = Read<LookAppearance>(content, "look", "appearance.json");
        var library = Read<AnimationLibrary>(content, "animation", "library.json");
        var looks = _objectsView.Looks;
        var wornColors = new Dictionary<string, string?>(StringComparer.Ordinal);
        _figureShared = new FigureShared(library, _figuresLook, host.World.Calendar.Settings, Speed)
        {
            Expressions = Read<LookExpressions>(content, "look", "expressions.json"),
            Carried = Read<LookCarried>(content, "look", "carried.json"),
            Pain = PainLookFor(content, host), // A3120
            ReduceMotion = () => ReduceMotion(),
            PropertiesOf = type => host.Types.Contains(type) ? host.Types.TrueProperties(type) : new HashSet<string>(),
            Wet = (x, z) => // A3117: the island map's water cells (streams, ponds, the sea)
            {
                var cellM = map.CellSizeCm / 100.0;
                var (cx, cz) = ((int)Math.Floor(x / cellM), (int)Math.Floor(z / cellM));
                return map.Map.Contains(cx, cz) && map.Map.Cell(cx, cz).Water != GlassWorld.Simulation.Map.WaterKind.None;
            },
            StandingNear = (x, z, radius, minSize) => host.Objects.All // A3128: bushes and trees a lying body keeps clear of
                .Where(o => Math.Abs(o.Position.X - x) <= radius && Math.Abs(o.Position.Z - z) <= radius
                    && looks.Knows(o.TypeId) && looks.For(o.TypeId) is { Lies: false } look && look.SizeM >= minSize)
                .Select(o => (o.Position.X, o.Position.Z))
                .ToList(),
            HullOutline = quality.HullOutline,
            ReachOf = type => looks.Knows(type) && Enum.TryParse<AnimationMappingReach>(looks.For(type).Reach, ignoreCase: true, out var reach) ? reach : null,
            // Review GW1 #459: a finished plan does not change - its colour is worked out once per type, not every frame.
            WornColor = id =>
            {
                if (!host.Objects.TryGet(id, out var thing))
                {
                    return null;
                }

                if (!wornColors.TryGetValue(thing.TypeId, out var color))
                {
                    color = host.Inventions.Builds.FirstOrDefault(b => b.TypeId == thing.TypeId && b.PlanJson is not null) is { PlanJson: { } plan }
                        ? InventionLooks.MainColor(plan, kit)
                        : null;
                    if (color is not null)
                    {
                        wornColors[thing.TypeId] = color;
                    }
                }

                return color;
            },
        };
        _speedSeen = Speed;
        ApplyIsland(1, place: true);

        var width = map.Map.WidthCells * terrain.CellM;
        var depth = map.Map.DepthCells * terrain.CellM;
        var seaLevel = (float)_seaLevelM;
        var camera = Read<LookCamera>(content, "look", "camera.json");
        _thingFocusM = camera.ThingFocusDistanceM ?? camera.FollowDistanceM;
        AttachRig(
            camera,
            CameraRig.Create(camera, width, depth, () => _islandNodes.Select(f => (f.Key, f.Value.Position)), (x, z) => Math.Max(seaLevel, IslandView.GroundHeight(ground, terrain, x, z))),
            id => _islandNodes.TryGetValue(id, out var node) ? node.Position : (Vector3?)null,
            _look.Observer);

        LightTheScene(content, _look, "IslandPlaceholder", "WaterPlaceholder");
        GD.Print($"ISLAND_WORLD preset={map.Island.PresetId} chunks={_islandView.GroundChunks} figures={_islandFigures.Count} objects_drawn={_objectsView.Drawn} layers={_objectsView.Layers}");
        GD.Print(_cover is null ? "ISLAND_COVER none" : $"ISLAND_COVER cells={_cover.Map.Width}x{_cover.Map.Depth} version={_cover.Map.Version} seen_permille={(int)(_cover.Map.SeenShare * 1000)}");
        GD.Print($"ISLAND_NATURE grass_plants={_grassView.Plants} grass_layers={_grassView.Layers} season={_seasonSeen} season_colors={_nature.Season.Slots.Ids.Count} weather_looks={_nature.WeatherWithLook.Count}");
        GD.Print($"ISLAND_QUALITY {quality.Describe()}");
    }

    /// <summary>
    /// The placeholder world gets the same camera as the island (B2567): the rig over the plain ground,
    /// the observer showing the groups until the player takes the camera.
    /// </summary>
    private void BeginPlaceholderCamera()
    {
        RebuildGroups();
        var camera = Read<LookCamera>(_contentDirectory, "look", "camera.json");
        var (w, d) = (PlaceholderGroundM.Width / 2, PlaceholderGroundM.Depth / 2);
        AttachRig(
            camera,
            CameraRig.Create(camera, -w, -d, w, d, () => _figures.Select(f => (f.Key, f.Value.Position))),
            id => _figures.TryGetValue(id, out var node) ? node.Position : (Vector3?)null,
            ReadLook(_contentDirectory).Observer);
    }

    /// <summary>Wires the rig to the observer and the game screen (the screen owns the left click) and starts it above the first group.</summary>
    private void AttachRig(LookCamera camera, CameraRig rig, Func<string, Vector3?> findFigure, WorldLookObserver observer)
    {
        _rig = rig;
        _rig.SelectOnClick = false;
        _rig.Held = CameraHeld;
        _rig.FindFigure = findFigure;
        _rig.Panned += () => _observer?.PlayerTookCamera(_clock);

        // The leave key (and the reset key) hand the camera back to the observer at once (GW3 #113, finding 4).
        _rig.Left += () => _observer?.HandBack(_clock);
        _rig.ResetPressed += () => _observer?.HandBack(_clock);
        AddChild(_rig);
        _observer = new ObserverFocus(observer);
        if (_observer.Update(_clock, _groups) is { } first && Centre(first) is { } start)
        {
            // Start right above the first group, then follow it smoothly.
            _rig.Model.Set(start.X, start.Z, camera.StartYawDeg, observer.DistanceM);
            _rig.Apply();
        }
    }

    /// <summary>Takes back a half-built island (nodes, scene light, state), so the placeholder world can start.</summary>
    private void UndoIsland()
    {
        RestoreScene();
        foreach (var child in GetChildren())
        {
            RemoveChild(child);
            child.QueueFree();
        }

        _host = null;
        Mode = WorldLookMode.Placeholder;
        _look = null;
        _islandView = null;
        _objectsView = null;
        _inventionsView = null;
        _blankets.Clear();
        _stays = [];
        _inside.Clear();
        _birthNight = null;
        _birthsSeen = -1;
        _departed.Clear();
        _restLights.Clear();
        _graveStones.Clear();
        _thingMarks.Clear();
        _focusRing = null;
        _grassView = null;
        _faunaView = null;
        _creatureView = null;
        _cover = null;
        _nature = null;
        _rig = null;
        _figureShared = null;
        _quality = null;
        _observer = null;
        _islandNodes.Clear();
        _islandFigures.Clear();
        _rebuild = new FigureRebuild(null);
        _thoughts.Clear();
        _groups.Clear();
        _groupMembers.Clear();
        _ground = (_, _) => 0;
        _seaLevelM = double.NegativeInfinity;
    }

    /// <summary>
    /// The day light of the data on the scene's sun and environment (island and placeholder world); the named
    /// scene nodes are hidden (restored on exit). It follows the world clock unless <c>day_phase</c> fixes a phase.
    /// </summary>
    private void LightTheScene(string content, LookWorld look, params string[] hide)
    {
        if (GetParent() is not { } scene)
        {
            // Not in a scene (the smoke's load check): nothing to light.
            return;
        }

        var hidden = new List<Node3D>();
        foreach (var name in hide)
        {
            if (scene.GetNodeOrNull<Node3D>(name) is { Visible: true } node)
            {
                node.Visible = false;
                hidden.Add(node);
            }
        }

        var worldEnvironment = scene.GetChildren().OfType<WorldEnvironment>().FirstOrDefault();
        var sun = scene.GetChildren().OfType<DirectionalLight3D>().FirstOrDefault();
        _restore = (worldEnvironment?.Environment, sun, sun?.LightColor ?? Colors.White, sun?.LightEnergy ?? 1, sun?.RotationDegrees ?? Vector3.Zero, sun?.ShadowEnabled ?? false, sun?.ShadowOpacity ?? 1, sun?.DirectionalShadowMode ?? DirectionalLight3D.ShadowMode.Parallel4Splits, sun?.DirectionalShadowMaxDistance ?? 100, hidden);
        if (sun is null)
        {
            sun = new DirectionalLight3D { Name = "IslandSun" };
            AddChild(sun);
        }

        var daylight = Read<LookDaylight>(content, "look", "daylight.json");
        var environment = new Godot.Environment();
        if (worldEnvironment is null)
        {
            AddChild(new WorldEnvironment { Name = "IslandEnvironment", Environment = environment });
        }
        else
        {
            worldEnvironment.Environment = environment;
        }

        DaylightLook.ApplyRendering(daylight, sun, environment);
        _birthNight = daylight.BirthNight is { } birthNight ? new BirthNight(birthNight) : null; // A1394 part 5

        // The sun's shadow as the quality level renders it (the island set the level; the placeholder world reads it here).
        _quality ??= ReadQuality(content);
        QualityLook.Apply(_quality, sun);
        _daylight = (daylight, sun, environment, look.DayPhase == DaylightClock.FollowClock ? null : DaylightMix.Of(daylight, look.DayPhase));
        FollowTheClock();
    }

    /// <summary>
    /// Each frame: the light of the current world time, with the fraction of the running tick (smooth at
    /// x16), or of the fixed day phase; on the island under the shown weather (B2-5 R23: dimmer or tinted
    /// light, clouds, fog, the soft storm glow). Applied only when something changed.
    /// </summary>
    private void FollowTheClock()
    {
        if (_daylight is not { } d || _host is null || !IsInstanceValid(d.Sun))
        {
            return;
        }

        var mix = d.Fixed ?? DaylightClock.At(d.Data, _host.World.Calendar, _host.World.Tick, _accumulator);
        if (_birthNight is { Weight: > 0 } birth)
        {
            // A1394 part 5 (B2466): at a birth the light turns softly towards the night's and back.
            mix = mix.Lerp(DaylightMix.Of(d.Data, WorldFeed.Phase(Simulation.Time.DayPhase.Night)), birth.Weight);
        }

        WeatherSky? sky = null;
        if (_nature is not null)
        {
            (mix, sky) = _nature.Shade(mix, d.Data.NightMinBrightness);
        }

        // A quality level without shadows: no shadow in any phase.
        mix = _quality?.Light(mix) ?? mix;

        if (mix != _daylightShown || sky != _skyShown)
        {
            (_daylightShown, _skyShown) = (mix, sky);
            DaylightLook.Apply(d.Data, mix, d.Sun, d.Environment, sky, _nature?.WeatherData.Clouds);
            _nature?.Light(mix.WaterLight);
            _nature?.Day(mix);
        }
    }

    /// <summary>
    /// Each frame of island mode: the season and the weather of the last snapshot move the season colours,
    /// the snow, the plants in the wind, the falling leaves, rain and snow and the weather blend (B2-5 R21,
    /// R23, R24); its look epoch blends the palette (R16) and its tide moves the sea surface (R15). Real
    /// time, so fast forward stays calm; pause and speed 0 hold everything still, like the figures (W1688).
    /// </summary>
    private void FollowNature(double delta)
    {
        if (_nature is null || _rig is null || _host is null || _seasonSeen.Length == 0)
        {
            return;
        }

        // A3144: nature steps once per frame - stepped twice, wind, waves, weather blends, falling particles and the
        // cloud cover ran at double speed (and cost twice); the island self-check reads the count.
        var frame = Engine.GetProcessFrames();
        _natureStep = (frame, _natureStep.Twice + (frame == _natureStep.Frame ? 1 : 0));
        var (x, z) = _rig.Model.Target;
        var focus = new Vector3((float)x, Math.Max(GroundHeight(x, z), (float)_seaLevelM), (float)z);
        var calendar = _host!.World.Calendar;
        _islandView?.FollowTide(_tideSeen, _freeze.Frozen ? 0 : delta);
        _nature.Follow(_seasonSeen, _epochSeen, _weatherSeen, _freeze.Frozen ? 0 : delta, focus, Speed, calendar.RealSecondsPerTickAtNormalSpeed * calendar.Settings.TicksPerHour / 60.0);
        _cover?.Advance(_freeze.Frozen ? 0 : delta);
    }

    /// <summary>Puts back what <see cref="LightTheScene"/> changed in the scene (back to the menu).</summary>
    private void RestoreScene()
    {
        if (_restore is not { } r)
        {
            return;
        }

        _restore = null;
        _daylight = null;
        _daylightShown = null;
        _skyShown = null;
        _quality = null;

        // The shadow map size and filter are global renderer settings: back to the project's.
        QualityLook.RestoreRenderer();
        foreach (var node in r.Hidden.Where(IsInstanceValid))
        {
            node.Visible = true;
        }

        if (GetParent()?.GetChildren().OfType<WorldEnvironment>().FirstOrDefault() is { } worldEnvironment && r.Environment is not null)
        {
            worldEnvironment.Environment = r.Environment;
        }

        if (r.Sun is { } sun && IsInstanceValid(sun))
        {
            sun.LightColor = r.SunColor;
            sun.LightEnergy = r.SunEnergy;
            sun.RotationDegrees = r.SunRotation;
            sun.ShadowEnabled = r.SunShadow;
            sun.ShadowOpacity = r.SunShadowOpacity;
            sun.DirectionalShadowMode = r.SunShadowMode;
            sun.DirectionalShadowMaxDistance = r.SunShadowDistance;
        }
    }

    /// <summary>One frame of island mode after the ticks: figures and objects from the snapshot, then the camera.</summary>
    private void ProcessIsland(long ticks)
    {
        if (_figureShared is not null && Speed != _speedSeen)
        {
            _figureShared.UseSpeed(Speed);
            _speedSeen = Speed;
        }

        if (_freeze.Update(Speed))
        {
            // Pause and speed 0 stop the figures' clips and procedural motion too (W1688).
            foreach (var figure in _islandFigures.Values)
            {
                figure.SetFrozen(_freeze.Frozen);
            }

            if (_faunaView is not null)
            {
                _faunaView.Frozen = _freeze.Frozen;
            }

            if (_creatureView is not null)
            {
                _creatureView.Frozen = _freeze.Frozen;
            }
        }

        if (ticks > 0)
        {
            ApplyIsland((int)Math.Min(ticks, int.MaxValue), place: false);
        }
    }

    /// <summary>Takes the core's state: adds and removes figures, moves them, redraws changed objects.</summary>
    private void ApplyIsland(int ticks, bool place)
    {
        if (_host is null || _figureShared is null)
        {
            return;
        }

        var snapshot = DrawnSnapshot();
        _creatureView?.Show(snapshot.Creatures);
        (_seasonSeen, _weatherSeen, _epochSeen, _tideSeen) = _heldLook is { } held
            ? (held.Season, held.Weather, held.Epoch, snapshot.Tide)
            : (snapshot.Time.SeasonId, snapshot.Weather, snapshot.LookEpoch, snapshot.Tide);
        if (_host.Exploration is { } exploration)
        {
            // The player's view of the core (R25), asked where the snapshot is taken.
            _cover?.Take(exploration, snapshot.ExploredVersion);
        }

        ShowBareGround();
        ShowWriting();

        // Inventions with a building plan are drawn from it (A1375): their objects are not the object view's.
        // A world without a building plan (most of the time) costs nothing here.
        IReadOnlyList<Simulation.Objects.WorldObject> objects = snapshot.Objects;
        var builds = _host.Inventions.Builds.Where(b => b.PlanJson is not null).ToList();
        // A3141/A1394 6c: who rides a floating thing out on the water - its rider draws it (from its plan), not the views.
        Afloat(snapshot);
        var ridden = Ridden();
        if (builds.Count > 0 || _inventionsView?.Drawn > 0)
        {
            _inventionsView?.Refresh(InventionLooks.Shown(builds, ridden.Count == 0 ? snapshot.Objects : snapshot.Objects.Where(o => !ridden.Contains(o.Id))));
            var planned = InventionLooks.DrawnTypes(builds);
            objects = planned.Count == 0 ? snapshot.Objects : [.. snapshot.Objects.Where(o => !planned.Contains(o.TypeId))];
        }

        // A1785 (B2823): a carried thing is drawn in its carrier's hands, not where the core keeps it (at the feet);
        // A3141: a ridden craft out on the water under its rider (see Ridden).
        var carried = snapshot.Inhabitants.Select(i => i.Held).OfType<string>().ToHashSet(StringComparer.Ordinal);
        carried.UnionWith(ridden);
        carried.UnionWith(RestingBodies()); // A1394 part 4: the one who died is still drawn lying, not as a bundle
        if (carried.Count > 0)
        {
            objects = [.. objects.Where(o => !carried.Contains(o.Id))];
        }

        // Seats (W1688) are taken from the objects only when they changed.
        // A1823 (B2736): fires look as strong as they burn, embers lie low - every tick, after the objects are placed.
        var redrawn = _objectsView?.Refresh(objects) != false;
        _objectsView?.UpdateGlows(id => _host?.Fire is { } fire ? (fire.StrengthPermille(id), fire.IsEmbers(id)) : null);
        if (redrawn || _seats is null)
        {
            _seats = SeatChoice.Seats(_figuresLook!.Sitting, snapshot.Objects);
        }

        HashSet<string>? fresh = null;
        if (!SameRoster(snapshot.Inhabitants))
        {
            // Births, deaths, new inhabitants: only then the roster is compared and the groups rebuilt.
            var (added, removed) = FigureRoster.Diff(_islandNodes.Keys, snapshot.Inhabitants.Select(i => i.Id));
            foreach (var id in removed)
            {
                if (!KeepDeparted(id))
                {
                    RemoveFigure(id);
                }
            }

            fresh = new HashSet<string>(added, StringComparer.Ordinal);
            foreach (var inhabitant in snapshot.Inhabitants.Where(i => fresh.Contains(i.Id)))
            {
                AddFigure(inhabitant);
            }

            RebuildGroups();
        }

        // A1394 (B9 R28): a figure whose appearance changed (a new life stage) takes its new shape - out of sight at once,
        // in sight after a while with a soft change of size; it is placed anew like a fresh one.
        foreach (var inhabitant in snapshot.Inhabitants)
        {
            var swap = _rebuild.Decide(inhabitant.Id, inhabitant.Appearance, InSight(inhabitant.Id), _clock);
            if (swap != FigureSwap.None)
            {
                RebuildFigure(inhabitant, swap);
                (fresh ??= new HashSet<string>(StringComparer.Ordinal)).Add(inhabitant.Id);
            }
        }

        // A1394 part 5 (A3157): a little child lies in its cradle, on its carrier's lap or where it is - drawn there, lying.
        _rests.Clear();
        if (_figuresLook?.CradleRest is not null)
        {
            foreach (var inhabitant in snapshot.Inhabitants)
            {
                if (BabyRest.For(inhabitant, _cradleStages, snapshot.Inhabitants, snapshot.Objects) is { Kind: not BabyRestKind.None } rest)
                {
                    _rests[inhabitant.Id] = rest;
                }
            }
        }

        ShowBlankets();
        SeeShelterStays(snapshot);
        LetDepartedGo();
        ShowRestLights(snapshot);
        ShowGraveStones(snapshot);
        if (redrawn || _thingMarks.Count > 0 || snapshot.Marks.Count > 0)
        {
            ShowMarks(snapshot);
        }
        foreach (var inhabitant in snapshot.Inhabitants)
        {
            if (_islandFigures.TryGetValue(inhabitant.Id, out var figure))
            {
                figure.Visible = !_inside.Contains(inhabitant.Id); // A1394 part 5: inside a shelter before a birth
                var resting = _rests.TryGetValue(inhabitant.Id, out var rest);
                figure.Borne = resting && rest.Kind == BabyRestKind.Carried;
                figure.CentredLying = resting && rest.Kind is BabyRestKind.Cradle or BabyRestKind.Here;
                figure.Ride(figure.Borne ? null : RiddenType(inhabitant.Id), _seaLevelM);
                var shown = resting
                    ? inhabitant with { Position = new Simulation.Objects.Position(rest.X, rest.Z), Action = _figuresLook!.CradleRest!.Action, TargetId = null }
                    : inhabitant;
                figure.Apply(shown, snapshot.Time.Tick, ticks, place || fresh?.Contains(inhabitant.Id) == true, snapshot.Inhabitants, snapshot.Objects);
            }
            else if (_islandNodes.TryGetValue(inhabitant.Id, out var standIn))
            {
                var (x, z) = (inhabitant.Position.X, inhabitant.Position.Z);
                standIn.Position = new Vector3((float)x, GroundHeight(x, z), (float)z);
            }
        }
    }

    /// <summary>
    /// A1394 part 4 (B9 R28, A3159): the bodies (the death data's body type) of the dead whose figure still lies where they
    /// died - uncovered and the figure kept (or the death just now, its figure not yet let go). Not drawn as a thing.
    /// </summary>
    private HashSet<string> RestingBodies()
    {
        var bodies = new HashSet<string>(StringComparer.Ordinal);
        if (_host?.LifeEnd is not { } lifeEnd || _figuresLook?.RestLight is null)
        {
            return bodies;
        }

        foreach (var remains in lifeEnd.Remains)
        {
            if (!remains.Covered && (_departed.ContainsKey(remains.Who) || _islandFigures.ContainsKey(remains.Who)))
            {
                bodies.Add(remains.Thing);
            }
        }

        return bodies;
    }

    /// <summary>
    /// A1394 part 4 (B9 R28, A3159, B2466): one who died (asleep, lying) stays drawn lying where it was, still - no jump to
    /// another shape. Its figure is kept, frozen, while its body lies uncovered; false when there is no such body.
    /// </summary>
    private bool KeepDeparted(string id)
    {
        if (_host?.LifeEnd is not { } lifeEnd || _figuresLook?.RestLight is null
            || lifeEnd.Remains.FirstOrDefault(r => r.Who == id && !r.Covered) is not { } body
            || !_islandFigures.TryGetValue(id, out var figure) || !_host.Objects.TryGet(body.Thing, out var thing))
        {
            return false;
        }

        _islandNodes.Remove(id);
        _islandFigures.Remove(id);
        _rebuild.Forget(id);
        _thoughts.Remove(id);
        _speechUntil.Remove(id);
        if (_observer?.Chosen == id)
        {
            _observer.Release(_clock);
            _rig?.Model.StopFollowing();
        }

        figure.SetFrozen(true);
        _departed[id] = (figure, body.Thing, thing.Position.X, thing.Position.Z);
        if (_restLights.TryGetValue(id, out var light))
        {
            _restLights[id] = light with { DiedAt = _clock };
        }

        return true;
    }

    /// <summary>A1394 part 4: a kept figure goes once its body is covered, buried or faded (then the core's thing is drawn).</summary>
    private void LetDepartedGo()
    {
        if (_departed.Count == 0)
        {
            return;
        }

        var lying = _host?.LifeEnd?.Remains.Where(r => !r.Covered).Select(r => r.Thing).ToHashSet(StringComparer.Ordinal) ?? [];
        foreach (var (id, kept) in _departed.Where(d => !lying.Contains(d.Value.Thing)).ToList())
        {
            _departed.Remove(id);
            if (IsInstanceValid(kept.Node))
            {
                kept.Node.QueueFree();
            }
        }
    }

    /// <summary>
    /// A1394 part 4 (B9 R28, A3159): the soft light under each one who is fading and lies asleep (RestLight.Share from the core's
    /// will to live); after a death it fades out (FadeRestLights, each frame).
    /// </summary>
    private void ShowRestLights(Simulation.View.WorldSnapshot snapshot)
    {
        if (_host is null || _figuresLook?.RestLight is not { } look)
        {
            return;
        }

        var below = _host.Content.InhabitantModel.WillToLive.FadingBelow;
        var living = snapshot.Inhabitants.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var (id, stale) in _restLights.Where(l => l.Value.DiedAt is null && !living.Contains(l.Key)).ToList())
        {
            // Gone without a body to lie on (none of the data's): the light goes with it.
            _restLights.Remove(id);
            if (IsInstanceValid(stale.Disc))
            {
                stale.Disc.QueueFree();
            }
        }

        foreach (var inhabitant in snapshot.Inhabitants)
        {
            var lies = _islandFigures.TryGetValue(inhabitant.Id, out var figure) && figure.Lying && figure.Visible;
            var will = _host.Inhabitants.TryGet(inhabitant.Id, out var who) ? who.WillToLive : 1;
            var share = RestLight.Share(inhabitant.Fading, lies, will, below, look.MinShare);
            if (share <= 0)
            {
                if (_restLights.Remove(inhabitant.Id, out var gone) && IsInstanceValid(gone.Disc))
                {
                    gone.Disc.QueueFree();
                }

                continue;
            }

            if (!_restLights.TryGetValue(inhabitant.Id, out var light))
            {
                // L11244: a flat disc read as a grey patch - a soft glow instead, brightest in the middle, gone at the rim.
                var glow = new Gradient { Colors = [new Color(1, 1, 1, 1), new Color(1, 1, 1, 0.55f), new Color(1, 1, 1, 0)], Offsets = [0, 0.45f, 1] };
                var material = new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                    BlendMode = BaseMaterial3D.BlendModeEnum.Add,
                    AlbedoColor = new Color(look.Color),
                    AlbedoTexture = new GradientTexture2D { Gradient = glow, Fill = GradientTexture2D.FillEnum.Radial, FillFrom = new Vector2(0.5f, 0.5f), FillTo = new Vector2(1, 0.5f), Width = 128, Height = 128 },
                    CullMode = BaseMaterial3D.CullModeEnum.Disabled,
                };
                var disc = new MeshInstance3D
                {
                    Name = $"RestLight_{inhabitant.Id}",
                    Mesh = new PlaneMesh { Size = new Vector2((float)(look.RadiusM * 2), (float)(look.RadiusM * 2)) },
                    MaterialOverride = material,
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                };
                AddChild(disc);
                light = (disc, material, share, null);
            }

            var centre = figure!.Centre(look.CentreBones);
            light.Disc.Position = new Vector3(centre.X, GroundHeight(centre.X, centre.Z) + 0.03f, centre.Z);
            _restLights[inhabitant.Id] = light with { Share = share };
            Tint(light.Material, look.Color, share * look.Strength);
        }
    }

    /// <summary>
    /// A1394 part 6a (B9 R28, A3160): the stones set at a grave, drawn from the core's count (no stone thing) in a ring
    /// around the grave in the look of the data's stone visual; rebuilt only when the count changes, gone with the grave.
    /// </summary>
    private void ShowGraveStones(Simulation.View.WorldSnapshot snapshot)
    {
        if (_graveLook is not { } look || _objectsView?.LayerOf(look.Visual) is not { } layer)
        {
            return;
        }

        var marked = snapshot.Remains.Where(r => r.Stones > 0).ToDictionary(r => r.Thing, StringComparer.Ordinal);
        foreach (var (thing, shown) in _graveStones.Where(g => !marked.TryGetValue(g.Key, out var r) || Math.Min(r.Stones, look.Most) != g.Value.Shown).ToList())
        {
            _graveStones.Remove(thing);
            if (IsInstanceValid(shown.Node))
            {
                shown.Node.QueueFree();
            }
        }

        foreach (var (thing, remains) in marked)
        {
            if (_graveStones.ContainsKey(thing) || snapshot.Objects.FirstOrDefault(o => o.Id == thing) is not { } grave)
            {
                continue;
            }

            var node = new Node3D { Name = $"GraveStones_{thing}" };
            foreach (var stone in GraveStones.Places(remains.Stones, look.Most, look.RingM, grave.Position.X, grave.Position.Z))
            {
                node.AddChild(new MeshInstance3D
                {
                    Mesh = layer.Mesh,
                    MaterialOverride = layer.Material,
                    Transform = new Transform3D(Basis.FromEuler(new Vector3(0, (float)stone.Yaw, 0)).Scaled(Vector3.One * (float)look.SizeM), new Vector3((float)stone.X, GroundHeight(stone.X, stone.Z), (float)stone.Z)),
                });
            }

            AddChild(node);
            _graveStones[thing] = (node, Math.Min(remains.Stones, look.Most));
        }
    }

    /// <summary>
    /// A1394 part 6b (B9 R28, A3161): a mark the core keeps on a thing (carved, painted) drawn over the thing's own shape -
    /// a copy of its mesh a little larger, in the data's pattern and colour, where the object view draws the thing. Not drawn
    /// while the thing is not (carried, gone); moved with it.
    /// </summary>
    private void ShowMarks(Simulation.View.WorldSnapshot snapshot)
    {
        if (_objectsView is null || _markColors is null)
        {
            return;
        }

        var wanted = new Dictionary<string, (Transform3D Home, Mesh Mesh, LookThingMark Look)>(StringComparer.Ordinal);
        foreach (var (key, thing, look) in ThingMarkLooks.Drawn(snapshot.Marks.Select(m => (m.Thing, m.Mark)), _markLooks))
        {
            if (_objectsView.PlacedOf(thing) is { } placed)
            {
                wanted[key] = (placed.Placed, placed.Mesh, look);
            }
        }

        foreach (var (key, shown) in _thingMarks.Where(m => !wanted.TryGetValue(m.Key, out var w) || w.Home != m.Value.Home).ToList())
        {
            _thingMarks.Remove(key);
            if (IsInstanceValid(shown.Node))
            {
                shown.Node.QueueFree();
            }
        }

        foreach (var (key, (home, mesh, look)) in wanted.Where(w => !_thingMarks.ContainsKey(w.Key)))
        {
            var material = new ShaderMaterial { Shader = MarkShader };
            material.SetShaderParameter("mark_color", _markColors.TryGetValue(look.Color, out var c) ? c : Colors.Black);
            material.SetShaderParameter("pattern", look.Pattern == ObjectMarkPattern.Notches ? 0 : 1);
            material.SetShaderParameter("density", (float)look.Density);
            material.SetShaderParameter("width", (float)look.Width);
            material.SetShaderParameter("strength", (float)look.Strength);
            var node = new MeshInstance3D
            {
                Name = $"Mark_{key.Replace('|', '_')}",
                Mesh = mesh,
                MaterialOverride = material,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Transform = new Transform3D(home.Basis.Scaled(Vector3.One * 1.03f), home.Origin),
            };
            AddChild(node);
            _thingMarks[key] = (node, home);
        }
    }

    /// <summary>A1394 part 6b check runs: the marks drawn on a thing.</summary>
    internal int MarksShown(string thing) => _thingMarks.Keys.Count(k => k.StartsWith(thing + "|", StringComparison.Ordinal));

    /// <summary>A1394 part 6a check runs: how many stones are drawn at a grave.</summary>
    internal int GraveStonesShown(string thing) => _graveStones.TryGetValue(thing, out var g) ? g.Shown : 0;

    /// <summary>A1394 part 4: each frame, the light of one who died fades out over the data's seconds, then it goes.</summary>
    private void FadeRestLights()
    {
        if (_figuresLook?.RestLight is not { } look || _restLights.Count == 0)
        {
            return;
        }

        foreach (var (id, light) in _restLights.Where(l => l.Value.DiedAt is not null).ToList())
        {
            var share = RestLight.AfterDeath(light.Share, _clock - light.DiedAt!.Value, look.FadeOutS);
            if (share <= 0)
            {
                _restLights.Remove(id);
                if (IsInstanceValid(light.Disc))
                {
                    light.Disc.QueueFree();
                }

                continue;
            }

            Tint(light.Material, look.Color, share * look.Strength);
        }
    }

    private static void Tint(StandardMaterial3D material, string color, double alpha)
    {
        var c = new Color(color);
        material.AlbedoColor = new Color(c.R, c.G, c.B, (float)Math.Clamp(alpha, 0, 1));
    }

    /// <summary>A1394 part 4 check runs: how long the light of one who died takes to fade out (null: no light in the data).</summary>
    internal double? RestLightFadeS => _figuresLook?.RestLight?.FadeOutS;

    /// <summary>Check runs only (A1394 A19): the light a picture was taken in - sun and ambient energy, the cloud shadow's strength.</summary>
    internal string LightForShots()
    {
        var shadow = RenderingServer.GlobalShaderParameterGet("cloud_shadow").AsVector4();
        return _daylight is { } d
            ? System.FormattableString.Invariant($"sun={d.Sun.LightEnergy:0.00} ambient={d.Environment.AmbientLightEnergy:0.00} cloud_shadow={shadow.X:0.00}")
            : System.FormattableString.Invariant($"sun=none cloud_shadow={shadow.X:0.00}");
    }

    /// <summary>A1394 part 4 check runs: the light under one (its share now, 0: none) and whether one who died is still drawn lying.</summary>
    internal (double Light, bool Departed) RestLook(string id) =>
        (_restLights.TryGetValue(id, out var l) ? (l.DiedAt is { } at && _figuresLook?.RestLight is { } look ? RestLight.AfterDeath(l.Share, _clock - at, look.FadeOutS) : l.Share) : 0,
         _departed.ContainsKey(id));

    /// <summary>
    /// A1394 part 5 (A3158, B2466 12+, GWTL #53117): the core's retreated ones near a shelter are inside it - not drawn, the
    /// camera stays outside (nothing is shown that nobody built, B2741). While the light of a birth darkens or stays dark, who
    /// is inside stays as it was, so they are never seen coming out in full light.
    /// </summary>
    private void SeeShelterStays(Simulation.View.WorldSnapshot snapshot)
    {
        if (_host is null)
        {
            return;
        }

        // L11214: the birth is seen here, before who is inside is decided - the core ends the expectation in the same tick, and
        // they must not come out in full light (the event reaches the thoughts only after this refresh).
        var births = _host.Family?.Births.Count ?? 0;
        if (_birthsSeen >= 0 && births > _birthsSeen)
        {
            _birthNight?.Start();
        }

        _birthsSeen = births;
        if (_figuresLook?.InsideShelterM is not { } reach)
        {
            return;
        }

        if (_birthNight?.Holds != true)
        {
            var shelter = _host.Inhabitants.ShelterProperty;
            var retreated = _host.Family?.Expecting.SelectMany(e => e.Retreated ?? []) ?? [];
            _stays = shelter is null ? [] : ShelterStays.Plan(retreated, snapshot.Inhabitants, snapshot.Objects, type => _host.Objects.Catalog.HasProperty(type, shelter), reach);
        }

        _inside.Clear();
        foreach (var stay in _stays)
        {
            _inside.UnionWith(stay.Inside);
        }
    }

    /// <summary>A1394 part 5 check runs: the direction a rock niche opens to (x, z; unit), null for any other thing.</summary>
    internal (double X, double Z)? OpeningOf(string objectId)
    {
        if (_objectsView?.NicheOf(objectId) is not { } niche)
        {
            return null;
        }

        var (x, z) = (-niche.Placed.Basis.Column0.X, -niche.Placed.Basis.Column0.Z);
        var length = Math.Sqrt((x * x) + (z * z));
        return length > 1e-6 ? (x / length, z / length) : null;
    }

    /// <summary>A1394 part 5 check runs: how far the light is turned towards the night now, in how many shelters someone is, and how many are inside.</summary>
    internal (double Night, int Shelters, int Inside) BirthLook => (_birthNight?.Weight ?? 0, _stays.Count, _inside.Count);

    /// <summary>
    /// GWTL #53057 (B2466): a child lying where it is (neither cradle nor carrier) lies on a soft round blanket of the data,
    /// never bare on the ground; the blanket goes when the child is in a cradle, carried or grown.
    /// </summary>
    private void ShowBlankets()
    {
        var blanket = _figuresLook?.CradleRest?.Blanket;
        foreach (var id in _blankets.Keys.Where(k => blanket is null || !_rests.TryGetValue(k, out var r) || r.Kind != BabyRestKind.Here).ToList())
        {
            _blankets[id].QueueFree();
            _blankets.Remove(id);
        }

        if (blanket is null)
        {
            return;
        }

        foreach (var (id, rest) in _rests.Where(r => r.Value.Kind == BabyRestKind.Here))
        {
            if (!_blankets.TryGetValue(id, out var node))
            {
                var radius = (float)blanket.RadiusM;
                node = new MeshInstance3D
                {
                    Name = "Blanket_" + id,
                    Mesh = new CylinderMesh { TopRadius = radius, BottomRadius = radius, Height = (float)Math.Max(0.005, blanket.HeightM), RadialSegments = 16 },
                    MaterialOverride = new StandardMaterial3D { AlbedoColor = Color.FromHtml(blanket.Color), Roughness = 1f },
                };
                AddChild(node);
                _blankets[id] = node;
            }

            node.Position = new Vector3((float)rest.X, (float)(_ground(rest.X, rest.Z) + (blanket.HeightM / 2)), (float)rest.Z);
        }
    }

    private void AddFigure(InhabitantSnapshot inhabitant)
    {
        Node3D node;
        Node3D head;
        try
        {
            if (inhabitant.Appearance is not { } appearance)
            {
                throw new InvalidDataException("no appearance record");
            }

            var spec = FigureSpec.From(appearance, inhabitant.Sex, _figuresLook!, _appearanceLook!);
            var id = inhabitant.Id;
            var figure = FigureView.Create(inhabitant, spec, _figureShared!, (x, z) => (float)RiderGround(id, x, z), () => _seats ?? []);
            // A1785: the carried thing has the shape and size the object view gives its type.
            figure.ShapeOf = type => _objectsView is { } view && view.LayerOf(view.Looks.For(type).VisualId) is { } layer ? (layer.Mesh, layer.Material, view.Looks.For(type).SizeM) : null;
            figure.CraftOf = CraftDrawing;
            figure.SetFrozen(_freeze.Frozen);
            _islandFigures[inhabitant.Id] = figure;
            _rebuild.Built(inhabitant.Id, inhabitant.Appearance);
            node = figure;
            head = figure.HeadAnchor;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // A figure that cannot be built stands in as a calm capsule; the world runs on (logged once).
            if (_islandReported.Add("figure:" + inhabitant.Id))
            {
                GD.PushWarning($"FIGURE_STAND_IN {inhabitant.Id}: {e.Message}");
            }

            var height = (float)(_figuresLook?.HeadAnchorM ?? 1.9);
            var standIn = _look!.StandIn;
            node = new Node3D { Name = inhabitant.Id };
            node.AddChild(new MeshInstance3D { Name = "StandIn", Mesh = new CapsuleMesh { Radius = (float)standIn.RadiusM, Height = (float)standIn.HeightM }, Position = new Vector3(0, (float)standIn.HeightM / 2, 0) });
            head = new Node3D { Name = HeadAnchorName, Position = new Vector3(0, height, 0) };
            node.AddChild(head);
            var (x, z) = (inhabitant.Position.X, inhabitant.Position.Z);
            node.Position = new Vector3((float)x, GroundHeight(x, z), (float)z);
        }

        AddChild(node);
        _islandNodes[inhabitant.Id] = node;
        var labels = _look!.Labels;
        var label = new GlassWorld.Game.World.ScreenBubble
        {
            Name = "Thought",
            Position = new Vector3(0, (float)labels.ThoughtAboveHeadM, 0),
            Visible = false,
        };
        head.AddChild(label);
        _thoughts[inhabitant.Id] = (label, 0);
    }

    /// <summary>
    /// A1394 (B9 R28): builds an inhabitant's figure again from its new appearance. Camera follow, speech and the player's
    /// choice stay (they go by id); the old node leaves the tree first, so the new one keeps the inhabitant's id as name.
    /// </summary>
    private void RebuildFigure(InhabitantSnapshot inhabitant, FigureSwap swap)
    {
        var oldScale = _islandFigures.TryGetValue(inhabitant.Id, out var old) ? old.SpecScale : 0;
        if (_islandNodes.Remove(inhabitant.Id, out var node))
        {
            RemoveChild(node);
            node.QueueFree();
        }

        _islandFigures.Remove(inhabitant.Id);
        _thoughts.Remove(inhabitant.Id);
        AddFigure(inhabitant);
        if (swap == FigureSwap.Grow && _figuresLook?.StageChange is { } change && _islandFigures.TryGetValue(inhabitant.Id, out var figure))
        {
            figure.GrowFrom(FigureRebuild.GrowFrom(oldScale, figure.SpecScale), change.GrowS);
        }

        RebuildGroups();
    }

    /// <summary>A1394: whether the camera sees the figure now (its feet or its head anchor in view).</summary>
    private bool InSight(string id)
    {
        if (_rig?.Camera is not { } camera || !_islandNodes.TryGetValue(id, out var node) || !node.IsInsideTree() || !node.IsVisibleInTree())
        {
            return false;
        }

        return camera.IsPositionInFrustum(node.GlobalPosition)
            || (node.GetNodeOrNull<Node3D>(HeadAnchorName) is { } head && camera.IsPositionInFrustum(head.GlobalPosition));
    }

    private void RemoveFigure(string id)
    {
        if (_islandNodes.Remove(id, out var node))
        {
            node.QueueFree();
        }

        _rebuild.Forget(id);
        _islandFigures.Remove(id);
        _thoughts.Remove(id);
        _speechUntil.Remove(id);
        if (_observer?.Chosen == id)
        {
            _observer.Release(_clock);
            _rig?.Model.StopFollowing();
        }
    }

    /// <summary>The observer camera: follows the shown group while the player leaves the camera to it.</summary>
    private void ObserverCamera()
    {
        if (_rig is null || _observer is null)
        {
            return;
        }

        var group = _observer.Update(_clock, _groups);
        var observing = _observer.Observing(_clock);
        if (observing && group is { } g && (g != _observedGroup || !_wasObserving))
        {
            // Keep the player's zoom; the observer only moves the target.
            _rig.Model.Follow(() => Centre(g) is { } c ? (c.X, c.Z) : _rig.Model.Target, _rig.Model.GoalDistance);
            _observedGroup = g;
        }

        _wasObserving = observing;
    }

    /// <summary>
    /// A conversation event (W1688): the hearers of the player's sentence look and turn to the voice, the
    /// speaker shows its answer (wave, talking); the camera follows the one spoken to.
    /// </summary>
    private void React(Simulation.Inhabitants.WorldEvent e)
    {
        if (_figuresLook is null || GreetingReaction.For(_figuresLook.Greeting, e.Kind, e.Detail, e.Text is { Length: > 0 }, e.Text?.Length ?? 0) is not { } reaction)
        {
            return;
        }

        var ids = e.Kind == "conversation_started"
            ? GreetingReaction.Hearers(_figuresLook.Greeting, e.InhabitantId, _islandNodes.Select(n => (n.Key, (double)n.Value.Position.X, (double)n.Value.Position.Z)))
            : [e.InhabitantId];
        foreach (var id in ids)
        {
            if (_islandFigures.TryGetValue(id, out var figure))
            {
                figure.React(reaction);
            }
        }

        if (e.Kind == "conversation_started")
        {
            // The player spoke to it (maybe from the list, with the camera elsewhere): the camera follows
            // it, so its reaction and answer are seen.
            ChooseFigure(e.InhabitantId);
        }
    }

    /// <summary>Tree crowns between the camera and the chosen inhabitant (or every one, data) fade (W1689).</summary>
    private void KeepFiguresVisible()
    {
        if (_objectsView is null || _figuresLook is not { CrownFade.Enabled: true } look || _rig is null)
        {
            return;
        }

        _fadeFor.Clear();
        foreach (var (id, figure) in _islandFigures)
        {
            if (look.CrownFade.AllInhabitants || _observer?.Chosen == id)
            {
                _fadeFor.Add(figure.HeadAnchor.GlobalPosition);
            }
        }

        // What the camera looks at is never hidden either (A1599): a built thing under the tree it was made from.
        var (tx, tz) = _rig.Model.Target;
        if (CrownFade.Focus(look.CrownFade, _rig.Model.Distance, new Point3(tx, _ground(tx, tz), tz)) is { } focus)
        {
            _fadeFor.Add(new Vector3((float)focus.X, (float)focus.Y, (float)focus.Z));
        }

        _objectsView.FadeCrowns(_rig.Camera.GlobalPosition, _fadeFor);
    }

    /// <summary>
    /// Raised when an inhabitant has a new thought: the screen shows a hint with a "look" button; the
    /// camera itself does not move (TL #19976).
    /// </summary>
    public event Action<string>? Noticed;

    /// <summary>
    /// The player let go of the camera (Esc): a followed figure is no longer followed. True if the
    /// camera was following.
    /// </summary>
    public bool StopFollowing()
    {
        if (_rig is null || !_rig.Model.Following)
        {
            return false;
        }

        _rig.Model.StopFollowing();
        _observer?.Release(_clock);
        return true;
    }

    /// <summary>A thought appeared: a hint for the screen; only an observer with auto on turns to that inhabitant's group.</summary>
    private void ObserveThought(string inhabitantId)
    {
        Noticed?.Invoke(inhabitantId);
        if (_observer is not null && _host is not null)
        {
            _observer.Thought(_host.Inhabitants.Get(inhabitantId).Group, _clock);
        }
    }

    /// <summary>Whether the snapshot has exactly the inhabitants that have figures (no allocation).</summary>
    private bool SameRoster(IReadOnlyList<InhabitantSnapshot> inhabitants)
    {
        if (inhabitants.Count != _islandNodes.Count)
        {
            return false;
        }

        for (var i = 0; i < inhabitants.Count; i++)
        {
            if (!_islandNodes.ContainsKey(inhabitants[i].Id))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Groups in order and their figures, rebuilt when the roster changes (not every frame).</summary>
    private void RebuildGroups()
    {
        _groups.Clear();
        _groupMembers.Clear();
        if (_host is null)
        {
            return;
        }

        foreach (var inhabitant in _host.Inhabitants.All)
        {
            // Island figures, or the stand-ins of the placeholder world.
            Node3D? node = _islandNodes.TryGetValue(inhabitant.Id, out var figure) ? figure : _figures.GetValueOrDefault(inhabitant.Id);
            if (node is null)
            {
                continue;
            }

            if (!_groupMembers.TryGetValue(inhabitant.Group, out var members))
            {
                _groupMembers[inhabitant.Group] = members = [];
                _groups.Add(inhabitant.Group);
            }

            members.Add(node);
        }

        _groups.Sort();
    }

    /// <summary>Middle of a group's figures on the ground, or null without figures (a plain loop, no allocation).</summary>
    private (double X, double Z)? Centre(int group)
    {
        if (!_groupMembers.TryGetValue(group, out var members) || members.Count == 0)
        {
            return null;
        }

        double x = 0, z = 0;
        foreach (var member in members)
        {
            x += member.Position.X;
            z += member.Position.Z;
        }

        return (x / members.Count, z / members.Count);
    }

    /// <summary>A1733 (B2716 (3)): the awake figures near one that shows a moment look over and may join in (look expressions join_in).</summary>
    private void JoinInAround(string id, FigureView figure, string expressionId)
    {
        if (_figureShared?.Expressions?.JoinIn is not { } join)
        {
            return;
        }

        var at = figure.GlobalPosition;
        var onlookers = _islandFigures.Select(f => new Onlooker(f.Key, f.Value.GlobalPosition.X, f.Value.GlobalPosition.Z, !f.Value.Lying));
        foreach (var other in JoinIn.Who(join, expressionId, id, at.X, at.Z, onlookers))
        {
            _islandFigures[other].Watch(figure.HeadAnchor, join.LookS, join.Expression);
        }
    }

    /// <summary>
    /// A1383: the sound map's animals that live at this season and time of day (the biome is checked at each home) -
    /// worked out again only when the hour turns (review GW4 #504: not every frame).
    /// </summary>
    private IReadOnlyList<SoundForAnimal> LivingAnimals(SoundMap map, Simulation.SimulationHost host, IReadOnlyList<SoundForAnimal> silent)
    {
        var now = Presentation.Audio.HourTime.Of(host.World.Now);
        if (_livingAt != now || _living is null)
        {
            _livingAt = now;
            _living = [.. map.Animals.Concat(silent).Where(a => a.Seasons.Contains(now.Season, StringComparer.Ordinal) && a.TimesOfDay.Contains(now.TimeOfDay, StringComparer.Ordinal))];
        }

        return _living;
    }

    /// <summary>
    /// A1383 (review GW4 #504): the height ambient animals live above - the ground, or the surface of a lake, stream or the sea
    /// over its bed, so a fish leaps out of the water and a gull flies over the waves.
    /// </summary>
    private Func<double, double, double> SurfaceFor(double unitM) => (x, z) =>
    {
        var ground = _ground(x, z);
        if (_host?.Map is { } map && map.CellOf(new Simulation.Objects.Position(x, z)) is { } at && map.Map.Cell(at.X, at.Z) is { Water: not Simulation.Map.WaterKind.None } cell)
        {
            return Math.Max(ground, (cell.Height + cell.WaterDepth) * unitM);
        }

        return Math.Max(ground, _seaLevelM);
    };
}
