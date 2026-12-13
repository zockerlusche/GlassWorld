using Godot;

namespace GlassWorld.Game.Ui.Components;

/// <summary>
/// A1343 8c: one calm line over time for the statistics tab - in the label's colour, no grid, no red/green, the lowest
/// and highest value at the left edge; the values come from <see cref="Values"/>. Presentation only.
/// </summary>
public partial class GwLineChart : Control
{
    private IReadOnlyList<double> _values = [];

    /// <summary>The values from oldest to newest; drawing scales them between their lowest and highest.</summary>
    public IReadOnlyList<double> Values
    {
        get => _values;
        set
        {
            _values = value ?? [];
            QueueRedraw();
        }
    }

    /// <inheritdoc/>
    public override void _Draw()
    {
        var size = Size;
        var colour = GetThemeColor("font_color", "Label");
        if (_values.Count == 0 || size.X <= 2 || size.Y <= 2)
        {
            return;
        }

        var low = _values.Min();
        var high = _values.Max();
        var span = high - low;
        Vector2 At(int i)
        {
            var x = _values.Count == 1 ? size.X / 2 : i * (size.X - 2) / (_values.Count - 1);
            var share = span <= 0 ? 0.5 : (_values[i] - low) / span;
            return new Vector2(1 + x, (float)(size.Y - 2 - (share * (size.Y - 4))));
        }

        DrawLine(new Vector2(0, size.Y - 1), new Vector2(size.X, size.Y - 1), colour with { A = 0.25f }, 1);
        if (_values.Count == 1)
        {
            DrawCircle(At(0), 2.5f, colour);
            return;
        }

        var points = new Vector2[_values.Count];
        for (var i = 0; i < points.Length; i++)
        {
            points[i] = At(i);
        }

        DrawPolyline(points, colour, 2, true);
    }
}
