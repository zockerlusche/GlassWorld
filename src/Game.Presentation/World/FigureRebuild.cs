using System.Globalization;
using System.Text;
using GlassWorld.Contracts;
using GlassWorld.Simulation.Inhabitants;

namespace GlassWorld.Presentation.World;

/// <summary>What to do with a figure whose appearance is no longer the one it was built from.</summary>
public enum FigureSwap
{
    /// <summary>Nothing: the figure still shows its appearance, or the new shape waits for a calm moment.</summary>
    None = 0,

    /// <summary>Build the new shape now: the figure is out of sight, nobody sees the change.</summary>
    Now = 1,

    /// <summary>Build the new shape in sight: it starts at the old height and changes size softly.</summary>
    Grow = 2,
}

/// <summary>
/// A1394 (B9 R28, GWTL #52878): a figure follows its appearance record - a new life stage, grey hair or other proportions
/// give a new shape. The island builds figures only for a new roster, so this remembers what each figure was built from
/// and says when to build it again: at once while it is out of the camera's view, else after
/// <see cref="FigureStageChange.OffCameraWaitS"/> with a soft change of size (never a flash). The same appearance - also
/// as a new record with equal values - never rebuilds. Without Godot.
/// </summary>
public sealed class FigureRebuild
{
    private readonly FigureStageChange? _data;
    private readonly Dictionary<string, string> _built = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _waitingSince = new(StringComparer.Ordinal);

    /// <summary>Creates the watch with the figure look's stage change (null = a changed figure is built at once).</summary>
    public FigureRebuild(FigureStageChange? data) => _data = data;

    /// <summary>The values of an appearance that shape the figure, in a fixed order (null = no record).</summary>
    public static string Key(Appearance? appearance)
    {
        if (appearance is null)
        {
            return string.Empty;
        }

        var key = new StringBuilder()
            .Append(appearance.AgeStage).Append('|')
            .Append(appearance.HeightCm.ToString(CultureInfo.InvariantCulture)).Append('|')
            .Append(appearance.BuildPermille.ToString(CultureInfo.InvariantCulture)).Append('|')
            .Append(appearance.SkinTone).Append('|')
            .Append(appearance.HairStyle).Append('|')
            .Append(appearance.HairColor).Append('|')
            .Append(appearance.ClothingStyle).Append('|')
            .Append(appearance.TopColor).Append('|')
            .Append(appearance.BottomColor).Append('|')
            .Append(appearance.HeadScale.ToString("R", CultureInfo.InvariantCulture));
        foreach (var shape in appearance.Shapes.OrderBy(s => s.Key, StringComparer.Ordinal))
        {
            key.Append('|').Append(shape.Key).Append('=').Append(shape.Value.ToString("R", CultureInfo.InvariantCulture));
        }

        return key.ToString();
    }

    /// <summary>The figure <paramref name="id"/> was built from <paramref name="appearance"/>.</summary>
    public void Built(string id, Appearance? appearance)
    {
        ArgumentNullException.ThrowIfNull(id);
        _built[id] = Key(appearance);
        _waitingSince.Remove(id);
    }

    /// <summary>The figure is gone (died, left): nothing is remembered for it.</summary>
    public void Forget(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        _built.Remove(id);
        _waitingSince.Remove(id);
    }

    /// <summary>
    /// Whether to build the figure again for <paramref name="appearance"/>: <paramref name="inSight"/> says whether the
    /// camera sees it now, <paramref name="nowS"/> is the presenter's clock in seconds. A figure not known here is not
    /// rebuilt (the roster builds it).
    /// </summary>
    public FigureSwap Decide(string id, Appearance? appearance, bool inSight, double nowS)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (!_built.TryGetValue(id, out var built) || built == Key(appearance))
        {
            _waitingSince.Remove(id);
            return FigureSwap.None;
        }

        if (!inSight || _data is null)
        {
            return FigureSwap.Now;
        }

        if (!_waitingSince.TryGetValue(id, out var since))
        {
            _waitingSince[id] = nowS;
            since = nowS;
        }

        return nowS - since >= _data.OffCameraWaitS ? FigureSwap.Grow : FigureSwap.None;
    }

    /// <summary>The size the new shape starts at, relative to its own (old height / new height; 1 when unknown).</summary>
    public static double GrowFrom(double oldScale, double newScale) =>
        oldScale > 0 && newScale > 0 ? oldScale / newScale : 1;
}
