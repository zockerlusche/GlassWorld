using GlassWorld.Contracts;
using GlassWorld.Presentation.Ui;
using GlassWorld.Presentation.World;
using GlassWorld.Simulation.Inhabitants;
using Godot;

namespace GlassWorld.Game.World;

/// <summary>
/// A3120 (TH171, TH141, B2501): the figure's pains from the snapshot, comic and calm - stars circling the sore place, a
/// short "ouch" when a pain begins, a limp at a leg or foot, a hand holding the head or belly. Never blood. What shows is
/// <see cref="PainLook"/>'s (look/pain.json); nothing shows over a figure lying asleep.
/// </summary>
public partial class FigureView
{
    /// <summary>Star icon size in pixels (the sprite scales it to the data's size in metres).</summary>
    private const int StarPx = 64;

    private static readonly Dictionary<string, ImageTexture> StarTextures = new(StringComparer.Ordinal);
    private readonly List<Sprite3D> _painStars = [];
    private PainMarks _painMarks = PainMarks.None;
    private PainLook.OuchWatch? _ouchWatch;
    private bool _painRead;
    private double _painSeconds;
    private double? _ouchAge;
    private Label3D? _ouch;

    /// <summary>What the figure shows of its pains now (check runs read it).</summary>
    public PainMarks PainShown => _painMarks;

    /// <summary>Whether the ouch bubble shows now (check runs read it).</summary>
    public bool OuchShown => _ouch is { Visible: true };

    /// <summary>A3123: whether the showing ouch hides the question mark above this head now (look/pain.json).</summary>
    public bool OuchHidesQuestionMark => OuchShown && _shared.Pain is { HidesQuestionMark: true };

    /// <summary>Reads the pains of a new snapshot: the marks, and the ouch when one begins.</summary>
    private void ApplyPain(IReadOnlyList<FeltPain> pains)
    {
        if (_shared.Pain is not { } look)
        {
            return;
        }

        _painMarks = look.Marks(pains);
        _ouchWatch ??= new PainLook.OuchWatch(look);
        if (_ouchWatch.Update(pains, Time.GetTicksMsec() / 1000.0, first: !_painRead))
        {
            _ouchAge = 0;
        }

        _painRead = true;
    }

    /// <summary>The gesture holding the sore place, or null.</summary>
    private FigureGesture? PainGesture() =>
        _painMarks.Gesture is { } id ? (_shared.Figures.Gestures ?? []).FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.Ordinal)) : null;

    /// <summary>How far the body sinks (metres, size 1) and leans (degrees) on a sore step now; nothing standing, lying or with reduce motion.</summary>
    private (double DipM, double TiltDeg) PainLimp(bool still) =>
        _shared.Pain is { } look && still && !_laid && _walking && _painMarks.Limp > 0
            ? PainLook.LimpAt(look.Data.Limp, _painMarks.Limp, _painSeconds, _shared.ReduceMotion())
            : (0, 0);

    /// <summary>One frame of the stars and the ouch.</summary>
    private void StepPain(double delta, bool still)
    {
        if (_shared.Pain is not { } look)
        {
            return;
        }

        _painSeconds += delta;
        var reduce = _shared.ReduceMotion();
        var stars = look.Data.Stars;
        IReadOnlyList<PainStars> wanted = still && !_laid ? _painMarks.Stars : [];
        var count = wanted.Sum(s => s.Copies);
        while (_painStars.Count < count)
        {
            var sprite = new Sprite3D
            {
                Name = "PainStar" + _painStars.Count,
                Texture = StarTexture(stars.Fill),
                PixelSize = (float)(stars.SizeM * _scale / StarPx),
                Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
                Shaded = false,
                Transparent = true,
            };
            AddChild(sprite);
            _painStars.Add(sprite);
        }

        var i = 0;
        foreach (var place in wanted)
        {
            for (var k = 0; k < place.Copies; k++)
            {
                var (x, z) = PainLook.StarAt(stars, k, place.Copies, _painSeconds, reduce);
                var sprite = _painStars[i++];
                sprite.Position = new Vector3((float)(x * _scale), (float)(place.HeightM * _scale), (float)(z * _scale));
                sprite.Visible = true;
            }
        }

        for (; i < _painStars.Count; i++)
        {
            _painStars[i].Visible = false;
        }

        if (_ouchAge is not { } age)
        {
            return;
        }

        if (!still || look.OuchAt(age, reduce) is not { } at)
        {
            _ouchAge = null;
            _ouch?.Hide();
            return;
        }

        _ouch ??= BuildOuch(look.Data.Ouch);
        _ouch.Text = Tr(look.Data.Ouch.Key);
        _ouch.Position = new Vector3(0, (float)(at.RiseM * _scale), 0);
        _ouch.Modulate = new Color(0.22f, 0.16f, 0.1f, (float)at.Alpha);
        _ouch.OutlineModulate = new Color(1, 1, 1, (float)at.Alpha);
        _ouch.Show();
        _ouchAge = age + delta;
    }

    /// <summary>The ouch: dark comic letters with a thick white edge above the head, facing the camera.</summary>
    private Label3D BuildOuch(PainOuchLook ouch)
    {
        var label = new Label3D
        {
            Name = "Ouch",
            FontSize = ouch.FontPx,
            OutlineSize = Math.Max(2, ouch.FontPx / 4),
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            AutoTranslateMode = AutoTranslateModeEnum.Disabled,
            NoDepthTest = true,

            // Above the cloud cover (R25), the outline just below the letters - like the thinking dots.
            RenderPriority = CloudCover.AbovePriority + 1,
            OutlineRenderPriority = CloudCover.AbovePriority,
            Visible = false,
        };
        HeadAnchor.AddChild(label);
        return label;
    }

    private static ImageTexture StarTexture(string fill)
    {
        if (!StarTextures.TryGetValue(fill, out var texture))
        {
            var image = Image.CreateFromData(StarPx, StarPx, false, Image.Format.Rgba8, SymbolIcons.Render(EmotionSymbolShape.Star, fill, StarPx));
            texture = ImageTexture.CreateFromImage(image);
            StarTextures[fill] = texture;
        }

        return texture;
    }
}
