using GlassWorld.Contracts;

namespace GlassWorld.Presentation.World;

/// <summary>
/// A3239 (GWTL #54975/#54985, B2472 calm world): whether a figure's eyes stay closed - while it lies asleep and once it has
/// died, as the data says (figures.json closed_eyes). Without the data they only blink. Presentation only, no Godot.
/// </summary>
public static class ClosedEyes
{
    /// <summary>Whether the eyes stay closed now: asleep (its lying clip) or departed, each only where the data says so.</summary>
    public static bool Shut(FigureClosedEyes? data, bool asleep, bool departed) =>
        data is not null && ((asleep && data.Asleep) || (departed && data.Departed));
}
